using System;
using System.IO;
using System.Threading;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Testing;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Runs a single CLI command through a real <see cref="CommandApp"/> with the
/// global Spectre console and <see cref="Console.Out"/> redirected for capture.
/// Spectre.Console.Testing 0.55 ships no CommandAppTester, so we drive the app
/// directly. Tests using it share the <see cref="CliConsoleGroup"/> so the
/// global-console mutation is serialized.
/// </summary>
internal static class CliCommandHarness
{
    public static (int ExitCode, string Output) Run<TCommand>(string verb, params string[] args)
        where TCommand : class, ICommand
    {
        var (exit, stdout, stderr) = RunCapturingStreams<TCommand>(verb, args);
        // The single-string overload folds AnsiConsole + Console.Out + stderr
        // into one blob for the majority of tests that only assert exit code and
        // presence of a message. Tests that must tell stdout from stderr use
        // RunCapturingStreams.
        return (exit, stdout + stderr);
    }

    /// <summary>
    /// Runs a command as if from <paramref name="directory"/>: the command
    /// walks up from there to the root <c>trulic.json</c> (#922). The process
    /// working directory does not change.
    /// </summary>
    public static (int ExitCode, string Output) RunIn<TCommand>(string directory, string verb, params string[] args)
        where TCommand : class, ICommand
    {
        using (CommandInput.StartIn(directory))
            return Run<TCommand>(verb, args);
    }

    /// <summary>
    /// <see cref="RunCapturingStreams{TCommand}"/> as if from
    /// <paramref name="directory"/>; see <see cref="RunIn{TCommand}"/>.
    /// </summary>
    public static (int ExitCode, string Out, string Error) RunCapturingStreamsIn<TCommand>(
        string directory, string verb, params string[] args)
        where TCommand : class, ICommand
    {
        using (CommandInput.StartIn(directory))
            return RunCapturingStreams<TCommand>(verb, args);
    }

    /// <summary>
    /// <see cref="RunCapturingStreamsIn{TCommand}(string, string, string[])"/>
    /// with the token Ctrl+C cancels in <c>Program.cs</c>.
    /// </summary>
    public static (int ExitCode, string Out, string Error) RunCapturingStreamsIn<TCommand>(
        string directory, string verb, string[] args, CancellationToken cancellationToken)
        where TCommand : class, ICommand
    {
        using (CommandInput.StartIn(directory))
            return RunCapturingStreams<TCommand>(verb, args, cancellationToken);
    }

    /// <summary>
    /// The diagnostic lines of a <c>trulic compile</c> output, and its last
    /// line (the verdict): the summary table between them carries a timing.
    /// The console wraps long diagnostics. Read continuation lines back
    /// until the next diagnostic or build output section starts.
    /// </summary>
    public static string[] DiagnosticsAndVerdict(string output)
    {
        var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        var diagnostics = new System.Collections.Generic.List<string>();
        var inDiagnostic = false;
        foreach (var line in lines)
        {
            if (line.StartsWith("  ERR ", StringComparison.Ordinal) || line.StartsWith("  WRN ", StringComparison.Ordinal))
            {
                diagnostics.Add(line);
                inDiagnostic = true;
            }
            else if (inDiagnostic && line.Length > 0 && !line.StartsWith(' ') && !line.StartsWith('╭')
                && !line.StartsWith("Mutation:", StringComparison.Ordinal)
                && !line.StartsWith("Docs:", StringComparison.Ordinal)
                && !line.StartsWith("Build ", StringComparison.Ordinal))
            {
                diagnostics[^1] += line;
            }
            else
            {
                inDiagnostic = false;
            }
        }
        return [.. diagnostics, lines[^1]];
    }

    /// <summary>
    /// Every diagnostic a <c>trulic compile</c> output reports, at every
    /// severity, as its rendered severity (<c>ERR</c>, <c>WRN</c>, <c>INF</c>)
    /// and code, in output order, with the verdict (the last line). A test
    /// that asserts this list whole sees a report it did not expect, a
    /// doubled one included, which a substring check cannot.
    /// </summary>
    public static ((string Severity, string Code)[] Diagnostics, string Verdict) AllDiagnosticsAndVerdict(
        string output)
    {
        var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        var diagnostics = new System.Collections.Generic.List<(string, string)>();
        foreach (var line in lines)
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                line, @"^  (ERR|WRN|INF) (TRULIC\d{4})\b");
            if (match.Success)
                diagnostics.Add((match.Groups[1].Value, match.Groups[2].Value));
        }
        return ([.. diagnostics], lines[^1]);
    }

    /// <summary>
    /// Makes <paramref name="directory"/> the root of a system with an empty
    /// <c>trulic.json</c>, unless it already holds one, and returns it.
    /// </summary>
    public static string MakeRoot(string directory)
    {
        Directory.CreateDirectory(directory);
        var config = Path.Combine(directory, "trulic.json");
        if (!File.Exists(config))
            File.WriteAllText(config, "{}");
        return directory;
    }

    /// <summary>
    /// Runs a command with the AnsiConsole, <see cref="Console.Out"/> and
    /// <see cref="Console.Error"/> streams captured separately. AnsiConsole
    /// output and direct <c>Console.Out</c> writes both land in
    /// <c>Out</c> (they are one logical stdout at runtime); <c>Console.Error</c>
    /// writes land in <c>Error</c>.
    /// </summary>
    public static (int ExitCode, string Out, string Error) RunCapturingStreams<TCommand>(
        string verb, params string[] args)
        where TCommand : class, ICommand =>
        RunCapturingStreams<TCommand>(verb, args, CancellationToken.None);

    /// <summary>
    /// <see cref="RunCapturingStreams{TCommand}(string, string[])"/> with the
    /// token Ctrl+C cancels in <c>Program.cs</c>.
    /// </summary>
    public static (int ExitCode, string Out, string Error) RunCapturingStreams<TCommand>(
        string verb, string[] args, CancellationToken cancellationToken)
        where TCommand : class, ICommand
    {
        var original = AnsiConsole.Console;
        var originalOut = Console.Out;
        var originalErr = Console.Error;
        var test = new TestConsole();
        test.Profile.Width = 200;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        AnsiConsole.Console = test;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        // A suite that runs in a GitHub workflow sees the output a terminal
        // gets; GitHubActionsOutputTests turn the workflow commands on.
        using var outsideWorkflow = Trulic.Cli.Output.GitHubActions.IsSimulated
            ? null
            : Trulic.Cli.Output.GitHubActions.Simulate(inWorkflow: false);
        try
        {
            var app = new CommandApp();
            app.Configure(c => c.AddCommand<TCommand>(verb));
            var full = new string[args.Length + 1];
            full[0] = verb;
            Array.Copy(args, 0, full, 1, args.Length);
            var exit = app.Run(full, cancellationToken);
            return (exit, test.Output + stdout, stderr.ToString());
        }
        finally
        {
            AnsiConsole.Console = original;
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }
}

[CollectionDefinition("CliConsole", DisableParallelization = true)]
public sealed class CliConsoleGroup { }
