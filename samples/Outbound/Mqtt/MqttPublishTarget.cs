using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace WorkerKit.Samples.Outbound.Mqtt;

/// <summary>Connection values for one publish. Cloud provider defaults and auth fields are derived; Mosquitto values are copied.</summary>
public sealed record MqttPublishTarget(
    string Host,
    int Port,
    bool UseTls,
    string ClientId,
    string? Username,
    string? Password,
    string Topic,
    string? ClientCertificatePath = null,
    string? ClientKeyPath = null,
    string? ClientCertificatePassword = null,
    string? CaCertificatePath = null,
    string? AlpnProtocol = null)
{
    public const string AzureApiVersion = "2021-04-12";

    public const string AwsIoTAlpnProtocol = "x-amzn-mqtt-ca";

    public static MqttPublishTarget FromOptions(MqttOptions options, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.Equals(options.Provider, MqttOptions.AzureIoTHub, StringComparison.OrdinalIgnoreCase))
        {
            return ForAzureIoTHub(options, utcNow);
        }

        if (string.Equals(options.Provider, MqttOptions.AwsIoTCore, StringComparison.OrdinalIgnoreCase))
        {
            return ForAwsIoTCore(options);
        }

        return new MqttPublishTarget(
            options.Host.Trim(),
            options.Port,
            options.UseTls,
            options.ClientId.Trim(),
            EmptyToNull(options.Username),
            EmptyToNull(options.Password),
            options.Topic.Trim(),
            EmptyToNull(options.ClientCertificatePath),
            EmptyToNull(options.ClientKeyPath),
            EmptyToNull(options.ClientCertificatePassword),
            EmptyToNull(options.CaCertificatePath),
            EmptyToNull(options.AlpnProtocol));
    }

    public static MqttPublishTarget ForAwsIoTCore(MqttOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var alpn = EmptyToNull(options.AlpnProtocol);
        if (alpn is null && options.Port == 443)
        {
            alpn = AwsIoTAlpnProtocol;
        }

        return new MqttPublishTarget(
            options.Host.Trim(),
            options.Port,
            UseTls: true,
            ClientId: options.ClientId.Trim(),
            Username: null,
            Password: null,
            Topic: options.Topic.Trim(),
            ClientCertificatePath: EmptyToNull(options.ClientCertificatePath),
            ClientKeyPath: EmptyToNull(options.ClientKeyPath),
            ClientCertificatePassword: EmptyToNull(options.ClientCertificatePassword),
            CaCertificatePath: EmptyToNull(options.CaCertificatePath),
            AlpnProtocol: alpn);
    }

    public static MqttPublishTarget ForAzureIoTHub(MqttOptions options, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(options);
        var host = options.Host.Trim();
        var deviceId = options.DeviceId.Trim();
        var clientCertPath = EmptyToNull(options.ClientCertificatePath);
        string? password = null;
        if (clientCertPath is null)
        {
            var resource = host + "/devices/" + deviceId;
            var expiry = utcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var signature = Sign(options.DeviceSecret.Trim(), resource + "\n" + expiry);
            password = "SharedAccessSignature sr="
                + Uri.EscapeDataString(resource)
                + "&sig="
                + Uri.EscapeDataString(signature)
                + "&se="
                + expiry;
        }

        return new MqttPublishTarget(
            host,
            options.Port,
            UseTls: true,
            ClientId: deviceId,
            Username: host + "/" + deviceId + "/?api-version=" + AzureApiVersion,
            Password: password,
            Topic: "devices/" + deviceId + "/messages/events/",
            ClientCertificatePath: clientCertPath,
            ClientKeyPath: EmptyToNull(options.ClientKeyPath),
            ClientCertificatePassword: EmptyToNull(options.ClientCertificatePassword),
            CaCertificatePath: EmptyToNull(options.CaCertificatePath),
            AlpnProtocol: EmptyToNull(options.AlpnProtocol));
    }

    public static string Sign(string deviceSecretBase64, string resourceAndExpiry)
    {
        var key = Convert.FromBase64String(deviceSecretBase64);
        var bytes = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(resourceAndExpiry));
        return Convert.ToBase64String(bytes);
    }

    private static string? EmptyToNull(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
