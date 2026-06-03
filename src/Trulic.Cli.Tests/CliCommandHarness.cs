using System;
using System.IO;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Testing;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Runs a single CLI command through a real <see cref="CommandApp"/> with the
/// global Spectre console and <see cref="Console.Out"/> redirected for capture.
/// Spectre.Console.Testing 0.55 ships no CommandAppTester, so we drive the app
/// directly. Tests using it share the <see cref="CliConsoleCollection"/> so the
/// global-console mutation is serialized.
/// </summary>
internal static class CliCommandHarness
{
    public static (int ExitCode, string Output) Run<TCommand>(string verb, params string[] args)
        where TCommand : class, ICommand
    {
        var original = AnsiConsole.Console;
        var originalOut = Console.Out;
        var test = new TestConsole();
        test.Profile.Width = 200;
        var stdout = new StringWriter();
        AnsiConsole.Console = test;
        Console.SetOut(stdout);
        try
        {
            var app = new CommandApp();
            app.Configure(c => c.AddCommand<TCommand>(verb));
            var full = new string[args.Length + 1];
            full[0] = verb;
            Array.Copy(args, 0, full, 1, args.Length);
            var exit = app.Run(full);
            return (exit, test.Output + stdout);
        }
        finally
        {
            AnsiConsole.Console = original;
            Console.SetOut(originalOut);
        }
    }
}

[CollectionDefinition("CliConsole", DisableParallelization = true)]
public sealed class CliConsoleGroup { }
