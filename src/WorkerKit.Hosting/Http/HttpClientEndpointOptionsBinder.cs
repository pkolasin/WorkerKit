using System.Globalization;
using WorkerKit.Abstractions.Options;

namespace WorkerKit.Hosting.Http;

internal static class HttpClientEndpointOptionsBinder
{
    internal static void Bind(IConfiguration section, HttpClientEndpointOptions target)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(target);

        if (section["BaseAddress"] is { } baseAddress)
        {
            target.BaseAddress = baseAddress;
        }

        if (section["UserAgent"] is { } userAgent)
        {
            target.UserAgent = userAgent;
        }

        if (TryGetBool(section, "AutomaticDecompression", out var autoDecompression))
        {
            target.AutomaticDecompression = autoDecompression;
        }

        BindResilience(section.GetSection("Resilience"), target.Resilience);
        BindAuth(section.GetSection("Auth"), target.Auth);
        BindTls(section.GetSection("Tls"), target.Tls);
    }

    private static void BindResilience(IConfigurationSection section, HttpResilienceOptions target)
    {
        if (TryGetBool(section, nameof(HttpResilienceOptions.Enabled), out var enabled))
        {
            target.Enabled = enabled;
        }

        if (TryGetBool(section, nameof(HttpResilienceOptions.RetryUnsafeMethods), out var retryUnsafe))
        {
            target.RetryUnsafeMethods = retryUnsafe;
        }

        if (TryGetInt(section, nameof(HttpResilienceOptions.MaxRetryAttempts), out var maxRetries))
        {
            target.MaxRetryAttempts = maxRetries;
        }

        if (TryGetInt(section, nameof(HttpResilienceOptions.RetryDelaySeconds), out var retryDelay))
        {
            target.RetryDelaySeconds = retryDelay;
        }

        if (TryGetInt(section, nameof(HttpResilienceOptions.AttemptTimeoutSeconds), out var attemptTimeout))
        {
            target.AttemptTimeoutSeconds = attemptTimeout;
        }

        if (TryGetInt(section, nameof(HttpResilienceOptions.TotalRequestTimeoutSeconds), out var totalTimeout))
        {
            target.TotalRequestTimeoutSeconds = totalTimeout;
        }

        if (TryGetInt(section, nameof(HttpResilienceOptions.CircuitBreakerSamplingSeconds), out var sampling))
        {
            target.CircuitBreakerSamplingSeconds = sampling;
        }

        if (TryGetDouble(section, nameof(HttpResilienceOptions.CircuitBreakerFailureRatio), out var failureRatio))
        {
            target.CircuitBreakerFailureRatio = failureRatio;
        }

        if (TryGetInt(section, nameof(HttpResilienceOptions.CircuitBreakerMinimumThroughput), out var minThroughput))
        {
            target.CircuitBreakerMinimumThroughput = minThroughput;
        }

        if (TryGetInt(section, nameof(HttpResilienceOptions.CircuitBreakerBreakDurationSeconds), out var breakDuration))
        {
            target.CircuitBreakerBreakDurationSeconds = breakDuration;
        }
    }

    private static void BindAuth(IConfigurationSection section, HttpClientAuthOptions target)
    {
        if (section[nameof(HttpClientAuthOptions.Scheme)] is { Length: > 0 } schemeText
            && Enum.TryParse<HttpClientAuthScheme>(schemeText.Trim(), ignoreCase: true, out var scheme))
        {
            target.Scheme = scheme;
        }

        if (section[nameof(HttpClientAuthOptions.Token)] is { } token)
        {
            target.Token = token;
        }

        if (section[nameof(HttpClientAuthOptions.Username)] is { } username)
        {
            target.Username = username;
        }

        if (section[nameof(HttpClientAuthOptions.Password)] is { } password)
        {
            target.Password = password;
        }

        if (section[nameof(HttpClientAuthOptions.HeaderName)] is { } headerName)
        {
            target.HeaderName = headerName;
        }

        if (section[nameof(HttpClientAuthOptions.ApiKey)] is { } apiKey)
        {
            target.ApiKey = apiKey;
        }

        var headersSection = section.GetSection(nameof(HttpClientAuthOptions.DefaultHeaders));
        foreach (var child in headersSection.GetChildren())
        {
            if (child.Value is not null)
            {
                target.DefaultHeaders[child.Key] = child.Value;
            }
        }
    }

    private static void BindTls(IConfigurationSection section, HttpClientTlsOptions target)
    {
        if (section[nameof(HttpClientTlsOptions.CaCertificatePath)] is { } caPath)
        {
            target.CaCertificatePath = caPath;
        }

        if (section[nameof(HttpClientTlsOptions.ClientCertificatePath)] is { } clientCertPath)
        {
            target.ClientCertificatePath = clientCertPath;
        }

        if (section[nameof(HttpClientTlsOptions.ClientCertificateKeyPath)] is { } clientKeyPath)
        {
            target.ClientCertificateKeyPath = clientKeyPath;
        }

        if (section[nameof(HttpClientTlsOptions.ClientCertificatePassword)] is { } clientPassword)
        {
            target.ClientCertificatePassword = clientPassword;
        }

        if (TryGetBool(section, nameof(HttpClientTlsOptions.AllowUntrustedServerCertificate), out var allowUntrusted))
        {
            target.AllowUntrustedServerCertificate = allowUntrusted;
        }

        var pinsSection = section.GetSection(nameof(HttpClientTlsOptions.PinnedServerThumbprints));
        var pins = pinsSection.GetChildren().Where(c => c.Value is not null).Select(c => c.Value!).ToList();
        if (pins.Count > 0)
        {
            target.PinnedServerThumbprints = pins;
        }
    }

    private static bool TryGetBool(IConfiguration section, string key, out bool value)
    {
        var raw = section[key];
        return bool.TryParse(raw, out value);
    }

    private static bool TryGetInt(IConfiguration section, string key, out int value)
    {
        var raw = section[key];
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryGetDouble(IConfiguration section, string key, out double value)
    {
        var raw = section[key];
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
