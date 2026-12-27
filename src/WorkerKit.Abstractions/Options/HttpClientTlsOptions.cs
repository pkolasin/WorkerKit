namespace WorkerKit.Abstractions.Options;

/// <summary>TLS trust, certificate pinning, and mutual TLS (mTLS) settings for an HTTP client.</summary>
public sealed class HttpClientTlsOptions
{
    /// <summary>Optional path to a custom or corporate CA certificate bundle in PEM format.</summary>
    public string? CaCertificatePath { get; set; }

    /// <summary>Optional path to a client certificate in PEM (.crt/.pem) or PKCS#12 (.pfx/.p12) format for mTLS.</summary>
    public string? ClientCertificatePath { get; set; }

    /// <summary>Optional path to the PEM private key matching <see cref="ClientCertificatePath"/> when using separate PEM files.</summary>
    public string? ClientCertificateKeyPath { get; set; }

    /// <summary>Optional password for an encrypted PKCS#12 file or encrypted PEM private key.</summary>
    public string? ClientCertificatePassword { get; set; }

    /// <summary>
    /// Optional SHA-256 server certificate thumbprints (hexadecimal, case-insensitive, colons and spaces ignored).
    /// When non-empty, the server leaf certificate must match one of the listed thumbprints.
    /// </summary>
    public List<string> PinnedServerThumbprints { get; set; } = new();

    /// <summary>
    /// When true, untrusted server certificates (such as self-signed development certificates) are accepted.
    /// </summary>
    /// <remarks>The initializer is <see langword="false"/>. Use only for local development or controlled appliances.</remarks>
    public bool AllowUntrustedServerCertificate { get; set; }
}
