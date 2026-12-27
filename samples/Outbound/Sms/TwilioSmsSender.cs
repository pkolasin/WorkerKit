using WorkerKit.Hosting.Http;

namespace WorkerKit.Samples.Outbound.Sms;

/// <summary>
/// Posts one message to <c>https://api.twilio.com/2010-04-01/Accounts/{AccountSid}/Messages.json</c>
/// using <see cref="WorkerRestClient.PostFormAsync(string, IEnumerable{KeyValuePair{string, string}}, CancellationToken)"/>
/// and <see cref="WorkerKit.Abstractions.Options.HttpClientAuthOptions"/> (<c>Basic</c> scheme).
/// </summary>
public sealed class TwilioSmsSender(
    WorkerRestClient restClient,
    IOptionsMonitor<SmsOptions> options,
    ILogger<TwilioSmsSender> logger)
    : ISmsSender
{
    public const string HttpClientName = "twilio-sms";

    public Task SendAsync(SmsMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var settings = options.CurrentValue;
        var account = settings.AccountSid.Trim();
        var path = $"2010-04-01/Accounts/{Uri.EscapeDataString(account)}/Messages.json";
        KeyValuePair<string, string>[] formFields =
        [
            new("To", message.To),
            new("From", settings.From.Trim()),
            new("Body", message.Body),
        ];

        logger.LogInformation("Sending SMS through Twilio to {To}", message.To);
        return restClient.PostFormAsync(path, formFields, cancellationToken);
    }
}
