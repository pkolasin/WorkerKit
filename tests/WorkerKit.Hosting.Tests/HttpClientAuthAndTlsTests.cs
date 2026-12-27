using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Http;
using WorkerKit.Hosting.Validation;

namespace WorkerKit.Hosting.Tests;

public sealed class HttpClientAuthAndTlsTests
{
    [Fact]
    public async Task AddRestClient_applies_bearer_auth_default_headers_and_live_rotation()
    {
        var capturedAuth = new List<AuthenticationHeaderValue?>();
        var capturedTenant = new List<string?>();
        var stub = new StubHttpMessageHandler(request =>
        {
            capturedAuth.Add(request.Headers.Authorization);
            capturedTenant.Add(request.Headers.TryGetValues("X-Tenant-Id", out var vals) ? vals.FirstOrDefault() : null);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":1,"name":"ok"}""", Encoding.UTF8, "application/json"),
            };
        });

        var configData = new Dictionary<string, string?>
        {
            ["MyApi:BaseAddress"] = "https://api.example.com/",
            ["MyApi:Auth:Scheme"] = "Bearer",
            ["MyApi:Auth:Token"] = "token-v1",
            ["MyApi:Auth:DefaultHeaders:X-Tenant-Id"] = "tenant-a",
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(configData).Build();

        var services = new ServiceCollection();
        services.AddRestClient("my-api", config.GetSection("MyApi"), TestRestJsonContext.Default)
            .ConfigurePrimaryHttpMessageHandler(() => stub);

        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredKeyedService<WorkerRestClient>("my-api");

        await client.GetAsync<TestRestItem>("ping", CancellationToken.None);

        // Rotate token in configuration and trigger reload
        config["MyApi:Auth:Token"] = "token-v2";
        config.Reload();

        await client.GetAsync<TestRestItem>("ping", CancellationToken.None);

        Assert.Equal(2, capturedAuth.Count);
        Assert.Equal("Bearer", capturedAuth[0]?.Scheme);
        Assert.Equal("token-v1", capturedAuth[0]?.Parameter);
        Assert.Equal("token-v2", capturedAuth[1]?.Parameter);
        Assert.Equal(["tenant-a", "tenant-a"], capturedTenant);
    }

    [Fact]
    public async Task AddRestClient_applies_basic_and_apikey_schemes_and_respects_per_request_override()
    {
        AuthenticationHeaderValue? basicAuth = null;
        string? apiKeyHeader = null;
        string? overriddenKey = null;

        var stubBasic = new StubHttpMessageHandler(request =>
        {
            basicAuth = request.Headers.Authorization;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var stubApiKey = new StubHttpMessageHandler(request =>
        {
            var value = request.Headers.TryGetValues("X-Api-Key", out var v) ? v.FirstOrDefault() : null;
            if (request.RequestUri!.AbsolutePath.EndsWith("override", StringComparison.Ordinal))
            {
                overriddenKey = value;
            }
            else
            {
                apiKeyHeader = value;
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BasicApi:BaseAddress"] = "https://basic.example.com/",
                ["BasicApi:Auth:Scheme"] = "Basic",
                ["BasicApi:Auth:Username"] = "alice",
                ["BasicApi:Auth:Password"] = "s3cr3t",
                ["KeyApi:BaseAddress"] = "https://key.example.com/",
                ["KeyApi:Auth:Scheme"] = "ApiKey",
                ["KeyApi:Auth:HeaderName"] = "X-Api-Key",
                ["KeyApi:Auth:ApiKey"] = "key-1234",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddRestClient("basic", config.GetSection("BasicApi"))
            .ConfigurePrimaryHttpMessageHandler(() => stubBasic);
        services.AddRestClient("apikey", config.GetSection("KeyApi"))
            .ConfigurePrimaryHttpMessageHandler(() => stubApiKey);

        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IWorkerRestClientFactory>();

        using (var req = new HttpRequestMessage(HttpMethod.Get, "check"))
        {
            await factory.CreateClient("basic").SendAsync(req, CancellationToken.None);
        }

        using (var req1 = new HttpRequestMessage(HttpMethod.Get, "check"))
        {
            await factory.CreateClient("apikey").SendAsync(req1, CancellationToken.None);
        }

        using (var req2 = new HttpRequestMessage(HttpMethod.Get, "override"))
        {
            req2.Headers.Add("X-Api-Key", "custom-override");
            await factory.CreateClient("apikey").SendAsync(req2, CancellationToken.None);
        }

        Assert.Equal("Basic", basicAuth?.Scheme);
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:s3cr3t")), basicAuth?.Parameter);
        Assert.Equal("key-1234", apiKeyHeader);
        Assert.Equal("custom-override", overriddenKey);
    }

    [Fact]
    public async Task AddRestClient_typed_client_injects_WorkerRestClient()
    {
        var stub = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"id":5,"name":"typed"}""", Encoding.UTF8, "application/json"),
        });

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TypedApi:BaseAddress"] = "https://typed.example.com/",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddRestClient<ITestTypedClient, TestTypedClient>(config.GetSection("TypedApi"), TestRestJsonContext.Default)
            .ConfigurePrimaryHttpMessageHandler(() => stub);

        await using var provider = services.BuildServiceProvider();
        var typed = provider.GetRequiredService<ITestTypedClient>();
        var item = await typed.FetchAsync(CancellationToken.None);

        Assert.Equal(5, item.Id);
        Assert.Equal("typed", item.Name);
    }

    [Fact]
    public void Validator_rejects_incomplete_auth_and_invalid_tls_options()
    {
        var validator = new HttpClientEndpointOptionsValidator<HttpClientEndpointOptions>();

        var bearerMissing = new HttpClientEndpointOptions
        {
            BaseAddress = "https://api.example.com/",
            Auth = new HttpClientAuthOptions { Scheme = HttpClientAuthScheme.Bearer },
        };
        Assert.True(validator.Validate(null, bearerMissing).Failed);

        var basicMissing = new HttpClientEndpointOptions
        {
            BaseAddress = "https://api.example.com/",
            Auth = new HttpClientAuthOptions { Scheme = HttpClientAuthScheme.Basic, Username = "user" },
        };
        var basicResult = validator.Validate(null, basicMissing);
        Assert.True(basicResult.Failed);
        Assert.Contains("Password", basicResult.FailureMessage, StringComparison.Ordinal);

        var apiKeyMissing = new HttpClientEndpointOptions
        {
            BaseAddress = "https://api.example.com/",
            Auth = new HttpClientAuthOptions { Scheme = HttpClientAuthScheme.ApiKey, HeaderName = "X-Api-Key" },
        };
        Assert.True(validator.Validate(null, apiKeyMissing).Failed);

        var badPin = new HttpClientEndpointOptions
        {
            BaseAddress = "https://api.example.com/",
            Tls = new HttpClientTlsOptions { PinnedServerThumbprints = ["not-a-valid-sha256"] },
        };
        var pinResult = validator.Validate(null, badPin);
        Assert.True(pinResult.Failed);
        Assert.Contains("SHA-256", pinResult.FailureMessage, StringComparison.Ordinal);

        var keyWithoutCert = new HttpClientEndpointOptions
        {
            BaseAddress = "https://api.example.com/",
            Tls = new HttpClientTlsOptions { ClientCertificateKeyPath = "/tmp/nonexistent.key" },
        };
        Assert.True(validator.Validate(null, keyWithoutCert).Failed);

        var missingCa = new HttpClientEndpointOptions
        {
            BaseAddress = "https://api.example.com/",
            Tls = new HttpClientTlsOptions { CaCertificatePath = "/tmp/workerkit-does-not-exist-ca.pem" },
        };
        Assert.True(validator.Validate(null, missingCa).Failed);
    }

    [Fact]
    public void Tls_helper_validates_custom_ca_pinning_and_loads_pem_and_pkcs12_client_certificates()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "workerkit-tls-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            using var caKey = RSA.Create(2048);
            var caRequest = new CertificateRequest("CN=WorkerKit Test CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
            caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
            var now = DateTimeOffset.UtcNow;
            using var caCert = caRequest.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(1));

            using var serverKey = RSA.Create(2048);
            var serverRequest = new CertificateRequest("CN=localhost", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var serverCert = serverRequest.Create(caCert, now.AddMinutes(-5), now.AddDays(1), [1, 2, 3, 4]);
            using var serverWithKey = serverCert.CopyWithPrivateKey(serverKey);

            using var untrustedKey = RSA.Create(2048);
            var untrustedRequest = new CertificateRequest("CN=other", untrustedKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var untrustedCert = untrustedRequest.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(1));

            var caPath = Path.Combine(tempDir, "ca.pem");
            var clientCertPath = Path.Combine(tempDir, "client.pem");
            var clientKeyPath = Path.Combine(tempDir, "client.key");
            var clientPfxPath = Path.Combine(tempDir, "client.pfx");

            File.WriteAllText(caPath, caCert.ExportCertificatePem());
            File.WriteAllText(clientCertPath, serverWithKey.ExportCertificatePem());
            File.WriteAllText(clientKeyPath, serverKey.ExportPkcs8PrivateKeyPem());
            File.WriteAllBytes(clientPfxPath, serverWithKey.Export(X509ContentType.Pkcs12, "test-pass"));

            // Validator accepts valid PEM CA, PEM mTLS, and formatted SHA-256 thumbprint
            var sha256 = serverCert.GetCertHashString(HashAlgorithmName.SHA256);
            var formattedPin = string.Join(":", Enumerable.Range(0, sha256.Length / 2).Select(i => sha256.Substring(i * 2, 2))).ToLowerInvariant();

            var validator = new HttpClientEndpointOptionsValidator<HttpClientEndpointOptions>();
            var validPemOptions = new HttpClientEndpointOptions
            {
                BaseAddress = "https://localhost/",
                Tls = new HttpClientTlsOptions
                {
                    CaCertificatePath = caPath,
                    ClientCertificatePath = clientCertPath,
                    ClientCertificateKeyPath = clientKeyPath,
                    PinnedServerThumbprints = [formattedPin],
                },
            };
            Assert.True(validator.Validate(null, validPemOptions).Succeeded);

            var validPfxOptions = new HttpClientEndpointOptions
            {
                BaseAddress = "https://localhost/",
                Tls = new HttpClientTlsOptions
                {
                    ClientCertificatePath = clientPfxPath,
                    ClientCertificatePassword = "test-pass",
                },
            };
            Assert.True(validator.Validate(null, validPfxOptions).Succeeded);

            // Build primary handler and verify callback behavior
            using var handler = HttpClientTlsHelper.CreatePrimaryHandler(validPemOptions, logger: null, "tls-test");
            Assert.NotNull(handler.SslOptions.ClientCertificates);
            Assert.Single(handler.SslOptions.ClientCertificates!);
            Assert.NotNull(handler.SslOptions.RemoteCertificateValidationCallback);

            var callback = handler.SslOptions.RemoteCertificateValidationCallback!;
            Assert.True(callback(handler, serverCert, null, SslPolicyErrors.RemoteCertificateChainErrors));
            // Hostname mismatch must still be rejected
            Assert.False(callback(handler, serverCert, null, SslPolicyErrors.RemoteCertificateNameMismatch));
            // Untrusted / wrong thumbprint cert must be rejected
            Assert.False(callback(handler, untrustedCert, null, SslPolicyErrors.RemoteCertificateChainErrors));

            // AllowUntrustedServerCertificate accepts untrusted cert when no pin mismatch
            var allowUntrustedOptions = new HttpClientEndpointOptions
            {
                BaseAddress = "https://localhost/",
                Tls = new HttpClientTlsOptions { AllowUntrustedServerCertificate = true },
            };
            using var allowHandler = HttpClientTlsHelper.CreatePrimaryHandler(allowUntrustedOptions, logger: null, "dev-test");
            Assert.True(allowHandler.SslOptions.RemoteCertificateValidationCallback!(allowHandler, untrustedCert, null, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private interface ITestTypedClient
    {
        Task<TestRestItem> FetchAsync(CancellationToken cancellationToken);
    }

    private sealed class TestTypedClient(WorkerRestClient restClient) : ITestTypedClient
    {
        public Task<TestRestItem> FetchAsync(CancellationToken cancellationToken) =>
            restClient.GetAsync<TestRestItem>("typed", cancellationToken);
    }
}
