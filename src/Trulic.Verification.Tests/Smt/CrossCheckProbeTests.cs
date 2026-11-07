using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Testing;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The probe corpus of the encoder cross-check (#1049). Each file under
/// <c>CrossCheckProbes/</c> states forall claims over constructs the encoder
/// handles: a <c>holds:</c> claim Z3 must prove, and a <c>fails:</c> claim Z3
/// must fail. The run must confirm every answer. A change that teaches the
/// encoder something new (#1254) adds a probe here, so the run checks the new
/// encoding before it ships. See <c>CrossCheckProbes/README.md</c>.
/// </summary>
public sealed class CrossCheckProbeTests
{
    private static string ProbesDir =>
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Verification.Tests", "Smt", "CrossCheckProbes");

    public static TheoryData<string> Probes()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.GetFiles(ProbesDir, "*.trulic").OrderBy(f => f, StringComparer.Ordinal))
            data.Add(Path.GetFileName(file));
        return data;
    }

    [Theory]
    [MemberData(nameof(Probes))]
    public void EveryZ3Answer_OnAProbe_IsConfirmedByTheRun(string probe)
    {
        var path = Path.Combine(ProbesDir, probe);
        var module = TrulicParser.Parse(File.ReadAllText(path));
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, $"{probe}: {string.Join("; ", errors)}");

        var results = ProofConjectureDispatcher.Run([module], [path]).Results;

        Assert.NotEmpty(results);
        foreach (var result in results)
        {
            var expected = result.EntryName.Contains("_holds__", StringComparison.Ordinal) ? VerificationState.Verified
                : result.EntryName.Contains("_fails__", StringComparison.Ordinal) ? VerificationState.Failed
                : throw new InvalidOperationException($"probe claim '{result.EntryName}' names neither `holds:` nor `fails:`");
            Assert.True(expected == result.State,
                $"{probe}: '{result.EntryName}' is {result.State} ({result.Message}), and the probe says {expected}");
            Assert.True(result.CrossCheck is { Kind: CrossCheckKind.Confirmed },
                $"{probe}: the run did not confirm Z3 on '{result.EntryName}': {result.CrossCheck?.Kind} {result.CrossCheck?.Detail} ({result.Message})");
        }
    }

    [Fact]
    public void ASeededEncoderFault_IsDisputedOnTheProbes()
    {
        // The probes are live only if a wrong encoding shows on them: with
        // `*` encoded as `+`, Z3 answers `Triple`'s claims wrongly.
        var path = Path.Combine(ProbesDir, "integer-arithmetic.trulic");
        var module = TrulicParser.Parse(File.ReadAllText(path));

        IReadOnlyList<VerificationResult> results;
        using (SmtExprEncoder.SeedMultiplyFaultForTests())
            results = ProofConjectureDispatcher.Run([module], [path]).Results;

        Assert.Contains(results, result => result.CrossCheck is { Kind: CrossCheckKind.Disputed });
    }

    [Fact]
    public void TheExamplesAndPatterns_ShowNoDisagreement()
    {
        var root = GoldenFile.RepoRoot();
        var paths = Directory.GetFiles(Path.Combine(root, "examples"), "*.trulic")
            .Concat(Directory.GetFiles(Path.Combine(root, "patterns"), "*.trulic"))
            .OrderBy(path => path, StringComparer.Ordinal).ToArray();
        var modules = paths.Select(path => TrulicParser.Parse(File.ReadAllText(path))).ToArray();

        var results = ProofConjectureDispatcher.Run(modules, paths).Results;

        Assert.Contains(results, result => result.CrossCheck is { Kind: CrossCheckKind.Confirmed });
        Assert.DoesNotContain(results, result => result.CrossCheck is { Kind: CrossCheckKind.Disputed });
    }
}
