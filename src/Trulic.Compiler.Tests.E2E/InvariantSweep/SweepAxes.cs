using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Tests.E2E.InvariantSweep;

/// <summary>
/// One declaration kind of the sweep's declaration axis, with the fixture
/// templates that place its declared name in a cell.
/// </summary>
/// <param name="Name">The axis value, and the source keyword it writes.</param>
/// <param name="AstType">
/// The AST node the kind parses to. The correspondence gate compares this
/// against the <c>*Decl</c> types reflection finds in the AST assembly.
/// </param>
/// <param name="Declare">The declaration text, given the declared name.</param>
/// <param name="Value">
/// An expression of the declared type, or <see langword="null"/> when the kind
/// declares no type a value can have. A <c>tag</c> is the one such kind: it
/// binds a type-namespace name and names no type.
/// </param>
/// <param name="ValueDeclare">
/// The declaration for the receiver-shape family, which needs a value with a
/// QUALIFIED spelling. Defaults to <paramref name="Declare"/>.
/// </param>
/// <param name="QualifiedValue">
/// The qualified spelling of a value under <paramref name="ValueDeclare"/>.
/// Defaults to <paramref name="Value"/>.
/// </param>
/// <param name="ResultAssertion">
/// The verify-row right-hand side for a function RETURNING the declared type,
/// given a value expression. Defaults to comparison. A trait overrides it. A
/// trait-typed operand of <c>==</c> is TRULIC2079. The default would refuse the
/// cell before it emits, and the axis under test would go unmeasured.
/// </param>
internal sealed record DeclarationKind(
    string Name,
    Type AstType,
    Func<string, string> Declare,
    Func<string, string>? Value,
    Func<string, string>? ValueDeclare = null,
    Func<string, string>? QualifiedValue = null,
    Func<string, string>? ResultAssertion = null)
{
    public string DeclareValueFixture(string name) => (ValueDeclare ?? Declare)(name);

    public Func<string, string>? ValueFixtureExpression => QualifiedValue ?? Value;

    public string AssertResult(string value) => (ResultAssertion ?? (v => $"== {v}"))(value);
}

/// <summary>
/// One position of the sweep's type-position axis.
/// </summary>
/// <param name="Name">The axis value in a cell id.</param>
/// <param name="AstPath">
/// The <see cref="SweepAxes.AstTypePositionPaths"/> entry the template writes,
/// or <see langword="null"/> for a position the AST holds as an expression.
/// </param>
/// <param name="Body">The module body, given what the position names.</param>
internal sealed record TypePosition(string Name, string? AstPath, Func<TypeReferent, string> Body);

/// <summary>
/// One value of the sweep's referent axis: what the name in a type position
/// denotes.
/// </summary>
/// <param name="Declaration">The declaration text, or null when none binds the name.</param>
internal sealed record TypeReferent(
    string Name, string TypeName, string? Declaration, string Value, Func<string, string> AssertResult);

/// <summary>
/// The sweep's axes (#803). Each axis names the owner it reads and the
/// question that owner answers. An axis whose owner answers a DIFFERENT
/// question is worse than a hand-written list. It looks principled, and it
/// grows in silence.
/// </summary>
internal static class SweepAxes
{
    /// <summary>
    /// Owner: the public top-level type population in <c>Trulic.Runtime</c>.
    /// Generic arity is removed because C# name lookup collides on the simple
    /// name. The compiler's chosen set of runtime references is deliberately
    /// not an input to this axis.
    /// </summary>
    public static IReadOnlyList<string> RuntimeTypeNames { get; } =
        typeof(Trulic.Runtime.TrulicList).Assembly.GetTypes()
            .Where(t => t.IsPublic && !t.IsNested
                        && t.Namespace is { } ns
                        && (ns == "Trulic.Runtime"
                            || ns.StartsWith("Trulic.Runtime.", StringComparison.Ordinal)))
            .Select(t => t.Name.Split('`')[0])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Owner: <see cref="SymbolTable.AllBuiltInTypeNames"/>. It answers "which
    /// names can domain declarations use". Capability-only synthesized slot
    /// types are excluded because every declaration of one is refused first.
    /// </summary>
    public static IReadOnlyList<string> BuiltInTypeNames { get; } =
        SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
            .Where(name => !Capabilities.IsCapabilityOnlyType(name))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

    public static IReadOnlySet<string> RuntimeReservedTypeNames { get; } =
        SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Owner: <see cref="IntrinsicMemberCalls.All"/>. It answers "is this name
    /// an intrinsic for SOME receiver". That answer is receiver-blind. So it is
    /// the right source for WHICH NAMES TO CROSS. It is the wrong source for
    /// whether a crossing is legal. Emit plus Roslyn decides legality for each
    /// cell, never this set.
    /// </summary>
    public static IReadOnlyList<string> IntrinsicMemberNames { get; } =
        IntrinsicMemberCalls.All
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The sweep's type positions, one fixture template for each. The AST owns
    /// the population: <see cref="AstTypePositionPaths"/> derives it, and
    /// <c>TypePositionAxis_CoversEveryTypeRefTheAstHolds</c> compares the two.
    /// A template takes the type name and a value of that type.
    /// </summary>
    public static IReadOnlyList<TypePosition> TypePositions { get; } =
    [
        new("field", "ShapeDecl.Fields.Type", r => $"shape Holder {{\n  V: {r.TypeName}\n}}"),
        new("entity-field", "EntityDecl.Fields.Type",
            r => $"entity Holder {{\n  Id: Integer\n  V: {r.TypeName}\n}}"),
        new("variant-payload", "UnionDecl.Variants.Fields.Type", r => $"union Wrap {{\n  W(V: {r.TypeName})\n}}"),
        // A type case (#1241, D8): the value fills the union's slot as it is.
        new("union-type-case", "UnionDecl.TypeCases",
            r => $"union Wrap({r.TypeName})\n\n" + ParameterUse("Wrap", r.Value)),
        // A type case written with its type arguments is matched by that
        // spelling (#1241, D8b): `List<Subject> xs =>`.
        new("type-case-pattern", "TypeCasePattern.Type",
            r => $"union Wrap(List<{r.TypeName}>)\n\npure Use(w: Wrap): Integer\n{SmokeRow($"([{r.Value}]) == 1")}\n"
                + $"{{\n  return match w {{\n    List<{r.TypeName}> xs => xs.Length\n  }};\n}}"),
        new("error-payload", "ErrorDecl.Variants.Fields.Type", r => $"error Wrap {{\n  W(V: {r.TypeName})\n}}"),
        new("trait-field", "TraitDecl.Fields.Type", r => $"trait Holder {{\n  V: {r.TypeName}\n}}"),
        new("tag-field", "TagDecl.Fields.Type", r => $"tag Holder {{\n  V: {r.TypeName}\n}}"),
        new("container-element", "TypeRef.TypeArgs", r => $"shape Holder {{\n  V: List<{r.TypeName}>\n}}"),
        new("parameter", "FunctionDecl.Params.Type", r => ParameterUse(r.TypeName, r.Value)),
        new("return", "FunctionDecl.ReturnType", r => ReturnUse(r)),
        new("function-rejects", "FunctionDecl.Rejects", r => RejectionUse(r, additional: false)),
        // A channel after the first, `rejects A | B` (#751): the clause holds
        // each further channel in its own list.
        new("function-more-rejects", "FunctionDecl.MoreRejects", r => RejectionUse(r, additional: true)),
        new("proof-binding", "FunctionDecl.ForallBlocks.Bindings.Type", r => ClaimUse("proof", r.TypeName)),
        new("conjecture-binding", "FunctionDecl.ForallBlocks.Bindings.Type", r => ClaimUse("conjecture", r.TypeName)),
        new("alias-base", "TypeAliasDecl.BaseType", r => $"type Holder: {r.TypeName}"),
        new("trait-impl", "ShapeDecl.TraitImpls", r => $"shape Holder : {r.TypeName} {{\n  Amount: Integer\n}}"),
        new("entity-trait-impl", "EntityDecl.TraitImpls",
            r => $"entity Holder : {r.TypeName} {{\n  Id: Integer\n  Amount: Integer\n}}"),
        new("example-type", "ShapeDecl.Examples.Type",
            r => $"shape Box<T> {{\n  V: Integer\n\n  example One: Box<{r.TypeName}> {{\n    V: 1\n  }}\n}}"),
        new("entity-example-type", "EntityDecl.Examples.Type",
            r => $"entity Box<T> {{\n  Id: Integer\n\n  example One: Box<{r.TypeName}> {{\n    Id: 1\n  }}\n}}"),
        new("transition-parameter", "ShapeDecl.Transitions.Entries.Params.Type",
            r => TransitionUse("shape", "", r.TypeName, r.Value)),
        new("entity-transition-parameter", "EntityDecl.Transitions.Entries.Params.Type",
            r => TransitionUse("entity", "  Id: Integer\n", r.TypeName, r.Value)),
        new("union-transition-parameter", "UnionDecl.Transitions.Entries.Params.Type",
            r => UnionTransitionUse(r.TypeName, r.Value)),
        // A claim about a transition (#744) types a fresh binding by the name
        // it writes; the claim is never emitted, so analysis answers alone.
        new("transition-claim-binding", "ShapeDecl.Transitions.ForallBlocks.Bindings.Type",
            r => TransitionClaimUse("shape", "", r.TypeName)),
        new("entity-transition-claim-binding", "EntityDecl.Transitions.ForallBlocks.Bindings.Type",
            r => TransitionClaimUse("entity", "  Id: Integer\n", r.TypeName)),
        new("union-transition-claim-binding", "UnionDecl.Transitions.ForallBlocks.Bindings.Type",
            r => UnionTransitionClaimUse(r.TypeName)),
        // The retired `projection` (#744, D5) still parses, so the AST keeps
        // its two type positions; each cell classifies as TRULIC2160, and
        // `handles-events` / `handles-rejects` below are where the positions
        // live now.
        new("projection-events", "ProjectionDecl.EventUnion",
            r => $"{ProjectionState}\n\nprojection P handles {r.TypeName} {{\n  init {{\n    Amount: 0,\n  }}\n}}"),
        new("projection-rejects", "ProjectionDecl.Rejects",
            r => $"union Ev {{\n  Tick(Amount: Integer)\n}}\n\n{ProjectionState}\n\n"
                + $"projection P handles Ev rejects {r.TypeName} {{\n  init {{\n    Amount: 0,\n  }}\n\n"
                + "  when Tick(e) {\n    return state;\n  }\n}"),
        // A fact group (#744, PR 4) names the union its facts come from.
        new("handles-events", "ShapeDecl.Transitions.Handles.Union", r => HandlesUse("shape", "", r.TypeName)),
        new("entity-handles-events", "EntityDecl.Transitions.Handles.Union",
            r => HandlesUse("entity", "  Id: Integer\n", r.TypeName)),
        new("union-handles-events", "UnionDecl.Transitions.Handles.Union", r => UnionHandlesUse(r.TypeName)),
        // An expression, not a TypeRef: a fact's check names the owner its
        // group rejects into, which analysis reads from the check, as for
        // `rejection-target` below.
        new("handles-rejects", null,
            r => HandlesUse("shape", "", "Ev", rejects: r.TypeName)),
        new("entity-handles-rejects", null,
            r => HandlesUse("entity", "  Id: Integer\n", "Ev", rejects: r.TypeName)),
        new("union-handles-rejects", null,
            r => UnionHandlesUse("Ev", rejects: r.TypeName)),
        new("let-annotation", "LetStatement.TypeAnnotation",
            r => $"pure Use(): Integer\n{SmokeRow("() == 1")}\n{{\n  let v: {r.TypeName} = {r.Value};\n  return 1;\n}}"),
        new("construction", "ConstructExpr.Type",
            r => $"pure Use(): Integer\n{SmokeRow("() == 1")}\n{{\n  let v = {r.TypeName} {{ {(r.Name == "entity" ? "Id: 1, " : "")}Amount: 1 }};\n  return 1;\n}}"),
        new("variant-type-arguments", "QualifiedIdentifierExpr.HeadTypeArguments",
            r => $"union Box<T> {{\n  Empty\n  Full(V: T)\n}}\n\npure Use(): Integer\n{SmokeRow("() == 1")}\n{{\n  let v = Box<{r.TypeName}>.Empty;\n  return 1;\n}}"),
        // An expression, not a TypeRef: the head of a transition's rejection
        // names an error union. The derivation cannot see it, so it is written
        // out here.
        new("rejection-target", null,
            r => TransitionUse("shape", "", "Integer", "1", rejects: $"{r.TypeName}.A")),
    ];

    /// <summary>
    /// The TypeRef members the AST holds that no source spelling writes, by
    /// path with the reason.
    /// </summary>
    public static IReadOnlyDictionary<string, string> NotSourceTypePositions { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["MatchExpr.Handling.Success"] = "the rewriter records a callee's success type there",
            ["MatchExpr.Handling.Errors"] = "the rewriter records a callee's error union there",
            ["RejectionHandling.Owners.Success"] = "the rewriter records each owner's part of a mixed alias call there (#751)",
            ["RejectionHandling.Owners.Errors"] = "the rewriter records each owner's error type of a mixed alias call there (#751)",
            ["EnumDecl.Variants.Fields.Type"] = "an enum's members project to variants with no fields (TRULIC1011)",
            ["ShapeDecl.Transitions.Handles.Facts.Params.Type"] = "a fact takes no parameters (#744, PR 4): the parser never writes one",
            ["EntityDecl.Transitions.Handles.Facts.Params.Type"] = "a fact takes no parameters (#744, PR 4): the parser never writes one",
            ["UnionDecl.Transitions.Handles.Facts.Params.Type"] = "a fact takes no parameters (#744, PR 4): the parser never writes one",
        };

    /// <summary>
    /// Every position the AST holds a <see cref="TypeRef"/> at, as a path from
    /// the outermost record that holds it: <c>UnionDecl.Variants.Fields.Type</c>,
    /// not <c>FieldDecl.Type</c>, because a field of a union and a field of a
    /// shape reach different emitters. A record that some other record holds is
    /// followed out to that holder; <see cref="TypeRef"/> itself is not, so a
    /// type argument is the one position <c>TypeRef.TypeArgs</c>.
    /// </summary>
    public static IReadOnlyList<string> AstTypePositionPaths { get; } = DeriveTypePositionPaths();

    private static List<string> DeriveTypePositionPaths()
    {
        var records = typeof(ModuleDecl).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.Namespace is { } ns
                        && (ns == AstNamespace || ns.StartsWith(AstNamespace + ".", StringComparison.Ordinal)))
            .ToList();
        var members = records
            .SelectMany(r => r.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Select(p => (Record: r, Property: p.Name, Element: ElementOf(p.PropertyType))))
            .ToList();

        var paths = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (record, property, element) in members.Where(m => m.Element == typeof(TypeRef)))
            foreach (var path in Outward(record, property, []))
                paths.Add(path);
        return paths.ToList();

        IEnumerable<string> Outward(Type record, string suffix, HashSet<Type> visited)
        {
            var holders = record == typeof(TypeRef) || !visited.Add(record)
                ? []
                : members.Where(m => m.Element == record && m.Record != typeof(TypeRef)).ToList();
            if (holders.Count == 0)
                return [$"{record.Name}.{suffix}"];
            return holders.SelectMany(h => Outward(h.Record, $"{h.Property}.{suffix}", [.. visited]));
        }

        static Type ElementOf(Type type) =>
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
                ? type.GetGenericArguments()[0]
                : Nullable.GetUnderlyingType(type) ?? type;
    }

    private const string ProjectionState = "shape P {\n  Amount: Integer\n}";

    /// <summary>
    /// A fact group over <paramref name="union"/> on a shape's or an
    /// entity's whole-record block (#744, PR 4). With
    /// <paramref name="rejects"/> the group takes the fixture's own `Ev` and
    /// its one fact's `check` rejects with the swept type; the fact keeps the
    /// record.
    /// </summary>
    private static string HandlesUse(string keyword, string identity, string union, string? rejects = null) =>
        (rejects is null ? "" : "union Ev {\n  Tick(N: Integer)\n}\n\n")
        + $"{keyword} P {{\n{identity}  Amount: Integer\n\n  transitions {{\n"
        + $"    init {{ {(identity.Length > 0 ? "Id: 1, " : "")}Amount: 0 }}\n"
        + Facts(union, rejects, "is { Amount: 0 }")
        + "  }\n}";

    /// <summary>
    /// The group itself. A group is told from a transition's block by its
    /// first member, a fact, so it always holds one: <c>A</c>, the first
    /// variant of the union referent, so the group over a union still leaves
    /// <c>B</c> untaken (TRULIC2029). With <paramref name="rejects"/>, the
    /// fact's check names the swept type as its error union, and the rows it
    /// owes are written, so an error referent stays clean.
    /// </summary>
    private static string Facts(string union, string? rejects, string kept) =>
        $"    {union} {{\n"
        + (rejects is null
            ? "      A: _ => unchanged\n    }\n"
            : $"      Tick t: _ => unchanged\n        check t.N > 0 rejects {rejects}.A\n    }}\n\n"
                + $"    verify \"r\" {{\n      [Ev.Tick(1)] {kept}\n      [Ev.Tick(0)] rejects {rejects}.A\n    }}\n");

    /// <summary>The same group on a union's own block, from its `init` state.</summary>
    private static string UnionHandlesUse(string union, string? rejects = null) =>
        (rejects is null ? "" : "union Ev {\n  Tick(N: Integer)\n}\n\n")
        + "union P {\n  Open\n  Shut\n\n  transitions {\n    init Open\n"
        + Facts(union, rejects, "== Open")
        + "  }\n}";

    private static string RejectionUse(TypeReferent referent, bool additional)
    {
        var prefix = additional ? "error SweepFirst {\n  A\n}\n\n" : "";
        var channels = additional ? $"SweepFirst | {referent.TypeName}" : referent.TypeName;
        var checks = additional ? "  check n != -1 rejects SweepFirst.A\n" : "";
        var rows = additional ? "(1) == 1\n    (-1) rejects SweepFirst.A" : "(1) == 1";
        if (referent.Name == "error")
        {
            checks += $"  check n != 0 rejects {referent.Value}\n";
            rows += $"\n    (0) rejects {referent.Value}";
        }

        return $"{prefix}pure Use(n: Integer): Integer rejects {channels}\n{checks}{SmokeRow(rows)}\n{{\n  return n;\n}}";
    }

    private static string SmokeRow(string row) => $"  verify \"smoke\" {{\n    {row}\n  }}";

    internal static string ParameterUse(string typeName, string value) =>
        $"pure Use(v: {typeName}): Integer\n{SmokeRow($"({value}) == 1")}\n{{\n  return 1;\n}}";

    private static string ReturnUse(TypeReferent r) =>
        $"pure Use(v: {r.TypeName}): {r.TypeName}\n{SmokeRow($"({r.Value}) {r.AssertResult(r.Value)}")}\n{{\n  return v;\n}}";

    private static string ClaimUse(string claim, string typeName) =>
        $"pure Use(n: Integer): Integer\n{SmokeRow("(1) == 1")}\n"
        + $"  {claim} \"p\" forall (s: {typeName}) {{\n    (1) == 1\n  }}\n{{\n  return n;\n}}";

    private static string TransitionUse(
        string keyword, string identity, string typeName, string value, string? rejects = null)
    {
        // A rejecting arrow needs a rejection row, or TRULIC3002 refuses the
        // cell before it emits.
        var check = rejects is null ? "" : $"\n        check s > 0 rejects {rejects}";
        var rejectionRow = rejects is null ? "" : $"      Close(Door.Opened, 0) rejects {rejects}\n";
        return $"union DoorState {{\n  Open\n  Shut\n}}\n\n{keyword} Door {{\n{identity}  Status: DoorState\n\n"
            + $"  example Opened {{\n{(identity.Length > 0 ? "    Id: 1\n" : "")}    Status: DoorState.Open\n  }}\n\n"
            + $"  transitions on Status {{\n    verify \"close\" {{\n"
            + $"      Close(Door.Opened, {value}) is {{ Status: DoorState.Shut }}\n{rejectionRow}    }}\n\n"
            + $"    Close(s: {typeName}) {{\n      Open => Shut{check}\n    }}\n  }}\n}}";
    }

    /// <summary>
    /// A parameter of a transition the state union declares itself (#744). The
    /// row's subject is a bare state.
    /// </summary>
    private static string TransitionClaimUse(string keyword, string identity, string typeName) =>
        $"union DoorState {{\n  Open\n  Shut\n}}\n\n{keyword} Door {{\n{identity}  Status: DoorState\n\n"
        + $"  example Opened {{\n{(identity.Length > 0 ? "    Id: 1\n" : "")}    Status: DoorState.Open\n  }}\n\n"
        + "  transitions on Status {\n    Close: Open => Shut\n\n    verify \"close\" {\n"
        + "      Close(Door.Opened) is { Status: DoorState.Shut }\n    }\n"
        + $"    verify \"p\" forall (state, w: {typeName}) {{\n"
        + "      Close(state) is { Status: DoorState.Shut }\n    }\n  }\n}";

    private static string UnionTransitionClaimUse(string typeName) =>
        "union DoorState {\n  Open\n  Shut\n\n  transitions {\n    Close: Open => Shut\n\n"
        + "    verify \"close\" {\n      Close(Open) == Shut\n    }\n"
        + $"    verify \"p\" forall (state, w: {typeName}) {{\n      Close(state) == Shut\n    }}\n  }}\n}}";

    private static string UnionTransitionUse(string typeName, string value) =>
        $"union DoorState {{\n  Open\n  Shut\n\n  transitions {{\n    init Open\n\n"
        + $"    Close(s: {typeName}): Open => Shut\n\n    verify \"close\" {{\n"
        + $"      Close(Open, {value}) == Shut\n    }}\n  }}\n}}";

    /// <summary>How a receiver value reaches the site that consumes it.</summary>
    public static IReadOnlyList<string> ReceiverShapes { get; } =
        ["constructor-path", "call-result", "bound-value"];

    /// <summary>
    /// The declaration kinds that bind a name in the TYPE namespace. Owner:
    /// the switch in <c>VariantDomains.DeclaredTypeNames</c>. It answers
    /// exactly that question. A cell asks the same one when it writes the
    /// declared name in a type position. The switch is private, so
    /// <see cref="DeclarationKindCorrespondence"/> drives it through
    /// <c>ImportBindings.For</c> rather than reading it by name.
    /// </summary>
    public static IReadOnlyList<DeclarationKind> DeclarationKinds { get; } =
    [
        new("shape", typeof(ShapeDecl),
            n => $"shape {n} {{ Amount: Integer\n\n  example Sample {{ Amount: 1 }}\n}}",
            n => $"{n}.Sample"),
        new("entity", typeof(EntityDecl),
            n => $"entity {n} {{ Id: Integer\n  Amount: Integer\n\n  example Sample {{ Id: 1, Amount: 1 }}\n}}",
            n => $"{n}.Sample"),
        new("union", typeof(UnionDecl),
            n => $"union {n} {{ A\n  B }}",
            n => $"{n}.A"),
        new("enum", typeof(EnumDecl),
            n => $"enum {n} {{ A\n  B }}",
            n => $"{n}.A"),
        new("error", typeof(ErrorDecl),
            n => $"error {n} {{ A }}",
            n => $"{n}.A"),
        new("trait", typeof(TraitDecl),
            n => $"trait {n} {{ Amount: Integer }}\n\nshape Impl : {n} {{ Amount: Integer\n\n  example Sample {{ Amount: 1 }}\n}}",
            _ => "Impl.Sample",
            ResultAssertion: _ => "is { Amount: 1 }"),
        // The general fixture aliases a SCALAR, which is the spelling #661
        // measured. The receiver-shape family aliases a UNION instead. An alias
        // over a scalar has no qualified value spelling. The constructor-path
        // shape would then have nothing to write.
        new("alias", typeof(TypeAliasDecl),
            n => $"type {n}: Integer",
            _ => "1",
            ValueDeclare: n => $"union {n}Base {{ A\n  B }}\n\ntype {n}: {n}Base",
            QualifiedValue: n => $"{n}.A"),
        new("tag", typeof(TagDecl),
            n => $"tag {n}",
            null),
    ];

    /// <summary>
    /// What a type position can name: every type-declaring kind, a built-in
    /// type, and a name nothing declares. The two that are not declaration
    /// kinds are written here because no AST node declares them.
    /// </summary>
    public static IReadOnlyList<TypeReferent> TypeReferents { get; } =
    [
        .. DeclarationKinds.Select(k => new TypeReferent(
            k.Name, "Subject", k.Declare("Subject"), k.Value?.Invoke("Subject") ?? "1", k.AssertResult)),
        new("built-in", "Integer", null, "1", v => $"== {v}"),
        new("undeclared", "Subject", null, "1", v => $"== {v}"),
    ];

    /// <summary>
    /// The <c>*Decl</c> AST node types, by reflection over the AST assembly.
    /// This is the DERIVED side of the declaration-kind correspondence. The
    /// other side comes from the subject switch, never from this list.
    /// <para>
    /// The namespace filter accepts the AST root AND anything under it. An
    /// exact-match filter would hide a kind declared in a future sub-namespace.
    /// That silently weakens the correspondence.
    /// </para>
    /// </summary>
    public static IReadOnlyList<Type> AstDeclarationTypes { get; } =
        typeof(ModuleDecl).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && !t.IsNested
                        && t.Namespace is { } ns
                        && (ns == AstNamespace || ns.StartsWith(AstNamespace + ".", StringComparison.Ordinal))
                        && t.Name.EndsWith("Decl", StringComparison.Ordinal))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

    private static string AstNamespace => typeof(ModuleDecl).Namespace!;
}
