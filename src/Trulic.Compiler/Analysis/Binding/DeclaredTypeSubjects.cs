using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal readonly record struct PatternSubjectIdentity(
    bool HasVariants,
    string? UnionName,
    string? UnionDeclaringModule,
    string? TerminalTypeName);

internal sealed record DeclaredTypeSubject(
    PatternSubjectIdentity Identity,
    TerminalKind Terminal = TerminalKind.Other,
    DeclaredTypeSubject? OptionPayload = null,
    VariantDomain? Domain = null,
    BoundType? Bound = null);

internal enum TerminalKind
{
    Other,

    BuiltInScalar,

    Aggregate,
}

internal static class DeclaredTypeSubjects
{
    public static DeclaredTypeSubject? ResolveBound(
        BoundType bound, ModuleAnalysis analysis, VariantDomains.InjectionScope injectionScope) =>
        ResolveBound(bound, analysis, injectionScope, []);

    private static DeclaredTypeSubject? ResolveBound(
        BoundType bound,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope,
        List<BoundType> visiting)
    {
        if (analysis.VariantDomainOf(bound, injectionScope) is { } domain)
            return Union(domain) with { Bound = bound };
        if (analysis.ResolveBaseType(bound)?.Base is not { } resolved)
            return null;
        if (visiting.Any(candidate => ModuleAnalysis.SameType(candidate, resolved)))
            return null;
        visiting.Add(resolved);
        try
        {
            return ResolveTerminal(resolved, analysis, injectionScope, visiting) is { } subject
                ? subject with { Bound = bound }
                : null;
        }
        finally
        {
            visiting.RemoveAt(visiting.Count - 1);
        }
    }

    private static DeclaredTypeSubject? ResolveTerminal(
        BoundType resolved,
        ModuleAnalysis analysis,
        VariantDomains.InjectionScope injectionScope,
        List<BoundType> visiting)
    {
        switch (resolved.Identity)
        {
            case BoundTypeIdentity.BuiltIn { Name: "Option" } when resolved.TypeArguments.Count == 1:
                return new DeclaredTypeSubject(
                    new PatternSubjectIdentity(
                        HasVariants: true, UnionName: null, UnionDeclaringModule: null, TerminalTypeName: null),
                    OptionPayload: ResolveBound(
                        resolved.TypeArguments[0], analysis, injectionScope, visiting));
            case BoundTypeIdentity.BuiltIn { Name: "Result" }:
                return null;
            case BoundTypeIdentity.BuiltIn when MapEntry.Is(resolved):
                return Terminal(MapEntry.TypeName, TerminalKind.Aggregate);
            case BoundTypeIdentity.BuiltIn builtIn:
                return Terminal(
                    builtIn.Name,
                    resolved.TypeArguments.Count == 0 ? KindOf(builtIn.Name, true, null) : TerminalKind.Other);
            case BoundTypeIdentity.Declared declared:
                var declaration = analysis.DeclarationOf(resolved)?.Declaration;
                return declaration is null
                    ? null
                    : Terminal(
                        declared.Name,
                        KindOf(declared.Name, false, declaration));
            default:
                return null;
        }
    }

    private static TerminalKind KindOf(string name, bool isBuiltIn, AstNode? declaration) =>
        isBuiltIn
            ? SymbolTable.BuiltInTypeNames.Contains(name) ? TerminalKind.BuiltInScalar : TerminalKind.Other
            : declaration is ShapeDecl or EntityDecl
                ? TerminalKind.Aggregate
                : TerminalKind.Other;

    private static DeclaredTypeSubject Union(VariantDomain domain) =>
        new(new PatternSubjectIdentity(
            HasVariants: true,
            UnionName: domain.Name,
            UnionDeclaringModule: domain.DeclaringModule,
            TerminalTypeName: null),
            Domain: domain);

    private static DeclaredTypeSubject Terminal(string name, TerminalKind kind) =>
        new(new PatternSubjectIdentity(
            HasVariants: false,
            UnionName: null,
            UnionDeclaringModule: null,
            TerminalTypeName: name),
            kind);
}
