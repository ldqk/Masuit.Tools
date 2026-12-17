using System.Net;
using Xunit;

namespace Masuit.Tools.Abstractions.Test.Extensions.BaseType;

public class IPAddressExtensionsTest
{
    [Fact]
    public void Can_IsPrivateIP()
    {
        Assert.True(IPAddress.Parse("192.168.31.13").IsPrivateIP());
    }

    [Theory]
    [InlineData("0.0.0.0", true)]
    [InlineData("0.255.255.255", true)]
    [InlineData("1.0.0.0", false)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("172.15.255.255", false)]
    [InlineData("172.16.0.0", true)]
    [InlineData("172.17.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.32.0.0", false)]
    [InlineData("198.18.0.0", true)]
    [InlineData("198.19.255.255", true)]
    [InlineData("198.20.0.0", false)]
    public void IsPrivateIP_ClassifiesNonPublicAddresses(string address, bool expected)
    {
        Assert.Equal(expected, IPAddress.Parse(address).IsPrivateIP());
    }
}