using System;
using System.IO;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The key a <c>forall</c> claim of a function is cached under. The cache key includes the example inputs,
/// which do not affect the random seed. Each claim below
/// reads a form <see cref="LogicHasher.ClaimHash"/> keys specially: an application of <c>it</c>, bare or applied, in a
/// value, a field predicate, a branch or an arm, and a receiver call of another function, whose target the key folds.
/// </summary>
public sealed class ProofClaimKeyTests : IDisposable
{
    private const string Source = """
        module Test.Claims

        shape Box { Size: Integer }

        pure Grow(b: Box): Integer
        {
          return b.Size + 1

          verify "grows" { (Box { Size: 1 }) == 2 }
        }

        pure Twice(n: Integer): Integer
        {
          return n * 2

          verify "doubles" { (2) == 4 }
        }

        pure Measure(b: Box): Integer
        {
          return b.Size

          verify "measures" { (Box { Size: 3 }) == 3 }
          verify "a receiver call" forall (b) {
            (b) == b.Grow() - 1
          }
          verify "a subject application in a field predicate" forall (b) {
            (b) is { it(b) == Twice(b.Size) / 2 }
          }
          verify "a construction" forall (n: Integer) where n >= 0 {
            (Box { Size: n }) == n
          }
          verify "applications under a branch" forall (b) where b.Size >= 0 {
            (b) == (b.Size > 0 ? it(b) : it(Box { Size: 0 }) + b.Size)
          }
        }

        pure Sum(a: Integer, b: Integer): Integer
        {
          return a + b

          verify "adds" { (1, 2) == 3 }
          verify "addition commutes" forall (a, b) {
            (a, b) == it(b, a)
            (a, 0) == match a { 0 => it(0, 0), _ => it(0, a) }
          }
        }

        pure Zero(): Integer
        {
          return 0

          verify "zero" { () == 0 }
          verify "a bare subject" forall (n: Integer) {
            () == it - 0
            () == match it { 0 => it, _ => n }
          }
        }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-claim-keys-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void AReceiverEdit_InvalidatesTheClaimOnAWarmBuild()
    {
        const string source = """
            module Test.Receiver
            shape Box { Size: Integer }

            pure Grow(box: Box): Integer
            {
              return box.Size

              verify "zero" { (Box { Size: 0 }) == 0 }
            }

            pure Measure(b: Box): Integer
            {
              return b.Size

              verify "zero" { (Box { Size: 0 }) == 0 }
              verify "same size" forall (b) { (b) == b.Grow() }
            }
            """;

        VerificationState Run(string text, ProofCache? cache)
        {
            var modules = new[] { TrulicParser.Parse(text) };
            return Assert.Single(ProofConjectureDispatcher.Run(
                modules, ["Receiver.trulic"], cache, LogicHasher.ComputeTargetHashes(modules)).Results).State;
        }

        var warm = ProofCache.ForRoot(_root);
        Assert.Equal(VerificationState.Verified, Run(source, warm));
        var changed = source.Replace("return box.Size", "return 0", StringComparison.Ordinal);
        Assert.Equal(VerificationState.Failed, Run(changed, null));
        Assert.Equal(VerificationState.Failed, Run(changed, warm));
    }

    [Fact]
    public void ALawEdit_InvalidatesTheClaimOnAWarmBuild()
    {
        const string source = """
            module Test.Law

            pure Keep(n: Integer): Integer
            {
              return n

              verify "zero" { (0) == 0 }
              verify "law" forall (n) where n >= 0 && n < 100 { assert it(n) >= 0 }
            }
            """;

        VerificationState Run(string text, ProofCache? cache)
        {
            var modules = new[] { TrulicParser.Parse(text) };
            return Assert.Single(ProofConjectureDispatcher.Run(
                modules, ["Law.trulic"], cache, LogicHasher.ComputeTargetHashes(modules)).Results).State;
        }

        var warm = ProofCache.ForRoot(_root);
        Assert.Equal(VerificationState.Verified, Run(source, warm));
        var changed = source.Replace("assert it(n) >= 0", "assert it(n) > 0", StringComparison.Ordinal);
        Assert.Equal(VerificationState.Failed, Run(changed, null));
        Assert.Equal(VerificationState.Failed, Run(changed, warm));
    }

    /// <summary>A cached answer that quotes a line of the source answers again after an edit moves that line.</summary>
    [Fact]
    public void ALineInsertedAbove_MovesTheLineThatAWarmAnswerQuotes()
    {
        const string source = """
            module Test.Lines

            pure Keep(n: Integer): Integer
            {
              return n

              verify "zero" { (0) == 0 }
              verify "law" forall (n) { (n) == n + 1 }
            }
            """;

        string Run(string text, ProofCache? cache)
        {
            var modules = new[] { TrulicParser.Parse(text) };
            return Assert.Single(ProofConjectureDispatcher.Run(
                modules, ["Lines.trulic"], cache, LogicHasher.ComputeTargetHashes(modules)).Results).Message!;
        }

        var warm = ProofCache.ForRoot(_root);
        Assert.Contains("(line 8)", Run(source, warm), StringComparison.Ordinal);
        var moved = source.Replace("pure Keep", "// a note\npure Keep", StringComparison.Ordinal);
        Assert.Equal(Run(moved, null), Run(moved, warm));
    }

    [Theory]
    [InlineData("forall_Measure_a_receiver_call", 4520087797098461636UL)]
    [InlineData("forall_Measure_a_subject_application_in_a_field_predicate", 2481626564210900449UL)]
    [InlineData("forall_Measure_a_construction", 15035798991484283679UL)]
    [InlineData("forall_Measure_applications_under_a_branch", 4238721354584744658UL)]
    [InlineData("forall_Sum_addition_commutes", 15824706417124226945UL)]
    [InlineData("forall_Zero_a_bare_subject", 13903216706674012707UL)]
    public void AFunctionClaim_IsCachedUnderItsPinnedKey(string entryName, ulong key)
    {
        var modules = new[] { TrulicParser.Parse(Source) };
        var cache = ProofCache.ForRoot(_root);

        ProofConjectureDispatcher.Run(
            modules, ["Claims.trulic"], cache, LogicHasher.ComputeTargetHashes(modules));

        Assert.True(cache.TryGetClaim("Test.Claims", key, out var cached), $"no claim is cached under {key}");
        Assert.Equal(entryName, cached.EntryName);
    }
}
