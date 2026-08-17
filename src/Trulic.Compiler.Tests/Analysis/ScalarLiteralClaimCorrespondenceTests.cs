using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Ties the two name sets the literal-spelling decline rests on (#794).
/// <para>
/// <c>ScalarLiteralConstructors.Classify</c> reads a bare call as a literal
/// when the head names a <c>CommonEmitter.StringLiteralScalarNames</c> entry.
/// It declines when <c>ModuleAnalysis.DeclarationClaimsBuiltInName</c> answers
/// true. That collector records a name only when
/// <c>SymbolTable.IsBuiltInTypeName</c> holds.
/// </para>
/// <para>
/// So the decline covers a scalar only while that scalar is ALSO a built-in
/// name. All six current members sit in both sets, and nothing derives one
/// from the other. A scalar added to the literal table alone would be read as
/// a literal with no decline available — S1 again, and silent.
/// </para>
/// <para>
/// The two lists live in different files, so nothing but this test ties them
/// together. <c>SmtEncodingPolicyScalarTableTests</c> is the same shape for the
/// SMT tier's copy of the built-in vocabulary.
/// </para>
/// </summary>
public class ScalarLiteralClaimCorrespondenceTests
{
    /// <summary>
    /// Neither side is written down here. The scalars come from the emitter's
    /// lowering table, and the claim comes from RUNNING the collector over a
    /// module generated from that table — so the filter is exercised rather
    /// than restated, and a filter that changed shape would fail here too.
    /// </summary>
    [Fact]
    public void EveryStringLiteralScalar_IsANameTheClaimCollectorCanRecord()
    {
        var scalars = CommonEmitter.StringLiteralScalarNames
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        // A derivation that returned nothing would make the sweep vacuous.
        Assert.NotEmpty(scalars);

        var claimed = ClaimedIn(DeclaringEachAsAFunction(scalars));

        var missed = scalars.Where(n => !claimed.Contains(n)).ToArray();
        Assert.True(missed.Length == 0,
            "Scalar(s) a string literal spells that the claim collector cannot record: "
            + string.Join(", ", missed)
            + ". ScalarLiteralConstructors would read a call on that name as a literal "
            + "with no decline available, which is the #794 defect. Either add the name to "
            + "SymbolTable.BuiltInTypeNames, or widen "
            + "VariantDomains.DeclarationClaimedBuiltInNames to record it.");
    }

    /// <summary>
    /// The collector is not vacuously permissive: a name outside the built-in
    /// vocabulary is NOT recorded. Without this, a filter that recorded
    /// everything would satisfy the sweep above and assert nothing.
    /// </summary>
    [Fact]
    public void ANameOutsideTheVocabulary_IsNotClaimed()
    {
        var claimed = ClaimedIn(DeclaringEachAsAFunction(["NotABuiltInScalarName"]));

        Assert.DoesNotContain("NotABuiltInScalarName", claimed);
    }

    private static ModuleDecl DeclaringEachAsAFunction(IReadOnlyList<string> names) =>
        TrulicParser.Parse(
            "module Test.Claim\n"
            + string.Join("\n", names.Select(n => $"pure {n}(t: String): String {{ return t; }}")));

    private static IReadOnlyCollection<string> ClaimedIn(ModuleDecl module) =>
        VariantDomains.DeclarationClaimedBuiltInNames(
            module,
            new Dictionary<string, ModuleDecl>(StringComparer.Ordinal) { [module.Name] = module });
}
