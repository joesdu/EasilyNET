using System.Security.Cryptography;
using System.Text;
using EasilyNET.Core;
using EasilyNET.Core.Essentials;
using EasilyNET.Core.Misc;
using EasilyNET.Core.Numerics;
using EasilyNET.Core.Threading;
using EasilyNET.Security;

namespace EasilyNET.Test.Unit.Regression;

/// <summary>
/// 全库审查中修复的缺陷的回归测试。
/// </summary>
[TestClass]
public class AuditFixRegressionTests
{
    #region Core

    [TestMethod]
    public void UlidEquals_WhenAdjacentMemoryDiffers_ShouldStillBeEqual()
    {
        // 旧实现按 Vector256 比较 16 字节的 Ulid,会把相邻内存一并比较
        var id = Ulid.NewUlid();
        var items = new (Ulid Id, Guid Neighbor)[] { (id, Guid.NewGuid()), (id, Guid.NewGuid()) };
        Assert.IsTrue(items[0].Id == items[1].Id);
        Assert.IsTrue(items[0].Id.Equals(items[1].Id));
        Assert.IsFalse(items[0].Id != items[1].Id);
    }

    [TestMethod]
    [DataRow("5", 5)]
    [DataRow("0", 0)]
    [DataRow("-1", -1)]
    public void BigNumberCtor_WhenIntegerString_ShouldNotBeOffByOne(string text, int expected)
    {
        Assert.IsTrue(new BigNumber(text) == expected);
    }

    [TestMethod]
    public void BigNumberGetSign_WhenNegativeMixedNumber_ShouldBeNegative()
    {
        Assert.AreEqual(-1, new BigNumber("-1,5").GetSign());
        Assert.AreEqual(1, new BigNumber("1,5").GetSign());
        Assert.AreEqual(0, new BigNumber("0").GetSign());
    }

    [TestMethod]
    public void BigNumberPow_WhenExponentIsZero_ShouldNotReturnSharedOne()
    {
        var result = BigNumber.Pow(new("7"), 0);
        Assert.IsFalse(ReferenceEquals(result, BigNumber.One));
        Assert.IsTrue(result == 1);
    }

    [TestMethod]
    [Timeout(5000, CooperativeCancellation = true)]
    public void GreatestCommonFactor_WhenNegativeInput_ShouldTerminate()
    {
        Assert.AreEqual(2, (int)BigNumber.GreatestCommonFactor(-4, 6));
    }

    [TestMethod]
    public void PooledMemoryStreamWrite_WhenLengthJustAbove16M_ShouldNotLosePrecision()
    {
        // 2^24 + 1: 经 float 计算容量时会被舍入为 2^24,导致拷贝越界
        const int size = 16_777_217;
        using var ms = new PooledMemoryStream();
        ms.Write(new byte[size]);
        Assert.AreEqual(size, ms.Length);
    }

    [TestMethod]
    public void ReferenceItemEquality_WhenComparedWithNull_ShouldNotThrow()
    {
        var item = new ReferenceItem("1", "a");
        ReferenceItem? nothing = null;
        Assert.IsFalse(item == nothing);
        Assert.IsTrue(item != nothing);
        Assert.IsTrue(nothing == null);
        Assert.IsFalse(item.Equals(nothing));
        Assert.IsTrue(item == new ReferenceItem("1", "a"));
    }

    [TestMethod]
    public void WeekStart_WhenFirstDayIsNotMonday_ShouldNotBeAfterDate()
    {
        var sunday = new DateTime(2026, 11, 29, 10, 0, 0);
        Assert.AreEqual(new(2026, 11, 29), sunday.WeekStart(DayOfWeek.Sunday));
        Assert.AreEqual(new(2026, 11, 23), sunday.WeekStart(DayOfWeek.Monday));
        var monday = new DateTime(2026, 11, 30, 10, 0, 0);
        Assert.AreEqual(new(2026, 11, 25), monday.WeekStart(DayOfWeek.Wednesday));
        Assert.AreEqual(new(2026, 11, 30), monday.WeekStart(DayOfWeek.Monday));
    }

    [TestMethod]
    public void ContainsSafety_WhenIgnoreCase_ShouldMatchCaseInsensitively()
    {
        Assert.IsTrue("Hello".ContainsSafety(["hello"]));
        Assert.IsFalse("Hello".ContainsSafety(["hello"], false));
        Assert.IsTrue("Hello".ContainsSafety(["Hell"], false));
    }

    [TestMethod]
    public void Spacing_WhenMultiCharSeparator_ShouldGroupEvenly()
    {
        Assert.AreEqual("1234--5678", "12345678".Spacing("--", 4));
        Assert.AreEqual("1234 5678 9", "123456789".Spacing(" ", 4));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => "123".Spacing("-", 0));
    }

    [TestMethod]
    public void IsNumber_WhenNonAsciiDigitsOrTrailingNewLine_ShouldBeFalse()
    {
        Assert.IsTrue("0123456789".IsNumber());
        Assert.IsFalse("123\n".IsNumber());
        Assert.IsFalse("١٢٣".IsNumber());
        Assert.IsFalse("".IsNumber());
    }

    [TestMethod]
    public void GetFriendlyTypeName_WhenGenericArgumentIsNonAscii_ShouldNotThrow()
    {
        Assert.AreEqual("List<订单>", typeof(List<订单>).GetFriendlyTypeName());
        Assert.AreEqual("Dictionary<String, List<Int32>>", typeof(Dictionary<string, List<int>>).GetFriendlyTypeName());
    }

    [TestMethod]
    public void ConvertTo_WhenTargetIsEnum_ShouldConvert()
    {
        Assert.AreEqual(DayOfWeek.Monday, "Monday".ConvertTo<DayOfWeek>());
        Assert.AreEqual(DayOfWeek.Monday, 1.ConvertTo<DayOfWeek>());
    }

    [TestMethod]
    public async Task ForeachAsync_WhenCollectionIsEmpty_ShouldComplete()
    {
        await new List<int>().ForeachAsync(_ => Task.CompletedTask);
    }

    [TestMethod]
    public void DateTimeStampTryParse_WhenMalformed_ShouldReturnFalseInsteadOfThrowing()
    {
        Assert.IsFalse(DateTimeStampExtensions.TryParse("s", out _));
        Assert.IsFalse(DateTimeStampExtensions.TryParse("99999999999999999999h", out _));
        Assert.IsTrue(DateTimeStampExtensions.TryParse("5s", out var five));
        Assert.AreEqual(TimeSpan.FromSeconds(5), five);
    }

    [TestMethod]
    public void WriteAllText_WhenCloseAfterFalse_ShouldFlushAndLeaveStreamOpen()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.txt");
        try
        {
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite))
            {
                fs.WriteAllText("hello", new UTF8Encoding(false), false);
                Assert.IsTrue(fs.CanWrite);
            }
            Assert.AreEqual("hello", File.ReadAllText(path));
            // 默认 closeAfter = true: 内容必须落盘且不抛异常
            var fs2 = new FileStream(path, FileMode.Create, FileAccess.ReadWrite);
            fs2.WriteAllText("world", new UTF8Encoding(false));
            Assert.IsFalse(fs2.CanWrite);
            Assert.AreEqual("world", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// 读写锁压力测试: 混合读者、写者与频繁超时取消的写者。
    /// 修复前存在多处丢失唤醒,会表现为永久挂起(此处以超时判定)。
    /// </summary>
    [TestMethod]
    [Timeout(60000, CooperativeCancellation = true)]
    public async Task AsyncReaderWriterLock_WhenWritersCancelUnderContention_ShouldNotDeadlockOrOverlap()
    {
        using var rwLock = new AsyncReaderWriterLock();
        var readers = 0;
        var writers = 0;
        var violations = 0;

        async Task Reader(int seed)
        {
            var random = new Random(seed);
            for (var i = 0; i < 2000; i++)
            {
                using (await rwLock.ReadLockAsync())
                {
                    Interlocked.Increment(ref readers);
                    if (Volatile.Read(ref writers) != 0)
                    {
                        Interlocked.Increment(ref violations);
                    }
                    if (random.Next(8) == 0)
                    {
                        await Task.Yield();
                    }
                    Interlocked.Decrement(ref readers);
                }
            }
        }

        async Task Writer(int seed)
        {
            var random = new Random(seed);
            for (var i = 0; i < 2000; i++)
            {
                // 极短的超时制造大量"排队中的写者被取消"
                var (acquired, releaser) = await rwLock.WriteLockAsync(TimeSpan.FromTicks(random.Next(1, 2000)));
                if (!acquired)
                {
                    continue;
                }
                using (releaser)
                {
                    if (Interlocked.Increment(ref writers) != 1 || Volatile.Read(ref readers) != 0)
                    {
                        Interlocked.Increment(ref violations);
                    }
                    if (random.Next(8) == 0)
                    {
                        await Task.Yield();
                    }
                    Interlocked.Decrement(ref writers);
                }
            }
        }

        var tasks = new List<Task>();
        for (var i = 0; i < 6; i++)
        {
            var seed = i;
            tasks.Add(Task.Run(() => Reader(seed)));
            tasks.Add(Task.Run(() => Writer(seed + 100)));
        }
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.AreEqual(0, violations);
        // 全部结束后锁必须完全空闲
        var (finalAcquired, finalReleaser) = await rwLock.WriteLockAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(finalAcquired);
        finalReleaser.Dispose();
    }

    // ReSharper disable once ClassNeverInstantiated.Local
    private sealed class 订单;

    #endregion

    #region Security

    [TestMethod]
    public void RsaKeyConverter_WhenRoundTrippingManyKeys_ShouldAlwaysImport()
    {
        // 旧实现手工拼装 RSAParameters,分量含前导 0 字节的密钥(约 1%)会导入失败。用较小的密钥多次往返以覆盖该概率
        for (var i = 0; i < 300; i++)
        {
            using var rsa = RSA.Create(1024);
            var xmlPrivate = rsa.ToXmlString(true);
            var xmlPublic = rsa.ToXmlString(false);
            var base64Private = RsaKeyConverter.ToBase64PrivateKey(xmlPrivate);
            var base64Public = RsaKeyConverter.ToBase64PublicKey(xmlPublic);
            Assert.AreEqual(xmlPrivate, RsaKeyConverter.ToXmlPrivateKey(base64Private));
            Assert.AreEqual(xmlPublic, RsaKeyConverter.ToXmlPublicKey(base64Public));
        }
    }

    [TestMethod]
    public void RsaChunkedEncrypt_WhenContentSpansManyBlocks_ShouldRoundTrip()
    {
        var key = RsaCrypt.GenerateKey(ERsaKeyLength.Bit2048);
        var content = RandomNumberGenerator.GetBytes(1000);
        RsaCrypt.Encrypt(key.PublicKey, content, out var secret);
        Assert.AreEqual(0, secret.Length % 256);
        RsaCrypt.Decrypt(key.PrivateKey, secret, out var plain);
        CollectionAssert.AreEqual(content, plain);
    }

    [TestMethod]
    public void Sm2Encrypt_WhenUserIdSupplied_ShouldRoundTrip()
    {
        Sm2Crypt.GenerateKey(out var publicKey, out var privateKey);
        var data = "Microsoft"u8.ToArray();
        var userId = "1234567812345678"u8.ToArray();
        var secret = Sm2Crypt.Encrypt(publicKey, data, userId);
        CollectionAssert.AreEqual(data, Sm2Crypt.Decrypt(privateKey, secret, userId));
    }

    [TestMethod]
    public async Task AesStreamApi_WhenStreamReturnsPartialReads_ShouldRoundTripAndLeaveStreamsOpen()
    {
        var content = RandomNumberGenerator.GetBytes(10_000);
        using var encrypted = new MemoryStream();
        await AesCrypt.EncryptAsync(new MemoryStream(content), encrypted, "pwd");
        // 流不应被关闭
        encrypted.Position = 0;
        using var plain = new MemoryStream();
        await AesCrypt.DecryptAsync(new TrickleStream(encrypted), plain, "pwd");
        CollectionAssert.AreEqual(content, plain.ToArray());
    }

    /// <summary>
    /// 每次最多返回 3 字节,模拟网络流的部分读取。
    /// </summary>
    private sealed class TrickleStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, Math.Min(count, 3));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer[..Math.Min(buffer.Length, 3)], cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, Math.Min(count, 3), cancellationToken);

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    #endregion
}
