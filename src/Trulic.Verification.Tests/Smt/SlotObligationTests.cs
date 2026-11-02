using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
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
/// The grid below crosses the discriminator the fix turns on — term numeric
/// class × slot type × binding site × claim position — with CLEAN as the
/// default: a cell is expected to refuse exactly when the slot's sort family is
/// <c>IntSort</c> and the term is not integer-sorted. Everything else must stay
/// quiet, which is this rule's silence corpus.
/// </para>
/// </summary>
public class SlotObligationTests
{
    private static ProofDischargeEngine.Result Discharge(string source) =>
        Discharge(source, compileCheckRefuses: false);

    private static ProofDischargeEngine.Result Discharge(string source, bool compileCheckRefuses)
    {
        var module = TrulicParser.Parse(DeclareDomainTypes(source));
        AssertCompileCheckVerdict(module, compileCheckRefuses);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
    }

    private static string DeclareDomainTypes(string source)
    {
        var moduleLineEnd = source.IndexOf('\n', source.IndexOf("module ", StringComparison.Ordinal));
        return source.Insert(moduleLineEnd + 1, "\ntype Money: Decimal\n");
    }

    /// <summary>
    /// True when the fixture is a program analysis refuses with
    /// TRULIC2076 (#839). The TERM half is cell data — a spelling declares
    /// whether it is a plain division, because re-deciding that in the test
    /// would be a second implementation of <c>ContainsPlainDivision</c> that
    /// can disagree with it (a `rounded` spelling contains a `/` and is not a
    /// plain division). The SLOT half is read from the encoding policy, so a
    /// name joining <c>IntSort</c> later joins this predicate too.
    /// </summary>
    private static bool NarrowsIntoAnIntegerSlot(Term term, string slot) =>
        term.IsPlainDivision
        && SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(slot)
            is SmtEncodingPolicy.SmtSort.Variants.IntSort;

    /// <summary>
    /// The SECOND author-tier route, #835's slot rule. A term that is a bare
    /// BINDING carries a declared type, and a declared scalar slot refuses one
    /// it does not fit — so `d: Decimal` written into an `Integer` slot is
    /// refused at analysis before it reaches the encoder.
    /// <para>
    /// Read from <see cref="Trulic.Compiler.Analysis.Binding.ConversionLattice"/> rather than listed, so the two
    /// sides of every cell still come from different places. A term whose
    /// spelling is not the bare binding carries no declared type the binder
    /// resolves — a plain or rounded division is deliberately untyped — so the
    /// slot rule declines on it and this predicate says so.
    /// </para>
    /// <para>
    /// The encoder's guard is NOT retired by this. <c>SmtEquivalenceProver</c>
    /// builds a <c>ModuleAnalysis</c> and calls
    /// <c>ProofDischargeEngine.Discharge</c> with no analysis in
    /// the path, which is the route these tests take, so dropping the encoder's
    /// refusal would still reopen #838 for it.
    /// </para>
    /// </summary>
    private static bool SlotRuleRefuses(Term term, string slot)
    {
        var declared = string.Equals(term.Spelling, BoundName(term.Binding), StringComparison.Ordinal)
            ? DeclaredType(term.Binding)
            : null;
        return declared is not null
            && ConversionLattice.Governs(declared, slot)
            && !ConversionLattice.Accepts(declared, slot);
    }

    /// <summary>Whether analysis refuses the fixture at all, by
    /// either author-tier route.</summary>
    private static bool CompileCheckRefuses(Term term, string slot) =>
        NarrowsIntoAnIntegerSlot(term, slot) || SlotRuleRefuses(term, slot);

    /// <summary>
    /// The typing pass's slot check at a call argument (#1241): it reads an
    /// alias binding at its base, so `y: Money` (a `Decimal`) at an
    /// `Integer` parameter is refused there too. A row input stays with the
    /// row rule, which <see cref="SlotRuleRefuses"/> reads.
    /// </summary>
    private static bool CallArgumentRefuses(Term term, string slot)
    {
        var declared = string.Equals(term.Spelling, BoundName(term.Binding), StringComparison.Ordinal)
            ? DeclaredType(term.Binding)
            : null;
        var baseName = declared == "Money" ? "Decimal" : declared;
        var slotBase = slot == "Money" ? "Decimal" : slot;
        return CompileCheckRefuses(term, slot)
            || baseName is not null
               && ConversionLattice.Governs(baseName, slotBase)
               && !ConversionLattice.Accepts(baseName, slotBase);
    }

    private static string BoundName(string binding) => binding.Split(':')[0].Trim();

    private static string DeclaredType(string binding) => binding.Split(':')[1].Trim();

    private static Term TermNamed(string name) =>
        Terms.Single(t => string.Equals(t.Name, name, StringComparison.Ordinal));

    /// <summary>The declared cell for a spelling the theory passes as a bare
    /// string. Looking it up keeps the spelling and its facts in one place —
    /// a spelling with no declared cell is a fixture the axis does not
    /// describe, and fails here rather than being classified by guesswork.</summary>
    private static Term TermForSpelling(string spelling) =>
        Terms.Single(t => string.Equals(t.Spelling, spelling, StringComparison.Ordinal));

    /// <summary>
    /// Production aborts on analysis errors before any verify phase runs
    /// (<c>VerifyRunner.cs</c>), so a parse-only fixture can be a program the
    /// pipeline would never reach. Each fixture states its analysis
    /// verdict and it is asserted in both directions.
    /// <para>
    /// A fixture that writes a division into an integer slot is refused at
    /// analysis (TRULIC2076, #839). That tier is the author's
    /// diagnostic and is not what this class tests: the encoder's refusal is
    /// the backstop ADR-0009 puts underneath it, and it is reached with no
    /// analysis in the path at all: <c>SmtEquivalenceProver</c>
    /// builds a <c>ModuleAnalysis</c> and calls
    /// <c>ProofDischargeEngine.Discharge</c>, so dropping the encoder's refusal
    /// would reopen #838 for it. (The mutation runner does analyse each
    /// variant — <c>MutationRunner</c> classifies an analysis-rejected variant
    /// as Distinguished before the encoder — so it is not an example of this.) The two tiers are also not the
    /// same rule: a <c>Decimal</c> binding written into an <c>Integer</c> slot
    /// carries no division, passes analysis, and is refused by the
    /// encoder alone — which the grid's <c>decimal</c> / <c>money</c> cells
    /// hold.
    /// </para>
    /// </summary>
    private static void AssertCompileCheckVerdict(ModuleDecl module, bool compileCheckRefuses)
    {
        var errors = SemanticAnalyzer.Analyze(new[] { module }).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        var authorTier = errors
            .Where(d => d.Code == DiagnosticCodes.DivisionResultRequiresExplicitRounding
                     || d.Code == DiagnosticCodes.ScalarSlotTypeMismatch)
            .ToList();

        Assert.Equal(compileCheckRefuses, authorTier.Count > 0);

        var rest = errors.Except(authorTier)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(rest.Count == 0,
            "Fixture is not analysis-clean, so VerifyRunner would abort before discharge:\n  "
            + string.Join("\n  ", rest));
    }

    /// <summary>A happy-path literal at the slot's declared type.</summary>
    private static string Lit(string slot) => slot is "Decimal" or "Money" ? "3.0" : "3";

    // ------------------------------------------------------------------
    // Fire cells — the issue's two routes, and the same shape at each width.
    // ------------------------------------------------------------------

    private static string Contradict(string term, string slot) => $@"
module Probe.Contradict

pure Twice(n: {slot}): {slot}
  verify ""doubles"" {{ (0) == 0 }}
  verify ""twice is at or above n"" forall (n: {slot}) where n >= 0 {{
    ({term}) >= n
  }}
{{
  return n + n;
}}
";

    [Theory]
    [InlineData("Integer")]
    public void RowInputTuple_ANonIntegerTerm_IsRefused(string slot)
    {
        var r = Discharge(Contradict("n / 1", slot), NarrowsIntoAnIntegerSlot(TermNamed("dividedInteger"), slot));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    [Theory]
    [InlineData("Integer")]
    public void RowInputTuple_BothSpellings_Agree(string slot)
    {
        var bare = Discharge(Contradict("n", slot));
        var divided = Discharge(Contradict("n / 1", slot), NarrowsIntoAnIntegerSlot(TermNamed("dividedInteger"), slot));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, bare.Outcome);
        Assert.Equal(bare.Outcome, divided.Outcome);
        Assert.Equal(bare.Reason, divided.Reason);
    }

    private static string CalleeArg(string term, string slot) => $@"
module Probe.Contradict

pure Twice(n: {slot}): {slot}
  verify ""doubles"" {{ (0) == 0 }}
{{
  return n + n;
}}

pure Caller(m: {slot}): {slot}
  verify ""concrete"" {{ (0) == 0 }}
  verify ""caller is at or above m"" forall (m: {slot}) where (m >= 0) {{
    (m) <= Twice({term})
  }}
{{
  return m;
}}
";

    [Theory]
    [InlineData("Integer")]
    public void CalleeArgument_ANonIntegerTerm_IsRefused(string slot)
    {
        var r = Discharge(CalleeArg("m / 1", slot), NarrowsIntoAnIntegerSlot(TermNamed("dividedInteger"), slot));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    [Theory]
    [InlineData("Integer")]
    public void CalleeArgument_BothSpellings_Agree(string slot)
    {
        var bare = Discharge(CalleeArg("m", slot));
        var divided = Discharge(CalleeArg("m / 1", slot), NarrowsIntoAnIntegerSlot(TermNamed("dividedInteger"), slot));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, bare.Outcome);
        Assert.Equal(bare.Outcome, divided.Outcome);
        Assert.Equal(bare.Reason, divided.Reason);
    }

    /// <summary>
    /// The refusal detail is user-facing output, so it is pinned WHOLE rather
    /// than by substring (AGENTS.md: output is pinned by the whole output). The
    /// slot's declared type and the slot's name are both interpolated, so the
    /// three cases below cover both the row-input and callee-argument sites and
    /// two different slot types.
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusalDetails))]
    public void TheRefusalDetail_IsPinnedWhole(string source, string expected)
    {
        // Every detail pin is a divided term in an integer slot, so each one is
        // also a program analysis refuses.
        var r = Discharge(source, compileCheckRefuses: true);

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(expected, r.Detail);
    }

    public static TheoryData<string, string> RefusalDetails()
    {
        static string Detail(string slot, string name) =>
            "defect-freedom could not be established — no whole-number width obligation can be "
            + $"recorded for the value written into the `{slot}` slot `{name}`, so every "
            + "`+`/`-`/`*` reading that slot goes unchecked; write the input at the slot's declared "
            + "type; until then Z3 refuses and the claim is sampled, not proven (ADR-0009)";

        return new TheoryData<string, string>
        {
            { Contradict("n / 1", "Integer"), Detail("Integer", "n") },
            { CalleeArg("m / 1", "Integer"), Detail("Integer", "n") },
        };
    }

    /// <summary>
    /// Properties held alongside the whole-output pins, because they are the
    /// reasons the wording is what it is: no Z3 sort name reaches the author,
    /// and the refusal states only what the encoder can know — never a claim
    /// about the value, which it cannot type.
    /// </summary>
    [Fact]
    public void TheRefusal_UsesTrulicVocabulary_NotZ3SortNames()
    {
        var r = Discharge(Contradict("n / 1", "Integer"), compileCheckRefuses: true);

        Assert.Contains("`Integer`", r.Detail, StringComparison.Ordinal);
        Assert.Contains("ADR-0009", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("`Int`", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Real", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("sort", r.Detail, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// `n / 1` IS a whole number, and a `Decimal` or `Money` term may be
    /// constrained to an integral value too. The encoder knows only that it
    /// cannot record the slot's width obligation against the term, so the
    /// refusal must not assert anything about the value itself.
    /// </summary>
    [Theory]
    [InlineData("n / 1", "n: Integer")]
    [InlineData("d", "d: Decimal")]
    [InlineData("y", "y: Money")]
    public void TheRefusal_ClaimsNothingAboutTheValue(string term, string binding)
    {
        var r = Discharge($@"
module T

pure F(p: Integer): Integer
  verify ""concrete"" {{ (3) == 3 }}
  verify ""identity"" forall ({binding}) {{
    ({term}) == 3
  }}
{{
  return 3;
}}
", CompileCheckRefuses(TermForSpelling(term), "Integer"));
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Contains("no whole-number width obligation can be recorded", r.Detail,
            StringComparison.Ordinal);
        // Never a verdict on the value: `n / 1` is a whole number.
        Assert.DoesNotContain("is not a whole number", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("narrowing", r.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// The refusal must not name the WRITTEN value's type. <c>Decimal</c> and
    /// <c>Money</c> share one Z3 sort, so a type read back off the term is a
    /// guess wrong for one of them, and the term that reaches this refusal is a
    /// division, which <c>ExpressionTypes.TypeNameOf</c> leaves
    /// untyped by design — neither side can supply the name.
    /// </summary>
    [Theory]
    [InlineData("n / 1", "n: Integer")]
    [InlineData("d", "d: Decimal")]
    [InlineData("y", "y: Money")]
    public void TheRefusal_DoesNotNameTheWrittenValuesType(string term, string binding)
    {
        var r = Discharge($@"
module T

pure F(p: Integer): Integer
  verify ""concrete"" {{ (3) == 3 }}
  verify ""identity"" forall ({binding}) {{
    ({term}) == 3
  }}
{{
  return 3;
}}
", CompileCheckRefuses(TermForSpelling(term), "Integer"));
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.DoesNotContain("`Decimal`", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("`Money`", r.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// The refusal must not recommend a remedy the engine cannot honour.
    /// <c>rounded … to 0</c> is the language's only explicit integer narrowing,
    /// and <c>ProofRefusalPredicate</c> refuses every rounded division before
    /// the encoder runs — so an author following that advice lands on a second
    /// refusal, never <c>Verified</c>. The message therefore promises no
    /// outcome and points at the §4.8.8 options instead.
    /// </summary>
    [Fact]
    public void TheRefusal_DoesNotPromiseAnOutcomeTheEngineCannotReach()
    {
        var r = Discharge(Contradict("n / 1", "Integer"), compileCheckRefuses: true);

        Assert.DoesNotContain("rounded", r.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("can promise", r.Detail, StringComparison.Ordinal);
        // A refused claim is sampled (#922), so the message says what the
        // author gets instead of naming a block that no longer exists.
        Assert.Contains("sampled, not proven", r.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("conjecture", r.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// The advice the refusal gives is reachable: writing the input at the
    /// slot's declared type removes THIS refusal. What the proof then reports is
    /// the claim's own business — here the ADR-0009 overflow refusal, which is
    /// the honest answer for <c>n + n</c> over an unbounded domain.
    /// </summary>
    [Fact]
    public void TheAdviceIsReachable_WritingTheInputAtTheSlotsType_RemovesThisRefusal()
    {
        var r = Discharge(Contradict("n", "Integer"));

        Assert.DoesNotContain("not a whole number", r.Detail ?? "", StringComparison.Ordinal);
        Assert.Contains("overflow", r.Detail ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// The sibling case: a LITERAL row input carries no width of its own, so
    /// the slot's range must be seeded onto it, or the body's <c>n + 1</c>
    /// goes unchecked and misses the overflow the generated
    /// <c>checked long</c> throws on at the top of the <c>Integer</c> range.
    /// The seam must still seed, not only refuse.
    /// </summary>
    [Fact]
    public void ALiteralRowInput_IsCheckedAtTheSlotsRange()
    {
        var r = Discharge(@"
module T

pure Bump(n: Integer): Integer
  verify ""bumps"" { (1) == 2 }
  verify ""bump stays in range"" forall (n: Integer) {
    (9223372036854775807) >= 0
  }
{
  return n + 1;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
        Assert.Contains("Integer", r.Detail, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // The derived grid. Axes crossed, clean by default.
    // ------------------------------------------------------------------

    /// <summary>
    /// A term spelling, the forall binding it needs, and the two facts about it
    /// no test may re-derive: whether it is a PLAIN division (what
    /// analysis refuses in an integer slot) and whether it carries a
    /// `rounded` operator (what `ProofRefusalPredicate` refuses before the
    /// encoder runs, at every slot type).
    /// </summary>
    private readonly record struct Term(
        string Name,
        string Binding,
        string Spelling,
        bool IsPlainDivision = false,
        bool IsRounded = false);

    private static readonly Term[] Terms =
    {
        new("integer", "n: Integer", "n"),
        new("decimal", "d: Decimal", "d"),
        new("money", "y: Money", "y"),
        new("dividedInteger", "n: Integer", "n / 1", IsPlainDivision: true),
        // `rounded … to 0` is the language's explicit integer narrowing, so
        // analysis accepts it where the plain division above is refused.
        // The SMT tier does NOT refuse every spelling of it. #807 landed the
        // exact case: `rounded Floor to 0` by a positive whole literal over an
        // integer base encodes to Z3's `div`, which IS the floor for a positive
        // divisor. So the two tiers disagree on the spellings OUTSIDE that
        // accept set, and this cell carries one of them. `Ceiling` is refused
        // by mode, and the reason names the mode.
        new("roundedInteger", "n: Integer", "n / 2 rounded Ceiling to 0", IsRounded: true),
        // The other side of the same axis: the one rounded spelling the SMT
        // tier DOES discharge (#807). It is Int-sorted, so it carries a slot's
        // width obligation and follows the ordinary rule rather than the
        // rounded exception.
        new("roundedFloorInteger", "n: Integer", "n / 2 rounded Floor to 0"),
    };

    /// <summary>Slot types, one per sort family the encoder maps a scalar to.</summary>
    private static readonly string[] Slots = { "Integer", "Decimal", "Money" };

    private static bool ExpectRefusal(string termName, string slot) =>
        SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(slot)
            is SmtEncodingPolicy.SmtSort.Variants.IntSort
        && termName is "decimal" or "money" or "dividedInteger";

    public static TheoryData<string, string, string, string> Grid()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var term in Terms)
            foreach (var slot in Slots)
            {
                data.Add(term.Name, term.Binding, term.Spelling, slot);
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
  verify ""concrete"" {{ ({Lit(slot)}) == {Lit(slot)} }}
  verify ""identity"" forall ({binding}) {{
    ({term}) == {Lit(slot)}
  }}
{{
  return {Lit(slot)};
}}
", CompileCheckRefuses(TermForSpelling(term), slot));
        AssertCell(termName, slot, r);
    }

    /// <summary>
    /// Callee-argument site: the written term binds into a DIFFERENT function's
    /// parameter slot, inside the proof's <c>where</c> clause.
    /// </summary>
    [Theory]
    [MemberData(nameof(Grid))]
    public void Grid_CalleeArgument(string termName, string binding, string term, string slot)
    {
        var r = Discharge($@"
module T

pure Callee(p: {slot}): {slot}
  verify ""concrete"" {{ ({Lit(slot)}) == {Lit(slot)} }}
{{
  return p;
}}

pure Caller(m: Integer): Integer
  verify ""concrete"" {{ (3) == 3 }}
  verify ""identity"" forall ({binding}, m: Integer) where Callee({term}) == Callee({term}) {{
    (m) == m
  }}
{{
  return m;
}}
", CallArgumentRefuses(TermForSpelling(term), slot));
        AssertCell(termName, slot, r);
    }

    private static void AssertCell(string termName, string slot, ProofDischargeEngine.Result r)
    {
        // A `rounded` operator OUTSIDE #807's accept set is refused by
        // ProofRefusalPredicate BEFORE the encoder runs, so it never reaches
        // the slot rule at any slot type. That precedence is the cell's
        // content, not an exception to it. The exact spelling
        // (`roundedFloorInteger`) is inside the accept set and carries no
        // IsRounded flag, so it follows the ordinary rule below.
        if (TermNamed(termName).IsRounded)
        {
            Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
            Assert.Contains("is not encoded", r.Detail, StringComparison.Ordinal);
            Assert.Contains("carries the FLOOR division", r.Detail, StringComparison.Ordinal);
            return;
        }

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
    /// The cell that separates the tiers, stated on its own because it is the
    /// reason TRULIC2076's remedy is position-dependent: `rounded … to 0` is
    /// what analysis ASKS FOR on an executable slot, it is accepted
    /// there, and the SMT tier refuses the spellings outside #807's accept set
    /// — so offering the spelling on a forall row can trade one refusal for
    /// another. `NumericNarrowingAnalyzerTests`
    /// `.OnAClaimSurface_TheRemedyMatchesItsDischargeTier` holds the other half.
    /// <para>
    /// #807 narrowed this. `rounded Floor to 0` by a positive whole literal
    /// over an integer base now discharges, so the tiers agree on THAT
    /// spelling. `roundedInteger` carries `Ceiling`, which is still refused,
    /// and `roundedFloorInteger` carries the accepted one.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Integer")]
    [InlineData("Decimal")]
    [InlineData("Money")]
    public void ADecoratedDivision_PassesCompileCheck_AndIsRefusedByTheEncoder(string slot)
    {
        var term = TermNamed("roundedInteger");
        var r = Discharge($@"
module T

pure F(p: {slot}): {slot}
  verify ""concrete"" {{ ({Lit(slot)}) == {Lit(slot)} }}
  verify ""identity"" forall ({term.Binding}) {{
    ({term.Spelling}) == ({term.Spelling})
  }}
{{
  return p;
}}
", NarrowsIntoAnIntegerSlot(term, slot));

        // That analysis accepts it is already asserted: the false above
        // is threaded into AssertCompileCheckVerdict, which fails if the
        // program is refused. Restating it here would compare the Terms table
        // with itself.
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Contains("is not encoded", r.Detail, StringComparison.Ordinal);
        Assert.Contains("carries the FLOOR division", r.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// The two const-minting sites — forall binding and function parameter —
    /// build their term at the slot's own sort, so the refusal is unreachable
    /// there. This is a SILENCE cell: it says those sites discharge cleanly at
    /// every slot type. It does NOT gate the routing, and an outcome never
    /// could — seeding directly and seeding through the seam discharge
    /// identically.
    /// <see cref="EveryBindingSite_ReachesTheSeam_AndOnlyTheSeamSeeds"/> is what
    /// gates that.
    /// </summary>
    [Theory]
    [InlineData("Integer")]
    [InlineData("Decimal")]
    [InlineData("Money")]
    public void ConstMintedSites_DischargeCleanly_AtEverySlotType(string slot)
    {
        // `q` exercises the forall-binding site; `extra`, named by no binding,
        // exercises the function-parameter site.
        var r = Discharge($@"
module T

pure F(q: {slot}, extra: {slot}): {slot}
  verify ""concrete"" {{ ({Lit(slot)}, {Lit(slot)}) == {Lit(slot)} }}
  verify ""identity"" forall (q: {slot}) {{
    (q, q) == q
  }}
{{
  return q;
}}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    /// <summary>
    /// Neither direction implies the other: the seam being the only seeder
    /// still permits a binding site that seeds nothing, and a site count alone
    /// would not stop a second seeder appearing elsewhere. No outcome can
    /// observe either half, which is why both are read from the IL.
    /// </summary>
    [Fact]
    public void EveryBindingSite_ReachesTheSeam_AndOnlyTheSeamSeeds()
    {
        var seed = typeof(SmtExprEncoder).GetMethod(
            nameof(SmtExprEncoder.SeedIntWidth),
            BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(seed);

        // Direction 1 — the seam is the only place a slot's width is seeded.
        Assert.Equal(new[] { "BindIntoSlot" }, CallSiteCounts(seed!).Keys.ToArray());

        // Direction 2 — every binding site reaches the seam, counted so a site
        // that stops calling it is caught rather than absorbed by its siblings.
        // Two forall/parameter const sites in DischargeInternal, the row-input
        // tuple in EncodeAssertion, the callee argument in EncodeCall, and the
        // outcome questions' input const and row-input tuple in EncodeOutcomes
        // (#1276).
        var bind = typeof(SmtEncoder).GetMethod("BindIntoSlot",
            BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(bind);

        Assert.Equal(
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["DischargeInternal"] = 2,
                ["EncodeAssertion"] = 1,
                ["EncodeCall"] = 1,
                ["EncodeOutcomes"] = 2,
            },
            CallSiteCounts(bind!));
    }

    /// <summary>
    /// Every <see cref="SmtEncoder"/> method that calls <paramref name="target"/>,
    /// with how many times it does so, read from the IL.
    /// </summary>
    private static Dictionary<string, int> CallSiteCounts(MethodInfo target)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var method in typeof(SmtEncoder).GetMethods(
            BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            var n = CalledMethods(method).Count(c =>
                c.MetadataToken == target.MetadataToken && c.Module == target.Module);
            if (n > 0) counts[method.Name] = counts.TryGetValue(method.Name, out var had) ? had + n : n;
        }
        return counts;
    }

    // The methods a method calls, resolved from its IL call / callvirt operands.
    private static IEnumerable<MethodBase> CalledMethods(MethodBase method)
    {
        var body = method.GetMethodBody();
        if (body is null) yield break;
        var il = body.GetILAsByteArray() ?? Array.Empty<byte>();
        var module = method.Module;
        var typeArgs = method.DeclaringType?.GetGenericArguments();
        var methodArgs = method is MethodInfo generic ? generic.GetGenericArguments() : Type.EmptyTypes;
        foreach (var token in CallTokens(il))
        {
            MethodBase? resolved = null;
            try { resolved = module.ResolveMethod(token, typeArgs, methodArgs); }
            catch (ArgumentException) { /* vararg / generic edge — never the seed call */ }
            if (resolved is not null) yield return resolved;
        }
    }

    // Minimal IL walker: the operand tokens of every call / callvirt.
    private static IEnumerable<int> CallTokens(byte[] il)
    {
        for (var i = 0; i < il.Length;)
        {
            OpCode op;
            if (il[i] == 0xFE)
            {
                if (i + 1 >= il.Length) yield break;
                op = TwoByteOpCodes[il[i + 1]];
                i += 2;
            }
            else
            {
                op = OneByteOpCodes[il[i]];
                i += 1;
            }

            var size = OperandSize(op.OperandType, il, i);
            if (size < 0 || i + size > il.Length) yield break;
            if ((op == OpCodes.Call || op == OpCodes.Callvirt) && size == 4)
            {
                yield return BitConverter.ToInt32(il, i);
            }
            i += size;
        }
    }

    private static int OperandSize(OperandType type, byte[] il, int at) => type switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI
            or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI
            or OperandType.InlineMethod or OperandType.InlineSig or OperandType.InlineString
            or OperandType.InlineTok or OperandType.InlineType or OperandType.ShortInlineR => 4,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        // A switch carries a count followed by that many 4-byte targets.
        OperandType.InlineSwitch => at + 4 <= il.Length
            ? 4 + (BitConverter.ToInt32(il, at) * 4)
            : -1,
        _ => -1,
    };

    private static readonly OpCode[] OneByteOpCodes = BuildOpCodes(single: true);
    private static readonly OpCode[] TwoByteOpCodes = BuildOpCodes(single: false);

    private static OpCode[] BuildOpCodes(bool single)
    {
        var table = new OpCode[256];
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode op) continue;
            if (single && op.Size == 1) table[op.Value & 0xFF] = op;
            else if (!single && op.Size == 2) table[op.Value & 0xFF] = op;
        }
        return table;
    }

    // ------------------------------------------------------------------
    // Silence cells the record asked for beyond the grid.
    // ------------------------------------------------------------------

    /// <summary>
    /// An <c>if</c> merging an integer and a decimal branch is a legal numeric
    /// unification — Z3 coerces the integer side exactly — so it must stay
    /// quiet. Crossed over the POSITION axis, because a <c>where</c> clause is
    /// never emitted while a body is.
    /// </summary>
    [Fact]
    public void AnIfOverAnIntegerAndADecimal_InAWhereClause_StaysQuiet()
    {
        var r = Discharge(@"
module T

pure F(p: Decimal): Decimal
  verify ""concrete"" { (3.0) == 3.0 }
  verify ""identity"" forall (n: Integer, p: Decimal) where (if (n > 0) { n } else { p }) >= 0 {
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

pure Pick(flag: Boolean, n: Integer, d: Decimal): Decimal
  verify ""picks the decimal"" { (false, 1, 2.0) == 2.0 }
  verify ""pick is one of its inputs"" forall (flag: Boolean, n: Integer, d: Decimal) {
    (flag, n, d) == (if (flag) { n } else { d })
  }
{
  return if (flag) { n } else { d };
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    /// <summary>
    /// Decimal arithmetic that reaches no slot is not this rule's business, and
    /// must not be refused by it. <c>(n / 1) + (n / 1)</c> is legal
    /// <c>Decimal</c> arithmetic — Trulic division never truncates — so it
    /// carries no integer-overflow obligation, correctly. The claim
    /// <c>n &lt;= 2n</c> is simply false for negative <c>n</c>, so the
    /// promise-conformant outcome is a counter-example, not a refusal.
    /// </summary>
    [Fact]
    public void DecimalArithmeticReachingNoSlot_IsDisproven_NotRefused()
    {
        var r = Discharge(@"
module T

pure F(n: Integer): Integer
  verify ""concrete"" { (3) == 3 }
  verify ""twice is at or above n"" forall (n: Integer) {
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
    /// The same arithmetic in a <c>where</c> clause, where it restricts the
    /// domain rather than stating the claim. Still no slot, so still no refusal.
    /// </summary>
    [Fact]
    public void DecimalArithmeticInAWhereClause_IsNotRefused()
    {
        var r = Discharge(@"
module T

pure F(n: Integer): Integer
  verify ""concrete"" { (3) == 3 }
  verify ""identity"" forall (n: Integer) where (((n / 1) + (n / 1)) >= 0) {
    (n) == n
  }
{
  return n;
}
");
        Assert.NotEqual(ProofDischargeEngine.Outcome.Refused, r.Outcome);
    }

    // ------------------------------------------------------------------
    // The predicate itself.
    // ------------------------------------------------------------------

    /// <summary>
    /// The rule is keyed on the slot's sort FAMILY, not on a list of type
    /// names. The derived side is read from the policy, so a name added to the
    /// <c>IntSort</c> arm later joins the rule instead of slipping past it.
    /// Only the expected side is written by hand (AGENTS.md: derive one side of
    /// a comparison, not both).
    /// </summary>
    [Fact]
    public void TheIntSortFamily_IsExactlyTheNamesCarryingARuntimeWidth()
    {
        var onIntSort = SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
            .Where(n => SmtEncodingPolicy.SmtEncodingPolicyFunctions.SortFamily(n)
                is SmtEncodingPolicy.SmtSort.Variants.IntSort)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            new[] { "Date", "Duration", "Instant", "Integer", "Time" },
            onIntSort);

        // The rule this gate protects is that no name reaches IntSort without a
        // bound the encoder asserts. A name with neither seeds Unset and
        // silently falls back to the 64-bit default, which is the same
        // fail-open one step further in.
        //
        // TWO mechanisms supply a bound, and #796 added the second. The numeric
        // names carry a runtime width, seeded at the seam. The timeline names
        // carry a host range instead, asserted by `AddTemporalDomainBound`, and
        // that range is TIGHTER than the 64-bit default rather than looser: an
        // `Instant` holds about 34 times less than an `Integer`.
        //
        // `Duration` is the one name with neither, and that is correct rather
        // than an oversight. A `TimeSpan` spans the whole 64-bit tick range, so
        // the 64-bit default IS its bound and a `TemporalDomain` row would only
        // repeat it. `SmtTypeMapping.TemporalDomain` records the same reasoning.
        Assert.All(onIntSort, n =>
            Assert.True(
                SmtExprEncoder.WidthForBaseType(n) != SmtExprEncoder.IntWidth.Unset
                || SmtTypeMapping.TemporalDomain(n) is not null
                || string.Equals(n, "Duration", StringComparison.Ordinal),
                $"`{n}` reaches IntSort carrying neither a runtime width nor a host range"));
    }
}
