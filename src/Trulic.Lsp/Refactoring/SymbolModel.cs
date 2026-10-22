namespace Trulic.Lsp.Refactoring;

/// <summary>What kind of thing a symbol is. Determines how its key is scoped.</summary>
public enum SymbolKind
{
    /// <summary>A module declaration. Keyed globally by dotted name.</summary>
    Module,

    /// <summary>A named type: shape, entity, union, error, trait, or type alias.</summary>
    Type,

    /// <summary>A pure / contextual / extern function, or a projection.</summary>
    Function,

    /// <summary>A field of a shape, entity, trait, or variant payload. Scoped by container type.</summary>
    Field,

    /// <summary>A union or error variant. Scoped by container type.</summary>
    Variant,

    /// <summary>A tag declaration.</summary>
    Tag,

    /// <summary>An example block. Scoped by container type.</summary>
    Example,

    /// <summary>
    /// A fulfills spec ID (string literal). Informational: referenced but never
    /// defined in any file, so it has references but no definition.
    /// </summary>
    FulfillsId,

    /// <summary>A function parameter or let binding. Scoped by containing function.</summary>
    Local,
}

/// <summary>How a reference uses a symbol.</summary>
public enum UsageKind
{
    /// <summary>The defining occurrence itself (only used by consumers that merge definitions and references).</summary>
    Definition,

    /// <summary>Used as a type: field type, parameter type, return type, generic argument, trait impl.</summary>
    TypePosition,

    /// <summary>Used as a value: function call, variant constructor, field access, local read.</summary>
    ValuePosition,

    /// <summary>Referenced inside a verify block (with or without `forall`).</summary>
    InVerify,

    /// <summary>Referenced as an updated field path inside a with-expression or transition with-update.</summary>
    InWith,

    /// <summary>Referenced as a match pattern or transition source/target variant.</summary>
    InPattern,

    /// <summary>Referenced by an import statement (module path or selective-import name).</summary>
    Import,

    /// <summary>A tag applied via @TagName.</summary>
    TagUse,

    /// <summary>A fulfills spec ID occurrence.</summary>
    Fulfills,

    /// <summary>The verify subject keyword <c>it</c> (ADR-0012), a reference to
    /// the subject function for hover / find-references but NOT a rename target:
    /// the token is the fixed keyword, and rewriting it to the new name would
    /// leave an unparsable verify row (which accepts only <c>(</c> or <c>it</c>
    /// at row start). Rename skips these spans.</summary>
    SubjectKeyword,
}

/// <summary>
/// Identifies a symbol across the workspace.
/// Scoping rules per kind:
/// <list type="bullet">
/// <item><see cref="SymbolKind.Module"/>: Module="" Container="" Name=dotted module name</item>
/// <item><see cref="SymbolKind.Type"/> / <see cref="SymbolKind.Function"/> / <see cref="SymbolKind.Tag"/>:
/// Module=defining module ("builtin" for built-ins), Container="", Name</item>
/// <item><see cref="SymbolKind.Field"/> / <see cref="SymbolKind.Variant"/> / <see cref="SymbolKind.Example"/>:
/// Module=defining module, Container=declaring type name, Name</item>
/// <item><see cref="SymbolKind.FulfillsId"/>: Module="" Container="" Name=spec ID</item>
/// <item><see cref="SymbolKind.Local"/>: Module=defining module, Container=function name, Name</item>
/// </list>
/// </summary>
public sealed record SymbolKey(SymbolKind Kind, string Module, string Container, string Name);

/// <summary>An exact source span (1-based line/column) of a name occurrence.</summary>
public sealed record SymbolSpan(string Uri, int Line, int Column, int Length);

/// <summary>The defining occurrence of a symbol.</summary>
public sealed record SymbolDefinition(SymbolKey Key, SymbolSpan NameSpan, AstNode Declaration);

/// <summary>A referencing occurrence of a symbol.</summary>
public sealed record SymbolReference(SymbolKey Key, SymbolSpan Span, UsageKind Usage);

/// <summary>A symbol occurrence at a position: the key plus the exact span under the cursor.</summary>
public sealed record SymbolOccurrence(SymbolKey Key, SymbolSpan Span);
