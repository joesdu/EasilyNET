using System.Text.Json.Nodes;
using EasilyNET.Mongo.ConsoleDebug;
using EasilyNET.Mongo.Core;
using EasilyNET.Mongo.Core.Attributes;
using EasilyNET.Mongo.Core.Enums;
using EasilyNET.Mongo.Core.Misc;
using EasilyNET.Mongo.Helpers;
using EasilyNET.Mongo.Indexing;
using EasilyNET.Mongo.Serializers;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace EasilyNET.Test.Unit.Regression;

/// <summary>
/// Mongo 第三轮修复(上下文归属、JsonNode 类型保真、字段路径、索引字段名、TimeOnly、调试订阅器)的回归测试。
/// </summary>
[TestClass]
public class MongoRound3Tests
{
    #region 1. 上下文归属

    public sealed class OrderEntity;

    public sealed class AuditLogEntity;

    public sealed class UnclaimedEntity;

    public sealed class SalesContext : MongoContext
    {
        public IMongoCollection<OrderEntity> Orders { get; set; } = null!;
    }

    public sealed class AuditContext : MongoContext
    {
        public IMongoCollection<AuditLogEntity> Logs { get; set; } = null!;
    }

    [TestMethod]
    public void EntityOwnership_WithMultipleContexts_ShouldOnlyBelongToDeclaringContext()
    {
        MongoContextEntityMap.Register(typeof(SalesContext));
        MongoContextEntityMap.Register(typeof(AuditContext));
        Assert.AreEqual(EntityOwnership.Owned, MongoContextEntityMap.Resolve(typeof(OrderEntity), null, typeof(SalesContext)));
        Assert.AreEqual(EntityOwnership.OtherContext, MongoContextEntityMap.Resolve(typeof(OrderEntity), null, typeof(AuditContext)));
        // 显式指定 ContextType 时以特性为准
        Assert.AreEqual(EntityOwnership.Owned, MongoContextEntityMap.Resolve(typeof(UnclaimedEntity), typeof(AuditContext), typeof(AuditContext)));
        Assert.AreEqual(EntityOwnership.OtherContext, MongoContextEntityMap.Resolve(typeof(UnclaimedEntity), typeof(AuditContext), typeof(SalesContext)));
        // 多个上下文且都未声明: 无法确定归属
        Assert.AreEqual(EntityOwnership.Ambiguous, MongoContextEntityMap.Resolve(typeof(UnclaimedEntity), null, typeof(SalesContext)));
    }

    #endregion

    #region 2. JsonNode 类型保真

    [TestMethod]
    public void JsonNodeSerializer_WhenRoundTrippedThroughJsonText_ShouldPreserveBsonTypes()
    {
        var original = new BsonDocument
        {
            { "oid", ObjectId.GenerateNewId() },
            { "date", new BsonDateTime(new DateTime(2026, 12, 1, 8, 30, 15, 123, DateTimeKind.Utc)) },
            { "dec", new BsonDecimal128(12.345m) },
            { "uuid", new BsonBinaryData(Guid.NewGuid(), GuidRepresentation.Standard) },
            { "ts", new BsonTimestamp(1_700_000_000, 7) },
            { "re", new BsonRegularExpression("^a.*", "i") },
            { "long", 5_000_000_000L },
            { "int", 42 },
            { "str", "65f0a1b2c3d4e5f601234567" }, // 看起来像 ObjectId 的普通字符串必须保持字符串
            { "nested", new BsonDocument("when", new BsonDateTime(DateTime.UnixEpoch)) },
            { "arr", new BsonArray { ObjectId.GenerateNewId(), 1 } }
        };
        var serializer = new JsonNodeSerializer();
        // BSON → JsonNode → JSON 文本(模拟经过 HTTP) → JsonNode → BSON
        var node = BsonSerializer.Deserialize<BsonDocument>(original.ToBson()) is var doc
                       ? serializer.Deserialize(BsonDeserializationContext.CreateRoot(new BsonDocumentReader(doc)))
                       : null;
        Assert.IsNotNull(node);
        Assert.IsNotNull(node["oid"]?["$oid"], "ObjectId 应以 Extended JSON 表示");
        var reparsed = JsonNode.Parse(node.ToJsonString());
        Assert.IsNotNull(reparsed);
        var written = new BsonDocument();
        using (var writer = new BsonDocumentWriter(written))
        {
            serializer.Serialize(BsonSerializationContext.CreateRoot(writer), reparsed);
        }
        Assert.AreEqual(original, written);
        Assert.AreEqual(BsonType.String, written["str"].BsonType);
    }

    #endregion

    #region 3. 字段路径解析 / 4. 索引字段名

    public sealed class Address
    {
        [MongoIndex(EIndexType.Descending)]
        public string City { get; set; } = string.Empty;
    }

    [MongoCompoundIndex(["Home.City", "Name"], [EIndexType.Ascending, EIndexType.Descending])]
    public sealed class Customer
    {
        public string Id { get; set; } = string.Empty;

        [MongoIndex(EIndexType.Ascending)]
        [BsonElement("nm")]
        public string Name { get; set; } = string.Empty;

        public Address Home { get; set; } = new();
    }

    public sealed class Shipment
    {
        public string Id { get; set; } = string.Empty;

        // 只有嵌套类型上有索引特性
        public Address Destination { get; set; } = new();
    }

    [TestMethod]
    public void FieldPathResolver_ShouldResolveNestedPathsBsonElementAndId()
    {
        Assert.AreEqual("Home.City", FieldPathResolver.Resolve<Customer>(c => c.Home.City));
        Assert.AreEqual("nm", FieldPathResolver.Resolve<Customer>(c => c.Name));
        Assert.AreEqual("_id", FieldPathResolver.Resolve<Customer>(c => c.Id));
        Assert.ThrowsExactly<ArgumentException>(() => FieldPathResolver.Resolve<Customer>(c => c.Name.Length + 1));
    }

    [TestMethod]
    public void IndexDefinitions_ShouldUseStoredElementNamesAndIncludeNestedIndexes()
    {
        var indexes = IndexDefinitionFactory.GenerateRequiredIndexes(typeof(Customer), "customers", false, false);
        var keys = indexes.Select(i => i.Keys.ToJson()).ToList();
        CollectionAssert.Contains(keys, new BsonDocument("nm", 1).ToJson());
        CollectionAssert.Contains(keys, new BsonDocument("Home.City", -1).ToJson());
        CollectionAssert.Contains(keys, new BsonDocument { { "Home.City", 1 }, { "nm", -1 } }.ToJson());
        Assert.IsTrue(IndexFieldCollector.HasIndexAttributes(typeof(Shipment)));
    }

    [TestMethod]
    public void IndexManager_ShouldNormalizeTextKeysAndIgnoreNameDifferences()
    {
        var existingKeys = IndexManager.NormalizeKeys(new() { { "tenant", 1.0 }, { "_fts", "text" }, { "_ftsx", 1 } }, new() { { "title", 1 }, { "body", 1 } });
        var existing = new IndexDefinition { Name = "legacy_name", Keys = existingKeys, Weights = new() { { "title", 1 }, { "body", 1 } }, DefaultLanguage = "english" };
        var required = new IndexDefinition { Name = "customers_text", Keys = new() { { "tenant", 1 }, { "body", "text" }, { "title", "text" } } };
        Assert.IsTrue(IndexManager.IsSatisfiedBy(existing, required));
        required.Unique = true;
        Assert.IsFalse(IndexManager.IsSatisfiedBy(existing, required));
    }

    #endregion

    #region 5. TimeOnly

    private static BsonValue Write(IBsonSerializer<TimeOnly> serializer, TimeOnly value)
    {
        var doc = new BsonDocument();
        using (var writer = new BsonDocumentWriter(doc))
        {
            writer.WriteStartDocument();
            writer.WriteName("v");
            serializer.Serialize(BsonSerializationContext.CreateRoot(writer), value);
            writer.WriteEndDocument();
        }
        return doc["v"];
    }

    private static TimeOnly Read(IBsonSerializer<TimeOnly> serializer, BsonValue value)
    {
        using var reader = new BsonDocumentReader(new("v", value));
        reader.ReadStartDocument();
        reader.ReadName();
        return serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader));
    }

    [TestMethod]
    public void TimeOnly_DefaultIsOfficialTicks_AndLegacyCompatReadsBothFormats()
    {
        var time = new TimeOnly(13, 45, 10, 123).Add(TimeSpan.FromTicks(4567));
        // 未注册时使用驱动官方序列化器: Int64 Ticks
        Assert.IsInstanceOfType<MongoDB.Bson.Serialization.Serializers.TimeOnlySerializer>(BsonSerializer.LookupSerializer<TimeOnly>());
        Assert.AreEqual(BsonType.Int64, Write(BsonSerializer.LookupSerializer<TimeOnly>(), time).BsonType);
        // 兼容模式: 写字符串,读旧字符串与官方 Ticks 均可
        var legacy = new TimeOnlySerializerAsString();
        Assert.AreEqual("13:45:10.123456", Write(legacy, time).AsString);
        Assert.AreEqual(new TimeOnly(13, 45, 10, 123).Add(TimeSpan.FromTicks(4560)), Read(legacy, "13:45:10.123456"));
        Assert.AreEqual(time, Read(legacy, new BsonInt64(time.Ticks)));
        Assert.AreEqual(time, Read(legacy, "13:45:10.1234567")); // 7 位小数不再丢失
        // 迁移模式: 读两种格式,写官方 Ticks
        var migrate = new TimeOnlySerializerAsString(TimeOnlySerializerAsString.DefaultFormat, true);
        Assert.AreEqual(BsonType.Int64, Write(migrate, time).BsonType);
        Assert.AreEqual(new TimeOnly(8, 0), Read(migrate, "08:00:00.000000"));
    }

    private static BsonValue WriteDate(IBsonSerializer<DateOnly> serializer, DateOnly value)
    {
        var doc = new BsonDocument();
        using (var writer = new BsonDocumentWriter(doc))
        {
            writer.WriteStartDocument();
            writer.WriteName("v");
            serializer.Serialize(BsonSerializationContext.CreateRoot(writer), value);
            writer.WriteEndDocument();
        }
        return doc["v"];
    }

    private static DateOnly ReadDate(IBsonSerializer<DateOnly> serializer, BsonValue value)
    {
        using var reader = new BsonDocumentReader(new("v", value));
        reader.ReadStartDocument();
        reader.ReadName();
        return serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader));
    }

    [TestMethod]
    public void DateOnly_DefaultIsOfficialBsonDate_AndLegacyCompatReadsAllFormats()
    {
        var date = new DateOnly(2026, 12, 1);
        // 未注册时使用驱动官方序列化器: BSON 日期(UTC 零点)
        Assert.IsInstanceOfType<MongoDB.Bson.Serialization.Serializers.DateOnlySerializer>(BsonSerializer.LookupSerializer<DateOnly>());
        Assert.AreEqual(BsonType.DateTime, WriteDate(BsonSerializer.LookupSerializer<DateOnly>(), date).BsonType);
        // 兼容模式: 写字符串;读自定义格式字符串、默认格式字符串、官方 BSON 日期与旧 Ticks 均可
        var legacy = new DateOnlySerializerAsString("yyyy/MM/dd");
        Assert.AreEqual("2026/12/01", WriteDate(legacy, date).AsString);
        Assert.AreEqual(date, ReadDate(legacy, "2026/12/01"));
        Assert.AreEqual(date, ReadDate(legacy, "2026-12-01"));
        Assert.AreEqual(date, ReadDate(legacy, new BsonDateTime(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc))));
        Assert.AreEqual(date, ReadDate(legacy, new BsonInt64(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).Ticks)));
        // 迁移模式: 写官方 BSON 日期
        var migrate = new DateOnlySerializerAsString(DateOnlySerializerAsString.DefaultFormat, true);
        Assert.AreEqual(BsonType.DateTime, WriteDate(migrate, date).BsonType);
    }

    #endregion

    #region 6. 调试订阅器

    [TestMethod]
    public void CappedJson_ShouldStopSerializingAtLimit()
    {
        var big = new BsonDocument("insert", "c") { { "documents", new BsonArray(Enumerable.Range(0, 50_000).Select(i => new BsonDocument("i", i))) } };
        var json = CappedJson.ToJson(big, new() { Indent = true }, 500);
        Assert.IsLessThanOrEqualTo(500 + CappedJson.TruncatedSuffix.Length, json.Length);
        Assert.EndsWith(CappedJson.TruncatedSuffix, json);
        var small = new BsonDocument("find", "c");
        Assert.AreEqual(small.ToJson(new() { Indent = true }), CappedJson.ToJson(small, new() { Indent = true }, 500));
    }

    #endregion
}
