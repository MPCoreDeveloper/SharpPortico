using System;
using Microsoft.Extensions.DependencyInjection;
using SharpPortico.Proxy;
using Xunit;

namespace SharpPortico.Tests;

/// <summary>
/// The point where a host wires the proxy core up. A configuration mistake is refused there, naming the property
/// that carries it, instead of surfacing as a UriFormatException inside the first proxied call.
/// </summary>
/// <remarks>
/// The values checked are the ones the pipeline would use much later and report without context: an empty
/// <c>BaseUrl</c>, a blank header name, a negative cache TTL. Registration is the only moment they can be named.
/// </remarks>
public class ProxyRegistrationTests
{
    [Fact]
    public void A_Complete_Configuration_Registers_The_Proxy_Core()
    {
        var services = new ServiceCollection();

        services.AddSharpPorticoProxyCore(new ProxyOptions { BaseUrl = "https://legacy.example" });

        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetService<IProxyCache>());
    }

    /// <summary>Anything that is not an absolute http(s) URI is a configuration error, not an empty default.</summary>
    /// <remarks>
    /// <c>/pets</c> is in this list because of what it is on Unix: a leading slash makes it an absolute URI there
    /// (it parses as <c>file:///pets</c>), so a check for <see cref="UriKind.Absolute"/> alone accepts it on Linux
    /// and rejects it on Windows. That is the CI failure that added the scheme to the rule, and the reason this
    /// data set carries a path and a non-HTTP scheme rather than a handful of empty strings.
    /// </remarks>
    /// <param name="baseUrl">The value a host might have passed.</param>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/pets")]
    [InlineData("legacy.example")]
    [InlineData("file:///tmp/pets")]
    [InlineData("ftp://legacy.example")]
    public void A_Base_Url_That_Is_Not_An_Absolute_Uri_Is_Refused_At_Registration(string baseUrl)
    {
        var services = new ServiceCollection();

        var error = Assert.Throws<ArgumentException>(
            () => services.AddSharpPorticoProxyCore(new ProxyOptions { BaseUrl = baseUrl }));

        Assert.Contains("BaseUrl", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Blank_Header_Name_Is_Refused_At_Registration()
    {
        var services = new ServiceCollection();

        var error = Assert.Throws<ArgumentException>(() => services.AddSharpPorticoProxyCore(
            new ProxyOptions { BaseUrl = "https://legacy.example", ApiKeyHeaderName = " " }));

        Assert.Contains("ApiKeyHeaderName", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Negative_Cache_Ttl_Is_Refused_At_Registration()
    {
        var services = new ServiceCollection();

        var error = Assert.Throws<ArgumentException>(() => services.AddSharpPorticoProxyCore(
            new ProxyOptions { BaseUrl = "https://legacy.example", CacheTtl = TimeSpan.FromSeconds(-1) }));

        Assert.Contains("CacheTtl", error.Message, StringComparison.Ordinal);
    }
}
