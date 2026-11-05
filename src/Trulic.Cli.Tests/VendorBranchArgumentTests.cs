using Spectre.Console.Cli;
using Spectre.Console.Testing;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class VendorBranchArgumentTests
{
    private static (string Route, int Legs, string? Name, string? Tag, int? Age)? _observed;
    private static int _executions;

    public static IEnumerable<object[]> Routes()
    {
        foreach (var strict in new[] { false, true })
        foreach (var named in new[] { false, true })
        foreach (var argument in new[] { false, true })
        foreach (var help in new[] { "none", "before", "between", "after" })
            yield return [strict, named, argument, help];
    }

    [Fact]
    public void Population_CrossesEverySelectionAndHelpState()
    {
        var rows = Routes().ToArray();
        Assert.Equal(32, rows.Length);
        Assert.Equal(16, rows.Count(r => (bool)r[0]));
        Assert.Equal(16, rows.Count(r => (bool)r[1]));
        Assert.Equal(16, rows.Count(r => (bool)r[2]));
        foreach (var help in new[] { "none", "before", "between", "after" })
            Assert.Equal(8, rows.Count(r => (string)r[3] == help));
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public void BranchArgumentsAndChildren_KeepTheirOwners(
        bool strict,
        bool named,
        bool argument,
        string help
    )
    {
        _observed = null;
        _executions = 0;
        using var console = new TestConsole();
        var app = new CommandApp();
        app.Configure(c =>
        {
            c.Settings.StrictParsing = strict;
            c.Settings.Console = console;
            c.AddBranch<AnimalSettings>(
                "animal",
                branch =>
                {
                    branch.SetDefaultCommand<CatCommand>();
                    branch.AddCommand<DogCommand>("dog");
                }
            );
        });
        var groups = new List<string[]>();
        if (argument)
            groups.Add(["4"]);
        groups.Add(["--name", "Rufus"]);
        if (named)
            groups.Add(["dog", "12"]);
        else
            groups.Add(["--tag", "kit"]);
        if (help != "none")
            groups.Insert(
                help switch
                {
                    "before" => 0,
                    "between" => 1,
                    "after" => groups.Count,
                    _ => throw new InvalidOperationException(help),
                },
                ["--help"]
            );
        Assert.Equal(0, app.Run(["animal", .. groups.SelectMany(g => g)]));
        Assert.Equal(help == "none" ? 1 : 0, _executions);
        if (help == "none")
            Assert.Equal(
                (
                    named ? "dog" : "cat",
                    argument ? 4 : 2,
                    "Rufus",
                    named ? null : "kit",
                    named ? (int?)12 : null
                ),
                _observed
            );
        else
            Assert.Null(_observed);
    }

    public class AnimalSettings : CommandSettings
    {
        [CommandArgument(0, "[LEGS]")]
        public int Legs { get; init; } = 2;

        [CommandOption("--name <NAME>")]
        public string? Name { get; init; }
    }

    public sealed class CatSettings : AnimalSettings
    {
        [CommandOption("--tag <TEXT>")]
        public string? Tag { get; init; }
    }

    public sealed class DogSettings : AnimalSettings
    {
        [CommandArgument(0, "<AGE>")]
        public int Age { get; init; }
    }

    public sealed class CatCommand : Command<CatSettings>
    {
        protected override int Execute(
            CommandContext context,
            CatSettings settings,
            CancellationToken cancellationToken
        )
        {
            _executions++;
            _observed = ("cat", settings.Legs, settings.Name, settings.Tag, null);
            return 0;
        }
    }

    public sealed class DogCommand : Command<DogSettings>
    {
        protected override int Execute(
            CommandContext context,
            DogSettings settings,
            CancellationToken cancellationToken
        )
        {
            _executions++;
            _observed = ("dog", settings.Legs, settings.Name, null, settings.Age);
            return 0;
        }
    }
}
