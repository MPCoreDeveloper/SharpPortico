using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;

namespace SharpPortico.Proxy;

/// <summary>
/// Registers the shared proxy infrastructure (HTTP client, key provider, cache, validator,
/// audit logger). Generated code calls <c>AddSharpPorticoProxyCore</c> from its type-safe
/// <c>AddSharpPortico{Service}Proxy</c> extension.
/// </summary>
public static class ProxyServiceCollectionExtensions
{
    /// <summary>Registers shared SharpPortico proxy services.</summary>
    public static IServiceCollection AddSharpPorticoProxyCore(this IServiceCollection services, ProxyOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        Validate(options);

        services.AddHttpClient();
        services.AddMemoryCache();

        services.AddSingleton(options);

        // Key provider: config-backed by default; replaced by the host for Key Vault.
        services.TryRegisterKeyProvider();

        // Cache: memory by default (singleton so generated proxies share it).
        services.AddSingleton<SharpPortico.Proxy.IProxyCache, SharpPortico.Proxy.MemoryProxyCache>();

        // Audit logger: ILogger-backed default (no-op when logging disabled).
        services.AddSingleton<SharpPortico.Proxy.IProxyAuditLogger, SharpPortico.Proxy.DefaultAuditLogger>();

        return services;
    }

    /// <summary>
    /// Refuses a configuration that would otherwise fail on the first proxied call, at registration instead.
    /// </summary>
    /// <remarks>
    /// Every value checked here is one the pipeline would use hours later, and each failure would arrive stripped of
    /// the configuration that caused it: an empty <c>BaseUrl</c> becomes a <see cref="UriFormatException"/> inside
    /// the first request, a blank header name becomes a <see cref="FormatException"/> in the first header write, and
    /// a negative TTL becomes an <see cref="ArgumentOutOfRangeException"/> in the first cache write. A host reading
    /// those has to find a startup typo through a stack trace taken from a request handler, which is the trade this
    /// method makes the other way around.
    /// </remarks>
    /// <param name="options">The options to check.</param>
    /// <exception cref="ArgumentException">A required value is missing or malformed.</exception>
    private static void Validate(ProxyOptions options)
    {
        // The scheme is part of the check, not a detail of it: on Unix a bare path - "/pets" - *is* an absolute URI,
        // because it parses as file:///pets. UriKind.Absolute alone therefore accepts a value no HTTP client can
        // dial, and it accepts it on Linux only, so the failure moved back to the first call on one platform. A
        // proxy talks to a REST endpoint, so http or https is what the value has to name.
        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var baseUri) || !IsHttp(baseUri))
        {
            throw new ArgumentException(
                $"SharpPortico proxy configuration: BaseUrl must be an absolute http or https URI, but is '{options.BaseUrl}'.",
                nameof(options));
        }

        // Each message names the property rather than the parameter, because the property is what a host reads in
        // its own startup code - while the exception's ParamName stays the parameter this method received, which is
        // what a caller catching it can act on. The first complaint wins: a host fixing one typo at a time is how
        // configuration errors are actually resolved.
        var blanks = new[]
        {
            Blank(options.ApiKeyHeaderName, nameof(ProxyOptions.ApiKeyHeaderName)),
            Blank(options.ClientKeyHeaderName, nameof(ProxyOptions.ClientKeyHeaderName)),
            Blank(options.BypassCacheMetadataKey, nameof(ProxyOptions.BypassCacheMetadataKey)),
        };

        if (blanks.FirstOrDefault(static message => message is not null) is { } blank)
        {
            throw new ArgumentException(blank, nameof(options));
        }

        if (options.CacheTtl < TimeSpan.Zero)
        {
            throw new ArgumentException(
                $"SharpPortico proxy configuration: CacheTtl cannot be negative, but is '{options.CacheTtl}'. "
                + "Use zero to disable caching.",
                nameof(options));
        }
    }

    /// <summary>The complaint a blank name deserves, or <see langword="null"/> when it is usable.</summary>
    /// <param name="value">The configured name.</param>
    /// <param name="property">The property it came from, which the message names.</param>
    /// <returns>The message, or <see langword="null"/>.</returns>
    private static string? Blank(string value, string property)
        => string.IsNullOrWhiteSpace(value)
            ? $"SharpPortico proxy configuration: {property} must name a header or a metadata key, but is blank."
            : null;

    /// <summary>True when the URI names an HTTP endpoint, which is the only kind a REST proxy can dial.</summary>
    /// <param name="uri">The parsed base URL.</param>
    /// <returns>Whether the scheme is <c>http</c> or <c>https</c>.</returns>
    private static bool IsHttp(Uri uri)
        => string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    /// <summary>Registers a config-backed key provider when none is registered yet.</summary>
    public static IServiceCollection AddSharpPorticoKeyProvider(this IServiceCollection services,
        Func<string?, string?> keyResolver)
    {
        ArgumentNullException.ThrowIfNull(keyResolver);
        services.AddSingleton<SharpPortico.Proxy.IKeyProvider>(_ => new DelegateKeyProvider(keyResolver));
        return services;
    }

    /// <summary>Registers a ULID client-key validator from an allowed-keys enumerable.</summary>
    public static IServiceCollection AddSharpPorticoClientKeys(this IServiceCollection services,
        IEnumerable<string> allowedKeys, Func<string?, bool>? customValidate = null)
    {
        ArgumentNullException.ThrowIfNull(allowedKeys);
        services.AddSingleton<SharpPortico.Proxy.IClientKeyValidator>(_ =>
            new UlidClientKeyValidator(allowedKeys, customValidate));
        return services;
    }

    private static void TryRegisterKeyProvider(this IServiceCollection services)
    {
        // Config-backed key provider registered lazily; hosts may override it
        // later via AddSharpPorticoKeyProvider.
        services.AddSingleton<SharpPortico.Proxy.IKeyProvider>(sp =>
        {
            var config = sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>();
            return config is not null
                ? new SharpPortico.Proxy.ConfigurationKeyProvider(config)
                : new SharpPortico.Proxy.DelegateKeyProvider(_ => null);
        });
    }
}