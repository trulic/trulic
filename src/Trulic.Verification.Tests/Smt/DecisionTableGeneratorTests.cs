using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Decision-table coverage &amp; reachability VCs (#394). Pins the four-state
/// outcome of the SMT discharge for the issue's three cases — a partitioning
/// table (Verified), a bounded gap table (Failed with a witness), a shadowed
/// row (Failed) — plus the open-domain and unencodable refusal paths, asserting
/// the full per-claim state mapping with exact counts (AGENTS.md N→M rule).
/// </summary>
public class DecisionTableGeneratorTests
{
    private static IReadOnlyList<VerificationResult> RunResults(string source) =>
        ModuleVcGenerator.Run(new[] { TrulicParser.Parse(source) }, new[] { "t.trulic" }).Results;

    private static IReadOnlyList<VerificationResult> RunResultsMulti(params string[] sources) =>
        ModuleVcGenerator.Run(
            sources.Select(TrulicParser.Parse).ToArray(),
            sources.Select((_, i) => $"m{i}.trulic").ToArray()).Results;

    private static IReadOnlyList<VerificationResult> AnalysisCleanResults(string source)
    {
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        return ModuleVcGenerator.Run([module], ["t.trulic"]).Results;
    }

    private static List<VerificationResult> Coverage(IEnumerable<VerificationResult> rows) =>
        rows.Where(r => r.Claim == ModuleVcClaim.DecisionTableCoverage).ToList();

    private static List<VerificationResult> Reachability(IEnumerable<VerificationResult> rows) =>
        rows.Where(r => r.Claim == ModuleVcClaim.DecisionTableReachability).ToList();

    private static IReadOnlyList<ModuleVcSubject> Subjects(string source) =>
        ModuleVcGenerator.CollectSubjects(new[] { TrulicParser.Parse(source) }, new[] { "t.trulic" });

    // ------------------------------------------------------------------
    // Case 1 — a partitioning table is total and every row reachable.
    // ------------------------------------------------------------------

    [Fact]
    public void PartitioningTable_CoverageVerified_NoUnreachableRow()
    {
        var results = RunResults(@"
module Test.Tables

pure Classify(x: Decimal): String {
  return table (x) {
    (< 100.0) => ""lo""
    (>= 100.0) => ""hi""
  };
}
");
        var coverage = Coverage(results);
        var reach = Reachability(results);

        // Exactly one coverage VC (Verified) and one reachability VC per row
        // (both rows reachable).
        var cov = Assert.Single(coverage);
        Assert.Equal(VerificationState.Verified, cov.State);
        Assert.Null(cov.Reason);

        Assert.Equal(2, reach.Count);
        Assert.All(reach, r => Assert.Equal(VerificationState.Verified, r.State));

        // Full state counts: nothing Failed / Refused across the table.
        Assert.DoesNotContain(results, r =>
            (r.Claim == ModuleVcClaim.DecisionTableCoverage || r.Claim == ModuleVcClaim.DecisionTableReachability)
            && r.State != VerificationState.Verified);
    }

    // ------------------------------------------------------------------
    // Case 2 — a bounded gap is flagged Failed, with the model as witness.
    // ------------------------------------------------------------------

    [Fact]
    public void GapTable_CoverageFailed_WithWitnessInsideTheHole()
    {
        var results = RunResults(@"
module Test.Tables

pure Gap(x: Decimal): String {
  return table (x) {
    (< 100.0) => ""lo""
    (>= 150.0) => ""hi""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        Assert.Contains("not exhaustive", cov.Message);
        Assert.Contains("no row matches", cov.Message);

        // The witness names an uncovered input; it must lie inside the [100,150)
        // hole — model-independent proof the gap is real (AGENTS.md: pin the
        // witness, not just its presence).
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        var xValue = witness.Fields!["x"].PrimitiveValue!;
        var x = decimal.Parse(xValue, CultureInfo.InvariantCulture);
        Assert.InRange(x, 100m, 149.999999m);
    }

    // ------------------------------------------------------------------
    // Case 3 — a fully-shadowed row is flagged unreachable (first-match).
    // ------------------------------------------------------------------

    [Fact]
    public void ShadowedRow_IsFlaggedUnreachable_CoverageStillVerifiedViaWildcard()
    {
        var results = RunResults(@"
module Test.Tables

pure Shadow(x: Integer): String {
  return table (x) {
    (>= 5) => ""a""
    (>= 10) => ""b""
    (_) => ""c""
  };
}
");
        // The wildcard makes coverage total.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);

        // One reachability row per rule. Row 2 (`>= 10`) is shadowed by row 1
        // (`>= 5`); rows 1 and 3 (`>= 5`, `_`) are reachable. Exactly one Failed.
        var reach = Reachability(results);
        Assert.Equal(3, reach.Count);
        var byState = reach.GroupBy(r => r.State).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(1, byState[VerificationState.Failed]);
        Assert.Equal(2, byState[VerificationState.Verified]);

        var dead = Assert.Single(reach, r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
        Assert.Contains("row 2", dead.Message);
        Assert.Contains("unreachable", dead.Message);
        // A row shadowed by an earlier row names first-match shadowing.
        Assert.Contains("first-match shadowing", dead.Message);
    }

    // ------------------------------------------------------------------
    // Case 4 — an open (unbounded) domain is Refused, not silently passed
    // and not a false Failed: it defers to the TRULIC2014 warning.
    // ------------------------------------------------------------------

    [Fact]
    public void OpenDomainTable_NoWildcard_IsRefused_DeferringToWarning()
    {
        var results = RunResults(@"
module Test.Tables

pure OpenLow(x: Rational): String {
  return table (x) {
    (>= 100) => ""hi""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, cov.Reason);
        Assert.Contains("open", cov.Message);

        // The lone row is still reachability-checked (row 0), and it is
        // satisfiable, so it verifies even though coverage is open.
        var row = Assert.Single(Reachability(results));
        Assert.Equal(VerificationState.Verified, row.State);
    }

    // ------------------------------------------------------------------
    // Refusal — an unencodable column (a union) refuses rather than pass.
    // ------------------------------------------------------------------

    [Fact]
    public void UnencodableColumn_RefusesCoverage_AndEmitsNoReachabilityRows()
    {
        var results = RunResults(@"
module Test.Tables

union Status {
  Active
  Inactive
}

pure Route(s: Status, x: Integer): String {
  return table (s, x) {
    (Active, >= 100) => ""a""
    (Inactive, >= 100) => ""b""
  };
}
");
        // A union column is unencodable and there is no all-wildcard catch-all,
        // so totality can't be established here → one honest Refusal.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, cov.Reason);

        // The single Refusal stands in for the whole table; no per-row
        // reachability rows duplicate it.
        Assert.Empty(Reachability(results));
    }

    // ------------------------------------------------------------------
    // String hybrid — the shipping-cost idiom (string + numeric, wildcard
    // catch-all) is total and every row reachable.
    // ------------------------------------------------------------------

    [Fact]
    public void StringHybridTable_WithWildcard_AllVerified()
    {
        var results = RunResults(@"
module Test.Tables

pure Ship(zip: String, sub: Decimal): Decimal {
  return table (zip, sub) {
    (""90210"", _) => 15.00
    (""10001"", >= 100.00) => 0.00
    (""10001"", _) => 8.00
    (_, _) => 10.00
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);

        var reach = Reachability(results);
        Assert.Equal(4, reach.Count);
        Assert.All(reach, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    // ------------------------------------------------------------------
    // Enumeration gate — a purely Boolean table is owned for REACHABILITY
    // only (finite-domain duplicate-row detection); its coverage stays with
    // the syntactic exhaustiveness tier, so no coverage subject is emitted.
    // ------------------------------------------------------------------

    [Fact]
    public void BooleanOnlyTable_EmitsReachabilityButNotCoverageSubjects()
    {
        var subjects = Subjects(@"
module Test.Tables

pure Flag(a: Boolean): Integer {
  return table (a) {
    (true) => 1
    (false) => 0
  };
}
");
        Assert.DoesNotContain(subjects, s => s.Claim == ModuleVcClaim.DecisionTableCoverage);
        Assert.Equal(2, subjects.Count(s => s.Claim == ModuleVcClaim.DecisionTableReachability));
    }

    // ------------------------------------------------------------------
    // Finding 2 — signed numeric literal thresholds encode as one literal
    // rather than being refused.
    // ------------------------------------------------------------------

    [Fact]
    public void NegativeEqualityLiteral_Encodes_NotRefused()
    {
        // A signed literal threshold must encode rather than be wrongly refused.
        var results = RunResults(@"
module Test.Tables

pure Neg(x: Integer): String {
  return table (x) {
    (-10) => ""neg""
    (_) => ""rest""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
        // The wildcard makes it total, and both rows (x == -10, and `_`)
        // discharge as reachable — so the negative literal genuinely encoded.
        var reach = Reachability(results);
        Assert.Equal(2, reach.Count);
        Assert.All(reach, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void NegativeRefinementBound_GapHasNegativeWitness()
    {
        // Score is [-50, 50]; `(>= 0)` leaves [-50, 0) uncovered — a bounded
        // hole (the -50 refinement bound must encode as a unary-minus ArithExpr
        // and be harvested into the tail probe). The witness is negative.
        var results = RunResults(@"
module Test.Tables

type Score: Integer check value >= -50 rejects TooLow(""lo"") check value <= 50 rejects TooHigh(""hi"")

pure Grade(x: Score): String {
  return table (x) {
    (>= 0) => ""ok""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        var x = int.Parse(witness.Fields!["x"].PrimitiveValue!, CultureInfo.InvariantCulture);
        Assert.InRange(x, -50, -1);
    }

    // ------------------------------------------------------------------
    // Finding 1 — a refined-alias column discharges over its REFINED domain,
    // not the base domain: no false gap / false unreachable outside the
    // refinement, while genuine within-domain defects still fire.
    // ------------------------------------------------------------------

    [Fact]
    public void RefinedColumn_TotalOverRefinedDomain_IsVerified_NoFalseGap()
    {
        // PositiveInt is value > 0; `>= 1` covers the whole refined domain. The
        // only uncovered base values are x <= 0, which cannot occur — so without
        // the refinement this would be a (false) open-domain Refusal, and with
        // it, Verified.
        var results = RunResults(@"
module Test.Tables

type PositiveInt: Integer check value > 0 rejects NonPositive(""must be > 0"")

pure Tier(x: PositiveInt): String {
  return table (x) {
    (>= 1) => ""ok""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void RefinedColumn_GapInsideRefinedDomain_IsStillFailed()
    {
        // A hole [10,20) that lies inside value > 0 is a genuine gap.
        var results = RunResults(@"
module Test.Tables

type PositiveInt: Integer check value > 0 rejects NonPositive(""must be > 0"")

pure Tier(x: PositiveInt): String {
  return table (x) {
    (< 10) => ""lo""
    (>= 20) => ""hi""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        var x = int.Parse(witness.Fields!["x"].PrimitiveValue!, CultureInfo.InvariantCulture);
        Assert.InRange(x, 10, 19);
    }

    [Fact]
    public void RefinedColumn_ShadowedRowInsideDomain_IsStillFailed()
    {
        // Over value > 0, `>= 1` already covers the whole refined domain, so
        // `>= 10` is fully shadowed. Coverage is total (no wildcard needed —
        // `>= 1` covers everything positive), and the shadowed row is dead even
        // when the discharge is narrowed to the refined domain.
        var results = RunResults(@"
module Test.Tables

type PositiveInt: Integer check value > 0 rejects NonPositive(""must be > 0"")

pure Tier(x: PositiveInt): String {
  return table (x) {
    (>= 1) => ""a""
    (>= 10) => ""b""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);

        // Row 1 (`>= 1`) is reachable; row 2 (`>= 10`) is fully shadowed.
        var reach = Reachability(results);
        Assert.Equal(2, reach.Count);
        var row = Assert.Single(reach, r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, row.Reason);
    }

    [Fact]
    public void DoublyBoundedRefinement_MakesASingleThresholdGapBounded_Failed_NotOpen()
    {
        // The subtle tail-probe interaction: Pct is [0,100], so the refinement
        // itself bounds the domain. A single-threshold table leaves [0,50)
        // uncovered — a BOUNDED hole (bounded below by the refinement, above by
        // the threshold), which must be Failed, not Refused as open. Sound only
        // because the refinement's literals feed the bounded-vs-open tail probe.
        var results = RunResults(@"
module Test.Tables

type Pct: Integer check value >= 0 rejects TooSmall(""neg"") check value <= 100 rejects TooBig(""big"")

pure Grade(x: Pct): String {
  return table (x) {
    (>= 50) => ""hi""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        var x = int.Parse(witness.Fields!["x"].PrimitiveValue!, CultureInfo.InvariantCulture);
        Assert.InRange(x, 0, 49);
    }

    // ------------------------------------------------------------------
    // A single-point bounded gap (`> 100` / `< 100` leaves exactly 100) is
    // still a bounded hole — Failed, not open.
    // ------------------------------------------------------------------

    [Fact]
    public void SinglePointGap_IsBoundedFailure_NotOpen()
    {
        var results = RunResults(@"
module Test.Tables

pure Hole(x: Integer): String {
  return table (x) {
    (> 100) => ""hi""
    (< 100) => ""lo""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        Assert.Equal("100", witness.Fields!["x"].PrimitiveValue);
    }

    // ------------------------------------------------------------------
    // A thresholdless encoded column is a free, unbounded dimension: a gap
    // that is bounded in one column but free in another is OPEN, not a
    // bounded coverage error (multi-column tail-probe soundness).
    // ------------------------------------------------------------------

    [Fact]
    public void FreeEncodedDimension_MakesGapOpen_NotBoundedFailure()
    {
        // x partitions into (< 0) and (> 0), leaving the line x = 0 uncovered
        // for ANY y. y is never constrained, so the uncovered strip is
        // unbounded in y → open (Refused), not a bounded gap.
        var results = RunResults(@"
module Test.Tables

pure Grid(x: Rational, y: Rational): String {
  return table (x, y) {
    (< 0, _) => ""neg""
    (> 0, _) => ""pos""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, cov.Reason);
    }

    // ------------------------------------------------------------------
    // Completeness — tables are lowered from more than function bodies. A
    // bounded gap must be caught in a function `check`, a shape/entity
    // declaration check, and a read model's fact, not only direct bodies.
    // ------------------------------------------------------------------

    [Fact]
    public void GapInsideFunctionCheckClause_IsCaught()
    {
        // The table sits in the function's `check` condition. Its bounded gap
        // must still surface a DecisionTableCoverage Failed.
        var results = RunResults(@"
module Test.Tables

pure Guarded(x: Integer): Integer
  check (table (x) {
    (< 100) => true
    (>= 150) => false
  }) rejects Bad(""gap"")
{
  return x;
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    [Fact]
    public void GapInsideAliasDeclarationCheck_IsCaught()
    {
        // A decision table in a refined alias's `check`, over `value`. (Shape /
        // entity field columns are grammatically inexpressible — table input
        // vars must be bare lowercase identifiers and fields are uppercase — so
        // `value` is the declaration-check column that types.)
        var results = RunResults(@"
module Test.Tables

type Gauge: Integer check (table (value) {
    (< 100) => true
    (>= 150) => false
  }) rejects Bad(""gap"")
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        Assert.Contains("Gauge", cov.TargetFunction);
    }

    // GapInsideProjectionHandler_IsCaught is retired (#744 D5): it tabled a
    // `let` of the implicit `state`. A fact has neither: its `with` reads the
    // record's fields, and a table's column is a lowercase name, so the one
    // column a fact could table is its binding, the whole variant.

    // ------------------------------------------------------------------
    // An ERROR variant's payload binder types a nested table exactly
    // like a union variant's, so error-handling table code is checked (not
    // Refused for lack of a type on the binding).
    // ------------------------------------------------------------------

    [Fact]
    public void MatchArmOverErrorVariant_TableTypesPayload_Discharges_NotRefused()
    {
        var results = RunResults(@"
module Test.Tables

error Failure {
  Bad(Amount: Integer)
}

pure Handle(e: Failure): String {
  return match e {
    Bad(amount) => table (amount) {
      (< 0) => ""neg""
      (>= 0) => ""nonneg""
    },
  };
}
");
        // `amount` types Integer from the error variant's payload, so the table
        // encodes and its coverage is certified total (< 0 ∪ >= 0 = all Integers).
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void MatchArmOverErrorVariant_BoundedGap_IsFailed()
    {
        var results = RunResults(@"
module Test.Tables

error Failure {
  Bad(Amount: Integer)
}

pure Handle(e: Failure): String {
  return match e {
    Bad(amount) => table (amount) {
      (< 0) => ""neg""
    },
  };
}
");
        // Integer payload bounds make the nonnegative uncovered region finite.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    [Fact]
    public void MatchArmOverUnionVariant_StillTypesPayload_Unchanged()
    {
        // Control: the union path is unchanged by adding errors to the index.
        var results = RunResults(@"
module Test.Tables

union Ev {
  Bumped(Amount: Integer)
}

pure Handle(e: Ev): String {
  return match e {
    Bumped(amount) => table (amount) {
      (< 0) => ""neg""
      (>= 0) => ""nonneg""
    },
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // The ExternFault BUILT-IN has no AST declaration, so the payload index
    // cannot see it on its own; the built-in domain contributes via
    // VariantDomains (#613 owner). An `Unexpected { Detail: d }` binding must
    // type, and a nested table over it must be checked, not waved through by
    // its catch-all (zero VCs) or Refused as unresolvable.
    // ------------------------------------------------------------------

    [Fact]
    public void MatchArmOverExternFaultPayload_TableTypesPayload_Checked_NotSkipped()
    {
        var results = RunResults(@"
module Test.Tables

pure Handle(f: ExternFault): String {
  return match f {
    Unexpected { Extern: ex, ExceptionType: t, Detail: d } => table (d) {
      (""timeout"") => ""t""
      (_) => ""other""
    },
  };
}
");
        // `d` types String from the built-in's payload, so the table encodes:
        // one coverage VC (total via the catch-all) and one reachability VC
        // per row, all Verified. An unresolved column plus the catch-all row
        // would hit the trivially-total wave-through (zero VCs), leaving the
        // rows unchecked.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
        var reach = Reachability(results);
        Assert.Equal(2, reach.Count);
        Assert.All(reach, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void MatchArmOverExternFaultPayload_ShadowedRow_IsFailed()
    {
        // The differential for the newly-typed domain (AGENTS.md: a
        // verification-outcome flip needs the same fixture narrowed to leave a
        // real hole and report Failed): a duplicate literal row is dead under
        // first-match. An untyped column would produce zero VCs and let the
        // dead row through unchecked.
        var results = RunResults(@"
module Test.Tables

pure Handle(f: ExternFault): String {
  return match f {
    Unexpected { Extern: ex, ExceptionType: t, Detail: d } => table (d) {
      (""timeout"") => ""t""
      (""timeout"") => ""dead""
      (_) => ""other""
    },
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);

        var reach = Reachability(results);
        Assert.Equal(3, reach.Count);
        var byState = reach.GroupBy(r => r.State).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(1, byState[VerificationState.Failed]);
        Assert.Equal(2, byState[VerificationState.Verified]);
        var dead = Assert.Single(reach, r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
        Assert.Contains("row 2", dead.Message);
    }

    [Fact]
    public void MatchArmOverExternFaultPayload_OpenDomain_RefusedAsOpen_NotUnresolved()
    {
        // Without a catch-all the typed String column is honestly Refused as an
        // OPEN domain — the same verdict the declared-error control gets —
        // not a "columns could not be resolved" refusal that concedes typing,
        // and with the row's reachability checked.
        var results = RunResults(@"
module Test.Tables

pure Handle(f: ExternFault): String {
  return match f {
    Unexpected { Extern: ex, ExceptionType: t, Detail: d } => table (d) {
      (""timeout"") => ""t""
    },
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, cov.Reason);
        var reach = Assert.Single(Reachability(results));
        Assert.Equal(VerificationState.Verified, reach.State);
    }

    [Fact]
    public void ErrorVsUnionSameVariantName_OwnerQualificationTypesTheErrorPayload()
    {
        // A union and an error both declare a `Pay` variant with DIFFERENT payload
        // types. The bare-name index poisons (ambiguous), but the match subject's
        // declared type (`Failure`) owner-qualifies the lookup, so the error's own
        // Integer payload wins and the table over `amount` discharges — the same
        // owner-disambiguation discipline union-vs-union collisions already use.
        var results = RunResults(@"
module Test.Tables

union Money {
  Pay(Amount: String)
}

error Failure {
  Pay(Amount: Integer)
}

pure Handle(e: Failure): String {
  return match e {
    Pay(amount) => table (amount) {
      (< 0) => ""neg""
      (>= 0) => ""nonneg""
    },
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // A let-alias column carries a guard written over the ORIGINAL
    // identity. `let s = x` makes column `s` the same value as `x`, so an
    // enclosing `if x > 0` guard narrows `s`; without remapping the guard is
    // dropped (column labelled `s`, guard references `x`) → a false gap.
    // ------------------------------------------------------------------

    [Fact]
    public void LetAliasColumn_GuardOnOriginalName_NarrowsColumn_NotFalseGap()
    {
        var results = RunResults(@"
module Test.Tables

pure Grade(x: Integer): String {
  let s = x;
  if (x > 0) {
    return table (s) {
      (> 0) => ""pos""
    };
  }
  return ""nonpos"";
}
");
        // On the `x > 0` branch `s == x > 0`, so `(> 0)` covers the whole
        // reachable domain — Verified. Without alias remapping the `x` guard is
        // dropped and `(> 0)` leaves (-∞, 0] uncovered → a false gap.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void LetAliasChain_GuardOnRootName_NarrowsColumn()
    {
        var results = RunResults(@"
module Test.Tables

pure Grade(x: Integer): String {
  let s = x;
  let t = s;
  if (x > 0) {
    return table (t) {
      (> 0) => ""pos""
    };
  }
  return ""nonpos"";
}
");
        // t ↦ s ↦ x: the chain resolves to root `x`, so the `x > 0` guard still
        // narrows column `t`.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void ArithmeticLetColumn_GuardOnOperand_NarrowsViaLetEquality()
    {
        var results = RunResults(@"
module Test.Tables

pure Grade(x: Rational): String {
  let s = x + 1;
  if (x > 0) {
    return table (s) {
      (> 1) => ""pos""
    };
  }
  return ""nonpos"";
}
");
        // `let s = x + 1` is an ARITHMETIC alias. The solver-side defining equality
        // `s == x + 1`, together with the guard `x > 0`, gives `s > 1` — so `(> 1)`
        // covers the whole reachable domain → Verified. The column types as the
        // BASE primitive (Rational, not a refined alias), so no false refinement
        // is inherited.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void LetAliasColumn_UnrelatedGuard_IsStillDropped()
    {
        var results = RunResults(@"
module Test.Tables

pure Grade(x: Rational, flag: Boolean): String {
  let s = x;
  if (flag) {
    return table (s) {
      (> 0) => ""pos""
    };
  }
  return ""nonpos"";
}
");
        // The `if flag` guard is unrelated to column `s` (aliasing `x`), so it is
        // correctly dropped and `(> 0)` leaves (-∞, 0] open → Refused. The let
        // machinery must not manufacture a spurious narrowing from an unrelated
        // guard.
        var cov = Assert.Single(Coverage(results));
        Assert.NotEqual(VerificationState.Verified, cov.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, cov.Reason);
    }

    [Fact]
    public void LetAliasSharedColumns_ContradictoryRow_IsUnreachable_NotSilentPass()
    {
        var results = RunResults(@"
module Test.Tables

pure Grade(x: Integer): Integer {
  let s = x;
  return table (s, x) {
    (< 0, >= 0) => 1
    (_, _) => 0
  };
}
");
        // SILENT-PASS: `s` and `x` are the same value (`let s = x`), so the
        // row `(< 0, >= 0)` is impossible — no single value is both < 0 and >= 0.
        // The solver-side equality `s == x` makes that row UNSAT → flagged
        // UNREACHABLE. Without it, `s` and `x` are independent consts and the dead
        // row is silently deemed reachable.
        var dead = Assert.Single(Reachability(results), r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
    }

    [Fact]
    public void ProjectionLetColumn_BranchGuardOnProjection_NarrowsColumn_NotFalseGap()
    {
        var results = RunResults(@"
module Test.Tables

shape Order {
  Amount: Integer
}

pure Fee(order: Order): String {
  let amount = order.Amount;
  if (order.Amount < 100 || order.Amount >= 150) {
    return table (amount) {
      (< 100) => ""lo""
      (>= 150) => ""hi""
    };
  }
  return ""mid"";
}
");
        // False-Failed: the alias is a PROJECTION (`order.Amount`); dropping the
        // branch guard on `order.Amount` would make [100, 150) look like an
        // uncovered gap.
        // The solver-side equality `amount == order.Amount` + the guard narrows the
        // reachable domain to `< 100 ∪ >= 150`, which the two rows cover exactly →
        // Verified, not a false bounded gap.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void LetInitializerOverACall_TypesTheColumn_AndTheGuardMakesTheRowTotal()
    {
        var results = RunResults(@"
module Test.Tables

pure Id(n: Integer): Integer { return n; }

pure Grade(x: Integer): Integer {
  let s = Id(x);
  if (s > 0) {
    return table (s) {
      (> 0) => 1
    };
  }
  return 0;
}
");
        // The initializer `Id(x)` is a call, and the tier now inlines a
        // same-module callee (#897), so the defining equality `s == x` IS
        // asserted. With the branch guard `s > 0` the single row covers the
        // reachable domain exactly. Before the inliner this Refused on the
        // untyped column; the honest-refusal path it stood for is pinned by
        // `LetInitializerWithNoAssertableDefinition_RefusesHonestly` below.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void LetInitializerWithNoAssertableDefinition_RefusesHonestly()
    {
        // A recursive callee has no fixed point this tier can build, so its
        // defining equality is still unassertable and the table Refuses rather
        // than reasoning over a value disconnected from its definition. The
        // language bans recursion, so only a fixture the analyzer would refuse
        // reaches this — which is what makes it a pin on the encoder's own
        // guard rather than on a program anyone writes.
        var results = RunResults(@"
module Test.Tables

pure Loop(n: Integer): Integer { return Loop(n); }

pure Grade(x: Integer): Integer {
  let s = Loop(x);
  if (s > 0) {
    return table (s) {
      (> 0) => 1
    };
  }
  return 0;
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Contains("is recursive", cov.Message, System.StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // Encoder-integration edges of the solver-side let-equalities.
    // ------------------------------------------------------------------

    [Fact]
    public void ArithmeticLet_MixedIntegerDecimal_WidensToRational_EqualityAsserts()
    {
        var results = RunResults(@"
module Test.Tables

pure Fee(i: Integer, d: Decimal): Decimal {
  let s = i + d;
  if (i >= 5 && d >= 5.0) {
    return table (s) {
      (>= 10.0) => 1.0
    };
  }
  return 0.0;
}
");
        // The Rational sum uses Real; retaining its defining equality lets
        // the input bounds establish coverage.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void ArithmeticLet_PureInteger_RequiresCheckedIntermediate()
    {
        var results = RunResults(@"
module Test.Tables

pure Fee(i: Integer, j: Integer): Integer {
  let s = i + j;
  if (i >= 5 && j >= 5) {
    return table (s) {
      (>= 10) => 1
    };
  }
  return 0;
}
");
        // Control: pure-Integer arithmetic stays Integer; `s == i + j`, `i,j >= 5`
        // does not exclude checked overflow before the table.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
    }

    [Fact]
    public void RefinedAliasBinding_InheritedCheckAsserted_TableDischarges_NotRefused()
    {
        var results = RunResults(@"
module Test.Tables

type PositiveInt: Rational check value > 0 rejects NonPositive(""np"")

pure Grade(x: PositiveInt): Integer {
  let s = x + 1;
  return table (s) {
    (> 1) => 1
  };
}
");
        // The non-column binding `x: PositiveInt` is minted at its BASE
        // sort (Int, not an uninterpreted alias sort) and its inherited check
        // `x > 0` is asserted. So `x + 1` encodes, the equality `s == x + 1`
        // asserts, and `x > 0 ⟹ s > 1` — which `(> 1)` covers → Verified. Without
        // resolving the base sort + inherited check, `x` is uninterpreted, the
        // equality is skipped, and the table Refuses / leaves a spurious gap.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void UnreachableSizeGuardBranch_DomainAxiomAsserted_NoFalseGap()
    {
        var results = RunResults(@"
module Test.Tables

pure Pick(items: List<Integer>, x: Integer): Integer {
  if (items.Length < 0) {
    return table (x) {
      (> 0) => 1
    };
  }
  return 0;
}
");
        // `items.Length >= 0` is a domain axiom the encoder records for the
        // heuristic size projection. Asserting it makes the `items.Length < 0`
        // branch UNSAT (unreachable), so the table there discharges vacuously
        // rather than reporting a false bounded gap / dead row over an impossible
        // path. Without the axiom, Z3 makes length negative and the branch looks
        // reachable → a false non-Verified result.
        var cov = Assert.Single(Coverage(results));
        Assert.NotEqual(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void SatisfiableSizeGuardBranch_StaysReachable_NotVacuous()
    {
        var results = RunResults(@"
module Test.Tables

pure Pick(items: List<Integer>, x: Integer): Integer {
  if (items.Length > 0) {
    return table (x) {
      (> 0) => 1
    };
  }
  return 0;
}
");
        // Control: `items.Length > 0` is satisfiable under `Length >= 0`, so the
        // branch stays reachable — the domain axiom must not vacuously verify it.
        // The guard on `items.Length` does not constrain the independent column
        // `x`, so `(> 0)` leaves x <= 0 uncovered → open domain Refused (a genuine
        // non-Verified, proving the branch is still analyzed).
        var cov = Assert.Single(Coverage(results));
        Assert.NotEqual(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void UnencodableRefinedBindingCheck_Propagates_TableRefuses_NotSilentPass()
    {
        var results = RunResults(@"
module Test.Tables

type Email: String check value.contains(""@"") rejects BadEmail(""bad"")

pure Route(e: Email): Integer {
  let s = e;
  return table (s) {
    (""a@b"") => 1
    (""noat"") => 2
  };
}
");
        // `e: Email` is a referenced non-column binding (`let s = e`), so its
        // inherited check `value.contains(""@"")` is asserted. That check is
        // unencodable (a String projection the id-hybrid can't model), so it
        // PROPAGATES and every table VC Refuses honestly — rather than being
        // swallowed, which would drop the refinement and let the `""noat""` row
        // (dead under the @ constraint) read as reachable (a silent pass).
        var all = Coverage(results).Concat(Reachability(results)).ToList();
        Assert.NotEmpty(all);
        Assert.All(all, r => Assert.Equal(VerificationState.Refused, r.State));
    }

    // ------------------------------------------------------------------
    // A transition arrow `check` reads a field as `self.<field>`, but
    // the transition scope holds bare field names; the check precondition must
    // still narrow a table over that field in the arrow's target / rejects /
    // with-update roots (not be dropped → a false open/gap).
    // ------------------------------------------------------------------

    // The arrow check compares a transition PARAM (a lowercase table column) to a
    // refined FIELD (`Cap: NonNeg`, value > 0). The field ref reads as
    // `self.Cap`, so the precondition only narrows the param once `self.Cap` is
    // normalized back to the bare field (and `Cap`'s refinement is asserted).
    // Shared shape header; each test appends the transitions + `}`.
    private const string NonNegCapShape = @"
module Test.Tables

type NonNeg: Integer check value > 0 rejects NonPositive(""np"")

union St {
  Open
  Closed(Fee: Integer)
}

shape Acct {
  Cap: NonNeg
  Status: St
";

    [Fact]
    public void TransitionArrowCheck_NarrowsTargetPayloadTable_NotFalseOpen()
    {
        var results = RunResults(NonNegCapShape + @"
  transitions on Status {
    Adjust(amount: Integer) {
      Open => Closed(table (amount) { (>= 0) => amount })
        check amount >= Cap rejects Bad(""bad"")
    }
  }
}
");
        // `check amount >= Cap` (rewritten to `self.Cap`) with `Cap > 0` narrows the
        // target-payload `table (amount)` to `amount >= Cap > 0`, so `(>= 0)` is
        // total → Verified. Without normalizing `self.Cap` to the bare field the
        // check is dropped and (-inf, 0) reads as an uncovered open domain.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    /// <summary>
    /// A field read as <c>self.Cap</c> is the field <c>Cap</c>: the arrow check that
    /// reads it inside a match over a rejecting call is refused as that form,
    /// whichever way the field is spelled, never read as a plain match whose
    /// table is then credited or failed.
    /// </summary>
    [Theory]
    [InlineData("Cap")]
    [InlineData("self.Cap")]
    public void TransitionArrowCheck_MatchOverARejectingCallReadingAField_IsRefused(string cap)
    {
        var results = AnalysisCleanResults(@"
module Test.Tables

error G {
  Negative
}

pure Gap(n: Integer): Integer
  rejects G
  check n >= 0 rejects G.Negative
  verify ""g"" {
    (1) == 1
    (-1) rejects Negative
  }
{
  return n;
}

union St {
  Open
  Closed(Fee: Integer)
}

shape Acct {
  Cap: Integer
  Status: St

  transitions on Status {
    Adjust(amount: Integer) {
      Open => Closed(table (amount) { (>= 0) => amount })
        check match Gap(amount - CAP) {
          G.Negative => false
          v => v >= 0
        } rejects G.Negative
    }
  }
}
".Replace("CAP", cap, System.StringComparison.Ordinal));
        var tables = Coverage(results).Concat(Reachability(results)).ToList();
        Assert.NotEmpty(tables);
        Assert.All(tables, table => Assert.Equal(VerificationState.Refused, table.State));
        Assert.All(tables, table => Assert.Contains("a match over a rejecting call", table.Message, System.StringComparison.Ordinal));
    }

    /// <summary>
    /// A receiver call on a field read as <c>self.Cap</c> names the function it
    /// reaches, as the same call on the bare field does, so the check narrows
    /// the table and its row is reached.
    /// </summary>
    [Theory]
    [InlineData("Cap")]
    [InlineData("self.Cap")]
    public void TransitionArrowCheck_ReceiverCallOnAField_NarrowsTheTable(string cap)
    {
        var results = AnalysisCleanResults(@"
module Test.Tables

error E {
  Bad
}

pure Twice(n: Integer): Integer
  verify ""t"" {
    (2) == 4
  }
{
  return n * 2;
}

union St {
  Open
  Closed(Fee: Integer)
}

shape Acct {
  Cap: Integer
  Status: St

  transitions on Status {
    Adjust(amount: Integer) {
      Open => Closed(table (amount) { (>= 0) => amount })
        check amount >= CAP.Twice() rejects E.Bad
    }
  }
}
".Replace("CAP", cap, System.StringComparison.Ordinal));
        var reach = Assert.Single(Reachability(results));
        Assert.Equal(VerificationState.Verified, reach.State);
    }

    [Fact]
    public void TransitionArrowCheck_NarrowsWithUpdateTable_NotFalseOpen()
    {
        var results = RunResults(NonNegCapShape + @"  Extra: Integer

  transitions on Status {
    Adjust(amount: Integer) {
      Open => Open
        check amount >= Cap rejects Bad(""bad"")
        with { Extra: table (amount) { (>= 0) => amount } }
    }
  }
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void TransitionArrowCheck_NarrowsRejectsPayloadTable_NotFalseOpen()
    {
        var results = RunResults(NonNegCapShape + @"
  transitions on Status {
    Adjust(amount: Integer) {
      Open => Closed(amount)
        check amount < Cap rejects TxErr.Bad(table (amount) { (> 0) => amount })
    }
  }
}

error TxErr {
  Bad(Code: Integer)
}
");
        // The rejects payload runs only when the check FAILED — `amount >= Cap`, and
        // `Cap > 0`, so `amount > 0` — narrowing the rejects `table (amount)` to
        // `amount > 0` → `(> 0)` total → Verified (the ¬check precondition narrows
        // it, mirroring the passed case).
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void TransitionArrowCheck_DifferentVariable_DoesNotSpuriouslyNarrow()
    {
        var results = RunResults(NonNegCapShape + @"
  transitions on Status {
    Adjust(amount: Integer, other: Integer) {
      Open => Closed(table (other) { (>= 0) => other })
        check amount >= Cap rejects Bad(""bad"")
    }
  }
}
");
        // Control: the check narrows `amount`, but the table is over the independent
        // param `other`, so it must NOT be narrowed — `(>= 0)` leaves other < 0
        // uncovered → open domain Refused, not a spurious Verified.
        var cov = Assert.Single(Coverage(results));
        Assert.NotEqual(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void TransitionArrowCheck_ShadowedByArmBinder_IsDropped_NotFalseUnreachable()
    {
        // The arrow check `Cap <= 100` references the FIELD `Cap`, so it is
        // read as `self.Cap <= 100`. Inside the target payload a
        // match arm binds the payload as `cap` (`Closed(cap)`, over the Fee
        // field, full Integer domain; a binder starts lowercase, #1241, D16,
        // so it can no longer be spelled `Cap` and the guard and the binder
        // are two names), and a `let x = cap` feeds it to a table column. The
        // guard must not reach the payload column: the table ranges over the
        // full Integer domain and the `(> 100)` row is reachable (Verified),
        // where a guard read onto the binder makes it read unreachable (a
        // false Failed). Before D16 the binder could be spelled `Cap`, and
        // dropping the guard on that rebind is what this pinned; the two
        // spellings now keep it apart.
        var results = RunResults(@"
module Test.Tables

union St {
  Open
  Closed(Fee: Integer)
}

shape Acct {
  Cap: Integer
  Status: St

  transitions on Status {
    Adjust(amount: Integer) {
      Open => Closed(match Status {
        Closed(cap) => {
          let x = cap;
          return table (x) {
            (> 100) => x
            (_) => 0
          };
        }
        Open => 0
      })
        check Cap <= 100 rejects Bad(""bad"")
    }
  }
}
");
        var reach = Reachability(results);
        Assert.Equal(2, reach.Count);
        Assert.All(reach, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void TransitionArrowNoCheck_TableDischargesOverFullParamDomain()
    {
        var results = RunResults(NonNegCapShape + @"
  transitions on Status {
    Adjust(amount: Integer) {
      Open => Closed(table (amount) { (>= 0) => amount })
    }
  }
}
");
        // Control: no arrow check, so the target-payload table over `amount` ranges
        // over the FULL Integer domain — `(>= 0)` leaves amount < 0 open → Refused,
        // never a spurious Verified.
        var cov = Assert.Single(Coverage(results));
        Assert.NotEqual(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // The `self.<field>` normalization must fire ONLY for the rewriter's
    // synthetic transition handle, never for a genuine in-scope `self` binding
    // (`self` is not a reserved word). Stripping a real `self.Amount` would drop
    // the `a == self.Amount` equality and the guard that narrows the column → a
    // dead row reads reachable (silent pass) or the table falsely Refuses.
    // ------------------------------------------------------------------

    [Fact]
    public void UserSelfBinding_FieldRefsNotStripped_GuardNarrowsColumn()
    {
        var results = RunResults(@"
module Test.Tables

shape Order {
  Amount: Integer
}

pure Route(self: Order): Integer {
  let a = self.Amount;
  if (self.Amount >= 100) {
    return table (a) {
      (< 100) => 1
      (>= 100) => 2
    };
  }
  return 0;
}
");
        // `self: Order` is a real parameter, so `self.Amount` must stay intact: the
        // let-equality `a == self.Amount` and the guard `self.Amount >= 100` (both
        // over the shared `Amount(self)` projection) narrow `a >= 100`, so the
        // `(< 100)` row is dead → exactly one reachability Failed, and coverage
        // stays Verified (the two rows partition Integer). If `self.Amount` were
        // wrongly stripped, the guard would be lost — the row reads reachable (a
        // silent pass) or the column un-encodes and the table Refuses.
        Assert.Equal(VerificationState.Verified, Assert.Single(Coverage(results)).State);
        var reach = Reachability(results);
        Assert.Equal(1, reach.Count(r => r.State == VerificationState.Failed));
    }

    // ------------------------------------------------------------------
    // A String let-alias of a projection. The column const is the id
    // hybrid (Int) but `encode(order.Zone)` returns the uninterpreted String
    // sort, so the defining equality sort-mismatches. Dropping it disconnects a
    // guard over `order.Zone` from the column → an impossible row reads reachable
    // (silent pass). Encode-or-refuse: the table must Refuse, not silently pass.
    // ------------------------------------------------------------------

    [Fact]
    public void StringLetAliasProjection_DefiningEqualityUnassertable_Refuses_NotSilentPass()
    {
        var results = RunResults(@"
module Test.Tables

shape Order {
  Zone: String
}

pure Classify(order: Order): Integer {
  let z = order.Zone;
  if (order.Zone == ""def"") {
    return table (z) {
      (""abc"") => 1
    };
  }
  return 0;
}
");
        // Under `order.Zone == ""def""` and `z == order.Zone`, the `(""abc"")` row is
        // impossible — but the String projection encodes to a sort the id-hybrid
        // column can't be equated with, so the column's own defining equality can't
        // be asserted. Rather than drop it (leaving `z` free so the dead row reads
        // reachable — a silent pass), the table Refuses honestly (four-state).
        var all = Coverage(results).Concat(Reachability(results)).ToList();
        Assert.NotEmpty(all);
        Assert.All(all, r => Assert.Equal(VerificationState.Refused, r.State));
    }

    // ------------------------------------------------------------------
    // A `let`-column bound to unary negation must TYPE and discharge (the
    // SMT encoder encodes `-x`, so `n == -x` asserts). Plain `/` and `rounded`
    // division stay untyped → the column Refuses honestly, since the encoder
    // cannot encode them and a free, disconnected column would be unsound.
    // ------------------------------------------------------------------

    [Fact]
    public void UnaryNegationColumn_TypesAndDischarges_NotRefused()
    {
        var results = RunResults(@"
module Test.Tables

pure Neg(x: Rational): Integer {
  let n = -x;
  return table (n) {
    (< 0) => 1
    (>= 0) => 2
  };
}
");
        // `-x` types `n` as Integer (negation preserves the numeric base) and the
        // encoder encodes it, so `(< 0) / (>= 0)` partitions Integer → Verified,
        // instead of Refusing an untyped column.
        Assert.Equal(VerificationState.Verified, Assert.Single(Coverage(results)).State);
    }

    [Fact]
    public void PlainDivisionColumn_TypesAsRational_AndDischarges()
    {
        var results = RunResults(@"
module Test.Tables

pure Half(x: Integer): Integer {
  let q = x / 2;
  return table (q) {
    (< 0) => 1
    (>= 0) => 2
  };
}
");
        // Exact division retains its defining equality.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void UnrelatedLetWithUnmodelledRefinement_DoesNotRefuseIndependentTable()
    {
        var results = RunResults(@"
module Test.Tables

type Email: String check value.contains(""@"") rejects BadEmail(""bad"")

pure Route(x: Integer, email: Email): Integer {
  let unused = email;
  return table (x) {
    (< 0) => 0
    (>= 0) => 1
  };
}
");
        // The binding-relevance set is the transitive closure REACHABLE from
        // the table's columns and guards, not a flat scan of every in-scope let.
        // `let unused = email` is unrelated to `table (x)` (neither the column nor a
        // guard depends on it), so `email`'s unmodellable `value.contains(""@"")`
        // refinement is never asserted and the numeric partition still Verifies —
        // instead of an unrelated local spuriously Refusing a certifiable table.
        Assert.Equal(VerificationState.Verified, Assert.Single(Coverage(results)).State);
    }

    [Fact]
    public void IfExpressionGuard_NarrowsColumn_DeadRowFlagged()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Integer, flag: Boolean): Integer {
  if (if (flag) { x >= 0 } else { x >= 0 }) {
    return table (x) {
      (< 0) => 1
      (>= 0) => 2
    };
  }
  return 0;
}
");
        // The path guard is an if-EXPRESSION `if flag { x >= 0 } else { x >= 0 }`.
        // Both `ReferencesAnyColumn` and the free-identifier walker must traverse
        // IfExpr, or the guard is treated as not touching `x`, `flag` is never
        // minted, and the guard is dropped → `(< 0)` reads reachable over the full
        // domain. With IfExpr traversed, the guard narrows `x >= 0`, so `(< 0)` is
        // dead → one reachability Failed, coverage still Verified.
        Assert.Equal(VerificationState.Verified, Assert.Single(Coverage(results)).State);
        Assert.Equal(1, Reachability(results).Count(r => r.State == VerificationState.Failed));
    }

    [Fact]
    public void LiteralLetColumn_TypesAndDischarges_NotRefused()
    {
        var results = RunResults(@"
module Test.Tables

pure Pick(): Integer {
  let x = 42;
  return table (x) {
    (< 100) => 1
    (>= 100) => 2
  };
}
");
        // A `let`-column bound to an integer literal types as Integer (the
        // encoder equates `x == 42`), so the partition discharges instead of an
        // untyped column being Refused.
        Assert.Equal(VerificationState.Verified, Assert.Single(Coverage(results)).State);
    }

    [Fact]
    public void CrossModuleAmbiguousFieldAlias_Refuses_NotWrongDomainVerify()
    {
        var results = RunResultsMulti(
            @"module Billing

type Amount: Decimal check value >= 0 rejects NegAmt(""neg"")

shape Order {
  Total: Amount
}",
            @"module App

import Billing.Order

type Amount: Integer

pure Classify(o: Order): Integer {
  let t = o.Total;
  return table (t) {
    (< 0) => 1
    (>= 0) => 2
  };
}");
        // `App` declares `type Amount: Integer` and imports `Billing.Order`,
        // whose `Total: Amount` means BILLING's `Amount: Decimal`. The bare field
        // type name `Amount` is ambiguous across the two visible modules, so
        // resolving it un-types the column and the table Refuses honestly — rather
        // than silently resolving through App's local `Amount` and verifying the
        // partition over the WRONG (Integer) domain.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
    }

    [Fact]
    public void RenderStringHybridValue_EscapesSpecialCharacters()
    {
        using var ctx = new Trulic.Verification.Smt.Ir.Context();
        var byId = new Dictionary<int, string> { [0] = "a\"b\\c\td" };
        var rendered = DecisionTableGenerator.RenderStringHybridValue(byId, ctx.MkInt(0));
        // A witness string with quotes / backslashes / control chars renders
        // as an unambiguous, pasteable literal (escaped), not a broken raw splice.
        Assert.Equal("\"a\\\"b\\\\c\\td\"", rendered);
    }

    // ------------------------------------------------------------------
    // A match-arm payload binder that REUSES the subject name shadows
    // the subject there, so the subject-pattern guard (`Bumped(x)` on the
    // numeric payload column) must be skipped, not encoded → false Refuse.
    // ------------------------------------------------------------------

    [Fact]
    public void MatchArmPayloadShadowsSubject_TableOverPayload_Discharges_NotRefused()
    {
        var results = RunResults(@"
module Test.Tables

union Ev {
  Bumped(Amount: Integer)
}

pure Handle(x: Ev): String {
  return match x {
    Bumped(x) => table (x) {
      (< 0) => ""neg""
      (>= 0) => ""nonneg""
    },
  };
}
");
        // The arm binds `x` (the payload), shadowing the match subject `x`. The
        // subject-pattern guard `Bumped(x)` must NOT be encoded on the numeric
        // payload column — the payload table types over Integer and is total.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void MatchArmNonShadowingPayload_StillCarriesSubjectNarrowing()
    {
        var results = RunResults(@"
module Test.Tables

union Ev {
  Bumped(Amount: Integer)
}

pure Handle(x: Ev): String {
  return match x {
    Bumped(amount) => table (amount) {
      (< 0) => ""neg""
      (>= 0) => ""nonneg""
    },
  };
}
");
        // Control: a NON-shadowing binder (`amount`) leaves the subject `x`
        // unshadowed and the payload table still types + discharges normally.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // Finding B — a compound refinement bound (`value <= 50 + 50`) is
    // harvested at its EFFECTIVE constant (100), not the leaf 50, so a gap
    // below the effective bound stays a bounded Failure, not softened to open.
    // ------------------------------------------------------------------

    [Fact]
    public void CompoundRefinementBound_HarvestsEffectiveConstant_BoundedFailure()
    {
        var results = RunResults(@"
module Test.Tables

type Capped: Integer check value >= 0 rejects Lo(""lo"") check value <= 50 + 50 rejects Hi(""hi"")

pure Grade(x: Capped): String {
  return table (x) {
    (< 60) => ""lo""
  };
}
");
        // Domain [0,100]; `< 60` leaves [60,100] uncovered — a bounded hole.
        // Leaf-harvesting 50 (from 50 + 50) would wrongly make [60,100] look
        // open (Refused); the effective bound 100 keeps it Failed.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        var x = int.Parse(witness.Fields!["x"].PrimitiveValue!, CultureInfo.InvariantCulture);
        Assert.InRange(x, 60, 100);
    }

    // ------------------------------------------------------------------
    // Finding C — a dead FIRST row (unsatisfiable over the refined domain) is
    // reachability-checked too, not silently shipped.
    // ------------------------------------------------------------------

    [Fact]
    public void DeadFirstRowUnderRefinement_IsFlaggedUnreachable()
    {
        var results = RunResults(@"
module Test.Tables

type PositiveInt: Integer check value > 0 rejects NonPositive(""np"")

pure First(x: PositiveInt): String {
  return table (x) {
    (< 0) => ""neg""
    (_) => ""rest""
  };
}
");
        // The wildcard covers everything, so coverage verifies; but row 1
        // (`< 0`) can never match a positive value.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);

        var reach = Reachability(results);
        Assert.Equal(2, reach.Count);
        var dead = Assert.Single(reach, r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
        Assert.Contains("row 1", dead.Message);
        // Row 0 has no priors to shadow it — the message must blame the
        // unsatisfiable refinement, not first-match shadowing.
        Assert.Contains("unsatisfiable under the column refinements", dead.Message);
        Assert.DoesNotContain("first-match shadowing", dead.Message);
        Assert.DoesNotContain("earlier rows", dead.Message);
    }

    // ------------------------------------------------------------------
    // A purely-Boolean table gets per-row reachability (the syntactic
    // tier catches boolean exhaustiveness but not a duplicate covered row).
    // ------------------------------------------------------------------

    [Fact]
    public void BooleanTable_DuplicateRow_IsFlaggedUnreachable()
    {
        var results = RunResults(@"
module Test.Tables

pure Flag(b: Boolean): Integer {
  return table (b) {
    (true) => 1
    (true) => 2
    (false) => 3
  };
}
");
        // Coverage stays with the syntactic tier — this family emits no
        // coverage VC for a boolean-only table.
        Assert.Empty(Coverage(results));

        // Reachability: row 2 (`true`) is dead — row 1 already matched it.
        var reach = Reachability(results);
        Assert.Equal(3, reach.Count);
        var dead = Assert.Single(reach, r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
        Assert.Contains("row 2", dead.Message);
        Assert.Contains("first-match shadowing", dead.Message);
    }

    [Fact]
    public void BooleanTable_NoDuplicate_AllRowsReachable()
    {
        var results = RunResults(@"
module Test.Tables

pure Flag(b: Boolean): Integer {
  return table (b) {
    (true) => 1
    (false) => 0
  };
}
");
        Assert.Empty(Coverage(results));
        var reach = Reachability(results);
        Assert.Equal(2, reach.Count);
        Assert.All(reach, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    // ------------------------------------------------------------------
    // Two columns sharing a label must each contribute a
    // distinct witness field (no clobbering the counter-example).
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // A MIXED unencodable + Boolean table must Refuse, not
    // slip through every tier silently (Boolean literal must not suppress the
    // unencodable refusal).
    // ------------------------------------------------------------------

    [Fact]
    public void MixedUnionAndBooleanTable_OnFunctionRoot_Refuses_NotSilentlyPassed()
    {
        var results = RunResults(@"
module Test.Tables

union Status {
  Active
  Inactive
}

pure Route(s: Status, flag: Boolean): Integer {
  return table (s, flag) {
    (Active, true) => 1
    (Inactive, false) => 0
  };
}
");
        // status is a union (unencodable) and there is no all-wildcard catch-all,
        // so the whole table Refuses — the Boolean column must not make the
        // syntactic boolean tier "own" (and silently pass) it.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, cov.Reason);
        Assert.Empty(Reachability(results));
    }

    [Fact]
    public void UnencodableTableWithWildcardCatchAll_IsTriviallyTotal_NoRefusal()
    {
        // A union table WITH an all-wildcard catch-all is trivially total, so it
        // needs no Refused coverage row (Refusing would falsely claim coverage
        // is uncertifiable). Mirrors the dogfooded union decision tables.
        var results = RunResults(@"
module Test.Tables

union Status {
  Active
  Inactive
}

pure Route(s: Status, flag: Boolean): Integer {
  return table (s, flag) {
    (Active, true) => 1
    (_, _) => 0
  };
}
");
        Assert.Empty(Coverage(results));
        Assert.Empty(Reachability(results));
    }

    // ------------------------------------------------------------------
    // Duplicate inputs share thresholds, so a gap bounded by
    // thresholds on the SAME variable across columns is Failed, not open.
    // ------------------------------------------------------------------

    [Fact]
    public void DuplicateInput_BoundedGapAcrossSharedThresholds_IsFailed_NotOpen()
    {
        var results = RunResults(@"
module Test.Tables

pure Dup(x: Integer): String {
  return table (x, x) {
    (< 100, _) => ""lo""
    (_, >= 200) => ""hi""
  };
}
");
        // The same x is bounded to [100,200) — a bounded hole, not an open tail.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        var x = int.Parse(witness.Fields!["x"].PrimitiveValue!, CultureInfo.InvariantCulture);
        Assert.InRange(x, 100, 199);
    }

    [Fact]
    public void DuplicateInput_GenuinelyOpen_StaysRefusedOpen()
    {
        var results = RunResults(@"
module Test.Tables

pure Dup(x: Rational): String {
  return table (x, x) {
    (>= 100, _) => ""hi""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, cov.Reason);
    }

    // ------------------------------------------------------------------
    // The tail probe must harvest a refinement's EFFECTIVE
    // affine bound (isolate `value`), not its leaf literals. `value + 50 >= 0`
    // bounds value at -50; harvesting the leaves 0/50 would leave the lower gap
    // looking unbounded and soften a bounded coverage hole to a refusal.
    // ------------------------------------------------------------------

    [Fact]
    public void AffineRefinementLowerBound_BoundedGap_IsFailed_NotSoftenedOpen()
    {
        var results = RunResults(@"
module Test.Tables

type T: Integer check value + 50.0 >= 0 rejects Lo(""lo"") check value <= 100 rejects Hi(""hi"")

pure Route(x: T): Integer {
  return table (x) {
    (> 20) => 1
    (> 10) => 2
  };
}
");
        // Domain is [-50, 100] (value + 50.0 >= 0 ⇒ value >= -50). Coverage is
        // value > 10, so the hole is [-50, 10] — BOUNDED below by the refinement's
        // effective bound -50. Pre-fix the harvest recorded leaves {0, 50, 100} and
        // missed -50, so the probe read the lower gap as an open tail → Refused;
        // now -50 is harvested and the hole is a bounded Failed.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        var x = int.Parse(witness.Fields!["x"].PrimitiveValue!, CultureInfo.InvariantCulture);
        Assert.InRange(x, -50, 10);
    }

    [Fact]
    public void AffineRefinementScaledBound_BoundedGap_IsFailed_NotSoftenedOpen()
    {
        var results = RunResults(@"
module Test.Tables

type T: Integer check value >= 0 rejects Lo(""lo"") check value + 0.0 + value <= 100 rejects Hi(""hi"")

pure Route(x: T): Integer {
  return table (x) {
    (< 20) => 1
    (< 30) => 2
  };
}
");
        // `value + 0.0 + value <= 100` ⇒ value <= 50 (coefficient 2). Domain [0, 50],
        // coverage value < 30, hole [30, 50] — bounded above by the effective bound
        // 50, which is not a leaf of the refinement. Pre-fix softened to open;
        // now the scaled affine bound 50 is harvested → bounded Failed.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        var x = int.Parse(witness.Fields!["x"].PrimitiveValue!, CultureInfo.InvariantCulture);
        Assert.InRange(x, 30, 50);
    }

    [Fact]
    public void AffineRefinement_GenuinelyOpenDomain_StaysRefusedOpen()
    {
        var results = RunResults(@"
module Test.Tables

type T: Rational check value + 50 >= 0 rejects Lo(""lo"")

pure Route(x: T): Rational {
  return table (x) {
    (< 3) => 1
    (< 5) => 2
  };
}
");
        // Only a lower affine bound (value >= -50); the domain is open above. The
        // uncovered region value >= 5 is a genuine unbounded tail — harvesting -50
        // doesn't bound it — so it stays correctly Refused-open (the fix tightens
        // the beyond-set, it doesn't force bounded).
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, cov.Reason);
    }

    [Fact]
    public void NonAffineValueRefinement_BoundedGap_IsFailed_SolverSide()
    {
        var results = RunResults(@"
module Test.Tables

type T: Integer check value * 1.0 * value <= 100 rejects Bad(""bad"")

pure Route(x: T): Integer {
  return table (x) {
    (< 3) => 1
    (< 5) => 2
  };
}
");
        // `value * 1.0 * value <= 100` bounds the domain to [-10, 10], so the gap [5, 10]
        // is genuinely BOUNDED. The solver-side classification (Z3 Optimize
        // over the ASSERTED non-linear constraint) finds finite max/min and
        // returns Failed — the CORRECT verdict. An affine harvest cannot
        // normalize `value * 1.0 * value` and would over-conservatively Refuse.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        var x = int.Parse(witness.Fields!["x"].PrimitiveValue!, CultureInfo.InvariantCulture);
        Assert.InRange(x, 5, 10);
    }

    [Fact]
    public void StringGuardBindsIdToOneValue_UncoveredRow_IsBoundedFailed_NotOpen()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(z: String): Integer {
  if (z == ""abc"") {
    return table (z) {
      (""xyz"") => 1
    };
  }
  return 0;
}
");
        // The guard `z == ""abc""` binds z's hybrid id to a single value, so the
        // gap (z is ""abc"", which the `""xyz""` row doesn't cover) is BOUNDED —
        // the Optimize finds max == min over the asserted guard. Failed, not
        // Refused/open.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    // ------------------------------------------------------------------
    // A Decimal-based column threshold that encodes as a non-IntExpr
    // int-sorted term (unary minus) must lift to Real cleanly, never throw an
    // InvalidCastException that surfaces as an EncoderError.
    // ------------------------------------------------------------------

    [Fact]
    public void DecimalColumn_NegativeLiteralThreshold_LiftsToReal_NoEncoderError()
    {
        var results = RunResults(@"
module Test.Tables

pure NegDec(x: Decimal): String {
  return table (x) {
    (-10) => ""neg""
    (_) => ""rest""
  };
}
");
        // The negative literal's int→real lift must not throw. Coverage is
        // total via the wildcard.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
        Assert.All(Reachability(results), r => Assert.Equal(VerificationState.Verified, r.State));
    }

    // ------------------------------------------------------------------
    // A table inside a transition arrow (guard/with-update) is
    // enumerated: the syntactic tier never runs table exhaustiveness there.
    // ------------------------------------------------------------------

    [Fact]
    public void GapAndDeadRowInTransitionGuard_AreCaught()
    {
        var results = RunResults(@"
module Test.Tables

union AccountStatus {
  Active
  Frozen
}

entity Account {
  Id: Integer
  Balance: Integer
  Status: AccountStatus

  transitions on Status {
    Deposit(amount: Integer) {
      Active => Active
        check (table (amount) {
          (< 100) => true
          (>= 150) => false
          (>= 200) => true
        }) rejects TooBig(""gap"")
    }
  }
}
");
        // The table over `amount` leaves [100,150) uncovered (gap) and row 3
        // (`>= 200`) is shadowed — both must surface from the transition root.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);

        Assert.Contains(Reachability(results),
            r => r.State == VerificationState.Failed
                && r.Reason == VerificationFailureReason.TableRowUnreachable);
    }

    [Fact]
    public void GapInTransitionWithUpdate_IsCaught()
    {
        var results = RunResults(@"
module Test.Tables

union AccountStatus {
  Active
  Frozen
}

entity Account {
  Id: Integer
  Balance: Integer
  Status: AccountStatus

  transitions on Status {
    Deposit(amount: Integer) {
      Active => Active
        with { Balance: table (amount) {
          (< 100) => 1
          (>= 150) => 2
        } }
    }
  }
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    // ------------------------------------------------------------------
    // A Boolean table in an ALIAS check gets coverage from this
    // tier (the syntactic tier never runs exhaustiveness on alias checks).
    // ------------------------------------------------------------------

    [Fact]
    public void BooleanAliasCheckTable_MissingCase_IsCoverageFailed()
    {
        var results = RunResults(@"
module Test.Tables

type Flag: Boolean check (table (value) {
    (true) => true
  }) rejects Bad(""gap"")
");
        // `false` is uncovered — a missing finite case.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    [Fact]
    public void BooleanAliasCheckTable_Complete_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

type Flag: Boolean check (table (value) {
    (true) => true
    (false) => false
  }) rejects Bad(""gap"")
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // A table whose columns are ALL unencodable (a union column)
    // emits ONE Refused coverage subject (honest "cannot certify"), not silence.
    // ------------------------------------------------------------------

    [Fact]
    public void UnencodableOnlyTable_EmitsSingleRefusedCoverage_NotSilence()
    {
        var results = RunResults(@"
module Test.Tables

union Status {
  Active
  Inactive
}

pure Route(s: Status): Integer {
  return table (s) {
    (Active) => 1
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, cov.Reason);
        // No reachability rows — the single Refusal is the honest signal.
        Assert.Empty(Reachability(results));
    }

    // ------------------------------------------------------------------
    // String-hybrid witness rendering must not crash when Z3
    // picks a model id beyond int32 (an unlisted string is unconstrained).
    // ------------------------------------------------------------------

    [Fact]
    public void RenderStringHybridValue_OutOfRangeInt_FallsBack_DoesNotThrow()
    {
        using var ctx = new Trulic.Verification.Smt.Ir.Context();
        var byId = new Dictionary<int, string> { [0] = "a" };
        // long.MaxValue is well beyond int.MaxValue — an `IntNum.Int` cast
        // would throw here.
        var rendered = DecisionTableGenerator.RenderStringHybridValue(byId, ctx.MkInt(long.MaxValue));
        Assert.Equal("<a string other than the listed literals>", rendered);
    }

    [Fact]
    public void RenderStringHybridValue_InRangeListedId_RendersQuotedLiteral()
    {
        using var ctx = new Trulic.Verification.Smt.Ir.Context();
        var byId = new Dictionary<int, string> { [0] = "a", [1] = "b" };
        Assert.Equal("\"b\"", DecisionTableGenerator.RenderStringHybridValue(byId, ctx.MkInt(1)));
    }

    // ------------------------------------------------------------------
    // A real `.Value` field must not be mistaken for the
    // refined-alias unwrap the rewriter inserts.
    // ------------------------------------------------------------------

    [Fact]
    public void RealValueField_IsNotPeeled_ColumnTypesAsTheField()
    {
        // Why the column is the helper's parameter: a fact holds no `let` and a
        // table's column is a lowercase name, so the fact passes the payload field
        // to `Grade(n: Integer)`, and the column is typed `Integer` by that
        // declaration. The table result therefore no longer depends on the payload
        // field's typing through the owner-keyed variant index (an untyped field
        // would fail the module at TRULIC2157 instead). That typing is pinned by
        // TransitionFactBindingTests and
        // TransitionHandlesExecutionTests.AFactsBinding_ReadsThePayload_InGuardWithAndCheck.
        // Mirrors the dogfooded `Recognized(Value: ConfigSeverity)`: a union
        // variant with a real `Value` field. `evt.Value` must resolve to the
        // field's type (Integer), so the table discharges — not be peeled to
        // the variant type (which would refuse). Re-expressed from a projection
        // handler's `let` (#744, D5): a fact holds no `let` and a table's
        // column is a lowercase name, so the fact passes `evt.Value` to a pure
        // helper whose parameter the table reads.
        var results = RunResults(@"
module Test.Tables

union SeverityParse {
  Recognized(Value: Integer)
  Unrecognized
}

pure Grade(n: Integer): Integer {
  return table (n) {
    (< 100) => 1
    (>= 150) => 2
  };
}

shape Dash {
  Score: Integer

  transitions {
    init { Score: 0 }

    SeverityParse {
      Recognized evt: _ => with { Score: Grade(evt.Value) }
    }
  }
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    // ------------------------------------------------------------------
    // Duplicate inputs (`table (x, x)`) share one const, so a row that
    // constrains the same input two incompatible ways is correctly unreachable.
    // ------------------------------------------------------------------

    [Fact]
    public void DuplicateInput_ContradictoryRow_IsUnreachable()
    {
        var results = RunResults(@"
module Test.Tables

pure Dup(x: Integer): String {
  return table (x, x) {
    (< 0, >= 0) => ""impossible""
    (_, _) => ""rest""
  };
}
");
        // Coverage is total via the wildcard row.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);

        // Row 1 constrains the SAME x to `< 0` and `>= 0` — unsatisfiable.
        var reach = Reachability(results);
        var dead = Assert.Single(reach, r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
        Assert.Contains("row 1", dead.Message);
    }

    [Fact]
    public void DuplicateInput_ConsistentRow_StaysReachable()
    {
        var results = RunResults(@"
module Test.Tables

pure Dup(x: Integer): String {
  return table (x, x) {
    (< 0, < 0) => ""neg""
    (_, _) => ""rest""
  };
}
");
        var reach = Reachability(results);
        Assert.DoesNotContain(reach, r => r.State == VerificationState.Failed);
    }

    [Fact]
    public void DuplicateColumnLabels_EachContributeADistinctWitnessField()
    {
        // `table (x, x)` parses; the two columns share the label `x`. The
        // uncovered set is a bounded box [100,200) × [100,200), so the gap is
        // Failed with a two-field witness — and neither field is dropped.
        var results = RunResults(@"
module Test.Tables

pure Dup(x: Integer): String {
  return table (x, x) {
    (< 100, _) => ""a""
    (>= 200, _) => ""b""
    (_, < 100) => ""c""
    (_, >= 200) => ""d""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);

        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        // Both columns present — the second is disambiguated, not clobbered.
        Assert.Equal(2, witness.Fields!.Count);
        Assert.True(witness.Fields.ContainsKey("x"));
        Assert.True(witness.Fields.ContainsKey("x#2"));
    }

    // ------------------------------------------------------------------
    // Review-7 — a `let` with an owned arithmetic initializer that SHADOWS an
    // outer binding takes the arithmetic result, not the outer refined type.
    // ------------------------------------------------------------------

    [Fact]
    public void ShadowingLet_UsesTheOwnedArithmeticResultInsteadOfTheOuterRefinedType()
    {
        // The outer `x` is PositiveInt (value > 0); the shadowing `let x` binds
        // an arithmetic expression whose owned result is Integer. The column must NOT be typed as
        // PositiveInt — otherwise `(< 0)` would be falsely flagged unreachable.
        var results = RunResults(@"
module Test.Tables

type PositiveInt: Integer check value > 0 rejects NonPositive(""np"")

pure Shadow(x: PositiveInt): String {
  let x = x + 1;
  return table (x) {
    (< 0) => ""neg""
    (>= 0) => ""rest""
  };
}
");
        // The column is Integer, so the two rows cover its whole domain.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
        Assert.Null(cov.Reason);

        // Crucially, no row is falsely reported unreachable.
        Assert.DoesNotContain(Reachability(results),
            r => r.Reason == VerificationFailureReason.TableRowUnreachable);
    }

    // ------------------------------------------------------------------
    // Finding D — a fact's event-payload field types (union variant fields
    // resolve), so the table it reaches discharges instead of refusing.
    // Re-expressed from a projection handler's `let` (#744, D5): the fact
    // passes the field to a pure helper, whose parameter the table reads.
    // ------------------------------------------------------------------

    [Fact]
    public void FactEventFieldColumn_TypesAndDischarges()
    {
        // Why the column is the helper's parameter: a fact holds no `let` and a
        // table's column is a lowercase name, so the fact passes the payload field
        // to `Grade(n: Integer)`, and the column is typed `Integer` by that
        // declaration. The table result therefore no longer depends on the payload
        // field's typing through the owner-keyed variant index (an untyped field
        // would fail the module at TRULIC2157 instead). That typing is pinned by
        // TransitionFactBindingTests and
        // TransitionHandlesExecutionTests.AFactsBinding_ReadsThePayload_InGuardWithAndCheck.
        var results = RunResults(@"
module Test.Tables

union Ev {
  Bumped(Amount: Integer)
}

pure Grade(n: Integer): Integer {
  return table (n) {
    (< 100) => 1
    (>= 150) => 2
  };
}

shape Dash {
  Score: Integer

  transitions {
    init { Score: 0 }

    Ev {
      Bumped evt: _ => with { Score: Grade(evt.Amount) }
    }
  }
}
");
        // `evt.Amount` is a union-variant field of type Integer, so the helper's
        // column types and the gap [100,150) is caught rather than refused.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    // ------------------------------------------------------------------
    // Finding E — a table inside an indexed with-assignment value is collected
    // (the traversal descends IndexedFieldAssignment).
    // ------------------------------------------------------------------

    [Fact]
    public void TableInsideIndexedWithAssignment_IsCollected()
    {
        var results = RunResults(@"
module Test.Tables

shape Bag {
  Items: List<Integer>
}

pure Put(b: Bag, i: Integer, x: Integer): Bag {
  return b with {
    Items[i]: table (x) {
      (< 100) => 1
      (>= 150) => 2
    },
  };
}
");
        // Without descending IndexedFieldAssignment the table would be invisible
        // and produce no VC; now its bounded gap is caught.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    // ------------------------------------------------------------------
    // Post-wildcard reachability must NOT be dropped on
    // roots the syntactic TRULIC2013 tier does not cover. An unencodable-column
    // table with an all-wildcard catch-all is trivially total (no coverage
    // Refusal), but a row AFTER the catch-all is dead under first-match — a
    // purely syntactic fact — and on an alias-check / transition root (where the
    // syntactic tier never runs) it must still be flagged.
    // ------------------------------------------------------------------

    [Fact]
    public void PostWildcardRow_UnencodableColumn_TransitionRoot_IsFlaggedUnreachable()
    {
        var results = RunResults(@"
module Test.Tables

union AccountStatus {
  Active
  Frozen
}

entity Account {
  Id: Integer
  Status: AccountStatus

  transitions on Status {
    Touch(s: AccountStatus) {
      Active => Active
        check (table (s) {
          (_) => true
          (Active) => false
        }) rejects Dead(""dead"")
    }
  }
}
");
        // The `s` column is a union (unencodable), so no SMT predicate can be
        // built — but the all-wildcard row 1 shadows row 2 syntactically, and the
        // transition root is NOT covered by the syntactic tier, so it must fire.
        Assert.Empty(Coverage(results));

        var dead = Assert.Single(Reachability(results));
        Assert.Equal(VerificationState.Failed, dead.State);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
        Assert.Contains("row 2", dead.Message);
        Assert.Contains("unreachable", dead.Message);
    }

    [Fact]
    public void PostWildcardRow_UnencodableColumn_FunctionRoot_NoDoubleReport()
    {
        // The SAME shape on a function body: the syntactic TRULIC2013 tier DOES
        // cover it, so this tier must stay silent — no coverage, no reachability
        // (no double-report of the dead post-wildcard row).
        var results = RunResults(@"
module Test.Tables

union Status {
  Active
  Inactive
}

pure Route(s: Status): Integer {
  return table (s) {
    (_) => 1
    (Active) => 2
  };
}
");
        Assert.Empty(Coverage(results));
        Assert.Empty(Reachability(results));
    }

    // ------------------------------------------------------------------
    // A lambda parameter that SHADOWS an outer binding
    // must un-type that name inside the lambda body, so a nested `table(param)`
    // does not reason over the outer (wrong) refined type.
    // ------------------------------------------------------------------

    [Fact]
    public void LambdaParamShadowingOuter_DoesNotReasonOverOuterRefinedType()
    {
        // Outer `x` is PositiveInt (value > 0); the lambda param `x` shadows it
        // and binds a list element. The nested `table (x)` must NOT be typed
        // PositiveInt — otherwise `(< 0)` is falsely flagged unreachable.
        var results = RunResults(@"
module Test.Tables

type PositiveInt: Integer check value > 0 rejects NonPositive(""np"")

pure Shadow(x: PositiveInt, xs: List<Integer>): List<String> {
  return xs.map(x => table (x) {
    (< 0) => ""neg""
    (_) => ""rest""
  });
}
");
        // The shadowed column is un-typed, and the wildcard makes coverage
        // trivially total — crucially, no row is falsely reported unreachable.
        Assert.DoesNotContain(Reachability(results),
            r => r.State == VerificationState.Failed);
    }

    [Fact]
    public void LambdaParamNotShadowing_OuterColumnStillTypesOverRefinedDomain()
    {
        // Contrast: the lambda param `y` does NOT shadow outer `x`, so the nested
        // `table (x)` over PositiveInt still reasons over value > 0 — `(< 1)` is
        // genuinely unreachable there and MUST be flagged.
        var results = RunResults(@"
module Test.Tables

type PositiveInt: Integer check value > 0 rejects NonPositive(""np"")

pure NoShadow(x: PositiveInt, xs: List<Integer>): List<String> {
  return xs.map(y => table (x) {
    (< 1) => ""neg""
    (_) => ""rest""
  });
}
");
        var dead = Assert.Single(Reachability(results), r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
    }

    // ------------------------------------------------------------------
    // A mixed Boolean+numeric table must be
    // certified when provably total (all-wildcard catch-all), and its finite
    // Boolean dimension enumerated so a real gap is Failed — never blanket
    // Refused.
    // ------------------------------------------------------------------

    [Fact]
    public void MixedBoolNumeric_WithWildcardCatchAll_IsVerified_NotRefused()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Integer, flag: Boolean): Integer {
  return table (x, flag) {
    (>= 100, true) => 1
    (_, _) => 0
  };
}
");
        // A mixed table with an all-wildcard catch-all is trivially total. A
        // mixed-Bool refuse guard firing BEFORE this check → false Refused.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void MixedBoolNumeric_Exhaustive_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Integer, flag: Boolean): Integer {
  return table (x, flag) {
    (>= 100, true) => 1
    (< 100, true) => 2
    (>= 100, false) => 3
    (< 100, false) => 4
  };
}
");
        // Every (x, flag) is covered: the Boolean is a finite 2-valued dimension
        // Z3 discharges directly (no manual enumeration, no ArithExpr cast).
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void MixedBoolNumeric_BoundedGap_IsFailed_WithBoolWitness()
    {
        var results = RunResults(@"
module Test.Tables

type Pct: Integer check value >= 0 rejects Lo(""lo"") check value <= 100 rejects Hi(""hi"")

pure Route(x: Pct, flag: Boolean): Integer {
  return table (x, flag) {
    (>= 50, true) => 1
    (< 50, true) => 2
    (>= 50, false) => 3
    (>= 80, false) => 4
  };
}
");
        // For flag = false the rows cover x >= 50 only, so [0,50) is uncovered —
        // a BOUNDED hole (Pct bounds it below at 0). The Boolean column is finite
        // so it does not open the tail probe; the gap stays Failed with a witness
        // naming flag = false.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        Assert.Equal("false", witness.Fields!["flag"].PrimitiveValue);
        var x = int.Parse(witness.Fields["x"].PrimitiveValue!, CultureInfo.InvariantCulture);
        Assert.InRange(x, 0, 49);
    }

    [Fact]
    public void MixedBoolNumeric_OpenGap_IsRefused()
    {
        // A mixed table whose uncovered region is unbounded in the numeric
        // dimension (no Pct bound, flag = false slice covered only for x >= 50)
        // is genuinely open → Refused, deferring to the wildcard-required warning.
        var results = RunResults(@"
module Test.Tables

pure Route(x: Rational, flag: Boolean): Rational {
  return table (x, flag) {
    (>= 50, true) => 1
    (< 50, true) => 2
    (>= 50, false) => 3
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, cov.Reason);
    }

    // ------------------------------------------------------------------
    // A table lowered in a transition TARGET payload
    // (`Active => Closed(table (amount) {…})`) is collected; the target is a
    // postfix expression the emitter renders, so a gap there must surface.
    // ------------------------------------------------------------------

    [Fact]
    public void GapInTransitionTargetPayload_IsCaught()
    {
        var results = RunResults(@"
module Test.Tables

union AccountStatus {
  Active
  Frozen
  Closed
}

entity Account {
  Id: Integer
  Balance: Integer
  Status: AccountStatus

  transitions on Status {
    Deposit(amount: Integer) {
      Active => Closed(table (amount) {
        (< 0) => 1
        (>= 10) => 2
      })
    }
  }
}
");
        // The table in the target payload leaves [0,10) uncovered — a bounded
        // gap that must surface as a VC, not silent-pass.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    [Fact]
    public void TotalTableInTransitionTargetPayload_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

union AccountStatus {
  Active
  Frozen
  Closed
}

entity Account {
  Id: Integer
  Balance: Integer
  Status: AccountStatus

  transitions on Status {
    Deposit(amount: Integer) {
      Active => Closed(table (amount) {
        (< 0) => 1
        (>= 0) => 2
      })
    }
  }
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // A match-arm payload binding types a nested table's
    // column, over the variant's PAYLOAD type (not a blanket Refuse).
    // ------------------------------------------------------------------

    [Fact]
    public void MatchArmPositionalPayload_TypesTableColumn_GapIsCaught()
    {
        var results = RunResults(@"
module Test.Tables

union Ev {
  Bumped(Amount: Integer)
  Reset
}

pure Handle(evt: Ev): Integer {
  return match evt {
    Bumped(amount) => table (amount) {
      (< 0) => 1
      (>= 10) => 2
    }
    Reset => 0
  };
}
");
        // `amount` is Bumped's positional field 0 (Integer), so the table
        // discharges over Integer and its [0,10) gap is Failed — not a Refuse.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    [Fact]
    public void MatchArmNamedPayload_TypesTableColumn_GapIsCaught()
    {
        var results = RunResults(@"
module Test.Tables

union Ev {
  Bumped(Amount: Integer)
  Reset
}

pure Handle(evt: Ev): Integer {
  return match evt {
    Bumped { Amount: a } => table (a) {
      (< 0) => 1
      (>= 10) => 2
    }
    Reset => 0
  };
}
");
        // Named destructuring binds `a` to the Amount field (Integer) by name.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    [Fact]
    public void MatchArmPayloadShadowingOuter_DoesNotReasonOverOuterRefinedType()
    {
        // The outer `amount` is PositiveInt (value > 0); the arm rebinds `amount`
        // to Bumped's Integer payload. The nested `table (amount)` must reason
        // over Integer — where `(< 0)` is reachable — not over PositiveInt, which
        // would falsely flag `(< 0)` unreachable.
        var results = RunResults(@"
module Test.Tables

type PositiveInt: Integer check value > 0 rejects NonPositive(""np"")

union Ev {
  Bumped(Amount: Integer)
  Reset
}

pure Handle(evt: Ev, amount: PositiveInt): Integer {
  return match evt {
    Bumped(amount) => table (amount) {
      (< 0) => 1
      (_) => 2
    }
    Reset => amount
  };
}
");
        // Coverage total via the wildcard; crucially no row is falsely unreachable.
        Assert.DoesNotContain(Reachability(results),
            r => r.State == VerificationState.Failed);
    }

    // ------------------------------------------------------------------
    // The coverage-emit gate classifies "purely Boolean"
    // from the PLANNED COLUMN KINDS, not pattern shape. A mixed table whose
    // numeric column is only `_`-matched still gets a coverage subject on a
    // syntactic-tier (function-body) root, so its Boolean/numeric gap can't
    // silent-pass.
    // ------------------------------------------------------------------

    [Fact]
    public void MixedTable_NumericOnlyWildcardMatched_Exhaustive_OnFunctionRoot_CoverageVerified()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Integer, flag: Boolean): Integer {
  return table (x, flag) {
    (_, true) => 1
    (_, false) => 0
  };
}
");
        // No numeric literal/comparison pattern, but `x` is an encodable non-Bool
        // column — so a coverage subject IS emitted (not suppressed as
        // "boolean-only"), and the table is total over flag → Verified.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void MixedTable_NumericOnlyWildcardMatched_Gap_OnFunctionRoot_CoverageFailed_WithBoolWitness()
    {
        // A bounded numeric type (Pct) so the missing `flag = false` slice is a
        // BOUNDED hole (0..100) → Failed with a witness naming flag = false —
        // not silently skipped. (With an unbounded Integer column the same shape
        // is a genuinely open domain → Refused; see the report note.)
        var results = RunResults(@"
module Test.Tables

type Pct: Integer check value >= 0 rejects Lo(""lo"") check value <= 100 rejects Hi(""hi"")

pure Route(x: Pct, flag: Boolean): Integer {
  return table (x, flag) {
    (_, true) => 1
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        Assert.Equal("false", witness.Fields!["flag"].PrimitiveValue);
    }

    [Fact]
    public void BooleanOnlyTable_OnFunctionRoot_StillEmitsNoCoverageSubject()
    {
        // Control: a purely-Boolean table on a syntactic-tier root is still owned
        // by the syntactic exhaustiveness tier — no coverage subject here, so no
        // double-report (unchanged by the column-kind reclassification).
        var subjects = Subjects(@"
module Test.Tables

pure Flag(a: Boolean, b: Boolean): Integer {
  return table (a, b) {
    (true, true) => 1
    (_, _) => 0
  };
}
");
        Assert.DoesNotContain(subjects, s => s.Claim == ModuleVcClaim.DecisionTableCoverage);
    }

    // ------------------------------------------------------------------
    // A same-named variant in an UNRELATED, non-imported
    // module must not poison this module's variant payload type: the match-arm
    // table still types its column and catches its gap (not a false Refuse).
    // ------------------------------------------------------------------

    [Fact]
    public void MatchArmPayload_UnrelatedModuleSameVariant_StillTypes_GapCaught()
    {
        var results = RunResultsMulti(
            @"module Test.A

union Ev {
  Bumped(Amount: Integer)
  Reset
}

pure Handle(evt: Ev): Integer {
  return match evt {
    Bumped(amount) => table (amount) {
      (< 0) => 1
      (>= 10) => 2
    }
    Reset => 0
  };
}",
            // Test.B is NOT imported by Test.A; its differing `Bumped(String)`
            // must stay invisible so A's positional `amount` still types Integer.
            @"module Test.B

union Ev2 {
  Bumped(Label: String)
  Idle
}");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    // ------------------------------------------------------------------
    // An unrelated non-imported module's SHAPE named
    // like a visible variant must not occupy the (variant, field) key (pass-1
    // shape indexing is scoped to the import closure). A named-payload match arm
    // over the variant field still types over the VARIANT's sort.
    // ------------------------------------------------------------------

    [Fact]
    public void MatchArmNamedPayload_UnrelatedShapeSameName_TypesVariantField_GapCaught()
    {
        var results = RunResultsMulti(
            @"module Test.A

union Ev {
  Bumped(Amount: Integer)
  Reset
}

pure Handle(evt: Ev): Integer {
  return match evt {
    Bumped { Amount: a } => table (a) {
      (< 0) => 1
      (>= 10) => 2
    }
    Reset => 0
  };
}",
            // Test.B (NOT imported) defines a SHAPE Bumped whose Amount is String.
            // Pre-fix, pass-1 indexed it whole-run and occupied (Bumped, Amount)
            // → `a` typed String → the numeric table Refused. Now `a` types over
            // A's variant field (Integer) and the [0,10) gap is Failed.
            @"module Test.B

shape Bumped {
  Amount: String
}");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    // ------------------------------------------------------------------
    // A String column's EQUALITY/membership alias check is
    // encoded (against the literal-id hybrid), so a singleton alias is total and
    // a row outside it is dead; an unmodellable string refinement Refuses.
    // ------------------------------------------------------------------

    [Fact]
    public void StringEqualityRefinement_SingletonAlias_IsVerified_NotRefusedOpen()
    {
        var results = RunResults(@"
module Test.Tables

type Zone: String check value == ""local"" rejects Bad(""not local"")

pure Route(z: Zone): Integer {
  return table (z) {
    (""local"") => 1
  };
}
");
        // `Zone` is the singleton {"local"}, so the one row is total over the
        // refined domain → Verified.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void StringEqualityRefinement_RowOutsideDomain_IsFlaggedUnreachable()
    {
        var results = RunResults(@"
module Test.Tables

type Zone: String check value == ""local"" rejects Bad(""nl"")

pure Route(z: Zone): Integer {
  return table (z) {
    (""remote"") => 1
    (_) => 2
  };
}
");
        // The wildcard makes coverage total; the `("remote")` row can never match
        // a Zone (which is always "local") → dead.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);

        var dead = Assert.Single(Reachability(results), r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
        Assert.Contains("row 1", dead.Message);
    }

    [Fact]
    public void StringUnmodellableRefinement_Refuses_NotSilentDischarge()
    {
        var results = RunResults(@"
module Test.Tables

type Ordered: String check value > ""m"" rejects Bad(""hi"")

pure Route(z: Ordered): Integer {
  return table (z) {
    (""a"") => 1
  };
}
");
        // Ordering on the abstract string can't be modelled by the id hybrid — so
        // the table Refuses (honest four-state), never silently discharged while
        // ignoring the refinement.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, cov.Reason);
    }

    // ------------------------------------------------------------------
    // A table under an if-branch guard discharges over its
    // REACHABLE path (the branch condition, negated on else), so an exhaustive-
    // on-the-branch table isn't a false gap. An unencodable guard over a column
    // Refuses; an unrelated guard is skipped.
    // ------------------------------------------------------------------

    [Fact]
    public void TableUnderIfGuard_ExhaustiveOnBranch_IsVerified_NotFalseGap()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Integer): Integer {
  if (x < 0) {
    return table (x) {
      (< 0) => 1
    };
  } else {
    return table (x) {
      (>= 0) => 2
    };
  }
}
");
        // Each table is total on its reachable path (x < 0 / x >= 0). Without the
        // guard each is a false open gap; with it both Verify.
        var coverage = Coverage(results);
        Assert.Equal(2, coverage.Count);
        Assert.All(coverage, c => Assert.Equal(VerificationState.Verified, c.State));
    }

    [Fact]
    public void TableAfterAnEarlyExit_ReadsTheNegatedGuard_AsAnElseWould()
    {
        // The guard clause narrows the table to `x >= 10`, as an explicit
        // `else` does (#751). Read without it, the table had a false gap at
        // 5..9 and its dead first row read as reachable.
        var results = RunResults(@"
module Test.Tables

pure Route(x: Integer): Integer {
  if (x < 10) {
    return 1;
  }
  return table (x) {
    (< 5) => 3
    (>= 10) => 2
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
        var reach = Reachability(results);
        Assert.Equal(2, reach.Count);
        var dead = Assert.Single(reach, r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
        Assert.Contains("row 1", dead.Message, System.StringComparison.Ordinal);
        Assert.Single(reach, r => r.State == VerificationState.Verified);
    }

    [Fact]
    public void TableUnderUnencodableGuard_Refuses_NotFalseFailed()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Integer): Integer {
  if (Check(x)) {
    return table (x) {
      (< 0) => 1
    };
  }
  return 0;
}
");
        // The guard `Check(x)` references the column but can't be encoded — so the
        // VC Refuses rather than risk a false Failed while ignoring the guard.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, cov.Reason);
    }

    // ------------------------------------------------------------------
    // A match-arm PATTERN (and the first-match exclusion
    // of earlier arms) narrows a `table (v)` over the match subject `v`, so a
    // table exhaustive on the reachable arm isn't a false gap.
    // ------------------------------------------------------------------

    [Fact]
    public void MatchArmPattern_NarrowsSubjectTable_ExhaustiveOnArm_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

type Pct: Integer check value >= 0 rejects Lo(""lo"") check value <= 100 rejects Hi(""hi"")

pure Route(x: Pct): Integer {
  return match x {
    < 50 => table (x) {
      (< 50) => 1
    }
    _ => 0
  };
}
");
        // The `< 50` arm runs only for x < 50, so `(< 50)` is exhaustive on that
        // path — Verified, not a false gap for x in [50,100].
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void MatchPriorArmExclusion_NarrowsLaterArmTable_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

type Pct: Integer check value >= 0 rejects Lo(""lo"") check value <= 100 rejects Hi(""hi"")

pure Route(x: Pct): Integer {
  return match x {
    < 50 => 0
    _ => table (x) {
      (>= 50) => 1
    }
  };
}
");
        // Under first-match the `_` arm runs only for x >= 50 (the earlier
        // unguarded `< 50` is excluded), so `(>= 50)` is total there — Verified,
        // not a false gap for x in [0,50).
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void MatchArmPattern_TableOverUnrelatedVariable_IsUnaffected()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Rational, y: Rational): Rational {
  return match x {
    < 50 => table (y) {
      (< 50) => 1
    }
    _ => 0
  };
}
");
        // The table is over `y`, not the subject `x`, so the `< 50` arm pattern
        // doesn't constrain it (same-variable only): no spurious narrowing and no
        // refuse — `y >= 50` is genuinely open, as with no match at all.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, cov.Reason);
    }

    [Fact]
    public void MatchArmPattern_Unencodable_RefusesSubjectTable_NotFalseFailed()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Integer, y: Integer): Integer {
  return match x {
    < y => table (x) {
      (< 0) => 1
    }
    _ => 0
  };
}
");
        // The arm pattern `< y` compares the subject to a non-constant, which
        // can't be encoded as a predicate on the column — so the subject table
        // Refuses rather than narrow unsoundly (never a false Failed).
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, cov.Reason);
    }

    /// <summary>
    /// A lowercase name at the top of an arm binds the whole value (#1241,
    /// D16; before, #674 refused it as no variant), so it is a catch-all and
    /// the `_` arm after it is unreachable (TRULIC2049). Its table must still
    /// never report Verified over the empty domain the binder leaves it.
    /// </summary>
    [Fact]
    public void MatchArm_BareName_OverATableColumn_BindsAndClosesTheMatch()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(BareNameOverAColumn)]).Diagnostics;
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        var unreachable = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UnreachableMatchArm);
        Assert.Equal((9, 5), (unreachable.Location.Line, unreachable.Location.Column));
    }

    /// <summary>The generator half of the case above: the table the binder
    /// leaves no value is Refused, never Verified.</summary>
    [Fact]
    public void MatchArm_BareName_OverATableColumn_NeverNarrows()
    {
        var cov = Assert.Single(Coverage(RunResults(BareNameOverAColumn)));
        Assert.Equal(VerificationState.Refused, cov.State);
    }

    /// <summary>
    /// The same over a <c>let</c> bound from a rejecting call
    /// (<c>probes/1109-a-bare-name-over-a-let-from-a-rejecting-call</c>): the
    /// typing pass types the <c>let</c>, and the lowercase name binds it whole
    /// (#1241, D16), so the `_` arm is unreachable. The table claim stays
    /// Refused, never Verified.
    /// </summary>
    [Fact]
    public void MatchArm_BareName_OverALetFromARejectingCall_BindsAndClosesTheMatch_AndNeverNarrows()
    {
        const string Source = @"
module Test.Tables

error MathError {
  DivideByZero
}

pure Predecessor(n: Integer): Integer
  rejects MathError
  check n > 0 rejects MathError.DivideByZero
  verify ""p"" {
    (2) == 1
    (0) rejects DivideByZero
  }
{
  return n - 1;
}

pure Route(n: Integer): Integer
  rejects MathError
  verify ""rows"" {
    (2) == 1
    (100) == 2
    (0) rejects DivideByZero
  }
{
  let x = Predecessor(n);
  return match x {
    m => 0
    _ => table (x) {
      (< 50) => 1
      (>= 50) => 2
    }
  };
}
";
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(Source)]).Diagnostics;
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var unreachable = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UnreachableMatchArm);
        Assert.Equal((30, 5), (unreachable.Location.Line, unreachable.Location.Column));

        var cov = Assert.Single(Coverage(RunResults(Source)));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    private const string BareNameOverAColumn = @"
module Test.Tables

type Pct: Integer check value >= 0 rejects Lo(""lo"") check value <= 100 rejects Hi(""hi"")

pure Route(x: Pct): Integer {
  return match x {
    m => 0
    _ => table (x) {
      (< 50) => 1
    }
  };
}
";

    [Fact]
    public void NestedIfAndMatchPatterns_StackPredicates_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

type Pct: Integer check value >= 0 rejects Lo(""lo"") check value <= 100 rejects Hi(""hi"")

pure Route(x: Pct): Integer {
  if (x < 50) {
    return match x {
      < 30 => table (x) {
        (< 30) => 1
      }
      _ => 0
    };
  }
  return 0;
}
");
        // The if-condition (x < 50) and the arm pattern (x < 30) stack onto the
        // inner table → exhaustive over x < 30 → Verified.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // A GUARDED prior arm still excludes the slice where
    // its pattern AND its `when` guard held, so a later arm's table must carry
    // the composite exclusion `¬(pattern ∧ guard)` (weaker than the unguarded
    // `¬pattern`). Same-variable + encode-or-refuse.
    // ------------------------------------------------------------------

    [Fact]
    public void MatchGuardedPriorArm_CompositeExclusion_NarrowsLaterTable_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

type Pct: Integer check value >= 0 rejects Lo(""lo"") check value <= 100 rejects Hi(""hi"")

pure Route(x: Pct, flag: Boolean): Integer {
  return match x {
    < 50 when flag => 0
    _ => table (x, flag) {
      (< 50, false) => 1
      (>= 50, _) => 2
    }
  };
}
");
        // The `_` arm runs for everything except `x < 50 ∧ flag`. Over that
        // reachable domain the table is total: `x >= 50` (row 2) and
        // `x < 50 ∧ ¬flag` (row 1). Pre-fix the guarded prior arm was dropped, so
        // the VC checked the impossible `x < 50 ∧ flag` slice → false gap.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void MatchGuardedPriorArm_GuardOverNonTableColumn_DoesNotOverExclude_IsGap()
    {
        var results = RunResults(@"
module Test.Tables

type Pct: Integer check value >= 0 rejects Lo(""lo"") check value <= 100 rejects Hi(""hi"")

pure Route(x: Pct, flag: Boolean): Integer {
  return match x {
    < 50 when flag => 0
    _ => table (x) {
      (>= 50) => 1
    }
  };
}
");
        // The later table is over `x` only — the prior guard `flag` isn't a table
        // column, so the composite `¬(x<50 ∧ flag)` can't be expressed here and is
        // DROPPED (never weakened to the over-excluding `¬(x<50)`). The `_` arm
        // still reaches `x<50 ∧ ¬flag`, which `(>= 50)` misses → a genuine gap.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    [Fact]
    public void MatchGuardedPriorArm_UnencodableGuard_RefusesLaterTable_NotFalseResult()
    {
        var results = RunResults(@"
module Test.Tables

type Pct: Integer check value >= 0 rejects Lo(""lo"") check value <= 100 rejects Hi(""hi"")

pure Route(x: Pct): Integer {
  return match x {
    < 50 when Check(x) => 0
    _ => table (x) {
      (< 50) => 1
      (>= 50) => 2
    }
  };
}
");
        // Universal coverage over the wider domain remains valid without a SAT witness.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // The ENCODABLE-column reachability path needs the
    // same post-wildcard floor as the unencodable path: a row after an
    // all-wildcard catch-all is dead by first-match SYNTACTICALLY, so when its
    // SMT reachability would Refuse (an unmodellable column refinement) the dead
    // row must still be flagged on a root the syntactic tier doesn't own.
    // ------------------------------------------------------------------

    [Fact]
    public void PostWildcardRow_UnmodellableRefinement_TransitionRoot_IsFlaggedUnreachable()
    {
        var results = RunResults(@"
module Test.Tables

type Zone: String check value.startsWith(""x"") rejects BadZone(""bad"")

union St {
  A
  B
}

entity E {
  Id: Integer
  Status: St

  transitions on Status {
    Go(s: Zone) {
      A => A
        check (table (s) {
          (_) => true
          (""x"") => false
        }) rejects Dead(""dead"")
    }
  }
}
");
        // `s` is a String column (ENCODABLE), but its `value.startsWith("x")`
        // refinement is unmodellable, so SMT reachability of row 2 Refuses. Row 2
        // is post-wildcard dead by first-match though, and a transition root isn't
        // covered by the syntactic tier — so the SMT-free floor must flag it.
        var dead = Assert.Single(Reachability(results),
            r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
        Assert.Contains("row 2", dead.Message);
        Assert.Contains("unreachable", dead.Message);
    }

    /// <summary>
    /// On a transition root the boundary is the coverage owner's closing row
    /// (<c>MatchArmSubsumption.ClosingRowIndex</c>), not only an all-wildcard
    /// row: a `(_)` after a total scalar row, after both Booleans, or after
    /// every case of an Option is reported unreachable without the solver,
    /// as TRULIC2013 reports it on a function root.
    /// </summary>
    [Theory]
    [InlineData("String", "(String { Length: n }) => n > 0", 2)]
    [InlineData("Boolean", "(true) => true\n          (false) => false", 3)]
    [InlineData("Option<Boolean>", "(Some(true)) => true\n          (Some(false)) => true\n          (None) => false", 4)]
    public void RowAfterTheClosingRow_TransitionRoot_IsFlaggedUnreachable(string column, string closing, int deadRow)
    {
        var results = RunResults($@"
module Test.Tables

union St {{
  A
  B
}}

entity E {{
  Id: Integer
  Status: St

  transitions on Status {{
    Go(s: {column}) {{
      A => A
        check (table (s) {{
          {closing}
          (_) => true
        }}) rejects Dead(""dead"")
    }}
  }}
}}
");
        var dead = Assert.Single(Reachability(results), r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
        Assert.Contains($"row {deadRow}", dead.Message);
        Assert.Contains("the rows before it already match every input", dead.Message);
    }

    [Fact]
    public void PostWildcardRow_UnmodellableRefinement_FunctionRoot_NoDoubleReport()
    {
        // The SAME shape on a function body: the syntactic TRULIC2013 tier owns
        // the dead-after-catch-all fact, so this generator must NOT also emit a
        // Failed reachability for the post-wildcard row (row 2 stays SMT-only,
        // Refusing under the unmodellable refinement — never a Failed here).
        var results = RunResults(@"
module Test.Tables

type Zone: String check value.startsWith(""x"") rejects BadZone(""bad"")

pure Route(s: Zone): Boolean {
  return table (s) {
    (_) => true
    (""x"") => false
  };
}
");
        Assert.DoesNotContain(Reachability(results),
            r => r.State == VerificationState.Failed);
    }

    // ------------------------------------------------------------------
    // The module-VC rewriter runs WITH the full module
    // set so an imported union's variant pattern is owner-qualified; without it
    // an imported `Bumped` stays bare, hits the poisoned bare-name payload index,
    // and a nested `table(payload)` Refuses instead of typing the variant field.
    // ------------------------------------------------------------------

    [Fact]
    public void ImportedUnionVariantPayload_OwnerQualified_NestedTableTypesVariantField()
    {
        var results = RunResultsMulti(
            @"module Test.A

import Test.B

union Ev {
  Bumped(Amount: Integer)
  Reset
}

pure Handle(evt: Ev): Integer {
  return match evt {
    Bumped { Amount: a } => table (a) {
      (< 0) => 1
      (>= 10) => 2
    }
    Reset => 0
  };
}",
            // Test.B (imported → visible) declares its OWN union whose `Bumped`
            // variant carries a String payload, poisoning the bare (Bumped,Amount)
            // key. Rewriting Test.A with the module set qualifies its `Bumped`
            // pattern to `Ev.Variants.Bumped`, so the owner-keyed lookup types `a`
            // from Ev's Integer field — the [0,10) gap is Failed; a bare lookup
            // would hit the poison, drop the binding, and Refuse the table.
            @"module Test.B

union Other {
  Bumped(Amount: String)
  Reset
}");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    // ------------------------------------------------------------------
    // A table nested in an outer table's row RESULT runs
    // only when that row matches under first-match, so it's narrowed by the
    // outer row's pattern predicate and the negation of earlier rows' patterns
    // (the table-row analog of match-arm pattern + prior-arm exclusions).
    // ------------------------------------------------------------------

    [Fact]
    public void NestedTableInOuterRowResult_NarrowedByOuterRowPattern_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

type Pct: Integer check value >= 0 rejects Lo(""lo"") check value <= 100 rejects Hi(""hi"")

pure Route(x: Pct): Integer {
  return table (x) {
    (< 50) => table (x) {
      (< 50) => 1
    }
    (_) => 0
  };
}
");
        // The inner table runs only for x < 50 (the outer `(< 50)` row), so its
        // `(< 50)` is exhaustive on that path — Verified. Pre-fix the outer row
        // pattern wasn't carried → inner saw x in [50,100] → false gap.
        Assert.Equal(2, Coverage(results).Count);
        Assert.All(Coverage(results), c => Assert.Equal(VerificationState.Verified, c.State));
    }

    [Fact]
    public void NestedTableInLaterRow_NarrowedByPriorRowExclusion_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

type Pct: Integer check value >= 0 rejects Lo(""lo"") check value <= 100 rejects Hi(""hi"")

pure Route(x: Pct): Integer {
  return table (x) {
    (< 50) => 0
    (_) => table (x) {
      (>= 50) => 1
    }
  };
}
");
        // Under first-match the `_` row runs only for x >= 50 (the earlier
        // `(< 50)` row is excluded), so the inner `(>= 50)` is total — Verified.
        // Pre-fix the prior-row exclusion wasn't carried → inner saw [0,100) → gap.
        Assert.Equal(2, Coverage(results).Count);
        Assert.All(Coverage(results), c => Assert.Equal(VerificationState.Verified, c.State));
    }

    [Fact]
    public void NestedTableOverUnrelatedColumn_Unaffected()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Rational, y: Rational): Rational {
  return table (x) {
    (< 50) => table (y) {
      (< 50) => 1
    }
    (_) => 0
  };
}
");
        // The inner table is over `y`, not the outer column `x`, so the outer row
        // pattern doesn't narrow it (same-variable only): `y >= 50` is genuinely
        // open — Refused, exactly as with no enclosing table.
        var inner = Assert.Single(Coverage(results), c => c.State != VerificationState.Verified);
        Assert.Equal(VerificationState.Refused, inner.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, inner.Reason);
    }

    [Fact]
    public void NestedTableInOuterRow_UnencodableOuterPattern_Refuses_NotFalseFailed()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Integer, z: Integer): Integer {
  return table (x) {
    (< z) => table (x) {
      (< 0) => 1
    }
    (_) => 0
  };
}
");
        // The outer row pattern `< z` compares the column to a non-constant, which
        // can't be encoded as a predicate — so the inner table Refuses rather than
        // narrow unsoundly (never a false Failed).
        var inner = Assert.Single(Coverage(results), c => c.State != VerificationState.Verified);
        Assert.Equal(VerificationState.Refused, inner.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, inner.Reason);
    }

    [Fact]
    public void NestedComposition_TableRowInsideIfBranch_StacksPredicates_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

type Pct: Integer check value >= 0 rejects Lo(""lo"") check value <= 100 rejects Hi(""hi"")

pure Route(x: Pct): Integer {
  if (x < 40) {
    return table (x) {
      (< 50) => table (x) {
        (< 40) => 1
      }
      (_) => 0
    };
  }
  return 0;
}
");
        // if-guard (x < 40) → outer table row (x < 50) → innermost table: the
        // predicates compose through both nesting contexts, so `(< 40)` is total
        // over x < 40 — Verified. Confirms if-branch and table-row narrowing stack
        // through a nested table. Two coverage VCs (outer trivially total via
        // `(_)`, innermost via the stacked predicates), both Verified.
        Assert.Equal(2, Coverage(results).Count);
        Assert.All(Coverage(results), c => Assert.Equal(VerificationState.Verified, c.State));
    }

    // ------------------------------------------------------------------
    // A guard comparing two DISTINCT String columns can't
    // be soundly encoded (per-column literal-id interners are not a shared
    // universe), so it must Refuse rather than assert id equality over unrelated
    // ids and false-Verify a dead row.
    // ------------------------------------------------------------------

    [Fact]
    public void CrossColumnStringGuard_UnsoundIdEquality_Refuses_NotFalseVerifiedDeadRow()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(a: String, b: String): Integer {
  if (a == b) {
    return table (a, b) {
      (""red"", ""blue"") => 1
      (_, _) => 0
    };
  }
  return 0;
}
");
        // Under `a == b` the row (""red"",""blue"") is unreachable for every real
        // input, but per-column id interning would make col_a == col_b satisfiable
        // (both literals are id 0 in their own interner) → a false-Verified dead
        // row. The guard now Refuses, so reachability is honestly Refused.
        Assert.NotEmpty(Reachability(results));
        Assert.All(Reachability(results), r => Assert.Equal(VerificationState.Refused, r.State));
        Assert.All(Reachability(results), r => Assert.Equal(VerificationFailureReason.RefusedOperator, r.Reason));
        Assert.DoesNotContain(Reachability(results), r => r.State == VerificationState.Verified);
    }

    [Fact]
    public void CrossColumnNumericGuard_Unaffected_StillEncodes_NotRefused()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(a: Integer, b: Integer): Integer {
  if (a == b) {
    return table (a, b) {
      (< 0, < 0) => 1
      (_, _) => 0
    };
  }
  return 0;
}
");
        // Control: comparing two NUMERIC columns is sound (one shared Int domain,
        // no per-column interner), so the String-only refusal doesn't touch it —
        // the guard encodes and the table is not Refused (the `(_,_)` catch-all
        // makes coverage trivially total, and both rows stay reachable under a==b).
        Assert.DoesNotContain(Reachability(results), r => r.State == VerificationState.Refused);
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // A guard that touches a String column in a form the
    // id-hybrid can't model (a format projection, ordering) must Refuse, like a
    // string refinement — not encode a meaningless projection and false-Verify a
    // dead row. Equality/inequality against a string LITERAL is modellable, and
    // so is `.Length` against an integer literal (LengthGuard_* below); every
    // other projection is not.
    // ------------------------------------------------------------------

    [Fact]
    public void StringColumnGuard_UnmodellableProjection_Refuses_NotFalseVerifiedDeadRow()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(z: String): Integer {
  if (!z.startsWith(""a"")) {
    return table (z) {
      (""abc"") => 1
      (_) => 0
    };
  }
  return 0;
}
");
        // `z.startsWith(...)` on a String column is unmodellable by the literal-id
        // hybrid, so the guard Refuses rather than encode the projection as an
        // uninterpreted term over the id and false-Verify the (""abc"") row (which
        // starts with ""a"", so it is unreachable under the guard) as reachable.
        Assert.NotEmpty(Reachability(results));
        Assert.All(Reachability(results), r => Assert.Equal(VerificationState.Refused, r.State));
        Assert.All(Reachability(results), r => Assert.Equal(VerificationFailureReason.RefusedOperator, r.Reason));
    }

    [Fact]
    public void StringColumnGuard_LiteralEquality_StillEncodes_NotRefused()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(z: String): Integer {
  if (z == ""abc"") {
    return table (z) {
      (""abc"") => 1
      (_) => 0
    };
  }
  return 0;
}
");
        // Control: `z == ""abc""` is the ONE modellable String-column guard form —
        // the literal interns into z's own space — so it encodes and works; the
        // (""abc"") row is reachable under it, not Refused.
        Assert.DoesNotContain(Reachability(results), r => r.State == VerificationState.Refused);
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // A fact's event binding (a projection handler's before #744 D5) is typed
    // owner-qualified (`Union.Variants.Variant`), so `evt.Amount` resolves via
    // the owner-keyed variant index and a same-named variant in another visible
    // union doesn't poison the payload into an untyped Refusal.
    // ------------------------------------------------------------------

    [Fact]
    public void FactEventBinding_CollidingVariant_TypesViaOwner_Discharges()
    {
        // Why the column is the helper's parameter: a fact holds no `let` and a
        // table's column is a lowercase name, so the fact passes the payload field
        // to `Grade(n: Integer)`, and the column is typed `Integer` by that
        // declaration. The table result therefore no longer depends on the payload
        // field's typing through the owner-keyed variant index (an untyped field
        // would fail the module at TRULIC2157 instead). That typing is pinned by
        // TransitionFactBindingTests and
        // TransitionHandlesExecutionTests.AFactsBinding_ReadsThePayload_InGuardWithAndCheck.
        var results = RunResults(@"
module Test.Tables

union Ev {
  Bumped(Amount: Integer)
}

union Other {
  Bumped(Amount: String)
}

pure Grade(n: Integer): Integer {
  return table (n) {
    (< 0) => 1
    (>= 0) => 2
  };
}

shape Dash {
  Score: Integer

  transitions {
    init { Score: 0 }

    Ev {
      Bumped evt: _ => with { Score: Grade(evt.Amount) }
    }
  }
}
");
        // `Other.Bumped(Amount: String)` poisons the bare (Bumped, Amount) key, but
        // the fact's binding carries its event union `Ev`, so `evt.Amount` types
        // Integer via the owner-keyed index, the helper takes it, and the
        // partition is Verified. Re-expressed from a projection handler's `let`
        // (#744, D5): a fact passes the field to a pure helper.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // A POSITIONAL match arm (`Bumped(amount)`, which the
    // rewriter leaves unqualified) recovers its owner from the match subject's
    // scope type, so a colliding bare variant name doesn't un-type the payload.
    // The residual is only NON-identifier subjects (still need inference).
    // ------------------------------------------------------------------

    [Fact]
    public void PositionalArm_OwnerFromIdentifierSubject_CollidingVariant_TypesAndDischarges()
    {
        var results = RunResultsMulti(
            @"module Test.A

import Test.B

union Ev {
  Bumped(Amount: Integer)
  Reset
}

pure Handle(evt: Ev): Integer {
  return match evt {
    Bumped(amount) => table (amount) {
      (< 0) => 1
      (>= 0) => 2
    }
    Reset => 0
  };
}",
            // Test.B (imported → visible) defines a colliding `Bumped(Amount: String)`
            // poisoning the bare (Bumped, 0) positional key. The positional arm
            // recovers `Ev` from the bare-identifier subject `evt`, so `amount`
            // types Integer and the partition Verifies.
            @"module Test.B

union Other {
  Bumped(Amount: String)
  Reset
}");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void PositionalArm_OwnerFromCallSubject_CollidingVariant_TypesAndDischarges()
    {
        var results = RunResultsMulti(
            @"module Test.A

import Test.B

union Ev {
  Bumped(Amount: Integer)
  Reset
}

pure Id(e: Ev): Ev {
  return e;
}

pure Handle(evt: Ev): Integer {
  return match Id(evt) {
    Bumped(amount) => table (amount) {
      (< 0) => 1
      (>= 0) => 2
    }
    Reset => 0
  };
}",
            @"module Test.B

union Other {
  Bumped(Amount: String)
  Reset
}");
        // The subject `Id(evt)` is a call, not a bare identifier, but its type still
        // resolves — so the positional arm recovers `Ev` from the qualified pattern
        // and `amount` types Integer, exactly as the bare-identifier sibling above.
        // The partition then covers the integers and the table discharges. This
        // Refused before the owner was recoverable; that residual is gone for this
        // shape (#586). The one that remains is the NESTED inner pattern
        // (`Wrap(Bumped(amount))`), whose inner owner is still not recovered.
        //
        // Refused here was a capability gap, not a safety property, so lifting it is
        // sound — and the tier is genuinely partitioning rather than rubber-stamping
        // a typed value: narrow the rows to `(< 0)` / `(> 0)` and the same module
        // reports Failed/TableCoverageGap on the hole at 0, which
        // `PositionalArm_OwnerFromCallSubject_WithACoverageHole_Fails` pins.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    /// <summary>
    /// The discriminating half of the test above. Recovering the owner types
    /// <c>amount</c>, and a typed value is only worth having if the tier still
    /// finds a real hole in it — otherwise "Verified" would just mean "typed".
    /// Same module, rows narrowed to leave 0 uncovered.
    /// </summary>
    [Fact]
    public void PositionalArm_OwnerFromCallSubject_WithACoverageHole_Fails()
    {
        var results = RunResultsMulti(
            @"module Test.A

import Test.B

union Ev {
  Bumped(Amount: Integer)
  Reset
}

pure Id(e: Ev): Ev {
  return e;
}

pure Handle(evt: Ev): Integer {
  return match Id(evt) {
    Bumped(amount) => table (amount) {
      (< 0) => 1
      (> 0) => 2
    }
    Reset => 0
  };
}",
            @"module Test.B

union Other {
  Bumped(Amount: String)
  Reset
}");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
    }

    // ------------------------------------------------------------------
    // The all-wildcard catch-all check must be
    // ARITY-AWARE. A WRONG-arity all-wildcard row (pattern count ≠ column count)
    // is malformed AST, not a catch-all; recognizing it as one wrongly certifies
    // a malformed table total and SUPPRESSES the Refused coverage subject
    // `PlanColumns` (which returns null for any wrong-arity row) demands.
    // ------------------------------------------------------------------

    [Fact]
    public void WrongArityWildcardRow_NoValidCatchAll_EmitsRefusedCoverage_NotSilentlyTotal()
    {
        var results = RunResults(@"
module Test.Tables

union St {
  A
  B
}

pure Route(s: St, n: Integer): Integer {
  return table (s, n) {
    (_) => 1
    (A, < 0) => 2
  };
}
");
        // The `(_)` row has ONE pattern in a TWO-column table — malformed, not a
        // catch-all. With no valid `(_, _)` catch-all the table isn't total, so it
        // gets its Refused coverage subject. Pre-fix the 1-pattern `(_)` was read as
        // an all-wildcard catch-all → `HasAllWildcardRow` true → the malformed table
        // silently passed with NO coverage VC at all.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, cov.Reason);
    }

    [Fact]
    public void WrongArityRow_WithValidCorrectArityCatchAll_StillTriviallyTotal()
    {
        var results = RunResults(@"
module Test.Tables

union St {
  A
  B
}

pure Route(s: St, n: Integer): Integer {
  return table (s, n) {
    (_, _) => 1
    (A) => 2
  };
}
");
        // A malformed table that ALSO has a genuine CORRECT-arity `(_, _)` catch-all
        // is still trivially total — a valid catch-all establishes totality at
        // runtime, so the table-VC Refuses nothing (flagging the malformed `(A)`
        // row is the parser/analyzer's job, not the totality VC's).
        Assert.DoesNotContain(Coverage(results), c => c.State == VerificationState.Refused);
        Assert.Empty(Coverage(results));
    }

    // ------------------------------------------------------------------
    // An EXCESS-arity row (more patterns than columns)
    // must not index colVars past its end during collection: no throw, and the
    // malformed table Refuses (PlanColumns null), like the under-arity case.
    // ------------------------------------------------------------------

    [Fact]
    public void ExcessArityRow_DoesNotThrowDuringCollection_Refuses()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Integer, y: Integer): Integer {
  return table (x, y) {
    (_, _, _) => 1
  };
}
");
        // 3 patterns in a 2-column table — collection must not throw
        // (IndexOutOfRange on colVars), and the malformed table Refuses.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, cov.Reason);
    }

    // ------------------------------------------------------------------
    // A code root's ENTRY PRECONDITIONS are carried
    // as initial path guards, so a table exhaustive only under those preconditions
    // isn't a false gap over the excluded domain (a FALSE-POSITIVE / over-report,
    // never a silent-pass — so carrying them only removes spurious Failed/Refused).
    // ------------------------------------------------------------------

    [Fact]
    public void FunctionCheckPrecondition_NarrowsBody_IsVerified_NotFalseGap()
    {
        var results = RunResults(@"
module Test.Tables

error Err {
  Neg
}

pure Route(x: Integer): Integer
  rejects Err
  check x >= 0 rejects Err.Neg
{
  return table (x) {
    (>= 0) => 1
  };
}
");
        // The body runs only when `x >= 0`, so `(>= 0)` is total on the reachable
        // domain — Verified. Pre-fix the body carried no precondition → open gap
        // over x < 0 → Refused.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void RejectsPayloadTable_UnderNegatedCheck_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

error Err {
  Neg
}

pure Route(x: Integer): Integer
  rejects Err
  check x >= 0 rejects table (x) {
    (< 0) => Err.Neg
  }
{
  return 0;
}
");
        // The rejects payload runs only when the check FAILED — `x < 0` — so its
        // `(< 0)` table is total on that reachable domain — Verified. Pre-fix it
        // carried no ¬check precondition → open gap over x >= 0 → Refused.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void CheckCondition_NarrowedByEarlierChecks_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

error Err {
  Neg
}

pure Route(x: Integer): Integer
  rejects Err
  check x >= 0 rejects Err.Neg
  check (table (x) { (>= 0) => true }) rejects Err.Neg
{
  return 0;
}
");
        // The SECOND check's condition is evaluated only when the first passed
        // (x >= 0), so its `(>= 0)` table is total on that domain — Verified.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void DeclCheck_SequencedByEarlierChecks_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

error Err {
  Neg
}

type T: Integer
  check value >= 0 rejects Err.Neg
  check (table (value) { (>= 0) => true }) rejects Err.Neg
");
        // A decl check_i (type-alias / shape / entity all share CheckRoots) is
        // evaluated under earlier decl checks passed — so the second check's
        // `(>= 0)` table is total under `value >= 0` — Verified.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void TransitionArrowCheck_NarrowsTargetPayload_IsVerified()
    {
        var results = RunResults(@"
module Test.Tables

error Err {
  Bad
}

union St {
  A
  B(V: Integer)
}

entity E {
  Id: Integer
  Status: St

  transitions on Status {
    Go(n: Integer) {
      A => B(table (n) {
        (>= 0) => 1
      })
        check n >= 0 rejects Err.Bad
    }
  }
}
");
        // The target payload runs only when every arrow check passed (n >= 0), so
        // its `(>= 0)` table is total on the reachable domain — Verified. Pre-fix
        // the transition target carried no precondition → open gap over n < 0.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void FunctionCheckPrecondition_GenuineBoundedGap_StillFailed()
    {
        var results = RunResults(@"
module Test.Tables

error Err {
  Neg
}

pure Route(x: Integer): Integer
  rejects Err
  check x >= 0 rejects Err.Neg
{
  return table (x) {
    (< 5) => 1
    (> 8) => 2
  };
}
");
        // Control: a bounded hole [5,8] the precondition doesn't close is still a
        // real gap — carrying preconditions removes spurious over-reports, never a
        // genuine one.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    [Fact]
    public void UnencodablePrecondition_RefusesBodyTable_NotFalseResult()
    {
        var results = RunResults(@"
module Test.Tables

error Err {
  Neg
}

pure Route(x: Integer): Integer
  rejects Err
  check Check(x) rejects Err.Neg
{
  return table (x) {
    (< 0) => 1
    (>= 0) => 2
  };
}
");
        // Control: the precondition `Check(x)` references the column but can't be
        // encoded, so the body table Refuses (encode-or-refuse) rather than reason
        // over a domain it can't narrow — never a false result.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, cov.Reason);
    }

    // ------------------------------------------------------------------
    // A SHAPE/ENTITY `Validate` evaluates every invariant
    // independently (accumulates), so its decl checks must NOT be sequenced;
    // FUNCTION and TYPE-ALIAS validators short-circuit, so theirs still sequence.
    // A function's second check total under its first stays Verified (sequencing
    // retained for short-circuit owners).
    // ------------------------------------------------------------------

    [Fact]
    public void FunctionSecondCheck_TableTotalUnderFirstCheck_IsVerified_SequencingRetained()
    {
        var results = RunResults(@"
module Test.Tables

error Err {
  Neg
}

pure Route(x: Integer): Integer
  rejects Err
  check x >= 0 rejects Err.Neg
  check (table (x) { (>= 0) => true }) rejects Err.Neg
{
  return 0;
}
");
        // A function short-circuits: the second check runs only after the first
        // passed (x >= 0), so its `(>= 0)` table is total on that domain —
        // Verified. Function sequencing is RETAINED.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // Path-guard column bounds are harvested into the
    // tail-probe threshold set, so a gap bounded by a branch/precondition guard
    // is classified BOUNDED (Failed), not softened to open (Refused) — the guard
    // analog of the refinement/row harvest.
    // ------------------------------------------------------------------

    [Fact]
    public void GuardBoundedGap_IsFailedBounded_NotSoftenedOpen()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Integer): Integer {
  if (x >= 0 && x <= 10) {
    return table (x) {
      (< 0) => 1
    };
  }
  return 0;
}
");
        // The branch guard bounds x to [0, 10], and `(< 0)` covers nothing there,
        // so the hole [0, 10] is BOUNDED. Pre-fix the probe only harvested the row
        // threshold 0 → the gap looked open above → Refused; now the guard bound
        // 10 is harvested → bounded Failed with a witness in [0, 10].
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        var x = int.Parse(witness.Fields!["x"].PrimitiveValue!, CultureInfo.InvariantCulture);
        Assert.InRange(x, 0, 10);
    }

    [Fact]
    public void GuardOnlyLowerBound_TailGap_StaysRefusedOpen()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Rational): Rational {
  if (x >= 0) {
    return table (x) {
      (< 0) => 1
    };
  }
  return 0;
}
");
        // The guard bounds x only below (>= 0); the uncovered region x >= 0 is a
        // genuine unbounded tail — harvesting the lower bound 0 doesn't close it —
        // so it stays correctly Refused-open (the fix tightens, never forces
        // bounded).
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, cov.Reason);
    }

    // ------------------------------------------------------------------
    // A match-arm `when` guard is carried into the arm
    // body as a path predicate, so a table exhaustive on the guarded path isn't
    // a false gap (the match-arm analog of the if-branch guard).
    // ------------------------------------------------------------------

    [Fact]
    public void MatchArmWhenGuard_ExhaustiveOnGuardedPath_IsVerified_NotFalseGap()
    {
        var results = RunResults(@"
module Test.Tables

union Ev {
  Bumped(Amount: Integer)
  Reset
}

pure Route(e: Ev): Integer {
  return match e {
    Bumped(x) when x < 0 => table (x) {
      (< 0) => 1
    }
    Reset => 0
  };
}
");
        // The arm runs only when `x < 0`, so `(< 0)` is exhaustive on that path —
        // Verified, not a false open Refusal.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void MatchArmWhenGuard_Unencodable_Refuses_NotFalseFailed()
    {
        var results = RunResults(@"
module Test.Tables

union Ev {
  Bumped(Amount: Integer)
  Reset
}

pure Route(e: Ev): Integer {
  return match e {
    Bumped(x) when Check(x) => table (x) {
      (< 0) => 1
    }
    Reset => 0
  };
}
");
        // The guard references the column but can't be encoded → Refused, never a
        // false Failed while ignoring it.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, cov.Reason);
    }

    [Fact]
    public void MatchArmWhenGuard_ShadowedByInnerLet_GuardDropped_NoFalseUnreachable()
    {
        var results = RunResults(@"
module Test.Tables

union Ev {
  Bumped(Amount: Integer)
  Reset
}

pure Route(e: Ev, y: Integer): Integer {
  return match e {
    Bumped(x) when x < 0 => {
      let x = y;
      return table (x) {
        (10) => 1
        (_) => 2
      };
    }
    Reset => 0
  };
}
");
        // The inner `let x` shadows the guarded `x`, so the arm's `x < 0` guard is
        // dropped for the inner table — the `(10)` row stays reachable.
        Assert.DoesNotContain(Reachability(results),
            r => r.State == VerificationState.Failed);
    }

    // ------------------------------------------------------------------
    // A QUALIFIED match pattern types its payload from
    // its own union even when the bare variant name collides across unions
    // (the owner disambiguates, bypassing the bare-name poison).
    // ------------------------------------------------------------------

    [Fact]
    public void QualifiedMatchPattern_CollidingBareVariant_TypesFromOwner_GapCaught()
    {
        var results = RunResults(@"
module Test.Tables

union SomeUnion {
  Bumped(Amount: Integer)
  Reset
}

union OtherUnion {
  Bumped(Label: String)
  Idle
}

pure Route(e: SomeUnion): Integer {
  return match e {
    Bumped { Amount: a } => table (a) {
      (< 0) => 1
      (>= 10) => 2
    }
    Reset => 0
  };
}
");
        // Both unions declare a `Bumped` of differing payload, so the bare-name
        // index is poisoned. The subject `e: SomeUnion` lets the rewriter qualify
        // the named pattern to `SomeUnion.Variants.Bumped`, so `a` types from
        // SomeUnion's Integer field and the [0,10) gap is Failed — not Refused.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    // ------------------------------------------------------------------
    // A 0-arity table's vacuously-catch-all first row
    // makes a later `()` row dead; the reachability discharge flags it.
    // ------------------------------------------------------------------

    [Fact]
    public void ZeroArityTable_DuplicateCatchAllRow_IsFlaggedUnreachable()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(): Integer {
  return table () {
    () => 1
    () => 2
  };
}
");
        // A 0-column table's `()` row matches everything, so the second `()` row
        // is dead under first-match. `RowConstraint` is `true` for a 0-pattern
        // row, so row 1's `true ∧ ¬true` is UNSAT → flagged unreachable.
        var dead = Assert.Single(Reachability(results), r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
    }

    // ------------------------------------------------------------------
    // A path guard is DROPPED when a binder re-binds the
    // name it references, so it isn't asserted over a shadowing same-named column
    // (a false TableRowUnreachable otherwise).
    // ------------------------------------------------------------------

    [Fact]
    public void PathGuard_DroppedWhenLetShadowsGuardVariable_NoFalseUnreachable()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Integer, y: Integer): Integer {
  if (x < 0) {
    let x = y;
    return table (x) {
      (10) => 1
      (_) => 2
    };
  }
  return 0;
}
");
        // The inner `x` is a fresh binding (= y), not the guarded outer `x`, so
        // the `x < 0` guard must NOT narrow the inner table — the `(10)` row is
        // reachable, not a false TableRowUnreachable from a stale guard.
        Assert.DoesNotContain(Reachability(results),
            r => r.State == VerificationState.Failed);
    }

    [Fact]
    public void PathGuard_UnrelatedShadowingLet_StillApplies()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Integer, y: Integer): Integer {
  if (x < 0) {
    let z = y;
    return table (x) {
      (< 0) => 1
    };
  }
  return 0;
}
");
        // The `let z` shadows a DIFFERENT name than the guard/column, so the
        // `x < 0` guard still applies → exhaustive-on-branch Verified.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // A String refinement's in-domain literal ids are
    // harvested as tail thresholds, so a gap among them is a BOUNDED coverage
    // error (Failed), not softened to open (Refused).
    // ------------------------------------------------------------------

    [Fact]
    public void StringRefinement_GapAmongInDomainLiterals_IsBoundedFailed_NotOpen()
    {
        var results = RunResults(@"
module Test.Tables

type Zone: String check value == ""local"" rejects Bad(""nl"")

pure Route(z: Zone): Integer {
  return table (z) {
    (""remote"") => 1
  };
}
");
        // Zone is the singleton {"local"}; the table covers only "remote", so the
        // in-domain "local" is uncovered — a BOUNDED hole (Failed), not an open
        // tail, since the refinement id is a threshold.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        var witness = Assert.IsType<WitnessModel>(cov.Witness);
        Assert.Contains("local", witness.Fields!["z"].PrimitiveValue!);
    }

    [Fact]
    public void StringTable_NoRefinement_OpenDomain_StillRefusesOpen()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(z: String): Integer {
  return table (z) {
    (""a"") => 1
  };
}
");
        // Control: a wildcard-less String table with no refinement is genuinely
        // open (any other string is uncovered) → Refused, unchanged.
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, cov.Reason);
    }

    [Fact]
    public void TableUnderUnrelatedGuard_IsUnaffected()
    {
        var results = RunResults(@"
module Test.Tables

pure Route(x: Rational, flag: Boolean): Rational {
  if (flag) {
    return table (x) {
      (< 0) => 1
    };
  }
  return 0;
}
");
        // `flag` is not the table column, so the guard neither narrows nor
        // refuses: the `(< 0)`-only table stays open (as with no guard at all).
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, cov.Reason);
    }

    // ------------------------------------------------------------------
    // A NAMED match-arm payload binding types its column
    // against the VARIANT, not a same-named (visible) shape that owns the
    // aggregate (name, field) key. The named sibling of the positional fix.
    // ------------------------------------------------------------------

    [Fact]
    public void MatchArmNamedPayload_CollidingVisibleShape_TypesVariantField_GapCaught()
    {
        var results = RunResultsMulti(
            @"module Test.A

import Test.B

union Ev {
  Bumped(Amount: Integer)
  Reset
}

pure Handle(evt: Ev): Integer {
  return match evt {
    Bumped { Amount: a } => table (a) {
      (< 0) => 1
      (>= 10) => 2
    }
    Reset => 0
  };
}",
            // Test.B (imported → visible) declares a SHAPE `Bumped` that owns the
            // aggregate (Bumped, Amount) key with String. The named bind must
            // still type `a` from the VARIANT's Integer field, so the [0,10) gap
            // is Failed.
            @"module Test.B

shape Bumped {
  Amount: String
}");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    // ------------------------------------------------------------------
    // The bounded-vs-open
    // CLASSIFICATION maps its three outcomes to distinct verdicts. Only a BOUNDED
    // gap may Fail; an UNDECIDED classification (the boundedness Optimize returned
    // UNKNOWN) must surface as Unverified, never a build-breaking Failed (ADR-0003).
    // ------------------------------------------------------------------

    private static ModuleVcSubject TailSubject() => new(
        EntryName: "vc.test",
        SourceFile: "t.trulic",
        Line: 1,
        Column: 1,
        TargetFunction: "T.F",
        Claim: ModuleVcClaim.DecisionTableCoverage,
        Tier: VcTier.Fast,
        Discharge: (_, _) => null!);

    private static (WitnessModel Model, string Rendered) TailWitness() =>
        (new WitnessModel(WitnessKind.Primitive, PrimitiveValue: "0"), "x = 0");

    [Fact]
    public void ClassifyGapBoundedness_Undecided_IsUnverified_NotFailed()
    {
        // The load-bearing branch: an UNDECIDED classification — the
        // boundedness optimizer could not decide — must map to Unverified, NEVER a
        // build-breaking bounded Failed (ADR-0003).
        var result = DecisionTableGenerator.ClassifyGapBoundedness(
            DecisionTableGenerator.GapBoundedness.Undecided, TailSubject(), TailWitness(), "Ctx");

        Assert.NotEqual(VerificationState.Failed, result.State);
        Assert.Equal(VerificationState.Unverified, result.State);
        Assert.NotEqual(VerificationFailureReason.TableCoverageGap, result.Reason);
    }

    [Fact]
    public void ClassifyGapBoundedness_Bounded_IsBoundedFailed()
    {
        // Control: a BOUNDED classification is a genuine bounded hole.
        var result = DecisionTableGenerator.ClassifyGapBoundedness(
            DecisionTableGenerator.GapBoundedness.Bounded, TailSubject(), TailWitness(), "Ctx");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, result.Reason);
    }

    [Fact]
    public void ClassifyGapBoundedness_Open_IsOpenDomainRefused()
    {
        // Control: an OPEN classification witnesses an unbounded uncovered tail.
        var result = DecisionTableGenerator.ClassifyGapBoundedness(
            DecisionTableGenerator.GapBoundedness.Open, TailSubject(), TailWitness(), "Ctx");
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, result.Reason);
    }

    // ------------------------------------------------------------------
    // #603 — columns the binder can newly type. Table input vars are
    // grammatically restricted to bare identifiers, so the ONLY way propagating
    // declared types through calls / comparisons reaches this generator is a
    // `let`-bound column whose initializer is one of those forms. Before #603
    // such a column un-typed and the whole table Refused; now it plans and the
    // solver discharges it.
    //
    // A newly-typed obligation reported `Verified` may mean "typed", not
    // "proved" — so each case below is a DIFFERENTIAL: the same table with a
    // genuine hole must report Failed, with the hole as its witness.
    // ------------------------------------------------------------------

    /// <summary>A Bool column bound by a `let` over a COMPARISON. Mixed with an
    /// Integer column so the coverage obligation is not suppressed by the
    /// syntactic boolean-exhaustiveness tier and the SOLVER must discharge
    /// it.</summary>
    private const string LetComparisonColumnTable = @"
module Test.Tables

pure Band(n: Integer, k: Integer): Integer {
  let b = n > 0;
  return table (b, k) {
    (true, _) => 1
    (false, < 5) => 2
    (false, {{TAIL}}) => 3
  };
}
";

    [Fact]
    public void LetOverComparisonColumn_TotalTable_CoverageIsProved()
    {
        var results = RunResults(LetComparisonColumnTable.Replace("{{TAIL}}", ">= 5"));

        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
        Assert.Null(cov.Reason);

        // Every row is reachable — the `let` defining equality `b == (n > 0)` is
        // encodable, so the column is related to its definition rather than
        // being a free constant.
        var reach = Reachability(results);
        Assert.Equal(3, reach.Count);
        Assert.All(reach, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void LetOverComparisonColumn_BoundedHole_CoverageFails_WithTheHoleAsWitness()
    {
        // The differential companion. `> 5` instead of `>= 5` leaves exactly
        // `b == false && k == 5` uncovered — a BOUNDED hole, so this is a
        // build-breaking Failed, not an open-domain Refused.
        var results = RunResults(LetComparisonColumnTable.Replace("{{TAIL}}", "> 5"));

        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
        Assert.Contains("k = 5", cov.Message, System.StringComparison.Ordinal);
        Assert.Contains("b = false", cov.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void LetOverCallColumn_CarriesItsDefinition_SoTheApparentHoleIsUnreachable()
    {
        // The other half of the propagation. A call TYPES the column, and the
        // tier now also INLINES it (#897), so the defining equality
        // `m == n * 2` is asserted. That is what decides the apparent hole at
        // `m == 5`: no doubled integer is 5, so the two rows cover every
        // reachable value and coverage is total. Before the inliner this
        // Refused on the unassertable definition.
        var results = RunResults(@"
module Test.Tables

pure Doubled(n: Integer): Rational {
  return n * 1.0 * 2;
}

pure Holed(n: Integer): String {
  let m = Doubled(n);
  return table (m) {
    (< 5) => ""lo""
    (> 5) => ""hi""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    // ------------------------------------------------------------------
    // A String column's LENGTH refinement is encoded over the literal ids
    // (#897 cause C), so a `.Length` constraint answers the table instead of
    // refusing it — while the unconstrained tail keeps an open domain open.
    // ------------------------------------------------------------------

    /// <summary>
    /// Every row literal satisfies the alias's length, so the table discharges
    /// on its merits rather than Refusing.
    /// </summary>
    /// <remarks>
    /// The id hybrid gives each literal a number, which says nothing about the
    /// string it stands for. The length projection says exactly one thing more:
    /// how long each INTERNED literal is. That is enough to answer this table,
    /// and nothing else.
    /// </remarks>
    [Fact]
    public void LengthRefinement_RowLiteralsSatisfyIt_Discharges_NotRefused()
    {
        var results = RunResults(LengthTable.Replace("{{ROW}}", @"""30301""", System.StringComparison.Ordinal));

        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);

        var reach = Reachability(results);
        Assert.Equal(3, reach.Count);
        Assert.All(reach, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    /// <summary>
    /// A row literal the refinement excludes is DEAD, and the length facts are
    /// what say so.
    /// </summary>
    /// <remarks>
    /// <c>"123"</c> is three code points and the alias admits five, so no
    /// <c>Zip</c> ever reaches that row. Before the length projection the whole
    /// table Refused and the dead row went unreported: the refinement was a
    /// constraint the hybrid could not state, and a solver that cannot ask the
    /// question must not answer it.
    /// </remarks>
    [Fact]
    public void LengthRefinement_RowLiteralOfTheWrongLength_IsFlaggedUnreachable()
    {
        var results = RunResults(LengthTable.Replace("{{ROW}}", @"""123""", System.StringComparison.Ordinal));

        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);

        var dead = Assert.Single(Reachability(results), r => r.State != VerificationState.Verified);
        Assert.Equal(VerificationState.Failed, dead.State);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
        Assert.Contains("row 2", dead.Message, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// A length refinement does NOT bound the column, so an uncovered region of
    /// admissible strings stays an open domain.
    /// </summary>
    /// <remarks>
    /// This is the direction the length facts must not close. Only the interned
    /// literals carry a length; the tail id carries none beyond non-negativity,
    /// so a five-character string outside every row exists in the model exactly
    /// as it does at run time. The boundedness probe reads each COLUMN const,
    /// and the length term is not one, so a bounded length can never be read as
    /// a bounded column.
    /// </remarks>
    [Fact]
    public void LengthRefinement_NoCatchAll_IsStillRefusedAsOpen()
    {
        var results = RunResults(@"
module Test.Tables

type Zip: String
  check value.Length == 5 rejects BadZip(""five characters"")

pure Fee(z: Zip): Integer {
  return table (z) {
    (""90210"") => 1
    (""10001"") => 2
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, cov.Reason);
    }

    /// <summary>
    /// A guard reads <c>.Length</c> exactly where a refinement does — the
    /// same-owner rule — so a branch that narrows the column by length narrows
    /// the table's domain with it.
    /// </summary>
    [Fact]
    public void LengthGuard_NarrowsTheDomain_TableDischarges()
    {
        var results = RunResults(LengthGuardTable.Replace("{{LEN}}", "5", System.StringComparison.Ordinal));

        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);

        var reach = Reachability(results);
        Assert.Equal(2, reach.Count);
        Assert.All(reach, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    /// <summary>
    /// A guard whose length no row literal can have kills that row, so the
    /// guard is really read rather than skipped.
    /// </summary>
    [Fact]
    public void LengthGuard_ExcludingARowLiteral_FlagsItUnreachable()
    {
        var results = RunResults(LengthGuardTable.Replace("{{LEN}}", "3", System.StringComparison.Ordinal));

        var dead = Assert.Single(Reachability(results), r => r.State != VerificationState.Verified);
        Assert.Equal(VerificationState.Failed, dead.State);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
    }

    /// <summary>
    /// The length the encoder pins is the one <c>.Length</c> reports: code
    /// points, not UTF-16 code units.
    /// </summary>
    /// <remarks>
    /// The row literal is one astral character, which .NET counts as two and
    /// Trulic counts as one (§3.1.2). Reading the host's own <c>Length</c> here
    /// would make the row dead under a <c>Length == 1</c> alias — a Failed
    /// verdict on a program that runs.
    /// </remarks>
    [Fact]
    public void LengthFacts_CountCodePoints_NotUtf16CodeUnits()
    {
        var results = RunResults(@"
module Test.Tables

type OneChar: String
  check value.Length == 1 rejects NotOne(""one character"")

pure Pick(c: OneChar): Integer {
  return table (c) {
    (""😀"") => 1
    (_) => 2
  };
}
");
        var reach = Reachability(results);
        Assert.Equal(2, reach.Count);
        Assert.All(reach, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    /// <summary>
    /// Every String refinement BEYOND equality, membership and length still
    /// Refuses, and the refusal names what the hybrid does model.
    /// </summary>
    [Theory]
    [InlineData(@"value.startsWith(""9"")")]
    [InlineData(@"value.matches(""^[0-9]+$"")")]
    [InlineData(@"value > ""m""")]
    public void StringRefinementBeyondLength_StillRefuses(string refinement)
    {
        var results = RunResults(@"
module Test.Tables

type Zip: String check " + refinement + @" rejects BadZip(""bad"")

pure Fee(z: Zip): Integer {
  return table (z) {
    (""90210"") => 1
    (_) => 2
  };
}
");
        // The `(_)` row makes COVERAGE trivially total, so the refusal lands
        // where the refinement is actually needed: every reachability VC.
        Assert.Equal(VerificationState.Verified, Assert.Single(Coverage(results)).State);

        var reach = Reachability(results);
        Assert.Equal(2, reach.Count);
        Assert.All(reach, r => Assert.Equal(VerificationState.Refused, r.State));
        Assert.All(reach, r => Assert.Equal(VerificationFailureReason.RefusedOperator, r.Reason));
        Assert.All(reach, r => Assert.Contains(
            "cannot be modeled by the string-hybrid solver", r.Message, System.StringComparison.Ordinal));
        Assert.All(reach, r => Assert.Contains(
            "`.Length` against an integer literal", r.Message, System.StringComparison.Ordinal));
    }

    /// <summary>
    /// A length compared with anything but an integer literal is not modelled:
    /// the bound has to be a number the encoder can name.
    /// </summary>
    [Fact]
    public void LengthAgainstANonLiteralBound_Refuses()
    {
        var results = RunResults(@"
module Test.Tables

type Zip: String check value.Length == value.Length + 1 rejects BadZip(""bad"")

pure Fee(z: Zip): Integer {
  return table (z) {
    (""90210"") => 1
    (_) => 2
  };
}
");
        var reach = Reachability(results);
        Assert.NotEmpty(reach);
        Assert.All(reach, r => Assert.Equal(VerificationState.Refused, r.State));
        Assert.All(reach, r => Assert.Contains(
            "cannot be modeled by the string-hybrid solver", r.Message, System.StringComparison.Ordinal));
    }

    /// <summary>The table the two length-refinement cases share; row 2's literal
    /// is what each one varies.</summary>
    private const string LengthTable = @"
module Test.Tables

type Zip: String
  check value.Length == 5 rejects BadZip(""five characters"")

pure Fee(z: Zip): Integer {
  return table (z) {
    (""90210"") => 1
    ({{ROW}}) => 2
    (_) => 3
  };
}
";

    /// <summary>The table the two length-GUARD cases share; the guard's bound is
    /// what each one varies.</summary>
    private const string LengthGuardTable = @"
module Test.Tables

pure Fee(z: String): Integer {
  if (z.Length == {{LEN}}) {
    return table (z) {
      (""90210"") => 1
      (_) => 2
    };
  }
  return 0;
}
";

    // ------------------------------------------------------------------
    // A guarded chain is read top down (#744): an arrow runs only where no
    // earlier arrow of its source's chain fired, so its guard, checks,
    // target and updates, and the `otherwise` payload, are analysed under
    // the earlier guards' negations.
    // ------------------------------------------------------------------

    private static string Gate(string transitions) => @"
module Test.Tables

union Door {
  Open
  Shut
  Closed
}

error GateErr {
  Bad(Code: Integer)
}

shape Gate {
  Status: Door
  Count: Integer

  transitions on Status {
" + transitions + @"
  }
}
";

    [Fact]
    public void AFallbacksUpdate_IsReadWhereTheEarlierGuardFailed()
    {
        var results = RunResults(Gate(@"
    Pass(go: Boolean) {
      Open => Closed when go
      Open => Open
        with { Count: table (go) { (false) => 0 } }
    }
"));
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void ALaterGuard_IsReadWhereTheEarlierGuardFailed()
    {
        var results = RunResults(Gate(@"
    Pass(go: Boolean) {
      Open => Closed when go
      Open => Shut when table (go) { (false) => true }
      Open => Open
    }
"));
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void AFallbacksCheck_AndItsPayload_AreReadWhereTheEarlierGuardFailed()
    {
        var results = RunResults(Gate(@"
    Pass(go: Boolean) {
      Open => Closed when go
      Open => Shut
        check Count >= 0 rejects GateErr.Bad(table (go) { (false) => 1 })
        check table (go) { (false) => true } rejects GateErr.Bad(2)
    }
"));
        Assert.Equal(2, Coverage(results).Count);
        Assert.All(Coverage(results), cov => Assert.Equal(VerificationState.Verified, cov.State));
    }

    [Fact]
    public void AnOtherwisePayload_IsReadWhereEveryGuardFailed()
    {
        var results = RunResults(Gate(@"
    Pass(go: Boolean) {
      Open => Closed when go
      otherwise rejects GateErr.Bad(table (go) { (false) => 1 })
    }
"));
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void AnArrowOverTwoSources_KeepsOnlyTheExclusionsBothChainsShare()
    {
        // From `Shut` no earlier arrow excludes `go`, so the update's table
        // runs with `go` true there and its gap is real.
        var results = RunResults(Gate(@"
    Pass(go: Boolean) {
      Open => Closed when go
      [Open, Shut] => Open
        with { Count: table (go) { (false) => 0 } }
    }
"));
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }

    /// <summary>Two chains that each exclude the same condition, written
    /// twice, share the exclusion: the guards are compared by what they say,
    /// not by which node wrote them (#744).</summary>
    [Fact]
    public void AnArrowOverTwoSources_SharesAGuardBothChainsWrite()
    {
        var results = RunResults(Gate(@"
    Pass(go: Boolean) {
      Open => Closed when go
      Shut => Closed when go
      [Open, Shut] => Open
        with { Count: table (go) { (false) => 0 } }
    }
"));
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void AnOtherwiseOverTwoSources_SharesAGuardBothChainsWrite()
    {
        var results = RunResults(Gate(@"
    Pass(go: Boolean) {
      Open => Closed when go
      Shut => Closed when go
      otherwise rejects GateErr.Bad(table (go) { (false) => 1 })
    }
"));
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Verified, cov.State);
    }

    [Fact]
    public void AnArrowOverTwoSources_WhoseChainsWriteDifferentGuards_KeepsItsGap()
    {
        // From `Shut` the earlier guard is `!go`, so the update runs with
        // `go` true there.
        var results = RunResults(Gate(@"
    Pass(go: Boolean) {
      Open => Closed when go
      Shut => Closed when !go
      [Open, Shut] => Open
        with { Count: table (go) { (false) => 0 } }
    }
"));
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Failed, cov.State);
        Assert.Equal(VerificationFailureReason.TableCoverageGap, cov.Reason);
    }
}
