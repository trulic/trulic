using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// What a declared type name denotes, for a consumer that needs only the
/// identity <see cref="PatternSlots{TSubject}"/> reads and none of a richer
/// domain model.
/// </summary>
internal sealed record DeclaredTypeSubject(PatternSubjectIdentity Identity);

/// <summary>
/// The <see cref="IPatternSubjectResolver{TSubject}"/> for consumers with no
/// domain model of their own. It ADAPTS <c>VariantDomains.DomainThroughAliases</c>
/// — the owner of "walk this type name's alias chain and say whether it lands
/// on a union or a terminal" — and derives nothing: the alias walk, the
/// effective-variant enumeration and the built-in question all stay there.
/// <para>
/// A consumer that already owns a domain model adapts THAT instead, next to it,
/// rather than re-deriving resolution here — <c>TransitionAnalyzer</c>'s
/// literal-pattern rule does exactly that.
/// </para>
/// </summary>
internal sealed class DeclaredTypeSubjects(
    SymbolTable symbols,
    IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
    string? consumingModule)
    : IPatternSubjectResolver<DeclaredTypeSubject>
{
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
                : Terminal(declaredTypeName);
        }

        var domain = VariantDomains.DomainThroughAliases(
            declaredTypeName, symbols, moduleLookup, consumingModule, out var terminal);
        if (domain is not null)
            return Union(domain);
        return terminal is { } scoped ? Terminal(scoped.Name) : null;
    }

    public PatternSubjectIdentity IdentityOf(DeclaredTypeSubject subject) => subject.Identity;

    /// <summary>Declines: a declared type NAME carries no type argument.</summary>
    public DeclaredTypeSubject? OptionPayload(DeclaredTypeSubject subject) => null;

    private static DeclaredTypeSubject Union(VariantDomain domain) =>
        new(new PatternSubjectIdentity(
            HasVariants: true,
            UnionName: domain.Name,
            UnionDeclaringModule: domain.DeclaringModule,
            TerminalTypeName: null));

    private static DeclaredTypeSubject Terminal(string name) =>
        new(new PatternSubjectIdentity(
            HasVariants: false,
            UnionName: null,
            UnionDeclaringModule: null,
            TerminalTypeName: name));
}
