using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// One union-like declaration's variant domain: its name and its EFFECTIVE
/// variants — for an error, the declared variants plus the extern-injected
/// <c>Unexpected</c>, exactly the set the emitted C# type carries
/// (<c>CSharpEmitter.BuildEffectiveErrorDecl</c>). Produced only by
/// <see cref="VariantDomains"/>; consumers never re-derive it from raw
/// declarations (#613).
/// </summary>
internal sealed record VariantDomain(
    string Name,
    bool IsError,
    IReadOnlyList<UnionVariant> EffectiveVariants)
{
    public IReadOnlyList<string> TypeParameters { get; init; } = [];

    /// <summary>
    /// Whether the declaration is an <c>enum</c> (#353): a closed constant set
    /// that emits as a C# <c>enum</c>, so its members are constants
    /// (<c>Owner.Member</c>) rather than backing records under a
    /// <c>Variants</c> holder. Consumers that spell the emitted form read this
    /// flag; everything that reasons over the case set does not need to.
    /// </summary>
    public bool IsEnum { get; init; }

    /// <summary>
    /// The module that DECLARED this domain, when the producing lookup knew it
    /// (<c>"builtin"</c> for <c>ExternFault</c>). Null only where a caller built
    /// a domain without a module in hand.
    /// <para>
    /// Nominal identity is not enough once two lookups can reach DIFFERENT
    /// modules: a consumer's own <c>Status</c> and a dependency's hidden
    /// <c>Status</c> are distinct types that share a name, and comparing names
    /// alone silently equates them. Module + name is
    /// the identity, not the AST reference — analyses run over UFCS-rewritten
    /// copies while symbol tables hold the originals, so reference equality is
    /// not stable across the two.
    /// </para>
    /// </summary>
    public string? DeclaringModule { get; init; }

    /// <summary>
    /// Whether the domain is the rejections a constrained alias's checks name
    /// INLINE (#751): <c>type WireId: Integer check … rejects OutOfRange</c>
    /// gives the domain <c>WireId</c> with the member <c>OutOfRange</c>. Such a
    /// domain is an error channel only. It is not a value union, so the
    /// name-keyed <see cref="VariantDomainIndex.DomainOf(string)"/> never
    /// answers with it: a subject typed <c>WireId</c> is an integer, not a
    /// union. <see cref="VariantDomainIndex.AliasRejectionsOf(string)"/> does.
    /// A shape's or an entity's inline rejections (<c>Account.Negative</c>)
    /// are such a domain too: the flag names the kind of channel, a type's
    /// own rejections, whatever declares them.
    /// </summary>
    public bool IsAliasRejection { get; init; }

    /// <summary>Whether two domains denote the SAME declared type. Falls back to
    /// name comparison only when a side's declaring module is unknown — there is
    /// nothing sharper to say then, and the pre-identity behaviour is the
    /// conservative one (it equates, so the refusal declines).</summary>
    public bool SameAs(VariantDomain other)
    {
        if (!string.Equals(Name, other.Name, StringComparison.Ordinal))
            return false;
        if (IsAliasRejection != other.IsAliasRejection)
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
        // A generic union's type case spelled at an instantiation (#1241,
        // D8): `List<Integer>` is the case `List<T>` of `Loaded<T>`. One case
        // at most fits a spelling, because two that one instantiation could
        // make one type are refused (TRULIC2166). Which instantiation is the
        // subject's own is the typing pass's to check.
        if (TypeParameters.Count > 0 && variantName.IndexOf('<') >= 0)
            for (var i = 0; i < EffectiveVariants.Count; i++)
                if (UnionCases.TypeOf(EffectiveVariants[i]) is { } declared
                    && UnionCases.Spells(declared, variantName, TypeParameters))
                    return EffectiveVariants[i];
        return null;
    }

    /// <summary>The name of the variant <paramref name="variantName"/> names
    /// as the domain declares it (a generic type case spelled at an
    /// instantiation names its declared case), or the name itself where the
    /// domain carries none.</summary>
    public string CaseName(string variantName) => Variant(variantName)?.Name ?? variantName;

    /// <summary>Whether the domain carries a variant named
    /// <paramref name="variantName"/>.</summary>
    public bool Declares(string variantName) => Variant(variantName) is not null;

    /// <summary>The type a type case named <paramref name="caseName"/>
    /// holds (#1241, D8), or null where the case is inline or absent.</summary>
    public TypeRef? TypeCaseOf(string caseName) => Variant(caseName) is { } variant ? UnionCases.TypeOf(variant) : null;

    /// <summary>Whether the domain lists a type among its cases (#1241, D8),
    /// so its values are a wrapper over the case's value.</summary>
    public bool HasTypeCases => EffectiveVariants.Any(variant => UnionCases.TypeOf(variant) is not null);

    /// <summary>The payload fields of <paramref name="variantName"/>, or null
    /// when the domain does not carry it.</summary>
    public IReadOnlyList<FieldDecl>? PayloadOf(string variantName) => Variant(variantName)?.Fields;
}

/// <summary>
/// A module-level, name-keyed index of every variant domain visible to one
/// module: the module's own union/error declarations first, then its direct
/// imports in order (imports are not transitive), then the <c>ExternFault</c>
/// built-in. <see cref="Domains"/> preserves that scope order — including
/// same-named domains from different modules. A consumer with its own
/// collision policy (first-wins, ambiguity tracking) applies it over
/// <see cref="Visible"/> for a type name and over <see cref="CaseCandidates"/> for a
/// case name; <see cref="DomainOf(string)"/> is the shared first-wins lookup.
/// </summary>
internal sealed class VariantDomainIndex
{
    private readonly List<VariantDomain> _domains;
    private readonly Dictionary<string, VariantDomain> _byName;
    private readonly List<VariantDomain> _aliasRejections;
    private readonly Dictionary<string, VariantDomain> _aliasRejectionsByName;
    private readonly ModuleDecl? _module;
    private readonly IReadOnlyDictionary<string, ModuleDecl>? _moduleLookup;
    private ImportBindings? _bindings;

    internal VariantDomainIndex(
        List<VariantDomain> domains,
        List<VariantDomain>? aliasRejections = null,
        ModuleDecl? module = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null,
        ISet<VariantDomain>? hidden = null,
        IEnumerable<string>? nameableTypes = null)
    {
        _module = module;
        _moduleLookup = moduleLookup;
        _domains = domains;
        _aliasRejections = aliasRejections ?? [];
        _hidden = hidden;
        // A type name has one owner across every kind of declaration: an
        // imported private union, error, checked alias or record yields the
        // name to any declaration the module can name, of any kind, and keeps
        // it only alone, so TRULIC2176 can still name it.
        var nameable = new HashSet<string>(nameableTypes ?? [], StringComparer.Ordinal);
        bool Yields(VariantDomain domain) => hidden is not null && hidden.Contains(domain) && nameable.Contains(domain.Name);
        _byName = new Dictionary<string, VariantDomain>(domains.Count, StringComparer.Ordinal);
        foreach (var domain in domains)
            if (!Yields(domain) && !_byName.ContainsKey(domain.Name))
                _byName[domain.Name] = domain;
        Visible = hidden is null || hidden.Count == 0 ? domains : domains.Where(domain => !Yields(domain)).ToList();
        _aliasRejectionsByName = new Dictionary<string, VariantDomain>(StringComparer.Ordinal);
        foreach (var domain in _aliasRejections)
            if (!Yields(domain) && !_aliasRejectionsByName.ContainsKey(domain.Name))
                _aliasRejectionsByName[domain.Name] = domain;
    }

    /// <summary>Whether <paramref name="domain"/> is another module's private
    /// declaration, which no import can bring in and no help may tell the
    /// module to write.</summary>
    internal bool IsForeignPrivate(VariantDomain domain) => _hidden?.Contains(domain) == true;

    /// <summary>Every visible alias's, shape's and entity's inline rejections
    /// (#751), in the same scope order as <see cref="Domains"/>. Kept apart
    /// from it: neither an alias nor a record is a union, so a consumer that
    /// reasons over value unions never meets one.</summary>
    public IReadOnlyList<VariantDomain> AliasRejections => _aliasRejections;

    /// <summary>The inline rejections of the first visible alias, shape or
    /// entity named <paramref name="aliasName"/>, or null when it names
    /// none.</summary>
    public VariantDomain? AliasRejectionsOf(string aliasName) =>
        _aliasRejectionsByName.TryGetValue(aliasName, out var domain) ? domain : null;

    /// <summary>Every visible domain, in scope order (module first, then
    /// imports in declaration order, then built-ins). May contain more than
    /// one domain per name.</summary>
    public IReadOnlyList<VariantDomain> Domains => _domains;

    /// <summary><see cref="Domains"/> without an imported private domain whose
    /// name a public one holds, which <see cref="DomainOf(string)"/> never
    /// answers with. A consumer that resolves a name over this scope by its own
    /// policy reads this list, so it agrees with <see cref="DomainOf(string)"/>.</summary>
    public IReadOnlyList<VariantDomain> Visible { get; }

    private readonly ISet<VariantDomain>? _hidden;

    /// <summary>
    /// The unions and errors (<c>Domains</c>) and the alias and record rejections
    /// (<c>AliasRejections</c>) that declare <paramref name="caseName"/>, as a lookup
    /// by CASE name reads them. An imported private declaration of any type name
    /// yields the case to one the module can name, as <see cref="DomainOf(string)"/>
    /// yields a type name, and answers only where nothing else declares the case,
    /// so TRULIC2176 still names it there.
    /// </summary>
    public (IReadOnlyList<VariantDomain> Domains, IReadOnlyList<VariantDomain> AliasRejections) CaseCandidates(string caseName)
    {
        var domains = _domains.Where(domain => domain.Declares(caseName)).ToList();
        var aliasRejections = _aliasRejections.Where(domain => domain.Declares(caseName)).ToList();
        if (_hidden is { Count: > 0 } hidden
            && domains.Concat(aliasRejections).Any(domain => !hidden.Contains(domain)))
        {
            domains.RemoveAll(hidden.Contains);
            aliasRejections.RemoveAll(hidden.Contains);
        }
        return (domains, aliasRejections);
    }

    /// <summary>The module whose scope the index holds, or null for an index built
    /// over a flat module list.</summary>
    internal ModuleDecl? Module => _module;

    /// <summary>Whether <paramref name="name"/> is a built-in type, or a type
    /// the index's module or a module it imports declares, also one an import
    /// list leaves out. True for an index over a flat module list, which
    /// cannot tell.</summary>
    internal bool KnowsType(string name)
    {
        if (SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true) || _module is null || _moduleLookup is null)
            return true;
        bool Declares(ModuleDecl module) => module.Declarations.Any(d => VariantDomains.DeclaredTypeName(d) == name);
        return Declares(_module)
            || _module.Imports.Any(i => _moduleLookup.TryGetValue(i.ModulePath, out var imported) && Declares(imported));
    }

    /// <summary>The first visible domain named <paramref name="ownerName"/>
    /// (the module's own declaration shadows a same-named import), or null.
    /// An imported private domain yields the name to a public one, as
    /// <see cref="VariantDomains.ResolveTypeOwnership"/> does, and answers only
    /// where no public domain holds it.</summary>
    public VariantDomain? DomainOf(string ownerName) =>
        _byName.TryGetValue(ownerName, out var domain) ? domain : null;

    /// <summary>The module prefixes the index's module binds, built from the
    /// same module and lookup as its domains, so a qualified owner resolves
    /// against one scope (<see cref="RejectionScope"/>). Null for an index
    /// built over a flat module list, which no module's imports shape.</summary>
    public ImportBindings? Bindings =>
        _module is null
            ? null
            : System.Threading.Volatile.Read(ref _bindings)
                ?? InitializeBindings();

    private ImportBindings InitializeBindings()
    {
        var built = ImportBindings.For(_module!, _moduleLookup);
        return System.Threading.Interlocked.CompareExchange(ref _bindings, built, null) ?? built;
    }
}

/// <summary>
/// The module prefixes a qualified reference may carry inside one module, each
/// mapped to the module it BINDS. Two families:
/// <list type="bullet">
///   <item>Every spelling that names an IMPORT, from
///   <see cref="QualifiersOf"/> — the <c>as</c> alias when one is written, the
///   module path's last segment, and the full dotted path.
///   <c>SymbolTable.ImportFrom</c> registers exactly this list, so the two
///   cannot bind different sets.</item>
///   <item>The module's OWN name, for its own declarations. The symbol table
///   has no counterpart here; <c>Register</c> binds bare names.</item>
/// </list>
/// That one asymmetry is deliberate, and it is wider in SYNTAX only, never in
/// VISIBILITY. A prefix here is a MODULE reference rather than a type spelling
/// (the emitter has accepted a module path in that position since #624). A
/// module qualifier reaches every type its module declares, also one the
/// import list leaves out: the list names what is visible BARE (#694).
/// <c>ImportBindingsAgreementTests</c> pins each family against the table.
/// <para>
/// This exists because a prefix and the owner it qualifies must be resolved as
/// a PAIR. Validating the prefix as a STRING and then resolving the owner name
/// independently lets the two answer about different modules: with
/// <c>import Gamma.Other { Helper }</c> and a local <c>Ev</c>,
/// <c>Gamma.Other.Ev.Started</c> passes a string check (the module path is
/// real) while the bare <c>Ev</c> resolves to the LOCAL declaration — so a
/// reference to a union the module cannot legally see was silently re-rooted
/// onto one it can, compiling clean and selecting the wrong arm. Consulting the
/// binding for both halves is what stops them disagreeing.
/// </para>
/// <para>
/// A prefix two imports could claim is POISONED rather than resolved
/// first-wins: nothing determines which module the author meant, and taking one
/// would state a binding that was never established.
/// </para>
/// </summary>
internal sealed class ImportBindings
{
    private const string Ambiguous = "\0ambiguous";

    /// <summary>Keyed by the SPELLING an author writes — <c>(prefix, member)</c>
    /// — because that is the granularity the binding actually has.</summary>
    private readonly Dictionary<(string Prefix, string Member), string> _declaringModuleByQualifiedName;

    /// <summary>The spellings a qualifier binds only to a type its import
    /// list leaves out.</summary>
    private readonly HashSet<(string Prefix, string Member)> _hidden;

    /// <summary>Each module prefix, mapped to the module it names.</summary>
    private readonly Dictionary<string, string> _moduleByPrefix;

    private ImportBindings(
        Dictionary<(string Prefix, string Member), string> byQualifiedName,
        HashSet<(string Prefix, string Member)>? hidden = null,
        Dictionary<string, string>? moduleByPrefix = null)
    {
        _declaringModuleByQualifiedName = byQualifiedName;
        _hidden = hidden ?? [];
        _moduleByPrefix = moduleByPrefix ?? [];
    }

    /// <summary>
    /// The QUALIFIERS one import binds, in the order
    /// <c>docs/language-reference.md</c> §"Qualified names" lists them: the
    /// <c>as</c> alias when one is written, the module path's last segment, and
    /// the full dotted path. Distinct, because a single-segment path and an
    /// absent alias both collapse two spellings onto one.
    /// <para>
    /// AN ALIAS ADDS A SPELLING. It does not replace the other two.
    /// </para>
    /// <para>
    /// Read by <c>SymbolTable.ImportFrom</c>, <see cref="ImportBindings.For"/>,
    /// <c>CSharpEmitter.BuildCrossModuleFunctionContext</c>,
    /// <c>ExpressionEmitter.BuildImportedTypesByQualifier</c>,
    /// <c>UfcsRewriter.ModuleQualifiers</c> and <c>ModuleAnalysis</c>'s
    /// qualified-callee offers; by <c>UndefinedReferenceAnalyzer</c> projected
    /// to HEADS. Consumer-specific filters — shadowing, visibility — apply
    /// AFTER the list and never inside it.
    /// </para>
    /// <para>
    /// ONE map deliberately does not read it. <c>IntentInferrer</c> builds
    /// <c>alias = Alias ?? last segment</c>, so an alias replaces the short
    /// name. It answers which module a function EMITS for — a positive claim,
    /// where an over-approximate prefix is a wrong answer rather than a missed
    /// refusal. Widening it needs its own red test.
    /// </para>
    /// <para>
    /// The list is one place because two lists diverged, and a consumer that
    /// re-derives it is how that recurs (#714).
    /// </para>
    /// </summary>
    internal static IReadOnlyList<string> QualifiersOf(ImportDecl import)
    {
        if (import is null) throw new ArgumentNullException(nameof(import));

        var qualifiers = new List<string>(3);
        void Add(string? spelling)
        {
            if (!string.IsNullOrEmpty(spelling)
                && !qualifiers.Contains(spelling!, StringComparer.Ordinal))
            {
                qualifiers.Add(spelling!);
            }
        }

        Add(import.Alias);
        Add(LastSegment(import.ModulePath));
        Add(import.ModulePath);
        return qualifiers;
    }

    /// <summary>
    /// Whether <paramref name="import"/> brings <paramref name="function"/>,
    /// a function of the module it names, into the importing module: the
    /// import's list admits it and another module may call it (#1247). Every
    /// index and resolver of a call reads this, so another module's private
    /// function is no callee, and its name yields to another imported
    /// module's public function, alias conversion or case, and to an
    /// intrinsic member.
    /// </summary>
    internal static bool Brings(ImportDecl import, FunctionDecl function) =>
        Admits(import, function) && function.Visibility.IsImportable();

    /// <summary>Whether <paramref name="function"/> is a private function
    /// <paramref name="import"/> admits by its list but does not bring in
    /// (<see cref="Brings"/>). A resolver names it only where nothing else
    /// answers a call, so the call is refused as private (TRULIC2176) rather
    /// than as undefined.</summary>
    internal static bool Hides(ImportDecl import, FunctionDecl function) =>
        Admits(import, function) && !function.Visibility.IsImportable();

    private static bool Admits(ImportDecl import, FunctionDecl function) =>
        import.TypeList.Count == 0 || import.TypeList.Contains(function.Name);

    /// <summary>Bindings of no module: every prefix binds nothing, so only an
    /// owner written without a qualifier resolves.</summary>
    internal static ImportBindings Empty { get; } = new([]);

    internal static ImportBindings For(
        ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        var bound = new Dictionary<(string, string), string>();
        var hidden = new Dictionary<(string, string), string>();
        var modules = new Dictionary<string, string>(StringComparer.Ordinal);

        void Name(string prefix, string target)
        {
            if (string.IsNullOrEmpty(prefix))
                return;
            modules[prefix] = modules.TryGetValue(prefix, out var existing)
                && !string.Equals(existing, target, StringComparison.Ordinal) ? Ambiguous : target;
        }

        void BindMembers(
            Dictionary<(string, string), string> into, string prefix, ModuleDecl target, HashSet<string>? listed,
            bool listedOnly)
        {
            if (string.IsNullOrEmpty(prefix))
                return;
            foreach (var member in DeclaredTypeNames(target))
            {
                if (listed is not null && listed.Contains(member) != listedOnly)
                    continue;
                var key = (prefix, member);
                if (into.TryGetValue(key, out var existing))
                {
                    // Only a collision on the SAME member is undetermined.
                    if (!string.Equals(existing, target.Name, StringComparison.Ordinal))
                        into[key] = Ambiguous;
                    continue;
                }
                into[key] = target.Name;
            }
        }

        BindMembers(bound, module.Name, module, listed: null, listedOnly: true);
        Name(module.Name, module.Name);
        if (moduleLookup is not null)
        {
            foreach (var import in module.Imports)
            {
                if (!moduleLookup.TryGetValue(import.ModulePath, out var imported)
                    || ReferenceEquals(imported, module))
                    continue;
                // A module qualifier reaches every type its module declares; the
                // import list names what is visible bare (language reference,
                // "Qualified names"). A type an import lists wins its spelling
                // over a type another import under the same qualifier leaves out.
                var listed = import.TypeList.Count > 0
                    ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                    : null;
                foreach (var qualifier in QualifiersOf(import))
                {
                    Name(qualifier, imported.Name);
                    BindMembers(bound, qualifier, imported, listed, listedOnly: true);
                    if (listed is not null)
                        BindMembers(hidden, qualifier, imported, listed, listedOnly: false);
                }
            }
        }
        var hiddenOnly = new HashSet<(string, string)>();
        foreach (var entry in hidden)
        {
            if (!bound.ContainsKey(entry.Key))
            {
                bound[entry.Key] = entry.Value;
                hiddenOnly.Add(entry.Key);
            }
        }

        return new ImportBindings(bound, hiddenOnly, modules);
    }

    /// <summary>
    /// The TYPE-namespace names a module declares — the same set
    /// <c>SymbolTable.Register</c> puts in the type namespace. Written as a
    /// switch over the declaration list rather than an <c>OfType</c> sweep:
    /// this is a NAME question, and the variant-ownership ratchet reserves the
    /// enumeration idiom for consumers that read variants.
    /// </summary>
    private static IEnumerable<string> DeclaredTypeNames(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            var name = decl switch
            {
                ShapeDecl s => s.Name,
                EntityDecl e => e.Name,
                UnionDecl u => u.Name,
                EnumDecl en => en.Name,
                ErrorDecl er => er.Name,
                TraitDecl t => t.Name,
                TypeAliasDecl a => a.Name,
                TagDecl g => g.Name,
                _ => null,
            };
            if (name is not null)
                yield return name;
        }
    }

    private static string LastSegment(string path)
    {
        var index = path.LastIndexOf('.');
        return index < 0 ? path : path.Substring(index + 1);
    }

    /// <summary>The module <c>prefix.member</c> denotes, or null when the pair
    /// names nothing this module can see — or when two imports claim it.</summary>
    internal string? Bind(string prefix, string member) =>
        _declaringModuleByQualifiedName.TryGetValue((prefix, member), out var target)
        && !string.Equals(target, Ambiguous, StringComparison.Ordinal)
            ? target
            : null;

    /// <summary>Whether <c>prefix.member</c> binds a type the import list
    /// leaves out, which a rejection owner's qualifier does not reach
    /// (language reference, "Qualified names").</summary>
    internal bool Hides(string prefix, string member) =>
        Bind(prefix, member) is not null && _hidden.Contains((prefix, member));

    /// <summary>The module <paramref name="prefix"/> names, or null when it
    /// names none, or two imports claim it.</summary>
    internal string? ModuleOf(string prefix) =>
        _moduleByPrefix.TryGetValue(prefix, out var module)
        && !string.Equals(module, Ambiguous, StringComparison.Ordinal)
            ? module
            : null;

    /// <summary>Whether the name starts with a module qualifier, including
    /// one two imports claim.</summary>
    internal bool HasQualifierPrefix(string name)
    {
        for (var dot = name.IndexOf('.'); dot >= 0; dot = name.IndexOf('.', dot + 1))
            if (_moduleByPrefix.ContainsKey(name.Substring(0, dot)))
                return true;
        return false;
    }
}

/// <summary>
/// The type name an alias chain ends at, and WHERE that name got its meaning:
/// a genuine built-in, or a same-named declaration retained after TRULIC2003.
/// Two facts in one value because a caller handed only the name cannot recover
/// the second — in a foreign scope the answer depends on what that module
/// binds. A name is not an identity (#638, #639). <see cref="Declaration"/>
/// is the declaration the name binds in that scope, or null for a built-in: a
/// consumer whose own table cannot see that scope reads its kind here.
/// </summary>
internal readonly record struct TerminalType(string Name, bool IsBuiltIn, AstNode? Declaration = null);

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
/// variants there would be the opposite bug.
/// </summary>
internal static class VariantDomains
{
    /// <summary>The declaring-module name every built-in domain carries — the
    /// same string <see cref="SymbolTable"/> stamps on a built-in entry, so a
    /// symbol-keyed and a name-keyed lookup of <c>ExternFault</c> compare
    /// equal.</summary>
    internal const string BuiltInModule = "builtin";

    /// <summary>
    /// The variant domain a TYPE NAME denotes, following alias chains: a
    /// refined alias RENAMES its base, so <c>type StatusAlias: Status</c>
    /// denotes exactly <c>Status</c>'s variant domain, and a chain of aliases
    /// denotes the domain at its end.
    /// <para>
    /// This owns TWO rules, not one. TERMINATION — cycle detection, with no
    /// depth cap, the destination always inspected, and the hop count. And
    /// SCOPE CONTINUATION — each hop after the first resolves in the module that
    /// DECLARED the alias just followed, which the walk enforces by CHOOSING THE
    /// LOOKUP rather than by handing the scope to one lambda and hoping.
    /// </para>
    /// <para>
    /// TERMINATION IS CYCLE DETECTION, not a depth cap. Every iteration either
    /// returns or adds a new <c>(name, scope)</c> pair to <c>visited</c>, and
    /// both components are drawn from the finite set of declarations in the
    /// analysis set — so the walk halts on every input, including a chain that
    /// is pathologically long but acyclic. A hop cap is a defect rather than
    /// belt-and-braces: past it an ACYCLIC chain silently truncates — measured,
    /// a 33-hop chain passes analysis and emits C# that fails with
    /// CS0103, because the union stops resolving and the arms go unqualified
    /// while the subject is still unwrapped. A depth limit is defensible;
    /// silently miscompiling past it is not.
    /// </para>
    /// <para>
    /// THE SCOPE IS NOT A PARAMETER A CONSUMER MAY DISCARD. With one
    /// <c>step(name, scopeModule)</c>, a lambda that writes <c>_</c> for the
    /// second argument silently resolves every hop in the CONSUMER's table.
    /// Measured, that is a live correctness divergence,
    /// not a theoretical one — see the remarks on
    /// <c>TransitionAnalyzer.ResolveAliasChain</c> for the two faces and the
    /// module shape that reaches them. So the walk takes TWO lookups:
    /// <paramref name="stepAtHome"/> for a hop in the consuming module's own
    /// scope, and <paramref name="stepInDeclaringModule"/> for a hop that has
    /// left it, which is handed a NON-NULL module name it cannot mistake for
    /// home. A consumer with no cross-scope lookup passes null and the walk
    /// DECLINES at the boundary. Declining is correct; silently re-resolving
    /// somewhere else is not.
    /// </para>
    /// <para>
    /// Scope continuation lives here because an import filter answers
    /// "what may the consumer SPELL", and a consumer left to itself lets it
    /// gate "how does a visible type UNFOLD". Once <c>SA</c> is visible, the
    /// union it renames is an internal property of <c>SA</c> and the consumer's
    /// import list has no vote on it. Threading the scope through the owner
    /// makes that a parameter a consumer must answer rather than a rule it must
    /// rediscover. <c>AliasWalkConvergenceTests</c> is the safety net beside it:
    /// it freezes the owner's call sites and, per file, the number of alias
    /// traversals and domain lookups, so a new walk fails the build whether it
    /// lands in a new file or inside one already listed. It is a TEXTUAL gate
    /// with a stated residual — it is not what makes the rule hold, and it
    /// documents its own limits; read it before relying on it.
    /// </para>
    /// <para>
    /// Either lookup answers with the domain the name denotes in the scope it
    /// was asked about, or the base AND DECLARING MODULE of the alias it names.
    /// The cycle key is the <c>(name, scope)</c> pair, so the same name in two
    /// scopes is two distinct hops.
    /// <paramref name="consumingModule"/> is the module doing the resolving:
    /// the walk uses it to canonicalise a hop that stays at home back to the
    /// null spelling, so one scope can never be keyed two ways — and so an alias
    /// declared at home routes to <paramref name="stepAtHome"/> rather than
    /// being treated as foreign. Pass null when the consumer has no module
    /// identity (a synthetic fixture).
    /// </para>
    /// <para>
    /// <paramref name="aliasHops"/> is the number of hops ACTUALLY WALKED — the
    /// number of <c>.Value</c> unwraps the emitted C# needs to get from the
    /// alias struct to whatever the chain ends at. It is reported whether or not
    /// a domain resolved, so a consumer that only wants the chain length (the
    /// emitter's primitive-alias unwrap) can use this same walk instead of
    /// keeping a second one.
    /// </para>
    /// <typeparam name="TDomain">What the consumer's lookup yields — the shared
    /// <see cref="VariantDomain"/> for the symbol-table consumers, or a
    /// consumer-local record where the walk feeds code generation.</typeparam>
    /// </summary>
    internal static TDomain? ResolveThroughAliases<TDomain>(
        string typeName,
        string? consumingModule,
        Func<string, (TDomain? Domain, TypeRef? AliasBase, string? DeclaringModule)> stepAtHome,
        Func<string, string, (TDomain? Domain, TypeRef? AliasBase, string? DeclaringModule)>?
            stepInDeclaringModule,
        out int aliasHops)
        where TDomain : class
    {
        if (stepAtHome is null) throw new ArgumentNullException(nameof(stepAtHome));

        aliasHops = 0;
        var name = typeName;
        string? scopeModule = null;
        var visited = new HashSet<(string Name, string? Scope)>();
        while (true)
        {
            if (!visited.Add((name, scopeModule)))
                return null;                                  // cycle
            // The destination is ALWAYS inspected. WHICH lookup inspects it is
            // the walk's decision, not the consumer's: a hop that has left the
            // consuming module can only be answered by a lookup that was told
            // WHERE, and a consumer that has none stops here rather than
            // resolving the name somewhere it does not belong.
            if (scopeModule is not null && stepInDeclaringModule is null)
                return null;
            var (domain, aliasBase, declaringModule) = scopeModule is null
                ? stepAtHome(name)
                : stepInDeclaringModule!(name, scopeModule);
            if (domain is not null)
                return domain;
            if (aliasBase is null)
                return null;                                  // chain ended at a non-domain
            // Continue where the alias was WRITTEN, not where it was used —
            // CANONICALLY. "The consuming module's own scope" is spelled null,
            // and a consumer that reports its own module by name means the same
            // thing; leaving both spellings live made the cycle key
            // non-canonical, so `type A: B; type B: A` in one module walked
            // (A,null) → (B,M) → (A,M) → (B,M) and reported three hops for two
            // distinct aliases. Hop count is the emitted `.Value` unwrap depth,
            // so that is the #620 failure class the walk exists to close.
            //
            // Collapsing on NAME alone would be wrong in the other direction: a
            // chain may legitimately revisit a name in a DIFFERENT scope — a
            // consumer alias whose base resolves, one module along, to a
            // same-named union — and a name-keyed set would call that a cycle
            // and decline a resolvable chain.
            scopeModule = string.Equals(declaringModule, consumingModule, StringComparison.Ordinal)
                ? null
                : declaringModule;
            name = aliasBase.Name;
            aliasHops++;
            // A malformed declaration can carry a base whose name is null or
            // empty — the parser recovers rather than dropping the declaration,
            // and this walk runs over every module the analyzer reaches,
            // including ones already holding errors. It names nothing to
            // continue into, so the walk ends here, one hop in: the hop was
            // written and its `.Value` unwrap depth still counts, but there is
            // no name to ask anyone about.
            //
            // It ends HERE and not in a step function because this loop is the
            // one place that decides what the next hop is CALLED — the step
            // functions only answer about a name they are handed. Keeping the
            // rule in a consumer makes it a rule one edit from gone.
            //
            // Measured, not assumed: with this line removed the walk hands the
            // null on and `UfcsRewriter`'s scope lookup throws
            // `ArgumentNullException`. The other four consumers resolve through
            // `SymbolTable.ResolveType`, which declines an empty name on its own
            // account, so this is the second of two guards rather than the only
            // one — but it is the one that belongs to the walk.
            if (string.IsNullOrEmpty(name))
                return null;
        }
    }

    /// <summary>
    /// The union / error a resolved type entry denotes, carrying its EFFECTIVE
    /// variants, or null when the entry is not a union at all. Injection here
    /// is judged from the symbol table's scope: extern functions visible to it
    /// inject <c>Unexpected</c> — the same variants the emitted type carries.
    /// A <c>transitions</c> block injects nothing: its <c>NotAllowed</c> lives
    /// in the block's own channel (#744).
    /// </summary>
    internal static VariantDomain? DomainOf(SymbolEntry? entry, SymbolTable symbols)
    {
        // The entry's ModuleName is the DECLARING module: an import registers the
        // source table's own entry, so it travels with the declaration rather
        // than naming whoever imported it.
        // A built-in union has no declaration to switch on — SymbolTable hands
        // back a BuiltInMarker — so it is answered by name before the switch.
        // Without this a `match` over a `Locale` subject resolved to no domain
        // and TRULIC2077 stayed silent, while the same match over a DECLARED
        // union named its missing variant (#729).
        if (entry?.Declaration is BuiltInMarker)
        {
            foreach (var builtIn in BuiltInUnionDomains)
                if (string.Equals(entry.Name, builtIn.Name, StringComparison.Ordinal))
                    return builtIn;
        }

        return entry?.Declaration switch
        {
            UnionDecl unionDecl => new VariantDomain(unionDecl.Name, IsError: false, UnionCases.Of(unionDecl))
            {
                DeclaringModule = entry.ModuleName,
                TypeParameters = unionDecl.TypeParams,
            },
            EnumDecl enumDecl => new VariantDomain(enumDecl.Name, IsError: false, enumDecl.Variants)
            {
                DeclaringModule = entry.ModuleName,
                IsEnum = true,
            },
            ErrorDecl errorDecl => new VariantDomain(
                errorDecl.Name,
                IsError: true,
                ExternContracts.GetEffectiveErrorVariants(
                    entry.ModuleName,
                    errorDecl.Name,
                    errorDecl.Variants,
                    symbols.InjectedErrors))
            {
                DeclaringModule = entry.ModuleName,
            },
            BuiltInMarker when string.Equals(entry.Name, "ExternFault", StringComparison.Ordinal) =>
                new VariantDomain(
                    entry.Name,
                    IsError: true,
                    ExternContracts.GetEffectiveErrorVariants(
                        BuiltInModule,
                        entry.Name,
                        [],
                        symbols.InjectedErrors))
                {
                    DeclaringModule = BuiltInModule,
                },
            _ => null,
        };
    }

    /// <summary>
    /// The injection facts a name-keyed build needs, computed once per
    /// compilation scope: every visible function (an extern returning
    /// <c>Result&lt;_, E&gt;</c> injects <c>Unexpected</c> into <c>E</c>),
    /// matching <c>CSharpEmitter.BuildEffectiveErrorDecl</c>.
    /// </summary>
    internal sealed class InjectionScope
    {
        private InjectionScope(HashSet<(string Module, string Name)> injected)
        {
            Injected = injected;
        }

        /// <summary>The error declarations an extern of the modules injects
        /// <c>Unexpected</c> into (<see cref="ExternContracts.InjectedErrors"/>).</summary>
        public HashSet<(string Module, string Name)> Injected { get; }

        public static InjectionScope Build(IReadOnlyList<ModuleDecl> visibleModules) =>
            new(ExternContracts.InjectedErrors(visibleModules));
    }

    /// <summary>The effective domain of one declaration inside
    /// <paramref name="declaringModule"/>, or null for a non-union declaration.</summary>
    internal static VariantDomain? DomainOf(string declaringModule, AstNode declaration, InjectionScope scope)
    {
        return declaration switch
        {
            UnionDecl u => new VariantDomain(u.Name, IsError: false, UnionCases.Of(u))
            {
                DeclaringModule = declaringModule,
                TypeParameters = u.TypeParams,
            },
            EnumDecl en => new VariantDomain(en.Name, IsError: false, en.Variants)
            {
                DeclaringModule = declaringModule,
                IsEnum = true,
            },
            ErrorDecl e => new VariantDomain(
                e.Name,
                IsError: true,
                ExternContracts.GetEffectiveErrorVariants(
                    declaringModule,
                    e.Name,
                    e.Variants,
                    scope.Injected))
            {
                DeclaringModule = declaringModule,
            },
            _ => null,
        };
    }


    /// <summary>
    /// The <c>Locale</c> built-in's domain (#729, ADR-0026): the three case
    /// tailorings Unicode defines. Registered beside
    /// <see cref="ExternFaultDomain"/> for the same reason — it has no AST
    /// declaration to enumerate, so without it a <c>match</c> over a
    /// <c>Locale</c> subject is not exhaustiveness-checked, and a missing arm
    /// passes analysis silently.
    /// </summary>
    internal static VariantDomain LocaleDomain() =>
        BuiltInUnion(typeof(Runtime.Locale));

    /// <summary>
    /// The <c>DayOfWeek</c> built-in's domain (#795, ADR-0029): the seven days
    /// the calendar closes the set at. Registered beside
    /// <see cref="LocaleDomain"/> for the same reason — with no AST
    /// declaration to enumerate, a <c>match</c> over a weekday is not
    /// exhaustiveness-checked and a missing arm passes analysis.
    /// </summary>
    internal static VariantDomain DayOfWeekDomain() =>
        BuiltInUnion(typeof(Runtime.DayOfWeek));

    /// <summary>
    /// The <c>DaylightSavingFault</c> built-in's domain (#797, ADR-0029): the
    /// two ways a civil label and a zone name no single instant. An ERROR
    /// domain, so it is registered beside <see cref="ExternFaultDomain"/>
    /// rather than with the value unions — a module names its variants in a
    /// <c>rejects</c> clause and in a <c>verify</c> row, never as a value.
    /// </summary>
    internal static VariantDomain DaylightSavingFaultDomain() =>
        BuiltInUnion(typeof(Runtime.DaylightSavingFault), isError: true);

    /// <summary>
    /// The <c>CalendarShiftFault</c> built-in's domain (#798, ADR-0029): the
    /// one way a calendar shift names no date. Registered beside
    /// <see cref="DaylightSavingFaultDomain"/> for the same reason.
    /// </summary>
    internal static VariantDomain CalendarShiftFaultDomain() =>
        BuiltInUnion(typeof(Runtime.CalendarShiftFault), isError: true);

    /// <summary>
    /// Every built-in ERROR union whose variants are fixed. <c>ExternFault</c>
    /// is absent for the same reason it is absent below: its variants depend on
    /// the extern functions in scope.
    /// </summary>
    internal static IReadOnlyList<VariantDomain> BuiltInErrorDomains { get; } =
        [DaylightSavingFaultDomain(), CalendarShiftFaultDomain()];

    /// <summary>
    /// The variant NAMES of a fixed built-in error union, or empty when
    /// <paramref name="name"/> names none. The single answer to "which kinds
    /// does this channel carry", so the obligation counter and the closed-set
    /// check read one table.
    /// </summary>
    internal static IReadOnlyList<string> BuiltInErrorVariantNames(string? name) =>
        BuiltInErrorDomains
            .Where(d => string.Equals(d.Name, name, StringComparison.Ordinal))
            .SelectMany(d => d.EffectiveVariants.Select(v => v.Name))
            .ToList();

    /// <summary>Whether <paramref name="name"/> names a fixed built-in error
    /// union.</summary>
    public static bool IsBuiltInErrorName(string? name) =>
        name is not null
        && BuiltInErrorDomains.Any(d => string.Equals(d.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// Every built-in UNION, so a consumer registers the set rather than one
    /// name at a time. <c>ExternFault</c> is absent because its variants depend
    /// on the extern functions in scope.
    /// </summary>
    internal static IReadOnlyList<VariantDomain> BuiltInUnionDomains { get; } =
        [LocaleDomain(), DayOfWeekDomain()];

    /// <summary>The built-in union NAMES, so a gate can cross them without
    /// reaching for the domains themselves.</summary>
    internal static IReadOnlyList<string> BuiltInUnionDomainNames { get; } =
        BuiltInUnionDomains.Select(d => d.Name).ToList();

    /// <summary>Whether <paramref name="name"/> names a built-in union. Read by
    /// the emitter, which states a built-in union's C# name through the scalar
    /// ABI and every other owner as written.</summary>
    public static bool IsBuiltInUnionName(string? name) =>
        name is not null
        && BuiltInUnionDomains.Any(d => string.Equals(d.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// The domain of a built-in union, READ from the runtime type a
    /// <c>match</c> over it actually binds against.
    /// <para>
    /// Derived rather than written down, and that is a soundness matter. A
    /// hand-written list diverged in both directions with nothing to notice:
    /// an extra name let no test fail, and a MISSING name let a `match` with
    /// that arm absent pass exhaustiveness, compile, and throw
    /// <c>InvalidOperationException</c> on the day it named. The nested
    /// <c>Variants</c> records are the same subject the emitted patterns test,
    /// so there is nothing left to drift.
    /// </para>
    /// <para>
    /// Ordered by metadata token, which is source order, so a diagnostic that
    /// lists missing variants reads in the order an author wrote them.
    /// </para>
    /// </summary>
    private static VariantDomain BuiltInUnion(Type unionType, bool isError = false)
    {
        var variants = unionType.GetNestedType("Variants")
            ?? throw new InvalidOperationException(
                $"the built-in union {unionType.Name} carries no `Variants` holder");

        return new VariantDomain(
            unionType.Name,
            isError,
            variants.GetNestedTypes()
                .Where(v => unionType.IsAssignableFrom(v))
                .OrderBy(v => v.MetadataToken)
                .Select(v => new UnionVariant(v.Name, [], null, new SourceLocation(0, 0)))
                .ToList())
        {
            DeclaringModule = BuiltInModule,
        };
    }

    /// <summary>The <c>ExternFault</c> built-in's domain: <c>Unexpected</c>
    /// with its extern/exception/detail payload. Exposed so module-scoped
    /// consumers that enumerate visible domains themselves (the payload
    /// indexing in <see cref="ModuleAnalysis"/>) include the built-in — it has
    /// no AST declaration to enumerate, and skipping it leaves
    /// <c>ExternFault.Unexpected</c> match-arm bindings untypeable.</summary>
    internal static VariantDomain ExternFaultDomain(InjectionScope scope) =>
        new(
            "ExternFault",
            IsError: true,
            ExternContracts.GetEffectiveErrorVariants(BuiltInModule, "ExternFault", [], scope.Injected))
        {
            DeclaringModule = BuiltInModule,
        };

    /// <summary>
    /// The variant domain a type NAME denotes here, following alias chains
    /// through the single owner.
    /// <para>
    /// An alias chain continues in the scope of the module that DECLARED the
    /// alias, not the consumer's. Once <c>SA</c> is legitimately visible, the
    /// union it renames is an INTERNAL property of <c>SA</c> — the consumer's
    /// import list decides what it may SPELL, never how a type it can already
    /// name unfolds. Resolving every hop in the consumer's scope broke
    /// <c>import A { SA }</c> over <c>type SA: Status</c>: the walk reached
    /// <c>Status</c>, the consumer had not imported that name, and the whole
    /// resolution failed on ordinary alias-based API usage.
    /// </para>
    /// <para>
    /// Visibility is still enforced, one level up: a name the consumer cannot
    /// spell never reaches here, because its declared type does not resolve at
    /// all (TRULIC2001).
    /// </para>
    /// </summary>
    internal static VariantDomain? DomainThroughAliases(
        string typeName,
        SymbolTable symbols,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        string consumingModule)
        => DomainThroughAliases(typeName, symbols, moduleLookup, consumingModule, out _);

    /// <summary>
    /// The same walk, additionally reporting the TERMINAL TYPE NAME when the
    /// chain resolves but does not end at a variant domain — <c>Integer</c> for
    /// <c>type Flag: Boolean</c> over a module-private <c>type Boolean: Integer</c>.
    /// <para>
    /// THE TERMINAL IS AN ANSWER, NOT AN ABSENCE. A caller that reads only
    /// the domain sees null for two very different situations — "the chain ends
    /// somewhere that is not a union" and "the chain could not be followed" —
    /// and a caller that then restarts the walk in the CONSUMER's table
    /// re-derives, in a scope that cannot see the declaring module's own
    /// bindings, something this walk has already resolved correctly. Reporting
    /// the terminal means a caller can refine or confirm what the scoped walk
    /// found instead of computing it again somewhere weaker.
    /// </para>
    /// <para>
    /// It is set only where the terminal is POSITIVELY established: the name
    /// binds a non-alias declaration in the scope being asked, or it is a
    /// built-in name there. A name that simply fails to resolve leaves it null,
    /// so "could not follow" stays distinguishable from "ended here".
    /// </para>
    /// <para>
    /// <see cref="TerminalType.IsBuiltIn"/> travels with the name because this
    /// walk is the only place that knows: <c>SymbolTable.ResolveType</c>
    /// synthesises a <c>BuiltInMarker</c> only when nothing declares the name.
    /// </para>
    /// </summary>
    internal static VariantDomain? DomainThroughAliases(
        string typeName,
        SymbolTable symbols,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        string consumingModule,
        out TerminalType? terminalName)
    {
        var indexCache = new Dictionary<string, VariantDomainIndex>(StringComparer.Ordinal);
        TerminalType? terminal = null;

        var domain = ResolveThroughAliases<VariantDomain>(
            typeName,
            consumingModule,
            stepAtHome: name =>
            {
                var entry = symbols.ResolveType(name, includeErrorTypes: true);
                var found = DomainOf(entry, symbols);
                if (found is not null)
                    return (found, null, null);
                if (entry?.Declaration is TypeAliasDecl alias)
                    return (null, alias.BaseType, entry.ModuleName);
                // A BuiltInMarker means nothing declared the name, so it really
                // is the built-in; anything else shadows one.
                if (entry is not null)
                    terminal = entry.Declaration is BuiltInMarker
                        ? new TerminalType(name, IsBuiltIn: true)
                        : new TerminalType(name, IsBuiltIn: false, entry.Declaration);
                return (null, null, null);
            },
            stepInDeclaringModule: (name, scopeModuleName) =>
            {
                // A module the lookup does not carry ends the walk rather than
                // silently falling back to the consumer's scope.
                if (!moduleLookup.TryGetValue(scopeModuleName, out var owner))
                    return (null, null, null);
                if (!indexCache.TryGetValue(owner.Name, out var index))
                {
                    index = BuildIndex(owner, null, moduleLookup);
                    indexCache[owner.Name] = index;
                }
                if (index.DomainOf(name) is { } found)
                    return (found, null, null);
                var nextAlias = VisibleAlias(owner, name, moduleLookup);
                if (nextAlias is not null)
                    return (null, nextAlias.Value.Base, nextAlias.Value.Declaring.Name);
                // No domain and no alias in the DECLARING module's scope. If that
                // scope binds the name at all — its own declaration, or a
                // built-in it does not shadow — the chain ends here, and saying
                // so is what stops a caller re-resolving it against a table that
                // cannot see this scope.
                // "Is this a built-in" goes through the ONE predicate. Reading
                // the primitive set alone answers correctly for `Integer` and
                // wrongly for `List` / `Map` / `Option` / `Result`, which live
                // in a sibling set — a production false negative rather than
                // a harmless omission.
                // Order is the precedence: a declaration in that scope wins over
                // a same-named built-in, as SymbolTable.ResolveType orders them
                // at home. Two branches, so the caller can tell them apart.
                if (TypeDeclaringModule(owner, name, moduleLookup) is { } declaring)
                {
                    terminal = new TerminalType(
                        name, IsBuiltIn: false,
                        declaring.Declarations.FirstOrDefault(d => DeclaredTypeName(d) == name));
                }
                else if (SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true)
                    && !BindsTypeName(owner, name, moduleLookup))
                {
                    terminal = new TerminalType(name, IsBuiltIn: true);
                }
                return (null, null, null);
            },
            out _);

        terminalName = domain is null ? terminal : null;
        return domain;
    }

    /// <summary>
    /// The alias <paramref name="name"/> denotes inside
    /// <paramref name="owner"/>'s own scope — its declarations, then its direct
    /// imports with their selective lists honoured — together with the module
    /// that declared it, so the walk knows where to continue next.
    /// </summary>
    private static (TypeRef Base, ModuleDecl Declaring)? VisibleAlias(
        ModuleDecl owner, string name, IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        var declaring = TypeDeclaringModule(owner, name, moduleLookup);
        var alias = declaring?.Declarations.OfType<TypeAliasDecl>()
            .FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal));
        if (alias is not null) return (alias.BaseType, declaring!);

        return null;
    }

    /// <summary>
    /// Whether <paramref name="owner"/>'s scope binds the TYPE name
    /// <paramref name="name"/> to a declaration — its own declarations first,
    /// then its direct imports with their selective lists honoured, exactly the
    /// visibility <see cref="VisibleAlias"/> walks.
    /// <para>
    /// This exists to answer one question: <b>may a built-in name be taken at
    /// face value inside another module?</b> A built-in is not module-scoped, so
    /// a consumer's symbol table synthesises <c>Integer</c> or <c>Boolean</c>
    /// for any name it does not itself bind. A rejected declaration of the same
    /// name remains in the table for stable downstream analysis. Reinterpreting
    /// it as the built-in would add false diagnostics after TRULIC2003.
    /// </para>
    /// <para>
    /// So the built-in is accepted only where this returns false, and a caller
    /// without the declaring module's declarations cannot ask at all and must
    /// decline.
    /// </para>
    /// </summary>
    internal static bool BindsTypeName(
        ModuleDecl owner, string name, IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        var resolution = ResolveTypeOwnership(owner, name, moduleLookup);
        return resolution.Declaring is not null || resolution.IsContested;
    }

    /// <summary>A recovery declaration with its accessibility and ambiguity.
    /// Ambiguous recovery may contain only inaccessible candidates; <see cref="TypeOwnership.HasVisibleContest"/> identifies an import collision.</summary>
    internal readonly record struct TypeOwnership(ModuleDecl? Declaring, bool IsAccessible, bool IsContested)
    {
        /// <summary>Whether distinct accessible imports contest this name.</summary>
        internal bool HasVisibleContest { get; init; }
    }

    /// <summary>The declaration used for semantic recovery; accessibility is
    /// reported separately by <see cref="ResolveTypeOwnership"/>.</summary>
    internal static ModuleDecl? TypeDeclaringModule(
        ModuleDecl owner, string name, IReadOnlyDictionary<string, ModuleDecl> moduleLookup) =>
        ResolveTypeOwnership(owner, name, moduleLookup).Declaring;

    /// <summary>The single accessible declaration that holds the name in this scope.
    /// Inaccessible and contested recovery declarations hold no visible name.</summary>
    internal static ModuleDecl? VisibleTypeDeclaringModule(
        ModuleDecl owner, string name, IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        var resolution = ResolveTypeOwnership(owner, name, moduleLookup);
        return resolution.IsAccessible && !resolution.IsContested ? resolution.Declaring : null;
    }

    internal static TypeOwnership ResolveTypeOwnership(
        ModuleDecl owner, string name, IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        ModuleDecl? qualifiedFrom = null)
    {
        if (owner.Declarations.FirstOrDefault(d => DeclaredTypeName(d) == name) is { } local)
            return new(owner, qualifiedFrom is null || ReferenceEquals(owner, qualifiedFrom)
                || VisibilityRules.IsImportable(local), false);
        ModuleDecl? recovery = null;
        var visible = new HashSet<ModuleDecl>();
        var inaccessible = new HashSet<ModuleDecl>();
        foreach (var import in owner.Imports)
        {
            if (!moduleLookup.TryGetValue(import.ModulePath, out var imported)
                || ReferenceEquals(imported, owner)
                || (import.TypeList.Count > 0 && !import.TypeList.Contains(name))) continue;
            foreach (var declaration in imported.Declarations.Where(d => DeclaredTypeName(d) == name))
            {
                recovery ??= imported;
                (VisibilityRules.IsImportable(declaration) ? visible : inaccessible).Add(imported);
            }
        }
        if (visible.Count == 1) return new(visible.Single(), true, false);
        if (visible.Count > 1) return new(recovery, false, true) { HasVisibleContest = true };
        return inaccessible.Count == 1 ? new(inaccessible.Single(), false, false)
            : new(recovery, false, inaccessible.Count > 1);
    }

    /// <summary>Whether two scopes determine the same declaration or an unshadowed built-in.</summary>
    internal static bool SameTypeOwner(ModuleDecl left, ModuleDecl right, string name,
        IReadOnlyDictionary<string, ModuleDecl> modules)
    {
        var a = TypeDeclaringModule(left, name, modules);
        var b = TypeDeclaringModule(right, name, modules);
        if (a is not null) return ReferenceEquals(a, b);
        return b is null && SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true)
            && !BindsTypeName(left, name, modules) && !BindsTypeName(right, name, modules);
    }

    /// <summary>
    /// The full base chain of the alias named <paramref name="aliasName"/>,
    /// walked from <paramref name="declaringModule"/>'s scope with the owner's
    /// termination and scope-continuation rules: the direct base first, then
    /// each subsequent base resolved in the scope of the module that DECLARED
    /// the alias just followed (#620), ending after the first non-alias base
    /// (included) — or wherever a cycle or an unresolvable hop stops the walk,
    /// with the chain reported as far as it went. Each entry carries the base's
    /// <see cref="TypeRef"/> and the SCOPE it resolves in — the module that
    /// declared the alias whose base it is — so a consumer can resolve every
    /// component of the TypeRef (nested type arguments included) exactly where
    /// the author wrote it, via <see cref="TypeDeclaringModule"/>.
    /// <para>
    /// Consumed by the alias-struct emitter (#641): C# never chains two
    /// user-defined conversions, so <c>type Public: Mid</c> over
    /// <c>type Mid: Status</c> converts <c>Status → Mid</c> and
    /// <c>Mid → Public</c> but not <c>Status → Public</c>. The emitter closes
    /// that gap with one conversion per chain entry, and needs each entry's
    /// owner scope to namespace-qualify components the emitting module never
    /// imported — head-only declaring-module reporting was measured wrong in
    /// both round-2 faces (a bare foreign head bound a same-named local type;
    /// a built-in generic head left its foreign ARGUMENT unqualified).
    /// </para>
    /// </summary>
    internal static IReadOnlyList<(TypeRef Base, ModuleDecl Scope)> AliasBaseChain(
        string aliasName,
        ModuleDecl declaringModule,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        var chain = new List<(TypeRef, ModuleDecl)>();

        (object? Domain, TypeRef? AliasBase, string? DeclaringModule) Step(ModuleDecl scope, string name)
        {
            if (VisibleAlias(scope, name, moduleLookup) is not { } alias)
                return (null, null, null);
            // The base resolves in the scope of the module that DECLARED the
            // alias just followed; record that scope so a consumer can resolve
            // every component of the TypeRef where the author wrote it.
            chain.Add((alias.Base, alias.Declaring));
            return (null, alias.Base, alias.Declaring.Name);
        }

        ResolveThroughAliases<object>(
            aliasName,
            declaringModule.Name,
            stepAtHome: name => Step(declaringModule, name),
            stepInDeclaringModule: (name, scopeName) =>
                moduleLookup.TryGetValue(scopeName, out var scope)
                    ? Step(scope, name)
                    : (null, null, null),
            out _);

        return chain;
    }

    /// <summary>
    /// The BUILT-IN type names <paramref name="owner"/>'s scope rebinds to a
    /// declaration — its own, or one a direct import brings (selective lists
    /// honoured), the same visibility <see cref="TypeDeclaringModule"/> walks.
    /// A <c>union Boolean { Yes No }</c> rejected by TRULIC2003 remains in the
    /// <see cref="SymbolTable"/> for stable downstream analysis, which resolves
    /// that name to the union rather than the built-in.
    /// <para>
    /// This exists for the resolvers that SYNTHESISE a built-in name rather
    /// than reading one off a declaration — a comparison's <c>Boolean</c>, a
    /// literal's <c>Integer</c>, arithmetic's widened base. Those names carry
    /// no declaration to pin them, so a consumer re-resolving one in a
    /// rebinding scope reasons over the wrong type; the caller must decline
    /// instead. Derived from the declarations rather than from a hand-written
    /// list of primitives, so a new built-in needs no edit here.
    /// </para>
    /// <para>
    /// A <c>trait</c> and a <c>tag</c> rebind the TRULIC name here, and neither
    /// takes the C# name. <see cref="BuiltInNamesOwnedInCSharp"/> answers that
    /// second question for the consumer that needs it.
    /// </para>
    /// </summary>
    internal static IReadOnlyCollection<string> ReboundBuiltInNames(
        ModuleDecl owner, IReadOnlyDictionary<string, ModuleDecl> moduleLookup) =>
        BuiltInNamesDeclared(owner, moduleLookup, static _ => true);

    /// <summary>
    /// The built-in type names <paramref name="owner"/>'s scope rebinds AND
    /// takes the C# name of. A consumer reasoning about what the HOST resolves
    /// asks this one.
    /// <para>
    /// A <c>trait Zone</c> lands as <c>IZone</c> and a <c>tag Zone</c> as
    /// <c>ZoneAttribute</c>. So nothing in the emitted code answers to
    /// <c>Zone</c>, and a bare <c>Zone</c> there still reaches
    /// <c>Trulic.Runtime.Zone</c> (#795, ADR-0029).
    /// </para>
    /// </summary>
    internal static IReadOnlyCollection<string> BuiltInNamesOwnedInCSharp(
        ModuleDecl owner, IReadOnlyDictionary<string, ModuleDecl> moduleLookup) =>
        BuiltInNamesDeclared(owner, moduleLookup, TakesTheCSharpName);

    /// <summary>Whether a declaration lands in C# under the very name it
    /// declares.</summary>
    internal static bool TakesTheCSharpName(AstNode declaration) =>
        DeclaredTypeName(declaration) is { } name
        && CodeGen.EmittedTypeNames.ForDeclaration(declaration) == name;

    private static HashSet<string> BuiltInNamesDeclared(
        ModuleDecl owner, IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        Func<AstNode, bool> admit)
    {
        var rebound = new HashSet<string>(StringComparer.Ordinal);

        void Scan(ModuleDecl source, IReadOnlyList<string>? selected)
        {
            foreach (var decl in source.Declarations)
            {
                if (DeclaredTypeName(decl) is not { } name) continue;
                if (!admit(decl)) continue;
                if (selected is not null && !selected.Contains(name)) continue;
                if (SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true))
                    rebound.Add(name);
            }
        }

        Scan(owner, null);
        foreach (var import in owner.Imports)
        {
            if (!moduleLookup.TryGetValue(import.ModulePath, out var imported)
                || ReferenceEquals(imported, owner))
            {
                continue;
            }
            Scan(imported, import.TypeList.Count > 0 ? import.TypeList : null);
        }

        return rebound;
    }

    /// <summary>
    /// The built-in names a DECLARATION claims in <paramref name="owner"/>'s
    /// scope, of any declaration kind — a function included.
    /// <see cref="ReboundBuiltInNames"/> answers for TYPE declarations only,
    /// because its consumers ask about a rebound type.
    /// <para>
    /// This one answers "may I read this bare name as the built-in?". A
    /// function claims the call spelling, so a consumer that lowers
    /// <c>LocalDateTime("…")</c> to a literal must decline here
    /// (<see cref="ScalarLiteralConstructors"/>). The question is CLAIMED or
    /// not, never "which declaration", so an ambiguous name declines too.
    /// </para>
    /// </summary>
    internal static IReadOnlyCollection<string> DeclarationClaimedBuiltInNames(
        ModuleDecl owner, IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        var claimed = new HashSet<string>(StringComparer.Ordinal);

        void Scan(ModuleDecl source, IReadOnlyList<string>? selected)
        {
            foreach (var decl in source.Declarations)
            {
                var name = DeclaredTypeName(decl) ?? (decl as FunctionDecl)?.Name;
                if (name is null) continue;
                if (selected is not null && !selected.Contains(name)) continue;
                if (SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true))
                    claimed.Add(name);
            }
        }

        Scan(owner, null);
        foreach (var import in owner.Imports)
        {
            if (!moduleLookup.TryGetValue(import.ModulePath, out var imported)
                || ReferenceEquals(imported, owner))
            {
                continue;
            }
            Scan(imported, import.TypeList.Count > 0 ? import.TypeList : null);
        }

        return claimed;
    }

    /// <summary>The type name a declaration binds, or null when it binds none
    /// (a function). Kept beside <see cref="BindsTypeName"/>
    /// rather than folded into it so a new type-carrying declaration kind is a
    /// one-line addition in an obvious place.</summary>
    internal static string? DeclaredTypeName(AstNode declaration) => declaration switch
    {
        ShapeDecl s => s.Name,
        EntityDecl e => e.Name,
        UnionDecl u => u.Name,
        EnumDecl en => en.Name,
        ErrorDecl er => er.Name,
        TraitDecl t => t.Name,
        TypeAliasDecl a => a.Name,
        TagDecl g => g.Name,
        _ => null,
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
        var aliasRejections = new List<VariantDomain>();
        var hidden = new HashSet<VariantDomain>(RejectionSites.ReferenceComparer<VariantDomain>.Instance);
        var nameable = NameableTypes(module, null, owned: true);
        AddDomains(domains, aliasRejections, module, nameFilter: null, scope);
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
                AddDomains(domains, aliasRejections, imported, nameFilter, scope, hidden);
                nameable.AddRange(NameableTypes(imported, nameFilter, owned: false));
            }
        }
        AddBuiltIns(domains, scope);
        return new VariantDomainIndex(domains, aliasRejections, module, lookup, hidden, nameable);
    }

    /// <summary>
    /// Builds the index over an explicit, already-resolved module scope (the
    /// module first, then its imports), for callers that receive the scope as
    /// a flat list (the manifest emitter, the variant-construction analyzer)
    /// rather than resolving imports themselves. Injection facts are judged
    /// across the same scope. <paramref name="owner"/> is the module whose scope
    /// the list is: a private domain of any other module in it yields its name as
    /// an import's does. Null states a project-wide list, where no module's private
    /// domain is hidden.
    /// </summary>
    internal static VariantDomainIndex BuildIndex(IReadOnlyList<ModuleDecl> scopeModules, ModuleDecl? owner)
    {
        var scope = InjectionScope.Build(scopeModules);
        var domains = new List<VariantDomain>();
        var aliasRejections = new List<VariantDomain>();
        var hidden = new HashSet<VariantDomain>(RejectionSites.ReferenceComparer<VariantDomain>.Instance);
        var nameable = new List<string>();
        foreach (var m in scopeModules)
        {
            var owned = owner is null || ReferenceEquals(m, owner);
            AddDomains(domains, aliasRejections, m, nameFilter: null, scope, owned ? null : hidden);
            nameable.AddRange(NameableTypes(m, null, owned));
        }
        AddBuiltIns(domains, scope);
        return new VariantDomainIndex(domains, aliasRejections, hidden: hidden, nameableTypes: nameable);
    }

    /// <summary>The type names <paramref name="module"/> lends the scope it is in:
    /// every one it declares when the scope is its own, else those another module
    /// may import, which <paramref name="nameFilter"/> narrows to an import list.</summary>
    private static List<string> NameableTypes(ModuleDecl module, HashSet<string>? nameFilter, bool owned) =>
        module.Declarations
            .Where(declaration => owned || VisibilityRules.IsImportable(declaration))
            .Select(DeclaredTypeName)
            .OfType<string>()
            .Where(name => nameFilter is null || nameFilter.Contains(name))
            .ToList();

    /// <summary>
    /// The built-in domains, after every declared one: <c>ExternFault</c>,
    /// the built-in error unions, then the built-in value unions. A built-in
    /// whose type name a visible declaration claims is shadowed by it, so the
    /// declaration keeps the name. The built-in error unions are here so every
    /// reader of the index sees the same population — a bare member of
    /// <c>DaylightSavingFault</c> is a candidate like any declared one.
    /// </summary>
    private static void AddBuiltIns(List<VariantDomain> domains, InjectionScope scope)
    {
        domains.Add(ExternFaultDomain(scope));
        var declared = new HashSet<string>(domains.Select(d => d.Name), StringComparer.Ordinal);
        foreach (var builtIn in BuiltInErrorDomains)
            if (!declared.Contains(builtIn.Name))
                domains.Add(builtIn);
        domains.AddRange(BuiltInUnionDomains);
    }

    private static void AddDomains(
        List<VariantDomain> domains, List<VariantDomain> aliasRejections,
        ModuleDecl module, HashSet<string>? nameFilter, InjectionScope scope, HashSet<VariantDomain>? hidden = null)
    {
        void Add(List<VariantDomain> into, VariantDomain domain, AstNode decl)
        {
            into.Add(domain);
            if (hidden is not null && !VisibilityRules.IsImportable(decl))
                hidden.Add(domain);
        }

        foreach (var decl in module.Declarations)
        {
            if (decl is TypeAliasDecl alias)
            {
                if (AliasRejectionKinds.DomainOf(module.Name, alias) is { } rejections
                    && (nameFilter is null || nameFilter.Contains(alias.Name)))
                    Add(aliasRejections, rejections, alias);
                continue;
            }
            // A shape's or an entity's check names inline rejections as an
            // alias's does, scoped to the record.
            if (AliasRejectionKinds.CheckedRecordOf(decl) is { } record
                && AliasRejectionKinds.DomainOf(module.Name, record.Name, record.Checks) is { } own
                && (nameFilter is null || nameFilter.Contains(record.Name)))
                Add(aliasRejections, own, decl);
            var domain = DomainOf(module.Name, decl, scope);
            if (domain is not null && (nameFilter is null || nameFilter.Contains(domain.Name)))
                Add(domains, domain, decl);
        }
    }
}
