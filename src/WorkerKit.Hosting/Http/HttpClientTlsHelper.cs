using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WorkerKit.Abstractions.Options;

namespace WorkerKit.Hosting.Http;

internal static class HttpClientTlsHelper
{
    internal static bool HasCustomTls(HttpClientTlsOptions? tls)
    {
        if (tls is null)
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(tls.CaCertificatePath)
            || !string.IsNullOrWhiteSpace(tls.ClientCertificatePath)
            || tls.PinnedServerThumbprints.Count > 0
            || tls.AllowUntrustedServerCertificate;
    }

    internal static SocketsHttpHandler CreatePrimaryHandler(
        HttpClientEndpointOptions options,
        ILogger? logger,
        string clientName)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(options.Resilience.AttemptTimeoutSeconds),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ResponseDrainTimeout = TimeSpan.FromSeconds(2),
            AutomaticDecompression = options.AutomaticDecompression
                ? DecompressionMethods.All
                : DecompressionMethods.None,
        };

        ConfigureTls(handler, options.Tls, logger, clientName);
        return handler;
    }

    internal static void ConfigureTls(
        SocketsHttpHandler handler,
        HttpClientTlsOptions? tls,
        ILogger? logger,
        string clientName)
    {
        if (!HasCustomTls(tls))
        {
            return;
        }

        var settings = tls!;
        X509Certificate2Collection? caCertificates = null;
        if (!string.IsNullOrWhiteSpace(settings.CaCertificatePath))
        {
            caCertificates = LoadCaCertificates(settings.CaCertificatePath.Trim());
        }

        if (!string.IsNullOrWhiteSpace(settings.ClientCertificatePath))
        {
            var clientCert = LoadClientCertificate(
                settings.ClientCertificatePath.Trim(),
                string.IsNullOrWhiteSpace(settings.ClientCertificateKeyPath) ? null : settings.ClientCertificateKeyPath.Trim(),
                settings.ClientCertificatePassword);
            handler.SslOptions.ClientCertificates ??= new X509Certificate2Collection();
            handler.SslOptions.ClientCertificates.Add(clientCert);
        }

        HashSet<string>? pinnedThumbprints = null;
        if (settings.PinnedServerThumbprints.Count > 0)
        {
            pinnedThumbprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in settings.PinnedServerThumbprints)
            {
                if (TryNormalizeThumbprint(raw, out var normalized))
                {
                    pinnedThumbprints.Add(normalized);
                }
            }
        }

        if (settings.AllowUntrustedServerCertificate)
        {
            logger?.LogWarning(
                "HTTP client '{ClientName}' is configured with AllowUntrustedServerCertificate=true. Server certificate trust validation is disabled.",
                clientName);
        }

        if (caCertificates is not null || pinnedThumbprints is not null || settings.AllowUntrustedServerCertificate)
        {
            var allowUntrusted = settings.AllowUntrustedServerCertificate;
            handler.SslOptions.RemoteCertificateValidationCallback = (_, serverCertificate, receivedChain, sslPolicyErrors) =>
                ValidateServerCertificate(
                    serverCertificate,
                    receivedChain,
                    sslPolicyErrors,
                    caCertificates,
                    pinnedThumbprints,
                    allowUntrusted);
        }
    }

    internal static bool ValidateServerCertificate(
        X509Certificate? serverCertificate,
        X509Chain? receivedChain,
        SslPolicyErrors sslPolicyErrors,
        X509Certificate2Collection? caCertificates,
        IReadOnlySet<string>? pinnedThumbprints,
        bool allowUntrusted)
    {
        if (serverCertificate is null)
        {
            return false;
        }

        if (pinnedThumbprints is not null && pinnedThumbprints.Count > 0)
        {
            var thumbprint = GetSha256Thumbprint(serverCertificate);
            if (!pinnedThumbprints.Contains(thumbprint))
            {
                return false;
            }
        }

        if (allowUntrusted)
        {
            return true;
        }

        if (caCertificates is not null)
        {
            return ValidateWithCustomCa(serverCertificate, receivedChain, sslPolicyErrors, caCertificates);
        }

        if (pinnedThumbprints is not null && pinnedThumbprints.Count > 0)
        {
            // When pinning a leaf certificate without a custom CA, still reject hostname mismatch.
            return (sslPolicyErrors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None;
        }

        return sslPolicyErrors == SslPolicyErrors.None;
    }

    internal static string GetSha256Thumbprint(X509Certificate certificate)
    {
        if (certificate is X509Certificate2 cert2)
        {
            return cert2.GetCertHashString(HashAlgorithmName.SHA256);
        }

        return Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
    }

    internal static bool TryNormalizeThumbprint(string? raw, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var buffer = new char[64];
        var length = 0;
        foreach (var ch in raw)
        {
            if (ch is ':' or ' ' or '	' or '-')
            {
                continue;
            }

            if (!char.IsAsciiHexDigit(ch) || length >= buffer.Length)
            {
                return false;
            }

            buffer[length++] = char.ToUpperInvariant(ch);
        }

        if (length != 64)
        {
            return false;
        }

        normalized = new string(buffer, 0, length);
        return true;
    }

    internal static bool IsPkcs12Path(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".pfx", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".p12", StringComparison.OrdinalIgnoreCase);
    }

    internal static X509Certificate2Collection LoadCaCertificates(string caCertificatePath)
    {
        var collection = new X509Certificate2Collection();
        collection.ImportFromPemFile(caCertificatePath);
        if (collection.Count == 0)
        {
#if NET9_0_OR_GREATER
            collection.Add(X509CertificateLoader.LoadCertificateFromFile(caCertificatePath));
#else
            collection.Add(new X509Certificate2(caCertificatePath));
#endif
        }

        return collection;
    }

    internal static X509Certificate2 LoadClientCertificate(string certPath, string? keyPath, string? password)
    {
        X509Certificate2 certificate;
        if (IsPkcs12Path(certPath))
        {
#if NET9_0_OR_GREATER
            certificate = X509CertificateLoader.LoadPkcs12FromFile(certPath, password);
#else
            certificate = new X509Certificate2(certPath, password);
#endif
        }
        else
        {
            var pemCert = string.IsNullOrEmpty(password)
                ? X509Certificate2.CreateFromPemFile(certPath, keyPath)
                : X509Certificate2.CreateFromEncryptedPemFile(certPath, password, keyPath);

            if (OperatingSystem.IsWindows())
            {
                using (pemCert)
                {
                    var pfxBytes = pemCert.Export(X509ContentType.Pkcs12);
#if NET9_0_OR_GREATER
                    certificate = X509CertificateLoader.LoadPkcs12(pfxBytes, password: null, X509KeyStorageFlags.DefaultKeySet);
#else
                    certificate = new X509Certificate2(pfxBytes, (string?)null, X509KeyStorageFlags.DefaultKeySet);
#endif
                }
            }
            else
            {
                certificate = pemCert;
            }
        }

        if (!certificate.HasPrivateKey)
        {
            certificate.Dispose();
            throw new CryptographicException("Client certificate does not contain a private key.");
        }

        return certificate;
    }

    private static bool ValidateWithCustomCa(
        X509Certificate serverCertificate,
        X509Chain? receivedChain,
        SslPolicyErrors sslPolicyErrors,
        X509Certificate2Collection caCertificates)
    {
        if ((sslPolicyErrors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
        {
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(caCertificates);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (receivedChain is not null)
        {
            foreach (var element in receivedChain.ChainElements)
            {
                chain.ChainPolicy.ExtraStore.Add(element.Certificate);
            }
        }

        if (serverCertificate is X509Certificate2 cert2)
        {
            return chain.Build(cert2);
        }

#if NET9_0_OR_GREATER
        using var loaded = X509CertificateLoader.LoadCertificate(serverCertificate.GetRawCertData());
#else
        using var loaded = new X509Certificate2(serverCertificate.GetRawCertData());
#endif
        return chain.Build(loaded);
    }
}
