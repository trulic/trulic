using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// One union-like declaration's variant domain: its name and its EFFECTIVE
/// variants — for an error, the declared variants plus the extern-injected
/// <c>Unexpected</c> and (when the error is a transition rejection type) the
/// injected <c>InvalidState</c>, exactly the set the emitted C# type carries
/// (<c>CSharpEmitter.BuildEffectiveErrorDecl</c>). Produced only by
/// <see cref="VariantDomains"/>; consumers never re-derive it from raw
/// declarations (#613).
/// </summary>
internal sealed record VariantDomain(
    string Name,
    bool IsError,
    IReadOnlyList<UnionVariant> EffectiveVariants)
{
    /// <summary>
    /// The module that DECLARED this domain, when the producing lookup knew it
    /// (<c>"builtin"</c> for <c>ExternFault</c>). Null only where a caller built
    /// a domain without a module in hand.
    /// <para>
    /// Nominal identity is not enough once two lookups can reach DIFFERENT
    /// modules: a consumer's own <c>Status</c> and a dependency's hidden
    /// <c>Status</c> are distinct types that share a name, and comparing names
    /// alone silently equates them (PR #624 review, round 12). Module + name is
    /// the identity, not the AST reference — analyses run over UFCS-rewritten
    /// copies while symbol tables hold the originals, so reference equality is
    /// not stable across the two.
    /// </para>
    /// </summary>
    public string? DeclaringModule { get; init; }

    /// <summary>Whether two domains denote the SAME declared type. Falls back to
    /// name comparison only when a side's declaring module is unknown — there is
    /// nothing sharper to say then, and the pre-identity behaviour is the
    /// conservative one (it equates, so the refusal declines).</summary>
    public bool SameAs(VariantDomain other)
    {
        if (!string.Equals(Name, other.Name, StringComparison.Ordinal))
            return false;
        if (DeclaringModule is null || other.DeclaringModule is null)
            return true;
        return string.Equals(DeclaringModule, other.DeclaringModule, StringComparison.Ordinal);
    }

    /// <summary>The variant named <paramref name="variantName"/>, or null when
    /// the domain does not carry it.</summary>
    public UnionVariant? Variant(string variantName)
    {
        for (var i = 0; i < EffectiveVariants.Count; i++)
            if (string.Equals(EffectiveVariants[i].Name, variantName, StringComparison.Ordinal))
                return EffectiveVariants[i];
        return null;
    }

    /// <summary>Whether the domain carries a variant named
    /// <paramref name="variantName"/>.</summary>
    public bool Declares(string variantName) => Variant(variantName) is not null;

    /// <summary>The payload fields of <paramref name="variantName"/>, or null
    /// when the domain does not carry it.</summary>
    public IReadOnlyList<FieldDecl>? PayloadOf(string variantName) => Variant(variantName)?.Fields;
}

/// <summary>
/// A module-level, name-keyed index of every variant domain visible to one
/// module: the module's own union/error declarations first, then its direct
/// imports in order (imports are not transitive), then the <c>ExternFault</c>
/// built-in. <see cref="Domains"/> preserves that scope order — including
/// same-named domains from different modules — so a consumer with its own
/// collision policy (first-wins, ambiguity tracking) can apply it;
/// <see cref="DomainOf(string)"/> is the shared first-wins lookup.
/// </summary>
internal sealed class VariantDomainIndex
{
    private readonly List<VariantDomain> _domains;
    private readonly Dictionary<string, VariantDomain> _byName;

    internal VariantDomainIndex(List<VariantDomain> domains)
    {
        _domains = domains;
        _byName = new Dictionary<string, VariantDomain>(domains.Count, StringComparer.Ordinal);
        foreach (var domain in domains)
            if (!_byName.ContainsKey(domain.Name))
                _byName[domain.Name] = domain;
    }

    /// <summary>Every visible domain, in scope order (module first, then
    /// imports in declaration order, then built-ins). May contain more than
    /// one domain per name.</summary>
    public IReadOnlyList<VariantDomain> Domains => _domains;

    /// <summary>The first visible domain named <paramref name="ownerName"/>
    /// (the module's own declaration shadows a same-named import), or null.</summary>
    public VariantDomain? DomainOf(string ownerName) =>
        _byName.TryGetValue(ownerName, out var domain) ? domain : null;
}

/// <summary>
/// The single owner of "does this variant name exist / who owns it / what is
/// its payload" (#613). Three PRs in a row fixed a consumer that answered that
/// question from raw declarations where it needed the effective set, or from
/// an index that missed <c>ErrorDecl</c> entirely; this class replaces those
/// per-consumer re-derivations with two lookups:
/// <list type="bullet">
///   <item><see cref="DomainOf(SymbolEntry?, SymbolTable)"/> — symbol-keyed,
///   for analyzers that hold a <see cref="SymbolTable"/> (seeded from
///   <c>TransitionAnalyzer.SubjectUnionOf</c>, which it absorbs);</item>
///   <item><see cref="BuildIndex(ModuleDecl, IReadOnlyList{ModuleDecl}?, IReadOnlyDictionary{string, ModuleDecl}?, bool)"/>
///   — name-keyed, for the symbol-less code-gen path and for emitters, built
///   once per module from its visible declaration scope.</item>
/// </list>
/// Author-facing validation and rendering (reserved-name checks, formatting,
/// declaration emission, doc emitters) legitimately stay on the raw AST: they
/// must see exactly what the author wrote, and injecting compiler-synthesised
/// variants there would be the opposite bug. <c>VariantOwnershipRatchetTests</c>
/// freezes both populations.
/// </summary>
internal static class VariantDomains
{
    /// <summary>The declaring-module name every built-in domain carries — the
    /// same string <see cref="SymbolTable"/> stamps on a built-in entry, so a
    /// symbol-keyed and a name-keyed lookup of <c>ExternFault</c> compare
    /// equal.</summary>
    internal const string BuiltInModule = "builtin";

    /// <summary>
    /// A backstop bound on <see cref="ResolveThroughAliases"/>. Termination is
    /// primarily by CYCLE DETECTION — a name already visited ends the walk — so
    /// this only bounds a pathologically long acyclic chain. It is deliberately
    /// far above any plausible alias depth, because a cap that bites is a cap
    /// that makes two consumers of the same chain disagree.
    /// </summary>
    internal const int AliasChainDepthCap = 1024;

    /// <summary>
    /// The variant domain a TYPE NAME denotes, following alias chains: a
    /// refined alias RENAMES its base, so <c>type StatusAlias: Status</c>
    /// denotes exactly <c>Status</c>'s variant domain, and a chain of aliases
    /// denotes the domain at its end.
    /// <para>
    /// This is the one alias walk for the question "what variants does this
    /// declared type have". Each consumer supplies <paramref name="step"/> —
    /// ONE lookup per hop, in ITS scope and under ITS ambiguity guard,
    /// answering with the domain the name denotes directly or, failing that,
    /// the base type of the alias it names — and inherits the termination rule
    /// and the depth cap. Consumers kept private copies of this loop before,
    /// and the PATTERN side had none at all, which is exactly the split #620
    /// reports: the value rule (TRULIC2099) resolved alias-typed positions
    /// while pattern qualification and the emitter stopped at the alias name.
    /// </para>
    /// <para>
    /// <paramref name="aliasHops"/> is the number of hops ACTUALLY WALKED — the
    /// number of <c>.Value</c> unwraps the emitted C# needs to get from the
    /// alias struct to whatever the chain ends at. It is reported whether or not
    /// a domain resolved, so a consumer that only wants the chain length (the
    /// emitter's primitive-alias unwrap) can use this same walk instead of
    /// keeping a second one.
    /// </para>
    /// <para>
    /// TERMINATION IS BY CYCLE DETECTION, with the depth cap only as a backstop,
    /// and the destination reached by the last permitted hop IS inspected. Both
    /// halves matter: a cap that stops one hop short of the destination returns
    /// "no domain" for a chain whose unwrap depth another walk happily reports,
    /// and the emitter then unwraps a subject whose patterns went unqualified —
    /// the exact analyzer/emitter divergence #620 is about, reintroduced at the
    /// boundary. One rule, one place.
    /// </para>
    /// <typeparam name="TDomain">What the consumer's lookup yields — the shared
    /// <see cref="VariantDomain"/> for the symbol-table consumers, or a
    /// consumer-local record where the walk feeds code generation.</typeparam>
    /// </summary>
    internal static TDomain? ResolveThroughAliases<TDomain>(
        string typeName,
        Func<string, (TDomain? Domain, TypeRef? AliasBase)> step,
        out int aliasHops)
        where TDomain : class
    {
        if (step is null) throw new ArgumentNullException(nameof(step));

        aliasHops = 0;
        var name = typeName;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (visited.Add(name) && visited.Count <= AliasChainDepthCap)
        {
            var (domain, aliasBase) = step(name);
            if (domain is not null)
                return domain;
            if (aliasBase is null)
                return null;
            name = aliasBase.Name;
            aliasHops++;
        }
        return null;
    }

    /// <summary>
    /// The union / error a resolved type entry denotes, carrying its EFFECTIVE
    /// variants, or null when the entry is not a union at all. Injection here
    /// is judged from the symbol table's scope: extern functions visible to it
    /// inject <c>Unexpected</c>, and membership in
    /// <see cref="SymbolTable.TransitionRejectionUnions"/> injects
    /// <c>InvalidState</c> (#415) — the same variants the emitted type carries.
    /// </summary>
    internal static VariantDomain? DomainOf(SymbolEntry? entry, SymbolTable symbols)
    {
        // The entry's ModuleName is the DECLARING module: an import registers the
        // source table's own entry, so it travels with the declaration rather
        // than naming whoever imported it.
        return entry?.Declaration switch
        {
            UnionDecl unionDecl => new VariantDomain(unionDecl.Name, IsError: false, unionDecl.Variants)
            {
                DeclaringModule = entry.ModuleName,
            },
            ErrorDecl errorDecl => new VariantDomain(
                errorDecl.Name,
                IsError: true,
                ExternContracts.GetEffectiveErrorVariants(
                    errorDecl.Name,
                    errorDecl.Variants,
                    symbols.AllFunctions
                        .Where(f => f.Declaration is FunctionDecl)
                        .Select(f => (FunctionDecl)f.Declaration),
                    symbols.TransitionRejectionUnions.Contains(errorDecl.Name)))
            {
                DeclaringModule = entry.ModuleName,
            },
            BuiltInMarker when string.Equals(entry.Name, "ExternFault", StringComparison.Ordinal) =>
                new VariantDomain(
                    entry.Name,
                    IsError: true,
                    ExternContracts.GetEffectiveErrorVariants(
                        entry.Name,
                        [],
                        symbols.AllFunctions
                            .Where(f => f.Declaration is FunctionDecl)
                            .Select(f => (FunctionDecl)f.Declaration)))
                {
                    DeclaringModule = BuiltInModule,
                },
            _ => null,
        };
    }

    /// <summary>
    /// The injection facts a name-keyed build needs, computed once per
    /// compilation scope: every visible function (an extern returning
    /// <c>Result&lt;_, E&gt;</c> injects <c>Unexpected</c> into <c>E</c>) and
    /// every <c>(declaring module, union name)</c> a transition rejects (which
    /// gains <c>InvalidState</c>, #415) — qualified by module so a same-named
    /// union in an unrelated namespace is not falsely injected, matching
    /// <c>CSharpEmitter.BuildEffectiveErrorDecl</c>.
    /// </summary>
    internal sealed class InjectionScope
    {
        private InjectionScope(
            IReadOnlyList<FunctionDecl> functions,
            HashSet<(string Module, string Union)> transitionRejections)
        {
            Functions = functions;
            TransitionRejections = transitionRejections;
        }

        public IReadOnlyList<FunctionDecl> Functions { get; }
        public HashSet<(string Module, string Union)> TransitionRejections { get; }

        public static InjectionScope Build(IReadOnlyList<ModuleDecl> visibleModules) =>
            new(
                visibleModules.SelectMany(m => m.Declarations.OfType<FunctionDecl>()).ToList(),
                Analysis.TransitionRejections.CollectQualifiedUnions(visibleModules));
    }

    /// <summary>The effective domain of one declaration inside
    /// <paramref name="declaringModule"/>, or null for a non-union declaration.</summary>
    internal static VariantDomain? DomainOf(string declaringModule, AstNode declaration, InjectionScope scope)
    {
        return declaration switch
        {
            UnionDecl u => new VariantDomain(u.Name, IsError: false, u.Variants)
            {
                DeclaringModule = declaringModule,
            },
            ErrorDecl e => new VariantDomain(
                e.Name,
                IsError: true,
                ExternContracts.GetEffectiveErrorVariants(
                    e.Name,
                    e.Variants,
                    scope.Functions,
                    scope.TransitionRejections.Contains((declaringModule, e.Name))))
            {
                DeclaringModule = declaringModule,
            },
            _ => null,
        };
    }

    /// <summary>The <c>ExternFault</c> built-in's domain: <c>Unexpected</c>
    /// with its extern/exception/detail payload. Exposed so module-scoped
    /// consumers that enumerate visible domains themselves (the payload
    /// indexing in <see cref="ModuleAnalysis"/>) include the built-in — it has
    /// no AST declaration to enumerate, and skipping it left
    /// <c>ExternFault.Unexpected</c> match-arm bindings untypeable (PR #626
    /// review).</summary>
    internal static VariantDomain ExternFaultDomain(InjectionScope scope) =>
        new(
            "ExternFault",
            IsError: true,
            ExternContracts.GetEffectiveErrorVariants("ExternFault", [], scope.Functions))
        {
            DeclaringModule = BuiltInModule,
        };

    /// <summary>
    /// Builds the index for <paramref name="module"/>'s visible scope: its own
    /// declarations, then each DIRECT import's (imports are not transitive —
    /// a module does not re-export what it imports). When
    /// <paramref name="honorSelectiveImports"/> is set, an import's type list
    /// filters which of the source's domains contribute. Injection facts are
    /// judged across <paramref name="allModules"/> (falling back to the lookup's
    /// modules, then to <paramref name="module"/> alone), matching the
    /// cross-module scan the emitter uses for the effective error declaration.
    /// </summary>
    internal static VariantDomainIndex BuildIndex(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null,
        bool honorSelectiveImports = true)
    {
        var lookup = moduleLookup
            ?? (allModules is not null ? UfcsRewriter.BuildModuleLookup(allModules) : null);
        var visibleModules = allModules
            ?? (lookup is not null ? lookup.Values.ToList() : (IReadOnlyList<ModuleDecl>)[module]);
        var scope = InjectionScope.Build(visibleModules);

        var domains = new List<VariantDomain>();
        AddDomains(domains, module, nameFilter: null, scope);
        if (lookup is not null)
        {
            foreach (var import in module.Imports)
            {
                if (!lookup.TryGetValue(import.ModulePath, out var imported)
                    || ReferenceEquals(imported, module))
                    continue;
                var nameFilter = honorSelectiveImports && import.TypeList.Count > 0
                    ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                    : null;
                AddDomains(domains, imported, nameFilter, scope);
            }
        }
        domains.Add(ExternFaultDomain(scope));
        return new VariantDomainIndex(domains);
    }

    /// <summary>
    /// Builds the index over an explicit, already-resolved module scope (the
    /// module first, then its imports), for callers that receive the scope as
    /// a flat list (the manifest emitter, the variant-construction analyzer)
    /// rather than resolving imports themselves. Injection facts are judged
    /// across the same scope.
    /// </summary>
    internal static VariantDomainIndex BuildIndex(IReadOnlyList<ModuleDecl> scopeModules)
    {
        var scope = InjectionScope.Build(scopeModules);
        var domains = new List<VariantDomain>();
        foreach (var m in scopeModules)
            AddDomains(domains, m, nameFilter: null, scope);
        domains.Add(ExternFaultDomain(scope));
        return new VariantDomainIndex(domains);
    }

    private static void AddDomains(
        List<VariantDomain> domains, ModuleDecl module, HashSet<string>? nameFilter, InjectionScope scope)
    {
        foreach (var decl in module.Declarations)
        {
            var domain = DomainOf(module.Name, decl, scope);
            if (domain is not null && (nameFilter is null || nameFilter.Contains(domain.Name)))
                domains.Add(domain);
        }
    }
}
