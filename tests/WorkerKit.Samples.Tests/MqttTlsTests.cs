using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MQTTnet;
using WorkerKit.Abstractions.Security;
using WorkerKit.Samples.Outbound.Mqtt;

namespace WorkerKit.Samples.Tests;

public sealed class MqttTlsTests
{
    private readonly MqttOptionsValidator validator = new();

    [Fact]
    public void Secret_key_rules_mask_mqtt_passwords_and_secrets()
    {
        Assert.True(SecretKeyRules.IsSecret("Mqtt:ClientCertificatePassword"));
        Assert.True(SecretKeyRules.IsSecret("Mqtt:DeviceSecret"));
        Assert.True(SecretKeyRules.IsSecret("Mqtt:Password"));
    }

    [Fact]
    public void Validator_accepts_default_mosquitto_options()
    {
        var result = validator.Validate(null, new MqttOptions());
        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validator_rejects_unknown_provider_and_missing_host()
    {
        var result = validator.Validate(null, new MqttOptions
        {
            Provider = "UnknownBroker",
            Host = "",
        });

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, failure => failure.Contains("Mqtt:Host", StringComparison.Ordinal));
        Assert.Contains(result.Failures!, failure => failure.Contains("AwsIoTCore", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_rejects_mosquitto_tls_options_when_use_tls_is_false()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var caPath = Path.Combine(tempDir, "ca.pem");
            File.WriteAllText(caPath, "placeholder");

            var result = validator.Validate(null, new MqttOptions
            {
                Provider = MqttOptions.Mosquitto,
                Host = "localhost",
                Port = 1883,
                UseTls = false,
                ClientId = "workerkit-sample",
                Topic = "workerkit/samples/outbound",
                CaCertificatePath = caPath,
                AlpnProtocol = "mqtt",
            });

            Assert.True(result.Failed);
            Assert.Contains(result.Failures!, failure => failure.Contains("Mqtt:UseTls must be true", StringComparison.Ordinal));
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void Validator_validates_aws_iot_core_pem_and_pfx_configurations()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var certPath = Path.Combine(tempDir, "device.pem.crt");
            var keyPath = Path.Combine(tempDir, "device.pem.key");
            var pfxPath = Path.Combine(tempDir, "device.pfx");
            var caPath = Path.Combine(tempDir, "AmazonRootCA1.pem");
            File.WriteAllText(certPath, "cert");
            File.WriteAllText(keyPath, "key");
            File.WriteAllText(pfxPath, "pfx");
            File.WriteAllText(caPath, "ca");

            var validPem = validator.Validate(null, new MqttOptions
            {
                Provider = MqttOptions.AwsIoTCore,
                Host = "abc123-ats.iot.eu-central-1.amazonaws.com",
                Port = 8883,
                ClientId = "thing-1",
                Topic = "telemetry/thing-1",
                ClientCertificatePath = certPath,
                ClientKeyPath = keyPath,
                CaCertificatePath = caPath,
            });
            Assert.True(validPem.Succeeded);

            var validPfx = validator.Validate(null, new MqttOptions
            {
                Provider = MqttOptions.AwsIoTCore,
                Host = "abc123-ats.iot.eu-central-1.amazonaws.com",
                Port = 443,
                ClientId = "thing-1",
                Topic = "telemetry/thing-1",
                ClientCertificatePath = pfxPath,
            });
            Assert.True(validPfx.Succeeded);

            var missingKeyForPem = validator.Validate(null, new MqttOptions
            {
                Provider = MqttOptions.AwsIoTCore,
                Host = "abc123-ats.iot.eu-central-1.amazonaws.com",
                Port = 8883,
                ClientId = "thing-1",
                Topic = "telemetry/thing-1",
                ClientCertificatePath = certPath,
            });
            Assert.True(missingKeyForPem.Failed);
            Assert.Contains(missingKeyForPem.Failures!, failure => failure.Contains("Mqtt:ClientKeyPath", StringComparison.Ordinal));

            var missingFields = validator.Validate(null, new MqttOptions
            {
                Provider = MqttOptions.AwsIoTCore,
                Host = "abc123-ats.iot.eu-central-1.amazonaws.com",
                Port = 8883,
                ClientId = "",
                Topic = "",
                ClientCertificatePath = "",
            });
            Assert.True(missingFields.Failed);
            Assert.Contains(missingFields.Failures!, failure => failure.Contains("Mqtt:ClientId", StringComparison.Ordinal));
            Assert.Contains(missingFields.Failures!, failure => failure.Contains("Mqtt:Topic", StringComparison.Ordinal));
            Assert.Contains(missingFields.Failures!, failure => failure.Contains("Mqtt:ClientCertificatePath", StringComparison.Ordinal));
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void Validator_validates_azure_iot_hub_sas_and_x509_configurations()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var pfxPath = Path.Combine(tempDir, "device.pfx");
            var pemCertPath = Path.Combine(tempDir, "device.pem");
            var pemKeyPath = Path.Combine(tempDir, "device.key");
            File.WriteAllText(pfxPath, "pfx");
            File.WriteAllText(pemCertPath, "cert");
            File.WriteAllText(pemKeyPath, "key");

            Assert.True(validator.Validate(null, new MqttOptions
            {
                Provider = MqttOptions.AzureIoTHub,
                Host = "contoso.azure-devices.net",
                Port = 8883,
                DeviceId = "device-sas",
                DeviceSecret = "dGVzdC1kZXZpY2Uta2V5",
            }).Succeeded);

            Assert.True(validator.Validate(null, new MqttOptions
            {
                Provider = MqttOptions.AzureIoTHub,
                Host = "contoso.azure-devices.net",
                Port = 8883,
                DeviceId = "device-x509",
                ClientCertificatePath = pfxPath,
            }).Succeeded);

            Assert.True(validator.Validate(null, new MqttOptions
            {
                Provider = MqttOptions.AzureIoTHub,
                Host = "contoso.azure-devices.net",
                Port = 8883,
                DeviceId = "device-x509",
                ClientCertificatePath = pemCertPath,
                ClientKeyPath = pemKeyPath,
            }).Succeeded);

            var neitherAuth = validator.Validate(null, new MqttOptions
            {
                Provider = MqttOptions.AzureIoTHub,
                Host = "contoso.azure-devices.net",
                Port = 8883,
                DeviceId = "device-none",
            });
            Assert.True(neitherAuth.Failed);

            var bothAuth = validator.Validate(null, new MqttOptions
            {
                Provider = MqttOptions.AzureIoTHub,
                Host = "contoso.azure-devices.net",
                Port = 8883,
                DeviceId = "device-both",
                DeviceSecret = "dGVzdC1kZXZpY2Uta2V5",
                ClientCertificatePath = pfxPath,
            });
            Assert.True(bothAuth.Failed);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void Validator_rejects_missing_files_and_orphan_client_key()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var missingCert = Path.Combine(tempDir, "missing.crt");
            var missingKey = Path.Combine(tempDir, "missing.key");
            var missingCa = Path.Combine(tempDir, "missing-ca.pem");

            var missingFiles = validator.Validate(null, new MqttOptions
            {
                Provider = MqttOptions.AwsIoTCore,
                Host = "abc123-ats.iot.eu-central-1.amazonaws.com",
                Port = 8883,
                ClientId = "thing-1",
                Topic = "telemetry/thing-1",
                ClientCertificatePath = missingCert,
                ClientKeyPath = missingKey,
                CaCertificatePath = missingCa,
            });
            Assert.True(missingFiles.Failed);
            Assert.Contains(missingFiles.Failures!, failure => failure.Contains("ClientCertificatePath file does not exist", StringComparison.Ordinal));
            Assert.Contains(missingFiles.Failures!, failure => failure.Contains("ClientKeyPath file does not exist", StringComparison.Ordinal));
            Assert.Contains(missingFiles.Failures!, failure => failure.Contains("CaCertificatePath file does not exist", StringComparison.Ordinal));

            var existingKey = Path.Combine(tempDir, "orphan.key");
            File.WriteAllText(existingKey, "key");
            var orphanKey = validator.Validate(null, new MqttOptions
            {
                Provider = MqttOptions.Mosquitto,
                Host = "localhost",
                Port = 8883,
                UseTls = true,
                ClientId = "workerkit-sample",
                Topic = "workerkit/samples/outbound",
                ClientKeyPath = existingKey,
            });
            Assert.True(orphanKey.Failed);
            Assert.Contains(orphanKey.Failures!, failure => failure.Contains("ClientKeyPath requires Mqtt:ClientCertificatePath", StringComparison.Ordinal));
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void Client_options_factory_configures_pem_mtls_alpn_and_custom_ca_validation()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            using var caKey = RSA.Create(2048);
            using var caCert = CreateCaCertificate("CN=WorkerKit Test Root CA", caKey);
            using var clientKey = RSA.Create(2048);
            using var clientCert = CreateLeafCertificate("CN=workerkit-client", clientKey, caCert, caKey);
            using var trustedServerKey = RSA.Create(2048);
            using var trustedServerCert = CreateLeafCertificate("CN=broker.test.local", trustedServerKey, caCert, caKey);
            using var untrustedKey = RSA.Create(2048);
            using var untrustedServerCert = CreateCaCertificate("CN=untrusted.test.local", untrustedKey);

            var caPath = Path.Combine(tempDir, "ca.pem");
            var clientCertPath = Path.Combine(tempDir, "client.pem.crt");
            var clientKeyPath = Path.Combine(tempDir, "client.pem.key");
            File.WriteAllText(caPath, caCert.ExportCertificatePem());
            File.WriteAllText(clientCertPath, clientCert.ExportCertificatePem());
            File.WriteAllText(clientKeyPath, clientKey.ExportPkcs8PrivateKeyPem());

            var target = MqttPublishTarget.FromOptions(new MqttOptions
            {
                Provider = MqttOptions.AwsIoTCore,
                Host = "broker.test.local",
                Port = 443,
                ClientId = "thing-443",
                Topic = "telemetry/thing-443",
                ClientCertificatePath = clientCertPath,
                ClientKeyPath = clientKeyPath,
                CaCertificatePath = caPath,
            }, DateTimeOffset.UnixEpoch);

            using var built = MqttClientOptionsFactory.Build(target);
            var tls = built.Options.ChannelOptions.TlsOptions;

            Assert.True(tls.UseTls);
            Assert.Equal(SslProtocols.Tls12 | SslProtocols.Tls13, tls.SslProtocol);
            Assert.NotNull(tls.ApplicationProtocols);
            Assert.Contains(new SslApplicationProtocol(MqttPublishTarget.AwsIoTAlpnProtocol), tls.ApplicationProtocols);

            Assert.NotNull(tls.ClientCertificatesProvider);
            var loadedCerts = tls.ClientCertificatesProvider.GetCertificates();
            var loadedClient = Assert.Single(loadedCerts);
            var loadedClient2 = Assert.IsType<X509Certificate2>(loadedClient);
            Assert.True(loadedClient2.HasPrivateKey);
            Assert.Equal(clientCert.Thumbprint, loadedClient2.Thumbprint);

            Assert.NotNull(tls.CertificateValidationHandler);
            using var emptyChain = new X509Chain();
            var trustedArgs = new MqttClientCertificateValidationEventArgs(
                trustedServerCert,
                emptyChain,
                SslPolicyErrors.RemoteCertificateChainErrors,
                built.Options.ChannelOptions);
            Assert.True(tls.CertificateValidationHandler(trustedArgs));

            var nameMismatchArgs = new MqttClientCertificateValidationEventArgs(
                trustedServerCert,
                emptyChain,
                SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors,
                built.Options.ChannelOptions);
            Assert.False(tls.CertificateValidationHandler(nameMismatchArgs));

            var untrustedArgs = new MqttClientCertificateValidationEventArgs(
                untrustedServerCert,
                emptyChain,
                SslPolicyErrors.RemoteCertificateChainErrors,
                built.Options.ChannelOptions);
            Assert.False(tls.CertificateValidationHandler(untrustedArgs));
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void Client_options_factory_loads_encrypted_pem_and_pfx_client_certificates()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            const string password = "test-cert-password";
            using var rsa = RSA.Create(2048);
            using var cert = CreateCaCertificate("CN=workerkit-client-encrypted", rsa);

            var pemCertPath = Path.Combine(tempDir, "client-enc.pem");
            var pemKeyPath = Path.Combine(tempDir, "client-enc.key");
            var pfxPath = Path.Combine(tempDir, "client.pfx");

            File.WriteAllText(pemCertPath, cert.ExportCertificatePem());
            var pbe = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 100_000);
            File.WriteAllText(pemKeyPath, rsa.ExportEncryptedPkcs8PrivateKeyPem(password, pbe));
            File.WriteAllBytes(pfxPath, cert.Export(X509ContentType.Pkcs12, password));

            var encryptedPemTarget = MqttPublishTarget.FromOptions(new MqttOptions
            {
                Provider = MqttOptions.AwsIoTCore,
                Host = "broker.test.local",
                Port = 8883,
                ClientId = "thing-enc-pem",
                Topic = "telemetry/thing-enc-pem",
                ClientCertificatePath = pemCertPath,
                ClientKeyPath = pemKeyPath,
                ClientCertificatePassword = password,
            }, DateTimeOffset.UnixEpoch);

            using (var builtPem = MqttClientOptionsFactory.Build(encryptedPemTarget))
            {
                var certs = builtPem.Options.ChannelOptions.TlsOptions.ClientCertificatesProvider!.GetCertificates();
                var loaded = Assert.IsType<X509Certificate2>(Assert.Single(certs));
                Assert.True(loaded.HasPrivateKey);
                Assert.Equal(cert.Thumbprint, loaded.Thumbprint);
            }

            var pfxTarget = MqttPublishTarget.FromOptions(new MqttOptions
            {
                Provider = MqttOptions.AzureIoTHub,
                Host = "contoso.azure-devices.net",
                Port = 8883,
                DeviceId = "device-pfx",
                ClientCertificatePath = pfxPath,
                ClientCertificatePassword = password,
            }, DateTimeOffset.UnixEpoch);

            using (var builtPfx = MqttClientOptionsFactory.Build(pfxTarget))
            {
                var certs = builtPfx.Options.ChannelOptions.TlsOptions.ClientCertificatesProvider!.GetCertificates();
                var loaded = Assert.IsType<X509Certificate2>(Assert.Single(certs));
                Assert.True(loaded.HasPrivateKey);
                Assert.Equal(cert.Thumbprint, loaded.Thumbprint);
            }
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    private static X509Certificate2 CreateCaCertificate(string subjectName, RSA key)
    {
        var request = new CertificateRequest(subjectName, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.DigitalSignature, critical: true));
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
    }

    private static X509Certificate2 CreateLeafCertificate(string subjectName, RSA leafKey, X509Certificate2 issuerCert, RSA issuerKey)
    {
        var request = new CertificateRequest(subjectName, leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        var serial = new byte[8];
        RandomNumberGenerator.Fill(serial);
        var now = DateTimeOffset.UtcNow;
        using var signedPublic = request.Create(issuerCert.SubjectName, X509SignatureGenerator.CreateForRSA(issuerKey, RSASignaturePadding.Pkcs1), now.AddMinutes(-5), now.AddHours(1), serial);
        return signedPublic.CopyWithPrivateKey(leafKey);
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "workerkit-mqtt-tls-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
