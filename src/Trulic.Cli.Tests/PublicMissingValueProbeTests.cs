using Spectre.Console.Cli;
using Spectre.Console.Testing;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class PublicMissingValueProbeTests
{
    [Theory]
    [InlineData("leaf")]
    [InlineData("root-default")]
    [InlineData("branch-default")]
    public void StrictMissingValue_MustNotExecute(string shape)
    {
        Probe.Observed = null;
        using var console = new TestConsole();
        var app = new CommandApp();
        if (shape == "root-default")
            app.SetDefaultCommand<Probe>();
        app.Configure(c =>
        {
            c.UseStrictParsing();
            c.Settings.Console = console;
            if (shape == "leaf")
                c.AddCommand<Probe>("init");
            if (shape == "branch-default")
                c.AddBranch("compile", b => b.SetDefaultCommand<Probe>());
        });
        string[] args = shape switch
        {
            "leaf" => ["init", "--name"],
            "root-default" => ["--name"],
            "branch-default" => ["compile", "--name"],
            _ => throw new InvalidOperationException(shape),
        };
        var exit = app.Run(args);
        Assert.Equal(-1, exit);
        Assert.Null(Probe.Observed);
    }

    public sealed class Probe : Command<Probe.Settings>
    {
        public static string? Observed { get; set; }

        public sealed class Settings : CommandSettings
        {
            [CommandOption("--name <NAME>")]
            public string? Name { get; init; }
        }

        protected override int Execute(
            CommandContext context,
            Settings settings,
            CancellationToken cancellationToken
        )
        {
            Observed = settings.Name;
            return 37;
        }
    }
}
