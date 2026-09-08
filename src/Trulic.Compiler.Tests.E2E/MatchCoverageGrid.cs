using System;
using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Fixture generator for the match-coverage grid: one match-arm SHAPE over a
/// union subject, with every other variant closed by its canonical total arm.
/// <para>
/// The cells are a CROSS PRODUCT of four axes — the variant's arity, the head
/// form, what the destructured fields carry, and the guard — so a new value on
/// any axis crosses every value of the others without an edit here. The
/// language decides which crossings exist: ADR-0013 refuses a positional
/// destructuring at arity two and above, and a variant with no payload has no
/// field to constrain. <see cref="Cells"/> drops exactly those, and
/// <c>MatchCoverageAgreementGridTests</c> asserts the surviving population's
/// exact size per arity, so a crossing that stops being generated fails
/// instead of disappearing.
/// </para>
/// <para>
/// Each cell carries what the LANGUAGE says its arm covers
/// (<see cref="Cell.ArmCoversItsVariant"/>), computed from the axis values.
/// The grid's other side comes from the compiler and the executed host code,
/// so no assertion reads one accessor twice.
/// </para>
/// </summary>
internal static class MatchCoverageGrid
{
    /// <summary>A union variant of the grid's subject, by payload arity.</summary>
    internal sealed record Variant(string Name, IReadOnlyList<string> Fields)
    {
        public int Arity => Fields.Count;
    }

    /// <summary>
    /// How an arm names its variant. The MEMBERSHIP is the set of AST node
    /// kinds the coverage owner discriminates in a pattern position, one
    /// spelling each; the values carry the program text the owner cannot
    /// supply.
    /// </summary>
    [AxisClosedAgainst(
        "Trulic.Compiler.Analysis.MatchArmSubsumption.IsTotalVariantPattern",
        nameof(MatchCoverageAgreementGridTests.EveryPatternKindTheCoverageOwnerReads_IsSpelledByACell))]
    internal enum HeadForm
    {
        /// <summary>The variant name alone: <c>Rect</c>.</summary>
        Bare,

        /// <summary>Qualified by the union: <c>Shape.Rect</c>.</summary>
        Qualified,

        /// <summary>Positional destructuring: <c>Circle(r)</c>.</summary>
        Positional,

        /// <summary>Named-record destructuring: <c>Rect { Width: w }</c>.</summary>
        Braced,
    }

    /// <summary>What each destructured field carries.</summary>
    [AxisWithNoOwner(
        "no owner enumerates sub-pattern kinds. A sub-pattern parses through the whole "
        + "expression grammar, so an owner asked for the population would hand back every "
        + "expression kind the language has. These three are the classes the totality "
        + "predicate separates — a name that binds, the discard, and anything that "
        + "constrains — and the third is a reading: MatchArmSubsumption.IsBindingSubPattern "
        + "answers `not a binding` for every other form at once")]
    internal enum FieldPattern
    {
        /// <summary>A plain name, which binds every value: <c>w</c>.</summary>
        Binding,

        /// <summary>The discard, which also matches every value: <c>_</c>.</summary>
        Discard,

        /// <summary>A literal, which matches one value: <c>1</c>.</summary>
        Literal,
    }

    /// <summary>Whether the arm carries a <c>when</c> guard, and what stands beside it.</summary>
    [AxisWithNoOwner(
        "the guard is one nullable AST field, so an owner answers a Boolean and no more. "
        + "The third value is a COMPOSITION this grid writes — a guarded arm with an "
        + "unguarded total arm behind it — which is the shape that separates `a guard "
        + "covers nothing` from `a guarded arm makes the match unclosed`")]
    internal enum GuardForm
    {
        /// <summary>No guard.</summary>
        None,

        /// <summary>A guard, and nothing else for the variant.</summary>
        Guarded,

        /// <summary>A guard, with an unguarded total arm for the same variant after it.</summary>
        GuardedBesideATotalArm,
    }

    /// <summary>
    /// The subject's variants, one per arity the language distinguishes: zero
    /// fields (nothing to destructure), one field (positional stays legal), and
    /// two (ADR-0013 requires the named record).
    /// </summary>
    public static readonly IReadOnlyList<Variant> Variants =
    [
        new("Blank", []),
        new("Circle", ["R"]),
        new("Rect", ["Width", "Height"]),
    ];

    /// <summary>
    /// The value a <see cref="FieldPattern.Literal"/> sub-pattern names, per
    /// field. The value population below carries this value and one other for
    /// every field, so a literal arm always has a witness on both sides.
    /// </summary>
    public static long LiteralFor(Variant variant, string field) =>
        variant.Name == "Circle" ? 3 : 1;

    /// <summary>
    /// The value the population uses for a field that must NOT meet the
    /// literal, so an uncovered input exists whenever the arm is partial.
    /// </summary>
    public static long OtherFor(Variant variant, string field) =>
        LiteralFor(variant, field) + 1;

    internal sealed record Cell(
        Variant Variant,
        HeadForm Head,
        FieldPattern Field,
        GuardForm Guard)
    {
        public string Id =>
            $"{Variant.Name}/{Head}/{Field}/{Guard}";

        /// <summary>
        /// What the LANGUAGE says the arm set covers, from the axis values. A
        /// constrained field leaves the rest of the variant open, and a guard
        /// is an arbitrary runtime predicate that may be false — unless an
        /// unguarded total arm stands beside it.
        /// </summary>
        public bool ArmCoversItsVariant =>
            Guard != GuardForm.Guarded
            && (Field != FieldPattern.Literal || Guard == GuardForm.GuardedBesideATotalArm);
    }

    /// <summary>
    /// Whether the language can express this crossing at all. A decline here is
    /// a rule of the language, named in the caller's summary, never a cell
    /// dropped because it fails.
    /// </summary>
    private static bool IsExpressible(Variant variant, HeadForm head, FieldPattern field)
    {
        var destructures = head is HeadForm.Positional or HeadForm.Braced;

        // A head that names the variant and nothing else has no field to carry
        // a sub-pattern, so the field axis has exactly one value there.
        if (!destructures) return field == FieldPattern.Binding;

        // Nothing to destructure without a payload.
        if (variant.Arity == 0) return false;

        // ADR-0013: positional construction and destructuring stop at arity one.
        return head != HeadForm.Positional || variant.Arity == 1;
    }

    /// <summary>Every expressible crossing, in a stable order.</summary>
    public static IReadOnlyList<Cell> Cells { get; } =
        (from variant in Variants
         from head in Enum.GetValues<HeadForm>()
         from field in Enum.GetValues<FieldPattern>()
         from guard in Enum.GetValues<GuardForm>()
         where IsExpressible(variant, head, field)
         select new Cell(variant, head, field, guard)).ToArray();

    private static string SubPattern(Cell cell, string field) => cell.Field switch
    {
        FieldPattern.Binding => field.ToLowerInvariant(),
        FieldPattern.Discard => "_",
        _ => LiteralFor(cell.Variant, field).ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>The arm the cell is about, without its guard or its body.</summary>
    private static string PatternText(Cell cell) => cell.Head switch
    {
        HeadForm.Bare => cell.Variant.Name,
        HeadForm.Qualified => $"Shape.{cell.Variant.Name}",
        HeadForm.Positional =>
            $"{cell.Variant.Name}({SubPattern(cell, cell.Variant.Fields[0])})",
        _ => $"{cell.Variant.Name} {{ "
            + string.Join(", ", cell.Variant.Fields.Select(f => $"{f}: {SubPattern(cell, f)}"))
            + " }",
    };

    /// <summary>
    /// The arm that closes a variant the cell is not about — the shape every
    /// cell agrees covers, so a cell's answer is about its own arm alone.
    /// </summary>
    private static string TotalArm(Variant variant, long body) =>
        variant.Arity == 0
            ? $"{variant.Name} => {body.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
            : $"{variant.Name} {{ "
                + string.Join(", ", variant.Fields.Select(f => $"{f}: {f.ToLowerInvariant()}"))
                + $" }} => {body.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>The module for one cell, subject <c>s</c> and guard input <c>k</c>.</summary>
    public static string Source(Cell cell)
    {
        var arms = new List<string> { "    " + PatternText(cell) + (cell.Guard == GuardForm.None ? "" : " when k > 0") + " => 7" };
        if (cell.Guard == GuardForm.GuardedBesideATotalArm)
            arms.Add("    " + TotalArm(cell.Variant, 8));
        arms.AddRange(Variants
            .Where(v => v.Name != cell.Variant.Name)
            .Select(v => "    " + TotalArm(v, 0)));

        return "module Test.CoverageGrid\n\n"
            + "union Shape {\n"
            + string.Concat(Variants.Select(v => v.Arity == 0
                ? $"  {v.Name}\n"
                : $"  {v.Name}({string.Join(", ", v.Fields.Select(f => f + ": Integer"))})\n"))
            + "}\n\n"
            + "pure Area(s: Shape, k: Integer): Integer {\n"
            + "  return match s {\n"
            + string.Join("\n", arms) + "\n"
            + "  };\n"
            + "}\n";
    }

    /// <summary>
    /// The values the emitted function is driven with: for every variant, the
    /// payload a literal sub-pattern names and one that it does not. A partial
    /// arm therefore always has an uncovered witness in the population, which
    /// is what lets the run-time side of the grid disagree with the check side.
    /// </summary>
    public static IReadOnlyList<(string Description, string VariantName, long[] Payload)> ValuePopulation { get; } =
        Variants.SelectMany(v => v.Arity == 0
            ? new (string Description, string VariantName, long[] Payload)[]
            {
                (v.Name, v.Name, []),
            }
            : new (string Description, string VariantName, long[] Payload)[]
            {
                ($"{v.Name}(literal)", v.Name, v.Fields.Select(f => LiteralFor(v, f)).ToArray()),
                ($"{v.Name}(other)", v.Name, v.Fields.Select(f => OtherFor(v, f)).ToArray()),
            }).ToArray();
}
