using System.Text.Json.Serialization;
using WorkerKit.Abstractions.Security;

namespace WorkerKit.Hosting.Http;

/// <summary>Creates named <see cref="WorkerRestClient"/> instances configured via <see cref="HttpClientRegistration"/>.</summary>
public interface IWorkerRestClientFactory
{
    /// <summary>Creates a <see cref="WorkerRestClient"/> for the registered client <paramref name="name"/>.</summary>
    /// <param name="name">Logical client name passed to <see cref="HttpClientRegistration.AddRestClient(IServiceCollection, string, IConfiguration, JsonSerializerContext?)"/>.</param>
    /// <returns>A new <see cref="WorkerRestClient"/> wrapping the configured <see cref="HttpClient"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty, or whitespace.</exception>
    WorkerRestClient CreateClient(string name);
}

internal sealed record RestClientContextRegistration(string Name, JsonSerializerContext? JsonContext);

internal sealed class WorkerRestClientFactory : IWorkerRestClientFactory
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly Dictionary<string, JsonSerializerContext?> _contexts;
    private readonly IRedactor? _redactor;
    private readonly ILogger<WorkerRestClient>? _logger;

    public WorkerRestClientFactory(
        IHttpClientFactory httpClientFactory,
        IEnumerable<RestClientContextRegistration> registrations,
        IRedactor? redactor = null,
        ILogger<WorkerRestClient>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(registrations);
        _httpClientFactory = httpClientFactory;
        _redactor = redactor;
        _logger = logger;
        _contexts = new Dictionary<string, JsonSerializerContext?>(StringComparer.Ordinal);
        foreach (var registration in registrations)
        {
            _contexts[registration.Name] = registration.JsonContext;
        }
    }

    public WorkerRestClient CreateClient(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var httpClient = _httpClientFactory.CreateClient(name);
        _contexts.TryGetValue(name, out var jsonContext);
        return new WorkerRestClient(httpClient, jsonContext, _redactor, _logger);
    }
}
