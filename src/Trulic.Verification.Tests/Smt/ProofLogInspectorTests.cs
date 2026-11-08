using System.Diagnostics;
using Trulic.Verification.Smt;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.Smt;

public sealed class ProofLogInspectorTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"trulic-proof-inspection-{Guid.NewGuid():N}");
    private readonly ITestOutputHelper output;

    public ProofLogInspectorTests(ITestOutputHelper output)
    {
        this.output = output;
        Directory.CreateDirectory(directory);
    }

    [Theory]
    [MemberData(nameof(CanonicalProofs))]
    public void Inspect_AcceptsCanonicalProofOrigins(string query, string proof)
    {
        var result = Inspect(query, proof);

        Assert.Equal(ProofLogInspectionFailure.None, result.Failure);
        Assert.True(result.HasEmptyInference);
        Assert.True(result.AssumptionCount > 0);
    }

    [Fact]
    public void Inspect_RejectsAnEmptyLog()
    {
        var result = Inspect(IntegerQuery, "\n");

        Assert.Equal(ProofLogInspectionFailure.UnsafeOrMalformedCommand, result.Failure);
    }

    [Fact]
    public void Inspect_RejectsACompleteProofForAnotherGoal()
    {
        var result = Inspect(IntegerQuery, UnrelatedProof);

        Assert.Equal(ProofLogInspectionFailure.ForeignAssumption, result.Failure);
    }

    [Fact]
    public void Inspect_RejectsAnEmptyInferenceWithoutAnyGoalOrigin()
    {
        var result = Inspect(IntegerQuery, "(declare-fun rup () Proof)\n(infer rup)\n");

        Assert.Equal(ProofLogInspectionFailure.MissingAssumption, result.Failure);
        Assert.True(result.HasEmptyInference);
    }

    [Theory]
    [InlineData("(set-option :solver.proof.check false)\n")]
    [InlineData("(assert false)\n")]
    [InlineData("(check-sat)\n")]
    [InlineData("(unknown-command)\n")]
    [InlineData("(declare-fun x () Int)\n(set-option :solver.proof.check false)\n")]
    [InlineData("(assume true\n")]
    public void Inspect_RejectsCommandsOutsideTheCompleteLogGrammar(string proof)
    {
        var result = Inspect(IntegerQuery, proof);

        Assert.Equal(ProofLogInspectionFailure.UnsafeOrMalformedCommand, result.Failure);
    }

    [Fact]
    public void Inspect_DoesNotClaimThatStructuralInspectionChecksAnInference()
    {
        var result = Inspect("(declare-const x Int)\n(assert (> x 0))", InvalidProof);

        Assert.Equal(ProofLogInspectionFailure.None, result.Failure);
    }

    [Fact]
    public async Task Inspect_LeavesNoInputHandleForAChildProcessToInherit()
    {
        // A Windows backstop: Z3FileReaderPlacementTests is the guard. Windows refuses to delete a file that a child
        // process still holds; Unix does not. A run proves something only when children kept starting until the
        // inspection ended. Otherwise it writes "Inconclusive" to the test output and asserts nothing about handles.
        if (!OperatingSystem.IsWindows()) return;

        var queryPath = Path.Combine(directory, "long.query.smt2");
        var proofPath = Path.Combine(directory, "long.proof.smt2");
        File.WriteAllText(queryPath, IntegerQuery + string.Concat(Enumerable.Repeat("\n(assert true)", 200_000)));
        File.WriteAllText(proofPath, IntegerProof + string.Concat(Enumerable.Repeat("(infer rup)\n", 200_000)));
        var children = new List<Process>();
        var startedDuringInspection = 0;
        try
        {
            var inspection = Task.Run(() => ProofLogInspector.Inspect(queryPath, proofPath));
            while (!inspection.IsCompleted && children.Count < 200)
            {
                children.Add(Process.Start(new ProcessStartInfo("cmd.exe", "/d /q")
                {
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    UseShellExecute = false
                })!);
                if (!inspection.IsCompleted)
                    startedDuringInspection++;
                await Task.Delay(5);
            }

            var coveredToTheEnd = inspection.IsCompleted;
            Assert.Equal(ProofLogInspectionFailure.None, (await inspection).Failure);
            if (startedDuringInspection == 0 || !coveredToTheEnd)
            {
                output.WriteLine($"Inconclusive: {startedDuringInspection} of {children.Count} children started while the inspection ran; "
                    + $"the launches {(coveredToTheEnd ? "reached" : "stopped before")} its end.");
                return;
            }

            using var exclusiveQuery = new FileStream(queryPath, FileMode.Open, FileAccess.Read, FileShare.None);
            using var exclusiveProof = new FileStream(proofPath, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        finally
        {
            foreach (var child in children)
            {
                child.Kill();
                child.WaitForExit();
                child.Dispose();
            }
        }
    }

    public static TheoryData<string, string> CanonicalProofs => new()
    {
        { IntegerQuery, IntegerProof },
        { DecimalQuery, DecimalProof },
        { RowsQuery, RowsProof }
    };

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

    private const string IntegerProof = """
        (declare-fun x () Int)
        (define-const low Bool (>= x (- 100)))
        (define-const high Bool (<= x 100))
        (define-const bounds Bool (and low high))
        (assume bounds)
        (define-const equation Bool (= (* x 2) (+ x x)))
        (assume (not equation))
        (declare-fun rup () Proof)
        (infer rup)
        """;

    private const string DecimalQuery = """
        (declare-const a Real)
        (declare-const b Real)
        (assert (not (=> (and (>= a (- 1000000.0)) (<= a 1000000.0) (>= b (- 1000000.0)) (<= b 1000000.0)) (= (+ a b) (+ b a)))))
        """;

    private const string DecimalProof = """
        (declare-fun a () Real)
        (declare-fun b () Real)
        (define-const bounds Bool (and (>= a (- 1000000.0)) (<= a 1000000.0) (>= b (- 1000000.0)) (<= b 1000000.0)))
        (assume bounds)
        (assume (not (= (+ a b) (+ b a))))
        (declare-fun rup () Proof)
        (infer rup)
        """;

    private const string RowsQuery = """
        (declare-const n Int)
        (assert (not (=> (and (>= n 0) (<= n 100)) (and (= (* n 2) (+ n n)) (>= (* n 2) n)))))
        """;

    private const string RowsProof = """
        (declare-fun n () Int)
        (define-const bounds Bool (and (>= n 0) (<= n 100)))
        (assume bounds)
        (assume (or (not (= (* n 2) (+ n n))) (not (>= (* n 2) n))))
        (declare-fun rup () Proof)
        (infer rup)
        """;

    private const string InvalidProof = """
        (declare-fun x () Int)
        (define-const positive Bool (> x 0))
        (assume positive)
        (declare-fun rup () Proof)
        (infer rup)
        """;

    private const string UnrelatedProof = """
        (declare-fun y () Int)
        (assume (> y 1))
        (assume (< y 0))
        (declare-fun rup () Proof)
        (infer rup)
        """;
}
