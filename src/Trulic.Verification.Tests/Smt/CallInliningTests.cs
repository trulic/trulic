using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The proof tier's callee inliner, reached from the module-VC tier (#897): a
/// <c>check</c> clause that calls a same-module function states the callee's
/// body instead of refusing.
/// </summary>
/// <remarks>
/// <para>The pipeline cases run a whole module through <see cref="VerifyRunner"/>
/// and assert the fixture is analysis-clean first. The two cases that cannot be
/// written as analysis-clean source run the generator over a parsed module and
/// say why: the language refuses recursion (TRULIC2038) before the encoder sees
/// it, and a function carrying a <c>check</c> answers with a <c>Result</c>,
/// which no <c>check</c> position accepts.</para>
/// </remarks>
public class CallInliningTests
{
    // ---- through the real pipeline -----------------------------------------

    /// <summary>
    /// A <c>check</c> whose call can never hold makes the type uninhabited.
    /// </summary>
    [Fact]
    public void ACheckCallingASameModuleFunction_CanMakeTheTypeUninhabited()
    {
        var run = Verify(
            "module Call.Uninhabited\n\n"
            + "pure Doubled(n: Integer): Integer\n"
            + "  verify \"doubles\" { (2) == 4 }\n"
            + "{\n"
            + "  return n * 2;\n"
            + "}\n\n"
            + "shape Gate {\n"
            + "  V: Integer\n"
            + "  check Doubled(V) == 5 rejects \"no doubled integer is five\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Gate");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, result.Reason);
    }

    /// <summary>
    /// The differential half: the same call under a satisfiable check leaves the
    /// type inhabited, so the callee's body is read rather than waved through.
    /// </summary>
    [Fact]
    public void ACheckCallingASameModuleFunction_CanLeaveTheTypeInhabited()
    {
        var run = Verify(
            "module Call.Inhabited\n\n"
            + "pure Doubled(n: Integer): Integer\n"
            + "  verify \"doubles\" { (2) == 4 }\n"
            + "{\n"
            + "  return n * 2;\n"
            + "}\n\n"
            + "shape Gate {\n"
            + "  V: Integer\n"
            + "  check Doubled(V) == 6 rejects \"six is reachable\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Gate");
        Assert.Equal(VerificationState.Verified, result.State);
    }

    /// <summary>
    /// A call whose body the module cannot see keeps its refusal, and the
    /// refusal names the callee so the census can place it.
    /// </summary>
    [Fact]
    public void ACallIntoAnImportedFunction_Refuses()
    {
        var run = Verify(
            [
                ("Lib.trulic",
                 "module Call.Lib\n\n"
                 + "pure Positive(n: Integer): Boolean\n"
                 + "  verify \"positive\" { (1) == true }\n"
                 + "{\n"
                 + "  return n > 0;\n"
                 + "}\n"),
                ("App.trulic",
                 "module Call.App\n\n"
                 + "import Call.Lib\n\n"
                 + "shape Gate {\n"
                 + "  V: Integer\n"
                 + "  check Call.Lib.Positive(V) rejects \"not positive\"\n"
                 + "}\n"),
            ]);

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Gate");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains(
            "call to `Positive` is not encoded by the SMT expression encoder: no function of "
            + "this module answers that name",
            result.Message,
            StringComparison.Ordinal);
    }

    // ---- what the language closes before the encoder sees it ---------------

    /// <summary>
    /// A recursive callee refuses, naming the construct.
    /// </summary>
    /// <remarks>
    /// Driven over a parsed module rather than an analysis-clean one, because
    /// TRULIC2038 refuses recursion first: Trulic functions terminate by
    /// construction. The guard stays because an inliner is a finite unfolding
    /// and an unguarded one does not terminate on such a module — a crash is
    /// not a verdict.
    /// </remarks>
    [Fact]
    public void ARecursiveCallee_RefusesNamingTheConstruct()
    {
        var results = DischargeParsed(
            "module Call.Recursive\n\n"
            + "pure Loop(n: Integer): Integer {\n"
            + "  return Loop(n);\n"
            + "}\n\n"
            + "shape Gate {\n"
            + "  V: Integer\n"
            + "  check Loop(V) > 0 rejects \"not positive\"\n"
            + "}\n");

        var result = Assert.Single(results, r => r.EntryName == "vc.check.Gate");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Contains(
            "call to `Loop` is recursive, and this tier inlines a callee rather than reasoning "
            + "about a fixed point, so it is not encoded",
            result.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The callee's own <c>check</c> is assumed as a fact, and it is what
    /// decides the verdict.
    /// </summary>
    /// <remarks>
    /// <para><c>Shrink</c> returns only for <c>n &gt; 0</c>, so every value the
    /// shape can hold satisfies <c>Shrink(N) &gt;= 0</c> and the check
    /// <c>Shrink(N) &lt; 0</c> excludes them all: the type is uninhabited. That
    /// is the right answer — <c>Holder { N: 0 }</c> cannot be built because
    /// <c>Shrink</c> rejects it, and <c>Holder { N: 1 }</c> fails Holder's own
    /// check. Drop the assumption and <c>N</c> is free, <c>N - 1 &lt; 0</c> is
    /// satisfiable at zero, and the uninhabited type reports INHABITED — the
    /// failure mode an existential VC always has when a fact is missing.</para>
    /// <para>The callee rejects with a STRING message, which leaves its return
    /// unwrapped and callable from a <c>check</c> clause. A callee that DECLARES
    /// a <c>rejects</c> error type answers with a <c>Result</c> instead, which
    /// no <c>check</c> position accepts;
    /// <see cref="ACalleeDeclaringARejectsType_IsRefusedByTheLanguage"/> holds
    /// that line rather than leaving it to a sentence in a document.</para>
    /// </remarks>
    [Fact]
    public void TheCalleeCheckAssumption_DecidesInhabitation()
    {
        var run = Verify(
            "module Call.Narrowed\n\n"
            + "pure Shrink(n: Integer): Integer\n"
            + "  check n > 0 rejects \"not positive\"\n"
            + "  verify \"shrinks\" { (4) == 3 }\n"
            + "{\n"
            + "  return n - 1;\n"
            + "}\n\n"
            + "shape Holder {\n"
            + "  N: Integer\n"
            + "  check Shrink(N) < 0 rejects \"must be negative\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Holder");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(VerificationFailureReason.TypeUninhabited, result.Reason);
    }

    /// <summary>
    /// A callee that DECLARES a <c>rejects</c> error type answers with a
    /// <c>Result</c>, and no <c>check</c> position accepts one.
    /// </summary>
    /// <remarks>
    /// The language closes that door, not this tier: a <c>check</c> clause is
    /// lowered as a plain predicate with no statement to hoist the call ahead
    /// of, so the call-site effect lowering refuses the call there
    /// (<c>TRULIC2141</c>, #694). So the two rejection forms differ, and only
    /// the string-message one reaches the inliner.
    /// </remarks>
    [Fact]
    public void ACalleeDeclaringARejectsType_IsRefusedByTheLanguage()
    {
        var errors = AnalysisErrorsOf(
            "module Call.Rejecting\n\n"
            + "error RangeError {\n"
            + "  TooSmall\n"
            + "}\n\n"
            + "pure Doubled(x: Integer): Integer\n"
            + "  rejects RangeError\n"
            + "  check x > 0 rejects RangeError.TooSmall\n"
            + "  verify \"doubles\" { (1) == 2 }\n"
            + "  verify \"rejects\" { (0) rejects RangeError.TooSmall }\n"
            + "{\n"
            + "  return x * 2;\n"
            + "}\n\n"
            + "shape Gate {\n"
            + "  V: Integer\n"
            + "  check Doubled(V) < 0 rejects RangeError.TooSmall\n"
            + "}\n");

        Assert.Contains(
            errors,
            e => e.Contains("Shape 'Gate' calls 'Doubled' (which rejects 'RangeError') in a `check` clause", StringComparison.Ordinal));
    }

    /// <summary>
    /// The exact whole-number division the proof tier encodes (#807) reaches the
    /// module-VC tier through the same fallback, so a <c>check</c> clause holding
    /// one states it instead of refusing.
    /// </summary>
    /// <remarks>
    /// A capability the inliner brings with it: the proof tier's fallback answers
    /// three node forms, and wiring it in gives the module-VC tier all three.
    /// <c>EncodeExactIntegerDivision</c> re-checks the exact shape and the
    /// integer sort on this path too, so a Decimal division still refuses.
    /// </remarks>
    [Fact]
    public void AnExactWholeNumberDivision_EncodesOnTheModuleVcTier()
    {
        var run = Verify(
            "module Call.Rounded\n\n"
            + "shape Bucket {\n"
            + "  N: Integer\n"
            + "  check (N / 2 rounded Floor to 0) > 100 rejects \"too small\"\n"
            + "}\n");

        var result = Assert.Single(run.Results, r => r.EntryName == "vc.check.Bucket");
        Assert.Equal(VerificationState.Verified, result.State);
    }


    // ---- harness ------------------------------------------------------------

    private static VerifyRun Verify(string source) =>
        Verify([("Module.trulic", source)]);
    /// <summary>The error diagnostics a module produces, for a case whose point
    /// is that the language refuses it.</summary>
    private static List<string> AnalysisErrorsOf(string source)
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "trulic-call-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "Module.trulic");
            File.WriteAllText(file, source.ReplaceLineEndings("\n"));
            return VerifyRunner.RunFiles([file]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Message)
                .ToList();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// Run a module set through the production pipeline, asserting it is
    /// analysis-clean first.
    /// </summary>
    private static VerifyRun Verify(IReadOnlyList<(string Name, string Source)> files)
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "trulic-call-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var paths = new List<string>();
            foreach (var (name, source) in files)
            {
                var path = Path.Combine(directory, name);
                File.WriteAllText(path, source.ReplaceLineEndings("\n"));
                paths.Add(path);
            }

            var run = VerifyRunner.RunFiles(paths);
            var errors = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze(run.Modules).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Code + " " + d.Message)
                .ToList();
            Assert.True(errors.Count == 0,
                "the fixture is not analysis-clean, so it states nothing about the encoder:\n  "
                + string.Join("\n  ", errors));
            return run;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// Discharge the module VCs of a PARSED module, without the analysis gate.
    /// </summary>
    /// <remarks>
    /// Reserved for the two questions no analysis-clean module can ask, each
    /// named at its own test. A fixture the analyzer would refuse states nothing
    /// about a program anyone can write, so the altitude cost is paid only where
    /// the alternative is no observable at all.
    /// </remarks>
    private static IReadOnlyList<VerificationResult> DischargeParsed(string source)
    {
        var module = TrulicParser.Parse(source.ReplaceLineEndings("\n"));
        return ModuleVcGenerator.Run([module], ["Module.trulic"]).Results;
    }
}
