using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// One verification row, in the vocabulary both surfaces share: the manifest's
/// entry name, the four-state outcome, and the source position. These five
/// fields are what the dogfood gate diffs (ADR-0025).
/// </summary>
public sealed record CorpusRow(string Name, string State, string SourceFile, int Line, int Column)
{
    public override string ToString() => string.Format(
        CultureInfo.InvariantCulture,
        "{0} [{1}] {2}({3},{4})", Name, State, SourceFile, Line, Column);
}

/// <summary>
/// A TRX row for a build check rather than an example, such as a coverage
/// diagnostic or a skipped mutation step. It carries the TRX outcome, because
/// a build check has no four-state word (ADR-0002).
/// </summary>
public sealed record BuildCheckRow(string Name, string Outcome, string SourceFile, int Line, int Column)
{
    public override string ToString() => string.Format(
        CultureInfo.InvariantCulture,
        "{0} [{1}] {2}({3},{4})", Name, Outcome, SourceFile, Line, Column);
}

/// <summary>The TRX <c>ResultSummary</c>: its outcome and its counters.</summary>
public sealed record TrxSummary(string Outcome, int Total, int Passed, int Failed, int Error, int NotExecuted);

/// <summary>
/// A corpus prepared for the dogfood gate: the domain assembly an adopter's
/// build produces, and the rows <c>trulic compile</c> reports for the same
/// <c>.trulic</c> files.
/// <para>
/// The two sides reach the manifest by different routes. The framework reads a
/// domain assembly the source generator built through MSBuild; the CLI compiles
/// the same sources in memory and runs the result. That is what makes the diff
/// worth taking: a discovery gap, a naming drift, or a lost source position
/// shows up on one side only.
/// </para>
/// <para>
/// The CLI side is read from its TRX report rather than its console output.
/// TRX carries the entry name, the exact four-state word, and file, line and
/// column; the console renders the same facts through a width-dependent
/// layout.
/// </para>
/// </summary>
public abstract class DogfoodCorpus
{
    private static readonly XNamespace Trx =
        "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    /// <param name="project">
    /// The domain project an adopter would build, relative to the repository root.
    /// </param>
    /// <param name="systemRoot">
    /// The folder that holds the corpus's <c>trulic.json</c>, relative to the
    /// repository root. The CLI uses its config in the copy.
    /// </param>
    /// <param name="corpusPath">
    /// The corpus the CLI copies and builds, relative to the repository root.
    /// </param>
    /// <param name="buildChecks">
    /// The names of the TRX rows the CLI reports for build checks. Every other
    /// row must be an example that states its four-state word.
    /// </param>
    protected DogfoodCorpus(
        string project, string systemRoot, string corpusPath, IReadOnlyCollection<string>? buildChecks = null)
    {
        var configuration = DotnetCli.Configuration;
        RepositoryRoot = Path.GetFullPath(DotnetCli.Recorded("TrulicRepositoryRoot"));
        var projectFile = Path.GetFullPath(Path.Combine(RepositoryRoot, project));
        ProjectDirectory = Path.GetDirectoryName(projectFile)!;
        OutputDirectory = Path.Combine(ProjectDirectory, "bin", configuration, "net11.0");

        var build = DotnetCli.Run(
            $"build \"{projectFile}\" -c {configuration} --nologo",
            ProjectDirectory);
        BuildSucceeded = build.ExitCode == 0;
        BuildLog = build.Output;

        var report = Path.Combine(
            Path.GetTempPath(), "trulic-dogfood-" + Guid.NewGuid().ToString("N") + ".trx");
        var copy = Path.Combine(Path.GetTempPath(), "trulic-dogfood-system-" + Guid.NewGuid().ToString("N"));
        try
        {
            // The build writes docs and verification evidence in the copy.
            // Rows are mapped back onto the checkout.
            var root = Path.GetFullPath(Path.Combine(RepositoryRoot, systemRoot));
            var corpus = Path.GetFullPath(Path.Combine(RepositoryRoot, corpusPath));
            CopySystem(root, corpus, copy);
            var verify = DotnetCli.Run(
                $"\"{Path.GetFullPath(DotnetCli.Recorded("TrulicCliAssembly"))}\" compile "
                + $"--report \"trx={report}\"",
                copy);
            CliExitCode = verify.ExitCode;
            CliLog = verify.Output;
            CliRecordedMutations = File.Exists(Path.Combine(copy, ".trulic", "mutation-results.json"));
            if (File.Exists(report))
            {
                var trx = ReadTrx(report, copy, buildChecks ?? []);
                string OnCheckout(string file) => Path.GetFullPath(Path.GetRelativePath(copy, file), root);
                CliRows = trx.Examples.Select(row => row with { SourceFile = OnCheckout(row.SourceFile) }).ToList();
                CliBuildChecks = trx.BuildChecks.Select(row => row with { SourceFile = OnCheckout(row.SourceFile) }).ToList();
                CliSummary = trx.Summary;
                CliOutcomes = trx.Outcomes;
            }
        }
        finally
        {
            if (File.Exists(report)) File.Delete(report);
            if (Directory.Exists(copy)) Directory.Delete(copy, recursive: true);
        }
    }

    /// <summary>
    /// Copies the root config and the corpus at its root-relative path.
    /// Copy files beside each source so an extern can reach its implementation.
    /// A workspace root keeps only the members the copy holds.
    /// </summary>
    private static void CopySystem(string root, string corpus, string destination)
    {
        if (!string.Equals(root, corpus, StringComparison.Ordinal))
        {
            var prefix = Path.GetRelativePath(root, corpus).Replace('\\', '/') + "/";
            var config = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "trulic.json")))!.AsObject();
            if (config["exclude"] is JsonArray excludes)
            {
                // The repository's exclusions are rooted in their source folders.
                for (var i = excludes.Count - 1; i >= 0; i--)
                {
                    if (!excludes[i]!.GetValue<string>().StartsWith(prefix, StringComparison.Ordinal))
                        excludes.RemoveAt(i);
                }
            }
            if (config["projects"] is JsonArray projects)
            {
                for (var i = projects.Count - 1; i >= 0; i--)
                {
                    if (!(projects[i]!.GetValue<string>().TrimEnd('/') + "/").StartsWith(prefix, StringComparison.Ordinal))
                        projects.RemoveAt(i);
                }
            }
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(destination, "trulic.json"), config.ToJsonString());
        }

        var pending = new Stack<string>([corpus]);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                if (Path.GetFileName(child) is not ("bin" or "obj" or ".git" or ".trulic" or "node_modules"))
                    pending.Push(child);
            }
            var files = Directory.GetFiles(directory);
            var holdsSource = files.Any(file => file.EndsWith(".trulic", StringComparison.Ordinal));
            foreach (var file in files)
            {
                if (!holdsSource && Path.GetFileName(file) != "trulic.json")
                    continue;
                var target = Path.Combine(destination, Path.GetRelativePath(root, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }
    }

    public string RepositoryRoot { get; }

    public string ProjectDirectory { get; }

    /// <summary>Where the framework probes for manifest-bearing assemblies.</summary>
    public string OutputDirectory { get; }

    public bool BuildSucceeded { get; }

    public string BuildLog { get; }

    public int CliExitCode { get; }

    public string CliLog { get; }

    public bool CliRecordedMutations { get; }

    /// <summary>The examples the CLI reports, in TRX order.</summary>
    public IReadOnlyList<CorpusRow> CliRows { get; } = [];

    /// <summary>The build checks the CLI reports, in TRX order.</summary>
    public IReadOnlyList<BuildCheckRow> CliBuildChecks { get; } = [];

    /// <summary>The TRX outcome of every row, examples and build checks.</summary>
    public IReadOnlyList<string> CliOutcomes { get; } = [];

    /// <summary>The TRX summary, or null when the CLI wrote no report.</summary>
    public TrxSummary? CliSummary { get; }

    /// <summary>
    /// A recorded path onto the one string both surfaces can be compared by.
    /// The manifest holds the path the compiler saw, which the fixture's
    /// project reaches through <c>..</c> segments; the CLI reports a path
    /// relative to where it ran.
    /// </summary>
    public static string Canonical(string sourceFile, string baseDirectory) =>
        string.IsNullOrEmpty(sourceFile)
            ? sourceFile
            : Path.GetFullPath(sourceFile, baseDirectory);

    private static (List<CorpusRow> Examples, List<BuildCheckRow> BuildChecks, List<string> Outcomes, TrxSummary Summary)
        ReadTrx(string path, string baseDirectory, IReadOnlyCollection<string> buildChecks)
    {
        var document = XDocument.Load(path);

        var locations = document
            .Descendants(Trx + "UnitTest")
            .ToDictionary(
                test => Attribute(test, "id"),
                test => test.Element(Trx + "Description")?.Value ?? string.Empty,
                StringComparer.Ordinal);

        var checkNames = new HashSet<string>(buildChecks, StringComparer.Ordinal);
        var examples = new List<CorpusRow>();
        var checks = new List<BuildCheckRow>();
        var outcomes = new List<string>();
        foreach (var result in document.Descendants(Trx + "UnitTestResult"))
        {
            var name = Attribute(result, "testName");
            var outcome = Attribute(result, "outcome");
            var (file, line, column) = SplitLocation(locations[Attribute(result, "testId")]);
            outcomes.Add(outcome);
            if (checkNames.Contains(name))
            {
                checks.Add(new BuildCheckRow(name, outcome, Canonical(file, baseDirectory), line, column));
                continue;
            }
            var state = State(result, name);
            Assert.True(TrxOutcome(state) == outcome,
                $"the TRX report gives the example '{name}' the outcome '{outcome}' for the state '{state}'");
            examples.Add(new CorpusRow(name, state, Canonical(file, baseDirectory), line, column));
        }

        var summary = document.Descendants(Trx + "ResultSummary").Single();
        var counters = summary.Elements(Trx + "Counters").Single();
        int Count(string name) => int.Parse(Attribute(counters, name), CultureInfo.InvariantCulture);
        return (examples, checks, outcomes, new TrxSummary(
            Attribute(summary, "outcome"),
            Count("total"), Count("passed"), Count("failed"), Count("error"), Count("notExecuted")));
    }

    private static string Attribute(XElement element, string name)
    {
        var value = element.Attribute(name)?.Value;
        Assert.False(string.IsNullOrEmpty(value),
            $"the TRX report's <{element.Name.LocalName}> carries no '{name}' attribute");
        return value!;
    }

    /// <summary>
    /// The four-state word, which TRX carries in the row's standard output
    /// because its own outcome set has no <c>Unverified</c> to collapse onto.
    /// </summary>
    private static string State(XElement result, string name)
    {
        const string marker = "State: ";
        var standardOutput = result.Descendants(Trx + "StdOut").FirstOrDefault()?.Value ?? string.Empty;
        var first = standardOutput.Split('\n')[0];
        Assert.True(first.StartsWith(marker, StringComparison.Ordinal),
            $"the TRX row '{name}' states no state, and the corpus names no build check by that name:\n{standardOutput}");
        return first[marker.Length..].Trim();
    }

    /// <summary>
    /// The TRX outcome of each four-state word. A word outside the four fails
    /// here, so a malformed state cannot reach the diff.
    /// </summary>
    private static string TrxOutcome(string state) => state switch
    {
        "Verified" => "Passed",
        "Failed" or "Unverified" => "Failed",
        "Refused" => "NotExecuted",
        _ => throw new Xunit.Sdk.XunitException($"the TRX report names the state '{state}', which no Trulic state names"),
    };

    private static (string SourceFile, int Line, int Column) SplitLocation(string description)
    {
        var open = description.LastIndexOf('(');
        var close = description.LastIndexOf(')');
        var comma = open < 0 ? -1 : description.IndexOf(',', open);
        Assert.True(open > 0 && comma > open && close > comma,
            $"the TRX report's description '{description}' is not a 'file(line,column)' position");

        return (
            description[..open],
            int.Parse(description[(open + 1)..comma], CultureInfo.InvariantCulture),
            int.Parse(description[(comma + 1)..close], CultureInfo.InvariantCulture));
    }
}
