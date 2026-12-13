// A definition keeps the Ast declaration that SymbolGraph found (phase 3 of #1651).
using Trulic.Compiler.Ast;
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
}

public sealed record SymbolKey(SymbolKind Kind, string Module, string Container, string Name);

public sealed record SymbolSpan(string Uri, int Line, int Column, int Length);

public sealed record SymbolDefinition(SymbolKey Key, SymbolSpan NameSpan, AstNode Declaration);

public sealed record SymbolReference(SymbolKey Key, SymbolSpan Span, UsageKind Usage);

public sealed record SymbolOccurrence(SymbolKey Key, SymbolSpan Span);
