using WorkerKit.Abstractions.Options;
namespace WorkerKit.Hosting.Validation;

/// <summary>
/// Checks <see cref="HttpClientEndpointOptions.BaseAddress"/> and <see cref="HttpClientEndpointOptions.Resilience"/>
/// for <typeparamref name="TOptions"/>.
/// </summary>
/// <typeparam name="TOptions">Endpoint options type.</typeparam>
public sealed class HttpClientEndpointOptionsValidator<TOptions> : IValidateOptions<TOptions>
    where TOptions : HttpClientEndpointOptions
{
    private readonly bool _requireBaseAddress;

    /// <summary>
    /// Creates a validator that requires <see cref="HttpClientEndpointOptions.BaseAddress"/>.
    /// </summary>
    public HttpClientEndpointOptionsValidator()
        : this(requireBaseAddress: true)
    {
    }

    /// <summary>
    /// Creates a validator that optionally requires <see cref="HttpClientEndpointOptions.BaseAddress"/>.
    /// </summary>
    /// <param name="requireBaseAddress">
    /// When true, a null, empty, or white-space base address fails validation.
    /// When false, an omitted base address succeeds and a provided value must still be an absolute http or https URI.
    /// </param>
    public HttpClientEndpointOptionsValidator(bool requireBaseAddress)
    {
        _requireBaseAddress = requireBaseAddress;
    }

    /// <summary>
    /// Requires an absolute http or https base address when one is set, and appends failures from <see cref="HttpResilienceRules.Evaluate"/>.
    /// When this validator requires a base address, a missing value is a failure.
    /// </summary>
    /// <param name="name">Named-options name. This validator does not use it.</param>
    /// <param name="options">Options to check.</param>
    /// <returns>Success, or the collected failures.</returns>
    public ValidateOptionsResult Validate(string? name, TOptions options)
    {
        var failures = new List<string>();
        if (string.IsNullOrWhiteSpace(options.BaseAddress))
        {
            if (_requireBaseAddress)
            {
                failures.Add($"{typeof(TOptions).Name}: BaseAddress is required.");
            }
        }
        else if (!IsHttpUri(options.BaseAddress))
        {
            failures.Add($"{typeof(TOptions).Name}: BaseAddress must be an absolute http or https URI.");
        }

        failures.AddRange(HttpResilienceRules.Evaluate(options.Resilience, $"{typeof(TOptions).Name}:Resilience"));
        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsHttpUri(string value)
    {
        return Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}
