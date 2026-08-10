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
    public void ProbeIndex_MatchesCommittedList()
    {
        // Pins probe IDENTITIES, not a count (Codex review, PR #623): a
        // count-only floor lets a probe be deleted once the corpus grows past
        // it, silently dropping the regression it pinned. Removing a probe now
        // requires regenerating this golden — a reviewable act, allowed per
        // probes/README.md only when the construct leaves the language.
        var actual = string.Join("\n",
            Directory.GetDirectories(ProbesDir)
                .Select(Path.GetFileName)
                .OrderBy(n => n, StringComparer.Ordinal));
        GoldenFile.AssertMatches(
            Path.Combine(ProbesDir, "probes-index.txt"),
            actual,
            "The probe directory set drifted from probes/probes-index.txt. Adding a probe: " +
            "regenerate with UPDATE_GOLDENS=1. Removing one: that deletes a pinned regression — " +
            "see probes/README.md before you do.");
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

    // The manifest's own error paths. No seeded probe pins a diagnostic code,
    // so without these the code branch of Load is never executed and a typo
    // there would surface as a classification mismatch — i.e. read as a
    // product regression rather than as the manifest error it is.

    [Fact]
    public void Manifest_AcceptsARequiredCode_ThatIsDeclared()
    {
        var manifest = ProbeManifest.Load(
            WriteManifest("status: rejected TRULIC2098\nissue: #612\n"));

        Assert.Equal("rejected", manifest.Status);
        Assert.Equal("TRULIC2098", manifest.RequiredCode);
        Assert.Equal("#612", manifest.Issue);
        Assert.Equal("rejected TRULIC2098", manifest.Render());
    }

    [Theory]
    [InlineData("TRULIC2O98", "a letter O for a zero")]
    [InlineData("[TRULIC2098]", "the format's optionality brackets typed literally")]
    [InlineData("TRULIC9999", "a well-formed code nothing declares")]
    public void Manifest_RejectsAnUndeclaredCode(string code, string why)
    {
        var path = WriteManifest($"status: rejected {code}\nissue: #612\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.Contains(code, ex.Message, StringComparison.Ordinal);
        Assert.Contains("DiagnosticCodes", ex.Message, StringComparison.Ordinal);
        Assert.Contains(path, ex.Message, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(why));
    }

    [Fact]
    public void Manifest_RejectsACodeOnACleanStatus()
    {
        var path = WriteManifest("status: clean TRULIC2098\nissue: #612\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.Contains("'clean' takes no diagnostic codes", ex.Message, StringComparison.Ordinal);
        Assert.Contains(path, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_AcceptsAViolationFingerprint_AndMatchesItAsAnExactSet()
    {
        var manifest = ProbeManifest.Load(
            WriteManifest("status: invariant-violation CS0246 CS0103\nissue: #592\n"));

        Assert.Equal("invariant-violation", manifest.Status);
        Assert.Equal("invariant-violation CS0246 CS0103", manifest.Render());
        // Order-insensitive equality, but exact as a set: a gained or lost
        // failure mode must both drift.
        Assert.True(manifest.Matches(new InvariantOutcome("invariant-violation", ["CS0103", "CS0246"], "")));
        Assert.False(manifest.Matches(new InvariantOutcome("invariant-violation", ["CS0103"], "")));
        Assert.False(manifest.Matches(new InvariantOutcome("invariant-violation", ["CS0103", "CS0246", "CS0029"], "")));
        Assert.False(manifest.Matches(new InvariantOutcome("invariant-violation", ["CS0029"], "")));
    }

    [Fact]
    public void Manifest_RequiresAFingerprintOnAViolation()
    {
        var path = WriteManifest("status: invariant-violation\nissue: #592\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.Contains("must pin its Roslyn fingerprint", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_RejectsANonRoslynCodeOnAViolation()
    {
        var path = WriteManifest("status: invariant-violation TRULIC2098\nissue: #592\n");

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));
    }

    [Fact]
    public void Manifest_RejectsExtraTokensOnARejectedStatus()
    {
        var path = WriteManifest("status: rejected TRULIC2098 extra\nissue: #612\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.Contains("exactly the one refusing diagnostic code", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_RequiresACodeOnARejectedStatus()
    {
        // A bare 'rejected' would be satisfiable by ANY semantic error, so
        // removing the intended diagnostic could never drift the turnstile.
        var path = WriteManifest("status: rejected\nissue: #612\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.Contains("exactly the one refusing diagnostic code", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_RejectsDuplicateAndUnrecognizedLines()
    {
        var duplicated = WriteManifest("status: clean\nstatus: clean\nissue: #612\n");
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(duplicated));

        var unrecognized = WriteManifest("status: clean\nnote: hello\nissue: #612\n");
        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(unrecognized));
        Assert.Contains("unrecognized manifest line", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_RejectsAnUnknownStatus_AndDescribesTheAcceptedFormat()
    {
        var path = WriteManifest("status: broken\nissue: #612\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        // The message must describe the format Load actually parses: a bare
        // status word optionally followed by a code, not a bracketed literal.
        Assert.Contains("rejected TRULIC2098", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("[TRULIC", ex.Message, StringComparison.Ordinal);
        Assert.Contains("'broken'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_RequiresAnIssueLine()
    {
        var path = WriteManifest("status: invariant-violation\n");

        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ProbeManifest.Load(path));

        Assert.Contains("issue: #NNN", ex.Message, StringComparison.Ordinal);
        Assert.Contains(path, ex.Message, StringComparison.Ordinal);
    }

    private static string WriteManifest(string content)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-probe-manifest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "expected.txt");
        File.WriteAllText(path, content);
        return path;
    }
}

/// <summary>
/// Parsed <c>expected.txt</c>: a status line and an issue line. The status
/// line's codes depend on the status: <c>rejected</c> MUST pin the ONE
/// refusing Trulic diagnostic that must be among the errors (a bare
/// <c>rejected</c> would be satisfiable by any error); <c>invariant-violation</c>
/// MUST pin its Roslyn failure fingerprint — the exact sorted distinct CS ids
/// (Codex review, PR #623) — so a probe whose bug is fixed but which a
/// different codegen regression re-breaks drifts visibly instead of staying
/// green under the same status word; <c>clean</c> takes no codes.
/// </summary>
internal sealed record ProbeManifest(string Status, IReadOnlyList<string> Codes, string Issue)
{
    public string? RequiredCode => Status == "rejected" && Codes.Count > 0 ? Codes[0] : null;

    public static ProbeManifest Load(string path)
    {
        Assert.True(File.Exists(path), $"Probe manifest missing: {path}");
        string? status = null, issue = null;
        var codes = new List<string>();
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith("status:", StringComparison.Ordinal))
            {
                Assert.True(status is null, $"{path}: duplicate 'status:' line.");
                var parts = line["status:".Length..].Trim()
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries);
                status = parts.Length > 0 ? parts[0] : null;
                codes.AddRange(parts.Skip(1));
            }
            else if (line.StartsWith("issue:", StringComparison.Ordinal))
            {
                Assert.True(issue is null, $"{path}: duplicate 'issue:' line.");
                issue = line["issue:".Length..].Trim();
            }
            else
            {
                // Fail fast on anything unrecognized — a malformed manifest
                // must never be able to masquerade as a probe regression.
                Assert.Fail($"{path}: unrecognized manifest line '{line}' — only 'status:' and " +
                            "'issue:' lines are allowed.");
            }
        }

        Assert.True(status is "clean" or "rejected" or "invariant-violation",
            $"{path}: status must be 'clean', 'rejected', or 'invariant-violation', " +
            $"where 'rejected' must be followed by the single refusing diagnostic " +
            $"code (\"rejected TRULIC2098\") and 'invariant-violation' must be followed " +
            $"by its Roslyn fingerprint (\"invariant-violation CS0103\"); was '{status}'.");
        Assert.False(string.IsNullOrWhiteSpace(issue), $"{path}: an 'issue: #NNN' line is required.");

        switch (status)
        {
            case "clean":
                Assert.True(codes.Count == 0,
                    $"{path}: 'clean' takes no diagnostic codes; found '{string.Join(" ", codes)}'.");
                break;

            case "rejected":
                // Exactly one pinned code: a bare 'rejected' would be
                // satisfiable by ANY semantic error, so removing the intended
                // diagnostic could not drift (Codex review, PR #623). The
                // pinned code is contains-matched — NOT exact-set like the
                // Roslyn fingerprint — because the diagnostic SET on an
                // invalid program legitimately grows as other analyzers
                // evolve; the probe's contract is "refused BY this
                // diagnostic", not "refused by exactly these".
                Assert.True(codes.Count == 1,
                    $"{path}: 'rejected' must pin exactly the one refusing diagnostic code " +
                    $"(\"rejected TRULIC2098\"); found '{string.Join(" ", codes)}'.");
                // Matched by string equality against the codes the run
                // actually produced, so an unknown one can never match —
                // without this check a typo ("TRULIC2O98", "[TRULIC2098]", a
                // retired code) would surface as a probe-classification
                // mismatch and read as a product regression rather than as
                // the manifest error it is.
                Assert.True(KnownDiagnosticCodes.Value.Contains(codes[0]),
                    $"{path}: '{codes[0]}' is not a diagnostic code declared in " +
                    $"{nameof(Trulic.Compiler.Diagnostics.DiagnosticCodes)}.");
                break;

            case "invariant-violation":
                Assert.True(codes.Count > 0,
                    $"{path}: 'invariant-violation' must pin its Roslyn fingerprint " +
                    "(the sorted distinct CS ids, e.g. \"invariant-violation CS0103\") so a " +
                    "changed failure mode cannot hide under the status word.");
                foreach (var c in codes)
                {
                    Assert.Matches(@"^CS\d{4}$", c);
                }
                break;
        }

        return new ProbeManifest(status!, codes, issue!);
    }

    internal static readonly Lazy<HashSet<string>> KnownDiagnosticCodes = new(() =>
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in typeof(Trulic.Compiler.Diagnostics.DiagnosticCodes)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
        {
            if (field.IsLiteral && field.FieldType == typeof(string))
                codes.Add((string)field.GetRawConstantValue()!);
        }
        return codes;
    });

    public bool Matches(InvariantOutcome actual) => Status switch
    {
        // The fingerprint is matched as an exact set: a violation that gains
        // OR loses a failure mode must both drift.
        "invariant-violation" => actual.Status == Status
            && Codes.OrderBy(c => c, StringComparer.Ordinal)
                .SequenceEqual(actual.DiagnosticCodes.OrderBy(c => c, StringComparer.Ordinal)),
        "rejected" => actual.Status == Status
            && (RequiredCode is null || actual.DiagnosticCodes.Contains(RequiredCode)),
        _ => actual.Status == Status,
    };

    public string Render() => Codes.Count == 0 ? Status : $"{Status} {string.Join(" ", Codes)}";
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
        // Zero sources would analyse an empty set and compile an empty
        // assembly — a vacuous "clean" (Codex review, PR #623): a probe whose
        // .trulic files were deleted (but whose directory survives in the
        // index) must fail loudly, not classify as clean.
        Assert.True(sources.Count > 0,
            "No .trulic sources to classify — an empty fixture is a harness/corpus error, " +
            "not a classifiable outcome.");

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

        var analysis = Analysis.SemanticAnalyzer.Analyze(modules).Diagnostics;
        var analysisErrors = analysis
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        // Warnings are carried alongside the status rather than folded into it:
        // a WARNING-severity rule leaves the program legal, so "clean" stays the
        // right status, but a matrix cell that exists to pin such a rule has
        // nothing to assert without them. TRULIC2102 (#599) is the first —
        // before this, a warning-severity diagnostic was inexpressible in the
        // matrix and every cell for one had to claim the wrong intent.
        var warningCodes = analysis
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Warning)
            .Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
        if (analysisErrors.Count > 0)
        {
            var codes = analysisErrors.Select(d => d.Code).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
            return new InvariantOutcome(
                "rejected", codes,
                string.Join(Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")),
                warningCodes);
        }

        // Emit through the canonical project pipeline (Codex review, PR #623):
        // production compiles CodeGenPipeline.EmitProject output — domain code
        // AND verification manifests, with project-wide ordering and hint
        // names — so classifying against CSharpEmitter alone would let a
        // manifest-only or orchestration-only emit regression classify clean.
        var emitted = Trulic.Compiler.CodeGen.CodeGenPipeline.EmitProject(
            modules,
            sources.Select(s => s.Name).ToList(),
            config: null).ToList();
        var trees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();
        var compilation = CSharpCompilation.Create(
            "ProbeAssembly", trees, RoslynReferences.Shared, RoslynReferences.NrtStrictOptions);
        var roslynErrors = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        if (roslynErrors.Count == 0)
            return new InvariantOutcome("clean", [], "", warningCodes);

        var detail = string.Join(Environment.NewLine,
            roslynErrors.Take(10).Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}"));
        // The violation carries its failure identity — the sorted distinct
        // Roslyn IDs (Codex review, PR #623) — so a baselined broken cell whose
        // failure MODE changes (original defect fixed, a different regression
        // introduced) drifts visibly instead of staying green under the same
        // status word. IDs, not full messages: spans and wording churn.
        var roslynIds = roslynErrors.Select(d => d.Id).Distinct()
            .OrderBy(id => id, StringComparer.Ordinal).ToList();
        return new InvariantOutcome("invariant-violation", roslynIds, detail, warningCodes);
    }
}

internal sealed record InvariantOutcome(
    string Status,
    IReadOnlyList<string> DiagnosticCodes,
    string Detail,
    IReadOnlyList<string> WarningCodes)
{
    public InvariantOutcome(string status, IReadOnlyList<string> diagnosticCodes, string detail)
        : this(status, diagnosticCodes, detail, []) { }

    public string Render() =>
        DiagnosticCodes.Count == 0 ? Status : $"{Status} [{string.Join(", ", DiagnosticCodes)}]";

    /// <summary>
    /// The status plus the analysis warnings, for a cell that pins one. Kept
    /// separate from <see cref="Render"/> so an existing baseline key cannot
    /// move just because a cell happens to draw an unrelated warning.
    /// </summary>
    public string RenderWithWarnings() =>
        $"{Render()} warnings=[{string.Join(", ", WarningCodes)}]";
}
