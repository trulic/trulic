using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// #838 — a term must be able to carry the obligations of the slot it is bound
/// into. A term that is not integer-sorted, bound into a slot whose SMT sort
/// family is <c>IntSort</c>, seeds no runtime width, so every downstream
/// <c>+</c>/<c>-</c>/<c>*</c> records no ADR-0009 overflow obligation and the
/// proof discharges a false <c>Verified</c> over a domain where the executable
/// body throws.
/// <para>
/// The grid below crosses the discriminator the fix turns on — term sort ×
/// slot type × binding site × claim position — with CLEAN as the default:
/// a cell is expected to refuse exactly when the slot's sort family is
/// <c>IntSort</c> and the term is not integer-sorted. Everything else must stay
/// quiet, which is this rule's silence corpus.
/// </para>
/// </summary>
public class SlotObligationTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ProofBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ProofBlocks[0], fn, module);
    }

    // ------------------------------------------------------------------
    // Fire cells — the issue's two routes, and the same shape at each width.
    // ------------------------------------------------------------------

    private static string Contradict(string term, string slot) => $@"
module Probe.Contradict

pure Twice(n: {slot}): {slot}
  proof ""twice is at or above n"" forall (n: {slot}) where n >= 0 {{
    ({term}) >= n
  }}
{{
  return n + n;
}}
";

    [Theory]
    [InlineData("Integer")]
    [InlineData("Int32")]
    [InlineData("Int64")]
    public void RowInputTuple_ANonIntegerTerm_IsRefused(string slot)
    {
        var r = Discharge(Contradict("n / 1", slot));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("Int32")]
    [InlineData("Int64")]
    public void RowInputTuple_BothSpellings_Agree(string slot)
    {
        var bare = Discharge(Contradict("n", slot));
        var divided = Discharge(Contradict("n / 1", slot));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, bare.Outcome);
        Assert.Equal(bare.Outcome, divided.Outcome);
        Assert.Equal(bare.Reason, divided.Reason);
    }

    private static string CalleeArg(string term, string slot) => $@"
module Probe.Contradict

pure Twice(n: {slot}): {slot}
{{
  return n + n;
}}

pure Caller(m: {slot}): {slot}
  proof ""caller is at or above m"" forall (m: {slot}) where (m >= 0 && Twice({term}) >= m) {{
    (m) == m
  }}
{{
  return m;
}}
";

    [Theory]
    [InlineData("Integer")]
    [InlineData("Int32")]
    [InlineData("Int64")]
    public void CalleeArgument_ANonIntegerTerm_IsRefused(string slot)
    {
        var r = Discharge(CalleeArg("m / 1", slot));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("Int32")]
    [InlineData("Int64")]
    public void CalleeArgument_BothSpellings_Agree(string slot)
    {
        var bare = Discharge(CalleeArg("m", slot));
        var divided = Discharge(CalleeArg("m / 1", slot));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, bare.Outcome);
        Assert.Equal(bare.Outcome, divided.Outcome);
        Assert.Equal(bare.Reason, divided.Reason);
    }

    /// <summary>
    /// The refusal names the Trulic type of the slot, never the Z3 sort behind
    /// it — a message reading `Int` or `Real` sends the author looking for a
    /// type the language does not have.
    /// </summary>
    [Fact]
    public void TheRefusal_NamesTheTrulicType_NotTheZ3Sort()
    {
        var r = Discharge(Contradict("n / 1", "Int32"));

        Assert.Contains("`Int32`", r.Detail, StringComparison.Ordinal);
        Assert.Contains("`Decimal`", r.Detail, StringComparison.Ordinal);
        Assert.Contains("narrowing", r.Detail, StringComparison.Ordinal);
        Assert.Contains("ADR-0009", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("`Int`", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Real", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("sort", r.Detail, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Decimal arithmetic that reaches no slot is not this rule's business, and
    /// must not be refused by it. `(n / 1) + (n / 1)` is legal `Decimal`
    /// arithmetic — Trulic division never truncates — so it carries no
    /// integer-overflow obligation, correctly. The claim `n <= 2n` is simply
    /// false for negative `n`, so the promise-conformant outcome is a
    /// counter-example, not a refusal.
    /// </summary>
    [Fact]
    public void DecimalArithmeticReachingNoSlot_IsDisproven_NotRefused()
    {
        var r = Discharge(@"
module T

pure F(n: Integer): Integer
  proof ""twice is at or above n"" forall (n: Integer) {
    (n) <= (n / 1) + (n / 1)
  }
{
  return n;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
        Assert.Equal(VerificationFailureReason.ProofDisproven, r.Reason);
        Assert.Contains("-1", r.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// The same arithmetic in a `where` clause, where it restricts the domain
    /// rather than stating the claim. Still no slot, so still no refusal.
    /// </summary>
    [Fact]
    public void DecimalArithmeticInAWhereClause_IsNotRefused()
    {
        var r = Discharge(@"
module T

pure F(n: Integer): Integer
  proof ""identity"" forall (n: Integer) where (((n / 1) + (n / 1)) >= 0) {
    (n) == n
  }
{
  return n;
}
");
        Assert.NotEqual(ProofDischargeEngine.Outcome.Refused, r.Outcome);
    }

    /// <summary>
    /// The sibling case: a LITERAL row input carries no width of its own, so
    /// without the slot's width seeded onto it the body's `n + 1` is checked at
    /// the 64-bit default and misses the Int32 overflow the generated
    /// `checked int` throws on. The seam must still seed, not only refuse.
    /// </summary>
    [Fact]
    public void ALiteralRowInput_IsCheckedAtTheSlotsWidth_NotThe64BitDefault()
    {
        var r = Discharge(@"
module T

pure Bump(n: Int32): Int32
  proof ""bump stays in range"" forall (n: Int32) {
    (2147483647) >= 0
  }
{
  return n + 1;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        Assert.Contains("Int32", r.Detail, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // The derived grid. Axes crossed, clean by default.
    // ------------------------------------------------------------------

    /// <summary>Term spellings, paired with the forall binding each needs.</summary>
    private static readonly (string Name, string Binding, string Term)[] Terms =
    {
        ("integer", "n: Integer", "n"),
        ("int32", "i: Int32", "i"),
        ("decimal", "d: Decimal", "d"),
        ("money", "y: Money", "y"),
        ("dividedInteger", "n: Integer", "n / 1"),
    };

    /// <summary>Slot types, one per sort family the encoder maps a scalar to.</summary>
    private static readonly string[] Slots = { "Integer", "Int32", "Int64", "Decimal", "Money" };

    private static bool ExpectRefusal(string termName, string slot) =>
        SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(slot)
            is SmtEncodingPolicy.SmtSort.Variants.IntSort
        && termName is "decimal" or "money" or "dividedInteger";

    public static TheoryData<string, string, string, string> Grid()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (name, binding, term) in Terms)
            foreach (var slot in Slots)
            {
                data.Add(name, binding, term, slot);
            }
        return data;
    }

    /// <summary>
    /// Row-input tuple site: the written term binds into the enclosing
    /// function's parameter slot.
    /// </summary>
    [Theory]
    [MemberData(nameof(Grid))]
    public void Grid_RowInputTuple(string termName, string binding, string term, string slot)
    {
        var r = Discharge($@"
module T

pure F(p: {slot}): {slot}
  proof ""identity"" forall ({binding}) {{
    ({term}) == ({term})
  }}
{{
  return p;
}}
");
        AssertCell(termName, slot, r);
    }

    /// <summary>
    /// Callee-argument site: the written term binds into a DIFFERENT function's
    /// parameter slot, inside the proof's `where` clause.
    /// </summary>
    [Theory]
    [MemberData(nameof(Grid))]
    public void Grid_CalleeArgument(string termName, string binding, string term, string slot)
    {
        var r = Discharge($@"
module T

pure Callee(p: {slot}): {slot}
{{
  return p;
}}

pure Caller(m: Integer): Integer
  proof ""identity"" forall ({binding}, m: Integer) where Callee({term}) == Callee({term}) {{
    (m) == m
  }}
{{
  return m;
}}
");
        AssertCell(termName, slot, r);
    }

    private static void AssertCell(string termName, string slot, ProofDischargeEngine.Result r)
    {
        if (ExpectRefusal(termName, slot))
        {
            Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
            Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        }
        else
        {
            Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
        }
    }

    /// <summary>
    /// The two const-minting sites — forall binding and function parameter —
    /// build their term at the slot's own sort, so the term matches by
    /// construction and the refusal is unreachable there. They route through
    /// the same seam so the slot bind has one spelling; this holds that
    /// routing harmless across every slot type.
    /// </summary>
    [Theory]
    [InlineData("Integer")]
    [InlineData("Int32")]
    [InlineData("Int64")]
    [InlineData("Decimal")]
    [InlineData("Money")]
    public void ConstMintedSites_NeverRefuse(string slot)
    {
        // `q` exercises the forall-binding site; `extra`, named by no binding,
        // exercises the function-parameter site.
        var r = Discharge($@"
module T

pure F(q: {slot}, extra: {slot}): {slot}
  proof ""identity"" forall (q: {slot}) {{
    (q, q) == q
  }}
{{
  return q;
}}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ------------------------------------------------------------------
    // Silence cells the record asked for beyond the grid.
    // ------------------------------------------------------------------

    /// <summary>
    /// An `if` merging an integer and a decimal branch is a legal numeric
    /// unification — Z3 coerces the integer side exactly — so it must stay
    /// quiet. Crossed over the POSITION axis, because a `where` clause is never
    /// emitted while a body is.
    /// </summary>
    [Fact]
    public void AnIfOverAnIntegerAndADecimal_InAWhereClause_StaysQuiet()
    {
        var r = Discharge(@"
module T

pure F(p: Decimal): Decimal
  proof ""identity"" forall (n: Integer, p: Decimal) where (if (n > 0) { n } else { p }) >= 0 {
    (p) == p
  }
{
  return p;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void AnIfOverAnIntegerAndADecimal_InAnEmittedBody_StaysQuiet()
    {
        var r = Discharge(@"
module T

pure Pick(flag: Boolean, n: Int32, d: Decimal): Decimal
  proof ""pick is one of its inputs"" forall (flag: Boolean, n: Int32, d: Decimal) {
    (flag, n, d) == (if (flag) { n } else { d })
  }
{
  return if (flag) { n } else { d };
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ------------------------------------------------------------------
    // The predicate itself.
    // ------------------------------------------------------------------

    /// <summary>
    /// The rule is keyed on the slot's sort FAMILY, not on a list of type
    /// names. On `main` the two are the same set, which is why this fix could
    /// have been written either way; the derived side is read from the policy
    /// so a name added to the <c>IntSort</c> arm later joins the rule instead
    /// of slipping past it. Only the expected side is written by hand
    /// (AGENTS.md: derive one side of a comparison, not both).
    /// </summary>
    [Fact]
    public void TheIntSortFamily_IsExactlyTheNamesCarryingARuntimeWidth()
    {
        var onIntSort = SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
            .Where(n => SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(n)
                is SmtEncodingPolicy.SmtSort.Variants.IntSort)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(new[] { "Int32", "Int64", "Integer" }, onIntSort);

        // Every one of them carries a runtime width, so the seam always has a
        // bound to seed. A name on IntSort with no width would seed Unset and
        // silently fall back to the 64-bit default — the same fail-open, one
        // step further in.
        Assert.All(onIntSort, n =>
            Assert.NotEqual(SmtExprEncoder.IntWidth.Unset, SmtExprEncoder.WidthForBaseType(n)));
    }
}
