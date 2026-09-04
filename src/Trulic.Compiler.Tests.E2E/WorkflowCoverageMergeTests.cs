using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// What the coverage gate must be able to say about its own number: which tool
/// counted it, that the tool is pinned, that the merge gives the same answer
/// twice, and where each floor comes from.
/// </summary>
/// <remarks>
/// <b>The defect.</b> The gate merged every suite's report with
/// <c>dotnet-coverage merge</c>, which unions conflicting per-line
/// <c>&lt;conditions&gt;</c> sets in an order it does not fix. Eight merges of
/// one set of reports gave seven branch totals, and CI failed a commit at 92.43%
/// and then passed the same commit on a re-run (#925). The gate's answer was a
/// function of the commit AND of the merge, so a red result stopped being
/// evidence.
/// <para>
/// <b>What this holds and what it cannot.</b> Determinism itself is measured by
/// the job, not here: the <c>test</c> job merges twice and compares the two
/// answers, so a tool that moves fails the gate that reads it. This class holds
/// the shape that measurement needs — one pinned tool, a gate that reads what
/// that tool wrote, two merges over one input, and a floor that names the
/// measurement it comes from. A tool that is deterministic today and moves
/// tomorrow is caught by the job; a workflow that stops asking is caught here.
/// </para>
/// <para>
/// <b>Where the readings are bounded.</b> A threshold is found in the workflow's
/// own environment, so a floor moved to job or step scope leaves this reading
/// with nothing and fails by name rather than passing over a value it cannot
/// see. The merge tool's own option spelling — <c>-reports:</c>,
/// <c>-targetdir:</c> — is read directly, which is admissible because the job
/// pins that tool by version: a swap makes these fail by name, which is the
/// point of reading them.
/// </para>
/// </remarks>
public class WorkflowCoverageMergeTests
{
    private const string WorkflowPath = ".github/workflows/dotnet-tests.yml";

    /// <summary>The report file the merge tool writes for <c>-reporttypes:Cobertura</c>.</summary>
    private const string CoberturaFileName = "Cobertura.xml";

    private static readonly Regex Measurement = new(
        @"Measured\s+(?<percent>\d+(?:\.\d+)?)%", RegexOptions.Compiled);

    /// <summary>
    /// The membership pin every class the draft-reachable job selects carries,
    /// for the reason <see cref="WorkflowDraftGateTests.EverySelectedClass_PinsItsOwnMembership"/>
    /// gives.
    /// </summary>
    [Fact]
    public void ThisGate_IsSelectedByTheJobThatRunsOnADraft() =>
        DraftProofJob.AssertSelects(typeof(WorkflowCoverageMergeTests));

    /// <summary>
    /// The merge tool is installed with an exact version.
    /// </summary>
    /// <remarks>
    /// The merged total is a property of the tool as much as of the reports:
    /// this tool keeps every condition record the per-suite reports carry, and
    /// another version may count a different population. A floating install
    /// makes the floor below a floor on a number nobody chose.
    /// </remarks>
    [Fact]
    public void TheMergeTool_IsInstalledWithAnExactVersion()
    {
        var installed = Installations(Gate().Scripts);

        Assert.True(
            installed.Count == 1,
            $"The coverage gate installs {installed.Count} dotnet tools: "
            + string.Join(", ", installed.Select(tool => tool.Package))
            + ". One tool merges the reports, and a second one leaves which tool counted the "
            + "number an open question.");

        var version = installed[0].Version;

        Assert.True(
            version is not null && Regex.IsMatch(version, @"^\d+\.\d+\.\d+"),
            $"'{installed[0].Package}' is installed as '{version ?? "no version"}'. The merged total "
            + "is a property of the tool, so the gate reads a number the tool version chose. Pin the "
            + "version at the install.");
    }

    /// <summary>
    /// The gate reads the report the pinned tool wrote, and reads nothing else.
    /// </summary>
    /// <remarks>
    /// The tool writes <c>&lt;targetdir&gt;/Cobertura.xml</c> rather than a path
    /// the command gives it, so the reading step names a path the merge step
    /// never spells. A gate reading a file the merge did not write finds no
    /// rate, and the floor then fails on an empty string rather than on the
    /// code.
    /// </remarks>
    [Fact]
    public void TheGateReads_TheReportsThePinnedToolWrites()
    {
        var gate = Gate();
        var written = MergedReports(gate);
        var read = gate.Scripts.SelectMany(XmlPaths).Distinct(StringComparer.Ordinal).ToList();

        Assert.NotEmpty(read);

        var unwritten = read.Where(path => !written.Contains(path, StringComparer.Ordinal)).ToList();

        Assert.True(
            unwritten.Count == 0,
            "The coverage gate reads reports the merge does not write: "
            + string.Join(", ", unwritten) + ". The merge writes "
            + string.Join(", ", written) + ".");

        Assert.Contains(XmlPaths(ThresholdScript(gate)), path => written.Contains(path, StringComparer.Ordinal));
    }

    /// <summary>
    /// The merge is taken twice over one set of reports, and one step reads both
    /// answers.
    /// </summary>
    /// <remarks>
    /// This is the claim CI re-takes on every run: two merges of one input, and
    /// a step that reads both. What it cannot see is that the step COMPARES
    /// them — a reading of shell text does not know what the shell decides — so
    /// the step's own failure message carries that, and the step exits non-zero
    /// on a difference.
    /// </remarks>
    [Fact]
    public void TheMerge_IsTakenTwiceOverTheSameReports()
    {
        var gate = Gate();
        var merges = Merges(gate);

        Assert.True(
            merges.Count >= 2,
            $"The coverage gate merges {merges.Count} time(s). One merge cannot report that the tool "
            + "gave a different answer for the same reports, which is the defect #925 measured.");

        var inputs = merges.Select(words => Option(words, "-reports")).Distinct(StringComparer.Ordinal).ToList();

        Assert.True(
            inputs.Count == 1 && inputs[0] is not null,
            "The merges read different reports: " + string.Join(", ", inputs)
            + ". Two answers over two inputs say nothing about the tool.");

        var written = MergedReports(gate);

        Assert.True(
            written.Count == merges.Count,
            $"{merges.Count} merges write {written.Count} distinct reports. A merge overwriting "
            + "another's report leaves one answer, and the comparison then holds a file against "
            + "itself.");

        Assert.True(
            gate.Scripts.Any(script => written.All(path => XmlPaths(script).Contains(path, StringComparer.Ordinal))),
            "No step of the coverage gate reads every merged report: "
            + string.Join(", ", written) + ". A second merge nothing reads is a step that cannot fail.");
    }

    /// <summary>
    /// Every figure the gate prints names the tool that counted it.
    /// </summary>
    /// <remarks>
    /// The population this tool counts is about 8000 branches larger than the
    /// one the gate reported before #925, because it keeps every condition
    /// record rather than merging the conflicting sets away. A branch figure
    /// from before that commit does not compare with one after it, and a reader
    /// holding two numbers side by side has no other way to know.
    /// </remarks>
    [Fact]
    public void EveryFigureTheGatePrints_NamesTheToolThatCountedIt()
    {
        var gate = Gate();
        var tool = ToolCommand(gate);
        var script = ThresholdScript(gate);

        var summary = Lines(script).Where(line => line.Contains("GITHUB_STEP_SUMMARY", StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(summary);

        Assert.True(
            summary.Exists(line => line.Contains(tool, StringComparison.OrdinalIgnoreCase)),
            "The step summary reports a coverage figure and does not say which tool counted it:\n"
            + string.Join('\n', summary)
            + $"\nThe merge is '{tool}', and a figure from another merge is another population.");

        var failures = Lines(script).Where(line => line.Contains("::error::", StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(failures);

        var anonymous = failures
            .Where(line => !line.Contains(tool, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.True(
            anonymous.Count == 0,
            "The coverage gate fails with a figure and does not say which tool counted it:\n"
            + string.Join('\n', anonymous)
            + $"\nThe merge is '{tool}', and its population is not the one an earlier gate reported.");
    }

    /// <summary>
    /// Every floor records the measurement it comes from, and sits below it.
    /// </summary>
    /// <remarks>
    /// A floor above its own measurement fails the commit it was derived from. A
    /// floor equal to it fails on the first movement in either direction, which
    /// is what 92.5 against a measured 92.54 was. The measurement is read from
    /// the comment the value carries, so a floor moved without a re-measurement
    /// fails here rather than in a build somebody re-runs.
    /// </remarks>
    [Fact]
    public void EveryFloor_RecordsTheMeasurementItComesFrom()
    {
        var gate = Gate();
        var tool = ToolCommand(gate);
        var text = TestingDocuments.Text(WorkflowPath);

        Assert.NotEmpty(gate.Thresholds);

        foreach (var (name, floor) in gate.Thresholds.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var derivation = CommentAbove(text, name);

            Assert.True(
                derivation.Contains(tool, StringComparison.OrdinalIgnoreCase),
                $"{name} carries no note of which tool measured it: \"{derivation}\". The floor is a "
                + $"floor on what '{tool}' counts, and the same code under another merge is another "
                + "number.");

            var measured = Measurement.Match(derivation);

            Assert.True(
                measured.Success,
                $"{name} carries no measurement it comes from: \"{derivation}\". Write "
                + "\"Measured <percent>%\" beside the value, so a floor raised past the code that "
                + "produced it fails here.");

            var percent = decimal.Parse(
                measured.Groups["percent"].Value, NumberStyles.Number, CultureInfo.InvariantCulture);

            Assert.True(
                percent > floor,
                $"{name} is {floor}% and the measurement beside it is {percent}%. A floor at or above "
                + "its own measurement fails the commit it was derived from.");
        }
    }

    // ---- the workflow --------------------------------------------------------

    /// <summary>The coverage gate: its scripts and the floors it compares against.</summary>
    private sealed record GateJob(string Name, IReadOnlyList<string> Scripts, IReadOnlyDictionary<string, decimal> Thresholds);

    /// <summary>
    /// The job that decides on coverage, found by what it reads rather than by
    /// its name.
    /// </summary>
    /// <remarks>
    /// A job renamed keeps deciding, and a gate keyed by the old name would then
    /// hold nothing. The job is the one whose commands read a numeric variable
    /// the workflow's environment declares. A second such job fails rather than
    /// letting this pick one.
    /// </remarks>
    private static GateJob Gate()
    {
        var numeric = NumericEnvironment();
        var found = new List<GateJob>();

        foreach (var (key, job) in Jobs().Children)
        {
            var scripts = Scripts(job);
            var read = numeric
                .Where(entry => scripts.Any(script => Reads(script, entry.Key)))
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);

            if (read.Count > 0)
            {
                found.Add(new GateJob(((YamlScalarNode)key).Value!, scripts, read));
            }
        }

        Assert.True(
            found.Count == 1,
            $"{found.Count} jobs of {WorkflowPath} read a numeric variable from the workflow's "
            + "environment: " + string.Join(", ", found.Select(job => job.Name))
            + ". This gate reads the one that decides on coverage, and it cannot choose between two.");

        return found[0];
    }

    private static YamlMappingNode Jobs() =>
        (YamlMappingNode)WorkflowYaml.Child(WorkflowYaml.Root(WorkflowPath), "jobs")!;

    /// <summary>Every <c>run:</c> script a job's steps carry, in order.</summary>
    private static List<string> Scripts(YamlNode job) =>
        WorkflowYaml.Child(job, "steps") is YamlSequenceNode steps
            ? steps.Children.Select(step => WorkflowYaml.Scalar(step, "run")).OfType<string>().ToList()
            : [];

    /// <summary>
    /// Every value the workflow's own environment holds that reads as a number.
    /// </summary>
    /// <remarks>
    /// The population is the environment rather than a list of names, so a
    /// second floor added beside these two is held to the same rules. A numeric
    /// variable that is not a floor pays for that by needing a derivation
    /// comment, which is the safe direction: the alternative credits a floor
    /// nobody wrote down.
    /// </remarks>
    private static Dictionary<string, decimal> NumericEnvironment()
    {
        var values = new Dictionary<string, decimal>(StringComparer.Ordinal);

        if (WorkflowYaml.Child(WorkflowYaml.Root(WorkflowPath), "env") is not YamlMappingNode environment)
        {
            return values;
        }

        foreach (var (key, value) in environment.Children)
        {
            if (key is YamlScalarNode { Value: { } name }
                && value is YamlScalarNode { Value: { } text }
                && decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
            {
                values[name] = number;
            }
        }

        return values;
    }

    /// <summary>Whether a script reads a variable, in either spelling the shell has.</summary>
    private static bool Reads(string script, string name) =>
        ShellScript.Commands(script)
            .Any(command => Regex.IsMatch(command, @"\$\{?" + Regex.Escape(name) + @"\}?"));

    /// <summary>The one script that compares a figure against a floor.</summary>
    private static string ThresholdScript(GateJob gate)
    {
        var scripts = gate.Scripts
            .Where(script => gate.Thresholds.Keys.Any(name => Reads(script, name)))
            .ToList();

        Assert.True(
            scripts.Count == 1,
            $"{scripts.Count} steps of the '{gate.Name}' job read a coverage floor. This gate reads "
            + "the one that reports the figure, and it cannot choose between two.");

        return scripts[0];
    }

    // ---- the tool ------------------------------------------------------------

    /// <summary>A tool the job installs, and the version it pins.</summary>
    private sealed record Installed(string Package, string? Version);

    private static List<Installed> Installations(IEnumerable<string> scripts)
    {
        var installs = new List<Installed>();

        foreach (var words in Commands(scripts))
        {
            var at = InstallVerb(words);
            if (at < 0) continue;

            string? package = null;
            string? version = null;

            for (var index = at + 1; index < words.Count; index++)
            {
                var word = words[index];

                if (word.StartsWith("--version=", StringComparison.Ordinal))
                {
                    version = word["--version=".Length..];
                }
                else if (string.Equals(word, "--version", StringComparison.Ordinal))
                {
                    version = index + 1 < words.Count ? words[index + 1] : null;
                    index++;
                }
                else if (!word.StartsWith('-'))
                {
                    package ??= word;
                }
            }

            if (package is not null)
            {
                installs.Add(new Installed(package, version));
            }
        }

        return installs;
    }

    /// <summary>Where <c>dotnet tool install</c> ends in a command's words.</summary>
    private static int InstallVerb(List<string> words)
    {
        for (var index = 0; index + 2 < words.Count; index++)
        {
            if (words[index] == "dotnet" && words[index + 1] == "tool" && words[index + 2] == "install")
            {
                return index + 2;
            }
        }

        return -1;
    }

    /// <summary>
    /// The word that runs the installed tool. A dotnet tool's command is a
    /// segment of its package name, so the name the job installs answers this
    /// rather than a spelling kept here.
    /// </summary>
    private static string ToolCommand(GateJob gate)
    {
        var merges = Merges(gate);
        Assert.NotEmpty(merges);
        return merges[0][0] == "dotnet" ? merges[0][1] : merges[0][0];
    }

    /// <summary>Every command of the job that runs the installed tool.</summary>
    private static List<List<string>> Merges(GateJob gate)
    {
        var installed = Installations(gate.Scripts);
        Assert.NotEmpty(installed);

        var segments = installed
            .SelectMany(tool => tool.Package.Split('-'))
            .Where(segment => segment.Length > 0 && segment != "dotnet")
            .Concat(installed.Select(tool => tool.Package))
            .ToHashSet(StringComparer.Ordinal);

        var invocations = new List<List<string>>();

        foreach (var words in Commands(gate.Scripts))
        {
            if (InstallVerb(words) >= 0) continue;

            var command = words[0] == "dotnet" && words.Count > 1 ? words[1] : words[0];

            if (segments.Contains(command))
            {
                invocations.Add(words);
            }
        }

        return invocations;
    }

    /// <summary>The reports the merges write: one per target directory.</summary>
    private static List<string> MergedReports(GateJob gate)
    {
        var reports = new List<string>();

        foreach (var words in Merges(gate))
        {
            var target = Option(words, "-targetdir");

            Assert.True(
                target is not null,
                "A merge names no target directory: " + string.Join(' ', words)
                + ". The report it writes is then a path this gate cannot follow.");

            var types = Option(words, "-reporttypes");

            Assert.True(
                types is not null && types.Contains("Cobertura", StringComparison.Ordinal),
                "A merge writes '" + (types ?? "no report type") + "'. The gate reads Cobertura "
                + "totals, and no other report type carries them.");

            reports.Add(target + "/" + CoberturaFileName);
        }

        return reports.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>One <c>-name:value</c> option of a command.</summary>
    private static string? Option(IEnumerable<string> words, string name) =>
        words
            .Select(word => word.Trim('"', '\''))
            .Where(word => word.StartsWith(name + ":", StringComparison.Ordinal))
            .Select(word => word[(name.Length + 1)..].Trim('"', '\''))
            .FirstOrDefault();

    // ---- the text ------------------------------------------------------------

    /// <summary>
    /// Every report file a script names. A word carrying an option prefix is
    /// left out: that is the merge naming its own input, not a gate reading a
    /// total.
    /// </summary>
    private static List<string> XmlPaths(string script) =>
        Commands([script])
            .SelectMany(words => words)
            .Where(word => !word.Contains(':', StringComparison.Ordinal))
            .Select(word => word.Contains('=', StringComparison.Ordinal)
                ? word[(word.LastIndexOf('=') + 1)..]
                : word)
            .Select(word => word.Trim('"', '\'', '(', ')', ';'))
            .Where(word => word.EndsWith(".xml", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static IEnumerable<List<string>> Commands(IEnumerable<string> scripts) =>
        scripts
            .SelectMany(ShellScript.Commands)
            .Select(ShellScript.Words)
            .Where(words => words.Count > 0);

    private static IEnumerable<string> Lines(string script) =>
        script.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0);

    /// <summary>
    /// The comment block a value carries: the run of comment lines directly
    /// above it, joined.
    /// </summary>
    /// <remarks>
    /// Read from the file's text rather than from the parsed document, because
    /// a comment is not YAML data. The derivation lives beside the value it
    /// derives, so a value moved without its comment arrives with none.
    /// </remarks>
    private static string CommentAbove(string text, string key)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var at = Array.FindIndex(lines, line => Regex.IsMatch(line, @"^\s*" + Regex.Escape(key) + @"\s*:"));

        Assert.True(at >= 0, $"{WorkflowPath} declares no '{key}', and this gate read one from it.");

        var block = new List<string>();

        for (var index = at - 1; index >= 0; index--)
        {
            var line = lines[index].Trim();
            if (!line.StartsWith('#')) break;
            block.Insert(0, line.TrimStart('#').Trim());
        }

        return string.Join(' ', block);
    }
}
