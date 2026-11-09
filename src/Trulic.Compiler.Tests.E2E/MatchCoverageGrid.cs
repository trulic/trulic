using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Trulic.Compiler.Analysis;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Fixture generator for the match-coverage grid, in two derived families.
/// <para>
/// The SHAPE family varies one match-arm shape over a union subject, with every
/// other variant closed by its canonical total arm. Its cells are a cross
/// product of four axes — the variant's arity, the head form, what the
/// destructured fields carry, and the guard — so a new value on any axis
/// crosses every value of the others without an edit here. The language decides
/// which crossings exist: ADR-0013 refuses a positional destructuring at arity
/// two and above, and a variant with no payload has no field to constrain.
/// <see cref="Cells"/> drops exactly those, and
/// <c>MatchCoverageAgreementGridTests</c> asserts the surviving population's
/// exact size per arity, so a crossing that stops being generated fails instead
/// of disappearing.
/// </para>
/// <para>
/// The CLOSURE family varies what a SET of arms does to one payload field: each
/// closure form crossed with whether the set closes the field or misses one
/// value. One arm alone covers nothing there, so the shape family cannot reach
/// it — every shape cell varies one arm.
/// </para>
/// <para>
/// Each cell carries what the LANGUAGE says the arm set covers, computed from
/// the axis values. The grid's other sides come from the compiler and from the
/// executed host code, so no assertion reads one accessor twice.
/// </para>
/// </summary>
internal static class MatchCoverageGrid
{
    /// <summary>A payload field: its name and its declared Trulic type.</summary>
    internal sealed record Field(string Name, string Type);

    /// <summary>A union variant of the shape family's subject, by payload arity.</summary>
    internal sealed record Variant(string Name, IReadOnlyList<Field> Fields)
    {
        public int Arity => Fields.Count;
    }

    /// <summary>How an arm names its variant.</summary>
    /// <remarks>
    /// The MEMBERSHIP is the set of AST node kinds the coverage owner
    /// discriminates in a pattern position, one spelling each; the values carry
    /// the program text the owner cannot supply.
    /// </remarks>
    [AxisClosedAgainst(
        "Trulic.Compiler.Analysis.MatchArmSubsumption.CoveredVariants",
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

        /// <summary>The variant name and a name that binds the value it
        /// matches: <c>Rect matched</c> (#1241, D16).</summary>
        Named,
    }

    /// <summary>What each destructured field carries.</summary>
    /// <remarks>
    /// No owner enumerates sub-pattern kinds: a sub-pattern parses through the
    /// whole expression grammar, so an owner asked for the population hands back
    /// every expression kind the language has.
    /// <para>
    /// These values are a READING, and the reading is not
    /// <c>MatchArmSubsumption.IsBindingSubPattern</c>'s. That predicate is
    /// <c>node is IdentifierExpr</c>. A sub-pattern that names a NULLARY
    /// VARIANT of the field's union (<c>A { P: X }</c>) reaches it qualified,
    /// because the rewriter writes the union in (#1134). The
    /// grid spells that shape in the CLOSURE family
    /// (<see cref="ClosureForm.NestedUnionBare"/>) rather than here, because it
    /// is expressible only over a union-typed field and the shape family's
    /// fields are <c>Integer</c>.
    /// </para>
    /// </remarks>
    [AxisWithNoOwner(
        "no owner enumerates sub-pattern kinds. A sub-pattern parses through the whole "
        + "expression grammar, so an owner asked for the population would hand back every "
        + "expression kind the language has. Three values are a reading of what the totality "
        + "predicate separates — a name that binds, the discard, and a literal that constrains "
        + "— and NotApplicable states the heads that carry no field at all. The reading is "
        + "incomplete on purpose: IsBindingSubPattern is `node is IdentifierExpr`, so it calls "
        + "a nullary variant name a binding, and that shape is spelled in the closure family "
        + "instead because it needs a union-typed field")]
    internal enum FieldPattern
    {
        /// <summary>A plain name, which binds every value: <c>w</c>.</summary>
        Binding,

        /// <summary>The discard, which also matches every value: <c>_</c>.</summary>
        Discard,

        /// <summary>A literal, which matches one value: <c>1</c>.</summary>
        Literal,

        /// <summary>The head carries no field, so the axis has nothing to say.</summary>
        NotApplicable,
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
    /// <remarks>
    /// A hand-written list, and the only axis of this grid that is not an enum —
    /// so <c>EnumAxisOwnershipTests</c> structurally cannot reach it, and the
    /// gate-provenance row records that. What bounds it is the language: arity
    /// is what decides which head forms and field patterns exist, and the three
    /// values are 0, 1 and "more than 1". A fourth arity adds no crossing the
    /// third does not already carry.
    /// </remarks>
    public static readonly IReadOnlyList<Variant> Variants =
    [
        new("Blank", []),
        new("Circle", [new("R", "Integer")]),
        new("Rect", [new("Width", "Integer"), new("Height", "Integer")]),
    ];

    /// <summary>
    /// The value a <see cref="FieldPattern.Literal"/> sub-pattern names, per
    /// variant. The value population below carries this value and one other for
    /// every field, so a literal arm always has a witness on both sides.
    /// </summary>
    public static long LiteralFor(Variant variant) => variant.Name == "Circle" ? 3 : 1;

    /// <summary>
    /// The value the population uses for a field that must NOT meet the
    /// literal, so an uncovered input exists whenever the arm is partial.
    /// </summary>
    public static long OtherFor(Variant variant) => LiteralFor(variant) + 1;

    internal sealed record Cell(
        Variant Variant,
        HeadForm Head,
        FieldPattern Field,
        GuardForm Guard)
    {
        public string Id => $"{Variant.Name}/{Head}/{Field}/{Guard}";

        /// <summary>
        /// What the LANGUAGE says the ARM SET covers, from the axis values. A
        /// constrained field leaves the rest of the variant open, and a guard is
        /// an arbitrary runtime predicate that may be false — unless an unguarded
        /// total arm stands beside it, which is a property of the set rather
        /// than of the guarded arm.
        /// </summary>
        public bool ArmSetCoversTheVariant =>
            Guard != GuardForm.Guarded
            && (Field != FieldPattern.Literal || Guard == GuardForm.GuardedBesideATotalArm);

        /// <summary>
        /// What the LANGUAGE says <see cref="Source"/> answers for one driven
        /// value, or null where no arm matches and the non-exhaustive path
        /// throws. Read from the axis values and the generator's own bodies: 7
        /// for the arm the cell is about, 8 for the total arm a guard may stand
        /// beside, 0 for every other variant.
        /// </summary>
        public long? Answer(string variantName, IReadOnlyList<long> payload, bool guardHolds)
        {
            if (!string.Equals(variantName, Variant.Name, StringComparison.Ordinal))
                return 0;

            var admits =
                (Field != FieldPattern.Literal || payload.All(v => v == LiteralFor(Variant)))
                && (Guard == GuardForm.None || guardHolds);

            return admits ? 7 : Guard == GuardForm.GuardedBesideATotalArm ? 8 : null;
        }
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
        if (!destructures) return field == FieldPattern.NotApplicable;
        if (field == FieldPattern.NotApplicable) return false;

        // Nothing to destructure without a payload.
        if (variant.Arity == 0) return false;

        // ADR-0013: positional construction and destructuring stop at arity one.
        return head != HeadForm.Positional || variant.Arity == 1;
    }

    /// <summary>Every expressible crossing of the shape family, in a stable order.</summary>
    public static IReadOnlyList<Cell> Cells { get; } =
        (from variant in Variants
         from head in Enum.GetValues<HeadForm>()
         from field in Enum.GetValues<FieldPattern>()
         from guard in Enum.GetValues<GuardForm>()
         where IsExpressible(variant, head, field)
         select new Cell(variant, head, field, guard)).ToArray();

    private static string SubPattern(Cell cell, Field field) => cell.Field switch
    {
        FieldPattern.Binding => field.Name.ToLowerInvariant(),
        FieldPattern.Discard => "_",
        _ => LiteralFor(cell.Variant).ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>The arm the cell is about, without its guard or its body.</summary>
    private static string PatternText(Cell cell) => cell.Head switch
    {
        HeadForm.Bare => cell.Variant.Name,
        HeadForm.Qualified => $"Shape.{cell.Variant.Name}",
        HeadForm.Named => $"{cell.Variant.Name} matched",
        HeadForm.Positional =>
            $"{cell.Variant.Name}({SubPattern(cell, cell.Variant.Fields[0])})",
        _ => $"{cell.Variant.Name} {{ "
            + string.Join(", ", cell.Variant.Fields.Select(f => $"{f.Name}: {SubPattern(cell, f)}"))
            + " }",
    };

    /// <summary>
    /// The arm that closes a variant the cell is not about — the shape every
    /// cell agrees covers, so a cell's answer is about its own arm alone.
    /// </summary>
    private static string TotalArm(Variant variant, long body) =>
        variant.Arity == 0
            ? $"{variant.Name} => {body.ToString(CultureInfo.InvariantCulture)}"
            : $"{variant.Name} {{ "
                + string.Join(", ", variant.Fields.Select(f => $"{f.Name}: {f.Name.ToLowerInvariant()}"))
                + $" }} => {body.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The module for one shape cell, subject <c>s</c> and guard input
    /// <c>k</c>. The guard reads a <c>String</c>, which the guard-cover proof of
    /// <c>trulic compile</c> cannot state, so a guarded cell stays with the
    /// coverage tables TRULIC2097 reads (#605).</summary>
    public static string Source(Cell cell)
    {
        var arms = new List<string>
        {
            "    " + PatternText(cell) + (cell.Guard == GuardForm.None ? "" : " when k == \"y\"") + " => 7",
        };
        if (cell.Guard == GuardForm.GuardedBesideATotalArm)
            arms.Add("    " + TotalArm(cell.Variant, 8));
        arms.AddRange(Variants
            .Where(v => v.Name != cell.Variant.Name)
            .Select(v => "    " + TotalArm(v, 0)));

        return "module Test.CoverageGrid\n\n"
            + "union Shape {\n"
            + string.Concat(Variants.Select(v => v.Arity == 0
                ? $"  {v.Name}\n"
                : $"  {v.Name}({string.Join(", ", v.Fields.Select(f => f.Name + ": " + f.Type))})\n"))
            + "}\n\n"
            + "pure Area(s: Shape, k: String): Integer {\n"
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
                ($"{v.Name}(literal)", v.Name, v.Fields.Select(_ => LiteralFor(v)).ToArray()),
                ($"{v.Name}(other)", v.Name, v.Fields.Select(_ => OtherFor(v)).ToArray()),
            }).ToArray();


    // -----------------------------------------------------------------------
    // The closure family: what a SET of arms does to one payload field
    // -----------------------------------------------------------------------

    /// <summary>A way a set of arms can close one payload field's domain.</summary>
    /// <remarks>
    /// The MEMBERSHIP is what <c>MatchArmSubsumption</c> can close: its two
    /// credited forms (<see cref="Boolean"/>, <see cref="Option"/>) plus the
    /// four it declines, each spelled so the decline is measured rather than
    /// assumed. The credited half is crossed against
    /// <c>MatchArmSubsumption.PayloadFieldDomain</c>, so a domain added to the
    /// owner with no cell here fails.
    /// </remarks>
    [AxisClosedAgainst(
        "Trulic.Compiler.Analysis.MatchArmSubsumption.PayloadFieldDomain",
        nameof(MatchCoverageAgreementGridTests.EveryClosureFormThisTypeNames_HasAPredicateAndCells))]
    internal enum ClosureForm
    {
        /// <summary>An unguarded <c>true</c> beside an unguarded <c>false</c>.</summary>
        Boolean,

        /// <summary>A total <c>Some</c> beside a <c>None</c>.</summary>
        Option,

        /// <summary>Three arms close two recursive <c>Option</c> layers.</summary>
        NestedOption,

        /// <summary>Every variant of a nested union, qualified: <c>Inner.X</c>.</summary>
        NestedUnionQualified,

        /// <summary>Every variant of a nested union, bare: <c>X</c>.</summary>
        NestedUnionBare,

        /// <summary>A relational pair that partitions a numeric field: <c>&gt; 0</c> and <c>&lt;= 0</c>.</summary>
        Relational,

        /// <summary>A relational pair partitions the dense Decimal host range.</summary>
        DecimalRelational,

        /// <summary>A relational pair partitions the dense, unbounded Rational domain.</summary>
        RationalRelational,

        /// <summary>The CROSS of two closed fields: four arms over two Booleans.</summary>
        Cross,

        /// <summary>An open String field closes only through the wildcard row.</summary>
        OpenString,

        /// <summary>Nested variants carry payloads but their bare heads cover each case.</summary>
        NestedUnionPayload,

        /// <summary>A generic union payload substitutes Boolean for its type parameter.</summary>
        GenericBoolean,

        /// <summary>A refined alias stays an Integer coverage column.</summary>
        RefinedInteger,

        /// <summary>A refined alias stays a Decimal coverage column.</summary>
        RefinedDecimal,

        /// <summary>A refined alias stays a Rational coverage column.</summary>
        RefinedRational,

        /// <summary>A recursive union keeps its constructors at the recursive field.</summary>
        RecursiveUnion,
    }

    /// <summary>How the constrained field's declared type reaches its domain.</summary>
    /// <remarks>
    /// The route is load-bearing because the two positions differ: a subject
    /// unwraps its alias before the match and a sub-pattern does not, so a
    /// closure the language admits through an alias is one codegen cannot
    /// lower. A fix that turns the route on must cross it against every closure
    /// form, which is what this axis buys.
    /// </remarks>
    [AxisWithNoOwner(
        "no owner enumerates the routes a declared type takes to its domain. The two values "
        + "are the distinction MatchArmSubsumption's credit rule is keyed on — the declared "
        + "name, with no alias hop — so a third route would be a change to that rule rather "
        + "than a value discovered here")]
    internal enum FieldRoute
    {
        /// <summary>The field's declared type IS the closable type.</summary>
        Direct,

        /// <summary>The field's declared type is an alias that renames it.</summary>
        ViaAlias,
    }

    /// <summary>Whether the arm set closes the field or misses one value.</summary>
    [AxisWithNoOwner(
        "the two directions every closure form must be measured in. A form measured only "
        + "closed cannot report that the rule stopped firing, and one measured only on the "
        + "near miss cannot report that it started over-firing")]
    internal enum Completeness
    {
        /// <summary>Every value of the field is written by some arm.</summary>
        Closed,

        /// <summary>One value is left out, so an input reaches the fallback.</summary>
        OneValueMissing,
    }

    internal sealed record ClosureCell(ClosureForm Form, FieldRoute Route, Completeness Completeness)
    {
        public string Id => $"{Form}/{Route}/{Completeness}";
    }

    public static IReadOnlyList<ClosureCell> ClosureCells { get; } =
        (from form in Enum.GetValues<ClosureForm>()
         from route in Enum.GetValues<FieldRoute>()
         from completeness in Enum.GetValues<Completeness>()
         select new ClosureCell(form, route, completeness)).ToArray();

    public static MatchArmSubsumption.CoverageKind DomainKindOf(ClosureForm form) => form switch
    {
        ClosureForm.OpenString => MatchArmSubsumption.CoverageKind.Open,
        ClosureForm.Boolean or ClosureForm.Cross => MatchArmSubsumption.CoverageKind.Boolean,
        ClosureForm.Relational or ClosureForm.RefinedInteger => MatchArmSubsumption.CoverageKind.Integer,
        ClosureForm.DecimalRelational or ClosureForm.RefinedDecimal => MatchArmSubsumption.CoverageKind.Decimal,
        ClosureForm.RationalRelational or ClosureForm.RefinedRational => MatchArmSubsumption.CoverageKind.Rational,
        ClosureForm.Option or ClosureForm.NestedOption => MatchArmSubsumption.CoverageKind.Option,
        _ => MatchArmSubsumption.CoverageKind.Union,
    };

    /// <summary>The type the constrained field's domain comes from.</summary>
    private static string ClosableTypeOf(ClosureForm form) => form switch
    {
        ClosureForm.Boolean or ClosureForm.Cross => "Boolean",
        ClosureForm.Option => "Option<Integer>",
        ClosureForm.NestedOption => "Option<Option<Integer>>",
        ClosureForm.DecimalRelational => "Decimal",
        ClosureForm.RationalRelational => "Rational",
        ClosureForm.Relational => "Integer",
        ClosureForm.OpenString => "String",
        ClosureForm.GenericBoolean => "Box<Boolean>",
        ClosureForm.RefinedInteger or ClosureForm.RefinedDecimal or ClosureForm.RefinedRational => "Small",
        _ => "Inner",
    };

    /// <summary>The DECLARED type of the constrained field, per route.</summary>
    private static string FieldTypeOf(ClosureCell cell) => cell switch
    {
        { Form: ClosureForm.GenericBoolean, Route: FieldRoute.ViaAlias } => "Box<Renamed>",
        { Route: FieldRoute.Direct } => ClosableTypeOf(cell.Form),
        _ => "Renamed",
    };

    /// <summary>
    /// The SECOND payload field. Every non-cross form BINDS it, so every cell
    /// exercises the "one field varies, the rest bind" condition rather than
    /// leaving that path to a single test. The cross form CONSTRAINS it, which
    /// is what makes it a cross.
    /// </summary>
    private static string SecondFieldTypeOf(ClosureForm form) =>
        form == ClosureForm.Cross ? "Boolean" : "Integer";

    /// <summary>The two sub-patterns each arm writes, in arm order.</summary>
    private static IReadOnlyList<(string Constrained, string Other)> ArmSubPatternsOf(ClosureForm form) =>
        form switch
        {
            ClosureForm.Boolean => [("true", "n"), ("false", "n")],
            ClosureForm.Option => [("Some(v)", "n"), ("None", "n")],
            ClosureForm.NestedOption => [("Some(Some(v))", "n"), ("Some(None)", "n"), ("None", "n")],
            ClosureForm.NestedUnionQualified => [("Inner.X", "n"), ("Inner.Y", "n")],
            ClosureForm.NestedUnionBare => [("X", "n"), ("Y", "n")],
            ClosureForm.Relational => [("> 0", "n"), ("<= 0", "n")],
            ClosureForm.DecimalRelational or ClosureForm.RefinedDecimal => [("> 0.0", "n"), ("<= 0.0", "n")],
            ClosureForm.RationalRelational or ClosureForm.RefinedRational => [("> 0", "n"), ("<= 0", "n")],
            ClosureForm.OpenString => [("\"<open>\"", "n"), ("\"<OPEN>\"", "n"), ("_", "n")],
            ClosureForm.NestedUnionPayload => [("A", "n"), ("B", "n")],
            ClosureForm.GenericBoolean => [("Holds(true)", "n"), ("Holds(false)", "n"), ("Empty", "n")],
            ClosureForm.RefinedInteger => [("> 0", "n"), ("<= 0", "n")],
            ClosureForm.RecursiveUnion =>
                [("Leaf", "n"), ("Node { Left: Leaf, Right: r }", "n"),
                 ("Node { Left: Node, Right: r }", "n")],
            _ => [("true", "true"), ("true", "false"), ("false", "true"), ("false", "false")],
        };

    private static int ArmsKept(ClosureCell cell) =>
        cell.Completeness == Completeness.Closed
            ? ArmSubPatternsOf(cell.Form).Count
            : ArmSubPatternsOf(cell.Form).Count - 1;

    /// <summary>The module for one closure cell.</summary>
    public static string Source(ClosureCell cell)
    {
        var subPatterns = ArmSubPatternsOf(cell.Form);
        var arms = new List<string>();
        for (var i = 0; i < ArmsKept(cell); i++)
            arms.Add($"    Payload {{ V: {subPatterns[i].Constrained}, N: {subPatterns[i].Other} }} => {i + 1}");
        arms.Add("    Other => 0");

        var alias = cell.Route == FieldRoute.ViaAlias
            ? $"type Renamed: {(cell.Form == ClosureForm.GenericBoolean ? "Boolean" : ClosableTypeOf(cell.Form))}\n\n"
            : string.Empty;

        var declarations = cell.Form switch
        {
            ClosureForm.GenericBoolean => "union Box<T> {\n  Holds(Value: T)\n  Empty\n}\n\n",
            ClosureForm.RefinedInteger => "type Small: Integer\n  check value >= -9223372036854775808 rejects OutOfRange(\"in range\")\n\n",
            ClosureForm.RefinedDecimal => "type Small: Decimal\n  check value >= -1000.0 rejects OutOfRange(\"in range\")\n\n",
            ClosureForm.RefinedRational => "type Small: Rational\n  check value >= -1000 rejects OutOfRange(\"in range\")\n\n",
            _ => string.Empty,
        };

        return "module Test.CoverageClosure\n\n"
            + (cell.Form switch
            {
                ClosureForm.NestedUnionPayload => "union Inner {\n  A(N: Integer)\n  B\n}\n\n",
                ClosureForm.RecursiveUnion =>
                    "union Inner {\n  Leaf\n  Node(Left: Inner, Right: Inner)\n}\n\n",
                _ => "union Inner {\n  X\n  Y\n}\n\n",
            })
            + declarations
            + alias
            + "union Subject {\n"
            + $"  Payload(V: {FieldTypeOf(cell)}, N: {SecondFieldTypeOf(cell.Form)})\n"
            + "  Other\n}\n\n"
            + "pure Pick(s: Subject): Integer {\n"
            + "  return match s {\n"
            + string.Join("\n", arms) + "\n"
            + "  };\n"
            + "}\n";
    }

    /// <summary>
    /// One input to a closure cell: how to build the payload, and the answer the
    /// LANGUAGE gives for it. <c>null</c> means the arm set has nothing for this
    /// value, so the emitted non-exhaustive path must throw.
    /// </summary>
    internal sealed record ClosureInput(
        string Description, string VariantName, string First, string Second, long? Answer);

    /// <summary>
    /// The inputs each closure cell is driven with: one per arm the form
    /// writes, plus <c>Other</c>. The arm the completeness axis drops turns its
    /// input's answer into "the fallback must throw", so every cell carries a
    /// witness on both sides of its own boundary.
    /// </summary>
    public static IReadOnlyList<ClosureInput> InputsFor(ClosureCell cell)
    {
        (string First, string Second)[] values = cell.Form switch
        {
            ClosureForm.Boolean => [("true", "0"), ("false", "0")],
            ClosureForm.Option => [("some", "0"), ("none", "0")],
            ClosureForm.NestedOption => [("some-some", "0"), ("some-none", "0"), ("none", "0")],
            ClosureForm.Relational => [("1", "0"), ("0", "0")],
            ClosureForm.DecimalRelational or ClosureForm.RefinedDecimal => [("1.0", "0"), ("0.0", "0")],
            ClosureForm.RationalRelational or ClosureForm.RefinedRational => [("rational-third", "0"), ("rational-negative-third", "0")],
            ClosureForm.OpenString => [("open-lower", "0"), ("open-upper", "0"), ("open-other", "0")],
            ClosureForm.NestedUnionPayload => [("A", "0"), ("B", "0")],
            ClosureForm.GenericBoolean => [("holds-true", "0"), ("holds-false", "0"), ("box-empty", "0")],
            ClosureForm.RefinedInteger => [("1", "0"), ("0", "0")],
            ClosureForm.RecursiveUnion =>
                [("tree-leaf", "0"), ("tree-node-leaf", "0"), ("tree-node-node", "0")],
            ClosureForm.Cross =>
                [("true", "true"), ("true", "false"), ("false", "true"), ("false", "false")],
            _ => [("X", "0"), ("Y", "0")],
        };

        var kept = ArmsKept(cell);
        var inputs = new List<ClosureInput>();
        for (var i = 0; i < values.Length; i++)
        {
            inputs.Add(new ClosureInput(
                $"Payload({values[i].First}, {values[i].Second})", "Payload",
                values[i].First, values[i].Second,
                i < kept ? i + 1 : null));
        }
        inputs.Add(new ClosureInput("Other", "Other", string.Empty, string.Empty, 0));
        return inputs;
    }
}
