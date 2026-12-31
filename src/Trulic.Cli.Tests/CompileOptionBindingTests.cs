using System.Reflection;
using Spectre.Console.Cli;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

public sealed class CompileOptionBindingTests
{
    public static IEnumerable<object[]> Cells =>
        from realTree in new[] { false, true }
        from reports in Enumerable.Range(0, 3)
        from update in new[] { false, true }
        from flagFirst in new[] { false, true }
        from verbose in new[] { false, true }
        select new object[] { realTree, reports, update, flagFirst, verbose };

    [Theory]
    [MemberData(nameof(Cells))]
    public void ReportOptionsPreserveTheBaselineFlag(bool realTree, int reportCount, bool update, bool flagFirst, bool verbose)
    {
        var reports = new[] { "trx=claims.trx", "cobertura=coverage.xml" }.Take(reportCount).ToArray();
        var options = reports.SelectMany(report => new[] { "--report", report }).ToList();
        if (update) options.Insert(flagFirst ? 0 : options.Count, "--update-baseline");
        if (verbose) options.Insert(0, "--verbose");
        var capture = new Capture();
        var app = new CommandApp();
        app.Configure(config =>
        {
            if (realTree) CliApp.Configure(config);
            else config.AddCommand<CompileCommand>("compile");
            config.SetInterceptor(capture);
            config.PropagateExceptions();
        });
        string[] arguments = ["compile", .. options];
        Assert.Throws<NotSupportedException>(() => app.Run(realTree ? CliApp.Arguments(arguments) : arguments));
        var settings = Assert.IsType<CompileCommand.Settings>(capture.Settings);
        Assert.Equal(update, settings.UpdateBaseline);
        Assert.Equal(reports, settings.Reports);
        Assert.Equal(verbose, settings.Verbose);
        Assert.Equal(48, Cells.Count());
    }

    [Fact]
    public void CompileExposesExactlyTheBuildOptions()
    {
        const BindingFlags publicInstance = BindingFlags.Public | BindingFlags.Instance;
        var settings = typeof(CompileCommand.Settings);
        Assert.Equal(new[] { "Budget", "Claims", "DocsSource", "Engines", "Explore", "NoDiscover", "NoExplore", "Reports", "Rule", "Seed", "UpdateBaseline", "Verbose" },
            settings.GetProperties(publicInstance | BindingFlags.DeclaredOnly)
                .Select(property => property.Name).Order(StringComparer.Ordinal));
        var options = settings.GetProperties(publicInstance)
            .SelectMany(property => property.GetCustomAttributes<CommandOptionAttribute>())
            .SelectMany(option => option.LongNames.Select(name => "--" + name)
                .Concat(option.ShortNames.Select(name => "-" + name)));
        Assert.Equal(new[] { "--compact", "--docs-source", "--explore", "--explore-budget", "--explore-claims",
            "--explore-engines", "--explore-rule", "--explore-seed", "--json", "--no-discover", "--no-explore", "--report", "--update-baseline", "--verbose", "-v" },
            options.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("compile", "fix")]
    [InlineData("compile", "--help")]
    [InlineData("compile", "-h")]
    [InlineData("compile", "-?")]
    [InlineData("init", "--name")]
    [InlineData("lsp", "--help")]
    public void OtherRoutesRemainUnchanged(string command, string argument)
    {
        string[] arguments = [command, argument];
        Assert.Equal(arguments, CliApp.Arguments(arguments));
        Assert.Empty(CliApp.Arguments([]));
        Assert.Equal(new[] { "compile", "__default_command" }, CliApp.Arguments(["compile"]));
    }

    private sealed class Capture : ICommandInterceptor
    {
        public CommandSettings? Settings { get; private set; }

        public void Intercept(CommandContext context, CommandSettings settings)
        {
            Settings = settings;
            // Stop after real parsing, before any build or filesystem action.
            throw new NotSupportedException("Captured command settings.");
        }

        public void InterceptResult(CommandContext context, CommandSettings settings, ref int result) { }
    }
}
