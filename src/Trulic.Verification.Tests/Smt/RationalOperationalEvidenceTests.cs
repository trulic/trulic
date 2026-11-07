using Microsoft.Z3;
using Trulic.Runtime.Verification;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class RationalOperationalEvidenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeadOutcomeEncoding_RecordsLossOnlyWhenThereIsAQuestion(bool decision)
    {
        var body = decision
            ? "if (flag) { return x rounded Floor to 10000000; } return 0;"
            : "return x rounded Floor to 10000000;";
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(
            "module OutcomeBudget\npure F(x: Rational, flag: Boolean): Rational { " + body + " }");
        var output = DeadOutcomeRule.Run([module]);
        Assert.Empty(output.Dead);
        Assert.Empty(output.Findings);
        Assert.Equal(decision ? 1 : 0, output.OperationalLosses.Count);
        if (decision) Assert.Contains("encoding budget", output.OperationalLosses[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResourceLoss_IsNeverReplayedAsCachedDefectEvidence()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rational-resource-cache-" + Guid.NewGuid());
        try
        {
            var cache = MutationOutcomeCache.ForRoot(directory);
            var selected = new HashSet<(string TargetFunction, string EntryName)> { ("M.F", "row") };
            var row = new VerificationResult("row", "source", 1, 1, VerificationState.Unverified,
                Reason: VerificationFailureReason.OperationalResourceFailure, TargetFunction: "M.F");
            var fragment = new Trulic.Verification.Internal.ExecutionStage.RunFragment([], [row],
                new Dictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>>(), true);
            cache.Put("resource", selected, fragment);
            Assert.Null(cache.TryGet("resource", selected));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types",
        Justification = "Controlled allocation-failure injection verifies resource loss without exhausting the host.")]
    public void AbortedCheck_ExpiresThePreviousModel()
    {
        using var context = new Context();
        using var solver = SolverBounds.NewSolver(context);
        Assert.Equal(Status.SATISFIABLE, solver.Check());
        using (SolverBounds.ObserveWorkerStartsForTests(() => throw new OutOfMemoryException("allocation stopped")))
            Assert.Throws<OutOfMemoryException>(() => solver.Check());
        Assert.Throws<InvalidOperationException>(() => solver.Model);
        Assert.Empty(solver.UnsatCore);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types",
        Justification = "Controlled allocation-failure injection verifies resource loss without exhausting the host.")]
    public void AbortedOptimization_ExpiresThePreviousBound()
    {
        using var context = new Context();
        using var optimize = SolverBounds.NewOptimize(context);
        var x = context.MkRealConst("x");
        optimize.Assert(context.MkEq(x, context.MkReal(1)));
        var bound = optimize.MkMaximize(x);
        Assert.Equal(Status.SATISFIABLE, optimize.Check());
        Assert.Equal("1", bound.Upper);
        using (SolverBounds.ObserveWorkerStartsForTests(() => throw new OutOfMemoryException("allocation stopped")))
            Assert.Throws<OutOfMemoryException>(() => optimize.Check());
        Assert.Throws<InvalidOperationException>(() => bound.Upper);
    }
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types",
        Justification = "Controlled allocation-failure injection verifies resource loss without exhausting the host.")]
    public void AllocationFailure_IsMeasurementLossNeverAKilledMutant()
    {
        var entry = new VerifyEntry("allocation", "host", 1, 1, "allocation", 1,
            _ => throw new OutOfMemoryException("allocation stopped"));
        var row = Assert.Single(VerificationExecutor.Run([entry]));
        Assert.Equal(VerificationState.Unverified, row.State);
        Assert.Equal(MutationPolicy.RowReason.Infrastructure, MutationOutcomePolicy.CategorizeRow(row));
        var sample = ConjectureSampler.EscapedSample(new OutOfMemoryException("allocation stopped"),
            1, 7, true, "case 7");
        Assert.Equal(ConjectureSampler.Outcome.Unverified, sample.Outcome);
        Assert.Equal(7, sample.CasesRun);
    }

    [Theory]
    [InlineData("exists")]
    [InlineData("forall")]
    [InlineData("forall-exists")]
    [InlineData("exists-forall")]
    public void RealQuantifiers_ProvideNoModelOrProofEvidence(string pattern)
    {
        using var context = new Context();
        var x = context.MkRealConst("x");
        var body = context.MkEq(context.MkMul(x, x), context.MkReal(2));
        using var solver = SolverBounds.NewSolver(context);
        var y = context.MkRealConst("y");
        solver.Assert(pattern switch
        {
            "exists" => context.MkExists([x], body),
            "forall" => context.MkForall([x], body),
            "forall-exists" => context.MkForall([x], context.MkExists([y], context.MkEq(context.MkMul(y, y), x))),
            "exists-forall" => context.MkExists([x], context.MkForall([y], context.MkNot(context.MkEq(context.MkMul(y, y), x)))),
            _ => throw new InvalidOperationException(),
        });
        Assert.Equal(Status.UNKNOWN, solver.Check());
        Assert.Empty(solver.UnsatCore);
        Assert.Throws<InvalidOperationException>(() => solver.Model);
        Assert.Contains("real quantifiers", solver.ReasonUnknown, StringComparison.Ordinal);
    }
}
