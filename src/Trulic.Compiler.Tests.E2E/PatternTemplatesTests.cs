using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The pattern library (ADR-0015): copy-ready pure-Trulic domain templates
/// under <c>patterns/</c>. A template is owned by the adopter from the moment
/// of copy, so the shipped file must be exemplary — it compiles without a
/// single diagnostic (errors <em>or</em> warnings), its emitted C# compiles
/// clean under Roslyn, and every verify row and module VC passes through the
/// full verification pipeline. New <c>patterns/*.trulic</c> files are
/// discovered automatically.
/// </summary>
public class PatternTemplatesTests
{
    private static readonly string PatternsDir =
        Path.Combine(AppContext.BaseDirectory, "patterns");

    public static TheoryData<string> PatternFiles()
    {
        var data = new TheoryData<string>();
        if (Directory.Exists(PatternsDir))
        {
            foreach (var path in Directory.GetFiles(PatternsDir, "*.trulic", SearchOption.AllDirectories)
                         .OrderBy(p => p, StringComparer.Ordinal))
                data.Add(Path.GetFileName(path));
        }
        // An empty corpus would silently skip the theory; the Money template
        // is the pattern library's first entry and must exist.
        if (data.Count == 0)
            data.Add("money.trulic");
        return data;
    }

    [Fact]
    public void MoneyTemplate_Exists()
    {
        Assert.True(File.Exists(Path.Combine(PatternsDir, "money.trulic")),
            "patterns/money.trulic is the pattern library's first entry (ADR-0015).");
    }

    [Theory]
    [MemberData(nameof(PatternFiles))]
    public void PatternTemplate_CompilesWithoutAnyDiagnostics(string fileName)
    {
        var source = File.ReadAllText(Path.Combine(PatternsDir, fileName));
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);

        // Exemplary means zero diagnostics of any severity: an adopter's
        // first compile of their copied template must be pristine.
        Assert.True(analysis.Diagnostics.Count == 0,
            "Template diagnostics:\n" + string.Join("\n",
                analysis.Diagnostics.Select(d => $"{d.Severity} {d.Code}: {d.Message}")));
    }

    [Theory]
    [MemberData(nameof(PatternFiles))]
    public void PatternTemplate_EmittedCode_CompilesUnderRoslyn(string fileName)
    {
        var source = File.ReadAllText(Path.Combine(PatternsDir, fileName));
        var module = TrulicParser.Parse(source);
        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var syntaxTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();
        var compilation = CSharpCompilation.Create(
            "TrulicPattern_" + Guid.NewGuid().ToString("N"),
            syntaxTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "Emit failed");
    }

    [Theory]
    [MemberData(nameof(PatternFiles))]
    public void PatternTemplate_AllVerificationsPass(string fileName)
    {
        var path = Path.Combine(PatternsDir, fileName);
        var cacheRoot = Path.Combine(Path.GetTempPath(), "trulic-pattern-" + Guid.NewGuid().ToString("N"));
        VerifyRun run;
        try
        {
            run = VerifyRunner.RunFiles(new[] { path }, cacheRoot: cacheRoot);
        }
        finally
        {
            try { Directory.Delete(cacheRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        var errors = run.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Unexpected errors:\n" + string.Join("\n", errors));

        Assert.NotEmpty(run.Results);
        var bad = run.Results
            .Where(r => r.State is VerificationState.Failed or VerificationState.Unverified)
            .Select(r => $"{r.EntryName} [{r.State}]: {r.Message}")
            .ToList();
        Assert.True(bad.Count == 0, "Verifications did not pass:\n" + string.Join("\n", bad));
    }

    [Fact]
    public void MoneyTemplate_VerifiesConservation_AndGuardedComparisons()
    {
        // Targeted content pins for the template's contract (#434, #395):
        // sum-preservation rows on AllocationDrift and CurrencyMismatch
        // rejection rows on the comparisons must exist and verify.
        var path = Path.Combine(PatternsDir, "money.trulic");
        var cacheRoot = Path.Combine(Path.GetTempPath(), "trulic-pattern-" + Guid.NewGuid().ToString("N"));
        VerifyRun run;
        try
        {
            run = VerifyRunner.RunFiles(new[] { path }, cacheRoot: cacheRoot);
        }
        finally
        {
            try { Directory.Delete(cacheRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Sum preservation: the AllocationDrift block carries multiple rows.
        var driftRows = run.Results
            .Where(r => r.EntryName.StartsWith("AllocationDrift_", StringComparison.Ordinal))
            .ToList();
        Assert.True(driftRows.Count >= 4,
            $"Expected at least 4 sum-preservation rows on AllocationDrift; found {driftRows.Count}.");
        Assert.All(driftRows, r => Assert.Equal(VerificationState.Verified, r.State));

        // Guarded comparisons: each comparison has a rejection row.
        foreach (var fn in new[] { "LessThan", "GreaterThan" })
        {
            var rejectRow = run.Results.SingleOrDefault(r =>
                r.EntryName.StartsWith(fn + "_different_currency_rejects", StringComparison.Ordinal));
            Assert.True(rejectRow is not null,
                $"Expected a cross-currency rejection row on {fn}.");
            Assert.Equal(VerificationState.Verified, rejectRow!.State);
        }
    }
}
