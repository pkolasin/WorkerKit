using System.ComponentModel.DataAnnotations;

namespace WorkerKit.Samples.Outbound.Mqtt;

/// <summary>
/// MQTT broker configuration. <see cref="Mosquitto"/> is a local broker on <c>localhost:1883</c> and is the default.
/// <see cref="AzureIoTHub"/> supports SAS device keys and X.509 mTLS certificates.
/// <see cref="AwsIoTCore"/> uses X.509 mTLS certificates over TLS (port 8883 or port 443 with ALPN).
/// </summary>
public sealed class MqttOptions
{
    public const string SectionName = "Mqtt";

    public const string Mosquitto = "Mosquitto";

    public const string AzureIoTHub = "AzureIoTHub";

    public const string AwsIoTCore = "AwsIoTCore";

    public string Provider { get; set; } = Mosquitto;

    public string Host { get; set; } = "localhost";

    [Range(1, 65535, ErrorMessage = "Mqtt:Port must be between 1 and 65535.")]
    public int Port { get; set; } = 1883;

    public bool UseTls { get; set; }

    public string ClientId { get; set; } = "workerkit-sample";

    public string Topic { get; set; } = "workerkit/samples/outbound";

    public string Username { get; set; } = "";

    public string Password { get; set; } = "";

    public string DeviceId { get; set; } = "";

    /// <summary>Base64 device shared access key. The name contains Secret so <c>check-config</c> masks it.</summary>
    public string DeviceSecret { get; set; } = "";

    [Range(1, 1440, ErrorMessage = "Mqtt:SasLifetimeMinutes must be between 1 and 1440.")]
    public int SasLifetimeMinutes { get; set; } = 60;

    /// <summary>Path to a client certificate in PEM (.crt/.pem) or PKCS#12 (.pfx/.p12) format for X.509 mTLS.</summary>
    public string ClientCertificatePath { get; set; } = "";

    /// <summary>Path to the PEM private key matching <see cref="ClientCertificatePath"/> when using PEM certificates.</summary>
    public string ClientKeyPath { get; set; } = "";

    /// <summary>Optional password for an encrypted PKCS#12 or PEM private key. The name contains Password so <c>check-config</c> masks it.</summary>
    public string ClientCertificatePassword { get; set; } = "";

    /// <summary>Optional path to a custom or root CA certificate bundle (for example AmazonRootCA1.pem).</summary>
    public string CaCertificatePath { get; set; } = "";

    /// <summary>Optional TLS ALPN protocol identifier (for example <c>x-amzn-mqtt-ca</c> on AWS IoT Core port 443).</summary>
    public string AlpnProtocol { get; set; } = "";
}
