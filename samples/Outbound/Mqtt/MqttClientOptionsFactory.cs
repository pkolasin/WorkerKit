using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using MQTTnet;

namespace WorkerKit.Samples.Outbound.Mqtt;

/// <summary>
/// Builds <see cref="MqttClientOptions"/> from an <see cref="MqttPublishTarget"/>, including TLS 1.2/1.3,
/// X.509 mTLS client certificates (PEM or PKCS#12), ALPN, and optional custom CA validation.
/// Dispose the returned <see cref="BuiltMqttClientOptions"/> after the MQTT client disconnects.
/// </summary>
public static class MqttClientOptionsFactory
{
    public static BuiltMqttClientOptions Build(MqttPublishTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var disposables = new List<IDisposable>();
        try
        {
            var builder = new MqttClientOptionsBuilder()
                .WithTcpServer(target.Host, target.Port)
                .WithClientId(target.ClientId);

            if (target.Username is not null)
            {
                builder.WithCredentials(target.Username, target.Password);
            }

            if (target.UseTls)
            {
                X509Certificate2? clientCertificate = null;
                if (target.ClientCertificatePath is not null)
                {
                    clientCertificate = LoadClientCertificate(target);
                    disposables.Add(clientCertificate);
                }

                X509Certificate2Collection? caCertificates = null;
                if (target.CaCertificatePath is not null)
                {
                    caCertificates = LoadCaCertificates(target.CaCertificatePath);
                    foreach (var caCert in caCertificates)
                    {
                        disposables.Add(caCert);
                    }
                }

                builder.WithTlsOptions(tls =>
                {
                    tls.UseTls(true);
                    tls.WithSslProtocols(SslProtocols.Tls12 | SslProtocols.Tls13);

                    if (clientCertificate is not null)
                    {
                        tls.WithClientCertificates([clientCertificate]);
                    }

                    if (target.AlpnProtocol is not null)
                    {
                        tls.WithApplicationProtocols([new SslApplicationProtocol(target.AlpnProtocol)]);
                    }

                    if (caCertificates is not null)
                    {
                        tls.WithCertificateValidationHandler(args =>
                            ValidateServerCertificate(args.Certificate, args.Chain, args.SslPolicyErrors, caCertificates));
                    }
                });
            }

            return new BuiltMqttClientOptions(builder.Build(), disposables);
        }
        catch
        {
            foreach (var disposable in disposables)
            {
                disposable.Dispose();
            }

            throw;
        }
    }

    internal static bool ValidateServerCertificate(
        X509Certificate? serverCertificate,
        X509Chain? receivedChain,
        SslPolicyErrors sslPolicyErrors,
        X509Certificate2Collection caCertificates)
    {
        if (serverCertificate is null)
        {
            return false;
        }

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

        using var loaded = X509CertificateLoader.LoadCertificate(serverCertificate.GetRawCertData());
        return chain.Build(loaded);
    }

    private static X509Certificate2 LoadClientCertificate(MqttPublishTarget target)
    {
        var certPath = target.ClientCertificatePath!;
        if (MqttOptionsValidator.IsPkcs12Path(certPath))
        {
            return X509CertificateLoader.LoadPkcs12FromFile(certPath, target.ClientCertificatePassword);
        }

        var pemCert = string.IsNullOrEmpty(target.ClientCertificatePassword)
            ? X509Certificate2.CreateFromPemFile(certPath, target.ClientKeyPath)
            : X509Certificate2.CreateFromEncryptedPemFile(certPath, target.ClientCertificatePassword, target.ClientKeyPath);

        if (!OperatingSystem.IsWindows())
        {
            return pemCert;
        }

        // Windows Schannel cannot use ephemeral CNG private keys returned directly by CreateFromPemFile.
        using (pemCert)
        {
            var pfxBytes = pemCert.Export(X509ContentType.Pkcs12);
            return X509CertificateLoader.LoadPkcs12(pfxBytes, password: null, X509KeyStorageFlags.DefaultKeySet);
        }
    }

    private static X509Certificate2Collection LoadCaCertificates(string caCertificatePath)
    {
        var collection = new X509Certificate2Collection();
        collection.ImportFromPemFile(caCertificatePath);
        if (collection.Count == 0)
        {
            collection.Add(X509CertificateLoader.LoadCertificateFromFile(caCertificatePath));
        }

        return collection;
    }
}

public sealed class BuiltMqttClientOptions(MqttClientOptions options, IReadOnlyList<IDisposable> disposables) : IDisposable
{
    public MqttClientOptions Options { get; } = options;

    public void Dispose()
    {
        foreach (var disposable in disposables)
        {
            disposable.Dispose();
        }
    }
}
