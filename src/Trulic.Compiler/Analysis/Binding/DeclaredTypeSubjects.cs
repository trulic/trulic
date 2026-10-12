using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// What a declared type name denotes, for a consumer that needs only the
/// identity <see cref="PatternSlots{TSubject}"/> reads and none of a richer
/// domain model. <see cref="Terminal"/> says what a type with no variants is,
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
/// The <see cref="IPatternSubjectResolver{TSubject}"/> for consumers with no
/// domain model of their own. It ADAPTS <c>VariantDomains.DomainThroughAliases</c>
/// — the owner of "walk this type name's alias chain and say whether it lands
/// on a union or a terminal" — and derives nothing: the alias walk, the
/// effective-variant enumeration and the built-in question all stay there.
/// For a bound type, <see cref="ResolveBound"/> adapts <see cref="ModuleAnalysis"/>
/// the same way.
/// <para>
/// A consumer that already owns a domain model adapts THAT instead, next to it,
/// rather than re-deriving resolution here — <c>TransitionAnalyzer</c>'s
/// literal-pattern rule does exactly that.
/// </para>
/// </summary>
internal sealed class DeclaredTypeSubjects(
    SymbolTable symbols,
    IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
    string? consumingModule,
    ModuleAnalysis? analysis = null,
    VariantDomains.InjectionScope? injectionScope = null)
    : IPatternSubjectResolver<DeclaredTypeSubject>
{
    /// <summary>
    /// The bound answer where the module analysis can bind the position's
    /// declared type, so an <c>Option</c> payload type carries its type argument
    /// and a nested <c>Some(…)</c> is typed; the name answer otherwise.
    /// </summary>
    public DeclaredTypeSubject? ResolvePosition(TypeRef declaredType) =>
        analysis is not null && injectionScope is not null
        && analysis.BindType(declaredType) is { } bound
        && ResolveBound(bound, analysis, injectionScope) is { } subject
            ? subject
            : Resolve(declaredType.Name);

    public DeclaredTypeSubject? Resolve(string declaredTypeName)
    {
        if (moduleLookup is null || consumingModule is null)
        {
            // No module set: the single-symbol-table path. A union reached
            // here still enumerates through the variant-domain owner.
            var entry = symbols.ResolveType(declaredTypeName, includeErrorTypes: true);
            if (entry is null)
                return null;
            return VariantDomains.DomainOf(entry, symbols) is { } local
                ? Union(local)
                : Terminal(
                    declaredTypeName,
                    KindOf(declaredTypeName, entry.Declaration is BuiltInMarker, entry.Declaration));
        }

        var domain = VariantDomains.DomainThroughAliases(
            declaredTypeName, symbols, moduleLookup, consumingModule, out var terminal);
        if (domain is not null)
            return Union(domain);
        return terminal is { } scoped
            ? Terminal(scoped.Name, KindOf(scoped.Name, scoped.IsBuiltIn, scoped.Declaration))
            : null;
    }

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
        BoundType bound, ModuleAnalysis analysis, VariantDomains.InjectionScope injectionScope)
    {
        if (analysis.VariantDomainOf(bound, injectionScope) is { } domain)
            return Union(domain) with { Bound = bound };
        if (analysis.ResolveBaseType(bound)?.Base is not { } resolved)
            return null;
        return ResolveTerminal(resolved, analysis, injectionScope) is { } subject
            ? subject with { Bound = bound }
            : null;
    }

    private static DeclaredTypeSubject? ResolveTerminal(
        BoundType resolved, ModuleAnalysis analysis, VariantDomains.InjectionScope injectionScope)
    {
        switch (resolved.Identity)
        {
            case BoundTypeIdentity.BuiltIn { Name: "Option" } when resolved.TypeArguments.Count == 1:
                return new DeclaredTypeSubject(
                    new PatternSubjectIdentity(
                        HasVariants: true, UnionName: null, UnionDeclaringModule: null, TerminalTypeName: null),
                    OptionPayload: ResolveBound(resolved.TypeArguments[0], analysis, injectionScope));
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

    public PatternSubjectIdentity IdentityOf(DeclaredTypeSubject subject) => subject.Identity;

    /// <summary>The payload subject of an <c>Option</c> subject that
    /// <see cref="ResolveBound"/> typed; a declared type NAME carries no type
    /// argument, so a subject from <see cref="Resolve"/> alone declines.</summary>
    public DeclaredTypeSubject? OptionPayload(DeclaredTypeSubject subject) => subject.OptionPayload;

    private static TerminalKind KindOf(string name, bool isBuiltIn, AstNode? declaration) =>
        isBuiltIn
            ? SymbolTable.BuiltInTypeNames.Contains(name) ? TerminalKind.BuiltInScalar : TerminalKind.Other
            : declaration is ShapeDecl or EntityDecl
                ? TerminalKind.Aggregate
                : TerminalKind.Other;

    /// <summary>The subject a pattern over a union already in hand is
    /// checked against: the handling form's error union (§4.2), read in the
    /// module that declares it.</summary>
    public static DeclaredTypeSubject OfUnion(VariantDomain domain) => Union(domain);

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
