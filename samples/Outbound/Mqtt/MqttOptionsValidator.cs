namespace WorkerKit.Samples.Outbound.Mqtt;

public sealed class MqttOptionsValidator : IValidateOptions<MqttOptions>
{
    public ValidateOptionsResult Validate(string? name, MqttOptions options)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(options.Host))
        {
            errors.Add("Mqtt:Host is required.");
        }

        var azure = string.Equals(options.Provider, MqttOptions.AzureIoTHub, StringComparison.OrdinalIgnoreCase);
        var mosquitto = string.Equals(options.Provider, MqttOptions.Mosquitto, StringComparison.OrdinalIgnoreCase);
        var aws = string.Equals(options.Provider, MqttOptions.AwsIoTCore, StringComparison.OrdinalIgnoreCase);
        if (!azure && !mosquitto && !aws)
        {
            errors.Add("Mqtt:Provider must be Mosquitto, AzureIoTHub, or AwsIoTCore.");
        }

        var clientCertPath = options.ClientCertificatePath.Trim();
        var clientKeyPath = options.ClientKeyPath.Trim();
        var caCertPath = options.CaCertificatePath.Trim();
        var alpnProtocol = options.AlpnProtocol.Trim();
        var hasClientCert = clientCertPath.Length > 0;
        var hasClientKey = clientKeyPath.Length > 0;
        var hasCaCert = caCertPath.Length > 0;
        var hasAlpn = alpnProtocol.Length > 0;

        if (mosquitto)
        {
            if (string.IsNullOrWhiteSpace(options.ClientId))
            {
                errors.Add("Mqtt:ClientId is required when Mqtt:Provider is Mosquitto.");
            }

            if (string.IsNullOrWhiteSpace(options.Topic))
            {
                errors.Add("Mqtt:Topic is required when Mqtt:Provider is Mosquitto.");
            }

            if (!options.UseTls && (hasClientCert || hasClientKey || hasCaCert || hasAlpn))
            {
                errors.Add("Mqtt:UseTls must be true when client certificate, CA certificate, or ALPN options are configured for Mosquitto.");
            }
        }

        if (aws)
        {
            if (string.IsNullOrWhiteSpace(options.ClientId))
            {
                errors.Add("Mqtt:ClientId is required when Mqtt:Provider is AwsIoTCore.");
            }

            if (string.IsNullOrWhiteSpace(options.Topic))
            {
                errors.Add("Mqtt:Topic is required when Mqtt:Provider is AwsIoTCore.");
            }

            if (!hasClientCert)
            {
                errors.Add("Mqtt:ClientCertificatePath is required when Mqtt:Provider is AwsIoTCore.");
            }
        }

        if (azure)
        {
            if (string.IsNullOrWhiteSpace(options.DeviceId))
            {
                errors.Add("Mqtt:DeviceId is required when Mqtt:Provider is AzureIoTHub.");
            }

            var hasDeviceSecret = !string.IsNullOrWhiteSpace(options.DeviceSecret);
            if (!hasDeviceSecret && !hasClientCert)
            {
                errors.Add("Mqtt:DeviceSecret or Mqtt:ClientCertificatePath is required when Mqtt:Provider is AzureIoTHub.");
            }
            else if (hasDeviceSecret && hasClientCert)
            {
                errors.Add("Mqtt:DeviceSecret and Mqtt:ClientCertificatePath cannot both be set when Mqtt:Provider is AzureIoTHub.");
            }
        }

        if (hasClientKey && !hasClientCert)
        {
            errors.Add("Mqtt:ClientKeyPath requires Mqtt:ClientCertificatePath to be set.");
        }

        if (hasClientCert && !IsPkcs12Path(clientCertPath) && !hasClientKey)
        {
            errors.Add("Mqtt:ClientKeyPath is required when Mqtt:ClientCertificatePath is a PEM certificate rather than a .pfx or .p12 file.");
        }

        if (hasClientCert && !File.Exists(clientCertPath))
        {
            errors.Add($"Mqtt:ClientCertificatePath file does not exist: '{clientCertPath}'.");
        }

        if (hasClientKey && !File.Exists(clientKeyPath))
        {
            errors.Add($"Mqtt:ClientKeyPath file does not exist: '{clientKeyPath}'.");
        }

        if (hasCaCert && !File.Exists(caCertPath))
        {
            errors.Add($"Mqtt:CaCertificatePath file does not exist: '{caCertPath}'.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    internal static bool IsPkcs12Path(string path) =>
        path.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".p12", StringComparison.OrdinalIgnoreCase);
}
