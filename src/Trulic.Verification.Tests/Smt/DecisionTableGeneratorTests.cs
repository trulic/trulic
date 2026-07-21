using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Decision-table coverage &amp; reachability VCs (#394). Pins the four-state
/// outcome of the SMT discharge for the issue's three cases — a partitioning
/// table (Verified), a bounded gap table (Failed with a witness), a shadowed
/// row (Failed) — plus the open-domain and unencodable refusal paths, asserting
/// the full per-claim state mapping with exact counts (CLAUDE.md N→M rule).
/// </summary>
public class DecisionTableGeneratorTests
{
    private static IReadOnlyList<VerificationResult> RunResults(string source) =>
        ModuleVcGenerator.Run(new[] { TrulicParser.Parse(source) }, new[] { "t.trulic" }).Results;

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

        // Exactly one coverage VC and one reachability VC (row 2), both Verified.
        var cov = Assert.Single(coverage);
        Assert.Equal(VerificationState.Verified, cov.State);
        Assert.Null(cov.Reason);

        var row = Assert.Single(reach);
        Assert.Equal(VerificationState.Verified, row.State);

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
        // hole — model-independent proof the gap is real (CLAUDE.md: pin the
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

        // Two reachability rows (rows 2 and 3). Row 2 (`>= 10`) is shadowed by
        // row 1 (`>= 5`); row 3 (`_`) still matches x < 5. Exactly one Failed.
        var reach = Reachability(results);
        Assert.Equal(2, reach.Count);
        var byState = reach.GroupBy(r => r.State).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(1, byState[VerificationState.Failed]);
        Assert.Equal(1, byState[VerificationState.Verified]);

        var dead = Assert.Single(reach, r => r.State == VerificationState.Failed);
        Assert.Equal(VerificationFailureReason.TableRowUnreachable, dead.Reason);
        Assert.Contains("row 2", dead.Message);
        Assert.Contains("unreachable", dead.Message);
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

pure OpenLow(x: Integer): String {
  return table (x) {
    (>= 100) => ""hi""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.TableDomainOpen, cov.Reason);
        Assert.Contains("open", cov.Message);

        // A single-row table has no reachability obligation.
        Assert.Empty(Reachability(results));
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
    (_, _) => ""b""
  };
}
");
        var cov = Assert.Single(Coverage(results));
        Assert.Equal(VerificationState.Refused, cov.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, cov.Reason);

        // The single honest Refusal stands in for the whole table; no
        // per-row reachability rows duplicate it.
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
        Assert.Equal(3, reach.Count);
        Assert.All(reach, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    // ------------------------------------------------------------------
    // Enumeration gate — a purely Boolean table is left to the syntactic
    // tier: this family enumerates no subjects for it.
    // ------------------------------------------------------------------

    [Fact]
    public void BooleanOnlyTable_IsNotOwnedByThisFamily_NoSubjects()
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
        Assert.DoesNotContain(subjects, s =>
            s.Claim == ModuleVcClaim.DecisionTableCoverage
            || s.Claim == ModuleVcClaim.DecisionTableReachability);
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
}
