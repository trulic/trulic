using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The TARGET-TYPE RESOLUTION matrix for TRULIC2099 (#612).
///
/// <para>Rounds 5–12 of PR #624's review each found one more way for a single
/// capability to fail — "turn the declared type of a value POSITION into a
/// variant domain": container elements, indexed paths, constructed bases,
/// alias targets, selective imports, generic parameters, cross-module aliases,
/// a same-named declaration elsewhere in the analysis set, a deep path through
/// a dependency-private type. That is one capability sampled nine times, not
/// nine bugs. This file closes the family the same way
/// <c>BlockReturnSemantics.ReturnedExpressions</c> closed block lowering and
/// <c>EmitterCoercionTableTests</c> closed the coercion table: by enumerating
/// the axes as a CROSS PRODUCT and asserting every cell.</para>
///
/// <para>Four of those rounds were a missing axis VALUE rather than a missing
/// axis, which a coverage gate over the declared axes cannot detect. Each axis
/// is therefore also asserted as a DEFENDED ENUMERATION — its values listed
/// with the dimensions they span and every exclusion named — in
/// <see cref="TypeShapeAxis_IsADefendedEnumeration"/>,
/// <see cref="PositionAxis_IsADefendedEnumeration"/> and
/// <see cref="VisibilityAxis_IsADefendedEnumeration"/>, and no value may be
/// inert (see the anti-vacuity gate in
/// <see cref="Matrix_CoversTheFullCrossProduct_WithNoSilentOmissions"/>).</para>
///
/// <para>A condition that BELONGS to an axis but cannot be a cell — because
/// no legal twin exists for it — is named in that axis's defence test with the
/// dedicated test that pins it instead, so "not a cell" stays a decision with
/// evidence rather than an omission.</para>
///
/// <para>Axes: <b>position</b> (where a value meets a declared type) ×
/// <b>type shape</b> (how that declared type is written) × <b>visibility</b>
/// (where the type is declared relative to the code). Each live cell asserts
/// RESOLVE (a foreign variant is refused with TRULIC2099) or DECLINE (with a
/// reason that is true today), and every cell's LEGAL twin must analyse clean
/// and compile through <c>CodeGenPipeline.EmitProject</c> — so a resolving
/// cell is a true replacement and a declining cell is never hiding an
/// over-fire. Combinations the language cannot express are recorded
/// <see cref="Verdict.NotApplicable"/> WITH the evidence, never omitted.</para>
/// </summary>
public class TargetTypeResolutionMatrixTests
{
    private enum Verdict
    {
        /// <summary>A foreign variant here must be refused with TRULIC2099.</summary>
        Resolves,

        /// <summary>The declared type cannot be turned into a variant domain
        /// here; the rule stays silent. The reason must be true TODAY.</summary>
        Declines,

        /// <summary>The combination cannot be written in the language. The
        /// reason records the evidence (a parse error, a missing syntax).</summary>
        NotApplicable,

        /// <summary>Resolution here is correct — a foreign variant IS refused —
        /// but the cell's LEGAL twin does not compile because of a defect
        /// outside this rule. Baselined against a filed issue so the cell is
        /// recorded rather than dropped, and so the day that issue is fixed
        /// the twin gate flags it as newly-passing.</summary>
        ResolvesButLegalTwinIsBroken,
    }

    private sealed record Cell(
        string Position,
        string TypeShape,
        string Visibility,
        Verdict Verdict,
        string Reason,
        IReadOnlyList<(string Name, string Source)>? Foreign = null,
        IReadOnlyList<(string Name, string Source)>? Legal = null);

    // ---------------------------------------------------------------------
    // Source builders. A cell's module set is built from three ingredients:
    // the DECLARATIONS the type shape needs, the POSITION's skeleton, and the
    // VISIBILITY split (one module, or a lib + consumer with a full or
    // type-excluding selective import).
    // ---------------------------------------------------------------------

    private const string Unions = """
        union Status {
          Draft
          Active
        }

        union Other {
          Nix
        }
        """;

    /// <summary>Declarations a type shape adds, and the declared-type spelling
    /// plus legal / foreign values it produces.</summary>
    private sealed record Shape(string Name, string Decls, string Type, string Legal, string Foreign);

    private static readonly Shape DirectUnion =
        new("direct-union", "", "Status", "Status.Draft", "Other.Nix");

    private static readonly Shape AliasToUnion =
        new("alias-to-union", "type SA: Status", "SA", "Status.Draft", "Other.Nix");

    private static readonly Shape AliasChain =
        new("alias-to-alias-to-union", "type SA: Status\ntype SB: SA", "SB", "Status.Draft", "Other.Nix");

    private static readonly Shape ContainerElement =
        new("container-element", "", "List<Status>", "[Status.Draft]", "[Other.Nix]");

    private static readonly Shape GenericParam =
        new("generic-type-parameter", "shape Box<T> {\n  Value: T\n}", "Box<Status>", "Status.Draft", "Other.Nix");

    // ---- Round-9 additions. ----
    // The axis previously carried only shapes whose chain ends in a UNION plus
    // a bare container, so "typed by an alias whose chain ends in a CONTAINER"
    // was not a cell anywhere — and that is exactly the shape round 9's leak
    // lived in. The coverage gate proves the cross product of the DECLARED
    // axes is complete; it cannot tell you an axis is missing a VALUE, so the
    // values are enumerated deliberately below and defended in
    // <see cref="TypeShapeAxis_IsADefendedEnumeration"/>.

    private static readonly Shape AliasToContainer =
        new("alias-to-container", "type Amounts: List<Status>", "Amounts", "[Status.Draft]", "[Other.Nix]");

    private static readonly Shape AliasChainToContainer =
        new("alias-to-alias-to-container", "type Amounts: List<Status>\ntype MoreAmounts: Amounts",
            "MoreAmounts", "[Status.Draft]", "[Other.Nix]");

    private static readonly Shape ContainerOfAlias =
        new("container-of-alias", "type SA: Status", "List<SA>", "[Status.Draft]", "[Other.Nix]");

    private static readonly Shape AliasToContainerOfAlias =
        new("alias-to-container-of-alias", "type SA: Status\ntype Elems: List<SA>",
            "Elems", "[Status.Draft]", "[Other.Nix]");

    private static readonly Shape NestedContainer =
        new("nested-container", "", "Option<List<Status>>", "Some([Status.Draft])", "Some([Other.Nix])");

    private static readonly Shape[] AllShapes =
    [
        DirectUnion, AliasToUnion, AliasChain, ContainerElement, GenericParam,
        AliasToContainer, AliasChainToContainer, ContainerOfAlias, AliasToContainerOfAlias,
        NestedContainer,
    ];

    private const string SameModule = "same-module";
    private const string FullImport = "full-import";
    private const string SelectiveImport = "selective-import-excluding-type";

    // ---- Round-10 addition. ----
    // The axis distinguished only WHERE the declared type lives relative to the
    // code. It could not express the case round 10's leak lived in: the type is
    // hidden by a selective import AND an unrelated module in the analysis set
    // declares the same NAME. Round 8's global name-only fallback went
    // undecidable there and the rule fell silent on a program that still could
    // not build. Defended in <see cref="VisibilityAxis_IsADefendedEnumeration"/>.
    private const string CompetingImport = "selective-import-with-a-competing-declaration";

    private static readonly string[] AllVisibilities =
        [SameModule, FullImport, SelectiveImport, CompetingImport];

    /// <summary>Visibilities where the consumer's own scope cannot name the
    /// declared type — the cases whose resolution must happen in the DECLARING
    /// module. They share every structural rule; they differ only in whether a
    /// rival declaration of the same name exists elsewhere.</summary>
    private static bool HidesTheType(string visibility) =>
        visibility is SelectiveImport or CompetingImport;

    // ---- Round-10 additions to the POSITION axis. ----
    // The axis carried the positions reached through the code-root walk plus
    // the three declaration surfaces the walk cannot see, but omitted the three
    // TRANSITION / PROJECTION surfaces the rule also checks. They are positions
    // by the same definition as the rest — a value meeting a declared type —
    // so they are cells, not footnotes.
    private static readonly string[] AllPositions =
    [
        "return", "call-argument", "construct-field", "payload-field", "annotated-let",
        "with-update", "indexed-with-update", "verify-input", "example-field",
        "projection-init", "container-element-of-return",
        "transition-arrow-with-update", "transition-verify-input", "projection-verify-event",
        // ---- Round-12 addition. ----
        // Every position above writes a ONE-segment path. A deep path
        // (`o with { In.V: … }`) steps through an intermediate type that may be
        // private to the dependency, and the origin has to survive the hop —
        // which is exactly where round 12's third leak lived.
        "nested-with-update",
    ];

    /// <summary>Positions written INSIDE the module that declares the type they
    /// answer to — an example block, a projection's init / verify, a transition
    /// arrow. There is no consumer module to vary, so the visibility axis is
    /// structurally same-module for them.</summary>
    private static bool IsDeclarationInternal(string position) =>
        position is "example-field" or "projection-init" or "verify-input"
            or "transition-arrow-with-update" or "transition-verify-input"
            or "projection-verify-event";

    // ---------------------------------------------------------------------
    // The matrix.
    // ---------------------------------------------------------------------

    private static IEnumerable<Cell> Matrix()
    {
        foreach (var position in AllPositions)
            foreach (var shape in AllShapes)
                foreach (var visibility in AllVisibilities)
                    yield return BuildCell(position, shape, visibility);
    }

    private static Cell BuildCell(string position, Shape shape, string visibility)
    {
        // ---- Structural exclusions, each with its evidence. ----

        // A generic type parameter is only instantiated where a GENERIC
        // declaration's field is assigned; the other positions name a concrete
        // type directly and have no `T` to substitute.
        if (shape.Name == GenericParam.Name
            && position is not ("construct-field" or "with-update"))
        {
            var why = position == "annotated-let"
                ? "an annotated `let` of a generic type checks its INITIALIZER, which is a "
                  + "construction — the same cell as construct-field x generic-type-parameter"
                : "a type parameter is instantiated only where a generic declaration's field is "
                  + "assigned; this position names a concrete type and has no `T` to substitute";
            return new Cell(position, shape.Name, visibility, Verdict.NotApplicable, why);
        }

        if (shape.Name == GenericParam.Name && visibility != SameModule)
        {
            return new Cell(position, shape.Name, visibility, Verdict.NotApplicable,
                "the generic declaration must be nameable to write `Box<Status>`, so this axis is "
                + "exercised same-module; the import axis is covered by the non-generic shapes");
        }

        // Every container-family shape is already a container, so wrapping it
        // in the container POSITION is the same cell twice.
        if (IsContainerShape(shape) && position == "container-element-of-return")
        {
            return new Cell(position, shape.Name, visibility, Verdict.NotApplicable,
                "the container position IS this shape — the same cell as "
                + "container-element-of-return × direct-union");
        }

        // A payload field of a GENERIC union cannot be written: `Wrap<Status>.Boxed(…)`
        // does not parse (verified, PR #624 review round 7).
        if (position == "payload-field" && shape.Name == GenericParam.Name)
        {
            return new Cell(position, shape.Name, visibility, Verdict.NotApplicable,
                "a generic union's variant cannot be applied with type arguments — "
                + "`Wrap<Status>.Boxed(…)` fails to parse (`expected an expression, found '.'`)");
        }

        // Positions whose declared type is written by the CODE UNDER TEST must
        // be able to NAME the type, so a selective import that excludes it is
        // not expressible. Only positions whose declared type is written in the
        // OTHER module (an imported function's parameter, an imported shape's
        // field, an imported projection's event union) carry that visibility.
        var typeWrittenByDependency = position is "call-argument" or "construct-field"
            or "payload-field" or "with-update" or "indexed-with-update" or "nested-with-update";
        if (HidesTheType(visibility) && !typeWrittenByDependency)
        {
            return new Cell(position, shape.Name, visibility, Verdict.NotApplicable,
                "the code under test names this declared type itself, so it must import it — "
                + "a selective import that excludes the name cannot express this position");
        }

        // Positions written inside the declaring module have no consumer module
        // to vary — a verify row sits beside the function it verifies, an
        // example block / projection init / transition arrow inside the
        // declaration itself.
        if (IsDeclarationInternal(position) && visibility != SameModule)
        {
            return new Cell(position, shape.Name, visibility, Verdict.NotApplicable,
                "this position is written inside the declaring module itself, so its declared "
                + "type is always same-module — there is no consumer to import it");
        }

        // A projection's event union is written as a UNION NAME in the `handles`
        // clause. A container, a nested container, or a generic instantiation is
        // not an event-union spelling at all.
        if (position == "projection-verify-event"
            && (IsContainerShape(shape) || shape.Name == GenericParam.Name))
        {
            return new Cell(position, shape.Name, visibility, Verdict.NotApplicable,
                "a projection `handles` a union by name; a container / generic instantiation is "
                + "not an event-union spelling, so this combination cannot be written");
        }

        // An `Option` is not indexable — there is no `V[0]` to write — so the
        // nested-container shape (Option<List<T>>) has no indexed cell.
        if (position == "indexed-with-update" && shape.Name == NestedContainer.Name)
        {
            return new Cell(position, shape.Name, visibility, Verdict.NotApplicable,
                "the outer container is an `Option`, which has no index — an indexed write "
                + "requires a List (or Map) at the indexed segment");
        }

        // Indexed with-updates need a container-typed field.
        if (position == "indexed-with-update" && !IsContainerShape(shape))
        {
            return new Cell(position, shape.Name, visibility, Verdict.NotApplicable,
                "an indexed path requires a container-typed field; this shape declares a scalar "
                + "union type with nothing to index");
        }

        // ---- Live cells. ----
        var (foreign, legal) = BuildSources(position, shape, visibility);

        // #630: a TWO-hop alias chain over a union does not accept that
        // union's variants in the emitted C#, while the one-hop chain compiles
        // everywhere. TRULIC2099's own resolution is correct here (it follows
        // the chain to full depth and refuses only genuinely foreign
        // variants); the legal twin is broken by alias-chain LOWERING, so the
        // cell is baselined against that issue rather than dropped or
        // re-recorded as a decline.
        // <para>#645 writes the chain's hops out inside `EmitCoerced`, which
        // closes the cells satisfying BOTH of its preconditions: the position
        // coerces its value to a declared target type, and the chain is
        // declared in the emitting module, the only scope where writing a hop's
        // simple name is guaranteed to denote that hop. Two axes, and the cell
        // is broken when either fails — the positions that never route through
        // `EmitCoerced` (the same set #631 names) and every IMPORTED chain,
        // whose intermediate hops need the identity-keyed index's per-hop
        // owners. A call ARGUMENT joined the coercing set when call arguments
        // started routing through `EmitCoerced` against the callee's declared
        // parameter type (#638 review — the same change that fixed the
        // Int32-list width regression), which promoted its same-module chain
        // cells to live.</para>
        var coercesToTarget = position is not ("payload-field" or "with-update"
            or "indexed-with-update" or "transition-arrow-with-update"
            or "projection-verify-event" or "nested-with-update");
        if ((shape.Name == AliasChain.Name || shape.Name == AliasChainToContainer.Name)
            && !(coercesToTarget && visibility == "same-module"))
        {
            return new Cell(position, shape.Name, visibility, Verdict.ResolvesButLegalTwinIsBroken,
                "#630 — a two-hop alias chain's legal twin emits CS0029 / CS1503 / CS1061 where "
                + "the position does not coerce to the declared target type, or the chain is "
                + "imported; resolution itself is correct and the foreign variant is still refused",
                foreign, legal);
        }

        // #631: an aliased ELEMENT type loses its conversion in the positions
        // that do not route through EmitCoerced (payload field, with-update),
        // while return / annotated-let compile. Resolution is correct in all
        // of them — the foreign element is refused — so the cells are recorded
        // against the emit defect. A call ARGUMENT left this set when call
        // arguments started routing through EmitCoerced against the callee's
        // declared parameter type (#638 review): the targeted List path pins
        // the aliased element type, and the cell compiles at every visibility.
        if (shape.Name == ContainerOfAlias.Name
            && position is "payload-field" or "with-update"
                or "transition-arrow-with-update" or "nested-with-update")
        {
            return new Cell(position, shape.Name, visibility, Verdict.ResolvesButLegalTwinIsBroken,
                "#631 — a container of aliased elements loses the element conversion in this "
                + "position (CS1503 / CS0029); resolution is correct and the foreign element "
                + "is still refused",
                foreign, legal);
        }

        // #632: a projection's `handles` clause naming an ALIAS emits handler
        // dispatch through `SA.Variants.<Case>`, and the alias wrapper carries
        // no nested `Variants` (CS0426). Found by adding the projection-verify
        // position in round 10. Resolution is correct — a foreign event is
        // still refused — so the cell is baselined against the emit defect.
        if (position == "projection-verify-event" && shape.Name == AliasToUnion.Name)
        {
            return new Cell(position, shape.Name, visibility, Verdict.ResolvesButLegalTwinIsBroken,
                "#632 — a projection over an aliased event union emits CS0426 (`Variants` does "
                + "not exist on the alias wrapper); resolution is correct and the foreign event "
                + "is still refused",
                foreign, legal);
        }

        // #631: an ALIASED container emits a wrapper that does not forward the
        // underlying container's members, so an indexed write has no SetItem
        // to call — again while resolution itself is correct.
        if (shape.Name == AliasToContainer.Name && position == "indexed-with-update")
        {
            return new Cell(position, shape.Name, visibility, Verdict.ResolvesButLegalTwinIsBroken,
                "#631 — an aliased container's wrapper does not forward SetItem, so an indexed "
                + "write emits CS1061; resolution is correct and the foreign element is still "
                + "refused",
                foreign, legal);
        }

        // An alias over a container OF AN ALIAS is the same alias-lowering
        // defect one shape further on: the one-hop alias resolves, but the
        // emitted element conversion is missing, so the LEGAL twin fails while
        // the foreign one is correctly refused (round 9 evidence on #630).
        if (shape.Name == AliasToContainerOfAlias.Name)
        {
            return new Cell(position, shape.Name, visibility, Verdict.ResolvesButLegalTwinIsBroken,
                "#630 — an alias over a container of aliases emits CS0029 for the base union's "
                + "elements; resolution is correct and the foreign element is still refused",
                foreign, legal);
        }

        // Declines that are TRUE TODAY, each recorded with its reason.
        if (position == "with-update" && shape.Name == GenericParam.Name)
        {
            return new Cell(position, shape.Name, visibility, Verdict.Declines,
                "a `with` base types through the binder's scope, which maps a binding to a type "
                + "NAME and carries no type ARGUMENTS, so the field resolves to the "
                + "uninstantiated `T` (closing it means widening the binder's scope model)",
                foreign, legal);
        }

        return new Cell(position, shape.Name, visibility, Verdict.Resolves,
            "the declared type resolves to a variant domain", foreign, legal);
    }

    /// <summary>Builds the (foreign, legal) module sets for a live cell.</summary>
    private static (IReadOnlyList<(string, string)> Foreign, IReadOnlyList<(string, string)> Legal)
        BuildSources(string position, Shape shape, string visibility)
    {
        static string Body(string position, Shape shape, string value) => position switch
        {
            "return" => $$"""
                pure F(flag: Boolean): {{shape.Type}} {
                  return {{value}};
                }
                """,
            "annotated-let" => $$"""
                pure F(flag: Boolean): Integer {
                  let x: {{shape.Type}} = {{value}};
                  return 1;
                }
                """,
            "container-element-of-return" => $$"""
                pure F(flag: Boolean): List<{{shape.Type}}> {
                  return [{{value}}];
                }
                """,
            _ => throw new InvalidOperationException($"no local body for {position}"),
        };

        // Positions expressed entirely in one module.
        if (position is "return" or "annotated-let" or "container-element-of-return")
        {
            var decls = $"{Unions}\n\n{shape.Decls}".TrimEnd();
            if (visibility == SameModule)
            {
                return (
                    [("Cell.trulic", $"module Matrix.Cell\n\n{decls}\n\n{Body(position, shape, shape.Foreign)}")],
                    [("Cell.trulic", $"module Matrix.Cell\n\n{decls}\n\n{Body(position, shape, shape.Legal)}")]);
            }

            // full-import: the union (and any alias) live in the lib.
            var lib = $"module Matrix.Lib\n\n{Unions}\n\n{shape.Decls}".TrimEnd();
            var imported = string.Join(", ", new[] { "Status", "Other" }.Concat(DeclaredNames(shape)));
            return (
                [("Lib.trulic", lib),
                 ("Cell.trulic", $"module Matrix.Cell\n\nimport Matrix.Lib {{ {imported} }}\n\n{Body(position, shape, shape.Foreign)}")],
                [("Lib.trulic", lib),
                 ("Cell.trulic", $"module Matrix.Cell\n\nimport Matrix.Lib {{ {imported} }}\n\n{Body(position, shape, shape.Legal)}")]);
        }

        return BuildDependencySources(position, shape, visibility);
    }

    /// <summary>Positions whose declared type is written by a DEPENDENCY —
    /// an imported function's parameter, a shape's field, a projection's event
    /// union — which is where the visibility axis becomes observable.</summary>
    private static (IReadOnlyList<(string, string)> Foreign, IReadOnlyList<(string, string)> Legal)
        BuildDependencySources(string position, Shape shape, string visibility)
    {
        // The GENERIC shape's positions are written against the generic
        // declaration itself: the field being assigned IS the instantiated
        // type parameter, which is the whole point of the axis.
        if (shape.Name == GenericParam.Name)
        {
            string GenericModule(string value)
            {
                var use = position == "construct-field"
                    ? $"pure F(flag: Boolean): Box<Status> {{\n  return Box<Status> {{ Value: {value} }};\n}}"
                    : $"pure F(b: Box<Status>): Box<Status> {{\n  return b with {{ Value: {value} }};\n}}";
                return $"module Matrix.Cell\n\n{Unions}\n\n{shape.Decls}\n\n{use}";
            }

            return ([("Cell.trulic", GenericModule(shape.Foreign))],
                    [("Cell.trulic", GenericModule(shape.Legal))]);
        }

        // ---- Positions written inside the declaring module (round 10). ----
        if (position is "transition-arrow-with-update" or "transition-verify-input"
            or "projection-verify-event")
        {
            return BuildDeclarationInternalSources(position, shape);
        }

        // The declarations the dependency owns.
        var declBody = position switch
        {
            "call-argument" or "verify-input" => $"pure Take(s: {shape.Type}): Integer {{\n  return 1;\n}}",
            "construct-field" or "with-update" => $"shape Holder {{\n  V: {shape.Type}\n}}",
            "indexed-with-update" => $"shape Holder {{\n  V: {shape.Type}\n}}",
            "nested-with-update" =>
                $"shape Inner {{\n  V: {shape.Type}\n}}\n\nshape Outer {{\n  In: Inner\n}}",
            "payload-field" => $"union Wrap {{\n  Boxed(Inner: {shape.Type})\n}}",
            "example-field" => $"shape Holder {{\n  V: {shape.Type}\n\n  example Start {{\n    V: {{VALUE}}\n  }}\n}}",
            "projection-init" => $"shape Counter {{\n  Latest: {shape.Type}\n}}\n\nprojection Counter handles Status {{\n  init {{\n    Latest: {{VALUE}},\n  }}\n\n  when Draft(e) {{\n    return state;\n  }}\n\n  when Active(e) {{\n    return state;\n  }}\n}}",
            _ => throw new InvalidOperationException($"no dependency decl for {position}"),
        };

        // `[Status.Draft]` is the container spelling; an element position wants
        // its single element.
        static string ElementValue(string value) =>
            value.StartsWith('[') && value.EndsWith(']')
                ? value[1..^1]
                : value;

        string Use(string value) => position switch
        {
            "call-argument" => $"pure F(flag: Boolean): Integer {{\n  return Take({value});\n}}",
            "verify-input" => $"pure F(flag: Boolean): Integer\n  verify \"smoke\" {{\n    ({value}) is 1\n  }}\n{{\n  return 1;\n}}",
            "construct-field" => $"pure F(flag: Boolean): Holder {{\n  return Holder {{ V: {value} }};\n}}",
            "with-update" => $"pure F(h: Holder): Holder {{\n  return h with {{ V: {value} }};\n}}",
            // An indexed path writes ONE ELEMENT, so the value is an element of
            // the container, not the container itself.
            "indexed-with-update" => $"pure F(h: Holder): Holder {{\n  return h with {{ V[0]: {ElementValue(value)} }};\n}}",
            "payload-field" => $"pure F(flag: Boolean): Wrap {{\n  return Wrap.Boxed({value});\n}}",
            "nested-with-update" => $"pure F(o: Outer): Outer {{\n  return o with {{ In.V: {value} }};\n}}",
            _ => "",
        };


        if (position is "example-field" or "projection-init")
        {
            // Written inside the declaring module: one module, value inlined.
            string Module(string value) =>
                $"module Matrix.Cell\n\n{Unions}\n\n{shape.Decls}\n\n{declBody.Replace("{VALUE}", value, StringComparison.Ordinal)}"
                    .Replace("\n\n\n", "\n\n", StringComparison.Ordinal);
            return ([("Cell.trulic", Module(shape.Foreign))], [("Cell.trulic", Module(shape.Legal))]);
        }

        if (position == "verify-input")
        {
            // The row IS the position: its input is the value under test.
            string Module(string value) =>
                ($"module Matrix.Cell\n\n{Unions}\n\n{shape.Decls}\n\n"
                 + $"pure Take(s: {shape.Type}): Integer\n  verify \"row\" {{\n    ({value}) is 1\n  }}\n{{\n  return 1;\n}}")
                    .Replace("\n\n\n", "\n\n", StringComparison.Ordinal);
            return ([("Cell.trulic", Module(shape.Foreign))], [("Cell.trulic", Module(shape.Legal))]);
        }

        if (visibility == SameModule)
        {
            string Module(string value) =>
                $"module Matrix.Cell\n\n{Unions}\n\n{shape.Decls}\n\n{declBody}\n\n{Use(value)}"
                    .Replace("\n\n\n", "\n\n", StringComparison.Ordinal);
            return ([("Cell.trulic", Module(shape.Foreign))], [("Cell.trulic", Module(shape.Legal))]);
        }

        // The dependency (and the type it names) live in the lib module.
        var lib = $"module Matrix.Lib\n\n{Unions}\n\n{shape.Decls}\n\n{declBody}"
            .Replace("\n\n\n", "\n\n", StringComparison.Ordinal);
        var exported = position switch
        {
            "call-argument" or "verify-input" => "Take",
            "payload-field" => "Wrap",
            // The INTERMEDIATE type stays unexported on purpose: the deep path
            // has to keep resolving in the library after hop 1.
            "nested-with-update" => "Outer",
            _ => "Holder",
        };
        // FULL import also selects the type names; SELECTIVE deliberately omits
        // them — the case where the consumer's symbol table cannot see the
        // declared type at all.
        var declaredByShape = DeclaredNames(shape).ToList();
        var selected = visibility == FullImport
            ? string.Join(", ", new[] { exported, "Status", "Other" }.Concat(declaredByShape))
            : $"{exported}, Status, Other";

        string Consumer(string value) =>
            $"module Matrix.Cell\n\nimport Matrix.Lib {{ {selected} }}\n\n{Use(value)}";

        // The COMPETING visibility adds a module nobody imports that re-declares
        // every name the dependency's type is written with. It changes nothing
        // about what the program means — and must therefore change nothing about
        // the verdict.
        if (visibility == CompetingImport)
        {
            var rival = RivalModule(shape);
            return (
                [("Lib.trulic", lib), ("Rival.trulic", rival), ("Cell.trulic", Consumer(shape.Foreign))],
                [("Lib.trulic", lib), ("Rival.trulic", rival), ("Cell.trulic", Consumer(shape.Legal))]);
        }

        return (
            [("Lib.trulic", lib), ("Cell.trulic", Consumer(shape.Foreign))],
            [("Lib.trulic", lib), ("Cell.trulic", Consumer(shape.Legal))]);
    }

    /// <summary>A module imported by NOBODY that re-declares the union and every
    /// alias name the shape under test introduces, over an unrelated union. It
    /// is the competitor a global, name-only cross-module index cannot tell
    /// apart from the real declaration (PR #624 review, round 10).</summary>
    private static string RivalModule(Shape shape)
    {
        var rival = new StringBuilder(
            "module Matrix.Rival\n\nunion Status {\n  Zip\n}\n\nunion Other {\n  Zap\n}");
        foreach (var name in DeclaredNames(shape))
            rival.Append("\n\ntype ").Append(name).Append(": Status");
        return rival.ToString();
    }

    /// <summary>The three positions written INSIDE the declaration that owns the
    /// type — a transition arrow's own <c>with</c>, a transition verify row's
    /// entry argument, a projection verify row's event.</summary>
    private static (IReadOnlyList<(string, string)> Foreign, IReadOnlyList<(string, string)> Legal)
        BuildDeclarationInternalSources(string position, Shape shape)
    {
        const string StateUnion = "union Ev {\n  Reset\n  Bump\n}";

        static string ElementOf(string value) =>
            value.StartsWith('[') && value.EndsWith(']') ? value[1..^1] : value;

        string Module(string value) => position switch
        {
            "transition-arrow-with-update" =>
                $"module Matrix.Cell\n\n{Unions}\n\n{shape.Decls}\n\n{StateUnion}\n\n"
                + $"shape Holder {{\n  State: Ev\n  V: {shape.Type}\n\n"
                + "  transitions on State {\n    Go() {\n      Reset => Bump\n"
                + $"        with {{ V: {value} }}\n    }}\n  }}\n}}",

            "transition-verify-input" =>
                $"module Matrix.Cell\n\n{Unions}\n\n{shape.Decls}\n\n{StateUnion}\n\n"
                + $"shape Holder {{\n  State: Ev\n  V: {shape.Type}\n\n"
                + $"  example Start {{\n    State: Ev.Reset\n    V: {shape.Legal}\n  }}\n\n"
                + $"  transitions on State {{\n    Go(next: {shape.Type}) {{\n      Reset => Bump\n"
                + "        with { V: next }\n    }\n\n"
                + $"    verify \"goes\" {{\n      Go(Holder.Start, {value}) is {{ State: Ev.Bump }}\n"
                + "    }\n  }\n}",

            "projection-verify-event" =>
                $"module Matrix.Cell\n\n{Unions}\n\n{shape.Decls}\n\n"
                + "shape Counter {\n  Latest: Status\n}\n\n"
                + $"projection Counter handles {shape.Type} {{\n"
                + "  init {\n    Latest: Status.Draft,\n  }\n\n"
                + "  when Draft(e) {\n    return state;\n  }\n\n"
                + "  when Active(e) {\n    return state;\n  }\n\n"
                + $"  verify \"folds\" {{\n    [ {ElementOf(value)} ] is {{ Latest: Status.Draft }}\n  }}\n}}",

            _ => throw new InvalidOperationException($"no declaration-internal body for {position}"),
        };

        return (
            [("Cell.trulic", Module(shape.Foreign).Replace("\n\n\n", "\n\n", StringComparison.Ordinal))],
            [("Cell.trulic", Module(shape.Legal).Replace("\n\n\n", "\n\n", StringComparison.Ordinal))]);
    }

    /// <summary>Every type NAME a shape's declarations introduce, so an
    /// importing consumer can name them. Derived from the declarations rather
    /// than hardcoded — a hardcoded list is what silently under-imported the
    /// round-9 shapes and reported TRULIC2009 as if it were a product defect.</summary>
    private static IEnumerable<string> DeclaredNames(Shape shape)
    {
        foreach (var line in shape.Decls.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("type ", StringComparison.Ordinal))
                yield return trimmed[5..].Split(':')[0].Trim();
            else if (trimmed.StartsWith("shape ", StringComparison.Ordinal))
                yield return trimmed[6..].Split('<', ' ', '{')[0].Trim();
        }
    }

    /// <summary>Shapes whose declared type IS a container (directly, or through
    /// an alias chain) — they carry an element position and can be indexed.</summary>
    private static bool IsContainerShape(Shape shape) =>
        shape.Name is "container-element" or "alias-to-container" or "alias-to-alias-to-container"
            or "container-of-alias" or "alias-to-container-of-alias" or "nested-container";

    // ---------------------------------------------------------------------
    // Gates.
    // ---------------------------------------------------------------------

    /// <summary>
    /// The type-shape axis, defended. A coverage gate can prove the cross
    /// product of the DECLARED axes is complete; only this can say the axis
    /// carries the right VALUES. Round 9's leak lived in a shape the axis did
    /// not enumerate, so the enumeration is asserted here and every deliberate
    /// exclusion is named.
    /// </summary>
    [Fact]
    public void TypeShapeAxis_IsADefendedEnumeration()
    {
        // The axis spans two independent dimensions of how a declared type
        // reaches a union: ALIAS DEPTH (0, 1, 2 hops) x WRAPPING (none,
        // container, container whose element is itself aliased, nested
        // container), plus the generic-instantiation shape.
        string[] declared =
        [
            "direct-union",                 // depth 0, unwrapped
            "alias-to-union",               // depth 1, unwrapped
            "alias-to-alias-to-union",      // depth 2, unwrapped
            "container-element",            // depth 0, container
            "alias-to-container",           // depth 1, container   (round-9 leak)
            "alias-to-alias-to-container",  // depth 2, container
            "container-of-alias",           // depth 0, aliased element
            "alias-to-container-of-alias",  // depth 1, aliased element
            "nested-container",             // two container levels
            "generic-type-parameter",       // instantiated type parameter
        ];
        Assert.Equal(
            declared.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            AllShapes.Select(sh => sh.Name).OrderBy(x => x, StringComparer.Ordinal).ToList());

        // Deliberate exclusions, each with its reason:
        //
        // * depth >= 3 alias chains — the resolver is depth-capped and uniform
        //   past hop 1; hop 2 already exercises "more than one hop" and is
        //   where #630's divergence shows, so a third adds no new behaviour.
        // * container nesting past two levels — the unwrap recurses one level
        //   per step, so level 3 exercises the same code as level 2
        //   (List<List<T>> is pinned directly in ForeignVariantValueTests).
        // * Map<K,V> as a value container — there is no map LITERAL to place a
        //   variant in, so no value position exists; its indexed-write form is
        //   covered by the indexed-with-update position.
        // * error unions — an ErrorDecl resolves through the same
        //   VariantDomains owner as a union, so it is the same cell with a
        //   different declaration keyword (pinned in ForeignVariantValueTests).
        // * generic alias / generic container combinations — a type parameter
        //   is substituted before any alias or container resolution runs, so
        //   crossing them re-tests substitution rather than resolution.
        Assert.Equal(10, AllShapes.Length);
    }

    /// <summary>
    /// The position axis, defended. Rounds 2–6 each found one more place a
    /// value meets a declared type; the axis is the closed list of those
    /// places, derived from what <c>TypeChecker.CheckForeignVariantValues</c>
    /// actually pairs — so a new checked position must appear here or the
    /// omission is deliberate and named.
    /// </summary>
    [Fact]
    public void PositionAxis_IsADefendedEnumeration()
    {
        string[] declared =
        [
            // Reached through the code-root walk.
            "return", "annotated-let", "call-argument", "construct-field", "payload-field",
            "with-update", "indexed-with-update", "container-element-of-return",
            // Declaration surfaces the walk cannot see.
            "verify-input", "example-field", "projection-init",
            // Transition / projection surfaces (round 10).
            "transition-arrow-with-update", "transition-verify-input", "projection-verify-event",
            // Deep path (round 12).
            "nested-with-update",
        ];
        Assert.Equal(
            declared.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            AllPositions.OrderBy(x => x, StringComparer.Ordinal).ToList());

        // Deliberate exclusions, each with its reason:
        //
        // * IMPLICIT return (a block's trailing expression, an if-statement
        //   branch, a statement-match arm block) — these are the same POSITION
        //   as `return` reached through a different LOWERING.
        //   `BlockReturnSemantics.ReturnedExpressions` owns that enumeration and
        //   is pinned against it; making lowering a matrix axis would multiply
        //   every cell by a dimension the position axis does not vary.
        // * FLOW expansions (match arm, if branch, table row results) — likewise
        //   not positions but paths INTO one, owned by `CheckValueFlow` and
        //   pinned per-shape in ForeignVariantValueTests.
        // * The two payload SPELLINGS (positional `Wrap.Boxed(v)` and named
        //   record `Wrap.Boxed { Inner: v }`) resolve the same declared field
        //   through the same domain, so they are one position.
        // * `reject` values — a rejection answers to an ERROR union, which is
        //   the same VariantDomains resolution with a different declaration
        //   keyword; pinned directly rather than crossed with every shape.
        // * Verify EXPECTATION sides — not a value position: the expectation is
        //   compared, not assigned, and its declared type is the function's
        //   result, already covered by `return`.
        Assert.Equal(15, AllPositions.Length);
    }

    /// <summary>
    /// The visibility axis, defended. Rounds 7, 8 and 10 each found the same
    /// capability failing one step further from the consumer's own scope, and
    /// round 10's case was a missing axis VALUE rather than a missing axis —
    /// the third time in this matrix's life. The values are enumerated here as
    /// two independent facts: can the consumer NAME the type, and does another
    /// declaration of that NAME exist in the analysis set.
    /// </summary>
    [Fact]
    public void VisibilityAxis_IsADefendedEnumeration()
    {
        string[] declared =
        [
            "same-module",                                   // nameable, no rival
            "full-import",                                   // nameable, no rival
            "selective-import-excluding-type",               // NOT nameable, no rival
            "selective-import-with-a-competing-declaration", // NOT nameable, rival present
        ];
        Assert.Equal(
            declared.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            AllVisibilities.OrderBy(x => x, StringComparer.Ordinal).ToList());

        // TWO conditions belong to this axis by rights and CANNOT be cells,
        // because every live cell must have a legal twin that analyses clean
        // and compiles (EveryLiveCell_HasALegalTwinThatAnalysesCleanAndCompiles)
        // and neither condition has one. Both are pinned as dedicated tests
        // instead — named here so the exclusion is checkable, not a shrug
        // (PR #624 review, round 12):
        //
        // * The CONSUMER declares a rival of the dependency's type NAME. The
        //   foreign half is writable and must fire — nominal identity is not
        //   enough — but while the consumer owns the name it cannot import the
        //   dependency's type at all (that is TRULIC2003), so no correct call
        //   can be written. Pinned by
        //   ForeignVariantValueTests.ConsumerOwnedRivalUnionName_* and
        //   ForeignVariantValueE2ETests.ConsumerOwnedRivalUnionName_IsRefused_*.
        //   Note the rival must be on the UNION name to reach the identity
        //   comparison; a rival on an ALIAS name resolves to the same union on
        //   both sides and is already covered by the competing-declaration value.
        //
        // * The ORIGIN module's own scope is ambiguous (it imports two types of
        //   one name). The program is TRULIC2082 either way, so there is no
        //   legal spelling; the rule must DECLINE rather than take the first
        //   declaration. Pinned by
        //   ForeignVariantValueTests.AmbiguousOriginScope_* and
        //   ForeignVariantValueE2ETests.AmbiguousOriginScope_Declines_*.
        //
        // * The VALUE side of that same condition — the module being CHECKED
        //   sees two unions of one name and writes `Status.Draft` in a position
        //   requiring another union (PR #624 review, round 13). Inexpressible
        //   for the same reason: TRULIC2082 in every spelling, so no legal twin
        //   exists. It is also not a single cell — the same ambiguous owner can
        //   appear in EVERY position — so the whole family is pinned as a
        //   defended enumeration of SYMBOL KINDS instead, in
        //   AmbiguityGuardConvergenceTests, where each kind is asserted to
        //   decline AND paired with an unambiguous control that must still
        //   fire. Round 14 widened that enumeration past types (an ambiguous
        //   CALLEE, a colliding module alias, a duplicate transition entry),
        //   which is a further reason the family does not belong on this
        //   matrix's three axes: its axis is the symbol kind, not the position,
        //   the type shape, or the visibility.
        //
        // The fourth combination of the two facts above — NAMEABLE with a rival
        // present — is not a separate value: when the consumer can name the
        // type, its own symbol table already resolves it, and a rival that
        // reached the same scope would be a cross-import collision (TRULIC2082).
        //
        // Further deliberate exclusions:
        //
        // * ALIASED imports (`import Lib as L { … }`) — the alias changes the
        //   SPELLING a consumer writes, not which module declared the type, and
        //   the declaring module is what resolution now keys on.
        // * TRANSITIVE visibility (a type reachable only through a dependency's
        //   own import) — imports are not transitive in Trulic, so the origin
        //   module's closure is one hop by construction; the alias-chain shapes
        //   already exercise a name private to the dependency.
        // * EXTERN modules — an extern declaration carries the same declared
        //   TypeRefs and resolves through the same scope; its difference is
        //   lowering, not visibility.
        Assert.Equal(4, AllVisibilities.Length);
    }

    [Fact]
    public void EveryCell_MatchesItsRecordedVerdict()
    {
        var report = new StringBuilder();
        foreach (var cell in Matrix().Where(c => c.Verdict != Verdict.NotApplicable))
        {
            var fired = Fires(cell.Foreign!);
            var expected = cell.Verdict is Verdict.Resolves or Verdict.ResolvesButLegalTwinIsBroken;
            if (fired != expected)
            {
                report.AppendLine(
                    $"{cell.Position} × {cell.TypeShape} × {cell.Visibility}: recorded {cell.Verdict} " +
                    $"({cell.Reason}) but TRULIC2099 {(fired ? "FIRED" : "did not fire")}.");
            }
        }

        Assert.True(report.Length == 0,
            "Target-type resolution drifted from its recorded verdicts:\n" + report +
            "\nA cell that newly RESOLVES is a fix — flip its verdict. A cell that newly DECLINES " +
            "is a regression in the resolver. A decline whose reason has EXPIRED must become a check.");
    }

    [Fact]
    public void EveryLiveCell_HasALegalTwinThatAnalysesCleanAndCompiles()
    {
        // The over-fire half: a resolving cell must not fire on the legal
        // spelling, and its emitted C# must build — otherwise the refusal is
        // not replacing a host error but adding noise to a broken construct.
        var report = new StringBuilder();
        foreach (var cell in Matrix().Where(c => c.Verdict == Verdict.ResolvesButLegalTwinIsBroken))
        {
            // Turnstile: a baselined cell must STILL be broken. When its issue
            // is fixed this fails, and the cell is promoted to Resolves.
            var (nowOk, _) = Compiles(cell.Legal!);
            if (nowOk)
            {
                report.AppendLine(
                    $"{cell.Position} × {cell.TypeShape} × {cell.Visibility}: baselined as broken " +
                    $"({cell.Reason}) but its legal twin now COMPILES — promote the cell to Resolves " +
                    "and close the linked issue.");
            }
        }

        foreach (var cell in Matrix().Where(c => c.Verdict is Verdict.Resolves or Verdict.Declines))
        {
            if (Fires(cell.Legal!))
            {
                report.AppendLine(
                    $"{cell.Position} × {cell.TypeShape} × {cell.Visibility}: OVER-FIRE — " +
                    "TRULIC2099 fired on the legal same-union spelling.");
                continue;
            }

            var (ok, detail) = Compiles(cell.Legal!);
            if (!ok)
            {
                report.AppendLine(
                    $"{cell.Position} × {cell.TypeShape} × {cell.Visibility}: the legal twin does not " +
                    $"compile ({detail}) — baseline it against a filed issue rather than treating this " +
                    "cell as covered.");
            }
        }

        Assert.True(report.Length == 0, report.ToString());
    }

    [Fact]
    public void Matrix_CoversTheFullCrossProduct_WithNoSilentOmissions()
    {
        var cells = Matrix().ToList();
        Assert.Equal(AllPositions.Length * AllShapes.Length * AllVisibilities.Length, cells.Count);

        // Every cell is unique, and every not-applicable one carries evidence.
        var ids = cells.Select(c => $"{c.Position}|{c.TypeShape}|{c.Visibility}").ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.All(cells, c => Assert.False(string.IsNullOrWhiteSpace(c.Reason)));

        // A baselined cell without an issue link is a silently skipped defect.
        Assert.All(
            cells.Where(c => c.Verdict == Verdict.ResolvesButLegalTwinIsBroken),
            c => Assert.Matches(@"#\d+", c.Reason));

        // ANTI-VACUITY. An axis value whose every cell is NotApplicable adds a
        // row to the count and tests nothing — the enumeration would look
        // defended while the value was inert. Every value of every axis must
        // carry at least one cell that actually runs a program.
        static bool IsLive(Cell c) => c.Verdict != Verdict.NotApplicable;
        Assert.All(
            AllPositions,
            p => Assert.True(
                cells.Any(c => c.Position == p && IsLive(c)),
                $"position '{p}' has no live cell — it is enumerated but exercises nothing"));
        Assert.All(
            AllVisibilities,
            v => Assert.True(
                cells.Any(c => c.Visibility == v && IsLive(c)),
                $"visibility '{v}' has no live cell — it is enumerated but exercises nothing"));
        Assert.All(
            AllShapes.Select(s => s.Name),
            s => Assert.True(
                cells.Any(c => c.TypeShape == s && IsLive(c)),
                $"type shape '{s}' has no live cell — it is enumerated but exercises nothing"));
    }

    // ---------------------------------------------------------------------
    // Harness.
    // ---------------------------------------------------------------------

    private static bool Fires(IReadOnlyList<(string Name, string Source)> sources)
    {
        var modules = Parse(sources);
        return SemanticAnalyzer.Analyze(modules).Diagnostics
            .Any(d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForeignUnionVariantValue);
    }

    private static (bool Ok, string Detail) Compiles(IReadOnlyList<(string Name, string Source)> sources)
    {
        var modules = Parse(sources);
        // Contract obligations (TRULIC3xxx — a generated fixture has no
        // happy-path `verify` row) are out of this matrix's scope: it asks
        // whether a declared TYPE resolves, not whether a fixture discharges
        // its verification duties. Every 1xxx/2xxx error still counts, so a
        // fixture that fails to parse or analyse is a harness bug that fails
        // loudly rather than passing as "covered".
        var analysisErrors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Where(d => !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
            .ToList();
        if (analysisErrors.Count > 0)
        {
            return (false, "analysis: " + string.Join(", ", analysisErrors.Select(d => d.Code).Distinct()));
        }

        var emitted = CodeGenPipeline.EmitProject(
            modules, sources.Select(s => s.Name).ToList(), config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "TargetMatrix_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct()
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        return (errors.Count == 0, string.Join(", ", errors));
    }

    private static List<Trulic.Compiler.Ast.ModuleDecl> Parse(
        IReadOnlyList<(string Name, string Source)> sources)
    {
        var modules = new List<Trulic.Compiler.Ast.ModuleDecl>();
        foreach (var (name, source) in sources)
        {
            try
            {
                modules.Add(TrulicParser.Parse(source));
            }
            catch (ParseException ex)
            {
                Assert.Fail($"Matrix fixture '{name}' failed to PARSE — a cell must be expressible " +
                            $"or recorded NotApplicable: {ex.Message}\n{source}");
            }
        }
        return modules;
    }
}
