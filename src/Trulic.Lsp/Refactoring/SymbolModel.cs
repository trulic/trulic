namespace Trulic.Lsp.Refactoring;

public enum SymbolKind
{
    Module,

    Type,

    Function,

    Field,

    Variant,

    Tag,

    Example,

    FulfillsId,

    Local,

    Decision,
}

public enum UsageKind
{
    Definition,

    TypePosition,

    ValuePosition,

    InVerify,

    InWith,

    InPattern,

    Import,

    TagUse,

    Fulfills,

    SubjectKeyword,

    DecisionTarget,

    DecisionCitation,

    DecisionQualifier,
}

public sealed record SymbolKey(SymbolKind Kind, string Module, string Container, string Name)
{
    internal string? Project { get; init; }

    internal string DefiningModule => Kind == SymbolKind.Module ? "" : Module;
    internal string ModulePrefix => Kind == SymbolKind.Module ? Module : "";
    internal string FullName => ModulePrefix + Name;

    internal static SymbolKey ForModule(string full, string declared, string? project) =>
        new(SymbolKind.Module, full[..^declared.Length], "", declared) { Project = project };
}

public sealed record SymbolSpan(string Uri, int Line, int Column, int Length);

public sealed record SymbolDefinition(SymbolKey Key, SymbolSpan NameSpan)
{
    internal BoundNode? BoundDeclaration { get; init; }
}

public sealed record SymbolReference(SymbolKey Key, SymbolSpan Span, UsageKind Usage)
{
    internal bool QualifiedDecision { get; init; }
}

public sealed record SymbolOccurrence(SymbolKey Key, SymbolSpan Span);
