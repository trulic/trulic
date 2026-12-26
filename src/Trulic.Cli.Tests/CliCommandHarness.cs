using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Rendering;
using Spectre.Console.Testing;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Runs a single CLI command through a real <see cref="CommandApp"/> with the
/// global Spectre console and <see cref="Console.Out"/> redirected per async
/// execution flow via <see cref="AsyncLocal{T}"/> so test classes can run in
/// parallel without sharing captured output.
/// </summary>
internal static class CliCommandHarness
{
    private static readonly object InstallLock = new();
    private static bool Installed;
    private static readonly AsyncLocal<IAnsiConsole?> ConsoleOverride = new();
    private static readonly AsyncLocal<TextWriter?> OutOverride = new();
    private static readonly AsyncLocal<TextWriter?> ErrOverride = new();

    internal static void InstallAsyncLocalConsole()
    {
        if (Volatile.Read(ref Installed)) return;
        lock (InstallLock)
        {
            if (Installed) return;
            AnsiConsole.Console = new RoutingAnsiConsole(AnsiConsole.Console);
            Console.SetOut(new RoutingTextWriter(Console.Out, OutOverride));
            Console.SetError(new RoutingTextWriter(Console.Error, ErrOverride));
            Volatile.Write(ref Installed, true);
        }
    }

    internal static IDisposable UseConsole(IAnsiConsole console, TextWriter? stdout = null, TextWriter? stderr = null)
    {
        InstallAsyncLocalConsole();
        var prevConsole = ConsoleOverride.Value;
        var prevOut = OutOverride.Value;
        var prevErr = ErrOverride.Value;
        ConsoleOverride.Value = console;
        if (stdout is not null) OutOverride.Value = stdout;
        if (stderr is not null) ErrOverride.Value = stderr;
        return new Scope(() =>
        {
            ConsoleOverride.Value = prevConsole;
            OutOverride.Value = prevOut;
            ErrOverride.Value = prevErr;
        });
    }

    private sealed class Scope(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    private sealed class RoutingAnsiConsole(IAnsiConsole fallback) : IAnsiConsole
    {
        private IAnsiConsole Target => ConsoleOverride.Value ?? fallback;
        public Profile Profile => Target.Profile;
        public IAnsiConsoleCursor Cursor => Target.Cursor;
        public IAnsiConsoleInput Input => Target.Input;
        public IExclusivityMode ExclusivityMode => Target.ExclusivityMode;
        public RenderPipeline Pipeline => Target.Pipeline;
        public void Clear(bool home) => Target.Clear(home);
        public void Write(IRenderable renderable) => Target.Write(renderable);
        public void WriteAnsi(Action<AnsiWriter> action) => Target.WriteAnsi(action);
    }

    private sealed class RoutingTextWriter(TextWriter fallback, AsyncLocal<TextWriter?> slot) : TextWriter
    {
        private TextWriter Target => slot.Value ?? fallback;
        public override Encoding Encoding => Target.Encoding;
        public override void Write(char value) => Target.Write(value);
        public override void Write(char[] buffer, int index, int count) => Target.Write(buffer, index, count);
        public override void Write(string? value) => Target.Write(value);
        public override void Write(ReadOnlySpan<char> buffer) => Target.Write(buffer);
        public override void WriteLine() => Target.WriteLine();
        public override void WriteLine(string? value) => Target.WriteLine(value);
        public override void WriteLine(ReadOnlySpan<char> buffer) => Target.WriteLine(buffer);
        public override void Flush() => Target.Flush();
        public override Task FlushAsync() => Target.FlushAsync();
    }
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
        var test = new TestConsole();
        test.Profile.Width = 200;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        using var _ = UseConsole(test, stdout, stderr);
        var app = new CommandApp();
        app.Configure(c =>
        {
            c.Settings.Console = test;
            c.AddCommand<TCommand>(verb);
        });
        var full = new string[args.Length + 1];
        full[0] = verb;
        Array.Copy(args, 0, full, 1, args.Length);
        var exit = app.Run(full, cancellationToken);
        return (exit, test.Output + stdout, stderr.ToString());
    }
}

[CollectionDefinition("CliConsole", DisableParallelization = true)]
public sealed class CliConsoleGroup { }
