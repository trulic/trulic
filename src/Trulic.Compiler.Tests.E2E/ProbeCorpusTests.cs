using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Sweeps the <c>probes/</c> corpus — verbatim repro modules captured from
/// adversarial review rounds (#615) — and classifies each probe against the
/// core invariant <em>"if <c>compile check</c> passes, the emitted C#
/// compiles"</em>. The classification is asserted against the probe's
/// committed <c>expected.txt</c> <b>exactly, in both directions</b>
/// (turnstile): a probe whose bug gets fixed flips classification and fails
/// this sweep until the manifest records the fix, and a regression flips it
/// back and fails again. See <c>probes/README.md</c> for the capture rule and
/// manifest format.
/// </summary>
public class ProbeCorpusTests
{
    private static string ProbesDir => Path.Combine(GoldenFile.RepoRoot(), "probes");

    public static TheoryData<string> ProbeDirectories()
    {
        var data = new TheoryData<string>();
        foreach (var dir in Directory.GetDirectories(ProbesDir).OrderBy(d => d, StringComparer.Ordinal))
            data.Add(Path.GetFileName(dir));
        return data;
    }

    [Fact]
    public void ProbeCorpus_IsNotEmpty()
    {
        // The corpus was seeded with the #592–#613 review batch; an empty
        // directory means the sweep below is vacuously green.
        Assert.True(Directory.GetDirectories(ProbesDir).Length >= 7,
            "probes/ should contain at least the seven seeded review probes.");
    }

    [Theory]
    [MemberData(nameof(ProbeDirectories))]
    public void Probe_MatchesCommittedClassification(string probeName)
    {
        var dir = Path.Combine(ProbesDir, probeName);
        var manifest = ProbeManifest.Load(Path.Combine(dir, "expected.txt"));

        var actual = InvariantClassifier.Classify(
            Directory.GetFiles(dir, "*.trulic").OrderBy(f => f, StringComparer.Ordinal).ToList());

        Assert.True(manifest.Matches(actual),
            $"Probe '{probeName}' is classified '{actual.Render()}' but expected.txt says " +
            $"'{manifest.Render()}' ({manifest.Issue}).\n" +
            "If you fixed the bug this probe reproduces, update expected.txt to the new " +
            "classification (and close the issue). If you did not touch this area, this is " +
            "a regression of the recorded state.\n" +
            $"Detail:\n{actual.Detail}");
    }

    [Theory]
    [MemberData(nameof(ProbeDirectories))]
    public void Probe_ManifestNamesAnIssue(string probeName)
    {
        var manifest = ProbeManifest.Load(Path.Combine(ProbesDir, probeName, "expected.txt"));
        Assert.Matches(@"^#\d+$", manifest.Issue);
    }
}

/// <summary>Parsed <c>expected.txt</c>: a status line and an issue line.</summary>
internal sealed record ProbeManifest(string Status, string? RequiredCode, string Issue)
{
    public static ProbeManifest Load(string path)
    {
        Assert.True(File.Exists(path), $"Probe manifest missing: {path}");
        string? status = null, code = null, issue = null;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith("status:", StringComparison.Ordinal))
            {
                var parts = line["status:".Length..].Trim()
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries);
                status = parts.Length > 0 ? parts[0] : null;
                code = parts.Length > 1 ? parts[1] : null;
            }
            else if (line.StartsWith("issue:", StringComparison.Ordinal))
            {
                issue = line["issue:".Length..].Trim();
            }
        }

        Assert.True(status is "clean" or "rejected" or "invariant-violation",
            $"{path}: status must be 'clean', 'rejected [TRULICnnnn]', or 'invariant-violation'; was '{status}'.");
        Assert.False(string.IsNullOrWhiteSpace(issue), $"{path}: an 'issue: #NNN' line is required.");
        return new ProbeManifest(status!, code, issue!);
    }

    public bool Matches(InvariantOutcome actual) =>
        Status == actual.Status
        && (RequiredCode is null || actual.DiagnosticCodes.Contains(RequiredCode));

    public string Render() => RequiredCode is null ? Status : $"{Status} {RequiredCode}";
}

/// <summary>
/// The one classifier for the check-pass ⇒ emit-compiles invariant, shared by
/// the probe sweep and the construct matrix: parse (a parse failure is a
/// harness bug, not an outcome), analyze, and — only when analysis is clean —
/// emit and compile under Roslyn.
/// </summary>
internal static class InvariantClassifier
{
    public static InvariantOutcome Classify(IReadOnlyList<string> files) =>
        ClassifySources(files.Select(f => (Path.GetFileName(f), File.ReadAllText(f))).ToList());

    public static InvariantOutcome ClassifySources(IReadOnlyList<(string Name, string Source)> sources)
    {
        var modules = new List<Trulic.Compiler.Ast.ModuleDecl>();
        foreach (var (name, source) in sources)
        {
            // A probe or matrix cell that does not parse tests nothing — the
            // "reports a diagnostic" arm of the invariant must never be
            // dischargeable by a syntax error in the fixture itself.
            try
            {
                modules.Add(TrulicParser.Parse(source));
            }
            catch (ParseException ex)
            {
                Assert.Fail($"Fixture '{name}' failed to PARSE — fix the fixture, this is not a " +
                            $"classifiable outcome: {ex.Message}");
            }
        }

        var analysisErrors = Analysis.SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        if (analysisErrors.Count > 0)
        {
            var codes = analysisErrors.Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
            return new InvariantOutcome(
                "rejected", codes,
                string.Join(Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));
        }

        var emitted = modules.SelectMany(m => CSharpEmitter.Emit(m, modules)).ToList();
        var trees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();
        var compilation = CSharpCompilation.Create(
            "ProbeAssembly", trees, RoslynReferences.Shared, RoslynReferences.NrtStrictOptions);
        var roslynErrors = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        if (roslynErrors.Count == 0)
            return new InvariantOutcome("clean", [], "");

        var detail = string.Join(Environment.NewLine,
            roslynErrors.Take(10).Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}"));
        return new InvariantOutcome("invariant-violation", [], detail);
    }
}

internal sealed record InvariantOutcome(string Status, IReadOnlyList<string> DiagnosticCodes, string Detail)
{
    public string Render() =>
        DiagnosticCodes.Count == 0 ? Status : $"{Status} [{string.Join(", ", DiagnosticCodes)}]";
}
