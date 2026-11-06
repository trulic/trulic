using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;
using Trulic.Verification.Coverage;
using Xunit;

namespace Trulic.Verification.Tests.Coverage;

public sealed class CallerCreditFallbackTests
{
    private static readonly OutcomeKey Key = new(1, 1, BranchSiteKind.If, 0);
    private static CallRecord Call(string function, CallExit? exit = CallExit.Returned, string? result = "7", int parent = -1) =>
        new(function, ["1234"], [], 0, true, 1, exit, result, 0, 1, parent);
    private static VerificationResult Row(string target, IReadOnlyList<CallRecord>? calls) =>
        new("case", "fixture.trulic", 99, 1, VerificationState.Verified, TargetFunction: target, Calls: calls);
    private static FunctionCoverage Coverage(string target, VerificationResult row, params CallRecord[] calls) =>
        new(target, "Test", "fixture.trulic", [new(1, 1, 1, 1)
        {
            Outcomes = [new(Key, CoverageEvidence.ByExample) { ThroughCallers = [row] }],
        }])
        {
            Runs = [(row, calls.Select(c => (c, (IReadOnlySet<OutcomeKey>)new HashSet<OutcomeKey> { Key })).ToArray())],
        };

    [Theory]
    [InlineData("Unknown", false)]
    [InlineData("Test.Missing", false)]
    [InlineData("Test.Caller", false)]
    [InlineData("Test.Caller", true)]
    public void AnUnreadableCallSite_FailsClosedOnlyWhenTheParentHoldsASecret(string parent, bool secret)
    {
        var modules = new[] { TrulicParser.Parse("module Test\ntag Secret propagates blocks [Logging]\npure Caller(n: "
            + (secret ? "@Secret " : "") + "Integer): Integer { return n; }\npure Leaf(n: Integer): Integer { return n; }") };
        var calls = new[] { Call(parent), Call("Test.Leaf", parent: 0) };
        var row = Row("Test.Caller", calls);
        Assert.Equal(new[] { "Leaf(" + (secret ? "[redacted]" : "1234") + ") → 7 (via Caller)" },
            CallerRows.Quotes(Coverage("Test.Leaf", row, calls[1]), modules));
    }

    [Theory]
    [InlineData(CallExit.Returned, null, "none")]
    [InlineData(CallExit.Rejected, "Unknown", "rejects Unknown")]
    [InlineData(CallExit.Threw, "boom", "throws boom")]
    public void AnUnknownDeclaration_PreservesTheExitKind_AndRedactsUnassociatedArguments(CallExit exit, string? result, string expected)
    {
        var call = Call("Other.Leaf", exit, result);
        var row = Row("missing", null);
        Assert.Equal(new[] { "Leaf([redacted]) → " + expected + " (via missing)" },
            CallerRows.Quotes(Coverage("Other.Leaf", row, call), []));
    }

    [Fact]
    public void OnlyCompletedCreditedCallsAreQuoted_AndRepeatedQuotesAreCollapsed()
    {
        var completed = Call("Test.Leaf");
        var unfinished = Call("Test.Leaf", null);
        var unrelated = Call("Test.Leaf", result: "8");
        var row = Row("Test.Caller", [completed, unfinished, unrelated]);
        var fn = Coverage("Test.Leaf", row, completed, unfinished, completed);
        fn = fn with { Runs = [.. fn.Runs, (row, new[] { (unrelated, (IReadOnlySet<OutcomeKey>)new HashSet<OutcomeKey>()) })] };
        Assert.Equal(new[] { "Leaf(1234) → 7 (via Caller)" }, CallerRows.Quotes(fn, []));
        Assert.Empty(CallerRows.Quotes(fn with { Lines = [] }, []));
    }

    [Theory]
    [InlineData("let xs = [n]; let ys = xs.map(x => Leaf(x)); return n;", true)]
    [InlineData("let xs = [n]; let ys = xs.map(x => Leaf(x)); return n;", false)]
    [InlineData("let xs = [n]; let ys = xs.map(x => Leaf(it)); return n;", true)]
    [InlineData("return match Card(n) { Card(p) => Leaf(p) };", false)]
    [InlineData("return match Card(n) { Card { Pin: p } => Leaf(p) };", false)]
    [InlineData("return match Card(n) { Card(p) => Leaf(p) };", true)]
    public void Quotes_FollowLambdaAndTaggedPatternBindings(string body, bool secret)
    {
        var modules = new[] { TrulicParser.Parse("module Test\ntag Secret propagates blocks [Logging]\nunion Credential { Card(@Secret Pin: Integer) }\n"
            + "pure Caller(n: " + (secret ? "@Secret " : "") + "Integer): Integer { " + body
            + " }\npure Leaf(n: Integer): Integer { return n; }") };
        var calls = new[] { Call("Test.Caller"), Call("Test.Leaf", parent: 0) };
        var row = Row("Test.Caller", calls);
        var expected = secret || body.StartsWith("return match", StringComparison.Ordinal) ? "[redacted]" : "1234";
        Assert.Equal(new[] { "Leaf(" + expected + ") → 7 (via Caller)" }, CallerRows.Quotes(Coverage("Test.Leaf", row, calls[1]), modules));
    }

    [Theory]
    [InlineData("return user.Pin;", "[redacted]")]
    [InlineData("return 7;", "1234")]
    public void MissingSite_UsesTaggedFieldReadsEvenWithoutASecretParameter(string body, string expected)
    {
        var modules = new[] { TrulicParser.Parse("module Test\ntag Secret propagates blocks [Logging]\nshape User { @Secret Pin: Integer }\n"
            + "pure Caller(user: User): Integer { " + body + " }\npure Leaf(n: Integer): Integer { return n; }") };
        var calls = new[] { Call("Test.Caller"), Call("Test.Leaf", parent: 0) };
        var row = Row("Test.Caller", calls);
        Assert.Equal(new[] { "Leaf(" + expected + ") → 7 (via Caller)" }, CallerRows.Quotes(Coverage("Test.Leaf", row, calls[1]), modules));
    }

    [Theory]
    [InlineData("", "error E { No }", "No", "E.No")]
    [InlineData("import Shared", "", "No(\"denied\")", "E.No(\"denied\")")]
    [InlineData("import Shared", "", "No { Why: \"denied\", Code: 2 }", "E.No { Why: \"denied\", Code: 2 }")]
    [InlineData("import Shared { E }", "", "No", "E.No")]
    [InlineData("import Shared { Other }", "", "No", "No")]
    [InlineData("import Missing", "", "No", "No")]
    public void RejectionQuotes_UseOnlyTheCalleesVisibleError(string import, string error, string rendered, string expected)
    {
        var modules = new[]
        {
            TrulicParser.Parse("module Test\n" + import + "\n" + error + "\npure Leaf(n: Integer): Integer rejects E { return n; }"),
            TrulicParser.Parse("module Shared\nerror E { No }\nshape Other { N: Integer }"),
        };
        var call = Call("Test.Leaf", CallExit.Rejected, rendered);
        var row = Row("Test.Caller", [call]);
        Assert.Equal(new[] { "Leaf(1234) → rejects " + expected + " (via Caller)" }, CallerRows.Quotes(Coverage("Test.Leaf", row, call), modules));
    }

    [Fact]
    public void Summary_PreservesEveryEvidenceCategory_AndSingularEmptyCases()
    {
        var outcomes = Enum.GetValues<CoverageEvidence>().Select(e => new OutcomeCoverage(Key, e)).ToArray();
        var fn = new FunctionCoverage("Test.Leaf", "Test", "fixture.trulic", [new(1, 1, 1, 6) { Outcomes = outcomes }]);
        Assert.Equal("6 outcomes · 1 by example · 1 by proof only · 1 sampled only · 1 unverified only · 1 dead · 1 untaken", CallerRows.Summary(fn, []));
        Assert.Equal("0 outcomes", CallerRows.Summary(fn with { Lines = [] }, []));
        Assert.Equal("1 outcome · 1 by proof only", CallerRows.Summary(fn with { Lines = [new(1, 0, 0, 1) { Outcomes = [outcomes[1]] }] }, []));
    }
}
