using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EasilyNET.AutoDependencyInjection.Core.Attributes;
using EasilyNET.AutoDependencyInjection.Modules;
using EasilyNET.Core.Aggregator;
using EasilyNET.Core.IO;
using EasilyNET.Core.Misc;
using EasilyNET.Mongo.Serializers;
using EasilyNET.Security;
using EasilyNET.WebCore.JsonConverters;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
// MSTest 4.4.0 引入了同名的 DependsOnAttribute, 此处使用别名消除歧义
using DependsOnAttribute = EasilyNET.AutoDependencyInjection.Attributes.DependsOnAttribute;

namespace EasilyNET.Test.Unit.Regression;

/// <summary>
/// 第二轮审查修复的回归测试。
/// </summary>
[TestClass]
public class AuditFixRound2Tests
{
    #region Security - AES-GCM / SM4-GCM

    [TestMethod]
    public void AesGcm_WhenRoundTripping_ShouldRestorePlaintext()
    {
        var cipher = AesGcmCrypt.EncryptToBase64("你好, GCM", "pwd");
        Assert.AreEqual("你好, GCM", AesGcmCrypt.DecryptFromBase64(cipher, "pwd"));
        var key = RandomNumberGenerator.GetBytes(32);
        var data = RandomNumberGenerator.GetBytes(1000);
        CollectionAssert.AreEqual(data, AesGcmCrypt.DecryptWithKey(AesGcmCrypt.EncryptWithKey(data, key, "aad"u8), key, "aad"u8));
    }

    [TestMethod]
    public void AesGcm_WhenCiphertextHeaderOrAadTampered_ShouldFailAuthentication()
    {
        var secret = AesGcmCrypt.Encrypt("hello"u8, "pwd", iterations: 10_000);
        // 篡改密文体
        var tampered = (byte[])secret.Clone();
        tampered[^20] ^= 0x01;
        Assert.ThrowsExactly<CryptographicException>(() => AesGcmCrypt.Decrypt(tampered, "pwd"));
        // 篡改头部中的盐(参与认证)
        tampered = (byte[])secret.Clone();
        tampered[6] ^= 0x01;
        Assert.ThrowsExactly<CryptographicException>(() => AesGcmCrypt.Decrypt(tampered, "pwd"));
        // 口令错误 / 关联数据不一致
        Assert.ThrowsExactly<CryptographicException>(() => AesGcmCrypt.Decrypt(secret, "wrong"));
        Assert.ThrowsExactly<CryptographicException>(() => AesGcmCrypt.Decrypt(secret, "pwd", "x"u8));
        CollectionAssert.AreEqual("hello"u8.ToArray(), AesGcmCrypt.Decrypt(secret, "pwd"));
    }

    [TestMethod]
    public void AesGcm_WhenIterationCountChanges_ShouldStillDecryptOldCiphertext()
    {
        // 迭代次数写在密文头里,解密不依赖当前默认值
        var old = AesGcmCrypt.Encrypt("v1"u8, "pwd", iterations: 20_000);
        CollectionAssert.AreEqual("v1"u8.ToArray(), AesGcmCrypt.Decrypt(old, "pwd"));
    }

    [TestMethod]
    public void Sm4Gcm_WhenRoundTrippingAndTampering_ShouldAuthenticate()
    {
        var key = Sm4GcmCrypt.GenerateKey();
        var cipher = Sm4GcmCrypt.Encrypt(key, "国密 SM4"u8, "ctx"u8);
        CollectionAssert.AreEqual("国密 SM4"u8.ToArray(), Sm4GcmCrypt.Decrypt(key, cipher, "ctx"u8));
        cipher[^1] ^= 0x01;
        Assert.ThrowsExactly<CryptographicException>(() => Sm4GcmCrypt.Decrypt(key, cipher, "ctx"u8));
        Assert.AreEqual("abc", Sm4GcmCrypt.DecryptFromBase64(key, Sm4GcmCrypt.EncryptToBase64(key, "abc")));
    }

    #endregion

    #region WebCore - JSON converters

    private sealed record DateDto(DateTime At, DateTime? Maybe, int Count, int? MaybeCount, decimal Amount, bool Flag);

    private static JsonSerializerOptions ConverterOptions()
    {
        var options = new JsonSerializerOptions();
        options.Converters.Add(new DateTimeJsonConverter());
        options.Converters.Add(new IntJsonConverter());
        options.Converters.Add(new DecimalJsonConverter());
        options.Converters.Add(new BoolJsonConverter());
        return options;
    }

    [TestMethod]
    public void JsonConverters_WhenPropertyIsNotNullable_ShouldStillApply()
    {
        var options = ConverterOptions();
        var json = JsonSerializer.Serialize(new DateDto(new(2026, 12, 1, 8, 30, 0), null, 3, null, 1.5m, true), options);
        StringAssert.Contains(json, "\"At\":\"2026-12-01 08:30:00\"");
        var dto = JsonSerializer.Deserialize<DateDto>("""{"At":"2026-12-01 08:30:00","Maybe":"","Count":"7","MaybeCount":null,"Amount":"2.5","Flag":"1"}""", options);
        Assert.IsNotNull(dto);
        Assert.AreEqual(new(2026, 12, 1, 8, 30, 0), dto.At);
        Assert.IsNull(dto.Maybe);
        Assert.AreEqual(7, dto.Count);
        Assert.AreEqual(2.5m, dto.Amount);
        Assert.IsTrue(dto.Flag);
    }

    [TestMethod]
    public void JsonConverters_WhenInputMalformed_ShouldThrowInsteadOfSilentNull()
    {
        var options = ConverterOptions();
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<DateTime?>("\"2024-13-45\"", options));
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<int?>("\"abc\"", options));
        // 千分位不再被静默接受("1,5" 旧实现解析为 15)
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<decimal?>("\"1,5\"", options));
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<bool>("\"yes\"", options));
        // ISO 8601 作为回退格式被接受
        Assert.AreEqual(new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc), JsonSerializer.Deserialize<DateTime>("\"2024-01-02T03:04:05Z\"", options));
    }

    #endregion

    #region Core

    private sealed class Recipient
    {
        public int Received;
    }

    [TestMethod]
    public void EventAggregator_WhenOneSubscriberThrows_ShouldStillDeliverToOthers()
    {
        using var aggregator = new SimpleEventAggregator();
        var first = new Recipient();
        var second = new Recipient();
        aggregator.Register<string>(first, _ => throw new InvalidOperationException("boom"));
        aggregator.Register<string>(second, _ => second.Received++);
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => aggregator.Send("hi"));
        Assert.AreEqual("boom", ex.Message);
        Assert.AreEqual(1, second.Received);
    }

    [TestMethod]
    public void EventAggregator_WhenWeakClosureCapturesRecipient_ShouldNotKeepItAlive()
    {
        using var aggregator = new SimpleEventAggregator();
        var weak = RegisterCapturingRecipient(aggregator);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.IsFalse(weak.TryGetTarget(out _), "订阅者应可被回收");
        aggregator.Send("after-collect"); // 不应抛异常
    }

    private static WeakReference<Recipient> RegisterCapturingRecipient(SimpleEventAggregator aggregator)
    {
        var recipient = new Recipient();
        aggregator.Register<string>(recipient, _ => recipient.Received++);
        aggregator.Send("x");
        Assert.AreEqual(1, recipient.Received);
        return new(recipient);
    }

    [TestMethod]
    public async Task Decompress_WhenOutputExceedsLimit_ShouldThrowInvalidData()
    {
        var bomb = CompressionHelper.Compress(new byte[1_000_000]);
        Assert.ThrowsExactly<InvalidDataException>(() => CompressionHelper.Decompress(bomb, 1024));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CompressionHelper.DecompressAsync(bomb, 1024));
        Assert.HasCount(1_000_000, CompressionHelper.Decompress(bomb, 2_000_000));
    }

    [TestMethod]
    public async Task UnZip_WhenLimitsExceeded_ShouldFail_AndParallelShouldExtractAll()
    {
        var root = Path.Combine(Path.GetTempPath(), $"easilynet_{Guid.NewGuid():N}");
        var zip = root + ".zip";
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                for (var i = 0; i < 20; i++)
                {
                    var entry = archive.CreateEntry($"dir/file{i}.bin");
                    await using var s = await entry.OpenAsync();
                    await s.WriteAsync(new byte[10_000]);
                }
            }
            Assert.Throws<Exception>(() => ZipHelper.UnZipFile(zip, Path.Combine(root, "a"), 50_000));
            await Assert.ThrowsAsync<Exception>(() => ZipHelper.UnZipFileAsync(zip, Path.Combine(root, "b"), long.MaxValue, 5));
            await ZipHelper.UnZipFileParallelAsync(zip, Path.Combine(root, "c"), 1_000_000, 100, 4);
            Assert.HasCount(20, Directory.GetFiles(Path.Combine(root, "c", "dir")));
        }
        finally
        {
            File.Delete(zip);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [TestMethod]
    public void ToSqlIn_WhenValueContainsQuote_ShouldEscapeIt()
    {
        Assert.AreEqual("'a','x'') OR 1=1 --'", new[] { "a", "x') OR 1=1 --" }.ToSqlIn());
        Assert.AreEqual(",b", new[] { "", "b" }.ToSqlIn(",", "", ""));
    }

    [TestMethod]
    public void ToTitleUpperCase_ShouldChangeFirstLetter()
    {
        Assert.AreEqual("hello world", "Hello World".ToTitleUpperCase());
        Assert.AreEqual("Hello World", "hello world".ToTitleUpperCase(false));
    }

    #endregion

    #region Mongo

    public enum Color
    {
        Red,
        Green
    }

    private sealed class DictionaryHolder
    {
        public Dictionary<Color, int> ByColor { get; set; } = [];

        public Dictionary<string, int> ByName { get; set; } = [];

        public IReadOnlyDictionary<Color, string>? Labels { get; set; }
    }

    [TestMethod]
    public void EnumKeyDictionaryProvider_WhenRegistered_ShouldNotBreakNonEnumDictionaries()
    {
        BsonSerializer.RegisterSerializationProvider(new EnumKeyDictionarySerializationProvider());
        var holder = new DictionaryHolder
        {
            ByColor = { [Color.Green] = 2 },
            ByName = { ["a"] = 1 },
            Labels = null
        };
        var doc = holder.ToBsonDocument();
        Assert.AreEqual(2, doc["ByColor"]["Green"].AsInt32);
        Assert.AreEqual(1, doc["ByName"]["a"].AsInt32);
        Assert.IsTrue(doc["Labels"].IsBsonNull);
        var back = BsonSerializer.Deserialize<DictionaryHolder>(doc);
        Assert.AreEqual(2, back.ByColor[Color.Green]);
        Assert.AreEqual(1, back.ByName["a"]);
    }

    #endregion

    #region AutoDependencyInjection

    public interface IAuditTarget;

    [DependencyInjection(ServiceLifetime.Singleton, AsType = typeof(IAuditTarget))]
    public class AuditBase : IAuditTarget;

    // 未标注的子类: 修复后不应继承父类的特性而被注册(并覆盖 IAuditTarget)
    public sealed class AuditDerived : AuditBase;

    [DependencyInjection(ServiceLifetime.Transient, SelfOnly = true)]
    public sealed class MultiCtorService
    {
        public MultiCtorService() => Source = "default";

        // ReSharper disable once UnusedParameter.Local
        public MultiCtorService(IServiceProvider sp) => Source = "provider";

        public string Source { get; }
    }

    public interface IKeyedThing;

    [DependencyInjection(ServiceLifetime.Singleton, ServiceKey = "audit-k", AsType = typeof(IKeyedThing), AddSelf = true)]
    public sealed class KeyedThing : IKeyedThing;

    [DependsOn(typeof(DependencyAppModule))]
    public sealed class AuditTestModule : AppModule;

    private static ServiceProvider BuildAutoDiProvider()
    {
        AssemblyHelper.AddIncludePatterns(typeof(AuditFixRound2Tests).Assembly.GetName().Name!);
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddApplicationModules<AuditTestModule>();
        return services.BuildServiceProvider();
    }

    [TestMethod]
    public void AutoRegistration_WhenTypeHasMultiplePublicConstructors_ShouldResolve()
    {
        using var provider = BuildAutoDiProvider();
        // 旧实现 ActivatorUtilities.CreateFactory(t, Type.EmptyTypes) 在多个公共构造函数时直接抛异常
        Assert.AreEqual("provider", provider.GetRequiredService<MultiCtorService>().Source);
    }

    [TestMethod]
    public void AutoRegistration_WhenSubclassIsNotAnnotated_ShouldNotInheritRegistration()
    {
        using var provider = BuildAutoDiProvider();
        Assert.IsInstanceOfType<AuditBase>(provider.GetRequiredService<IAuditTarget>());
        Assert.AreEqual(typeof(AuditBase), provider.GetRequiredService<IAuditTarget>().GetType());
        Assert.HasCount(1, provider.GetServices<IAuditTarget>());
    }

    [TestMethod]
    public void AutoRegistration_WhenKeyedAsTypeWithAddSelf_ShouldShareSingletonInstance()
    {
        using var provider = BuildAutoDiProvider();
        var asInterface = provider.GetRequiredKeyedService<IKeyedThing>("audit-k");
        var asSelf = provider.GetRequiredKeyedService<KeyedThing>("audit-k");
        Assert.AreSame(asSelf, asInterface);
    }

    #endregion
}
