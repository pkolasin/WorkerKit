# WorkerKit Outbound Sample (MQTT & SMS)

Standalone WorkerKit host demonstrating an outbound work queue (`outbound-queue`) that publishes MQTT messages (via `MQTTnet`) and sends SMS messages (dry-run or Twilio).

The MQTT publisher supports three providers:

- **`Mosquitto`** (default) — local or self-hosted MQTT broker (plain TCP or TLS/mTLS).
- **`AwsIoTCore`** — AWS IoT Core with X.509 mutual TLS on port `8883` or port `443` (ALPN `x-amzn-mqtt-ca`).
- **`AzureIoTHub`** — Azure IoT Hub over TLS on port `8883` with either SAS device keys or X.509 mutual TLS.

> **Note on queue storage when testing from the CLI:** `appsettings.json` defaults `Queue:outbound-queue:Storage` to `InMemory` and `Enabled` to `false` so the sample starts cleanly without side effects. When you enqueue an item in one CLI process (`outbound enqueue`) and drain it in another (`run`), enable SQLite storage and the queue worker:
>
> ```powershell
> $env:Queue__outbound-queue__Storage = "Sqlite"
> $env:Queue__outbound-queue__Enabled = "true"
> ```

---

## 1. Local Mosquitto (Default Quickstart)

The default `appsettings.json` targets a local Mosquitto broker on `localhost:1883` without TLS:

```json
"Mqtt": {
  "Provider": "Mosquitto",
  "Host": "localhost",
  "Port": 1883,
  "UseTls": false,
  "ClientId": "workerkit-outbound",
  "Topic": "workerkit/samples/outbound"
}
```

### Verify and Run (PowerShell)

```powershell
# Validate configuration
dotnet run --project samples/Outbound -- check-config

# Use SQLite queue storage so enqueue and run share the same queue
$env:Queue__outbound-queue__Storage = "Sqlite"
$env:Queue__outbound-queue__Enabled = "true"

# Enqueue a message and drain it to localhost:1883
dotnet run --project samples/Outbound -- outbound enqueue --kind mqtt --destination workerkit/samples/outbound --body '{"status":"ok"}'
dotnet run --project samples/Outbound -- run
```

If your Mosquitto broker requires TLS or mTLS, set `Mqtt:UseTls` to `true`, `Mqtt:Port` to `8883`, and configure `CaCertificatePath` and/or `ClientCertificatePath` (+ `ClientKeyPath` for PEM). `check-config` rejects `Mosquitto` configurations that set certificate, CA, or ALPN options while `UseTls` is `false`.

---

## 2. AWS IoT Core (X.509 mTLS)

AWS IoT Core authenticates MQTT clients using X.509 mutual TLS. Both standard port `8883` and firewall-friendly port `443` (using TLS ALPN `x-amzn-mqtt-ca`) are supported.

### Step 1: Provision Thing, Certificate, and Root CA

1. In the **AWS IoT Core** console, create a **Thing** (for example `workerkit-device-1`) and generate or upload a device certificate.
2. Download and store these files locally (outside source control):
   - Device certificate: `device.pem.crt`
   - Private key: `private.pem.key`
   - Root CA: [Amazon Root CA 1](https://www.amazontrust.com/repository/AmazonRootCA1.pem) (`AmazonRootCA1.pem`)
3. Activate the certificate and attach it to your Thing.

### Step 2: Attach a Minimal IoT Policy

Create and attach an AWS IoT policy granting only `iot:Connect` and `iot:Publish` for your client ID and topic prefix (replace `<region>` and `<account-id>`):

```json
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Effect": "Allow",
      "Action": "iot:Connect",
      "Resource": "arn:aws:iot:<region>:<account-id>:client/workerkit-device-1"
    },
    {
      "Effect": "Allow",
      "Action": "iot:Publish",
      "Resource": "arn:aws:iot:<region>:<account-id>:topic/workerkit/samples/outbound/*"
    }
  ]
}
```

### Step 3: Get Your ATS Endpoint

Find your account's Device Data ATS endpoint in **AWS IoT Core -> Settings** (or via AWS CLI):

```powershell
aws iot describe-endpoint --endpoint-type iot:Data-ATS
```

The hostname looks like `a1b2c3d4e5f6g7-ats.iot.eu-central-1.amazonaws.com`.

### Step 4A: Configure Port 8883 (Standard MQTT over TLS)

`appsettings.json`:

```json
"Mqtt": {
  "Provider": "AwsIoTCore",
  "Host": "a1b2c3d4e5f6g7-ats.iot.eu-central-1.amazonaws.com",
  "Port": 8883,
  "UseTls": true,
  "ClientId": "workerkit-device-1",
  "Topic": "workerkit/samples/outbound/telemetry",
  "ClientCertificatePath": "C:\\certs\\aws\\device.pem.crt",
  "ClientKeyPath": "C:\\certs\\aws\\private.pem.key",
  "ClientCertificatePassword": "",
  "CaCertificatePath": "C:\\certs\\aws\\AmazonRootCA1.pem",
  "AlpnProtocol": ""
}
```

PowerShell environment overrides:

```powershell
$env:Mqtt__Provider = "AwsIoTCore"
$env:Mqtt__Host = "a1b2c3d4e5f6g7-ats.iot.eu-central-1.amazonaws.com"
$env:Mqtt__Port = "8883"
$env:Mqtt__ClientId = "workerkit-device-1"
$env:Mqtt__Topic = "workerkit/samples/outbound/telemetry"
$env:Mqtt__ClientCertificatePath = "C:\certs\aws\device.pem.crt"
$env:Mqtt__ClientKeyPath = "C:\certs\aws\private.pem.key"
$env:Mqtt__CaCertificatePath = "C:\certs\aws\AmazonRootCA1.pem"
```

> **PKCS#12 (`.pfx`/`.p12`):** You can also pass a `.pfx` or `.p12` file in `Mqtt:ClientCertificatePath` (leave `Mqtt:ClientKeyPath` empty and set `Mqtt:ClientCertificatePassword` if encrypted).

### Step 4B: Configure Port 443 (ALPN `x-amzn-mqtt-ca`)

When `Mqtt:Provider` is `AwsIoTCore` and `Mqtt:Port` is `443`, `MqttPublishTarget` automatically defaults `AlpnProtocol` to `x-amzn-mqtt-ca` unless you specify an explicit value.

`appsettings.json`:

```json
"Mqtt": {
  "Provider": "AwsIoTCore",
  "Host": "a1b2c3d4e5f6g7-ats.iot.eu-central-1.amazonaws.com",
  "Port": 443,
  "UseTls": true,
  "ClientId": "workerkit-device-1",
  "Topic": "workerkit/samples/outbound/telemetry",
  "ClientCertificatePath": "C:\\certs\\aws\\device.pem.crt",
  "ClientKeyPath": "C:\\certs\\aws\\private.pem.key",
  "CaCertificatePath": "C:\\certs\\aws\\AmazonRootCA1.pem",
  "AlpnProtocol": "x-amzn-mqtt-ca"
}
```

PowerShell environment overrides:

```powershell
$env:Mqtt__Provider = "AwsIoTCore"
$env:Mqtt__Host = "a1b2c3d4e5f6g7-ats.iot.eu-central-1.amazonaws.com"
$env:Mqtt__Port = "443"
$env:Mqtt__ClientId = "workerkit-device-1"
$env:Mqtt__Topic = "workerkit/samples/outbound/telemetry"
$env:Mqtt__ClientCertificatePath = "C:\certs\aws\device.pem.crt"
$env:Mqtt__ClientKeyPath = "C:\certs\aws\private.pem.key"
$env:Mqtt__CaCertificatePath = "C:\certs\aws\AmazonRootCA1.pem"
# Optional: automatically defaulted to "x-amzn-mqtt-ca" on port 443
$env:Mqtt__AlpnProtocol = "x-amzn-mqtt-ca"
```

### Step 5: Verify, Enqueue, and Run (PowerShell)

```powershell
# Validate options and verify certificate files exist on disk
dotnet run --project samples/Outbound -- check-config

# Enable SQLite queue storage and worker
$env:Queue__outbound-queue__Storage = "Sqlite"
$env:Queue__outbound-queue__Enabled = "true"

# Enqueue and publish a test message
dotnet run --project samples/Outbound -- outbound enqueue --kind mqtt --destination workerkit/samples/outbound/telemetry --body '{"tempC":21.5}'
dotnet run --project samples/Outbound -- run
```

---

## 3. Azure IoT Hub (SAS & X.509 mTLS)

When `Mqtt:Provider` is `AzureIoTHub`, `MqttPublishTarget` enforces TLS (`UseTls = true`) and automatically derives the Azure IoT Hub MQTT fields:

- **Client ID:** `{DeviceId}`
- **Username:** `{Host}/{DeviceId}/?api-version=2021-04-12`
- **Topic:** `devices/{DeviceId}/messages/events/` (always used regardless of the enqueued destination string)

### Step 1: Register a Device in Azure IoT Hub

1. Open your IoT Hub in the Azure Portal (`<hub-name>.azure-devices.net`).
2. Go to **Device management -> Devices -> Add Device**.
3. Choose either:
   - **Symmetric key** (SAS) — copy the primary or secondary key (base64) for `Mqtt:DeviceSecret`.
   - **X.509 Self-Signed** or **X.509 CA Signed** — register the certificate thumbprint or upload/verify your CA certificate, and keep the client certificate locally (`.pfx`/`.p12` or PEM cert + key).

### Step 2A: Configure SAS Authentication

`appsettings.json`:

```json
"Mqtt": {
  "Provider": "AzureIoTHub",
  "Host": "contoso.azure-devices.net",
  "Port": 8883,
  "UseTls": true,
  "DeviceId": "device-1",
  "DeviceSecret": "<base64-device-key>",
  "SasLifetimeMinutes": 60
}
```

PowerShell environment overrides:

```powershell
$env:Mqtt__Provider = "AzureIoTHub"
$env:Mqtt__Host = "contoso.azure-devices.net"
$env:Mqtt__Port = "8883"
$env:Mqtt__DeviceId = "device-1"
$env:Mqtt__DeviceSecret = "<base64-device-key>"
```

### Step 2B: Configure X.509 mTLS Authentication

Leave `Mqtt:DeviceSecret` empty and provide `Mqtt:ClientCertificatePath` (either `.pfx`/`.p12` or PEM + `Mqtt:ClientKeyPath`). `MqttPublishTarget` sends the Azure IoT Hub username with no password and presents the X.509 client certificate during the TLS handshake.

`appsettings.json` (PKCS#12 `.pfx` example):

```json
"Mqtt": {
  "Provider": "AzureIoTHub",
  "Host": "contoso.azure-devices.net",
  "Port": 8883,
  "UseTls": true,
  "DeviceId": "device-x509",
  "DeviceSecret": "",
  "ClientCertificatePath": "C:\\certs\\azure\\device-x509.pfx",
  "ClientCertificatePassword": "<pfx-password>",
  "CaCertificatePath": ""
}
```

PowerShell environment overrides (PEM cert + key example):

```powershell
$env:Mqtt__Provider = "AzureIoTHub"
$env:Mqtt__Host = "contoso.azure-devices.net"
$env:Mqtt__Port = "8883"
$env:Mqtt__DeviceId = "device-x509"
$env:Mqtt__DeviceSecret = ""
$env:Mqtt__ClientCertificatePath = "C:\certs\azure\device-x509.pem"
$env:Mqtt__ClientKeyPath = "C:\certs\azure\device-x509.key"
```

### Step 3: Verify, Enqueue, and Run (PowerShell)

```powershell
# Validate configuration (DeviceSecret and ClientCertificatePassword are masked)
dotnet run --project samples/Outbound -- check-config

# Enable SQLite queue storage and worker
$env:Queue__outbound-queue__Storage = "Sqlite"
$env:Queue__outbound-queue__Enabled = "true"

# Enqueue and publish (AzureIoTHub always publishes to devices/{DeviceId}/messages/events/)
dotnet run --project samples/Outbound -- outbound enqueue --kind mqtt --destination devices/device-1/messages/events/ --body '{"tempC":21.5}'
dotnet run --project samples/Outbound -- run
```

---

## Configuration Reference & Validation Rules

| Key | Masked by `check-config` | Notes |
| --- | --- | --- |
| `Mqtt:Provider` | No | `Mosquitto`, `AzureIoTHub`, or `AwsIoTCore` (case-insensitive). |
| `Mqtt:Host` | No | Required for all providers. |
| `Mqtt:Port` | No | `1`–`65535`. Default `1883` (use `8883` or `443` for TLS). |
| `Mqtt:UseTls` | No | Forced `true` for `AwsIoTCore` and `AzureIoTHub`. Must be `true` for `Mosquitto` when cert/CA/ALPN options are set. |
| `Mqtt:ClientId` | No | Required for `Mosquitto` and `AwsIoTCore`. |
| `Mqtt:Topic` | No | Required for `Mosquitto` and `AwsIoTCore`. |
| `Mqtt:Username` / `Mqtt:Password` | `Password` = **Yes** | Optional credentials for `Mosquitto`. |
| `Mqtt:DeviceId` | No | Required for `AzureIoTHub`. |
| `Mqtt:DeviceSecret` | **Yes** | Base64 SAS key for `AzureIoTHub` (mutually exclusive with `ClientCertificatePath`). |
| `Mqtt:ClientCertificatePath` | No | PEM (`.crt`/`.pem`) or PKCS#12 (`.pfx`/`.p12`). Required for `AwsIoTCore`; optional for `Mosquitto` and `AzureIoTHub` (X.509 mTLS). Must exist on disk. |
| `Mqtt:ClientKeyPath` | No | PEM private key. Required when `ClientCertificatePath` is PEM; rejected without `ClientCertificatePath`. Must exist on disk. |
| `Mqtt:ClientCertificatePassword` | **Yes** | Optional password for encrypted PKCS#12 or encrypted PEM private keys. |
| `Mqtt:CaCertificatePath` | No | Optional custom/root CA certificate file (e.g. `AmazonRootCA1.pem`). Validated with `X509ChainTrustMode.CustomRootTrust`. Must exist on disk. |
| `Mqtt:AlpnProtocol` | No | Optional TLS ALPN protocol. Automatically defaults to `x-amzn-mqtt-ca` for `AwsIoTCore` on port `443` when blank. |
