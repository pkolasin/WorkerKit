using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Validation;

namespace WorkerKit.Hosting.Http;

/// <summary>
/// Named endpoint options of clients registered with the AOT-compatible <c>AddStreamingClient</c> overloads.
/// A separate type keeps their validation (optional <c>BaseAddress</c>) apart from the named
/// <see cref="HttpClientEndpointOptions"/> of REST clients, which require <c>BaseAddress</c>.
/// </summary>
internal sealed class StreamingClientEndpointOptions : HttpClientEndpointOptions;

/// <summary>Validates streaming endpoint options and reports failures under the public options type name.</summary>
internal sealed class StreamingEndpointOptionsValidator : IValidateOptions<StreamingClientEndpointOptions>
{
    private readonly HttpClientEndpointOptionsValidator<StreamingClientEndpointOptions> _inner = new(requireBaseAddress: false);

    public ValidateOptionsResult Validate(string? name, StreamingClientEndpointOptions options)
    {
        var result = _inner.Validate(name, options);
        if (!result.Failed)
        {
            return result;
        }

        var failures = result.Failures!.Select(failure =>
            failure.Replace(nameof(StreamingClientEndpointOptions), nameof(HttpClientEndpointOptions), StringComparison.Ordinal));
        return ValidateOptionsResult.Fail(failures);
    }
}
