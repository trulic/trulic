using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>
/// Z3's equivalence verdict on a mutation variant is checked against the
/// sampler's interpreter (#1049): a proof is sampled, and a disproof's input
/// is run. The seeded encoder fault encodes <c>*</c> as <c>+</c>, so Z3
/// answers wrongly and the run must catch it.
/// </summary>
public class EquivalenceCrossCheckTests
{
    private sealed class DisprovingProver(params (string Name, object Value)[] arguments) : IEquivalenceProver
    {
        public EquivalenceAssessment Check(ModuleDecl module, IReadOnlyList<ModuleDecl> modules,
            MutationVariant variant, CancellationToken cancellationToken) =>
            EquivalenceAssessment.Disproved(string.Join(", ", arguments.Select(argument => $"{argument.Name} = {argument.Value}"))) with
            {
                Arguments = arguments.ToDictionary(argument => argument.Name, argument => argument.Value, StringComparer.Ordinal),
                ArgumentsComplete = true,
            };
    }

    private sealed class LosingProver : IEquivalenceProver
    {
        public EquivalenceAssessment Check(ModuleDecl module, IReadOnlyList<ModuleDecl> modules,
            MutationVariant variant, CancellationToken cancellationToken) =>
            EquivalenceAssessment.Refused(DiagnosticCodes.ProofUndischarged, "seeded operational loss") with
            {
                Reason = VerificationFailureReason.OperationalResourceFailure,
                EvidenceKind = EquivalenceEvidenceKind.OperationalLoss,
            };
    }

    private const string Source = """
        module Probe.EquivalenceCrossCheck
        error Fault { Negative }
        pure Compute(n: Integer): Integer
          rejects Fault
          check CHECK rejects Fault.Negative
          verify "five" { (5) == 10 }
          verify "negative" { (-1) rejects Fault.Negative }
        { BODY }
        """;

    private static EquivalenceAssessment Check(string original, string replacement,
        string check = "n >= 0", string? replacementCheck = null, string type = "Integer") =>
        CheckSources(
            Source.Replace("Integer", type, StringComparison.Ordinal).Replace("CHECK", check, StringComparison.Ordinal)
                .Replace("BODY", original, StringComparison.Ordinal),
            Source.Replace("Integer", type, StringComparison.Ordinal).Replace("CHECK", replacementCheck ?? check, StringComparison.Ordinal)
                .Replace("BODY", replacement, StringComparison.Ordinal),
            "Compute", original, replacement);

    private static EquivalenceAssessment CheckSources(string originalSource, string candidateSource, string function,
        string original, string replacement, MutationOp op = MutationOp.ArgumentTransposition,
        EquivalenceChecker? checker = null, MutationSubjectKind subjectKind = MutationSubjectKind.Function)
    {
        var module = TrulicParser.Parse(originalSource);
        var candidate = TrulicParser.Parse(candidateSource);
        foreach (var parsed in new[] { module, candidate })
            Assert.DoesNotContain(SemanticAnalyzer.Analyze([parsed]).Diagnostics,
                diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var variant = new MutationVariant(candidate, module.Name + "." + function, op,
            new SourceLocation(8, 1), null, original, replacement, subjectKind);
        return (checker ?? new EquivalenceChecker()).Check(module, [module], variant, CancellationToken.None);
    }

    private static readonly string[] Bases = ["Integer", "Decimal", "Rational"];
    private static readonly string[] Carriers = ["alias", "record"];

    public static TheoryData<string, string, bool> ParameterDomainCells()
    {
        var cells = new TheoryData<string, string, bool>();
        foreach (var numeric in Bases)
        foreach (var carrier in Carriers)
        foreach (var fault in new[] { false, true })
            cells.Add(numeric, carrier, fault);
        return cells;
    }

    [Fact]
    public void ParameterDomainCells_CrossEveryAxis() =>
        Assert.Equal(Bases.Length * Carriers.Length * 2, ParameterDomainCells().Count);

    [Theory]
    [MemberData(nameof(ParameterDomainCells))]
    public void ACompleteInputOutsideTheParameterDomain_KeepsTrulic3024(string numeric, string carrier, bool fault)
    {
        var (parameter, declaration, row, read) = carrier == "alias"
            ? ("n: Small", $$"""
                type Small: {{numeric}}
                  check value * 2 <= 10 rejects E.Big
                  verify "small" {
                    (1) == 1
                    (6) rejects E.Big
                  }
                """, "(1) == 0", "n")
            : ("n: Box", $$"""
                shape Box {
                  V: {{numeric}}
                  check V * 2 <= 10 rejects E.Big
                }
                """, "(Box { V: 1 }) == 0", "n.V");
        string Module(string result) => $$"""
            module Probe.ParameterDomain
            error E { Big }
            {{declaration}}
            pure F({{parameter}}): Integer
              verify "low" { {{row}} }
            { if ({{read}} > 5) { return {{result}}; } return 0; }
            """;

        EquivalenceAssessment result;
        using (fault ? SmtExprEncoder.SeedMultiplyFault() : null)
            result = CheckSources(Module("1"), Module("2"), "F", "1", "2");

        if (!fault)
        {
            Assert.Equal(EquivalenceVerdict.Proved, result.Verdict);
            Assert.Null(result.DiagnosticCode);
            return;
        }
        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, result.DiagnosticCode);
        Assert.Null(result.Row);
        Assert.Null(result.Sampling);
        Assert.Null(result.Reason);
        const string disputed = "Z3 found an input that tells the variant apart, and that input is outside the function's checks when run: ";
        if (carrier == "alias" && numeric != "Decimal")
            Assert.Equal(disputed + "n fails its type's checks; n = 6", result.Cause);
        else
            Assert.StartsWith(disputed + "n fails its type's checks; n = ", result.Cause, StringComparison.Ordinal);
    }

    [Fact]
    public void AProvedEquivalence_IsSampled_AndKeepsTheSamplesAsItsCrossCheck()
    {
        var result = Check("return n * 2;", "return n + n;");

        Assert.Equal(EquivalenceVerdict.Proved, result.Verdict);
        Assert.Null(result.DiagnosticCode);
        Assert.NotNull(result.Sampling);
        Assert.Null(result.Sampling.Limitation);
        Assert.Null(result.Sampling.ProverDiagnosticCode);
        Assert.True(result.Sampling.Compared > 0);
        Assert.Equal(0, result.Sampling.Lost);
    }

    [Fact]
    public void ADisproof_IsRunAtZ3sInput_AndTheRunConfirmsIt()
    {
        var result = Check("return n * 2;", "return n * 3;");

        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Null(result.DiagnosticCode);
        Assert.Null(result.Cause);
        Assert.NotNull(result.Witness);
    }

    [Fact]
    public void ACheckEditDisproof_RunsTheTwoConditions_AndTheRunConfirmsIt()
    {
        var result = Check("return n * 2;", "return n * 2;", check: "n >= 0", replacementCheck: "n > 0");

        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Null(result.DiagnosticCode);
        Assert.Null(result.Cause);
    }

    [Fact]
    public void ACheckEditOverATableBody_OffersTheExecutedOriginalRow()
    {
        const string original = """
            module Probe.TableRow
            error E { Bad }
            pure Compute(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad
              verify "bounds" {
                (-1) rejects E.Bad
                (1) == 1
              }
            { return table (n) { (_) => 1 }; }
            """;
        var candidate = original.Replace("n >= 0", "n > 0", StringComparison.Ordinal);

        var result = CheckSources(original, candidate, "Compute", ">=", ">", MutationOp.RelationalSwap);

        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Equal("(0) == 1", result.Row);
    }

    [Fact]
    public void ANonOperandCheckEditWhoseListBodyCannotBeCompared_KeepsTheReplayDetail()
    {
        const string original = """
            module Probe.ListCheck
            error E { Bad }
            pure Compute(n: Integer): List<Integer>
              rejects E
              check n >= 0 rejects E.Bad
              verify "bounds" {
                (-1) rejects E.Bad
                (1) == [1]
              }
            { return [n]; }
            """;
        var candidate = original.Replace("n >= 0", "n > 0", StringComparison.Ordinal);

        var result = CheckSources(original, candidate, "Compute", ">=", ">", MutationOp.RelationalSwap);

        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal(DiagnosticCodes.ProofRefusedNonExactOperation, result.DiagnosticCode);
        Assert.Null(result.EvidenceKind);
        Assert.StartsWith("equivalence interpreter cannot compare: ", result.Cause, StringComparison.Ordinal);
        Assert.NotNull(result.Sampling);
        Assert.DoesNotContain("removed check", result.Cause, StringComparison.Ordinal);
        Assert.Null(result.Row);
    }

    [Fact]
    public void ABodyEditWhoseListResultCannotBeCompared_KeepsTheReplayDetail()
    {
        const string original = """
            module Probe.ListBody
            pure Compute(n: Integer): List<Integer>
              verify "one" { (1) == [1] }
            { return [n]; }
            """;
        var candidate = original.Replace("[n]", "[n + 1]", StringComparison.Ordinal);

        var result = CheckSources(original, candidate, "Compute", "[n]", "[n + 1]", MutationOp.ArithmeticSwap,
            new EquivalenceChecker(new DisprovingProver(("n", 0))));

        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal(DiagnosticCodes.ProofRefusedNonExactOperation, result.DiagnosticCode);
        Assert.Null(result.EvidenceKind);
        Assert.StartsWith("equivalence interpreter cannot compare: ", result.Cause, StringComparison.Ordinal);
        Assert.NotNull(result.Sampling);
        Assert.DoesNotContain("removed check", result.Cause, StringComparison.Ordinal);
        Assert.Null(result.Row);
    }

    [Fact]
    public void ASeededFault_InACheckOperandDrop_KeepsTrulic3024()
    {
        const string original = """
            module Probe.CheckOperandFault
            error E { Bad }
            pure F(n: Integer): Integer
              rejects E
              check n <= 100 rejects E.Bad
              check n * 2 >= 10 && n >= 5 rejects E.Bad
              verify "bounds" {
                (4) rejects E.Bad
                (5) == 0
              }
            { return 0; }
            """;
        var candidate = original.Replace("n * 2 >= 10 && n >= 5", "n >= 5", StringComparison.Ordinal);

        EquivalenceAssessment result;
        using (SmtExprEncoder.SeedMultiplyFault())
            result = CheckSources(original, candidate, "F", "n * 2 >= 10 && n >= 5", "n >= 5",
                MutationOp.CheckOperandDrop);

        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, result.DiagnosticCode);
        Assert.StartsWith("Z3 found an input that tells the variant apart, and the run gives the same result for both there",
            result.Cause, StringComparison.Ordinal);
        Assert.Null(result.EvidenceKind);
        Assert.Null(result.Row);
    }

    [Fact]
    public void AnOperationalLoss_AfterAMaskedOperandDropKeepsTheRefusal()
    {
        const string original = """
            module Probe.OperationalMask
            error CapError { TooBig }
            pure Inner(n: Integer): Integer
              rejects CapError
              check n <= 100 rejects CapError.TooBig
              verify "inner" {
                (100) == 100
                (101) rejects CapError.TooBig
              }
            { return n; }
            pure Outer(n: Integer): Integer
              rejects CapError
              check n <= 100 && n <= 101 rejects CapError.TooBig
              verify "cap" {
                (100) == 100
                (102) rejects CapError.TooBig
              }
            { return Inner(n); }
            """;
        var candidate = original.Replace("n <= 100 && n <= 101", "n <= 101", StringComparison.Ordinal);
        var lost = EquivalenceAssessment.Refused(DiagnosticCodes.ProofUndischarged, "seeded operational loss") with
        {
            Reason = VerificationFailureReason.OperationalResourceFailure,
            EvidenceKind = EquivalenceEvidenceKind.OperationalLoss,
        };

        var sampleCalled = false;
        var result = CheckSources(original, candidate, "Outer", "n <= 100 && n <= 101", "n <= 101",
            MutationOp.CheckOperandDrop, new EquivalenceChecker(sampleOverride: () =>
            {
                sampleCalled = true;
                return lost;
            }));

        Assert.True(sampleCalled, $"follow-up sample not reached: {result.Verdict}; {result.Cause}; {result.Witness}");
        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal(DiagnosticCodes.ProofUndischarged, result.DiagnosticCode);
        Assert.Equal("seeded operational loss", result.Cause);
        Assert.Equal(VerificationFailureReason.OperationalResourceFailure, result.Reason);
        Assert.Equal(EquivalenceEvidenceKind.OperationalLoss, result.EvidenceKind);
        Assert.Null(result.Row);
    }

    [Fact]
    public void AnOperationalLossBeforeAnyObservationStoresNoComparisonKind()
    {
        var result = CheckSources(Source.Replace("CHECK", "n >= 0", StringComparison.Ordinal)
                .Replace("BODY", "return n;", StringComparison.Ordinal),
            Source.Replace("CHECK", "n >= 0", StringComparison.Ordinal)
                .Replace("BODY", "return n + 1;", StringComparison.Ordinal),
            "Compute", "return n;", "return n + 1;", checker: new EquivalenceChecker(new LosingProver()));

        Assert.Equal(VerificationFailureReason.OperationalResourceFailure, result.Reason);
        Assert.Null(result.Observation);
        Assert.Null(result.EvidenceKind);
    }

    [Fact]
    public void ASeededFault_ThatProvesAFalseEquivalence_IsToldApartByTheRun_WithTrulic3024()
    {
        EquivalenceAssessment result;
        using (SmtExprEncoder.SeedMultiplyFault())
            result = Check("return n * 3;", "return n + 3;");

        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, result.DiagnosticCode);
        Assert.StartsWith("Z3 proved the variant equivalent, and the run tells it apart at ", result.Cause, StringComparison.Ordinal);
        Assert.NotNull(result.Sampling);
        Assert.Equal("(0) == 0", result.Row);
    }

    [Fact]
    public void ASeededFault_ThatDisprovesATrueEquivalence_IsNotCountedAsToldApart_WithTrulic3024()
    {
        EquivalenceAssessment result;
        using (SmtExprEncoder.SeedMultiplyFault())
            result = Check("return n * 2;", "return n + n;");

        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, result.DiagnosticCode);
        Assert.StartsWith("Z3 found an input that tells the variant apart, and the run gives the same result for both there: n = ",
            result.Cause, StringComparison.Ordinal);
        Assert.NotNull(result.Witness);
    }

    [Theory]
    [InlineData("return n * 3;", "return n + 3;", "Disproved")]
    [InlineData("return n * 2;", "return n + n;", "Refused")]
    public void RationalEquivalence_KeepsMandatoryDisagreement(string original, string replacement, string expected)
    {
        EquivalenceAssessment result;
        using (SmtExprEncoder.SeedMultiplyFault())
            result = Check(original, replacement, type: "Rational");
        Assert.Equal(expected, result.Verdict.ToString());
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, result.DiagnosticCode);
        Assert.NotNull(result.Witness);
    }

    private const string AliasSource = """
        module Probe.AliasCrossCheck
        error E { Big }
        type Small: BASE
          check value * 2 <= 10 rejects E.Big
          verify "small" {
            (1) == 1
            (6) rejects E.Big
          }
        pure F(n: Small): Integer
          verify "low" { (1) == 0 }
        { BODY }
        """;

    /// <summary>
    /// Under the seeded fault Z3 reads <c>value * 2 &lt;= 10</c> as
    /// <c>value + 2 &lt;= 10</c>, so it tells the two bodies apart at
    /// <c>n = 6</c>, which the alias refuses when run. The witness is
    /// complete, so the run disputes Z3 for every base type.
    /// </summary>
    [Theory]
    [InlineData("Integer")]
    [InlineData("Rational")]
    public void ADisproofAtAnInputItsParameterTypeRefuses_IsADisagreement(string type)
    {
        const string original = "if (n > 5) { return 1; } return 0;";
        const string replacement = "if (n > 5) { return 2; } return 0;";
        EquivalenceAssessment Run(bool fault)
        {
            var module = TrulicParser.Parse(AliasSource.Replace("BASE", type, StringComparison.Ordinal)
                .Replace("BODY", original, StringComparison.Ordinal));
            var candidate = TrulicParser.Parse(AliasSource.Replace("BASE", type, StringComparison.Ordinal)
                .Replace("BODY", replacement, StringComparison.Ordinal));
            foreach (var parsed in new[] { module, candidate })
                Assert.DoesNotContain(SemanticAnalyzer.Analyze([parsed]).Diagnostics,
                    diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            var variant = new MutationVariant(candidate, module.Name + ".F", MutationOp.ArgumentTransposition,
                new SourceLocation(11, 1), null, original, replacement);
            using (fault ? SmtExprEncoder.SeedMultiplyFault() : null)
                return new EquivalenceChecker().Check(module, [module], variant, CancellationToken.None);
        }

        Assert.Equal(EquivalenceVerdict.Proved, Run(fault: false).Verdict);
        var faulty = Run(fault: true);
        Assert.Equal(EquivalenceVerdict.Refused, faulty.Verdict);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, faulty.DiagnosticCode);
        Assert.Equal("Z3 found an input that tells the variant apart, and that input is outside the function's checks when run: "
            + "n fails its type's checks; n = 6", faulty.Cause);
        Assert.Null(faulty.Row);
    }
}
