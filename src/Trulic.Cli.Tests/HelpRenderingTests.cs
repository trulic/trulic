using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Testing;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Every command's help must RENDER, and must render the SAME TEXT. Spectre
/// treats a command description as markup, so <c>[deprecated]</c> in
/// <c>compile run</c>'s description was read as a style tag — there is no style
/// by that name, and <c>trulic compile --help</c> died with
/// <c>Could not find color or style 'deprecated'</c> before printing a single
/// row. It took the whole branch's help down, not just its own line, and it
/// shipped because nothing rendered the real command tree: the CLI's other
/// tests build a fresh single-command app via <c>CliCommandHarness</c>, so the
/// registrations themselves had no coverage at all.
/// <para>
/// Rendered help is user-facing output, so it is pinned by the WHOLE text in a
/// consolidated golden (<c>Snapshots/help-pages.txt</c>), not by a
/// <c>USAGE:</c> substring: a dropped command row, a vanished description, or
/// corrupted help all passed the substring check. AGENTS.md, "output-producing
/// code must be pinned by the whole output". Refresh after an intentional
/// change with <c>UPDATE_GOLDENS=1</c>.
/// </para>
/// <para>
/// The command list is DERIVED three independent ways, and the three are
/// cross-checked against each other rather than compared by SIZE — a cardinality
/// check passes when one type is registered at two paths while another is
/// registered nowhere:
/// </para>
/// <list type="number">
///   <item>the app's own RENDERED HELP, walked and recursed into each advertised
///   branch (<see cref="DiscoverCommandPaths"/>);</item>
///   <item>the REGISTRATION RECORD that <see cref="CliApp.Configure(IConfigurator, ICollection{CommandRegistration})"/>
///   emits as it registers, carrying the command TYPE behind each path;</item>
///   <item>the concrete <see cref="ICommand"/> implementations the CLI ASSEMBLY
///   ships, found by reflection.</item>
/// </list>
/// </summary>
[Collection("CliConsole")]
public sealed class HelpRenderingTests
{
    /// <summary>
    /// Console width the goldens are rendered at. Spectre wraps and pads help
    /// columns to the profile width, so this is load-bearing for the golden:
    /// rendering at 80 produces different text than at 200.
    /// </summary>
    private const int PinnedWidth = 200;

    /// <summary>
    /// The application version used while rendering. <c>TrulicVersion.Current</c>
    /// is stamped by MinVer from the git tag and so differs between a local
    /// checkout and a CI runner; pinning it keeps the golden reproducible even
    /// if Spectre ever starts printing the version on a help page. That it does
    /// NOT today is asserted by
    /// <see cref="HelpPages_DoNotDependOnTheApplicationVersion"/>.
    /// </summary>
    private const string PinnedVersion = "0.0.0-pinned-for-golden";

    private static readonly string GoldenPath =
        Path.Combine(TestRepo.RepoRoot(), "src", "Trulic.Cli.Tests", "Snapshots", "help-pages.txt");

    /// <summary>
    /// Renders help at <paramref name="path"/> against the REAL command tree
    /// (<see cref="CliApp.Configure(IConfigurator)"/>, the same registration
    /// <c>Program</c> uses) and reports what happened.
    /// <para>
    /// Every input that could make the text vary between machines is pinned
    /// here — profile width and height, ANSI, colour system, unicode and
    /// interactivity, the culture, and the application version — so the golden
    /// is reproducible on a CI runner with a different terminal. The pinning is
    /// asserted, not assumed, by
    /// <see cref="HelpPages_AreIndependentOfTheAmbientConsoleAndCulture"/>.
    /// </para>
    /// </summary>
    private static (int ExitCode, string Output, Exception? Thrown) RenderHelp(
        string version, params string[] path)
    {
        var originalConsole = AnsiConsole.Console;
        var originalOut = Console.Out;
        var originalErr = Console.Error;
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;

        var test = new TestConsole();
        test.Profile.Width = PinnedWidth;
        test.Profile.Height = 100;
        test.Profile.Capabilities.Ansi = false;
        test.Profile.Capabilities.ColorSystem = ColorSystem.NoColors;
        test.Profile.Capabilities.Unicode = false;
        test.Profile.Capabilities.Interactive = false;

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        AnsiConsole.Console = test;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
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
                config.SetApplicationVersion(version);
            });
            var exit = app.Run([.. path, "--help"]);
            return (exit, Normalize(test.Output + stdout + stderr), null);
        }
        catch (Exception ex)
        {
            // Spectre catches the markup failure internally and reports it as a
            // non-zero exit rather than letting it escape, but a future
            // rendering fault may well throw — the gate has to see both.
            return (-1, Normalize(test.Output + stdout + stderr), ex);
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    private static (int ExitCode, string Output, Exception? Thrown) RenderHelp(params string[] path) =>
        RenderHelp(PinnedVersion, path);

    /// <summary>
    /// Normalizes line endings to LF and strips per-line trailing padding.
    /// Spectre right-pads every help column to the width of its longest row;
    /// that padding is not information the golden would otherwise lose (a
    /// description whose length changed shows up as the changed description),
    /// and trailing spaces in a committed file are the first thing an editor or
    /// a diff tool silently eats.
    /// </summary>
    private static string Normalize(string text) =>
        string.Join('\n', text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(line => line.TrimEnd()));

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
    /// The paths of the rendered tree that are backed by a command: every
    /// leaf, and a branch whose usage line marks its subcommand optional
    /// (<c>[COMMAND]</c>), because Spectre writes that only for a branch with
    /// a default command (a bare <c>trulic compile</c>, #922).
    /// </summary>
    private static List<string[]> DiscoverLeafPaths()
    {
        var discovered = DiscoverCommandPaths();
        return discovered
            .Where(p => p.Length > 0
                && (!discovered.Any(o => o.Length == p.Length + 1 && o.Take(p.Length).SequenceEqual(p))
                    || RenderHelp(p).Output.Contains(" [COMMAND]", StringComparison.Ordinal)))
            .ToList();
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

    /// <summary>
    /// The <c>(path, command type)</c> pairs <see cref="CliApp"/> records as it
    /// registers them — the second of the three derivations.
    /// </summary>
    private static List<CommandRegistration> RecordedRegistrations()
    {
        var record = new List<CommandRegistration>();
        var app = new CommandApp();
        app.Configure(config => CliApp.Configure(config, record));
        return record;
    }

    /// <summary>The concrete command types the CLI assembly ships.</summary>
    private static HashSet<Type> ShippedCommandTypes() =>
        [.. typeof(CliApp).Assembly
            .GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(ICommand).IsAssignableFrom(t))];

    /// <summary>The full help document: every discovered page, in path order.</summary>
    private static string RenderAllHelpPages(string version)
    {
        var sb = new StringBuilder();

        foreach (var path in DiscoverCommandPaths()
            .OrderBy(p => string.Join(' ', p), StringComparer.Ordinal))
        {
            var spelling = path.Length == 0 ? "trulic" : "trulic " + string.Join(' ', path);
            var (exit, output, thrown) = RenderHelp(version, path);

            sb.Append("=== ").Append(spelling).Append(" --help (exit ")
              .Append(thrown is null ? exit.ToString(CultureInfo.InvariantCulture) : "threw " + thrown.GetType().Name)
              .Append(") ===\n");
            sb.Append(output.TrimEnd('\n')).Append("\n\n");
        }

        return sb.ToString();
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
    /// The whole rendered help document, byte for byte. This is the pin that a
    /// dropped command row, a deleted description, or corrupted help text fails.
    /// </summary>
    [Fact]
    public void HelpPages_MatchGolden()
    {
        GoldenFile.AssertMatches(
            GoldenPath,
            RenderAllHelpPages(PinnedVersion),
            "Rendered CLI help drift — a command row, description, example, or option changed.");
    }

    /// <summary>
    /// The golden must not encode anything about the machine that rendered it.
    /// Renders the whole document again under a deliberately hostile ambient
    /// environment — a narrow truecolor ANSI console, a culture whose casing
    /// rules leave ASCII (<c>tr-TR</c>), and a contradicting <c>COLUMNS</c> —
    /// and requires identical text.
    /// </summary>
    [Fact]
    public void HelpPages_AreIndependentOfTheAmbientConsoleAndCulture()
    {
        var baseline = RenderAllHelpPages(PinnedVersion);

        var originalConsole = AnsiConsole.Console;
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        var originalColumns = Environment.GetEnvironmentVariable("COLUMNS");
        try
        {
            var hostile = new TestConsole();
            hostile.Profile.Width = 40;
            hostile.Profile.Capabilities.Ansi = true;
            hostile.Profile.Capabilities.ColorSystem = ColorSystem.TrueColor;
            hostile.Profile.Capabilities.Unicode = true;
            AnsiConsole.Console = hostile;
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            CultureInfo.CurrentUICulture = new CultureInfo("tr-TR");
            Environment.SetEnvironmentVariable("COLUMNS", "40");

            Assert.Equal(baseline, RenderAllHelpPages(PinnedVersion));
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
            Environment.SetEnvironmentVariable("COLUMNS", originalColumns);
        }
    }

    /// <summary>
    /// The version MinVer stamps differs per checkout, so the golden would flake
    /// if a help page printed it. Two different application versions must render
    /// the same document.
    /// </summary>
    [Fact]
    public void HelpPages_DoNotDependOnTheApplicationVersion()
    {
        Assert.Equal(
            RenderAllHelpPages("1.2.3"),
            RenderAllHelpPages("9.9.9-rc.4+deadbeef"));
    }

    /// <summary>
    /// The golden must not embed the BUILD's version. MinVer stamps
    /// <see cref="TrulicVersion.Current"/> from the git tag, so it differs
    /// between a local checkout and a CI runner (and between two CI runs across
    /// a release): a help page carrying it would make the golden fail on every
    /// machine but the one that generated it.
    /// <para>
    /// This is a distinct risk from
    /// <see cref="HelpPages_DoNotDependOnTheApplicationVersion"/>, which only
    /// varies the version handed to <c>SetApplicationVersion</c>. That test
    /// cannot see a version interpolated into a command DESCRIPTION — measured:
    /// appending <c>TrulicVersion.Current</c> to a description leaves it green
    /// and reddens only the golden, i.e. as a confusing CI-only failure. Assert
    /// the absence directly.
    /// </para>
    /// </summary>
    [Fact]
    public void HelpPages_DoNotEmbedTheBuildVersion()
    {
        var version = TrulicVersion.Current;
        // A degenerate version ("0.0.0" when the attribute is missing) is too
        // short to search for without false positives; the guard documents that
        // the check is only meaningful for a real MinVer stamp.
        Assert.True(version.Length >= 5 && version.Contains('.', StringComparison.Ordinal),
            $"Expected a dotted toolchain version to search for, got '{version}'.");

        var document = RenderAllHelpPages(PinnedVersion);

        Assert.False(
            document.Contains(version, StringComparison.Ordinal),
            $"Rendered help embeds the build version '{version}'. MinVer stamps it from the git "
            + "tag, so the committed golden would fail on any machine with a different version. "
            + "Keep the version out of help text (it belongs to `trulic --version`).");
    }

    /// <summary>
    /// Rendering at a different width really does change the text — without
    /// this, <see cref="HelpPages_AreIndependentOfTheAmbientConsoleAndCulture"/>
    /// could pass because nothing depends on width at all, and the width pin
    /// above would be certifying nothing.
    /// </summary>
    [Fact]
    public void PinnedWidth_IsLoadBearingForTheGolden()
    {
        var atPinnedWidth = RenderHelp([]).Output;

        var originalConsole = AnsiConsole.Console;
        var narrow = new TestConsole();
        narrow.Profile.Width = 60;
        narrow.Profile.Capabilities.Ansi = false;
        narrow.Profile.Capabilities.ColorSystem = ColorSystem.NoColors;
        AnsiConsole.Console = narrow;
        try
        {
            var app = new CommandApp();
            app.Configure(config =>
            {
                CliApp.Configure(config);
                config.Settings.Console = narrow;
                config.SetApplicationVersion(PinnedVersion);
            });
            app.Run(["--help"]);

            Assert.NotEqual(atPinnedWidth, Normalize(narrow.Output));
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
        }
    }

    /// <summary>
    /// Per-TYPE reachability, not cardinality. Comparing counts passes when one
    /// command type is registered at two leaf paths while another ships
    /// unreachable — the counts still match, and the help walk only ever sees
    /// registered paths, so it misses it too. Compare the complete SETS and
    /// report the symmetric difference.
    /// </summary>
    [Fact]
    public void EveryShippedCommandType_IsReachableInTheCommandTree()
    {
        var shipped = ShippedCommandTypes();
        Assert.NotEmpty(shipped);

        var registered = RecordedRegistrations();
        var registeredTypes = registered.Select(r => r.CommandType).ToHashSet();

        var unreachable = shipped.Except(registeredTypes).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var unknown = registeredTypes.Except(shipped).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

        Assert.True(
            unreachable.Count == 0 && unknown.Count == 0,
            "The command tree and the assembly's shipped commands disagree.\n"
            + $"  Shipped but registered nowhere: {(unreachable.Count == 0 ? "(none)" : string.Join(", ", unreachable))}\n"
            + $"  Registered but not a shipped command type: {(unknown.Count == 0 ? "(none)" : string.Join(", ", unknown))}");
    }

    /// <summary>
    /// One command type, one path. A type registered at two paths is what makes
    /// a cardinality comparison useless; assert the mapping is a bijection so
    /// the duplicate is named rather than absorbed.
    /// </summary>
    [Fact]
    public void EachShippedCommandType_IsRegisteredAtExactlyOnePath()
    {
        var duplicates = RecordedRegistrations()
            .GroupBy(r => r.CommandType)
            .Where(g => g.Count() > 1)
            .Select(g => $"  {g.Key.Name} is registered at: {string.Join(", ", g.Select(r => r.Spelling))}")
            .ToList();

        Assert.True(duplicates.Count == 0,
            "A command type is registered at more than one path:\n" + string.Join("\n", duplicates));
    }

    /// <summary>
    /// The registration record and the rendered help must describe the SAME
    /// tree. This is what catches a command registered without going through
    /// the recording helpers (present in help, absent from the record) and a
    /// command whose branch stopped advertising it (present in the record,
    /// absent from help).
    /// </summary>
    [Fact]
    public void RegistrationRecord_MatchesTheRenderedHelpTree()
    {
        var recorded = RecordedRegistrations()
            .Select(r => r.Spelling)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        var rendered = DiscoverLeafPaths()
            .Select(p => string.Join(' ', p))
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        var missingFromHelp = recorded.Except(rendered, StringComparer.Ordinal).ToList();
        var missingFromRecord = rendered.Except(recorded, StringComparer.Ordinal).ToList();

        Assert.True(
            missingFromHelp.Count == 0 && missingFromRecord.Count == 0,
            "The registration record and the rendered help tree disagree.\n"
            + $"  Registered but not advertised in help: {(missingFromHelp.Count == 0 ? "(none)" : string.Join(", ", missingFromHelp))}\n"
            + $"  Advertised in help but not recorded: {(missingFromRecord.Count == 0 ? "(none)" : string.Join(", ", missingFromRecord))}");
    }
}
