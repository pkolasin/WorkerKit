using System.CommandLine;
using WorkerKit.Abstractions.Commands;
using WorkerKit.Hosting.Cli;

namespace WorkerKit.Hosting.Tests;

public sealed class CommandGroupMergeTests
{
    [Fact]
    public void Repeated_root_groups_merge_into_one_group()
    {
        var commands = WorkerCommands.Create([]);
        commands.AddGroup("registry", "Registry commands.", group => group.Add<AlphaCommand>());
        commands.AddGroup("registry", group => group.Add<BetaCommand>());
        commands.AddGroup("registry", "Ignored later description.", group => group.Add<GammaCommand>());

        var groups = commands.Catalog.Groups;
        Assert.Single(groups);
        Assert.Equal("registry", groups[0].Name);
        Assert.Equal("Registry commands.", groups[0].Description);
        Assert.NotNull(commands.Catalog.Find("registry", "alpha"));
        Assert.NotNull(commands.Catalog.Find("registry", "beta"));
        Assert.NotNull(commands.Catalog.Find("registry", "gamma"));

        var root = commands.Build();
        var registry = root.Subcommands.Where(command => command.Name == "registry").ToArray();
        Assert.Single(registry);
        Assert.Equal("Registry commands.", registry[0].Description);
        Assert.Equal(3, registry[0].Subcommands.Count());
    }

    [Fact]
    public void Repeated_nested_groups_merge_into_one_group()
    {
        var commands = WorkerCommands.Create([]);
        commands.AddGroup("registry", group =>
        {
            group.AddGroup("inner", "Inner commands.", inner => inner.Add<AlphaCommand>());
            group.Add<BetaCommand>();
        });
        commands.AddGroup("registry", "Registry commands.", group =>
            group.AddGroup("inner", inner => inner.Add<GammaCommand>()));

        Assert.Equal(2, commands.Catalog.Groups.Count);
        var inner = commands.Catalog.Groups.Single(group => group.Name == "inner");
        Assert.Equal("Inner commands.", inner.Description);
        Assert.Equal(["registry", "inner"], inner.Path);
        Assert.NotNull(commands.Catalog.Find("registry", "inner", "alpha"));
        Assert.NotNull(commands.Catalog.Find("registry", "inner", "gamma"));
        Assert.NotNull(commands.Catalog.Find("registry", "beta"));

        var registry = commands.Build().Subcommands.Single(command => command.Name == "registry");
        Assert.Equal("Registry commands.", registry.Description);
        Assert.Single(registry.Subcommands, command => command.Name == "inner");
    }

    [Fact]
    public void The_first_non_empty_description_wins()
    {
        var commands = WorkerCommands.Create([]);
        commands.AddGroup("blank", _ => { });
        commands.AddGroup("blank", _ => { });
        var blank = commands.Catalog.Groups.Single(group => group.Name == "blank");
        Assert.Equal("", blank.Description);

        commands.AddGroup("blank", "Filled in later.", _ => { });
        commands.AddGroup("blank", "Not used.", _ => { });
        Assert.Equal("Filled in later.", blank.Description);
        Assert.Equal("Filled in later.", commands.Build().Subcommands.Single(command => command.Name == "blank").Description);

        var nested = WorkerCommands.Create([]);
        WorkerCommandGroup? outer = null;
        nested.AddGroup("outer", "Outer.", group =>
        {
            outer = group;
            group.AddGroup("child", _ => { });
        });
        nested.AddGroup("outer", group => group.AddGroup("child", "Child later.", child => child.Add<AlphaCommand>()));
        Assert.NotNull(outer);
        var child = nested.Catalog.Groups.Single(group => group.Name == "child");
        Assert.Equal("Child later.", child.Description);
        Assert.Single(nested.Catalog.Groups, group => group.Name == "outer");
    }

    [Fact]
    public void A_group_without_a_description_still_requires_a_name_and_a_callback()
    {
        var commands = WorkerCommands.Create([]);
        Assert.Throws<ArgumentNullException>(() => commands.AddGroup("registry", null!));
        Assert.Throws<ArgumentException>(() => commands.AddGroup(" ", _ => { }));
        Assert.Throws<ArgumentException>(() => commands.AddGroup("registry", " ", _ => { }));
    }

    [Theory]
    [InlineData("run")]
    [InlineData("check-config")]
    [InlineData("health")]
    [InlineData("modules")]
    [InlineData("version")]
    [InlineData("help")]
    public void A_root_group_that_matches_a_built_in_command_fails(string name)
    {
        var withDescription = Assert.Throws<InvalidOperationException>(() =>
            WorkerCommands.Create([]).AddGroup(name, "Not a group.", _ => { }));
        var withoutDescription = Assert.Throws<InvalidOperationException>(() =>
            WorkerCommands.Create([]).AddGroup(name, _ => { }));

        Assert.Contains("built-in", withDescription.Message, StringComparison.Ordinal);
        Assert.Contains("built-in", withoutDescription.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_root_group_that_matches_a_root_command_or_alias_fails()
    {
        var commands = WorkerCommands.Create([]);
        commands.Add<AlphaCommand>();
        commands.Add<AliasedCommand>();

        var leaf = Assert.Throws<InvalidOperationException>(() => commands.AddGroup("alpha", _ => { }));
        var alias = Assert.Throws<InvalidOperationException>(() => commands.AddGroup("nick", "Nick.", _ => { }));

        Assert.Contains("already registered", leaf.Message, StringComparison.Ordinal);
        Assert.Contains("already registered", alias.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_root_command_that_matches_an_existing_group_fails()
    {
        var commands = WorkerCommands.Create([]);
        commands.AddGroup("alpha", _ => { });

        var leaf = Assert.Throws<InvalidOperationException>(() => commands.Add<AlphaCommand>());
        Assert.Contains("already registered", leaf.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_nested_group_that_matches_a_sibling_command_fails_and_the_reverse_fails_too()
    {
        var commands = WorkerCommands.Create([]);
        InvalidOperationException? groupOverLeaf = null;
        InvalidOperationException? leafOverGroup = null;
        commands.AddGroup("registry", group =>
        {
            group.Add<AlphaCommand>();
            groupOverLeaf = Assert.Throws<InvalidOperationException>(() => group.AddGroup("alpha", _ => { }));
            group.AddGroup("beta", _ => { });
            leafOverGroup = Assert.Throws<InvalidOperationException>(() => group.Add<BetaCommand>());
        });

        Assert.Contains("already registered", groupOverLeaf!.Message, StringComparison.Ordinal);
        Assert.Contains("already registered", leafOverGroup!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_duplicate_leaf_command_inside_a_merged_group_fails()
    {
        var commands = WorkerCommands.Create([]);
        commands.AddGroup("registry", group => group.Add<AlphaCommand>());

        var duplicate = Assert.Throws<InvalidOperationException>(() =>
            commands.AddGroup("registry", group => group.Add<AlphaCommand>()));
        var alias = Assert.Throws<InvalidOperationException>(() =>
            commands.AddGroup("registry", group => group.Add<AliasedCommand>().Add<NickCommand>()));

        Assert.Contains("already registered", duplicate.Message, StringComparison.Ordinal);
        Assert.Contains("nick", alias.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_merged_group_runs_its_commands()
    {
        var commands = WorkerCommands.Create([]);
        commands.AddGroup("registry", group => group.Add<AlphaCommand>());
        commands.AddGroup("registry", group => group.Add<BetaCommand>());
        var output = new StringWriter();
        var code = commands.Parse(["registry", "beta"]).Invoke(new InvocationConfiguration
        {
            Output = output,
            Error = new StringWriter(),
        });

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("beta", output.ToString(), StringComparison.Ordinal);
    }

    public sealed class AlphaCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("alpha", "Alpha.");

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) =>
            Task.FromResult(ExitCodes.Success);
    }

    public sealed class BetaCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("beta", "Beta.");

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken)
        {
            CommandOutputScope.Current?.WriteLine("beta");
            return Task.FromResult(ExitCodes.Success);
        }
    }

    public sealed class GammaCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("gamma", "Gamma.");

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) =>
            Task.FromResult(ExitCodes.Success);
    }

    public sealed class AliasedCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("aliased", "Aliased.", "nick");

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) =>
            Task.FromResult(ExitCodes.Success);
    }

    public sealed class NickCommand : IWorkerCommand
    {
        public static CommandSpec Spec { get; } = new("nick", "Nick.");

        public Task<int> ExecuteAsync(ICommandArgs args, CancellationToken cancellationToken) =>
            Task.FromResult(ExitCodes.Success);
    }
}
