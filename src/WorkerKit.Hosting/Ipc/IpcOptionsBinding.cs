using System.Globalization;

namespace WorkerKit.Hosting.Ipc;

internal static class IpcOptionsBinding
{
    public static void Bind(IpcOptions target, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(section);

        if (section[nameof(IpcOptions.Enabled)] is { } enabledText
            && bool.TryParse(enabledText, out var enabled))
        {
            target.Enabled = enabled;
        }

        if (section[nameof(IpcOptions.ConnectTimeout)] is { } connectText
            && TimeSpan.TryParse(connectText, CultureInfo.InvariantCulture, out var connectTimeout))
        {
            target.ConnectTimeout = connectTimeout;
        }

        if (section[nameof(IpcOptions.RequestTimeout)] is { } requestText
            && TimeSpan.TryParse(requestText, CultureInfo.InvariantCulture, out var requestTimeout))
        {
            target.RequestTimeout = requestTimeout;
        }

        if (section[nameof(IpcOptions.ExposeControlToAgents)] is { } exposeText
            && bool.TryParse(exposeText, out var expose))
        {
            target.ExposeControlToAgents = expose;
        }
    }
}

internal sealed class IpcOptionsValidator : IValidateOptions<IpcOptions>
{
    public ValidateOptionsResult Validate(string? name, IpcOptions options)
    {
        var failures = new List<string>();
        if (options.ConnectTimeout <= TimeSpan.Zero)
        {
            failures.Add("Ipc:ConnectTimeout must be greater than zero.");
        }

        if (options.RequestTimeout <= TimeSpan.Zero)
        {
            failures.Add("Ipc:RequestTimeout must be greater than zero.");
        }

        return failures.Count > 0 ? ValidateOptionsResult.Fail(failures) : ValidateOptionsResult.Success;
    }
}
