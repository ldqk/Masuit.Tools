using Masuit.Tools.Systems;
using Newtonsoft.Json;
using Xunit;

namespace Masuit.Tools.Abstractions.Test.Systems;

public class ContractResolverSecurityTests
{
    [Fact]
    public void FallbackPropertyAlias_ShouldRespectDeserializeIgnore()
    {
        var resolver = new FallbackJsonPropertyResolver()
            .DeserializeIgnore(typeof(FallbackModel), "Secret");
        var settings = new JsonSerializerSettings { ContractResolver = resolver };

        var model = JsonConvert.DeserializeObject<FallbackModel>("{\"oldSecret\":\"attacker-value\"}", settings);

        Assert.Null(model.Secret);
    }

    [Fact]
    public void DeserializeOnlyResolver_ShouldNotSerializeIgnoredReadOnlyProperties()
    {
        var model = new ReadOnlyModel();
        var settings = new JsonSerializerSettings { ContractResolver = new DeserializeOnlyContractResolver() };

        var json = JsonConvert.SerializeObject(model, settings);

        Assert.DoesNotContain("SerializedSecret", json);
        Assert.DoesNotContain("DeserializeOnlySecret", json);
    }

    private sealed class FallbackModel
    {
        [FallbackJsonProperty("secret", "oldSecret")]
        public string Secret { get; set; }
    }

    private sealed class ReadOnlyModel
    {
        [SerializeIgnore]
        public string SerializedSecret => "secret";

        [DeserializeOnlyJsonProperty]
        public string DeserializeOnlySecret => "secret";
    }
}
