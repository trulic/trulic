using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// What a subject DENOTES, reduced to the four facts a destructuring position
/// needs. A consumer's own richer domain model — scalar classes, Boolean
/// closers, effective error variants — is its business; this is the part the
/// four conditions read.
/// </summary>
internal readonly record struct PatternSubjectIdentity(
    bool HasVariants,
    string? UnionName,
    string? UnionDeclaringModule,
    string? TerminalTypeName);

/// <summary>
/// What a declared type name denotes, for a consumer that needs only a
/// subject's identity and none of a richer domain model. <see cref="Terminal"/> says what a type with no variants is,
/// read from its declaration where the name binds, so a base that an import
/// hides from the consumer still has a kind. <see cref="OptionPayload"/> is
/// the subject of an <c>Option</c>'s type argument. <see cref="Domain"/> is the
/// variant domain of a union or enum subject, and <see cref="Bound"/> the bound
/// type a subject from <see cref="DeclaredTypeSubjects.ResolveBound"/> was read
/// from.
/// </summary>
internal sealed record DeclaredTypeSubject(
    PatternSubjectIdentity Identity,
    TerminalKind Terminal = TerminalKind.Other,
    DeclaredTypeSubject? OptionPayload = null,
    VariantDomain? Domain = null,
    BoundType? Bound = null);

/// <summary>What a terminal type with no variants is.</summary>
internal enum TerminalKind
{
    /// <summary>A union, a generic type, a trait, or a type not followed.</summary>
    Other,

    /// <summary>A built-in scalar of <c>SymbolTable.BuiltInTypeNames</c>.</summary>
    BuiltInScalar,

    /// <summary>A declared shape or entity, generic or not, or a map's
    /// entry.</summary>
    Aggregate,
}

/// <summary>
/// The subject resolver for consumers with no domain model of their own: what
/// a BOUND type denotes (<see cref="ResolveBound"/>), adapted from
/// <see cref="ModuleAnalysis"/>, which owns the alias walk, the declaration
/// lookup and the effective-variant enumeration; this derives nothing.
/// <para>
/// A consumer that already owns a domain model adapts THAT instead, next to it,
/// rather than re-deriving resolution here — <c>TransitionAnalyzer</c>'s
/// literal-pattern rule does exactly that.
/// </para>
/// </summary>
internal static class DeclaredTypeSubjects
{
    /// <summary>
    /// The subject a BOUND type denotes: the binder's answer for an expression,
    /// so an intrinsic result and an alias whose base an import hides both
    /// type. The alias walk and the declaration lookup are
    /// <see cref="ModuleAnalysis"/>'s. A type parameter and a <c>Result</c>
    /// decline; an <c>Option</c> carries the subject of its type argument.
    /// <para>
    /// The bare-name rule (TRULIC2100, <c>ForeignVariantPatternAnalyzer.SubjectTypingOf</c>)
    /// asks a wider question over the same bound type: whether a bare name can
    /// be a variant at all. An <c>Option</c> and a generic built-in declare no
    /// variants there. Here a generic built-in is not judged, because
    /// TRULIC2131 must also name the patterns the type takes, and
    /// <see cref="TerminalKind"/> knows them only for a scalar, a shape, an
    /// entity and a map's entry.
    /// </para>
    /// </summary>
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
            // A map's entry takes only `_` (#1143): it has no variants, no
            // literal and no order.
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
