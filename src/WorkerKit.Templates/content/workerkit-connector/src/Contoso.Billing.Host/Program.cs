using Contoso.Billing;
using WorkerKit.Mcp;

var app = WorkerApp.CreateBuilder<Program>(args, options => options.EnvPrefix = "CONTOSOBILLING");
app.Commands.Add<SampleCommand>();
app.Commands.AddMcp();
app.ConfigureHost(builder => builder.AddContosoBillingConnector());
return await app.RunAsync();
