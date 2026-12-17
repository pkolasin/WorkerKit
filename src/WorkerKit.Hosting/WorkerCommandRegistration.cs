using WorkerKit.Hosting.Cli;

namespace WorkerKit.Hosting;

/// <summary>
/// One command registered on <see cref="WorkerCommandCatalog"/>.
/// <see cref="InvokeAsync"/> resolves the handler from the supplied scope and writes through
/// <see cref="CommandOutputScope"/>.
/// </summary>
public sealed class WorkerCommandRegistration
{
    private readonly Func<IServiceProvider, ICommandArgs, CancellationToken, Task<int>> _execute;

    internal WorkerCommandRegistration(
        IReadOnlyList<string> groupPath,
        CommandSpec spec,
        bool validateOptions,
        bool enableTelemetry,
        bool isBuiltIn,
        Func<IServiceProvider, ICommandArgs, CancellationToken, Task<int>> execute)
    {
        ArgumentNullException.ThrowIfNull(groupPath);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(execute);
        GroupPath = Copy(groupPath);
        Spec = spec;
        ValidateOptions = validateOptions;
        EnableTelemetry = enableTelemetry;
        IsBuiltIn = isBuiltIn;
        _execute = execute;
        var path = new string[groupPath.Count + 1];
        for (var index = 0; index < groupPath.Count; index++)
        {
            path[index] = groupPath[index];
        }

        path[^1] = spec.Name;
        Path = path;
        PathText = string.Join(' ', path);
    }

    /// <summary>Parent group names. Empty when the command is registered at the root.</summary>
    public IReadOnlyList<string> GroupPath { get; }

    /// <summary>Full path, including <see cref="CommandSpec.Name"/> as the last segment.</summary>
    public IReadOnlyList<string> Path { get; }

    /// <summary><see cref="Path"/> joined with spaces, which is the token sequence the CLI accepts.</summary>
    public string PathText { get; }

    /// <summary>Name, parameters, and agent metadata declared by the command.</summary>
    public CommandSpec Spec { get; }

    /// <summary>
    /// The command's <see cref="IWorkerCommand.ValidateOptions"/> value.
    /// Built-in diagnostics return <see langword="false"/> because they report configuration themselves.
    /// </summary>
    public bool ValidateOptions { get; }

    /// <summary>The command's <see cref="IWorkerCommand.EnableTelemetry"/> value. Built-in diagnostics return <see langword="false"/>.</summary>
    public bool EnableTelemetry { get; }

    /// <summary>
    /// <see langword="true"/> for <c>version</c>, <c>check-config</c>, and <c>health</c>.
    /// <c>run</c> and <c>help</c> are not registered: <c>run</c> starts the host and blocks, and <c>help</c> prints CLI text.
    /// </summary>
    public bool IsBuiltIn { get; }

    /// <summary>
    /// Resolves the handler from <paramref name="scope"/> and runs it.
    /// The call binds <paramref name="output"/> with <see cref="CommandOutputScope.Begin"/> for the duration of the handler.
    /// Sensitive parameter values are marked on the scope redactor before the handler runs.
    /// </summary>
    /// <param name="scope">Scope whose <see cref="IServiceProvider"/> supplies the handler. The caller owns its lifetime.</param>
    /// <param name="args">Parsed options and arguments.</param>
    /// <param name="output">Writer for this invocation.</param>
    /// <param name="cancellationToken">Token passed to the handler. The default is <see cref="CancellationToken.None"/>.</param>
    /// <returns>The handler's exit code.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="scope"/>, <paramref name="args"/>, or <paramref name="output"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException"><see cref="Spec"/> fails <see cref="CommandSpec.GetAgentMetadataErrors()"/>.</exception>
    public Task<int> InvokeAsync(
        IServiceScope scope,
        ICommandArgs args,
        ICommandOutput output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        var errors = Spec.GetAgentMetadataErrors(PathText);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }

        return InvokeCoreAsync(scope, args, output, cancellationToken);
    }

    internal Task<int> Execute(IServiceProvider services, ICommandArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(args);
        return _execute(services, args, cancellationToken);
    }

    private async Task<int> InvokeCoreAsync(
        IServiceScope scope,
        ICommandArgs args,
        ICommandOutput output,
        CancellationToken cancellationToken)
    {
        using (CommandOutputScope.Begin(output))
        {
            if (CommandOutputScope.Redactor is null
                && scope.ServiceProvider.GetService<IRedactor>() is { } redactor)
            {
                CommandOutputScope.Redactor = redactor;
            }

            SensitiveValues.MarkArgs(CommandOutputScope.Redactor, Spec, args);
            return await _execute(scope.ServiceProvider, args, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string[] Copy(IReadOnlyList<string> values)
    {
        var copy = new string[values.Count];
        for (var index = 0; index < values.Count; index++)
        {
            copy[index] = values[index];
        }

        return copy;
    }
}
