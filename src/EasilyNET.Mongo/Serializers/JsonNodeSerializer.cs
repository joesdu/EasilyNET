using System.Collections.Frozen;
using System.Text.Json.Nodes;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

// ReSharper disable UnusedType.Global

namespace EasilyNET.Mongo.Serializers;

/// <summary>
///     <remarks>
///         <para xml:lang="en">
///         This serializer handles the serialization and deserialization of <see cref="JsonNode" /> objects.
///         </para>
///         <para xml:lang="zh">
///         该序列化器处理 <see cref="JsonNode" /> 对象的序列化和反序列化。
///         </para>
///         <para xml:lang="en">
///         BSON values without a native JSON type (ObjectId, DateTime, Decimal128, Binary/UUID, Timestamp, RegularExpression, JavaScript, Symbol,
///         MinKey/MaxKey, Undefined) are read as MongoDB Extended JSON v2 (relaxed) objects, e.g. <c>{"$oid": "..."}</c> or <c>{"$date": "..."}</c>.
///         When written back, these objects are converted to the original BSON type, so a read-modify-write round trip preserves data types.
///         JSON-native values (string, number, bool, null, object, array) stay plain.
///         </para>
///         <para xml:lang="zh">
///         没有对应 JSON 原生类型的 BSON 值(ObjectId、DateTime、Decimal128、Binary/UUID、Timestamp、正则、JavaScript、Symbol、MinKey/MaxKey、Undefined)
///         读出为 MongoDB Extended JSON v2(relaxed)对象,例如 <c>{"$oid": "..."}</c>、<c>{"$date": "..."}</c>;写回时这些对象会还原为原来的 BSON 类型,
///         因此"读取-修改-写回"不会改变数据类型。JSON 原生类型(字符串、数字、布尔、null、对象、数组)保持原样。
///         </para>
///         <example>
///             <para xml:lang="en">Usage:</para>
///             <para xml:lang="zh">使用方法:</para>
///             <code>
/// <![CDATA[
/// BsonSerializer.RegisterSerializer(new JsonNodeSerializer());
/// ]]>
/// </code>
///         </example>
///     </remarks>
/// </summary>
public sealed class JsonNodeSerializer : SerializerBase<JsonNode?>
{
    // Extended JSON v2 包装对象允许出现的键(含旧版 $regex/$options、$binary+$type、$code+$scope 组合)
    private static readonly FrozenSet<string> ExtendedJsonKeys = FrozenSet.ToFrozenSet([
        "$oid", "$date", "$numberDecimal", "$numberLong", "$numberInt", "$numberDouble",
        "$binary", "$uuid", "$type", "$timestamp", "$regularExpression", "$regex", "$options",
        "$code", "$scope", "$symbol", "$minKey", "$maxKey", "$undefined", "$dbPointer"
    ], StringComparer.Ordinal);

    private static readonly JsonWriterSettings RelaxedJson = new() { OutputMode = JsonOutputMode.RelaxedExtendedJson };

    /// <inheritdoc />
    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, JsonNode? value)
    {
        if (value is null)
        {
            context.Writer.WriteNull();
            return;
        }
        WriteJsonNode(context.Writer, value);
    }

    /// <inheritdoc />
    public override JsonNode? Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args) => ReadJsonNode(context.Reader);

    internal static void WriteJsonNode(IBsonWriter writer, JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                if (TryWriteExtendedJson(writer, obj))
                {
                    break;
                }
                writer.WriteStartDocument();
                foreach (var kvp in obj)
                {
                    writer.WriteName(kvp.Key);
                    if (kvp.Value is null)
                    {
                        writer.WriteNull();
                    }
                    else
                    {
                        WriteJsonNode(writer, kvp.Value);
                    }
                }
                writer.WriteEndDocument();
                break;
            case JsonArray arr:
                writer.WriteStartArray();
                foreach (var item in arr)
                {
                    if (item is null)
                    {
                        writer.WriteNull();
                    }
                    else
                    {
                        WriteJsonNode(writer, item);
                    }
                }
                writer.WriteEndArray();
                break;
            case JsonValue val:
                WriteJsonValue(writer, val);
                break;
            default:
                throw new BsonSerializationException($"Unsupported JsonNode type: {node.GetType()}");
        }
    }

    /// <summary>
    /// 若对象是 Extended JSON 包装(如 {"$oid": "..."}),交给驱动的 Extended JSON 解析器还原为对应的 BSON 值并写入
    /// </summary>
    private static bool TryWriteExtendedJson(IBsonWriter writer, JsonObject obj)
    {
        if (obj.Count is 0 or > 2)
        {
            return false;
        }
        foreach (var kvp in obj)
        {
            if (!ExtendedJsonKeys.Contains(kvp.Key))
            {
                return false;
            }
        }
        BsonValue value;
        try
        {
            value = BsonDocument.Parse($"{{\"v\":{obj.ToJsonString()}}}")["v"];
        }
        catch (Exception ex) when (ex is FormatException or BsonSerializationException or ArgumentException or InvalidOperationException)
        {
            // 键看起来像包装但内容不合法: 按普通文档写入
            return false;
        }
        if (value.IsBsonDocument)
        {
            return false;
        }
        BsonValueSerializer.Instance.Serialize(BsonSerializationContext.CreateRoot(writer), value);
        return true;
    }

    private static void WriteJsonValue(IBsonWriter writer, JsonValue val)
    {
        if (val.TryGetValue(out int i))
        {
            writer.WriteInt32(i);
        }
        else if (val.TryGetValue(out long l))
        {
            writer.WriteInt64(l);
        }
        else if (val.TryGetValue(out double d))
        {
            writer.WriteDouble(d);
        }
        else if (val.TryGetValue(out bool b))
        {
            writer.WriteBoolean(b);
        }
        else if (val.TryGetValue(out string? s))
        {
            writer.WriteString(s);
        }
        else if (val.TryGetValue(out decimal dec))
        {
            writer.WriteDecimal128(dec);
        }
        else if (val.TryGetValue(out DateTime dt))
        {
            // Store DateTime as BSON DateTime (milliseconds since Unix epoch, UTC)
            writer.WriteDateTime(BsonUtils.ToMillisecondsSinceEpoch(dt.ToUniversalTime()));
        }
        else if (val.TryGetValue(out DateTimeOffset dto))
        {
            // Store DateTimeOffset as BSON DateTime using its UTC instant
            writer.WriteDateTime(BsonUtils.ToMillisecondsSinceEpoch(dto.UtcDateTime));
        }
        else if (val.TryGetValue(out Guid g))
        {
            // Guid 以标准 UUID 二进制(子类型 4)存储,而不是字符串
            writer.WriteBinaryData(new(g, GuidRepresentation.Standard));
        }
        else if (val.TryGetValue(out float f))
        {
            writer.WriteDouble(f);
        }
        else if (val.TryGetValue(out short sh))
        {
            writer.WriteInt32(sh);
        }
        else if (val.TryGetValue(out byte by))
        {
            writer.WriteInt32(by);
        }
        else if (val.TryGetValue(out uint ui))
        {
            writer.WriteInt64(ui);
        }
        else if (val.TryGetValue(out ulong ul))
        {
            // 超出 Int64 范围的无符号数按 Decimal128 存储,避免溢出
            if (ul <= long.MaxValue)
            {
                writer.WriteInt64((long)ul);
            }
            else
            {
                writer.WriteDecimal128(ul);
            }
        }
        else if (val.TryGetValue(out ObjectId oid))
        {
            writer.WriteObjectId(oid);
        }
        else
        {
            writer.WriteString(val.ToString());
        }
    }

    internal static JsonNode? ReadJsonNode(IBsonReader reader)
    {
        var currentBsonType = reader.GetCurrentBsonType();
        switch (currentBsonType)
        {
            case BsonType.Null:
                reader.ReadNull();
                return null;
            case BsonType.Document:
                reader.ReadStartDocument();
                var obj = new JsonObject();
                while (reader.ReadBsonType() != BsonType.EndOfDocument)
                {
                    var name = reader.ReadName();
                    obj[name] = ReadJsonNode(reader);
                }
                reader.ReadEndDocument();
                return obj;
            case BsonType.Array:
                reader.ReadStartArray();
                var arr = new JsonArray();
                while (reader.ReadBsonType() != BsonType.EndOfDocument)
                {
                    arr.Add(ReadJsonNode(reader));
                }
                reader.ReadEndArray();
                return arr;
            case BsonType.String:
                return JsonValue.Create(reader.ReadString());
            case BsonType.Boolean:
                return JsonValue.Create(reader.ReadBoolean());
            case BsonType.Int32:
                return JsonValue.Create(reader.ReadInt32());
            case BsonType.Int64:
                return JsonValue.Create(reader.ReadInt64());
            case BsonType.Double:
                return JsonValue.Create(reader.ReadDouble());
            case BsonType.Decimal128:
            case BsonType.DateTime:
            case BsonType.ObjectId:
            case BsonType.Binary:
            case BsonType.Timestamp:
            case BsonType.RegularExpression:
            case BsonType.JavaScript:
            case BsonType.JavaScriptWithScope:
            case BsonType.Symbol:
            case BsonType.MinKey:
            case BsonType.MaxKey:
            case BsonType.Undefined:
                return ReadAsExtendedJson(reader);
            case BsonType.EndOfDocument:
            default:
                throw new BsonSerializationException($"Cannot deserialize BsonType {currentBsonType} to JsonNode.");
        }
    }

    /// <summary>
    /// 把没有 JSON 原生类型的 BSON 值读为 Extended JSON v2(relaxed)对象,写回时可无损还原。
    /// 旧实现把这些值读成普通字符串(ObjectId、日期、二进制等),写回数据库后类型就变成了字符串
    /// </summary>
    private static JsonNode? ReadAsExtendedJson(IBsonReader reader)
    {
        var value = BsonValueSerializer.Instance.Deserialize(BsonDeserializationContext.CreateRoot(reader));
        if (JsonNode.Parse(new BsonDocument("v", value).ToJson(RelaxedJson)) is not JsonObject container)
        {
            return null;
        }
        var node = container["v"];
        container.Remove("v"); // 从临时父节点分离,才能挂到新的父节点下
        return node;
    }
}
