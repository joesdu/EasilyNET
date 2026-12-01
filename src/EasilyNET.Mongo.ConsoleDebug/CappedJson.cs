using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;

namespace EasilyNET.Mongo.ConsoleDebug;

/// <summary>
/// 带长度上限的 BSON → JSON 序列化: 达到上限即停止,不会为大批量 insert/update 命令先生成数 MB 的字符串再截断。
/// </summary>
internal static class CappedJson
{
    internal const string TruncatedSuffix = "\n... [truncated]";

    internal static string ToJson(BsonDocument document, JsonWriterSettings settings, int maxLength)
    {
        if (maxLength <= 0)
        {
            return document.ToJson(settings);
        }
        using var writer = new CappedStringWriter(maxLength);
        try
        {
            using var jsonWriter = new JsonWriter(writer, settings);
            BsonSerializer.Serialize(jsonWriter, document);
        }
        catch (CappedStringWriter.LimitReachedException)
        {
            return writer + TruncatedSuffix;
        }
        return writer.ToString();
    }

    private sealed class CappedStringWriter(int maxLength) : StringWriter
    {
        public override void Write(char value)
        {
            EnsureCapacity(1);
            base.Write(value);
        }

        public override void Write(string? value)
        {
            if (value is null)
            {
                return;
            }
            var remaining = maxLength - GetStringBuilder().Length;
            if (value.Length > remaining)
            {
                base.Write(value.AsSpan(0, Math.Max(remaining, 0)));
                throw new LimitReachedException();
            }
            base.Write(value);
        }

        public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

        public override void Write(ReadOnlySpan<char> buffer)
        {
            var remaining = maxLength - GetStringBuilder().Length;
            if (buffer.Length > remaining)
            {
                base.Write(buffer[..Math.Max(remaining, 0)]);
                throw new LimitReachedException();
            }
            base.Write(buffer);
        }

        private void EnsureCapacity(int count)
        {
            if (GetStringBuilder().Length + count > maxLength)
            {
                throw new LimitReachedException();
            }
        }

        internal sealed class LimitReachedException : Exception;
    }
}
