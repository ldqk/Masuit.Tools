using System;
using System.Collections.Generic;
using Masuit.Tools.Html;
using Newtonsoft.Json;
using Xunit;
using SystemTextJson = System.Text.Json.JsonSerializer;

namespace Masuit.Tools.Abstractions.Test.Html;

public class HtmlSanitizeAttributeTests
{
    private static readonly JsonSerializerSettings NewtonsoftSettings = new()
    {
        ContractResolver = new HtmlSanitizeContractResolver(),
        DateParseHandling = DateParseHandling.None
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_SanitizesOnlyMarkedPropertiesInNestedObjects(bool newtonsoft)
    {
        const string html = "<div id=\"x\"><script>alert(1)</script><p>Safe</p></div>";
        var json = SystemTextJson.Serialize(new Container
        {
            Items = [new Article { Content = html, Unmarked = html }, new Article { Content = null }]
        });

        var result = newtonsoft
            ? JsonConvert.DeserializeObject<Container>(json, NewtonsoftSettings)
            : SystemTextJson.Deserialize<Container>(json);

        Assert.Equal(html.HtmlSanitizerStandard(), result.Items[0].Content);
        Assert.DoesNotContain("<script", result.Items[0].Content);
        Assert.Equal(html, result.Items[0].Unmarked);
        Assert.Null(result.Items[1].Content);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Serialize_DoesNotSanitize(bool newtonsoft)
    {
        const string html = "<p onclick=\"alert(1)\">Test</p>";
        var article = new Article { Content = html };

        var json = newtonsoft
            ? JsonConvert.SerializeObject(article, NewtonsoftSettings)
            : SystemTextJson.Serialize(article);
        var document = SystemTextJson.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(json);

        Assert.Equal(html, document[nameof(Article.Content)].GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_SanitizesConstructorBoundProperty(bool newtonsoft)
    {
        const string html = "<p onclick=\"alert(1)\">Test</p>";
        var json = SystemTextJson.Serialize(new { Content = html });

        var result = newtonsoft
            ? JsonConvert.DeserializeObject<ConstructorArticle>(json, NewtonsoftSettings)
            : SystemTextJson.Deserialize<ConstructorArticle>(json);

        Assert.Equal(html.HtmlSanitizerStandard(), result.Content);
    }

    [Fact]
    public void Newtonsoft_RejectsAttributeOnNonStringProperty()
    {
        Assert.Throws<JsonSerializationException>(() => JsonConvert.DeserializeObject<InvalidArticle>("{}", NewtonsoftSettings));
    }

    [Fact]
    public void SystemTextJson_RejectsAttributeOnNonStringProperty()
    {
        Assert.Throws<InvalidOperationException>(() => SystemTextJson.Deserialize<InvalidArticle>("{}"));
    }

    [Fact]
    public void Newtonsoft_RejectsConflictingPropertyConverter()
    {
        Assert.Throws<JsonSerializationException>(() => JsonConvert.DeserializeObject<ConflictingArticle>("{}", NewtonsoftSettings));
    }

    [Fact]
    public void Newtonsoft_ReportsDateParsingConfiguration()
    {
        var settings = new JsonSerializerSettings { ContractResolver = new HtmlSanitizeContractResolver() };

        var error = Assert.Throws<JsonSerializationException>(() =>
            JsonConvert.DeserializeObject<Article>("{\"Content\":\"2024-01-01T00:00:00Z\"}", settings));
        Assert.Contains("DateParseHandling", error.Message);
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(false, "2024-01-01T00:00:00Z")]
    [InlineData(true, "2024-01-01T00:00:00Z")]
    public void Deserialize_PreservesPlainStrings(bool newtonsoft, string value)
    {
        var json = SystemTextJson.Serialize(new { Content = value });

        var result = newtonsoft
            ? JsonConvert.DeserializeObject<Article>(json, NewtonsoftSettings)
            : SystemTextJson.Deserialize<Article>(json);

        Assert.Equal(value, result.Content);
    }

    public class Container
    {
        public List<Article> Items { get; set; }
    }

    public class Article
    {
        [HtmlSanitize]
        public string Content { get; set; }

        public string Unmarked { get; set; }
    }

    public class ConstructorArticle(string content)
    {
        [HtmlSanitize]
        public string Content { get; } = content;
    }

    public class InvalidArticle
    {
        [HtmlSanitize]
        public int Content { get; set; }
    }

    public class ConflictingArticle
    {
        [HtmlSanitize]
        [JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))]
        public string Content { get; set; }
    }
}
