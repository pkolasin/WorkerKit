var builder = DistributedApplication.CreateBuilder(args);

var instancesRoot = AspireInstancesRoot();

builder.AddProject<Projects.ExampleHost>("example-host")
    .WithArgs("run", "--instance", "aspire-demo")
    .WithEnvironment("WORKERKITEXAMPLE_INSTANCES_ROOT", instancesRoot);

builder.AddProject<Projects.WorkerKit_Samples_Outbound>("outbound-worker")
    .WithArgs("run", "--instance", "aspire-outbound")
    .WithEnvironment("WORKERKITOUTBOUND_INSTANCES_ROOT", instancesRoot);

builder.Build().Run();

static string AspireInstancesRoot()
{
    var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    if (string.IsNullOrWhiteSpace(root))
    {
        root = Path.GetTempPath();
    }

    return Path.Combine(root, "WorkerKit", "aspire-instances");
}
