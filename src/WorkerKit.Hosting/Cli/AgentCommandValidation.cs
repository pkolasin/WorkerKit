namespace WorkerKit.Hosting.Cli;

/// <summary>Reads agent-metadata failures from the catalog registered on a host.</summary>
internal static class AgentCommandValidation
{
    public static IReadOnlyList<string> Failures(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetService<WorkerCommandCatalog>()?.AgentMetadataFailures() ?? [];
    }
}
