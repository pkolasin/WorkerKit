using System.Security.Cryptography;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Http;

namespace WorkerKit.Hosting.Validation;

/// <summary>
/// Checks <see cref="HttpClientEndpointOptions.BaseAddress"/>, <see cref="HttpClientEndpointOptions.Auth"/>,
/// <see cref="HttpClientEndpointOptions.Tls"/>, and <see cref="HttpClientEndpointOptions.Resilience"/>
/// for <typeparamref name="TOptions"/>.
/// </summary>
/// <typeparam name="TOptions">Endpoint options type.</typeparam>
public sealed class HttpClientEndpointOptionsValidator<TOptions> : IValidateOptions<TOptions>
    where TOptions : HttpClientEndpointOptions
{
    private readonly bool _requireBaseAddress;

    /// <summary>
    /// Creates a validator that requires <see cref="HttpClientEndpointOptions.BaseAddress"/>.
    /// </summary>
    public HttpClientEndpointOptionsValidator()
        : this(requireBaseAddress: true)
    {
    }

    /// <summary>
    /// Creates a validator that optionally requires <see cref="HttpClientEndpointOptions.BaseAddress"/>.
    /// </summary>
    /// <param name="requireBaseAddress">
    /// When true, a null, empty, or white-space base address fails validation.
    /// When false, an omitted base address succeeds and a provided value must still be an absolute http or https URI.
    /// </param>
    public HttpClientEndpointOptionsValidator(bool requireBaseAddress)
    {
        _requireBaseAddress = requireBaseAddress;
    }

    /// <summary>
    /// Validates <see cref="HttpClientEndpointOptions.BaseAddress"/>, <see cref="HttpClientEndpointOptions.Auth"/>,
    /// <see cref="HttpClientEndpointOptions.Tls"/>, and <see cref="HttpClientEndpointOptions.Resilience"/>.
    /// </summary>
    /// <param name="name">Named-options name, included in messages when non-empty.</param>
    /// <param name="options">Options to check.</param>
    /// <returns>Success, or the collected failures.</returns>
    public ValidateOptionsResult Validate(string? name, TOptions options)
    {
        var prefix = string.IsNullOrWhiteSpace(name)
            ? typeof(TOptions).Name
            : $"{typeof(TOptions).Name} ({name})";

        var failures = new List<string>();
        if (string.IsNullOrWhiteSpace(options.BaseAddress))
        {
            if (_requireBaseAddress)
            {
                failures.Add($"{prefix}: BaseAddress is required.");
            }
        }
        else if (!IsHttpUri(options.BaseAddress))
        {
            failures.Add($"{prefix}: BaseAddress must be an absolute http or https URI.");
        }

        ValidateAuth(options.Auth, prefix, failures);
        ValidateTls(options.Tls, prefix, failures);
        failures.AddRange(HttpResilienceRules.Evaluate(options.Resilience, $"{prefix}:Resilience"));

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    private static void ValidateAuth(HttpClientAuthOptions? auth, string prefix, List<string> failures)
    {
        if (auth is null)
        {
            return;
        }

        if (!Enum.IsDefined(auth.Scheme))
        {
            failures.Add($"{prefix}:Auth: Scheme '{auth.Scheme}' is not a valid HttpClientAuthScheme.");
        }
        else
        {
            switch (auth.Scheme)
            {
                case HttpClientAuthScheme.Bearer:
                    if (string.IsNullOrWhiteSpace(auth.Token))
                    {
                        failures.Add($"{prefix}:Auth: Token is required when Scheme is Bearer.");
                    }

                    break;

                case HttpClientAuthScheme.Basic:
                    if (string.IsNullOrWhiteSpace(auth.Username))
                    {
                        failures.Add($"{prefix}:Auth: Username is required when Scheme is Basic.");
                    }

                    if (string.IsNullOrWhiteSpace(auth.Password))
                    {
                        failures.Add($"{prefix}:Auth: Password is required when Scheme is Basic.");
                    }

                    break;

                case HttpClientAuthScheme.ApiKey:
                    if (string.IsNullOrWhiteSpace(auth.HeaderName))
                    {
                        failures.Add($"{prefix}:Auth: HeaderName is required when Scheme is ApiKey.");
                    }

                    if (string.IsNullOrWhiteSpace(auth.ApiKey))
                    {
                        failures.Add($"{prefix}:Auth: ApiKey is required when Scheme is ApiKey.");
                    }

                    break;
            }
        }

        if (auth.DefaultHeaders is not null)
        {
            foreach (var key in auth.DefaultHeaders.Keys)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    failures.Add($"{prefix}:Auth: DefaultHeaders cannot contain an empty or whitespace header name.");
                    break;
                }
            }
        }
    }

    private static void ValidateTls(HttpClientTlsOptions? tls, string prefix, List<string> failures)
    {
        if (tls is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(tls.CaCertificatePath))
        {
            var caPath = tls.CaCertificatePath.Trim();
            if (!File.Exists(caPath))
            {
                failures.Add($"{prefix}:Tls: CaCertificatePath file was not found.");
            }
            else
            {
                try
                {
                    var certs = HttpClientTlsHelper.LoadCaCertificates(caPath);
                    try
                    {
                        if (certs.Count == 0)
                        {
                            failures.Add($"{prefix}:Tls: CaCertificatePath did not contain any valid certificates.");
                        }
                    }
                    finally
                    {
                        foreach (var cert in certs)
                        {
                            cert.Dispose();
                        }
                    }
                }
                catch (Exception ex) when (ex is CryptographicException or ArgumentException or IOException)
                {
                    failures.Add($"{prefix}:Tls: CaCertificatePath could not be loaded as a valid certificate bundle.");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(tls.ClientCertificateKeyPath)
            && string.IsNullOrWhiteSpace(tls.ClientCertificatePath))
        {
            failures.Add($"{prefix}:Tls: ClientCertificatePath is required when ClientCertificateKeyPath is set.");
        }

        if (!string.IsNullOrWhiteSpace(tls.ClientCertificatePath))
        {
            var certPath = tls.ClientCertificatePath.Trim();
            var keyPath = string.IsNullOrWhiteSpace(tls.ClientCertificateKeyPath)
                ? null
                : tls.ClientCertificateKeyPath.Trim();

            var filesExist = true;
            if (!File.Exists(certPath))
            {
                failures.Add($"{prefix}:Tls: ClientCertificatePath file was not found.");
                filesExist = false;
            }

            if (keyPath is not null && !File.Exists(keyPath))
            {
                failures.Add($"{prefix}:Tls: ClientCertificateKeyPath file was not found.");
                filesExist = false;
            }

            if (filesExist)
            {
                try
                {
                    using var clientCert = HttpClientTlsHelper.LoadClientCertificate(certPath, keyPath, tls.ClientCertificatePassword);
                }
                catch (Exception ex) when (ex is CryptographicException or ArgumentException or IOException)
                {
                    failures.Add($"{prefix}:Tls: ClientCertificatePath could not be loaded with a valid private key.");
                }
            }
        }

        if (tls.PinnedServerThumbprints is not null)
        {
            foreach (var pin in tls.PinnedServerThumbprints)
            {
                if (!HttpClientTlsHelper.TryNormalizeThumbprint(pin, out _))
                {
                    failures.Add($"{prefix}:Tls: PinnedServerThumbprints must contain valid 64-character SHA-256 hexadecimal thumbprints.");
                    break;
                }
            }
        }
    }

    private static bool IsHttpUri(string value)
    {
        return Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}
