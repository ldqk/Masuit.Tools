using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Masuit.Tools.Html;

/// <summary>
/// 在反序列化字符串属性时使用标准 HTML 净化器。
/// Newtonsoft.Json 需要配置 <see cref="HtmlSanitizeContractResolver"/>。
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class HtmlSanitizeAttribute() : JsonConverterAttribute(typeof(HtmlSanitizeJsonConverter));

/// <summary>
/// System.Text.Json 的 HTML 净化转换器。
/// </summary>
public sealed class HtmlSanitizeJsonConverter : JsonConverter<string>
{
    /// <inheritdoc />
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.GetString()?.HtmlSanitizerStandard();
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value);
    }
}
