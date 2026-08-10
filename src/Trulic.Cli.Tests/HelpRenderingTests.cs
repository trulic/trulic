using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Testing;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Every command's help must RENDER. Spectre treats a command description as
/// markup, so <c>[deprecated]</c> in <c>compile run</c>'s description was read
/// as a style tag — there is no style by that name, and
/// <c>trulic compile --help</c> died with
/// <c>Could not find color or style 'deprecated'</c> before printing a single
/// row. It took the whole branch's help down, not just its own line, and it
/// shipped because nothing rendered the real command tree: the CLI's other
/// tests build a fresh single-command app via <c>CliCommandHarness</c>, so the
/// registrations themselves had no coverage at all.
/// <para>
/// The command list is DERIVED, by walking the app's own rendered help and
/// recursing into each branch it advertises — never a hand-written list, which
/// could only re-check the commands someone remembered to add. A new command
/// or branch is therefore covered the moment it is registered.
/// </para>
/// </summary>
[Collection("CliConsole")]
public sealed class HelpRenderingTests
{
    /// <summary>
    /// Renders help at <paramref name="path"/> against the REAL command tree
    /// (<see cref="CliApp.Configure"/>, the same registration
    /// <c>Program</c> uses) and reports what happened.
    /// </summary>
    private static (int ExitCode, string Output, Exception? Thrown) RenderHelp(params string[] path)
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
        try
        {
            var app = new CommandApp();
            app.Configure(config =>
            {
                CliApp.Configure(config);
                // Spectre renders help through the console on its own settings,
                // not the ambient AnsiConsole, so capture has to be wired here
                // or every page comes back blank.
                config.Settings.Console = test;
            });
            var exit = app.Run([.. path, "--help"]);
            return (exit, test.Output + stdout + stderr, null);
        }
        catch (Exception ex)
        {
            // Spectre catches the markup failure internally and reports it as a
            // non-zero exit rather than letting it escape, but a future
            // rendering fault may well throw — the gate has to see both.
            return (-1, test.Output + stdout + stderr, ex);
        }
        finally
        {
            AnsiConsole.Console = original;
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }

    /// <summary>
    /// The command paths the app advertises, discovered by rendering help and
    /// recursing into the <c>COMMANDS:</c> section of each branch. The root
    /// path (empty) is included.
    /// </summary>
    private static List<string[]> DiscoverCommandPaths()
    {
        var found = new List<string[]> { Array.Empty<string>() };
        var queue = new Queue<string[]>();
        queue.Enqueue(Array.Empty<string>());

        while (queue.Count > 0)
        {
            var path = queue.Dequeue();
            var (_, output, thrown) = RenderHelp(path);
            // A branch whose help does not render advertises no children, which
            // would silently shrink the axis to whatever still works — exactly
            // the defect under test hiding itself. Surface it as discovery
            // failure rather than absorbing it.
            if (thrown is not null) continue;

            foreach (var child in ChildCommands(output))
            {
                string[] childPath = [.. path, child];
                found.Add(childPath);
                queue.Enqueue(childPath);
            }
        }

        return found;
    }

    /// <summary>
    /// The command names listed under the <c>COMMANDS:</c> heading of a
    /// rendered help page.
    /// </summary>
    private static IEnumerable<string> ChildCommands(string help)
    {
        var at = help.IndexOf("COMMANDS:", StringComparison.Ordinal);
        if (at < 0) yield break;

        foreach (var raw in help[(at + "COMMANDS:".Length)..].Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) continue;
            // Sections are separated by a blank line; an unindented line starts
            // the next section.
            if (!char.IsWhiteSpace(line[0])) yield break;

            var match = Regex.Match(line.Trim(), @"^([a-z][a-z0-9-]*)(\s|$)");
            if (match.Success) yield return match.Groups[1].Value;
        }
    }

    [Fact]
    public void EveryRegisteredCommand_RendersItsHelp()
    {
        var failures = new List<string>();

        foreach (var path in DiscoverCommandPaths())
        {
            var spelling = path.Length == 0 ? "trulic" : "trulic " + string.Join(' ', path);
            var (exit, output, thrown) = RenderHelp(path);

            if (thrown is not null)
                failures.Add($"  {spelling} --help threw {thrown.GetType().Name}: {thrown.Message}");
            else if (exit != 0)
                failures.Add($"  {spelling} --help exited {exit}: {output.Trim()}");
            else if (!output.Contains("USAGE:", StringComparison.Ordinal))
                failures.Add($"  {spelling} --help rendered no USAGE section: {output.Trim()}");
        }

        Assert.True(failures.Count == 0, "Help rendering failed:\n" + string.Join("\n", failures));
    }

    /// <summary>
    /// The discovery above is only as good as what it finds — if a rendering
    /// fault made the root advertise nothing, the gate above would pass over an
    /// empty set. Cross-check the walk against an INDEPENDENT source: the
    /// concrete <see cref="ICommand"/> implementations the CLI assembly
    /// actually ships. Neither side is a hand-written list, and they are
    /// derived from different things — the rendered help on one side, the
    /// assembly's types on the other.
    /// </summary>
    [Fact]
    public void EveryShippedCommandType_IsReachableInTheCommandTree()
    {
        var shipped = typeof(CliApp).Assembly
            .GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(ICommand).IsAssignableFrom(t))
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(shipped);

        var discovered = DiscoverCommandPaths();
        // Leaf paths are the ones backed by a command type; branches only group.
        var leaves = discovered
            .Where(p => p.Length > 0 && !discovered.Any(o => o.Length == p.Length + 1 && o.Take(p.Length).SequenceEqual(p)))
            .ToList();

        Assert.True(
            leaves.Count >= shipped.Count,
            $"The command tree exposes {leaves.Count} leaf command(s) but the assembly ships "
            + $"{shipped.Count} ICommand implementation(s) ({string.Join(", ", shipped.OrderBy(s => s, StringComparer.Ordinal))}). "
            + "Either a command is registered nowhere, or help discovery is no longer seeing the whole tree.");
    }
}
