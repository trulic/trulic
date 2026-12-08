using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public sealed class ProofLogInspectorTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"trulic-proof-inspection-{Guid.NewGuid():N}");

    public ProofLogInspectorTests()
    {
        Directory.CreateDirectory(directory);
    }

    [Fact]
    public void Inspect_RejectsACompleteProofForAnotherGoal()
    {
        var result = Inspect(IntegerQuery, UnrelatedProof);

        Assert.Equal(ProofLogInspectionFailure.ForeignAssumption, result.Failure);
    }

    [Theory]
    [InlineData("(assume (> x 0))\n(assume (<= x 0))", nameof(ProofLogInspectionFailure.None), 2)]
    [InlineData("", nameof(ProofLogInspectionFailure.MissingAssumption), 0)]
    [InlineData("(assume (> x 1))\n(assume (<= x 0))", nameof(ProofLogInspectionFailure.ForeignAssumption), 2)]
    public void Inspect_DoesNotCountNotFalseAsAQueryAssumption(
        string assumptions, string failure, int count)
    {
        var result = Inspect(
            """
            (declare-const x Int)
            (assert (> x 0))
            (assert (<= x 0))
            """,
            $"""
            (declare-const x Int)
            (assume (not false))
            {assumptions}
            (declare-fun rup () Proof)
            (infer rup)
            """);

        Assert.Equal(new ProofLogInspectionResult(Enum.Parse<ProofLogInspectionFailure>(failure), count, true), result);
    }

    [Theory]
    [InlineData("Int", "(- (- (- 7)))", "(- 7)")]
    [InlineData("Real", "(/ (- 10.0) (- 6.0))", "(/ 5.0 3.0)")]
    [InlineData("Real", "(to_real (- 7))", "(- 7.0)")]
    [InlineData("Int", "(to_int (/ (- 7.0) 3.0))", "(- 3)")]
    [InlineData("Int", "(+ 18446744073709551616 10 5)", "18446744073709551631")]
    [InlineData("Real", "(* 2.0 3.0 (/ 1.0 7.0))", "(/ 6.0 7.0)")]
    [InlineData("Int", "(- 9 2)", "7")]
    public void Inspect_AcceptsExactlyFoldedNumericOrigins(string sort, string queryBound, string proofBound)
    {
        Assert.Equal(new ProofLogInspectionResult(ProofLogInspectionFailure.None, 2, true),
            InspectBounds(sort, queryBound, proofBound));
    }

    [Theory]
    [InlineData("Int", "(to_int (/ (- 7.0) 3.0))", "(- 2)")]
    [InlineData("Int", "(+ x 0)", "x")]
    [InlineData("Real", "(/ 1.0 0.0)", "0.0")]
    [InlineData("Int", "(div 10 3)", "3")]
    [InlineData("Int", "(ite true 7 8)", "7")]
    public void Inspect_RejectsAnUnmatchedBoundOnTheSameSymbol(string sort, string queryBound, string proofBound)
    {
        Assert.Equal(new ProofLogInspectionResult(ProofLogInspectionFailure.ForeignAssumption, 2, true),
            InspectBounds(sort, queryBound, proofBound));
    }

    private ProofLogInspectionResult InspectBounds(string sort, string queryBound, string proofBound) => Inspect(
        $"""
        (declare-const x {sort})
        (assert (> x {queryBound}))
        (assert (<= x {proofBound}))
        """,
        $"""
        (declare-const x {sort})
        (assume (> x {proofBound}))
        (assume (<= x {proofBound}))
        (declare-fun rup () Proof)
        (infer rup)
        """);

    private ProofLogInspectionResult Inspect(string query, string proof)
    {
        var queryPath = Path.Combine(directory, $"{Guid.NewGuid():N}.query.smt2");
        var proofPath = Path.Combine(directory, $"{Guid.NewGuid():N}.proof.smt2");
        File.WriteAllText(queryPath, query);
        File.WriteAllText(proofPath, proof);
        return ProofLogInspector.Inspect(queryPath, proofPath);
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private const string IntegerQuery = """
        (declare-const x Int)
        (assert (not (=> (and (>= x (- 100)) (<= x 100)) (= (* x 2) (+ x x)))))
        """;

    private const string UnrelatedProof = """
        (declare-fun y () Int)
        (assume (> y 1))
        (assume (< y 0))
        (declare-fun rup () Proof)
        (infer rup)
        """;
}
