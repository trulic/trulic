using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;
using RuntimeClaimKind = Trulic.Runtime.Verification.ClaimKind;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A claim's entry name has exactly one owner:
/// <see cref="VerifyEntryNaming.ClaimEntryName"/>. The descriptor the manifest
/// emits and the row the dispatcher reports must agree byte-for-byte, or a
/// consumer can never reconcile the claim it listed as skipped with the
/// outcome the verifier produced (ADR-0021).
/// <para>
/// The convention is NOT <see cref="VerifyEntryNaming.Sanitize"/>: a claim
/// label maps every non-alphanumeric character to <c>_</c>, while a verify row
/// drops punctuation and collapses runs of spaces. Two conventions that look
/// alike is exactly the condition under which a third copy drifts unnoticed.
/// </para>
/// <para>
/// The pair below asks the two halves of that question. The first is the
/// direct positive assertion: the dispatcher's real output equals what the
/// owner produces. It cannot fail today and could not have failed before the
/// dispatcher was routed through the owner, because the copy it carried was
/// behaviourally identical — drift is what the owner prevents, and the copies
/// had not drifted yet. The second is the one that bites: it fails while any
/// copy exists, whatever the copy is called.
/// </para>
/// </summary>
public class ClaimEntryNamingOwnershipTests
{
    /// <summary>
    /// Labels chosen so the two conventions disagree: a space, an apostrophe,
    /// a hyphen, and a digit-leading label all render differently under
    /// <c>Sanitize</c> than under <c>SanitizeClaimLabel</c>. A copy that
    /// reached for the wrong one is visible here.
    /// </summary>
    private const string Fixture = """
        module T

        pure F(n: Integer): Integer
          verify "identity" {
            (3) == 3
          }
          proof "stays non-negative, always" forall (n) {
            (n) == (n)
          }
          conjecture "grows - a lot!" forall (n) {
            (n) == (n)
          }
        {
          return n;
        }
        """;

    [Fact]
    public void Dispatcher_Names_Every_Claim_Row_Through_The_Owner()
    {
        var module = TrulicParser.Parse(Fixture);
        AssertAnalysisClean(module);

        var output = ProofConjectureDispatcher.Run(new[] { module }, new[] { "t.trulic" });

        var expected = new[]
        {
            VerifyEntryNaming.ClaimEntryName(RuntimeClaimKind.Proof, "F", "stays non-negative, always"),
            VerifyEntryNaming.ClaimEntryName(RuntimeClaimKind.Conjecture, "F", "grows - a lot!"),
        };

        // The expected side comes from the owner; the actual side comes from
        // running the real dispatcher. Neither is derived from the other.
        Assert.Equal(
            expected.OrderBy(n => n, StringComparer.Ordinal),
            output.Results.Select(r => r.EntryName).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void Dispatcher_Declares_No_Label_Collapsing_Helper_Of_Its_Own()
    {
        // Derived, not name-matched: every non-public static string->string
        // method on the type is probed with a label the two conventions
        // disagree on. A method that answers with either convention's output
        // is a re-implementation, whatever it is named.
        const string Probe = "a b-c'd";
        var claimConvention = VerifyEntryNaming.SanitizeClaimLabel(Probe);
        var verifyConvention = VerifyEntryNaming.Sanitize(Probe);

        var copies = new List<string>();
        foreach (var method in typeof(ProofConjectureDispatcher)
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.ReturnType == typeof(string))
            .Where(m => m.GetParameters() is [{ ParameterType: var p }] && p == typeof(string)))
        {
            string? answer;
            try { answer = (string?)method.Invoke(null, new object?[] { Probe }); }
            catch (TargetInvocationException) { continue; }

            if (answer == claimConvention || answer == verifyConvention)
                copies.Add($"{method.DeclaringType!.Name}.{method.Name}");
        }

        Assert.True(copies.Count == 0,
            "the claim-label convention has one owner (VerifyEntryNaming); these re-implement it: "
            + string.Join(", ", copies));
    }

    private static void AssertAnalysisClean(params Compiler.Ast.ModuleDecl[] modules)
    {
        var errors = Compiler.Analysis.SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            "Fixture is not analysis-clean, so the dispatcher would never see it:\n  "
            + string.Join("\n  ", errors));
    }
}
