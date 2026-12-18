using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public sealed class SampleInputTests
{
    private const string Policy = """
        module Audit.Policy
        pure Approved(n: Integer): Boolean
        {
          return n < 20

          verify "cutoff" {
            (20) == false
            (19) == true
          }
        }
        """;

    private static VerificationResult Quote(string claim, string example = "20", ProofCache? cache = null,
        string policy = Policy, bool local = false, bool positive = false)
    {
        var desk = $$"""
            {{(local ? policy : "module Audit.Desk\nimport Audit.Policy")}}
            {{(positive ? "error E { Invalid }" : "")}}
            pure Quote(n: Integer): Boolean
              {{(positive ? "rejects E\n  check n > 0 rejects E.Invalid" : "")}}
            {
              return Approved(n)

              verify "example" { ({{example}}) == false }
              {{(positive ? "verify \"rejected\" { (0) rejects E.Invalid }" : "")}}
              {{claim}}
            }
            """;
        ParsedModule[] modules = local ? [TrulicParser.Parse(desk)] : [TrulicParser.Parse(policy), TrulicParser.Parse(desk)];
        Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var output = ProofConjectureDispatcher.Run(modules, [.. modules.Select(m => m.Name + ".trulic")],
            cache, cache is null ? LogicHasher.ComputeTargetHashes(modules) : null);
        return Assert.Single(output.Results);
    }

    [Theory]
    [InlineData("all", false)]
    [InlineData("renamed", false)]
    [InlineData("all", true)]
    public void CutoffFailsInEitherLayout(string label, bool local)
    {
        var result = Quote($$"""verify "{{label}}" forall (n) { (n) == (n <= 20) }""", local: local);
        Assert.Equal(VerificationState.Failed, result.State);
        if (local) Assert.Null(result.SampledCases);
        else
        {
            Assert.Equal(1, result.SampledCases);
            Assert.Equal("counter-example at case 0: n = 20", result.Message);
        }
    }

    [Fact]
    public void WarmClaimUsesTheNewExampleAndItsDependencies()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string claim = """verify "all" forall (x: Integer) { (x) == (x < 20 || x == 7654321 + 1) }""";
            var cache = ProofCache.ForRoot(root.FullName);
            Assert.Equal(VerificationState.Verified, Quote(claim, "21", cache).State);
            Assert.Equal(VerificationState.Failed, Quote(claim, "7654322", cache).State);
            var policy = Policy + "\npure Input(): Integer {\n  return 21\n\n  verify \"positive\" { () > 0 }\n}";
            Assert.Equal(VerificationState.Verified, Quote(claim, "Input()", cache, policy).State);
            var changed = policy.Replace("return 21", "return 7654322", StringComparison.Ordinal);
            Assert.Equal(VerificationState.Failed, Quote(claim, "Input()", cache, changed).State);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("20 >= n", 20)]
    [InlineData("n < 21", 20)]
    [InlineData("n <= 19", 19)]
    public void DirectBoundaryAndNeighborsRunWithoutAnExampleAtTheCutoff(string comparison, int cutoff)
    {
        var result = Quote($$"""verify "all" forall (n) { (n) == ({{comparison}}) }""", "22");
        Assert.Equal(cutoff == 19 ? VerificationState.Verified : VerificationState.Failed, result.State);
        if (cutoff == 20) Assert.Contains("n = 20", result.Message);
    }

    [Theory]
    [InlineData("(n) == false\n(-n) == true", "1: [1-9][0-9]*, 2: 0")]
    [InlineData("(-n) == true\n(n) == false", "1: 0, 2: [1-9][0-9]*")]
    [InlineData("(-n) == true", "1: 0")]
    public void EachAssertionNeedsAnAcceptedInput(string rows, string counts)
    {
        var result = Quote($$"""
            verify "admitted" forall (n) where n >= 20 {
                {{rows}}
            }
            """, positive: true);
        Assert.Equal(VerificationState.Unverified, result.State);
        Assert.Equal(0, result.SampledCases);
        Assert.Matches(@"samples per assertion \(" + counts + @"\)", result.Message);
        Assert.Contains("seed 0x", result.Message);
        Assert.Contains("Approved", result.SolverRefusal);
    }

    [Fact]
    public void APartialCrossCheckKeepsTheCountsOfTheAssertionsItReached()
    {
        var result = Quote("""
            verify "admitted" forall (n) where n >= 20 {
              (n) == false
              (-n) == true
            }
            """, local: true, positive: true);
        Assert.Equal(VerificationState.Unverified, result.State);
        Assert.Equal(CrossCheckKind.EmptyDomain, result.CrossCheck!.Kind);
        Assert.Matches(@"samples per assertion \(1: [1-9][0-9]*, 2: 0\)", result.CrossCheck.Detail);
    }

    [Theory]
    [InlineData("false", VerificationState.Failed)]
    [InlineData("true", VerificationState.Unverified)]
    public void AnUnreachedAssertionCannotHideACounterexample(string expected, VerificationState state)
    {
        var result = Quote($$"""
            verify "admitted" forall (n) where n == 20 {
              (-n) == true
              (n) != {{expected}}
            }
            """, positive: true);
        Assert.Equal(state, result.State);
    }

    [Fact]
    public void SeparateInputsCanReachSeparateAssertions()
    {
        var result = Quote("""
            verify "positive inputs" forall (n) where n == 20 || n == -20 {
              (n) == false
              (-n) == false
            }
            """, positive: true);
        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Equal(1, result.SampledCases);
        Assert.Contains("samples per assertion (1: 2, 2: 1)", result.Message);
    }

    [Theory]
    [InlineData("n == 20", 2, 0)]
    [InlineData("n == -20", 0, 1)]
    [InlineData("n == 0", 0, 0)]
    [InlineData("n == 20 || n == -20", 2, 1)]
    public void CompletedSamplesKeepTheAcceptedCountsInSourceOrder(string where, int first, int second)
    {
        var result = Sample($$"""
            module Audit.Counts
            error E { Invalid }
            pure Accept(n: Integer): Integer
              rejects E
              check n > 0 rejects E.Invalid
            {
              return n

              verify "examples" {
                (0) rejects E.Invalid
                (20) == 20
              }
              verify "positive" forall (n) where {{where}} {
                (n) == n
                (-n) == -n
              }
            }
            """, caseCount: 8);
        Assert.Equal([first, second], result.AcceptedPerAssertion);
        Assert.Equal(Math.Min(first, second), result.CasesRun);
    }

    [Fact]
    public void AnExampleSuppliesOnlyTheParameterToTheClaimsOwnCollation()
    {
        var result = Sample("""
            module Test.Collation
            contextual Rank(n: Integer): List<String>
              using [Collation]
            {
              return ["Zed", "Åke"].sort(value => value, Collation)

              verify "ordinal" { (7654322) == ["Zed", "Åke"] }
              verify "supplied" forall (n) where n == 7654321 + 1 {
                (n, Collation: "en") == ["Åke", "Zed"]
              }
            }
            """);
        Assert.Equal(ConjectureSampler.Outcome.Verified, result.Outcome);
        Assert.Equal(1, result.CasesRun);
    }

    [Theory]
    [InlineData("n >= 2.0 && n < 10.0", "n < 10.0", ConjectureSampler.Outcome.Verified)]
    [InlineData("n > 2.0 && n < 2.0000000000000000000000000002", "false", ConjectureSampler.Outcome.Failed)]
    [InlineData("n > 2.0 && n < 2.0000000000000000000000000001", "false", ConjectureSampler.Outcome.Refused)]
    public void NarrowDecimalInterval(string where, string expected, ConjectureSampler.Outcome outcome)
    {
        var result = Sample($$"""
            module Narrow
            pure Approved(n: Decimal): Boolean
            {
              return n < 10.0

              verify "cutoff" { (10.0) == false }
              verify "S" forall (n) where {{where}} { (n) == {{expected}} }
            }
            """);
        Assert.Equal(outcome, result.Outcome);
        if (outcome == ConjectureSampler.Outcome.Failed)
            Assert.Contains("n = 2.0000000000000000000000000001", result.Detail);
    }

    private static ConjectureSampler.Result Sample(string source, int caseCount = ConjectureSampler.DefaultCaseCount)
    {
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var hir = EngineModules.Bind(module);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single();
        return ConjectureSampler.Sample(fn.Forall.Single(), fn, hir, 0xC971BB1D514F0BEE, caseCount);
    }
}
