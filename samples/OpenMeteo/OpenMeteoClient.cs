using System.Globalization;
using WorkerKit.Hosting.Http;

namespace WorkerKit.Samples.OpenMeteo;

/// <summary>
/// AOT-compatible typed Open-Meteo client backed by <see cref="WorkerRestClient"/>.
/// Base address, headers, TLS, and resilience come from <see cref="HttpClientRegistration"/>.
/// </summary>
public sealed class OpenMeteoClient(WorkerRestClient restClient, ILogger<OpenMeteoClient> logger) : IOpenMeteoClient
{
    public async Task<OpenMeteoForecast> GetCurrentTemperatureAsync(
        double latitude,
        double longitude,
        CancellationToken cancellationToken)
    {
        KeyValuePair<string, string?>[] query =
        [
            new("latitude", latitude.ToString(CultureInfo.InvariantCulture)),
            new("longitude", longitude.ToString(CultureInfo.InvariantCulture)),
            new("current", "temperature_2m"),
        ];

        logger.LogDebug("Open-Meteo GET forecast ({Latitude}, {Longitude})", latitude, longitude);
        var forecast = await restClient.GetAsync(
            "forecast",
            OpenMeteoJsonContext.Default.OpenMeteoForecast,
            query,
            cancellationToken).ConfigureAwait(false);

        if (forecast.Current?.TemperatureC is null)
        {
            throw new HttpRequestException("Open-Meteo returned no current temperature_2m.");
        }

        return forecast;
    }
}
