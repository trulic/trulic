using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The enumerate/discharge split (#311) must not let the identity a
/// <see cref="ModuleVcSubject"/> publishes drift from the row its discharge
/// produces. These tests pin that contract: every enumerated subject's
/// identity — entry name, source file, location, target FQN, claim, tier —
/// equals the discharged <see cref="VerificationResult"/> byte-for-byte, and
/// <see cref="ModuleVcGenerator.Run"/> equals discharging what
/// <see cref="ModuleVcGenerator.CollectSubjects"/> yields.
/// </summary>
public class ModuleVcEnumerationConsistencyTests
{
    // Exercises all four claim families across both tiers each can carry:
    //  - check-sat: PositiveInt (Fast/Int), Sku (Background/String),
    //    Account shape (Background — Status is an uninterpreted union sort)
    //  - rejection: SafeGuard's E.Bad (Fast — has a construction site),
    //    E.Dead (Instant — no site)
    //  - match: Sign (Fast)
    //  - invariant: Activate×Balance (Instant — disjoint),
    //    Deposit×Balance (Background — overlapping)
    //  - decision table: Tier coverage (Fast) + per-row reachability (Fast)
    private const string Source = @"
module Test.Consistency

type PositiveInt: Integer check value > 0 rejects InvalidValue(Integer)

type Ratio: Decimal check value > 0.0 rejects InvalidRatio(""non-positive"")

type Sku: String check value.length > 0 rejects InvalidSku(""empty"")

error E {
  Bad
  Dead
}

union AccountStatus {
  Pending
  Active
}

pure SafeGuard(n: Integer): Integer
  rejects E
  check n >= 0 rejects E.Bad
{
  return n;
}

pure Sign(n: Integer): Integer {
  return match n {
    _ when n > 0 => 1,
    _ when n < 0 => -1,
  };
}

pure Tier(x: Integer): String {
  return table (x) {
    (>= 100) => ""hi""
    (< 100) => ""lo""
  };
}

shape Account {
  Balance: Integer
  Status: AccountStatus

  transitions on Status {
    Activate() {
      Pending => Active
    }
    Deposit(amount: Integer) {
      Active => Active
        with { Balance: Balance + amount }
    }
  }

  check Balance >= 0 rejects InvalidBalance(""negative"")
}
";

    private static IReadOnlyList<ModuleVcSubject> Subjects() =>
        ModuleVcGenerator.CollectSubjects(
            new[] { TrulicParser.Parse(Source) }, new[] { "c.trulic" });

    [Fact]
    public void EnumeratedIdentity_MatchesDischargeResult_ByteForByte()
    {
        var subjects = Subjects();
        // Discharge with no witnesses / proofs: this is exactly what
        // enumeration assumes, so every subject's tier must reproduce.
        var output = ModuleVcGenerator.Discharge(subjects);

        // Enumeration and discharge are 1:1 and order-preserving.
        Assert.Equal(subjects.Count, output.Results.Count);
        Assert.NotEmpty(subjects);

        for (var i = 0; i < subjects.Count; i++)
        {
            var subject = subjects[i];
            var result = output.Results[i];
            Assert.Equal(subject.EntryName, result.EntryName);
            Assert.Equal(subject.SourceFile, result.SourceFile);
            Assert.Equal(subject.Line, result.Line);
            Assert.Equal(subject.Column, result.Column);
            Assert.Equal(subject.TargetFunction, result.TargetFunction);
            Assert.Equal(subject.Claim, result.Claim);
            Assert.Equal(subject.Tier, result.Tier);
        }
    }

    [Fact]
    public void AllClaimFamilies_AndBothTiers_AreEnumerated()
    {
        var subjects = Subjects();

        // Every claim family is represented (the corpus deliberately covers all).
        Assert.Contains(subjects, s => s.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Contains(subjects, s => s.Claim == ModuleVcClaim.RejectionCompleteness);
        Assert.Contains(subjects, s => s.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Contains(subjects, s => s.Claim == ModuleVcClaim.InvariantPreservation);
        Assert.Contains(subjects, s => s.Claim == ModuleVcClaim.DecisionTableCoverage);
        Assert.Contains(subjects, s => s.Claim == ModuleVcClaim.DecisionTableReachability);

        // Both scheduling tiers a subject may be enumerated at appear, so the
        // identity test above actually exercises the Instant and non-Instant
        // enumeration paths rather than one of them.
        Assert.Contains(subjects, s => s.Tier == VcTier.Instant);
        Assert.Contains(subjects, s => s.Tier == VcTier.Fast);
        Assert.Contains(subjects, s => s.Tier == VcTier.Background);
    }

    [Fact]
    public void Run_EqualsDischargeOfCollectedSubjects()
    {
        var modules = new[] { TrulicParser.Parse(Source) };
        var paths = new[] { "c.trulic" };

        var run = ModuleVcGenerator.Run(modules, paths);
        var composed = ModuleVcGenerator.Discharge(
            ModuleVcGenerator.CollectSubjects(modules, paths));

        Assert.Equal(run.Results, composed.Results);
        Assert.Equal(run.Diagnostics, composed.Diagnostics);
    }

    [Fact]
    public void CollectSubjects_UnresolvedBaseType_EnumeratesBackground_WithoutThrowing()
    {
        // An unresolved base type name (mid-edit `type Foo: Ba…`) is the common
        // malformed case: it must not throw and falls to the conservative
        // Background sort.
        var module = TrulicParser.Parse(
            "module T\n\ntype Foo: Bar check value > 0 rejects E(\"x\")\n");
        var subjects = ModuleVcGenerator.CollectSubjects(new[] { module }, new[] { "t.trulic" });
        var subject = subjects.Single(s => s.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VcTier.Background, subject.Tier);
    }

    [Fact]
    public void CollectSubjects_NullBaseTypeName_DoesNotThrow_EnumeratesBackground()
    {
        // #311 review: a null base-type name (a malformed TypeRef reaching the
        // enumerator) must not throw — ResolveBaseTypeName would fault on a null
        // dictionary key, and CollectSubjects runs UNGUARDED on the async
        // discharge lane. It falls to the conservative Background sort instead.
        // Built entirely by `with` on a parsed alias (no AST constructor calls),
        // so the test never depends on an AST record's constructor shape.
        var parsed = TrulicParser.Parse("module T\n\ntype Foo: Integer check value > 0 rejects Bad(\"x\")\n");
        var realAlias = parsed.Declarations.OfType<TypeAliasDecl>().Single();
        var alias = realAlias with { BaseType = realAlias.BaseType with { Name = null! } };
        var module = parsed with { Declarations = new AstNode[] { alias } };

        var subjects = ModuleVcGenerator.CollectSubjects(new[] { module }, new[] { "t.trulic" });

        var subject = Assert.Single(subjects);
        Assert.Equal(ModuleVcClaim.CheckSatisfiability, subject.Claim);
        Assert.Equal(VcTier.Background, subject.Tier);
    }

    [Fact]
    public void CollectSubjects_ObservesCancellation()
    {
        // #311 review: enumeration runs under the driver lock, so a superseded
        // background cycle must be able to bail during CollectSubjects too.
        using var cts = new System.Threading.CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<System.OperationCanceledException>(() =>
            ModuleVcGenerator.CollectSubjects(
                new[] { TrulicParser.Parse(Source) }, new[] { "c.trulic" },
                cancellationToken: cts.Token));
    }

    [Fact]
    public void RefusedDischarge_OverBackgroundSubject_KeepsEnumeratedTier()
    {
        // #311 review: RefusedResult / EncoderErrorResult must carry the
        // subject's enumerated tier, not a hardcoded Fast. A String refined
        // alias is enumerated Background (uninterpreted sort); a check the
        // encoder refuses (`value / 2` over that sort) must still discharge at
        // Background so the enumerate/discharge tier-identity holds.
        var subjects = ModuleVcGenerator.CollectSubjects(
            new[] { TrulicParser.Parse("module T\n\ntype BadStr: String check value / 2 == 0 rejects Bad(\"x\")\n") },
            new[] { "t.trulic" });
        var subject = subjects.Single(s =>
            s.Claim == ModuleVcClaim.CheckSatisfiability && s.TargetFunction == "T.BadStr");
        Assert.Equal(VcTier.Background, subject.Tier);

        var output = ModuleVcGenerator.Discharge(new[] { subject });
        var row = Assert.Single(output.Results);
        Assert.Equal(VerificationState.Refused, row.State);
        Assert.Equal(subject.Tier, row.Tier);
    }

    [Fact]
    public void WitnessedRejection_IsEnumeratedFast_ButDischargesToInstantWitnessTier()
    {
        // The single inherent enumeration/discharge tier divergence (#311):
        // a rejection variant WITH a construction site is enumerated Fast
        // (it may need the symbolic solver), but a passing verify row that
        // witnesses it discharges the row at the Instant witness tier — a fact
        // knowable only after executing that row. Enumeration cannot see it,
        // so the scheduling tier stays the conservative Fast.
        var subjects = Subjects();
        var badReject = subjects.Single(s =>
            s.Claim == ModuleVcClaim.RejectionCompleteness
            && s.EntryName == "vc.reject.SafeGuard.Bad");

        Assert.Equal(VcTier.Fast, badReject.Tier);

        var witnessed = ModuleVcGenerator.Discharge(
            new[] { badReject },
            witnessedVariants: new HashSet<string> { "Test.Consistency.SafeGuard::E.Bad" });

        var row = Assert.Single(witnessed.Results);
        Assert.Equal(VerificationState.Verified, row.State);
        Assert.Equal(VcTier.Instant, row.Tier);
        Assert.Contains("witness", row.Message);
    }
}
