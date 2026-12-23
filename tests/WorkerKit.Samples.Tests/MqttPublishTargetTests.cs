using WorkerKit.Samples.Outbound.Mqtt;

namespace WorkerKit.Samples.Tests;

public sealed class MqttPublishTargetTests
{
    [Fact]
    public void Mosquitto_uses_the_configured_broker()
    {
        var target = MqttPublishTarget.FromOptions(new MqttOptions
        {
            Provider = MqttOptions.Mosquitto,
            Host = "localhost",
            Port = 1883,
            ClientId = "workerkit-sample",
            Topic = "workerkit/samples/outbound",
        }, DateTimeOffset.UnixEpoch);

        Assert.Equal("localhost", target.Host);
        Assert.Equal(1883, target.Port);
        Assert.False(target.UseTls);
        Assert.Equal("workerkit-sample", target.ClientId);
        Assert.Null(target.Username);
        Assert.Null(target.Password);
        Assert.Equal("workerkit/samples/outbound", target.Topic);
    }

    [Fact]
    public void Azure_iot_hub_builds_the_sas_username_and_device_topic()
    {
        const string secret = "dGVzdC1kZXZpY2Uta2V5";
        var expires = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var target = MqttPublishTarget.FromOptions(new MqttOptions
        {
            Provider = "azureiothub",
            Host = "contoso.azure-devices.net",
            Port = 8883,
            UseTls = false,
            DeviceId = "device-1",
            DeviceSecret = secret,
        }, expires);

        Assert.Equal("contoso.azure-devices.net", target.Host);
        Assert.Equal(8883, target.Port);
        Assert.True(target.UseTls);
        Assert.Equal("device-1", target.ClientId);
        Assert.Equal(
            "contoso.azure-devices.net/device-1/?api-version=2021-04-12",
            target.Username);
        Assert.Equal("devices/device-1/messages/events/", target.Topic);
        Assert.Equal(
            "SharedAccessSignature sr=contoso.azure-devices.net%2Fdevices%2Fdevice-1&sig=P68%2BiOsmDAMjzOkziS1cOLDWghcH%2BvV07wIpFKLdR1U%3D&se=1700000000",
            target.Password);
    }

    [Fact]
    public void Azure_iot_hub_x509_mtls_omits_password_and_forces_tls()
    {
        var target = MqttPublishTarget.FromOptions(new MqttOptions
        {
            Provider = MqttOptions.AzureIoTHub,
            Host = "contoso.azure-devices.net",
            Port = 8883,
            UseTls = false,
            DeviceId = "device-x509",
            ClientCertificatePath = "/certs/device.pfx",
            ClientCertificatePassword = "secret",
            CaCertificatePath = "/certs/root.pem",
        }, DateTimeOffset.UnixEpoch);

        Assert.Equal("contoso.azure-devices.net", target.Host);
        Assert.Equal(8883, target.Port);
        Assert.True(target.UseTls);
        Assert.Equal("device-x509", target.ClientId);
        Assert.Equal("contoso.azure-devices.net/device-x509/?api-version=2021-04-12", target.Username);
        Assert.Null(target.Password);
        Assert.Equal("devices/device-x509/messages/events/", target.Topic);
        Assert.Equal("/certs/device.pfx", target.ClientCertificatePath);
        Assert.Equal("secret", target.ClientCertificatePassword);
        Assert.Equal("/certs/root.pem", target.CaCertificatePath);
    }

    [Fact]
    public void Aws_iot_core_port_8883_forces_tls_without_default_alpn()
    {
        var target = MqttPublishTarget.FromOptions(new MqttOptions
        {
            Provider = "awsiotcore",
            Host = "abc123-ats.iot.eu-central-1.amazonaws.com",
            Port = 8883,
            UseTls = false,
            ClientId = "thing-1",
            Topic = "telemetry/thing-1",
            ClientCertificatePath = "/certs/device.pem.crt",
            ClientKeyPath = "/certs/private.pem.key",
            CaCertificatePath = "/certs/AmazonRootCA1.pem",
        }, DateTimeOffset.UnixEpoch);

        Assert.Equal("abc123-ats.iot.eu-central-1.amazonaws.com", target.Host);
        Assert.Equal(8883, target.Port);
        Assert.True(target.UseTls);
        Assert.Equal("thing-1", target.ClientId);
        Assert.Null(target.Username);
        Assert.Null(target.Password);
        Assert.Equal("telemetry/thing-1", target.Topic);
        Assert.Equal("/certs/device.pem.crt", target.ClientCertificatePath);
        Assert.Equal("/certs/private.pem.key", target.ClientKeyPath);
        Assert.Equal("/certs/AmazonRootCA1.pem", target.CaCertificatePath);
        Assert.Null(target.AlpnProtocol);
    }

    [Fact]
    public void Aws_iot_core_port_443_defaults_alpn_to_x_amzn_mqtt_ca()
    {
        var target = MqttPublishTarget.FromOptions(new MqttOptions
        {
            Provider = MqttOptions.AwsIoTCore,
            Host = "abc123-ats.iot.eu-central-1.amazonaws.com",
            Port = 443,
            UseTls = false,
            ClientId = "thing-443",
            Topic = "telemetry/thing-443",
            ClientCertificatePath = "/certs/device.pem.crt",
            ClientKeyPath = "/certs/private.pem.key",
        }, DateTimeOffset.UnixEpoch);

        Assert.True(target.UseTls);
        Assert.Equal(443, target.Port);
        Assert.Equal(MqttPublishTarget.AwsIoTAlpnProtocol, target.AlpnProtocol);
    }

    [Fact]
    public void Aws_iot_core_port_443_respects_explicit_alpn_override()
    {
        var target = MqttPublishTarget.FromOptions(new MqttOptions
        {
            Provider = MqttOptions.AwsIoTCore,
            Host = "abc123-ats.iot.eu-central-1.amazonaws.com",
            Port = 443,
            ClientId = "thing-443",
            Topic = "telemetry/thing-443",
            ClientCertificatePath = "/certs/device.pem.crt",
            ClientKeyPath = "/certs/private.pem.key",
            AlpnProtocol = "custom-alpn",
        }, DateTimeOffset.UnixEpoch);

        Assert.Equal("custom-alpn", target.AlpnProtocol);
    }
}
