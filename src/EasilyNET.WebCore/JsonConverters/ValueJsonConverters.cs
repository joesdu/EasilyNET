using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EasilyNET.WebCore.JsonConverters;

/// <summary>
/// 把非可空值类型转换器包装为可空版本: null 与空白字符串读为 null,其余委托给内部转换器
/// </summary>
internal sealed class NullableValueJsonConverter<T>(JsonConverter<T> inner) : JsonConverter<T?> where T : struct
{
    public override bool HandleNull => true;

    public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null || (reader.TokenType == JsonTokenType.String && string.IsNullOrWhiteSpace(reader.GetString())))
        {
            return null;
        }
        return inner.Read(ref reader, typeof(T), options);
    }

    public override void Write(Utf8JsonWriter writer, T? value, JsonSerializerOptions options)
    {
        if (value.HasValue)
        {
            inner.Write(writer, value.Value, options);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

/// <summary>
/// 同时处理 <typeparamref name="T" /> 与 <c>T?</c> 的转换器工厂基类
/// </summary>
public abstract class ValueAndNullableJsonConverterFactory<T> : JsonConverterFactory where T : struct
{
    private readonly JsonConverter<T> _value;
    private readonly JsonConverter<T?> _nullable;

    private protected ValueAndNullableJsonConverterFactory(JsonConverter<T> value)
    {
        _value = value;
        _nullable = new NullableValueJsonConverter<T>(value);
    }

    /// <inheritdoc />
    public sealed override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(T) || typeToConvert == typeof(T?);

    /// <inheritdoc />
    public sealed override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) => typeToConvert == typeof(T) ? _value : _nullable;
}

internal static class JsonReadHelper
{
    internal static JsonException Invalid(string? text, string target) => new($"The JSON value '{text}' could not be converted to {target}.");

    internal static JsonException UnexpectedToken(JsonTokenType tokenType, string target) => new($"Unexpected token {tokenType} when parsing {target}.");
}

internal sealed class DateTimeValueConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw JsonReadHelper.UnexpectedToken(reader.TokenType, nameof(DateTime));
        }
        var str = reader.GetString();
        if (DateTime.TryParseExact(str, Constant.DateTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
        {
            return result;
        }
        // 回退: 接受 ISO 8601(如 2024-01-02T03:04:05Z),保留其中的时区信息
        return reader.TryGetDateTime(out result) ? result : throw JsonReadHelper.Invalid(str, nameof(DateTime));
    }

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
    {
        Span<char> buffer = stackalloc char[32];
        writer.WriteStringValue(value.TryFormat(buffer, out var written, Constant.DateTimeFormat, CultureInfo.InvariantCulture)
                                    ? buffer[..written]
                                    : value.ToString(Constant.DateTimeFormat, CultureInfo.InvariantCulture));
    }
}

internal sealed class DateOnlyValueConverter : JsonConverter<DateOnly>
{
    public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw JsonReadHelper.UnexpectedToken(reader.TokenType, nameof(DateOnly));
        }
        var str = reader.GetString();
        if (DateOnly.TryParseExact(str, Constant.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
        {
            return result;
        }
        // 回退: ISO 8601 日期时间取其日期部分
        return reader.TryGetDateTime(out var dateTime) ? DateOnly.FromDateTime(dateTime) : throw JsonReadHelper.Invalid(str, nameof(DateOnly));
    }

    public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options)
    {
        Span<char> buffer = stackalloc char[16];
        writer.WriteStringValue(value.TryFormat(buffer, out var written, Constant.DateFormat, CultureInfo.InvariantCulture)
                                    ? buffer[..written]
                                    : value.ToString(Constant.DateFormat, CultureInfo.InvariantCulture));
    }
}

internal sealed class TimeOnlyValueConverter : JsonConverter<TimeOnly>
{
    public override TimeOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw JsonReadHelper.UnexpectedToken(reader.TokenType, nameof(TimeOnly));
        }
        var str = reader.GetString();
        if (TimeOnly.TryParseExact(str, Constant.TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
        {
            return result;
        }
        // 回退: 接受 "HH:mm"、"HH:mm:ss.fffffff" 等不变区域性格式
        return TimeOnly.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.None, out result) ? result : throw JsonReadHelper.Invalid(str, nameof(TimeOnly));
    }

    public override void Write(Utf8JsonWriter writer, TimeOnly value, JsonSerializerOptions options)
    {
        Span<char> buffer = stackalloc char[16];
        writer.WriteStringValue(value.TryFormat(buffer, out var written, Constant.TimeFormat, CultureInfo.InvariantCulture)
                                    ? buffer[..written]
                                    : value.ToString(Constant.TimeFormat, CultureInfo.InvariantCulture));
    }
}

internal sealed class DecimalValueConverter : JsonConverter<decimal>
{
    // 只允许符号、小数点与指数: NumberStyles.Number 会放行位置不受检查的千分位,"1,5" 会被解析为 15
    private const NumberStyles Styles = NumberStyles.Float;

    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number:
                return reader.TryGetDecimal(out var number) ? number : throw JsonReadHelper.Invalid(null, nameof(Decimal));
            case JsonTokenType.String:
            {
                var str = reader.GetString();
                return decimal.TryParse(str, Styles, CultureInfo.InvariantCulture, out var result) ? result : throw JsonReadHelper.Invalid(str, nameof(Decimal));
            }
            default:
                throw JsonReadHelper.UnexpectedToken(reader.TokenType, nameof(Decimal));
        }
    }

    // Emit as a real JSON number (culture-invariant), not a quoted, culture-dependent string.
    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

internal sealed class IntValueConverter : JsonConverter<int>
{
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number:
                return reader.TryGetInt32(out var number) ? number : throw JsonReadHelper.Invalid(null, nameof(Int32));
            case JsonTokenType.String:
            {
                var str = reader.GetString();
                return int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : throw JsonReadHelper.Invalid(str, nameof(Int32));
            }
            default:
                throw JsonReadHelper.UnexpectedToken(reader.TokenType, nameof(Int32));
        }
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

internal sealed class BoolValueConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.True:
            case JsonTokenType.False:
                return reader.GetBoolean();
            case JsonTokenType.Number:
                return reader.GetDouble() != 0;
            case JsonTokenType.String:
            {
                var str = reader.GetString()?.Trim();
                if (bool.TryParse(str, out var result))
                {
                    return result;
                }
                return str switch
                {
                    "1" => true,
                    "0" => false,
                    _   => throw JsonReadHelper.Invalid(str, nameof(Boolean))
                };
            }
            default:
                throw JsonReadHelper.UnexpectedToken(reader.TokenType, nameof(Boolean));
        }
    }

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);
}
