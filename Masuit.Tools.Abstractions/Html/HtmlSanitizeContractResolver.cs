using System;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace Masuit.Tools.Html;

/// <summary>
/// 为 Newtonsoft.Json 反序列化启用 <see cref="HtmlSanitizeAttribute"/>。
/// 配置 JsonSerializerSettings.DateParseHandling 为 None 以保留日期格式的字符串。
/// </summary>
public class HtmlSanitizeContractResolver : DefaultContractResolver
{
    /// <inheritdoc />
    protected override JsonProperty CreateProperty(MemberInfo member, MemberSerialization memberSerialization)
    {
        var property = base.CreateProperty(member, memberSerialization);
        if (member.IsDefined(typeof(HtmlSanitizeAttribute), true))
        {
            if (property.PropertyType != typeof(string))
            {
                throw new JsonSerializationException($"{nameof(HtmlSanitizeAttribute)} can only be applied to string properties: {member.DeclaringType}.{member.Name}.");
            }

            if (property.Converter != null)
            {
                throw new JsonSerializationException($"{nameof(HtmlSanitizeAttribute)} cannot be combined with another Newtonsoft.Json converter: {member.DeclaringType}.{member.Name}.");
            }

            property.Converter = new NewtonsoftHtmlSanitizeConverter();
        }

        return property;
    }

    private sealed class NewtonsoftHtmlSanitizeConverter : JsonConverter<string>
    {
        public override bool CanWrite => false;

        public override string ReadJson(JsonReader reader, Type objectType, string existingValue, bool hasExistingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null)
            {
                return null;
            }

            if (reader.TokenType != JsonToken.String)
            {
                if (reader.TokenType == JsonToken.Date)
                {
                    throw new JsonSerializationException("Set DateParseHandling to None when using HtmlSanitizeContractResolver to preserve date-like strings.");
                }

                throw new JsonSerializationException($"Expected a string when sanitizing HTML, but found {reader.TokenType}.");
            }

            return ((string)reader.Value).HtmlSanitizerStandard();
        }

        public override void WriteJson(JsonWriter writer, string value, JsonSerializer serializer)
        {
            throw new NotSupportedException();
        }
    }
}
