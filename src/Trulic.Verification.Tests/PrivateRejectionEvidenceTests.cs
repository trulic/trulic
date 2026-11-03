using Trulic.Runtime.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

public sealed class PrivateRejectionEvidenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ModuleAnalysisReads_DoNotScaleWithTheNumberOfPrivateRejecters(bool docs)
    {
        (int Reads, int Count) Measure(int count)
        {
            var source = "module Perf.Private\nerror Fault { Bad }\n" + string.Join("\n", Enumerable.Range(0, count).Select(i =>
                $"private pure H{i}(n: Integer): Integer rejects Fault check n > 0 rejects Fault.Bad {{ return n; }}"));
            var module = Trulic.Compiler.Syntax.TrulicParser.Parse(source);
            Assert.Empty(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics);
            var modules = new AnalysisReadCounter(module);
            var coverage = Enumerable.Range(0, count).Select(i => new Trulic.Verification.Coverage.FunctionCoverage($"Perf.Private.H{i}", "Perf.Private", "perf.trulic", [])).ToArray();
            int result;
            if (docs)
            {
                var run = new VerifyRun([], []) { Modules = modules, ModulePaths = ["perf.trulic"] };
                result = Trulic.Verification.Coverage.CallerRows.DocCredit(run).Count;
            }
            else
            {
                var findings = OutcomeObligationRule.Check(modules, coverage);
                Assert.Equal(Enumerable.Range(0, count).Select(i => $"Perf.Private.H{i}"), findings.Select(f => f.Target));
                result = findings.Count;
            }
            return (modules.Reads, result);
        }
        var one = Measure(1);
        var many = Measure(12);
        Assert.Equal(1, one.Count);
        Assert.Equal(12, many.Count);
        Assert.True(one.Reads > 0);
        Assert.Equal(one.Reads, many.Reads);
    }

    private sealed class AnalysisReadCounter(Trulic.Compiler.Ast.ModuleDecl module) : IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl>
    {
        public int Reads { get; private set; }
        public int Count => 1;
        public Trulic.Compiler.Ast.ModuleDecl this[int index] => index == 0 ? module : throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<Trulic.Compiler.Ast.ModuleDecl> GetEnumerator()
        {
            if (new System.Diagnostics.StackTrace().GetFrames().Any(frame => frame.GetMethod()?.DeclaringType == typeof(Trulic.Compiler.Analysis.ModuleAnalysis)
                && frame.GetMethod()?.Name == "Build")) Reads++;
            return ((IEnumerable<Trulic.Compiler.Ast.ModuleDecl>)new[] { module }).GetEnumerator();
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void Evidence_RequiresVerifiedSubjectCallOfExactFunctionKindAndRejectedExit()
    {
        var count = 0;
        var credited = 0;
        foreach (var state in Enum.GetValues<VerificationState>())
        foreach (var position in new[] { 0, 1, 2 })
        foreach (var identity in new[] { "exact", "other function", "other kind" })
        foreach (var exit in new CallExit?[] { null, CallExit.Returned, CallExit.Rejected, CallExit.Threw })
        {
            var call = new CallRecord(identity == "other function" ? "Other.Helper" : "Lib.Helper",
                [], [], 1, false, 0, exit, "Bad", 0, 0)
            {
                RejectionType = identity == "other kind" ? "Other.Fault+Variants+Bad" : "Lib.Fault+Variants+Bad",
            };
            var calls = new[] { call, call, call };
            calls[position] = call;
            for (var i = 0; i < calls.Length; i++)
                if (i != position) calls[i] = call with { Exit = CallExit.Returned };
            var row = new VerificationResult("caller", "Caller.trulic", 1, 1, state,
                Calls: calls, Subject: new CallSpan(1, 2));
            var expected = state == VerificationState.Verified && position == 1
                && identity == "exact" && exit == CallExit.Rejected;
            var actual = OutcomeObligationRule.HasRejectionEvidence(row, "Lib.Helper", "Lib.Fault+Variants+Bad");
            Assert.Equal(expected, actual);
            count++;
            if (actual) credited++;
        }
        Assert.Equal(144, count);
        Assert.Equal(1, credited);
    }
}
