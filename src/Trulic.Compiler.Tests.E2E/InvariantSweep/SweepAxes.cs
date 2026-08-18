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
internal sealed record DeclarationKind(
    string Name,
    Type AstType,
    Func<string, string> Declare,
    Func<string, string>? Value,
    Func<string, string>? ValueDeclare = null,
    Func<string, string>? QualifiedValue = null)
{
    public string DeclareValueFixture(string name) => (ValueDeclare ?? Declare)(name);

    public Func<string, string>? ValueFixtureExpression => QualifiedValue ?? Value;
}

/// <summary>
/// The sweep's axes (#803). Each axis names the owner it reads and the
/// question that owner answers, because #801 measured what an axis costs when
/// its owner answers a DIFFERENT question: a member exemption derived from
/// <c>IntrinsicMemberCalls.All</c> ("is this name an intrinsic for SOME
/// receiver") stood in for "is this legal on this receiver", admitted 28 names
/// and turned 56 refused rows into uncompilable emit.
/// </summary>
internal static class SweepAxes
{
    /// <summary>
    /// Owner: <see cref="SymbolTable.AllBuiltInTypeNames"/>. It answers "which
    /// names does the type vocabulary reserve", which is the question a cell
    /// asks when a declaration claims one of them.
    /// </summary>
    public static IReadOnlyList<string> BuiltInTypeNames { get; } =
        SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Owner: <see cref="IntrinsicMemberCalls.All"/>. It answers "is this name
    /// an intrinsic for SOME receiver" — receiver-blind, and therefore the
    /// right source for WHICH NAMES TO CROSS and the wrong source for whether a
    /// crossing is legal. The sweep takes only the first answer; legality is
    /// decided per cell by emit plus Roslyn, never by this set.
    /// </summary>
    public static IReadOnlyList<string> IntrinsicMemberNames { get; } =
        IntrinsicMemberCalls.All
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Type positions are grammar facts, so no switch owns them and they are
    /// written out as fixture templates. Each names the sub-cube it covers in
    /// <see cref="SweepCells"/>.
    /// </summary>
    public static IReadOnlyList<string> TypePositions { get; } =
        ["parameter", "field", "variant-payload", "return", "container-element"];

    /// <summary>How a receiver value reaches the site that consumes it.</summary>
    public static IReadOnlyList<string> ReceiverShapes { get; } =
        ["constructor-path", "call-result", "bound-value"];

    /// <summary>
    /// The declaration kinds that bind a name in the TYPE namespace. Owner:
    /// the switch in <c>VariantDomains.DeclaredTypeNames</c>, which answers
    /// exactly that question — the same one a cell asks when it writes the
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
        new("error", typeof(ErrorDecl),
            n => $"error {n} {{ A }}",
            n => $"{n}.A"),
        new("trait", typeof(TraitDecl),
            n => $"trait {n} {{ Amount: Integer }}\n\nshape Impl : {n} {{ Amount: Integer\n\n  example Sample {{ Amount: 1 }}\n}}",
            _ => "Impl.Sample"),
        // The general fixture aliases a SCALAR, which is the spelling #661
        // measured. The receiver-shape family aliases a UNION instead: an alias
        // over a scalar has no qualified value spelling, so the constructor-path
        // shape would have nothing to write.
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
    /// The <c>*Decl</c> AST node types, by reflection over the AST assembly.
    /// This is the DERIVED side of the declaration-kind correspondence; the
    /// other side comes from the subject switch, never from this list.
    /// </summary>
    public static IReadOnlyList<Type> AstDeclarationTypes { get; } =
        typeof(ModuleDecl).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && !t.IsNested
                        && t.Namespace == typeof(ModuleDecl).Namespace
                        && t.Name.EndsWith("Decl", StringComparison.Ordinal))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();
}
