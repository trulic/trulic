using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The §3.7.5 declared equality of one visible shape / entity: the fields
/// whose equality decides equality for a value of that type. A shape compares
/// by <em>every</em> declared field; an entity by its identity field(s) only,
/// which is what <see cref="EqualityFields"/> exposes uniformly so consumers
/// never re-derive the rule. <see cref="IdentityFields"/> is empty for a shape
/// and for an entity whose identity failed to resolve (the semantic analyzer
/// reports that separately) — an empty <see cref="EqualityFields"/> is the
/// caller's signal to refuse rather than compare on nothing.
/// </summary>
internal sealed class AggregateEquality
{
    public AggregateEquality(
        string name, bool isEntity,
        IReadOnlyList<(string Name, string Type)> declaredFields, IReadOnlyList<string> identityFields)
    {
        Name = name;
        IsEntity = isEntity;
        FieldSignature = declaredFields;
        DeclaredFields = declaredFields.Select(f => f.Name).ToList();
        IdentityFields = identityFields;
    }

    public string Name { get; }
    public bool IsEntity { get; }

    /// <summary>Declared fields as (name, rendered declared type) pairs — the
    /// full signature, so two declarations that agree on names but differ on
    /// types are not mistaken for the same model.</summary>
    public IReadOnlyList<(string Name, string Type)> FieldSignature { get; }

    public IReadOnlyList<string> DeclaredFields { get; }
    public IReadOnlyList<string> IdentityFields { get; }

    /// <summary>The fields an equality site must compare for this type.</summary>
    public IReadOnlyList<string> EqualityFields => IsEntity ? IdentityFields : DeclaredFields;

    /// <summary>
    /// Whether two visible declarations of the same name agree on the equality
    /// they declare; a disagreement poisons the name. Compares the whole field
    /// SIGNATURE, not just the names: two shapes with the same field names and
    /// different field types declare different equalities, and letting one's
    /// plan run against the other's field types discharges false claims.
    /// </summary>
    public bool SameModelAs(AggregateEquality other) =>
        other is not null
        && IsEntity == other.IsEntity
        && FieldSignature.SequenceEqual(other.FieldSignature)
        && IdentityFields.SequenceEqual(other.IdentityFields, StringComparer.Ordinal);
}

internal readonly record struct ResolvedTypeRef(TypeRef Base, int AliasHops);

/// <summary>
/// What a call target resolves to: the name the emitted call uses, and the
/// capabilities that function declares. One value because one switch answers
/// both — see <see cref="ModuleAnalysis.CallCallee"/>. Internal, like the type
/// that returns it: a public shape nothing outside the assembly can obtain is a
/// wider contract than the code keeps.
/// </summary>
internal readonly record struct CalleeCapabilities(string Name, IReadOnlyList<string> Capabilities);

/// <summary>The declared alias factory selected for one call site, with each
/// type bound to its declaring module.</summary>
internal readonly record struct BoundAliasCall(
    BoundType AliasType,
    BoundType ParameterType,
    BoundType ResultType);

/// <summary>
/// One effective variant of a union or error: its name and its payload field
/// names in declaration order.
/// </summary>
/// <remarks>
/// The field NAMES, not their types: a consumer that needs a payload type asks
/// <see cref="ModuleAnalysis.VariantNamedFieldTypeRef(string, string, string)"/>
/// for it, so one owner answers that question. The order is what lets a
/// positional pattern (<c>Circle(r)</c>) and a named one
/// (<c>Circle { Radius: r }</c>) name the same field.
/// <para>A type case (#1241, D8) has no payload fields of its own but holds
/// a value of <see cref="Holds"/>, so it is never payload-free: two values of
/// it are equal only when the values they hold are.</para>
/// </remarks>
internal sealed record EffectiveVariant(string Name, IReadOnlyList<string> PayloadFields, TypeRef? Holds = null)
{
    /// <summary>Whether every value of this variant is the same value: no
    /// payload field and no held value tells two apart (§3.7.5).</summary>
    public bool IsPayloadFree => PayloadFields.Count == 0 && Holds is null;
}

/// <summary>One reading of the root of a path as an example: the example's
/// type, the segments the root spans, and the import spelling and declaring
/// module of a qualified root (both null for the bare root).</summary>
internal readonly record struct ExampleRootReading(
    TypeRef Type, int Length, string? Qualifier, string? DeclaringModule);

/// <summary>
/// Cached per-module name/type resolution over the raw AST: functions and
/// aliases by name, shape/entity/variant field types, alias chains and their
/// inherited <c>check</c> clauses, and union/error variant payload indices —
/// all scoped by the module's import closure with poison-on-conflict rules for
/// ambiguous names. The single owner of "what does this name/member/binding
/// mean here" for consumers that reason about expressions (the verification
/// tier's encoders and the <see cref="Binding"/> walkers); built once per
/// module and shared, so the dictionary construction (linear in the module's
/// declaration count) happens once per module instead of once per use —
/// O(N+K) instead of O(N·K).
/// </summary>
internal sealed class ModuleAnalysis
{
    private readonly ModuleDecl _module;

    internal ModuleDecl Module => _module;

    private Binding.TypedModule? _typed;

    /// <summary>Serialises the typing pass, so two threads that read
    /// <see cref="Typed"/> first type the module once (review N6).</summary>
    private readonly object _typingGate = new();

    /// <summary>The thread building a table, or 0.</summary>
    private int _typingThread;

    /// <summary>The typed table for this module (<see cref="Binding.Typer"/>),
    /// built on first use and then shared by every reader. A second thread
    /// that reads it while the pass builds it waits for that table. An
    /// analysis built from the same inputs as one already typed reads that
    /// table (<see cref="Binding.TypedTables"/>), so a compile types a
    /// module once for each set of inputs.</summary>
    internal Binding.TypedModule Typed
    {
        get
        {
            if (System.Threading.Volatile.Read(ref _typed) is { } built) return built;
            if (IsTyping)
                throw new InvalidOperationException("The typed table is read while the typing pass builds it.");
            lock (_typingGate)
            {
                if (_typed is not null) return _typed;
                // A table read while another answers (inside a typing pass,
                // or a reader's question the pass's rules answer) is typed in
                // that scope, so it neither takes nor gives a shared one.
                var shares = !Binding.ExpressionTypes.KnownTypesOpen;
                if (shares && Binding.TypedTables.Find(this) is { } shared)
                {
                    AdoptBoundTypes(shared.BoundTypes);
                    System.Threading.Volatile.Write(ref _typed, shared.Table);
                    return shared.Table;
                }
                _typingThread = Environment.CurrentManagedThreadId;
                try
                {
                    var typed = Binding.Typer.Type(_module, this);
                    if (shares)
                    {
                        var kept = Binding.TypedTables.Keep(this, new(typed, BoundTypesSnapshot()));
                        if (!ReferenceEquals(kept.Table, typed))
                            AdoptBoundTypes(kept.BoundTypes);
                        typed = kept.Table;
                    }
                    System.Threading.Volatile.Write(ref _typed, typed);
                    return typed;
                }
                finally
                {
                    _typingThread = 0;
                }
            }
        }
    }

    /// <summary>The typed table as it would be if <paramref name="let"/>
    /// wrote no type. The editor greys an annotation this table types the
    /// same, with no new hole (#1241, D10).</summary>
    internal Binding.TypedModule TypedWithout(LetStatement let)
    {
        _ = Typed;
        lock (_typingGate)
        {
            _typingThread = Environment.CurrentManagedThreadId;
            try
            {
                return Binding.Typer.Type(_module, this, let);
            }
            finally
            {
                _typingThread = 0;
            }
        }
    }

    /// <summary>The types this analysis has bound so far, by the reference
    /// of the type as written or built (<see cref="Binding.TypedTables.Shared"/>).</summary>
    internal IReadOnlyCollection<BoundType> BoundTypesSnapshot() => [.. _boundTypes.Values];

    private void AdoptBoundTypes(IReadOnlyCollection<BoundType> boundTypes)
    {
        foreach (var bound in boundTypes)
            _boundTypes.TryAdd(bound.Type, bound);
    }

    /// <summary>The modules this analysis was built over, in order.</summary>
    internal IReadOnlyList<ModuleDecl> BuiltOver { get; private init; } = [];

    /// <summary>Whether this analysis indexes what calls return
    /// (<see cref="BuildWithoutCallReturnTypes"/> does not).</summary>
    internal bool WithCallReturnTypes { get; private init; }

    /// <summary>Whether this thread is building this module's table: a
    /// rule the pass calls answers from its own walk, not from
    /// <see cref="Typed"/>.</summary>
    internal bool IsTyping => System.Threading.Volatile.Read(ref _typingThread) == Environment.CurrentManagedThreadId;

    private IReadOnlyDictionary<SourceLocation, RejectionHandling>? _handlingForms;

    /// <summary>The handling forms of this module, by the location of their
    /// <c>match</c>, for a module the rewrite has not marked
    /// (<see cref="RejectionSites.HandlingOf"/>): the emitter types its
    /// source module, and the rewrite it lowers knows each form. Set before
    /// <see cref="Typed"/> is first read.</summary>
    internal IReadOnlyDictionary<SourceLocation, RejectionHandling>? HandlingForms
    {
        get => _handlingForms;
        set
        {
            if (_typed is not null)
                throw new InvalidOperationException("The handling forms must be known before the module is typed.");
            _handlingForms = value;
        }
    }

    /// <summary>The modules this module's names can reach, itself included.</summary>
    internal IEnumerable<ModuleDecl> VisibleModules => _moduleLookup.Values;

    private readonly ConditionalWeakTable<AstNode, ClauseFreeRejectReading> _clauseFreeRejects = new();

    /// <summary>The reading of the head of a <c>reject</c> in a function with
    /// no <c>rejects</c> clause (<see cref="RejectionHeads.ReadClauseFreeReject"/>),
    /// made once for each head. The contract rule, the visibility walk and the
    /// emitter read it; none of them classifies the spelling again.</summary>
    internal ClauseFreeRejectReading ClauseFreeReject(AstNode head) =>
        _clauseFreeRejects.GetValue(head, h => RejectionHeads.ReadClauseFreeReject(h, this));

    private HashSet<string>? _bareFunctionNames;

    /// <summary>The functions this module calls by their bare name
    /// (<see cref="InlineRejectionClash.BareFunctionNames"/>). One answer for
    /// the typer's rejection slot, a clause-free check's head, the emitter
    /// and the type checker's name clashes (TRULIC2003).</summary>
    internal HashSet<string> BareFunctionNames =>
        Volatile.Read(ref _bareFunctionNames) ?? InitializeBareFunctionNames();

    private HashSet<string> InitializeBareFunctionNames()
    {
        var built = InlineRejectionClash.BareFunctionNames(_module, VisibleModules.ToList());
        return Interlocked.CompareExchange(ref _bareFunctionNames, built, null) ?? built;
    }

    private VariantDomainIndex? _rejectionDomains;

    /// <summary>The error and union domains this module's names reach, an
    /// alias's inline rejections included: the scope a <c>rejects</c> clause
    /// resolves in (#751).</summary>
    internal VariantDomainIndex RejectionDomains =>
        Volatile.Read(ref _rejectionDomains) ?? InitializeRejectionDomains();

    private VariantDomainIndex InitializeRejectionDomains()
    {
        var built = VariantDomains.BuildIndex(_module, _moduleLookup.Values.ToList(), _moduleLookup);
        return Interlocked.CompareExchange(ref _rejectionDomains, built, null) ?? built;
    }

    /// <summary>Every module this analysis sees, by name.</summary>
    internal IReadOnlyDictionary<string, ModuleDecl> ModuleLookup => _moduleLookup;

    internal ModuleDecl? ModuleNamed(string name) =>
        _moduleLookup.TryGetValue(name, out var module) ? module : null;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, VariantDomainIndex> _domainsByModule =
        new(StringComparer.Ordinal);

    /// <summary>The domains <paramref name="moduleName"/>'s own names reach,
    /// as the rewriter reads a callee's clause there
    /// (<see cref="RejectionSites.WhyNoHandlingForm"/>); null for a module
    /// outside the analysis set.</summary>
    internal VariantDomainIndex? DomainsOfModule(string moduleName)
    {
        if (_domainsByModule.TryGetValue(moduleName, out var cached))
            return cached;
        if (!_moduleLookup.TryGetValue(moduleName, out var module))
            return null;
        return _domainsByModule.GetOrAdd(moduleName, _ => VariantDomains.BuildIndex(module, null, _moduleLookup));
    }

    /// <summary>A type written in <paramref name="moduleName"/>, bound in
    /// that module's scope rather than this one's.</summary>
    internal BoundType? BindTypeIn(TypeRef type, string? moduleName) =>
        moduleName is not null && _moduleLookup.TryGetValue(moduleName, out var scope)
            ? BindType(type, scope)
            : BindType(type);
    private readonly IReadOnlyDictionary<string, ModuleDecl> _moduleLookup;
    private ImportBindings? _importBindings;

    /// <summary>The scope this module resolves a written rejection owner in:
    /// its domains and the module prefixes it binds, as a pair
    /// (<see cref="RejectionHeads"/>).</summary>
    internal RejectionScope RejectionScope
    {
        get
        {
            var bindings = Volatile.Read(ref _importBindings);
            if (bindings is null)
            {
                var builtBindings = ImportBindings.For(_module, _moduleLookup);
                bindings = Interlocked.CompareExchange(ref _importBindings, builtBindings, null) ?? builtBindings;
            }
            return new RejectionScope(RejectionDomains, bindings);
        }
    }
    private readonly IReadOnlyDictionary<TypeRef, ModuleDecl> _typeScopes;
    private readonly IReadOnlyDictionary<TypeRef, BoundTypeIdentity.TypeParameter> _typeParameters;
    private readonly ConcurrentDictionary<TypeRef, BoundType> _boundTypes =
        new(TypeRefReferenceComparer.Instance);
    public IReadOnlyDictionary<string, FunctionDecl> FunctionsByName { get; }
    public IReadOnlyDictionary<string, TypeAliasDecl> AliasesByName { get; }

    // Declared field type per (shape/entity name, field name). Lets the SMT
    // encoder pick a member projection's range sort from the field's *declared
    // type* rather than guessing by field name (#364). Indexed across every
    // module in scope so a projection on an imported shape/entity resolves too
    // — otherwise the cross-module case would silently fall back to the unsound
    // name heuristic.
    private readonly IReadOnlyDictionary<(string Type, string Field), TypeRef> _fieldTypes;
    private readonly IReadOnlyDictionary<string, TypeRef> _exampleTypes;

    // Alias chains across every module in scope, used to resolve an imported
    // field's alias type to its primitive base (the per-module AliasesByName
    // only sees the current module).
    private readonly IReadOnlyDictionary<string, string> _fieldAliasBase;
    private readonly IReadOnlyDictionary<string, TypeAliasDecl> _allAliasesByName;

    // Alias names declared by MORE THAN ONE visible module with a DIFFERING base:
    // a bare field type name (`Total: Amount`) can't say which module's alias it
    // meant, and resolving it through the importing module's scope could certify a
    // table over the WRONG refined domain (:476). MemberDeclaredTypeName /
    // MemberBaseTypeName refuse to resolve a field typed by such a name → the
    // column un-types and the table Refuses honestly instead of a silent
    // wrong-domain verify. Mirrors the variant-payload poison-on-conflict.
    private readonly IReadOnlyCollection<string> _ambiguousFieldAliases;

    // Ordered declared payload-field types per union variant name, so a
    // POSITIONAL match-arm binding (`Bumped(amount)` → amount is field 0) types
    // its column. Complements the by-name _fieldTypes lookup that
    // covers named destructuring (`Bumped(Amount: amount)`). A variant name
    // declared by two unions with a DIFFERENT ordered payload shape is poisoned
    // (entry removed) so a positional bind un-types honestly rather than reason
    // over an unrelated variant's payload.
    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _variantPositionalFieldTypes;

    // Named declared payload-field types per union variant name (variant →
    // {field → declared type}), so a NAMED match-arm binding
    // (`Bumped { Amount: a }`) types its column against the VARIANT, never a
    // same-named shape/entity that owns the aggregate `(name, field)` key (the
    // named sibling of the positional index). Same visibility and
    // poison rules: two visible variants declaring a same-named field with a
    // differing type poison that (variant, field) so the bind un-types honestly.
    private readonly IReadOnlyDictionary<string, Dictionary<string, string>> _variantNamedFieldTypes;

    // Owner-QUALIFIED payload types keyed by (union, variant): a match pattern
    // that names its union (`SomeUnion.Variants.Bumped`) types from THIS union's
    // variant even when the bare variant name is ambiguous across unions (#394
    // :1449). The owner disambiguates, so no bare-name poison applies.
    private readonly IReadOnlyDictionary<(string Union, string Variant), IReadOnlyList<TypeRef>> _ownerPositionalFieldTypes;
    private readonly IReadOnlyDictionary<(string Union, string Variant), Dictionary<string, TypeRef>> _ownerNamedFieldTypes;
    // The EFFECTIVE variants of each visible union or error, in domain order,
    // with each variant's payload field names in declaration order. Built from
    // the same `VariantDomain.EffectiveVariants` walk the payload indexes use,
    // so an injected `Unexpected` is in it. A union any visible
    // declaration poisons is ABSENT rather than shortened: a consumer that
    // reasons over "these are all the variants" must decline, not read a list
    // one variant short.
    private readonly IReadOnlyDictionary<string, IReadOnlyList<EffectiveVariant>> _ownerEffectiveVariants;

    // Declared-equality model per visible shape / entity (#367): the fields
    // whose equality decides a value's equality. Poisoned names are removed
    // and listed in _ambiguousAggregates so the equality site refuses.
    private readonly IReadOnlyDictionary<string, AggregateEquality> _equalityModels;
    private readonly IReadOnlyCollection<string> _ambiguousAggregates;

    // Every type name declared ANYWHERE in the parsed set, split by whether the
    // declaration is an aggregate. Visibility-independent on purpose: this is
    // the evidence that a name is NOT a built-in, wherever it was declared.
    private readonly IReadOnlyCollection<string> _declaredAggregates;
    private readonly IReadOnlyCollection<string> _declaredNonAggregates;

    // Declared RETURN type per callable spelling this module can write:
    // its own functions by bare name, and each DIRECT import's functions by
    // bare name and by every qualifier form the import admits (the `as` alias,
    // the module path's last segment, the full module path — the same three
    // `QualifiedNameStripper` strips at emit). Poison-on-conflict: a spelling
    // two visible functions claim with DIFFERENT declared return types is
    // removed so the call un-types and every
    // consumer refuses honestly rather than reason over the wrong domain (#603).
    private readonly IReadOnlyDictionary<string, TypeRef> _callReturnTypes;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<ParamDecl?>> _callParameterSlots;

    // The capabilities the function a callable spelling names DECLARES, keyed
    // and admitted exactly as the slots above are, and built from the same
    // walk so the two can never describe different scopes. A `pure` or
    // `extern` function offers an EMPTY list rather than no entry: without an
    // entry, a spelling two visible functions claim would answer from whichever
    // of them happens to be contextual, rather than being seen as the conflict
    // it is.
    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _callCapabilities;

    // The map `ExpressionEmitter` threads capability arguments from, built by
    // `UfcsRewriter.VisibleCalleeCapabilities` — the one builder the emitter
    // reads too. The MEMBER arm below answers from this and nothing else,
    // because the emitted call binds a member spelling by bare name.
    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _emittedCalleeCapabilities;

    // The BUILT-IN type names this module's scope rebinds to a declaration of
    // its own (or one an import brings). A resolver that SYNTHESISES such a
    // name — a comparison's `Boolean`, a literal's `Integer`, arithmetic's
    // widened base — must decline here, because the name it would hand a
    // consumer resolves to the union rather than the built-in.
    private readonly IReadOnlyCollection<string> _reboundBuiltInNames;

    // The built-in names a DECLARATION of ANY kind claims here, a function
    // included. `_reboundBuiltInNames` answers for type declarations only.
    private readonly IReadOnlyCollection<string> _declarationClaimedBuiltInNames;
    private readonly IReadOnlyDictionary<string, (TypeAliasDecl Alias, ModuleDecl Owner)> _aliasCalls;

    private ModuleAnalysis(
        ModuleDecl module,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup,
        IReadOnlyDictionary<TypeRef, ModuleDecl> typeScopes,
        IReadOnlyDictionary<TypeRef, BoundTypeIdentity.TypeParameter> typeParameters,
        IReadOnlyDictionary<string, FunctionDecl> functions,
        IReadOnlyDictionary<string, TypeAliasDecl> aliases,
        IReadOnlyDictionary<(string, string), TypeRef> fieldTypes,
        IReadOnlyDictionary<string, TypeRef> exampleTypes,
        IReadOnlyDictionary<string, string> fieldAliasBase,
        IReadOnlyDictionary<string, TypeAliasDecl> allAliasesByName,
        IReadOnlyCollection<string> ambiguousFieldAliases,
        IReadOnlyDictionary<string, IReadOnlyList<string>> variantPositionalFieldTypes,
        IReadOnlyDictionary<string, Dictionary<string, string>> variantNamedFieldTypes,
        IReadOnlyDictionary<(string, string), IReadOnlyList<TypeRef>> ownerPositionalFieldTypes,
        IReadOnlyDictionary<(string, string), Dictionary<string, TypeRef>> ownerNamedFieldTypes,
        IReadOnlyDictionary<string, IReadOnlyList<EffectiveVariant>> ownerEffectiveVariants,
        IReadOnlyDictionary<string, AggregateEquality> equalityModels,
        IReadOnlyCollection<string> ambiguousAggregates,
        IReadOnlyCollection<string> declaredAggregates,
        IReadOnlyCollection<string> declaredNonAggregates,
        IReadOnlyDictionary<string, TypeRef> callReturnTypes,
        IReadOnlyDictionary<string, IReadOnlyList<ParamDecl?>> callParameterSlots,
        IReadOnlyDictionary<string, IReadOnlyList<string>> callCapabilities,
        IReadOnlyDictionary<string, IReadOnlyList<string>> emittedCalleeCapabilities,
        IReadOnlyCollection<string> reboundBuiltInNames,
        IReadOnlyCollection<string> declarationClaimedBuiltInNames,
        IReadOnlyDictionary<string, (TypeAliasDecl Alias, ModuleDecl Owner)> aliasCalls)
    {
        _module = module;
        _moduleLookup = moduleLookup;
        _typeScopes = typeScopes;
        _typeParameters = typeParameters;
        FunctionsByName = functions;
        AliasesByName = aliases;
        _fieldTypes = fieldTypes;
        _exampleTypes = exampleTypes;
        _fieldAliasBase = fieldAliasBase;
        _allAliasesByName = allAliasesByName;
        _ambiguousFieldAliases = ambiguousFieldAliases;
        _variantPositionalFieldTypes = variantPositionalFieldTypes;
        _variantNamedFieldTypes = variantNamedFieldTypes;
        _ownerPositionalFieldTypes = ownerPositionalFieldTypes;
        _ownerNamedFieldTypes = ownerNamedFieldTypes;
        _ownerEffectiveVariants = ownerEffectiveVariants;
        _equalityModels = equalityModels;
        _ambiguousAggregates = ambiguousAggregates;
        _declaredAggregates = declaredAggregates;
        _declaredNonAggregates = declaredNonAggregates;
        _callReturnTypes = callReturnTypes;
        _callParameterSlots = callParameterSlots;
        _callCapabilities = callCapabilities;
        _emittedCalleeCapabilities = emittedCalleeCapabilities;
        _reboundBuiltInNames = reboundBuiltInNames;
        _declarationClaimedBuiltInNames = declarationClaimedBuiltInNames;
        _aliasCalls = aliasCalls;
    }

    /// <summary>
    /// Analyse a module as if it were the entire parsed set.
    /// <para>
    /// Prefer the <see cref="Build(ModuleDecl, IReadOnlyList{ModuleDecl})"/>
    /// overload wherever the full set is available. The equality evidence index
    /// (#367) classifies a type name by what the parsed set declares, so a
    /// single-module set reports a legally-imported sibling's `entity`/`shape`
    /// as undeclared — and an undeclared name whose spelling matches a built-in
    /// scalar is then compared by value rather than by its declared equality.
    /// The shipped pipeline always passes the full set (see
    /// <c>ProofConjectureDispatcher</c> and <c>ModuleVcGenerator</c>); this
    /// overload exists for single-module callers and tests, where that
    /// weakening is a hazard to be aware of.
    /// </para>
    /// </summary>
    public static ModuleAnalysis Build(ModuleDecl module) => Build(module, new[] { module });

    /// <summary>
    /// The modules visible to <paramref name="module"/> for shape/entity/alias
    /// member typing: itself plus every module reachable through its transitive
    /// <c>import</c> closure (matched by module name, the same key import
    /// resolution uses). Transitive because a directly-imported shape's field
    /// may be typed by an alias declared in a module that shape's module imports
    /// (#364 alias chains). A module <paramref name="module"/> does not
    /// (transitively) import is excluded, so it cannot interfere with member
    /// typing across the boundary.
    /// </summary>
    private static List<ModuleDecl> ImportClosure(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        var visible = new List<ModuleDecl>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { module.Name };
        var queue = new Queue<ModuleDecl>();
        queue.Enqueue(module);
        while (queue.Count > 0)
        {
            var m = queue.Dequeue();
            visible.Add(m);
            foreach (var import in m.Imports)
                if (seen.Add(import.ModulePath) && byName.TryGetValue(import.ModulePath, out var target))
                    queue.Enqueue(target);
        }
        return visible;
    }

    /// <summary>
    /// The union declarations <paramref name="module"/> can reference in a match
    /// arm: its OWN unions plus those it DIRECTLY imports, honoring selective
    /// imports — <c>import B { Ev }</c> exposes only union <c>Ev</c>, a bare
    /// <c>import B</c> exposes all of B's unions. This is deliberately
    /// non-transitive and own-only (#469): a module cannot name a variant of a
    /// union it does not itself import, so a non-imported same-named variant in
    /// a sibling (or a merely-transitively-reachable) module must not poison it
    /// (selective-import isolation). Reuses the
    /// <c>UfcsRewriter</c> import-filter idiom, not a new visibility resolver.
    /// </summary>
    private static IEnumerable<AstNode> VisibleUnions(
        ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl> byName)
    {
        foreach (var u in module.Declarations.Where(IsUnionOrEnum))
            yield return u;
        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null; // bare import → all of the source's own unions
            foreach (var u in source.Declarations.Where(IsUnionOrEnum).Where(VisibilityRules.IsImportable))
                if (selected is null || selected.Contains(VariantDomains.DeclaredTypeName(u)!))
                    yield return u;
        }
    }

    // An enum is a payload-less variant domain (#353), so it is indexed
    // beside the unions wherever a union is.
    private static bool IsUnionOrEnum(AstNode declaration) => declaration is UnionDecl or EnumDecl;

    /// <summary>
    /// The <see cref="ErrorDecl"/>s visible to <paramref name="module"/> — own +
    /// DIRECT selective imports, the exact same discipline as
    /// <see cref="VisibleUnions"/>. An error carries payload-bearing variants
    /// (<c>Bad(amount: Integer)</c>) analogous to a union, so its variants feed
    /// the same payload index.
    /// </summary>
    private static IEnumerable<(string DeclaringModule, ErrorDecl Error)> VisibleErrors(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        foreach (var e in module.Declarations.OfType<ErrorDecl>())
            yield return (module.Name, e);
        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null; // bare import → all of the source's own errors
            foreach (var e in source.Declarations.OfType<ErrorDecl>().Where(VisibilityRules.IsImportable))
                if (selected is null || selected.Contains(e.Name))
                    yield return (import.ModulePath, e);
        }
    }

    /// <summary>
    /// Every variant domain visible to <paramref name="module"/> — unions AND
    /// errors. Both destructure the same way in a match arm, so an error
    /// variant's payload binder types (and a nested table over it discharges)
    /// exactly like a union variant's; feeding both through one payload-indexing
    /// pass keeps the poison-on-conflict, owner-qualification, and visibility
    /// rules identical across the two (#394 :134). Domains come from the
    /// variant-domain owner (#613), so an error's EFFECTIVE variants (extern
    /// faults' payloads) index like declared ones.
    /// </summary>
    private static IEnumerable<VariantDomain> VisibleVariantOwners(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        var scope = VariantDomains.InjectionScope.Build(byName.Values.ToList());
        foreach (var u in VisibleUnions(module, byName))
            yield return VariantDomains.DomainOf(module.Name, u, scope)!;
        foreach (var (declaringModule, e) in VisibleErrors(module, byName))
            yield return VariantDomains.DomainOf(declaringModule, e, scope)!;
        // The ExternFault built-in has no AST declaration, so the walks above
        // never see it — without this, an `Unexpected { Detail: d }` arm
        // binding stays untypeable and a nested table over it is waved through
        // (catch-all) or Refused instead of checked. Last, so a same-named
        // declared variant keeps its first-wins/poison behaviour.
        yield return VariantDomains.ExternFaultDomain(scope);
        foreach (var builtIn in VariantDomains.BuiltInErrorDomains)
            yield return builtIn;
        foreach (var builtIn in VariantDomains.BuiltInUnionDomains)
            yield return builtIn;
    }

    /// <summary>
    /// The shape / entity declarations that may contribute a
    /// <c>(TypeName, field)</c> field-type ENTRY for <paramref name="module"/>:
    /// its own aggregates plus those it DIRECTLY imports, honoring selective
    /// imports (same rule as <see cref="VisibleUnions"/>). A non-imported (or
    /// non-selected) same-named aggregate must not overwrite a visible one's key
    /// with a hidden field type (a false Failed/Refused otherwise).
    /// This governs only WHICH aggregate owns a key; a selected type's field
    /// alias still resolves its base through the transitive
    /// <see cref="ImportClosure"/> (that loop stays transitive for #364 chains).
    /// </summary>
    private static IEnumerable<(string Name, IReadOnlyList<FieldDecl> Fields, EntityDecl? Entity,
        IReadOnlyList<ExampleBlock> Examples, SourceLocation Location)> VisibleAggregates(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        foreach (var s in module.Declarations.OfType<ShapeDecl>())
            yield return (s.Name, s.Fields, null, s.Examples, s.Location);
        foreach (var e in module.Declarations.OfType<EntityDecl>())
            yield return (e.Name, e.Fields, e, e.Examples, e.Location);
        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null; // bare import → all of the source's own aggregates
            foreach (var s in source.Declarations.OfType<ShapeDecl>())
                if (selected is null || selected.Contains(s.Name))
                    yield return (s.Name, s.Fields, null, s.Examples, s.Location);
            foreach (var e in source.Declarations.OfType<EntityDecl>())
                if (selected is null || selected.Contains(e.Name))
                    yield return (e.Name, e.Fields, e, e.Examples, e.Location);
        }
    }

    /// <summary>The trait declarations <paramref name="module"/> can name: its
    /// own and those it directly imports, honoring selective imports (the
    /// <see cref="VisibleAggregates"/> rule).</summary>
    private static IEnumerable<TraitDecl> VisibleTraits(ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        foreach (var t in module.Declarations.OfType<TraitDecl>())
            yield return t;
        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var t in source.Declarations.OfType<TraitDecl>())
                if (selected is null || selected.Contains(t.Name))
                    yield return t;
        }
    }

    /// <summary>
    /// Build per-module analysis. <paramref name="allModules"/> is the full set
    /// in scope: function and alias resolution stays scoped to
    /// <paramref name="module"/> (existing behavior), but member-projection
    /// field types and their alias chains are indexed across every module so a
    /// proof projecting a field on an imported shape/entity is typed correctly
    /// (#364, cross-module).
    /// </summary>
    public static ModuleAnalysis Build(ModuleDecl module, IReadOnlyList<ModuleDecl> allModules) =>
        Build(module, allModules, withCallReturnTypes: true);

    /// <summary>
    /// Everything <see cref="Build(ModuleDecl, IReadOnlyList{ModuleDecl})"/>
    /// indexes EXCEPT <see cref="CallReturnTypeName"/> — the declaration, scope and
    /// binder tier, which is the tier that can be built without first knowing
    /// what a call RETURNS.
    /// <para>
    /// The layer is named rather than implied because it is load-bearing:
    /// the emits inference (<c>IntentInferrer.InferEmits</c>) requires a
    /// <see cref="ModuleAnalysis"/> to know which names a function BINDS, and
    /// the full build reads that inference into <see cref="CallEmits"/> for
    /// the call-site lowering's refusal rule. Those two are not an information
    /// cycle — they are one monolithic constructor spanning two tiers — and
    /// this entry point is the lower one.
    /// </para>
    /// <para>
    /// Safe for that caller because <c>BoundSites.BindersUnder</c>, the only
    /// thing the emits inference reads an analysis for, is TYPE-INDEPENDENT: a
    /// <c>let</c>'s name is added to the binder set before its type is
    /// inferred, and an arm's binders come from the purely syntactic
    /// <c>ArmBoundNames</c>. Typing moves <c>Scope</c>, never <c>binders</c> —
    /// the same distinction AGENTS.md draws between the two. That is a claim
    /// about today's implementation, so it is pinned in both directions by
    /// <c>BinderTierIndependenceTests</c> (a targeted corpus and a sweep of
    /// every gated directory) rather than left to this comment.
    /// </para>
    /// <para>
    /// It is NOT a partially-built <see cref="Build(ModuleDecl,
    /// IReadOnlyList{ModuleDecl})"/>. A memoised constructor with cycle
    /// detection would hand this caller an analysis whose call-return index is
    /// silently EMPTY on exactly the shapes that index exists to type — a
    /// starved answer wearing an answer's name, which compiles clean and fails
    /// nothing. Asking for the tier you can use is a decline that returns
    /// nothing; being handed a hollow full analysis is not.
    /// </para>
    /// </summary>
    public static ModuleAnalysis BuildWithoutCallReturnTypes(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules) =>
        Build(module, allModules, withCallReturnTypes: false);

    private static ModuleAnalysis Build(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules, bool withCallReturnTypes)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));
        var functions = module.Declarations
            .OfType<FunctionDecl>()
            .GroupBy(f => f.Name)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var aliases = module.Declarations
            .OfType<TypeAliasDecl>()
            .GroupBy(a => a.Name)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var fieldTypes = new Dictionary<(string, string), TypeRef>();
        var exampleTypes = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        var fieldAliasBase = new Dictionary<string, string>(StringComparer.Ordinal);

        // Member-typing indexing is scoped to what `module` can actually SEE,
        // not the whole run — a non-imported module cannot be referenced in valid
        // Trulic, so excluding it regresses no valid program while stopping
        // cross-boundary interference (an unrelated/hidden shape/entity/alias/
        // variant sharing a name would otherwise occupy, overwrite, or poison a
        // key — a false Failed/Refused). Two axes, both preserving #364:
        //  - WHICH declaration OWNS a `(name, field)` entry (aggregates) or a
        //    variant name is `own + DIRECT selective imports` (`VisibleAggregates`
        //    / `VisibleUnions`, honoring `import B { … }` lists, #469): a module
        //    can only name a type/union it imports, so a hidden same-named one
        //    must not take its key;
        //  - HOW a visible type's field alias resolves its base uses the
        //    TRANSITIVE module import closure (`visibleModules`, the alias loop) —
        //    a directly-imported shape's field alias may live in a module that
        //    shape's module imports, so the chain needs transit.
        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var m in allModules)
        {
            // First-wins on a name clash, matching ImportGraphAnalyzer /
            // UfcsRewriter: the first-declared module owns the name, so a later
            // duplicate can't silently displace the one earlier passes already
            // resolved against. (netstandard2.0 — no Dictionary.TryAdd.)
            if (!byName.ContainsKey(m.Name))
                byName[m.Name] = m;
        }
        var visibleModules = ImportClosure(module, byName);
        var typeScopes = BuildTypeScopes(visibleModules, out var typeParameters);

        // Pass 1 — shapes/entities contribute their field-type entries, winning
        // any name clash with a variant (declared aggregate types take
        // precedence). Contribution is scoped to `VisibleAggregates` (own +
        // DIRECT selective imports), NOT the transitive module closure: a hidden
        // (non-imported / non-selected) same-named aggregate must not overwrite a
        // visible one's `(name, field)` key with a field type the module cannot
        // reference — that is a false Failed/Refused. Alias
        // chains still resolve transitively (the alias loop below), so a selected
        // type's field alias defined in a transitively-imported module resolves.
        //
        // A `(type, field)` key two visible aggregates claim with DIFFERENT
        // declared types is POISONED (entry removed), not last-write-wins: the
        // bare name cannot say which declaration it meant, and silently taking
        // the last one makes member typing depend on import ORDER — and lets an
        // equality plan built from one declaration run against the other's
        // field types. Same rule as _ambiguousFieldAliases.
        var ambiguousFields = new HashSet<(string, string)>();
        foreach (var (name, fields, _, examples, location) in VisibleAggregates(module, byName))
        {
            var exampleType = TypeRef.Simple(name, location);
            foreach (var example in examples)
                exampleTypes[$"{name}.{example.Name}"] = example.Type ?? exampleType;
            foreach (var f in fields)
            {
                var key = (name, f.Name);
                if (fieldTypes.TryGetValue(key, out var prior))
                {
                    if (!SameDeclaredType(prior, f.Type)) ambiguousFields.Add(key);
                    continue;
                }
                fieldTypes[key] = f.Type;
            }
        }
        foreach (var poisoned in ambiguousFields)
            fieldTypes.Remove(poisoned);

        // Pass 1b — a visible trait's fields (#751). A value typed by a trait
        // is one of its implementers, and conformance makes each of them
        // declare the trait's fields with the trait's types (#698), so
        // `item.Total` over `item: Billable` ranges over `Money` and carries
        // its checks. A trait never displaces an aggregate's key, and a key
        // two visible traits declare differently is poisoned, as above.
        var ambiguousTraitFields = new HashSet<(string, string)>();
        var traitFields = new Dictionary<(string, string), TypeRef>();
        foreach (var trait in VisibleTraits(module, byName))
        {
            foreach (var f in trait.Fields)
            {
                var key = (trait.Name, f.Name);
                if (fieldTypes.ContainsKey(key))
                    continue;
                if (traitFields.TryGetValue(key, out var prior))
                {
                    if (!SameDeclaredType(prior, f.Type)) ambiguousTraitFields.Add(key);
                    continue;
                }
                traitFields[key] = f.Type;
            }
        }
        foreach (var entry in traitFields)
            if (!ambiguousTraitFields.Contains(entry.Key))
                fieldTypes[entry.Key] = entry.Value;

        // #367 — the declared-equality model per visible aggregate: which
        // fields decide a value's equality (all of them for a shape, the
        // identity fields for an entity). Same visibility rule as the
        // field-type index, with poison-on-conflict: two visible aggregates
        // claiming the name with a DIFFERENT model leave the name unpinned, so
        // the equality site refuses rather than expand the wrong structure.
        var equalityModels = new Dictionary<string, AggregateEquality>(StringComparer.Ordinal);
        var ambiguousAggregates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, fields, entity, _, _) in VisibleAggregates(module, byName))
        {
            var model = new AggregateEquality(
                name,
                entity is not null,
                fields.Select(f => (f.Name, RenderTypeRef(f.Type))).ToList(),
                entity is null
                    ? Array.Empty<string>()
                    : EntityIdentityAnalyzer.ResolveForCodeGen(entity));
            if (equalityModels.TryGetValue(name, out var existing))
            {
                if (!existing.SameModelAs(model)) ambiguousAggregates.Add(name);
                continue;
            }
            equalityModels[name] = model;
        }

        // Every type name DECLARED anywhere in the parsed
        // set, whatever its kind and wherever it lives. The equality classifier
        // may only fall back to the built-in scalar table for a name nothing
        // declares: a name that IS declared but is not a visible shape/entity
        // (a union, trait, error, unresolved alias, or an aggregate hidden
        // behind a selective import) has a declared equality this module cannot
        // read, and granting it the built-in `=` discharges false claims.
        var declaredAggregates = new HashSet<string>(StringComparer.Ordinal);
        var declaredNonAggregates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in allModules)
        {
            foreach (var decl in m.Declarations)
            {
                switch (decl)
                {
                    case ShapeDecl s: declaredAggregates.Add(s.Name); break;
                    case EntityDecl e: declaredAggregates.Add(e.Name); break;
                    case UnionDecl u: declaredNonAggregates.Add(u.Name); break;
                    case EnumDecl en: declaredNonAggregates.Add(en.Name); break;
                    case ErrorDecl er: declaredNonAggregates.Add(er.Name); break;
                    case TraitDecl t: declaredNonAggregates.Add(t.Name); break;
                    case TypeAliasDecl a: declaredNonAggregates.Add(a.Name); break;
                }
            }
        }
        foreach (var poisoned in ambiguousAggregates)
            equalityModels.Remove(poisoned);
        // Pass 2 — union AND error variant payload fields (both destructure the
        // same way, so an error arm binder types like a union arm's — #394 :134),
        // so a column bound from a fact's event field (`evt.Amount`) or a
        // table over an error-arm binding types. Add-if-absent so a
        // variant never clobbers a shape/entity field. Variant-vs-variant
        // collisions across unions are POISONED: two same-named variants with
        // DIFFERENTLY-typed same-named fields are ambiguous, so the key is
        // removed entirely — `MemberDeclaredTypeName` then returns null and the
        // column un-types (the table Refuses honestly) rather than silently
        // reasoning over an unrelated variant's sort. Identical-type duplicates
        // are harmless and keep the entry.
        //
        // Variant visibility is `VisibleUnions` (self + DIRECT imports, honoring
        // selective `import B { … }` lists), NOT the transitive module closure:
        // a match arm can only name a variant of a union the module itself
        // imports, so a non-imported same-named variant — in an unrelated
        // sibling, a merely-transitive module, or a non-selected union of a
        // selectively-imported module — must not poison it.
        // Ordered payload-field declared types per variant name carry the same
        // poison-on-conflict rule as the by-name index: two unions declaring a
        // same-named variant with a DIFFERENT ordered payload shape (arity or
        // any declared type) poison the entry so a positional bind un-types.
        var variantPositional = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var poisonedPositional = new HashSet<string>(StringComparer.Ordinal);
        // Variant-specific NAMED payload types (variant → {field → type}), with a
        // per-(variant, field) poison set — populated for EVERY visible variant
        // field, independent of whether an aggregate owns the shared key, so a
        // named bind resolves the variant's own field even when a same-named
        // shape owns the aggregate `(name, field)` entry.
        var variantNamed = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var poisonedNamedKeys = new HashSet<(string, string)>();
        // Owner-QUALIFIED payload types, keyed by (union, variant), for a match
        // pattern that names its union (`SomeUnion.Variants.Bumped(x)` — the form
        // the UfcsRewriter produces when the subject's union type is known). The
        // owner disambiguates, so these are NOT poisoned by a same-named variant
        // in a DIFFERENT union: a qualified pattern types even when the bare name
        // is ambiguous (#394 :1449). Only two same-NAMED unions (rare) poison a
        // shared (union, variant) key.
        var ownerPositional = new Dictionary<(string, string), IReadOnlyList<TypeRef>>();
        var ownerNamed = new Dictionary<(string, string), Dictionary<string, TypeRef>>();
        var poisonedOwnerKeys = new HashSet<(string, string)>();
        // The effective variant LIST per owner, and the owners no consumer may
        // read one from. An owner is poisoned when two visible declarations
        // share its name and disagree about a variant's payload, and also when
        // they disagree about WHICH variants exist: either way the list below is
        // not the domain of any one declared type.
        var ownerVariants = new Dictionary<string, List<EffectiveVariant>>(StringComparer.Ordinal);
        var poisonedOwners = new HashSet<string>(StringComparer.Ordinal);
        var variantFieldType = new Dictionary<(string, string), string>();
        var poisonedVariantKeys = new HashSet<(string, string)>();
        foreach (var domain in VisibleVariantOwners(module, byName))
        {
            var effective = domain.EffectiveVariants
                .Select(v => new EffectiveVariant(
                    v.Name, v.Fields.Select(f => f.Name).ToList(), UnionCases.TypeOf(v)))
                .ToList();
            if (ownerVariants.TryGetValue(domain.Name, out var seenVariants))
            {
                // A second domain claiming this name. Same variants and same
                // payload arities is the harmless case (one type reached twice);
                // anything else means two types share a name and no single list
                // is theirs.
                if (!RenderVariants(seenVariants).SequenceEqual(
                        RenderVariants(effective), StringComparer.Ordinal))
                {
                    poisonedOwners.Add(domain.Name);
                }
            }
            else
            {
                ownerVariants[domain.Name] = effective;
            }

            foreach (var variant in domain.EffectiveVariants)
            {
                var okey = (domain.Name, variant.Name);
                if (!poisonedOwnerKeys.Contains(okey))
                {
                    var orderedByOwner = variant.Fields.Select(f => f.Type).ToList();
                    if (ownerPositional.TryGetValue(okey, out var seenOwner)
                        && !seenOwner.Select(RenderTypeRef).SequenceEqual(
                            orderedByOwner.Select(RenderTypeRef), StringComparer.Ordinal))
                    {
                        // Two same-named unions declare this variant differently.
                        ownerPositional.Remove(okey);
                        ownerNamed.Remove(okey);
                        poisonedOwnerKeys.Add(okey);
                    }
                    else
                    {
                        ownerPositional[okey] = orderedByOwner;
                        var byFieldOwner = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
                        foreach (var f in variant.Fields) byFieldOwner[f.Name] = f.Type;
                        ownerNamed[okey] = byFieldOwner;
                    }
                }
                if (!poisonedPositional.Contains(variant.Name))
                {
                    var ordered = variant.Fields.Select(f => f.Type.Name).ToList();
                    if (variantPositional.TryGetValue(variant.Name, out var seen))
                    {
                        if (!seen.SequenceEqual(ordered, StringComparer.Ordinal))
                        {
                            variantPositional.Remove(variant.Name);
                            poisonedPositional.Add(variant.Name);
                        }
                    }
                    else
                    {
                        variantPositional[variant.Name] = ordered;
                    }
                }
                foreach (var f in variant.Fields)
                {
                    // Variant-specific named index (independent of aggregate key
                    // ownership): poison a (variant, field) whose type two visible
                    // variants declare differently.
                    var nkey = (variant.Name, f.Name);
                    if (!poisonedNamedKeys.Contains(nkey))
                    {
                        if (!variantNamed.TryGetValue(variant.Name, out var byField))
                            variantNamed[variant.Name] = byField = new Dictionary<string, string>(StringComparer.Ordinal);
                        if (byField.TryGetValue(f.Name, out var seenNamed))
                        {
                            if (!string.Equals(seenNamed, f.Type.Name, StringComparison.Ordinal))
                            {
                                byField.Remove(f.Name);
                                poisonedNamedKeys.Add(nkey);
                            }
                        }
                        else
                        {
                            byField[f.Name] = f.Type.Name;
                        }
                    }

                    var key = (variant.Name, f.Name);
                    if (poisonedVariantKeys.Contains(key))
                        continue;
                    if (variantFieldType.TryGetValue(key, out var seenType))
                    {
                        // A prior variant already contributed this key. A
                        // differing declared type is ambiguous → poison.
                        if (!string.Equals(seenType, f.Type.Name, StringComparison.Ordinal))
                        {
                            fieldTypes.Remove(key);
                            variantFieldType.Remove(key);
                            poisonedVariantKeys.Add(key);
                        }
                    }
                    else if (!fieldTypes.ContainsKey(key))
                    {
                        // Free key (no shape/entity owns it): the variant fills it.
                        fieldTypes[key] = f.Type;
                        variantFieldType[key] = f.Type.Name;
                    }
                    // else: a shape/entity owns the key — it wins, untouched.
                }
            }
        }

        foreach (var poisoned in poisonedOwnerKeys) poisonedOwners.Add(poisoned.Item1);
        var ownerEffectiveVariants = ownerVariants
            .Where(entry => !poisonedOwners.Contains(entry.Key))
            .ToDictionary(
                entry => entry.Key,
                entry => (IReadOnlyList<EffectiveVariant>)entry.Value,
                StringComparer.Ordinal);

        // Alias chains across the closure (not the whole run): a non-imported
        // module's same-named alias must not overwrite a visible alias's base
        // (the same cross-module leak as the shape/variant keys). Imported
        // aliases stay in the closure, so #364 cross-module alias resolution is
        // preserved.
        var allAliasesByName = new Dictionary<string, TypeAliasDecl>(StringComparer.Ordinal);
        var ambiguousFieldAliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in visibleModules)
            foreach (var alias in m.Declarations.OfType<TypeAliasDecl>())
            {
                // First-wins on a name clash within the closure: `visibleModules`
                // leads with the current module, so a LOCAL alias wins over a
                // same-named imported one — matching `LookupAlias` /
                // `BaseTypeName` (which resolve against the current module's
                // `aliases` first) and the compiler's name resolution.
                if (!allAliasesByName.ContainsKey(alias.Name)) allAliasesByName[alias.Name] = alias;
                if (fieldAliasBase.TryGetValue(alias.Name, out var seenBase))
                {
                    // The SAME alias name in another visible module with a DIFFERING
                    // base is genuinely ambiguous: a bare field type name can't say
                    // which module's alias it meant. First-wins picks the current
                    // module's, which is WRONG for an imported field whose alias is
                    // the other module's — the table would verify over the wrong
                    // refined domain (:476). Flag it so a field typed by it un-types
                    // and the table Refuses honestly instead.
                    if (!string.Equals(seenBase, alias.BaseType.Name, StringComparison.Ordinal))
                        ambiguousFieldAliases.Add(alias.Name);
                    continue;
                }
                fieldAliasBase[alias.Name] = alias.BaseType.Name;
            }

        var callSignatures = BuildCallSignatures(module, byName);
        var callReturnTypes = withCallReturnTypes ? BuildCallReturnTypes(module, byName, allModules) : default;
        var noReturnTypes = new Dictionary<string, TypeRef>(StringComparer.Ordinal);

        return new ModuleAnalysis(
            module, byName, typeScopes, typeParameters,
            functions, aliases, fieldTypes, exampleTypes, fieldAliasBase, allAliasesByName, ambiguousFieldAliases,
            variantPositional, variantNamed, ownerPositional, ownerNamed, ownerEffectiveVariants,
            equalityModels, ambiguousAggregates, declaredAggregates, declaredNonAggregates,
            callReturnTypes.Kept ?? noReturnTypes,
            callSignatures.Slots,
            callSignatures.Capabilities,
            UfcsRewriter.VisibleCalleeCapabilities(module, allModules, byName),
            VariantDomains.ReboundBuiltInNames(module, byName),
            VariantDomains.DeclarationClaimedBuiltInNames(module, byName),
            BuildAliasCalls(module, byName))
        {
            _callSpellings = callSignatures.Spellings,
            _hiddenCallSpellings = callSignatures.HiddenSpellings,
            _declaredCallParameters = callSignatures.DeclaredSlots,
            _declaredCallReturnTypes = callReturnTypes.Declared ?? noReturnTypes,
            BuiltOver = allModules.ToArray(),
            WithCallReturnTypes = withCallReturnTypes,
            _receiverCallees = UfcsRewriter.VisibleReceiverCallees(module, allModules, byName),
            _emittingCallSpellings = withCallReturnTypes
                ? BuildEmittingCallSpellings(module, byName, allModules)
                : new HashSet<string>(StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// The declared PARAMETER slots of the callable declaration a target names, or
    /// <see langword="null"/> when this module cannot resolve the spelling to
    /// exactly one function's signature. Declined, never guessed.
    /// <para>
    /// One entry per declared parameter, in order. An entry is
    /// <see langword="null"/> where THAT slot alone has no answer this module
    /// can state, so a caller reads the slot it is asking about and nothing
    /// else. A slot declines on its own because the facts that spoil one are
    /// properties of one parameter's declared type, and a signature-wide
    /// decline would silence the plain slots beside it — a false negative on a
    /// position the emitter has already committed to.
    /// <c>NumericNarrowingAnalyzerTests.EveryDoor_AnswersIdentityPerSlot</c>
    /// crosses that against every door.
    /// </para>
    /// <para>
    /// This is the SLOT question, not the value question, so it declines on a
    /// different set than <see cref="CallReturnTypeName"/>: a <c>rejects</c>,
    /// <c>extern</c>, generic-returning or emitting callee still declares its
    /// parameters plainly, and those poisons are about what a call's VALUE is.
    /// </para>
    /// <para>
    /// One syntax spells a function call, a variant construction, an error
    /// form, a record construction and a pattern destructuring (ADR-0030) — and
    /// that sharing is NOT a reason to withhold an answer here. A key exists in
    /// this index only where the import discipline admits it: the qualifier
    /// comes from <c>ImportBindings.QualifiersOf</c> and the name passes the
    /// import's selective list, which is the same reader the emitters use to
    /// decide what a qualified spelling names. So a spelling this index answers
    /// for is one the emitter lowers as a call to that function.
    /// <c>CallSpellingResolutionTests</c> measures that against what
    /// <c>ExpressionEmitter</c> lowers, and records the collision class where
    /// the emitter's two doors resolve one spelling in opposite directions.
    /// </para>
    /// <para>
    /// This is the call half of what <b>#763</b> prescribes — one owner
    /// answering "what type does this position declare?" that every position
    /// consults. The pattern half is the typing pass's pattern slots
    /// (<c>TypedModule.PatternSlotOf</c>, walked by <c>Binding.PatternPositions</c>), and
    /// <c>NumericNarrowingAnalyzerTests.EverySyntaxDoor…</c> is the derived
    /// gate over the positions for this subset. Anyone continuing #763 extends
    /// those rather than building a third owner.
    /// </para>
    /// </summary>
    public IReadOnlyList<ParamDecl?>? CallParameterSlots(
        AstNode target, ISet<string>? binders = null) => target switch
    {
        IdentifierExpr id =>
            AliasCall(target, binders) is { } alias
                ? [new ParamDecl("value", alias.ParameterType.Type, [], target.Location)]
                : _callParameterSlots.TryGetValue(id.Name, out var bare) ? bare : null,
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 =>
            AliasCall(target, binders) is { } alias
                ? [new ParamDecl("value", alias.ParameterType.Type, [], target.Location)]
                : _callParameterSlots.TryGetValue(string.Join(".", q.Parts), out var qualified)
                    ? qualified : null,
        _ => null,
    };

    /// <summary>Resolves an alias call through local and imported spellings.
    /// A lexical binder or an owning function keeps the spelling.</summary>
    internal BoundAliasCall? AliasCall(AstNode target, ISet<string>? binders = null)
    {
        var (key, head) = target switch
        {
            IdentifierExpr id => (id.Name, id.Name),
            QualifiedIdentifierExpr q when q.Parts.Count >= 2 =>
                (string.Join(".", q.Parts), q.Parts[0]),
            _ => (null, null),
        };
        var localAliasOwns = target switch
        {
            IdentifierExpr id => AliasesByName.ContainsKey(id.Name),
            QualifiedIdentifierExpr q when q.Parts.Count >= 2
                => q.Parts.Take(q.Parts.Count - 1).SequenceEqual(
                       _module.Name.Split('.'), StringComparer.Ordinal)
                   && AliasesByName.ContainsKey(q.Parts[^1]),
            _ => false,
        };
        var localFunctionOwns = target switch
        {
            IdentifierExpr id => FunctionsByName.ContainsKey(id.Name),
            QualifiedIdentifierExpr q when q.Parts.Count >= 2
                => q.Parts.Take(q.Parts.Count - 1).SequenceEqual(
                       _module.Name.Split('.'), StringComparer.Ordinal)
                   && FunctionsByName.ContainsKey(q.Parts[^1]),
            _ => false,
        };
        if (key is null || head is null || binders?.Contains(head) == true
            || localFunctionOwns
            || _callSpellings.Contains(key) && !localAliasOwns
            || !_aliasCalls.TryGetValue(key, out var found))
            return null;

        var aliasType = BindType(TypeRef.Simple(found.Alias.Name, target.Location), found.Owner);
        var parameter = BindType(found.Alias.BaseType, found.Owner);
        if (aliasType is null || parameter is null) return null;
        BoundType result = aliasType;
        return new BoundAliasCall(
            Relocate(aliasType, target.Location),
            Relocate(parameter, target.Location),
            Relocate(result, target.Location));
    }

    private static Dictionary<string, (TypeAliasDecl Alias, ModuleDecl Owner)> BuildAliasCalls(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        var calls = new Dictionary<string, (TypeAliasDecl, ModuleDecl)>(StringComparer.Ordinal);
        var poisoned = new HashSet<string>(StringComparer.Ordinal);
        var local = new HashSet<string>(StringComparer.Ordinal);

        void Offer(string key, TypeAliasDecl alias, ModuleDecl owner, bool isLocal)
        {
            if (poisoned.Contains(key)) return;
            if (!calls.TryGetValue(key, out var prior))
            {
                calls[key] = (alias, owner);
                if (isLocal) local.Add(key);
                return;
            }
            if (local.Contains(key)) return;
            if (!ReferenceEquals(prior.Item2, owner))
            {
                calls.Remove(key);
                poisoned.Add(key);
            }
        }

        foreach (var alias in module.Declarations.OfType<TypeAliasDecl>())
        {
            Offer(alias.Name, alias, module, true);
            Offer(module.Name + "." + alias.Name, alias, module, true);
        }
        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var owner)
                || ReferenceEquals(owner, module))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var alias in owner.Declarations.OfType<TypeAliasDecl>())
            {
                if (selected is not null && !selected.Contains(alias.Name)) continue;
                Offer(alias.Name, alias, owner, false);
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    Offer(qualifier + "." + alias.Name, alias, owner, false);
            }
        }
        return calls;
    }

    private IReadOnlyCollection<string> _callSpellings = Array.Empty<string>();

    /// <summary>The spellings only another module's private function answers
    /// (<see cref="ImportBindings.Hides"/>), none of which a visible function
    /// claims.</summary>
    private IReadOnlyCollection<string> _hiddenCallSpellings = Array.Empty<string>();

    private IReadOnlyCollection<string> _receiverCallees = Array.Empty<string>();

    /// <summary>
    /// The call spellings whose callee directly or transitively emits an
    /// intent, under the visibility discipline of <see cref="CallReturnTypeRef"/>.
    /// Read through <see cref="CallEmits"/>.
    /// </summary>
    private IReadOnlyCollection<string> _emittingCallSpellings = Array.Empty<string>();

    /// <summary>
    /// Whether the function <paramref name="target"/> spells directly or
    /// transitively emits an intent — the emitted-shape oracle the call-site
    /// lowering reads (#694): such a call is hoisted and its intents merged
    /// into the caller's bag, so a position the statement evaluates only on
    /// some paths cannot hold it (<c>TypeChecker.CheckEffectfulCallsInConditionalPositions</c>).
    /// <para>
    /// Built from each declaring module's inferred-emits map
    /// (<c>IntentInferrer.InferEmits</c>) — the SAME map <c>FunctionEmitter</c>
    /// shapes that module's signatures from — so the analyzer and the emitter
    /// read one answer. A spelling two visible functions share answers true
    /// when either emits; TRULIC2003 refuses such a call before the emitter
    /// reads it.
    /// </para>
    /// </summary>
    public bool CallEmits(AstNode target) => target switch
    {
        IdentifierExpr id => _emittingCallSpellings.Contains(id.Name),
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 =>
            _emittingCallSpellings.Contains(string.Join(".", q.Parts)),
        _ => false,
    };

    /// <summary>Whether the visible function a bare <paramref name="name"/>
    /// names can take a receiver (<c>V.name(…)</c> lowers to <c>name(V, …)</c>),
    /// by the UFCS rewrite's own rule (<c>UfcsRewriter.VisibleReceiverCallees</c>).
    /// An <c>extern</c> never does.</summary>
    internal bool TakesAReceiver(string name) => _receiverCallees.Contains(name);

    /// <summary>
    /// Whether some visible function answers this qualified spelling, under the
    /// import discipline <see cref="CallParameterSlots"/> reads. It answers
    /// yes where two functions with different signatures share the spelling
    /// too: that spelling names a function, and the slot index declines only
    /// which one.
    /// </summary>
    internal bool NamesAFunction(QualifiedIdentifierExpr target) =>
        target is not null && _callSpellings.Contains(string.Join(".", target.Parts));

    /// <summary>Whether only another module's private function answers this
    /// spelling: the call names it, and is refused as private (TRULIC2176),
    /// not as a name with no function.</summary>
    internal bool NamesOnlyAPrivateFunction(QualifiedIdentifierExpr target) =>
        target is not null && _hiddenCallSpellings.Contains(string.Join(".", target.Parts));

    /// <summary>
    /// The parameters of the function a MEMBER-ACCESS call target names, with
    /// the receiver as the first. <see cref="CallParameterSlots"/> declines
    /// this target on purpose, because its written arguments sit one slot
    /// over. The emitter binds such a call by the member's bare name, the same
    /// reading <see cref="CallCallee"/>'s member arm gives, and an intrinsic
    /// name is declined here as it is there.
    /// </summary>
    internal IReadOnlyList<ParamDecl?>? ReceiverCallParameterSlots(MemberAccessExpr member) =>
        member is null || IntrinsicMemberCalls.IsReserved(member.MemberName)
            ? null
            : _callParameterSlots.TryGetValue(member.MemberName, out var slots) ? slots : null;

    /// <summary>
    /// The function a call target names: the NAME the emitted call uses, and the
    /// capabilities that function declares (ADR-0011). <see langword="null"/>
    /// when this module cannot resolve the spelling to exactly one function.
    /// Declined, never guessed — the same discipline as
    /// <see cref="CallParameterSlots"/>, from the same index walk.
    /// <para>
    /// The two travel together on purpose. A consumer that took the capabilities
    /// here and read the name from a switch of its own would carry two
    /// enumerations of the same node shapes, and the day they drift it either
    /// drops a decided finding or reports one under a name this index never
    /// answered for. One switch cannot drift from itself.
    /// </para>
    /// <para>
    /// An EMPTY capability list is an answer, not a decline: it says "this call
    /// needs nothing threaded". Null says "this module cannot say what this
    /// spelling names".
    /// </para>
    /// <para>
    /// A MEMBER-ACCESS target answers here and does not in
    /// <see cref="CallParameterSlots"/>, because the two consumers ask about
    /// different halves of the emitted call. <c>ExpressionEmitter</c> coerces a
    /// member-access call's written arguments one slot over (the receiver IS
    /// params[0]), so the slot index would answer about the wrong parameter;
    /// the capability arguments it appends are read from the callee's BARE
    /// name, and that map — <c>UfcsRewriter.VisibleCalleeCapabilities</c> — is
    /// what this arm reads. It applies NO receiver test, because the emitter
    /// applies none: <c>TryRewriteUfcsCall</c>'s kind gate returns before its
    /// receiver check for a <c>contextual</c> callee, so the emitted call binds
    /// the spelling whatever the receiver is. A rule more precise than the
    /// emitter's declines a spelling the emitter still lowers, which ADR-0030
    /// calls the bug rather than the caution. An intrinsic member call is
    /// declined outright: <see cref="IntrinsicMemberCalls"/> owns that
    /// vocabulary and <c>UfcsRewriter</c> refuses to lower a user function
    /// sharing one of those names.
    /// </para>
    /// </summary>
    public CalleeCapabilities? CallCallee(AstNode target) => target switch
    {
        IdentifierExpr id when _callCapabilities.TryGetValue(id.Name, out var bare) =>
            new CalleeCapabilities(id.Name, bare),
        QualifiedIdentifierExpr q when q.Parts.Count >= 2
            && _callCapabilities.TryGetValue(string.Join(".", q.Parts), out var qualified) =>
            new CalleeCapabilities(q.Parts[q.Parts.Count - 1], qualified),
        MemberAccessExpr member
            when !IntrinsicMemberCalls.IsReserved(member.MemberName)
                 && _emittedCalleeCapabilities.TryGetValue(member.MemberName, out var ufcs) =>
            new CalleeCapabilities(member.MemberName, ufcs),
        _ => null,
    };

    /// <summary>
    /// Indexes the declared parameter list of every function this module can
    /// NAME, under every spelling it can write it — the same visibility and
    /// spelling discipline as <see cref="BuildCallReturnTypes"/>, read from the
    /// same import owner so the two cannot disagree about what names an import
    /// — plus the capabilities each of those functions declares, from the same
    /// walk so the two indexes can never describe different scopes.
    /// </summary>
    private static (Dictionary<string, IReadOnlyList<ParamDecl?>> Slots,
                    Dictionary<string, IReadOnlyList<ParamDecl?>> DeclaredSlots,
                    Dictionary<string, IReadOnlyList<string>> Capabilities,
                    HashSet<string> Spellings,
                    HashSet<string> HiddenSpellings)
        BuildCallSignatures(ModuleDecl module, Dictionary<string, ModuleDecl> byName)
    {
        var spellings = new HashSet<string>(StringComparer.Ordinal);
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        var slots = new Dictionary<string, IReadOnlyList<ParamDecl?>>(StringComparer.Ordinal);
        var poisoned = new HashSet<string>(StringComparer.Ordinal);
        // Every slot as declared, drifted names kept (#1208).
        var declaredSlots = new Dictionary<string, IReadOnlyList<ParamDecl?>>(StringComparer.Ordinal);
        var declaredPoisoned = new HashSet<string>(StringComparer.Ordinal);
        var capabilities = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var poisonedCapabilities = new HashSet<string>(StringComparer.Ordinal);

        // Each parameter kept only if ITS OWN declared type name means the same
        // declaration in the consuming module as where the function was
        // written; the others stand. A parameter's type name drifts across
        // scopes for exactly the reason a RETURN type's does — the index
        // carries a bare name and every consumer re-resolves it in ITS scope —
        // so a library `Sink(k: Count)` over `type Count: Decimal`, read by a
        // consumer declaring its own `type Count: Integer`, would answer about
        // a slot the callee never declares. Asks the ownership owner, exactly
        // as `IdentityPreserved` does for the return type.
        //
        // Per SLOT, because identity is a fact about one parameter's type name.
        // A return type is one type and its drift spoils the whole answer; a
        // signature is a list, and discarding it for one entry silences the
        // plain slots beside it — a false negative on a position the emitter
        // has already committed to.
        IReadOnlyList<ParamDecl?> PreservedSlots(FunctionDecl fn, ModuleDecl declaringModule)
        {
            if (ReferenceEquals(declaringModule, module)) return fn.Params;
            var kept = new List<ParamDecl?>(fn.Params.Count);
            foreach (var p in fn.Params)
            {
                var agrees = VariantDomains.SameTypeOwner(declaringModule, module, p.Type.Name, byName);
                kept.Add(agrees ? p : null);
            }
            return kept;
        }

        void Offer(string key, FunctionDecl fn, ModuleDecl declaringModule)
        {
            // A GENERIC parameter is NOT poisoned, and this is where the
            // parallel with the return index genuinely stops. A generic return
            // poisons because the index carries a bare NAME, so a consumer
            // reading `Option` without its argument mis-types a match domain.
            // A slot carries the whole `TypeRef`, arguments included, so a
            // consumer sees `List<String>` and answers about it correctly.
            spellings.Add(key);
            var offered = PreservedSlots(fn, declaringModule);
            // A capability list is a property of the DECLARATION, not of the
            // consuming scope, so it needs no per-slot identity check: the
            // vocabulary is closed (`Analysis.Capabilities`) and cannot mean a
            // different thing in another module.
            var offeredCapabilities = fn.Kind == FunctionKind.Contextual
                ? fn.Capabilities
                : Array.Empty<string>();

            if (capabilities.TryGetValue(key, out var seenCapabilities))
            {
                if (!seenCapabilities.SequenceEqual(offeredCapabilities, StringComparer.Ordinal))
                    poisonedCapabilities.Add(key);
            }
            else
            {
                capabilities[key] = offeredCapabilities;
            }

            if (declaredSlots.TryGetValue(key, out var seenDeclared))
            {
                if (!SameSignature(seenDeclared, fn.Params))
                    declaredPoisoned.Add(key);
            }
            else
            {
                declaredSlots[key] = fn.Params;
            }

            if (slots.TryGetValue(key, out var seen))
            {
                if (!SameSignature(seen, offered))
                    poisoned.Add(key);
                return;
            }
            slots[key] = offered;
        }

        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            Offer(fn.Name, fn, module);
            // The module's own full path is a qualifier too; the emitter
            // qualifies it to this module's functions class.
            Offer(module.Name + "." + fn.Name, fn, module);
        }

        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source)
                || ReferenceEquals(source, module))
            {
                continue;
            }
            foreach (var fn in source.Declarations.OfType<FunctionDecl>())
            {
                // Another module's private function lends no spelling and no
                // slot; its spellings are kept apart, so a call that names
                // only it is found and refused (TRULIC2176).
                if (ImportBindings.Hides(import, fn))
                {
                    hidden.Add(fn.Name);
                    foreach (var qualifier in ImportBindings.QualifiersOf(import))
                        hidden.Add(qualifier + "." + fn.Name);
                }
                if (!ImportBindings.Brings(import, fn))
                    continue;
                Offer(fn.Name, fn, source);
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    Offer(qualifier + "." + fn.Name, fn, source);
            }
        }
        hidden.ExceptWith(spellings);

        // NOTHING is poisoned here for sharing a spelling with a constructor
        // form. What makes that safe is the VISIBILITY DISCIPLINE this index
        // and the emitter genuinely share: a key exists here only because
        // `ImportBindings.QualifiersOf` admits that qualifier and the import's
        // selective list admits that name — the same reader `ExpressionEmitter`
        // and `CSharpEmitter` use to decide what a qualified spelling names,
        // pinned by `ImportBindingsAgreementTests`. A spelling this index
        // answers for is one the emitter lowers as a call to that function, so
        // withholding the answer contradicted what is emitted and silenced the
        // check on a position that then reached Roslyn.
        //
        // It is NOT `VariantConstructionAnalyzer.VariantCallResolver`. That
        // resolver applies its shadowing set to BARE names only; its qualified
        // arm reads `ByQualified` off the last two segments with no shadowing
        // and no import-qualifier check, so it calls a spelling a construction
        // that the emitter lowers as a call
        // (`probes/839-an-import-qualifier-read-as-a-variant-owner`). It is an
        // emit-time suppression predicate, not the owner of what a spelling
        // names. `CallSpellingResolutionTests` measures where the two agree and
        // where they do not; `probes/763-a-function-and-a-variant-share-a-spelling`
        // pins which declaration the emitted code selects.

        foreach (var key in poisoned)
            slots.Remove(key);
        foreach (var key in declaredPoisoned)
            declaredSlots.Remove(key);
        // A spelling two visible functions claim is removed from the CAPABILITY
        // index rather than resolved by order, and either disagreement removes
        // it: threading is what a consumer does with this answer, and threading
        // one of two lists emits a call the host refuses. Declining costs a
        // missed diagnostic on a program that is already ambiguous
        // (TRULIC2003).
        //
        // The SLOT index keeps a key the capability axis poisons, and that
        // asymmetry is deliberate. A slot answers "what type does this position
        // declare", which two offers of one signature answer identically
        // whatever they declare beside it, and a decline there is a false
        // negative on a position the emitter has already committed to.
        foreach (var key in poisoned)
            capabilities.Remove(key);
        foreach (var key in poisonedCapabilities)
            capabilities.Remove(key);
        return (slots, declaredSlots, capabilities, spellings, hidden);
    }

    /// <summary>Whether two offers of one spelling declare the same slots. A
    /// declined slot matches only another declined slot: two functions one name
    /// claims are interchangeable at a position only where both state it.
    /// </summary>
    private static bool SameSignature(IReadOnlyList<ParamDecl?> a, IReadOnlyList<ParamDecl?> b)
    {
        if (a.Count != b.Count)
            return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i] is not { } left || b[i] is not { } right)
            {
                if (a[i] is not null || b[i] is not null)
                    return false;
                continue;
            }
            if (!SameDeclaredType(left.Type, right.Type))
                return false;
        }
        return true;
    }

    /// <summary>
    /// The spellings <see cref="CallEmits"/> answers true for: every function
    /// the module's own inferred-emits map names, and every imported function
    /// its declaring module's map names, under each spelling the import
    /// discipline admits (the same walk as <see cref="BuildCallReturnTypes"/>).
    /// </summary>
    private static HashSet<string> BuildEmittingCallSpellings(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName, IReadOnlyList<ModuleDecl> allModules)
    {
        var emitting = new HashSet<string>(StringComparer.Ordinal);

        // The lookup this method already holds, not a rebuilt one: `InferEmits`
        // constructs a first-wins module index when handed null, which is
        // project-wide work inside a per-module call — and this runs once per
        // module AND once per import below (ProjectWideWorkPlacementTests).
        // `byName` is that same index, built by the same rule over the same set.
        var ownEmits = IntentInferrer.InferEmits(module, allModules, byName);
        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            if (ownEmits.ContainsKey(fn.Name))
                emitting.Add(fn.Name);
        }

        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source)
                || ReferenceEquals(source, module))
            {
                continue;
            }
            var sourceEmits = IntentInferrer.InferEmits(source, allModules, byName);
            foreach (var fn in source.Declarations.OfType<FunctionDecl>())
            {
                if (!ImportBindings.Brings(import, fn))
                    continue;
                if (!sourceEmits.ContainsKey(fn.Name))
                    continue;
                emitting.Add(fn.Name);
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    emitting.Add(qualifier + "." + fn.Name);
            }
        }

        return emitting;
    }

    /// <summary>
    /// Indexes the declared RETURN type of every function this module can NAME,
    /// under every spelling it can write it: its own by bare name, a directly
    /// imported one by bare name and by each qualifier the import admits (its
    /// <c>as</c> alias, the module path's last segment, the full module path).
    /// Direct imports only — imports are not transitive, so a module cannot call
    /// what its dependency imports — and selective lists are honored, the same
    /// discipline as every other visibility index here.
    /// <para>
    /// Two rules keep this an evidence index rather than a guess, both matching
    /// the poison-on-conflict discipline of the field / variant indices:
    /// a spelling claimed by two visible functions with DIFFERENT declared
    /// return types is REMOVED (the bare name cannot say which was meant), and a
    /// generic return type keeps its full <see cref="TypeRef"/> structure. A
    /// <c>rejects</c>-bearing or <c>extern</c> function is not indexed because
    /// its call is Result-shaped at a handling <c>match</c> (see the poison
    /// note in <c>Offer</c>); an <c>emit</c>-bearing one IS indexed, because
    /// the call-site lowering reads its call as the declared type (#694). Nor
    /// is one indexed whose return type's SPELLING means a different
    /// declaration in this module than where the function was written — the
    /// index carries a bare name, so a name the two scopes bind differently
    /// cannot preserve the type's identity.
    /// </para>
    /// </summary>
    private static (Dictionary<string, TypeRef> Kept, Dictionary<string, TypeRef> Declared) BuildCallReturnTypes(
        ModuleDecl module, Dictionary<string, ModuleDecl> byName, IReadOnlyList<ModuleDecl> allModules)
    {
        var returns = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        var poisoned = new HashSet<string>(StringComparer.Ordinal);
        // A return type whose name drifts is left out of the kept index and
        // stays in the declared one (#1208).
        var drifted = new HashSet<string>(StringComparer.Ordinal);

        // Whether the return type's SPELLING means the same declaration in the
        // consuming module as in the module that declared the function. The
        // index stores a bare name and every consumer re-resolves it in ITS
        // scope, so a name the two scopes bind differently would answer about
        // a type the callee never returns: measured, a library returning the
        // BUILT-IN `Boolean` read as the consumer's retained, rejected
        // `union Boolean`, and a library's `Status` read as the consumer's wider
        // same-named `Status` — a false, non-overridable TRULIC2097 beneath
        // TRULIC2003 in the first face and on legal code in the second.
        // Asks the ownership owner
        // (`VariantDomains.TypeDeclaringModule`, which honours selective
        // imports and answers null for a built-in) rather than re-deriving
        // visibility here; the owner distinguishes built-ins from contested names.
        bool IdentityPreserved(TypeRef type, ModuleDecl declaringModule)
        {
            if (!ReferenceEquals(declaringModule, module))
            {
                if (!VariantDomains.SameTypeOwner(declaringModule, module, type.Name, byName))
                    return false;
            }
            return type.TypeArgs.All(argument => IdentityPreserved(argument, declaringModule));
        }

        void Offer(string key, FunctionDecl fn, ModuleDecl declaringModule)
        {
            // A spelling whose return type does not mean the same declaration
            // here as where it was written is left out of the kept index
            // rather than answering there.
            if (!IdentityPreserved(fn.ReturnType, declaringModule))
                drifted.Add(key);
            // A callee whose host value is Result-shaped — a `rejects` clause,
            // or ANY extern (a bare-return extern rejects ExternFault) — poisons
            // for the same reason with a sharper edge: its call denotes the unwrapped
            // success type under rejection propagation but Result<T, E> at a
            // handling `match` (the sanctioned form, where `Ok`/`Error` arms
            // exhaust it), and a position-free resolver that answers the
            // success type checks those arms against the wrong domain and
            // fires non-overridable TRULIC2097/2100 on total, legal matches.
            // A directly or TRANSITIVELY emitting callee is typed as its
            // declared T: the call-site lowering hoists the call and reads it
            // through `.Result` in every consumer position a body has (#694,
            // `ExpressionEmitter.EmitHoistPrelude`). A callee that also
            // rejects is a Result and poisons above.
            if (ExternContracts.ReturnsResult(fn))
            {
                poisoned.Add(key);
                return;
            }
            if (returns.TryGetValue(key, out var seen))
            {
                if (!SameDeclaredType(seen, fn.ReturnType))
                    poisoned.Add(key);
                return;
            }
            returns[key] = fn.ReturnType;
        }

        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
            Offer(fn.Name, fn, module);

        foreach (var import in module.Imports)
        {
            if (!byName.TryGetValue(import.ModulePath, out var source)
                || ReferenceEquals(source, module))
            {
                continue;
            }
            // A function the import does not bring in, one its list leaves
            // out or another module's private one, is not visible under ANY
            // spelling, so it must neither answer for a call nor poison a
            // spelling a visible function legitimately claims: hidden poison
            // would silently un-type the visible function's call.
            foreach (var fn in source.Declarations.OfType<FunctionDecl>())
            {
                if (!ImportBindings.Brings(import, fn))
                    continue;
                Offer(fn.Name, fn, source);
                // The qualified spellings come from the ONE owner, so this map
                // and the symbol table cannot answer differently about what
                // names an import.
                foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    Offer(qualifier + "." + fn.Name, fn, source);
            }
        }

        foreach (var key in poisoned)
            returns.Remove(key);
        var kept = new Dictionary<string, TypeRef>(returns, StringComparer.Ordinal);
        foreach (var key in drifted)
            kept.Remove(key);
        return (kept, returns);
    }

    /// <summary>Rendered declared type, type arguments included, so
    /// <c>List&lt;String&gt;</c> and <c>List&lt;Integer&gt;</c> are different
    /// declarations of a field.</summary>
    private static string RenderTypeRef(TypeRef type) =>
        type.TypeArgs.Count == 0
            ? type.Name
            : type.Name + "<" + string.Join(",", type.TypeArgs.Select(RenderTypeRef)) + ">";

    private static bool SameDeclaredType(TypeRef a, TypeRef b) =>
        string.Equals(RenderTypeRef(a), RenderTypeRef(b), StringComparison.Ordinal);

    /// <summary>
    /// The two call indexes with the slots and return types kept whose names
    /// mean another declaration in this module (#1208). Each entry is the
    /// <see cref="TypeRef"/> the callee wrote, so <see cref="BindType(TypeRef)"/>
    /// binds it in the declaring module. A consumer that reads the type by its
    /// bound identity, never by its name, reads these.
    /// </summary>
    private Dictionary<string, IReadOnlyList<ParamDecl?>> _declaredCallParameters =
        new Dictionary<string, IReadOnlyList<ParamDecl?>>(StringComparer.Ordinal);

    private Dictionary<string, TypeRef> _declaredCallReturnTypes =
        new Dictionary<string, TypeRef>(StringComparer.Ordinal);

    /// <summary>The parameters of the function a call target names, as
    /// declared, under the spelling and import discipline of
    /// <see cref="CallParameterSlots"/>. Declaration metadata remains available
    /// when caller typing declines a slot; see <see cref="Trulic.Compiler.CodeGen.DocRowDisclosure.ProtectedArguments"/>.</summary>
    internal IReadOnlyList<ParamDecl?>? DeclaredCallParameters(AstNode target) => target switch
    {
        IdentifierExpr id => _declaredCallParameters.TryGetValue(id.Name, out var bare) ? bare : null,
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 =>
            _declaredCallParameters.TryGetValue(string.Join(".", q.Parts), out var qualified) ? qualified : null,
        _ => null,
    };

    /// <summary>The declared parameters of a receiver call, under the same
    /// emitted bare-name and intrinsic discipline as
    /// <see cref="ReceiverCallParameterSlots"/>. Tags remain available when
    /// the caller cannot rebind a parameter's type.</summary>
    internal IReadOnlyList<ParamDecl?>? DeclaredReceiverCallParameters(MemberAccessExpr member) =>
        member is null || IntrinsicMemberCalls.IsReserved(member.MemberName)
            ? null
            : _declaredCallParameters.TryGetValue(member.MemberName, out var parameters) ? parameters : null;

    /// <summary>The bound return type of the function a call target names,
    /// where <see cref="CallReturnTypeRef"/> declines because a name in it
    /// means another declaration here: a shape, entity, union, enum, error or
    /// trait of the declaring module, bare or inside a <c>List</c> or an
    /// <c>Option</c> (#1208).</summary>
    internal BoundType? DeclaredCallReturnType(AstNode target)
    {
        var written = target switch
        {
            IdentifierExpr id => _declaredCallReturnTypes.TryGetValue(id.Name, out var bare) ? bare : null,
            QualifiedIdentifierExpr q when q.Parts.Count >= 2 =>
                _declaredCallReturnTypes.TryGetValue(string.Join(".", q.Parts), out var qualified) ? qualified : null,
            _ => null,
        };
        return written is not null ? BindType(written) : null;
    }

    /// <summary>
    /// The declared return type of the function a call target names, or
    /// <see langword="null"/> when the target is not a function spelling this
    /// module can resolve to exactly one declared return type — an unknown or
    /// ambiguity-poisoned name, a <c>rejects</c>-bearing or <c>extern</c>
    /// function (its call's value is
    /// position-dependent: the unwrapped success type under propagation,
    /// <c>Result&lt;T, E&gt;</c> at a handling <c>match</c>), a directly or
    /// transitively emitting function (its call is
    /// <c>DomainOutcome&lt;T&gt;</c>-shaped), a function whose return type name
    /// this module rebinds to a different declaration, a variant
    /// constructor (<c>Status.Draft(1)</c>), an intrinsic, or a computed
    /// callee. Declined, never guessed: a consumer that cannot type a call
    /// refuses honestly.
    /// A function's <c>pure</c> kind does not change this declared type.
    /// Effect consumers ask <c>ProofRefusalPredicate</c> separately.
    /// </summary>
    public TypeRef? CallReturnTypeRef(AstNode target) => target switch
    {
        IdentifierExpr id =>
            _callReturnTypes.TryGetValue(id.Name, out var bare) ? bare : null,
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 =>
            _callReturnTypes.TryGetValue(string.Join(".", q.Parts), out var qualified) ? qualified : null,
        _ => null,
    };

    /// <summary>
    /// The owned result of a user function written in UFCS form, or null when
    /// the member name, arity, receiver slot, receiver type, or declared return
    /// type does not resolve positively through this module's call indices.
    /// Reserved member names remain intrinsic spellings and never become user
    /// calls through this adapter.
    /// </summary>
    public BoundType? UfcsCallResultType(
        MemberAccessExpr target,
        int explicitArgumentCount,
        BoundType receiver,
        SourceLocation location)
    {
        if (IntrinsicMemberCalls.IsReserved(target.MemberName)
            || !_callParameterSlots.TryGetValue(target.MemberName, out var slots)
            || slots.Count != explicitArgumentCount + 1
            || slots[0] is not { } receiverSlot
            || BindType(receiverSlot.Type) is not { } declaredReceiver
            || !SameType(receiver, declaredReceiver)
            || !_callReturnTypes.TryGetValue(target.MemberName, out var result)
            || BindType(result) is not { } boundResult)
        {
            return null;
        }

        return Relocate(boundResult, location);
    }

    /// <summary>The non-generic projection of <see cref="CallReturnTypeRef"/>.
    /// Consumers that need type arguments use the full type.</summary>
    public string? CallReturnTypeName(AstNode target) =>
        CallReturnTypeRef(target) is { TypeArgs.Count: 0 } type ? type.Name : null;

    /// <summary>The alias hops between <paramref name="type"/> and the
    /// <c>String</c> it resolves to, or null when it resolves to no
    /// <c>String</c>.</summary>
    internal int? StringAliasHops(TypeRef type) =>
        BindType(type) is { } bound
        && ResolveBaseType(bound) is { Base.Identity: BoundTypeIdentity.BuiltIn { Name: "String" } } resolved
            ? resolved.AliasHops
            : null;

    /// <summary>The accessible declaration identity of a written type head.
    /// Recovery declarations never become documentation targets.</summary>
    internal BoundTypeIdentity.Declared? VisibleTypeIdentity(TypeRef type) =>
        VisibleTypeHead(type)?.Identity as BoundTypeIdentity.Declared;

    /// <summary>A declaration head for documentation, independent of unresolved arguments.</summary>
    internal BoundType? VisibleTypeHead(TypeRef type)
    {
        if (_typeParameters.ContainsKey(type)) return null;
        var head = type.TypeArgs.Count == 0 ? type : TypeRef.Simple(type.Name, type.Location);
        var resolved = head.Name.Contains('.') ? ImportQualifiedType(head) : BindType(head, ScopeOf(type));
        return resolved is { Identity: BoundTypeIdentity.Declared } bound
            && BoundTypeOrigins.IsVisible(bound) ? bound : null;
    }

    public BoundType? BindType(TypeRef type) =>
        _boundTypes.TryGetValue(type, out var bound)
            ? bound
            : BindType(type, ScopeOf(type));

    /// <summary>The declared type named by a brace construction. A qualified
    /// head resolves through the import binding for that exact spelling.</summary>
    public BoundType? ConstructType(TypeRef written)
    {
        var parts = written.Name.Split('.');
        if (parts.Length == 1)
            return BindType(written);
        if (LocalConstructVariant(parts) is not null)
            return null;
        return ImportQualifiedType(written);
    }

    private BoundType? ImportQualifiedType(TypeRef written)
    {
        var parts = written.Name.Split('.');
        var member = parts[^1];
        var prefix = string.Join(".", parts.Take(parts.Length - 1));
        _importBindings ??= ImportBindings.For(_module, _moduleLookup);
        if (_importBindings.Bind(prefix, member) is not { } declaringName
            || !_moduleLookup.TryGetValue(declaringName, out var declaring))
        {
            return null;
        }
        return BindType(new TypeRef(member, written.TypeArgs, written.Location), declaring, _module);
    }

    /// <summary>The field slots a brace construction names after resolving a
    /// local qualified variant before an import-qualified aggregate.</summary>
    public IReadOnlyList<FieldDecl>? ConstructFields(TypeRef written)
    {
        var parts = written.Name.Split('.');
        if (LocalConstructVariant(parts) is { } variant)
            return variant.Fields;
        if (ConstructType(written) is not { } bound)
            return null;
        var fields = DeclarationOf(bound)?.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            _ => null,
        };
        return fields?.Select(field => MemberTypeOf(bound, field.Name) is { } member
            ? field with { Type = member.Type }
            : field).ToList();
    }

    private UnionVariant? LocalConstructVariant(string[] parts)
    {
        if (parts.Length != 2)
            return null;
        return VariantDomains.BuildIndex([_module], _module)
            .DomainOf(parts[0])?
            .Variant(parts[1]);
    }

    private readonly ConcurrentDictionary<AstNode, BoundType> _foldSlots = new(RejectionSites.ReferenceComparer<AstNode>.Instance);

    /// <summary>
    /// Records the slot a <c>fold</c> accumulates at because the slot owner
    /// gives its seed that slot (<c>NumericNarrowingAnalyzer</c>), as the
    /// emitter lowers it (#1217). The slot owner runs before the analyzers
    /// that read <see cref="FoldSlotOf"/> (<c>SemanticAnalyzer</c>).
    /// </summary>
    internal void PublishFoldSlot(CallExpr fold, BoundType slot) => _foldSlots[fold] = slot;

    /// <summary>The accumulator type <see cref="PublishFoldSlot"/> recorded
    /// for <paramref name="fold"/>, or null where no slot targets its seed and
    /// the fold accumulates at its seed's own type.</summary>
    internal BoundType? FoldSlotOf(AstNode fold) => _foldSlots.TryGetValue(fold, out var slot) ? slot : null;

    private readonly ConcurrentDictionary<AstNode, byte> _foldStepItems = new(RejectionSites.ReferenceComparer<AstNode>.Instance);

    /// <summary>
    /// Records an item a fold's step adds to its accumulator where the slot
    /// owner judges it at the slot's element (<c>NumericNarrowingAnalyzer</c>),
    /// so the call owner does not judge it again (#1241).
    /// </summary>
    internal void PublishFoldStepItem(AstNode item) => _foldStepItems[item] = 0;

    /// <summary>Whether <see cref="PublishFoldStepItem"/> recorded
    /// <paramref name="item"/>.</summary>
    internal bool IsFoldStepItem(AstNode item) => _foldStepItems.ContainsKey(item);

    /// <summary>
    /// The type parameters of the generic union that <paramref name="union"/>
    /// names, with the union's own name and module; null for any other type
    /// (#1241, D2).
    /// </summary>
    internal (string Module, string Name, IReadOnlyList<string> Parameters)? GenericUnionOf(BoundType union) =>
        ResolveBaseType(union)?.Base is { } resolved
        && DeclarationOf(resolved) is { Declaration: UnionDecl { TypeParams.Count: > 0 } declaration, Module: var module }
            ? (module.Name, declaration.Name, declaration.TypeParams)
            : null;

    /// <summary>
    /// <paramref name="type"/>, read inside the generic declaration that
    /// <paramref name="instance"/> instantiates, with each of its type
    /// parameters replaced by the instance's type argument: a payload field
    /// <c>V: T</c> of <c>Box&lt;Integer&gt;</c> is an <c>Integer</c>. The type
    /// itself where the instance names no generic union or spells no type
    /// arguments (#1241, D2).
    /// </summary>
    internal BoundType Instantiated(BoundType type, BoundType instance)
    {
        if (GenericUnionOf(instance) is not { } generic
            || ResolveBaseType(instance)?.Base is not { } resolved
            || resolved.TypeArguments.Count != generic.Parameters.Count)
            return type;
        var (module, name, parameters) = generic;
        var substitutions = parameters
            .Select((parameter, index) => (parameter, argument: resolved.TypeArguments[index]))
            .ToDictionary(pair => pair.parameter, pair => pair.argument, StringComparer.Ordinal);
        return SubstituteTypeParameters(type, module, name, substitutions);
    }

    /// <summary>
    /// Binds each type parameter of the declaration <paramref name="module"/>.
    /// <paramref name="declaration"/> that <paramref name="pattern"/> mentions
    /// to the matching part of <paramref name="actual"/>: a payload field
    /// <c>Items: List&lt;T&gt;</c> given a <c>List&lt;Integer&gt;</c> binds
    /// <c>T</c> to <c>Integer</c>. The first binding instantiates the parameter.
    /// Each parameter keeps its distinct bindings in order, and a binding of a
    /// new type is given to <paramref name="repeated"/> with each earlier one
    /// until it returns true, so equal evidence is never compared (#1473). A
    /// binding of a type the parameter already has is given to
    /// <paramref name="again"/> with the parameter's bindings instead.
    /// </summary>
    internal static void BindTypeParameters(
        BoundType pattern, BoundType actual, string module, string declaration, Dictionary<string, List<BoundType>> bindings,
        Func<BoundType, BoundType, bool>? repeated = null, Action<IReadOnlyList<BoundType>, BoundType>? again = null)
    {
        if (pattern.Identity is BoundTypeIdentity.TypeParameter parameter
            && string.Equals(parameter.ModuleName, module, StringComparison.Ordinal)
            && string.Equals(parameter.DeclarationName, declaration, StringComparison.Ordinal))
        {
            if (!bindings.TryGetValue(parameter.Name, out var evidence))
                bindings[parameter.Name] = evidence = [];
            if (evidence.Any(earlier => SameType(earlier, actual)))
            {
                again?.Invoke(evidence, actual);
                return;
            }
            foreach (var earlier in evidence)
                if (repeated?.Invoke(earlier, actual) == true)
                    break;
            evidence.Add(actual);
            return;
        }
        if (pattern.TypeArguments.Count == 0
            || pattern.TypeArguments.Count != actual.TypeArguments.Count
            || pattern.Identity != actual.Identity)
            return;
        for (var i = 0; i < pattern.TypeArguments.Count; i++)
            BindTypeParameters(pattern.TypeArguments[i], actual.TypeArguments[i], module, declaration, bindings, repeated, again);
    }

    public BoundTypeDeclaration? DeclarationOf(BoundType type)
    {
        if (type.Identity is not BoundTypeIdentity.Declared declared
            || !_moduleLookup.TryGetValue(declared.ModuleName, out var module))
        {
            return null;
        }

        var declaration = module.Declarations.FirstOrDefault(candidate =>
            string.Equals(DeclaredTypeName(candidate), declared.Name, StringComparison.Ordinal));
        return declaration switch
        {
            TypeAliasDecl => new BoundTypeDeclaration(module, declaration, 0),
            ShapeDecl shape => new BoundTypeDeclaration(module, declaration, shape.TypeParams.Count),
            EntityDecl entity => new BoundTypeDeclaration(module, declaration, entity.TypeParams.Count),
            UnionDecl union => new BoundTypeDeclaration(module, declaration, union.TypeParams.Count),
            EnumDecl => new BoundTypeDeclaration(module, declaration, 0),
            TraitDecl => new BoundTypeDeclaration(module, declaration, 0),
            ErrorDecl => new BoundTypeDeclaration(module, declaration, 0),
            _ => null,
        };
    }

    /// <summary>The shapes and entities visible here that declare each of
    /// <paramref name="fields"/>, as this module spells them: what a
    /// <c>{ … }</c> no slot types could have meant (#1241, D14).</summary>
    internal List<string> ShapesDeclaring(IReadOnlyCollection<string> fields)
    {
        var found = new List<string>();
        void Add(ModuleDecl owner, string? qualifier, IReadOnlyList<string> listed)
        {
            foreach (var declaration in owner.Declarations)
            {
                var (name, declared) = declaration switch
                {
                    ShapeDecl shape => (shape.Name, shape.Fields),
                    EntityDecl entity => (entity.Name, entity.Fields),
                    _ => (null, null),
                };
                if (name is null || declared is null
                    || listed.Count > 0 && !listed.Contains(name)
                    || !fields.All(field => declared.Any(candidate => candidate.Name == field)))
                {
                    continue;
                }
                var spelled = qualifier is null ? name : $"{qualifier}.{name}";
                if (!found.Contains(spelled)) found.Add(spelled);
            }
        }
        Add(_module, null, []);
        foreach (var import in _module.Imports)
            if (_moduleLookup.TryGetValue(import.ModulePath, out var imported) && !ReferenceEquals(imported, _module))
                Add(imported, import.Alias, import.TypeList);
        return found;
    }

    public BoundTypeDeclaration? ResolvedDeclarationOf(BoundType type) =>
        ResolveBaseType(type) is { Base: var baseType }
            ? DeclarationOf(baseType)
            : null;

    /// <summary>The alias declarations on a type's bound path, in construction order.</summary>
    public IReadOnlyList<BoundTypeDeclaration> AliasDeclarationsOf(TypeRef type) =>
        BindType(type) is { } bound ? AliasDeclarationsOf(bound) : Array.Empty<BoundTypeDeclaration>();

    /// <summary>The alias declarations on a bound type's path, in construction order.</summary>
    public IReadOnlyList<BoundTypeDeclaration> AliasDeclarationsOf(BoundType type)
    {
        var resolved = ResolveBaseType(type);
        if (resolved is null) return Array.Empty<BoundTypeDeclaration>();

        var aliases = new List<BoundTypeDeclaration>();
        foreach (var hop in resolved.AliasPath)
        {
            if (DeclarationOf(hop) is { Declaration: TypeAliasDecl } declaration)
                aliases.Add(declaration);
        }
        return aliases;
    }

    /// <summary>
    /// The checks a value of <paramref name="type"/> carries: each alias's on
    /// its bound path (<see cref="ResolveBaseType"/>), each read in the module
    /// that declares it. Unlike <see cref="CollectInheritedChecks"/>, which
    /// reads a bare name in this module, a type another module writes (an
    /// imported record's <c>Amount: Signed</c>) carries its own module's
    /// alias's checks, not those of an alias of this module spelled alike
    /// (Codex P2 on #1286).
    /// </summary>
    public IReadOnlyList<CheckClause> AliasChecksOf(BoundType type)
    {
        if (ResolveBaseType(type) is not { } resolved)
            return Array.Empty<CheckClause>();
        var checks = new List<CheckClause>();
        foreach (var hop in resolved.AliasPath)
            if (DeclarationOf(hop)?.Declaration is TypeAliasDecl alias)
                checks.AddRange(alias.Checks);
        return checks;
    }

    /// <summary><see cref="AliasChecksOf(BoundType)"/> of a type as written,
    /// bound in the scope it is written in.</summary>
    public IReadOnlyList<CheckClause> AliasChecksOf(TypeRef type)
    {
        try
        {
            return BindType(type) is { } bound ? AliasChecksOf(bound) : Array.Empty<CheckClause>();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Array.Empty<CheckClause>();
        }
    }

    private Dictionary<AstNode, ModuleDecl>? _foreignCheckNodes;

    /// <summary>
    /// The module whose check holds <paramref name="node"/>, where that is a
    /// module other than this one: an alias's, a shape's or an entity's check,
    /// which the gate and the domain facts read here. A name such a check
    /// writes is that module's, so this module's lookup by name does not
    /// answer it (Codex P1 and P2 on #1286). Null for every other node.
    /// </summary>
    internal ModuleDecl? ForeignCheckOwner(AstNode node)
    {
        var map = Volatile.Read(ref _foreignCheckNodes);
        if (map is null)
        {
            var nodes = new Dictionary<AstNode, ModuleDecl>(NodeIdentity.Instance);
            void Collect(AstNode at, ModuleDecl owner)
            {
                if (nodes.ContainsKey(at))
                    return;
                nodes[at] = owner;
                foreach (var child in AstWalk.Children(at))
                    Collect(child, owner);
            }
            foreach (var module in BuiltOver.Concat(VisibleModules))
            {
                if (string.Equals(module.Name, _module.Name, StringComparison.Ordinal))
                    continue;
                foreach (var declaration in module.Declarations)
                {
                    var checks = declaration switch
                    {
                        TypeAliasDecl alias => alias.Checks,
                        ShapeDecl shape => shape.Checks,
                        EntityDecl entity => entity.Checks,
                        _ => [],
                    };
                    foreach (var check in checks)
                        Collect(check.Condition, module);
                }
            }
            map = Interlocked.CompareExchange(ref _foreignCheckNodes, nodes, null) ?? nodes;
        }
        return map.TryGetValue(node, out var found) ? found : null;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<ModuleDecl, ModuleAnalysis> _foreignAnalyses =
        new(NodeIdentity.Instance);

    /// <summary>
    /// The analysis whose typed table holds <paramref name="node"/>: this one,
    /// or, for a node of another module's check (<see cref="ForeignCheckOwner"/>),
    /// an analysis of that module over the same modules, built once. A reader
    /// that classifies a node through the typed table (a scalar pattern, what
    /// closes a match) asks it here, so an imported alias's check reads as
    /// its own module types it.
    /// </summary>
    internal ModuleAnalysis AnalysisOwning(AstNode node) =>
        ForeignCheckOwner(node) is { } owner
            ? InModule(owner)
            : this;

    internal ModuleAnalysis InModule(ModuleDecl module) =>
        ReferenceEquals(module, Module)
            ? this
            : _foreignAnalyses.GetOrAdd(module, owner => Build(owner, BuiltOver));

    /// <summary>Whether the call target <paramref name="target"/>, as
    /// <paramref name="scope"/> binds its spelling, names the alias
    /// <paramref name="alias"/>: an alias call this module resolves for a
    /// check of <paramref name="scope"/> is that check's only then.</summary>
    internal bool NamesAliasIn(AstNode target, BoundType alias, ModuleDecl scope)
    {
        var spelled = target switch
        {
            IdentifierExpr id => id.Name,
            QualifiedIdentifierExpr dotted => string.Join(".", dotted.Parts),
            _ => null,
        };
        return spelled is not null
            && BindType(TypeRef.Simple(spelled, target.Location), scope) is { } there
            && SameIdentity(there, alias);
    }

    /// <summary>Reference identity over nodes. netstandard2.0 has no
    /// <c>ReferenceEqualityComparer</c>.</summary>
    private sealed class NodeIdentity : IEqualityComparer<AstNode>
    {
        public static readonly NodeIdentity Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>Whether <paramref name="condition"/> reads a name other than
    /// one of <paramref name="names"/>, or calls anything. A condition that
    /// does not is read the same in every module.</summary>
    internal static bool ReadsBeyond(AstNode condition, IReadOnlyCollection<string> names)
    {
        var stack = new Stack<AstNode>();
        stack.Push(condition);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            switch (node)
            {
                case CallExpr:
                case QualifiedIdentifierExpr:
                    return true;
                case IdentifierExpr id when !names.Contains(id.Name, StringComparer.Ordinal):
                    return true;
            }
            foreach (var child in AstWalk.Children(node)) stack.Push(child);
        }
        return false;
    }

    public VariantDomain? VariantDomainOf(
        BoundType type, VariantDomains.InjectionScope injectionScope)
    {
        var resolved = ResolveBaseType(type)?.Base;
        if (resolved is null) return null;
        if (resolved.Identity is BoundTypeIdentity.BuiltIn builtIn)
        {
            if (string.Equals(builtIn.Name, "ExternFault", StringComparison.Ordinal))
                return VariantDomains.ExternFaultDomain(injectionScope);
            return VariantDomains.BuiltInUnionDomains.FirstOrDefault(domain =>
                       string.Equals(domain.Name, builtIn.Name, StringComparison.Ordinal))
                   ?? VariantDomains.BuiltInErrorDomains.FirstOrDefault(domain =>
                       string.Equals(domain.Name, builtIn.Name, StringComparison.Ordinal));
        }

        var declaration = DeclarationOf(resolved);
        return declaration is null
            ? null
            : VariantDomains.DomainOf(
                declaration.Module.Name, declaration.Declaration, injectionScope);
    }

    /// <summary>The error union of a handling form, read in the module that
    /// declares it (<see cref="RejectionSites.ErrorDomainOf"/>).</summary>
    internal VariantDomain? ErrorDomainOf(RejectionHandling handling) =>
        RejectionSites.ErrorDomainOf(handling, _moduleLookup);

    /// <summary>The owner and kind a re-rooted kind arm of
    /// <paramref name="handling"/> names, the owner read where it is declared
    /// (<see cref="RejectionSites.RerootedKind"/>).</summary>
    internal (VariantDomain Owner, string Kind)? RerootedKind(RejectionHandling handling, AstNode pattern) =>
        RejectionSites.RerootedKind(handling, pattern, _moduleLookup);

    internal VariantDomains.InjectionScope VariantInjectionScope()
    {
        if (Volatile.Read(ref _variantInjectionScope) is { } cached) return cached;
        var built = VariantDomains.InjectionScope.Build([.. _moduleLookup.Values]);
        return Interlocked.CompareExchange(ref _variantInjectionScope, built, null) ?? built;
    }

    private VariantDomains.InjectionScope? _variantInjectionScope;

    /// <summary>
    /// The type of a value a pattern narrows to the case
    /// <paramref name="caseName"/> of <paramref name="union"/> (#1241, D16):
    /// <c>Gone a</c> binds an <c>a</c> of this type, whose members are the
    /// case's payload. Null where the union is no declared union or error, or
    /// declares no such case; the binder then holds the union itself.
    /// </summary>
    internal BoundType? CaseTypeOf(BoundType union, string caseName, VariantDomains.InjectionScope scope)
    {
        if (ResolveBaseType(union)?.Base is not { Identity: BoundTypeIdentity.Declared declared } resolved
            || DeclarationOf(resolved)?.Declaration is not (UnionDecl or ErrorDecl)
            || VariantDomainOf(resolved, scope) is not { } domain
            || !domain.Declares(caseName))
            return null;
        // A type case holds a value of its type (#1241, D8): `Card c` over a
        // `Payment` binds a `Card`, read in the module that declares the
        // union, at the union's type arguments.
        if (domain.TypeCaseOf(caseName) is { } caseType)
            return DeclaringModuleOf(resolved) is { } owner && BindType(caseType, owner) is { } bound
                ? BoundTypeOrigins.Through(Instantiated(bound, resolved), resolved)
                : null;
        return Remember(BoundTypeOrigins.Derived(new BoundType(
            new TypeRef($"{resolved.Type.Name}.{caseName}", resolved.Type.TypeArgs, resolved.Type.Location),
            new BoundTypeIdentity.Case(declared.ModuleName, declared.Name, caseName),
            resolved.TypeArguments), resolved));
    }

    /// <summary>The union a case type (<see cref="CaseTypeOf"/>) is a case
    /// of, at the same type arguments; null for any other type.</summary>
    internal BoundType? UnionOfCase(BoundType type) =>
        type.Identity is BoundTypeIdentity.Case @case
            ? Remember(BoundTypeOrigins.Derived(new BoundType(
                new TypeRef(@case.UnionName, type.Type.TypeArgs, type.Type.Location),
                new BoundTypeIdentity.Declared(@case.ModuleName, @case.UnionName),
                type.TypeArguments), type))
            : null;

    /// <summary>
    /// Whether a value of <paramref name="type"/> reads
    /// <paramref name="memberName"/> as a member its own declaration gives it:
    /// a field of a shape or an entity, or of a case's payload. A declared
    /// member wins over a built-in member of the same spelling, so a shape
    /// that declares <c>Text</c> reads its field, not the rendering (#1249).
    /// </summary>
    public bool DeclaresMember(BoundType type, string memberName) =>
        (UnionOfCase(type) is not null || ResolveBaseType(type) is { } resolved && DeclarationOf(resolved.Base) is not null)
        && MemberTypeOf(type, memberName) is not null;

    public BoundType? MemberTypeOf(BoundType type, string memberName)
    {
        // A case narrowed by a pattern reads its payload (#1241, D16).
        if (UnionOfCase(type) is { } union)
        {
            var payload = VariantDomainOf(union, VariantInjectionScope())
                ?.PayloadOf(((BoundTypeIdentity.Case)type.Identity).CaseName)
                ?.FirstOrDefault(field => string.Equals(field.Name, memberName, StringComparison.Ordinal));
            return payload is not null
                   && DeclaringModuleOf(union) is { } owner
                   && BindType(payload.Type, owner) is { } payloadType
                ? BoundTypeOrigins.Through(Instantiated(payloadType, union), union)
                : null;
        }
        var resolved = ResolveBaseType(type);
        if (resolved is null) return null;
        if (MapEntry.FieldOf(resolved.Base, memberName) is { } entryField) return entryField;
        var declaration = DeclarationOf(resolved.Base);
        // A component of a time value (`d.Year`), from the table that owns
        // them (#1106). A declaration of the same name wins (#795).
        if (declaration is null
            && resolved.Base.Identity is BoundTypeIdentity.BuiltIn timeType
            && TemporalMembers.Of(timeType.Name, memberName) is { Arity: 0 } component)
            return BuiltInType(component.Result, resolved.Base.Type.Location);
        if (declaration is null) return null;
        var (fields, typeParameters) = declaration.Declaration switch
        {
            ShapeDecl shape => (shape.Fields, shape.TypeParams),
            EntityDecl entity => (entity.Fields, entity.TypeParams),
            TraitDecl trait => (trait.Fields, (IReadOnlyList<string>)Array.Empty<string>()),
            _ => (null, null),
        };
        var fieldType = fields?.FirstOrDefault(field =>
            string.Equals(field.Name, memberName, StringComparison.Ordinal))?.Type;
        if (fieldType is null || typeParameters is null) return null;
        var bound = BindType(fieldType, declaration.Module);
        if (bound is null) return null;
        if (typeParameters.Count == 0) return BoundTypeOrigins.Through(bound, resolved.Base);
        if (typeParameters.Count != resolved.Base.TypeArguments.Count) return null;
        var substitutions = typeParameters
            .Select((name, index) => (name, type: resolved.Base.TypeArguments[index]))
            .ToDictionary(pair => pair.name, pair => pair.type, StringComparer.Ordinal);
        return BoundTypeOrigins.Through(SubstituteTypeParameters(bound, declaration.Module.Name,
            declaration.Declaration switch
            {
                ShapeDecl shape => shape.Name,
                EntityDecl entity => entity.Name,
                _ => string.Empty,
            }, substitutions), resolved.Base);
    }

    public ModuleDecl? DeclaringModuleOf(BoundType type) => type.Identity switch
    {
        BoundTypeIdentity.Declared declared when _moduleLookup.TryGetValue(
            declared.ModuleName, out var module) => module,
        BoundTypeIdentity.TypeParameter parameter when _moduleLookup.TryGetValue(
            parameter.ModuleName, out var module) => module,
        _ => null,
    };

    public BoundType BuiltInType(string name, SourceLocation location) =>
        Remember(new BoundType(
            TypeRef.Simple(name, location),
            new BoundTypeIdentity.BuiltIn(name),
            Array.Empty<BoundType>()));

    public BoundType BuiltInType(
        string name, IReadOnlyList<BoundType> arguments, SourceLocation location) =>
        Remember(new BoundType(
            new TypeRef(name, arguments.Select(argument => argument.Type).ToList(), location),
            new BoundTypeIdentity.BuiltIn(name),
            arguments));

    public BoundType Relocate(BoundType type, SourceLocation location) =>
        Remember(type with
        {
            Type = new TypeRef(
                type.Type.Name,
                type.TypeArguments.Select(argument => argument.Type).ToList(),
                location),
        });

    public ResolvedBoundType? ResolveBaseType(BoundType type) =>
        WalkAliases(type) is { Base: { } baseType } walk
            ? new ResolvedBoundType(type, baseType, walk.Path)
            : null;

    /// <summary>Whether <paramref name="type"/> names a shape or an entity as
    /// itself (no alias): the record a construction or a bare <c>{ … }</c>
    /// builds from its fields. A variant's or an error's payload is not one.</summary>
    public bool IsRecord(BoundType? type) =>
        type is { Identity: BoundTypeIdentity.Declared }
        && ResolveBaseType(type) is { AliasHops: 0 } resolved
        && DeclarationOf(resolved.Base)?.Declaration is ShapeDecl or EntityDecl;

    /// <summary>
    /// The type a variant pattern's QUALIFIER names in this module: the owner
    /// segment of <c>Owner.Variant</c> or <c>Owner.Variants.Variant</c>, bound
    /// in the module its prefix binds (<c>L.Owner.Variant</c>) or, with no
    /// prefix, in this module's own scope. Null for an unqualified pattern
    /// and for a spelling that binds nothing here.
    /// </summary>
    public BoundType? BindPatternQualifier(AstNode pattern) =>
        Binding.ExpressionTypes.PatternUnionOwner(pattern, this) is not { } owner
            ? null
            : BindQualifier(Binding.ExpressionTypes.PatternOwnerPrefix(pattern, this), TypeRef.Simple(owner, pattern.Location));

    /// <summary>The type an owner segment names, bound in the module its
    /// prefix binds or, with no prefix, here. Null when it binds nothing.</summary>
    private BoundType? BindQualifier(string? prefix, TypeRef owner)
    {
        var scope = _module;
        if (prefix is not null)
        {
            _importBindings ??= ImportBindings.For(_module, _moduleLookup);
            if (_importBindings.Bind(prefix, owner.Name) is not { } declaring
                || !_moduleLookup.TryGetValue(declaring, out scope))
            {
                return null;
            }
        }
        return BindType(owner, scope, _module);
    }

    /// <summary>
    /// Whether a dotted case spelling whose owner segment is written
    /// <c>Variants</c> names a case as written: that segment, bound as
    /// <see cref="BindPatternQualifier"/> binds an owner, is a type that
    /// declares the last segment (<c>L.Variants.Full</c> over a library's
    /// <c>type Variants: Status</c>). Then <c>Variants</c> is the type's own
    /// name, not the host's holder of a union's cases.
    /// </summary>
    public bool NamesCaseAsWritten(IReadOnlyList<string> parts) =>
        parts.Count >= 2
        && string.Equals(parts[^2], "Variants", StringComparison.Ordinal)
        && BindQualifier(parts.Count > 2 ? string.Join(".", parts.Take(parts.Count - 2)) : null, TypeRef.Simple(parts[^2]))
            is { } owner
        && VariantDomainOf(owner, VariantInjectionScope())?.Declares(parts[^1]) == true;

    /// <summary>
    /// Whether the owner segment of a dotted case spelling is followed by the
    /// <c>Variants</c> holder of its union: the segment before the case is
    /// written <c>Variants</c>, and the path names no case as written
    /// (<see cref="NamesCaseAsWritten"/>). Where only the written
    /// <c>Variants</c> binds a type with cases and nothing before it binds a
    /// type, the path is read as written too, the case unknown
    /// (<c>L.Variants.Nope</c> over a library's <c>type Variants: Fault</c>).
    /// The owner before it is no enum that declares the case: an enum holds no
    /// <c>Variants</c> (§3.5.2).
    /// </summary>
    public bool ReadsTheHolder(IReadOnlyList<string> parts) =>
        parts.Count >= 2
        && string.Equals(parts[^2], "Variants", StringComparison.Ordinal)
        && !NamesCaseAsWritten(parts)
        && !(BindQualifier(parts.Count > 2 ? string.Join(".", parts.Take(parts.Count - 2)) : null, TypeRef.Simple(parts[^2]))
                 is { } written
             && VariantDomainOf(written, VariantInjectionScope()) is not null
             && (parts.Count < 3
                 || BindQualifier(parts.Count > 3 ? string.Join(".", parts.Take(parts.Count - 3)) : null, TypeRef.Simple(parts[^3]))
                     is null))
        && (parts.Count < 3
            || HolderOwner(parts, parts.Count - 2, subject: null) is not { IsEnum: true } owner
            || !owner.Declares(parts[^1]));

    /// <summary>
    /// The remedy where a case's module prefix is spelled like the union its
    /// position takes (<c>L.Variants.Full</c> over a local <c>union L</c>,
    /// under <c>import Gq.Lib as L</c>): the prefix names the module, so the
    /// path reads that module's type. Null where the prefix is no module
    /// qualifier, or is spelled otherwise.
    /// </summary>
    internal string? ModuleAliasRemedy(AstNode spelled, string unionName, string variant)
    {
        if (Binding.ExpressionTypes.PatternOwnerPrefix(spelled, this) is not { } prefix
            || !string.Equals(prefix, unionName, StringComparison.Ordinal)
            || Binding.ExpressionTypes.PatternUnionOwner(spelled, this) is not { } owner)
            return null;
        _importBindings ??= ImportBindings.For(_module, _moduleLookup);
        return _importBindings.ModuleOf(prefix) is { } module
            ? $"'{prefix}.{owner}' names '{module}.{owner}' through the module alias '{prefix}'; "
              + $"write '{unionName}.{variant}' or '{variant}'"
            : null;
    }

    /// <summary>
    /// Where a dotted spelling reads an enum member through a <c>Variants</c>
    /// holder: the first <c>Owner.Variants.Member</c> in it whose owner is an
    /// enum declaring the member (<c>Color.Variants.Red</c>, also followed by
    /// a member such as <c>.Text</c>, under a module prefix, or through an
    /// alias of the enum). An enum holds no <c>Variants</c> (§3.5.2). Where
    /// the owner binds nothing here and has no prefix, the enum is the
    /// <paramref name="subject"/> a pattern matches, when its name agrees, as
    /// <see cref="PatternQualifierNames"/> reads such an owner. Null where the
    /// spelling names a case as written (<see cref="NamesCaseAsWritten"/>) or
    /// the enum lacks the member, which the case rules judge.
    /// </summary>
    internal EnumHolder? EnumReadThroughAHolder(IReadOnlyList<string> parts, BoundType? subject = null)
    {
        for (var index = 1; index + 1 < parts.Count; index++)
        {
            if (!string.Equals(parts[index], "Variants", StringComparison.Ordinal)
                || NamesCaseAsWritten([.. parts.Take(index + 2)]))
                continue;
            if (HolderOwner(parts, index, subject) is { IsEnum: true } domain && domain.Declares(parts[index + 1]))
                return new EnumHolder(domain, index, domain.Declares("Variants"));
        }
        return null;
    }

    /// <summary>Whether the first <paramref name="index"/> + 1 segments of
    /// a dotted spelling name a declared example, which reads before a
    /// rejection of the same name.</summary>
    internal bool NamesAnExample(IReadOnlyList<string> parts, int index) =>
        ExampleRootReadings([.. parts.Take(index + 1)], unselected: true).Count > 0;

    /// <summary>
    /// Whether <paramref name="type"/>, or an alias along its chain, is an
    /// alias or a record whose checks declare the rejection
    /// <paramref name="name"/> (<c>Code.Low</c> beside
    /// <c>type Code: Integer  check value &gt; 0 rejects Low</c>), read in the
    /// module that declares it. An example of the same name reads first
    /// (<see cref="NamesAnExample"/>).
    /// </summary>
    internal bool DeclaresInlineRejection(BoundType type, string name) => InlineRejectionOwner(type, name) is not null;

    /// <summary>The alias or record along <paramref name="type"/>'s chain
    /// whose checks declare the rejection <paramref name="name"/>, which the
    /// host holds it on (<c>Account</c> for <c>Acct.Negative</c> over
    /// <c>type Acct: Account</c>); null where none does.</summary>
    internal BoundTypeIdentity.Declared? InlineRejectionOwner(BoundType type, string name) =>
        (ResolveBaseType(type) is { } resolved ? resolved.AliasPath.Append(resolved.Base) : [type])
        .Select(step => step.Identity)
        .OfType<BoundTypeIdentity.Declared>()
        .FirstOrDefault(declared => declared.ModuleName is { } module
                                    && DomainsOfModule(module)?.AliasRejectionsOf(declared.Name) is { } rejections
                                    && string.Equals(rejections.DeclaringModule, module, StringComparison.Ordinal)
                                    && rejections.Declares(name));

    /// <summary>The members a value of the inline rejection
    /// <paramref name="rejection"/> of <paramref name="owner"/> carries: its
    /// <c>Message</c>, a <c>String</c>, where the first check that names it
    /// states one, as the host's record holds it. Every value carries the
    /// intrinsics as well.</summary>
    private BoundType? InlineRejectionMemberTypeOf(BoundType owner, string rejection, string member)
    {
        if (!string.Equals(member, "Message", StringComparison.Ordinal)
            || InlineRejectionOwner(owner, rejection) is not { ModuleName: { } module } declaring
            || !_moduleLookup.TryGetValue(module, out var declaringModule))
            return null;
        var checks = declaringModule.Declarations.FirstOrDefault(d => d switch
        {
            TypeAliasDecl alias => alias.Name == declaring.Name,
            ShapeDecl shape => shape.Name == declaring.Name,
            EntityDecl entity => entity.Name == declaring.Name,
            _ => false,
        }) switch
        {
            TypeAliasDecl alias => alias.Checks,
            ShapeDecl shape => shape.Checks,
            EntityDecl entity => entity.Checks,
            _ => [],
        };
        return checks.FirstOrDefault(check => RejectionForms.Resolve(check.RejectsExpr) is { Owner: null } form
                                              && string.Equals(form.Variant, rejection, StringComparison.Ordinal)) is { } named
               && AliasRejectionKinds.MessageOf(named) is not null
            ? BuiltInType("String", new SourceLocation(0, 0))
            : null;
    }

    /// <summary>
    /// Where a dotted spelling reads a member off a case its owner declares
    /// (<c>Color.Red.Text</c>, <c>L.Status.Empty.Nope</c>): the index of the
    /// case segment, and the index of the first member the value read so far
    /// does not declare (<c>Nope</c>), or null where each member types. The
    /// owner is bound as <see cref="BindPatternQualifier"/> binds one, the
    /// longest owner prefix first, so a module qualifier spelled like a local
    /// union reads the module's type ("Qualified names"). The case's value is
    /// its owner's base, so an alias's case carries the base's members and
    /// no <c>Value</c>. An intrinsic such as <c>Text</c> types as a value reads
    /// it, and one that does not type there (<c>Color.Red.Length</c>) is the
    /// untyped index, after which no member is judged. Null where the
    /// spelling names a case itself or reads no case. An alias's or a
    /// record's inline rejection (<c>Code.Low</c>) is read as a case here.
    /// </summary>
    internal CaseMemberRead? CaseMemberReadOf(IReadOnlyList<string> parts)
    {
        for (var index = parts.Count - 1; index >= 1; index--)
        {
            var prefix = index > 1 ? string.Join(".", parts.Take(index - 1)) : null;
            if (BindQualifier(prefix, TypeRef.Simple(parts[index - 1])) is not { } owner
                || VariantDomainOf(owner, VariantInjectionScope())?.Declares(parts[index]) != true
                && !(DeclaresInlineRejection(owner, parts[index]) && !NamesAnExample(parts, index)))
                continue;
            return index + 1 == parts.Count
                ? null
                : CaseMembersOf(parts, index, owner, rejection: VariantDomainOf(owner, VariantInjectionScope())?.Declares(parts[index]) != true);
        }
        return null;
    }

    /// <summary>
    /// The members after the case at <paramref name="caseIndex"/>, whose
    /// owner is <paramref name="owner"/>, read over the case's value as
    /// <see cref="CaseMemberReadOf"/> reads them: from a case the caller has
    /// already bound, such as the one the binder reads in a value's path.
    /// With <paramref name="rejection"/>, the segment is an inline rejection,
    /// whose value carries a <c>Message</c> and no member of its owner.
    /// </summary>
    internal CaseMemberRead CaseMembersOf(IReadOnlyList<string> parts, int caseIndex, BoundType owner, bool rejection = false)
    {
        BoundType? read = ResolveBaseType(owner)?.Base ?? owner;
        for (var member = caseIndex + 1; member < parts.Count; member++)
        {
            var intrinsic = IntrinsicMemberCalls.IsReserved(parts[member]);
            // An inline rejection's value is its own record, not its owner's.
            var receiver = read;
            read = (rejection && member == caseIndex + 1
                    ? InlineRejectionMemberTypeOf(owner, parts[caseIndex], parts[member])
                    : MemberTypeOf(receiver, parts[member]))
                ?? (intrinsic && !(rejection && member == caseIndex + 1) ? IntrinsicOn(receiver, parts[member]) : null)
                ?? (intrinsic && rejection && member == caseIndex + 1
                    ? Binding.ExpressionTypes.Read(
                        new QualifiedIdentifierExpr([.. parts.Take(member + 1)], new SourceLocation(0, 0)),
                        new Dictionary<string, string>(), new Dictionary<string, TypeRef>(), null, this)
                    : null);
            if (read is null)
                return intrinsic ? new CaseMemberRead(null, member) : new CaseMemberRead(member, null);
        }
        return new CaseMemberRead(null, null);
    }

    /// <summary>
    /// Where a dotted spelling reads an alias's or a record's inline rejection
    /// through a <c>Variants</c> holder (<c>Code.Variants.Low</c>): the index
    /// of the holder, and the owner and its kind word, which a value refuses.
    /// Null where no such holder stands.
    /// </summary>
    internal (int Holder, string Owner, string Kind)? RejectionReadThroughAHolder(IReadOnlyList<string> parts)
    {
        for (var index = 1; index + 1 < parts.Count; index++)
        {
            if (!string.Equals(parts[index], "Variants", StringComparison.Ordinal)
                || NamesCaseAsWritten([.. parts.Take(index + 2)]))
                continue;
            var prefix = index > 1 ? string.Join(".", parts.Take(index - 1)) : null;
            if (BindQualifier(prefix, TypeRef.Simple(parts[index - 1])) is not { } owner
                || VariantDomainOf(owner, VariantInjectionScope())?.Declares(parts[index + 1]) == true
                || InlineRejectionOwner(owner, parts[index + 1]) is null
                || owner.Identity is not BoundTypeIdentity.Declared declared)
                continue;
            var kind = DeclarationOf(owner)?.Declaration switch
            {
                ShapeDecl => "shape",
                EntityDecl => "entity",
                _ => "alias",
            };
            return (index, $"{declared.ModuleName}.{declared.Name}", kind);
        }
        return null;
    }

    /// <summary>The type of the intrinsic <paramref name="member"/> read off a
    /// value of <paramref name="receiver"/>, as the binder reads a member off a
    /// path's value; null where it does not type there.</summary>
    private BoundType? IntrinsicOn(BoundType receiver, string member)
    {
        const string name = "__receiver";
        return Binding.ExpressionTypes.Read(
            new MemberAccessExpr(new IdentifierExpr(name, new SourceLocation(0, 0)), member, new SourceLocation(0, 0)),
            new Dictionary<string, string>(), new Dictionary<string, TypeRef>(),
            new Dictionary<string, BoundType> { [name] = receiver }, this, new HashSet<string>(StringComparer.Ordinal) { name });
    }

    /// <summary>The domain of the owner segment before the holder at
    /// <paramref name="holder"/>, bound as <see cref="BindPatternQualifier"/>
    /// binds an owner; an owner with no prefix that binds nothing here is the
    /// <paramref name="subject"/>'s when the names agree.</summary>
    private VariantDomain? HolderOwner(IReadOnlyList<string> parts, int holder, BoundType? subject)
    {
        var owner = parts[holder - 1];
        var prefix = holder > 1 ? string.Join(".", parts.Take(holder - 1)) : null;
        if (BindQualifier(prefix, TypeRef.Simple(owner)) is { } bound)
            return VariantDomainOf(bound, VariantInjectionScope());
        return prefix is null && subject is not null
               && VariantDomainOf(subject, VariantInjectionScope()) is { } domain
               && (string.Equals(domain.Name, owner, StringComparison.Ordinal)
                   || string.Equals(subject.Type.Name, owner, StringComparison.Ordinal))
            ? domain
            : null;
    }

    /// <summary>
    /// Whether a qualified variant pattern names the union declared as
    /// <paramref name="unionName"/> in <paramref name="declaringModule"/>.
    /// Identity is the declaration, module and name, reached through any alias
    /// the qualifier spells, so a same-named union of another module does not
    /// qualify. A null <paramref name="declaringModule"/> compares the name
    /// only, as <see cref="VariantDomain.SameAs"/> does.
    /// <para>
    /// An owner segment with no module prefix that binds NOTHING here — the
    /// union reached through an imported alias, field or call whose own name
    /// the module does not import — cannot name a competing declaration, so it
    /// names the union at that position when the names agree.
    /// </para>
    /// </summary>
    public bool PatternQualifierNames(AstNode pattern, string unionName, string? declaringModule)
    {
        if (BindPatternQualifier(pattern) is not { } qualifier)
        {
            return Binding.ExpressionTypes.PatternOwnerPrefix(pattern, this) is null
                   && string.Equals(
                       Binding.ExpressionTypes.PatternUnionOwner(pattern, this), unionName, StringComparison.Ordinal);
        }
        // An alias names its own rejections (#751): `WireId.OutOfRange` is
        // qualified by the alias itself, not by the type it wraps.
        if (qualifier.Identity is BoundTypeIdentity.Declared own
            && string.Equals(own.Name, unionName, StringComparison.Ordinal)
            && (declaringModule is null || string.Equals(own.ModuleName, declaringModule, StringComparison.Ordinal))
            && DeclarationOf(qualifier) is { Declaration: TypeAliasDecl })
            return true;
        if (ResolveBaseType(qualifier)?.Base.Identity is not { } identity)
            return false;
        var (module, name) = identity switch
        {
            BoundTypeIdentity.Declared declared => (declared.ModuleName, declared.Name),
            BoundTypeIdentity.BuiltIn builtIn => (VariantDomains.BuiltInModule, builtIn.Name),
            _ => (null, null),
        };
        return name is not null
               && string.Equals(name, unionName, StringComparison.Ordinal)
               && (declaringModule is null
                   || string.Equals(module, declaringModule, StringComparison.Ordinal));
    }

    /// <summary>
    /// Whether a kind pattern over the handling form names the callee's error
    /// union, declared as <paramref name="unionName"/> in
    /// <paramref name="declaringModule"/>: every spelling
    /// <see cref="PatternQualifierNames"/> accepts, and also a module prefix
    /// of an import of <paramref name="declaringModule"/> whose type list does
    /// not name the union (<c>L.MathError.Bad</c> under
    /// <c>import Hf.Lib as L { Risky }</c>). The callee's error domain is
    /// what the arm answers to, so the prefix only has to reach the module
    /// that declares it.
    /// </summary>
    public bool HandlingQualifierNames(AstNode pattern, string unionName, string? declaringModule)
    {
        if (PatternQualifierNames(pattern, unionName, declaringModule))
            return true;
        if (declaringModule is null
            || Binding.ExpressionTypes.PatternOwnerPrefix(pattern, this) is not { } prefix
            || !string.Equals(
                Binding.ExpressionTypes.PatternUnionOwner(pattern, this), unionName, StringComparison.Ordinal))
            return false;
        if (string.Equals(prefix, _module.Name, StringComparison.Ordinal))
            return string.Equals(declaringModule, _module.Name, StringComparison.Ordinal);
        string? reached = null;
        foreach (var import in _module.Imports)
        {
            if (!ImportBindings.QualifiersOf(import).Contains(prefix, StringComparer.Ordinal))
                continue;
            // Two imports that share a prefix and reach different modules
            // leave it undetermined.
            if (reached is not null && !string.Equals(reached, import.ModulePath, StringComparison.Ordinal))
                return false;
            reached = import.ModulePath;
        }
        return string.Equals(reached, declaringModule, StringComparison.Ordinal);
    }

    /// <summary>
    /// The alias cycle through <paramref name="alias"/>, a declaration of the
    /// module this analysis is built for: its hops from <paramref name="alias"/>
    /// back to <paramref name="alias"/>, or null when its chain ends. An alias
    /// that only leads INTO a cycle is not on it and yields null, and so does a
    /// duplicate declaration, which its name does not bind to.
    /// </summary>
    public IReadOnlyList<BoundType>? AliasCycleThrough(TypeAliasDecl alias)
    {
        if (!AliasesByName.TryGetValue(alias.Name, out var bound) || !ReferenceEquals(bound, alias))
            return null;
        var head = BindType(TypeRef.Simple(alias.Name, alias.Location), _module);
        if (head is null) return null;
        var walk = WalkAliases(head);
        return walk.Cycle && walk.Path[walk.Path.Count - 1].Identity == head.Identity
            ? walk.Path
            : null;
    }

    /// <summary>
    /// The one bound alias walk. It follows each alias to its declared base
    /// until it reaches a type that is not an alias (<c>Base</c>), a type it
    /// cannot bind (neither), or a hop it has already visited (<c>Cycle</c>,
    /// with the repeat as the last hop of <c>Path</c>).
    /// </summary>
    private (List<BoundType> Path, BoundType? Base, bool Cycle) WalkAliases(BoundType type)
    {
        var path = new List<BoundType> { type };
        var seen = new HashSet<(string Module, string Name)>();
        var current = type;
        while (true)
        {
            if (current.Identity is BoundTypeIdentity.BuiltIn or BoundTypeIdentity.Case)
                return (path, current, false);
            if (current.Identity is not BoundTypeIdentity.Declared declared
                || !_moduleLookup.TryGetValue(declared.ModuleName, out var owner))
            {
                return (path, null, false);
            }
            if (!seen.Add((declared.ModuleName, declared.Name))) return (path, null, true);
            var alias = owner.Declarations.OfType<TypeAliasDecl>()
                .FirstOrDefault(candidate => string.Equals(
                    candidate.Name, declared.Name, StringComparison.Ordinal));
            if (alias is null)
                return (path, current, false);
            var next = BindType(alias.BaseType, owner);
            if (next is null) return (path, null, false);
            current = BoundTypeOrigins.Through(next, current);
            path.Add(current);
        }
    }

    /// <summary>Whether a value of <paramref name="value"/> fills a slot of
    /// <paramref name="slot"/>: the conversion lattice has a step between
    /// them (<see cref="ConversionLattice.Between"/>).</summary>
    public bool ValueFitsSlot(BoundType value, BoundType slot) =>
        ConversionLattice.Between(value, slot, this) is not null;

    public static bool SameType(BoundType left, BoundType right) => SameIdentity(left, right);

    public bool HasDeclaredEquality(BoundType type)
    {
        var current = type;
        var seen = new HashSet<(string Module, string Name)>();
        while (true)
        {
            if (current.Identity is BoundTypeIdentity.BuiltIn) return true;
            if (current.Identity is not BoundTypeIdentity.Declared declared
                || !_moduleLookup.TryGetValue(declared.ModuleName, out var owner)
                || !seen.Add((declared.ModuleName, declared.Name)))
            {
                return false;
            }
            var declaration = owner.Declarations.FirstOrDefault(candidate =>
                string.Equals(DeclaredTypeName(candidate), declared.Name, StringComparison.Ordinal));
            if (declaration is TypeAliasDecl alias)
            {
                var next = BindType(alias.BaseType, owner);
                if (next is null) return false;
                current = next;
                continue;
            }
            return declaration is not TraitDecl;
        }
    }

    /// <summary>
    /// The §3.7.5 declared-equality model of a visible shape or entity: which
    /// declared fields decide equality for a value of that type. Returns
    /// <see langword="null"/> when no visible aggregate owns the name, or the
    /// name is ambiguity-poisoned (<see cref="IsAmbiguousAggregate"/>), so the
    /// caller refuses instead of expanding the wrong structure.
    /// </summary>
    public AggregateEquality? AggregateEqualityFor(string typeName) =>
        _equalityModels.TryGetValue(typeName, out var model) ? model : null;

    /// <summary>Whether two visible declarations claim <paramref name="typeName"/>
    /// with differing equality models, leaving the name unable to pin one
    /// declared equality.</summary>
    public bool IsAmbiguousAggregate(string typeName) => _ambiguousAggregates.Contains(typeName);

    /// <summary>
    /// Whether this module's scope rebinds the BUILT-IN type name
    /// <paramref name="typeName"/> to a declaration — legal, and it makes the
    /// bare name mean the declaration wherever a consumer re-resolves it. A
    /// resolver that SYNTHESISES a built-in name (a comparison's
    /// <c>Boolean</c>, a literal's <c>Integer</c>, arithmetic's widened base)
    /// has no declaration to pin it and must decline when this answers true,
    /// or the value is judged against the wrong type — measured, a false
    /// non-overridable TRULIC2097 (and TRULIC2077) on legal code.
    /// </summary>
    public bool RebindsBuiltInName(string typeName) => _reboundBuiltInNames.Contains(typeName);

    /// <summary>
    /// Whether a DECLARATION of any kind claims the built-in name
    /// <paramref name="name"/> in this scope. Any kind means a function or an
    /// extern. It also means a type alias, a shape, an entity, a union, an
    /// error, a trait or a tag.
    /// <para>
    /// The question is CLAIMED or not. It never says which declaration, so it
    /// answers where <see cref="CallReturnTypeName"/> declines. That method
    /// declines for a <c>rejects</c>-bearing or <c>extern</c> function, a
    /// generic return, and an ambiguity-poisoned name. Each of
    /// those declines is a declaration that EXISTS. So a consumer reading the
    /// bare name as the BUILT-IN must decline too
    /// (<see cref="ScalarLiteralConstructors"/>).
    /// </para>
    /// </summary>
    public bool DeclarationClaimsBuiltInName(string name) =>
        _declarationClaimedBuiltInNames.Contains(name);

    /// <summary>
    /// Whether a declaration of <paramref name="typeName"/> exists ANYWHERE in
    /// the parsed module set that is not a shape or entity — a union, error,
    /// trait, or type alias. Such a name has a declared equality that is not a
    /// field expansion, so an equality site must refuse it rather than fall
    /// back to a built-in scalar reading of the name.
    /// </summary>
    public bool IsDeclaredNonAggregate(string typeName) => _declaredNonAggregates.Contains(typeName);

    /// <summary>
    /// Whether a shape or entity named <paramref name="typeName"/> is declared
    /// anywhere in the parsed module set — including modules this one cannot
    /// see. Paired with a null <see cref="AggregateEqualityFor"/> it means the
    /// declaration exists but is HIDDEN here (a non-imported module, or a
    /// selective <c>import B { … }</c> that did not select it), so its declared
    /// equality cannot be read and the site must refuse.
    /// </summary>
    public bool IsDeclaredAggregateSomewhere(string typeName) => _declaredAggregates.Contains(typeName);

    /// <summary>
    /// The declared base-type name of a member projection — e.g. the field
    /// <c>Rate: Decimal</c> on shape <c>Order</c> resolves
    /// <c>("Order", "Rate")</c> to <c>"Decimal"</c>, and an alias-typed field
    /// resolves through its alias chain (across modules) to the underlying
    /// primitive. Like <see cref="MemberDeclaredTypeName"/>, the <c>(type,
    /// member)</c> key resolves shape/entity fields and (when unshadowed by a
    /// colliding aggregate) union variant payload fields. Returns
    /// <see langword="null"/> when neither a shape/entity nor a visible variant
    /// owns the key, or the member isn't a declared field (e.g. a built-in
    /// projection like <c>String.Length</c>), so the caller can fall back to
    /// its heuristic. An uninstantiated type parameter keeps its name, so
    /// consumers decline its unsupported type instead of guessing a primitive.
    /// </summary>
    public string? MemberBaseTypeName(string typeName, string memberName)
    {
        string? FieldBaseName(TypeRef field) => IsTypeParameter(field)
            ? field.Name : TypeNameHere(field, throughAliases: true);

        var key = FieldOwnerKey(typeName);
        if (key is null) return null;
        if (FieldTypesByIdentity().TryGetValue((key, memberName), out var byIdentity))
            return FieldBaseName(byIdentity);
        if (!_fieldTypes.TryGetValue((typeName, memberName), out var fieldType))
            return null;
        var bound = BindType(fieldType);
        if (HasContestedFieldType(fieldType, bound))
            return null;
        if (bound is not null)
            return FieldBaseName(fieldType);
        if (VariantDomains.ResolveTypeOwnership(ScopeOf(fieldType), fieldType.Name, _moduleLookup).IsContested)
            return null;
        var current = fieldType.Name;
        for (int i = 0; i < 32 && _fieldAliasBase.TryGetValue(current, out var next); i++)
            current = next;
        return current;
    }

    /// <summary>
    /// The field index keyed by the type a receiver resolves to (Codex round
    /// 3 on #1286): each shape's and entity's fields under its module-qualified
    /// name, <c>Rv.Lib.Person</c>, whichever module proves. A member read off
    /// a value whose type this module's names do not bind to it
    /// (<see cref="TypeNameHere"/>) is read here, so <c>h.Owner.Age</c> over
    /// an imported <c>Holder</c>'s <c>Owner: Person</c> is that module's
    /// <c>Person</c>'s field, never the field of this module's <c>Person</c>.
    /// </summary>
    private Dictionary<(string Type, string Field), TypeRef> FieldTypesByIdentity()
    {
        if (Volatile.Read(ref _fieldTypesByIdentity) is { } built)
            return built;
        var index = new Dictionary<(string Type, string Field), TypeRef>();
        foreach (var module in VisibleModules.Concat(BuiltOver))
        {
            foreach (var declaration in module.Declarations)
            {
                var (name, fields) = declaration switch
                {
                    ShapeDecl shape => (shape.Name, shape.Fields),
                    EntityDecl entity => (entity.Name, entity.Fields),
                    _ => ((string?)null, (IReadOnlyList<FieldDecl>?)null),
                };
                if (name is null || fields is null)
                    continue;
                foreach (var member in fields)
                    if (!index.ContainsKey((QualifiedTypeName(module.Name, name), member.Name)))
                        index[(QualifiedTypeName(module.Name, name), member.Name)] = member.Type;
            }
        }
        return Interlocked.CompareExchange(ref _fieldTypesByIdentity, index, null) ?? index;
    }

    private string? FieldOwnerKey(string name)
    {
        if (VariantDomains.ResolveTypeOwnership(_module, name, _moduleLookup).IsContested) return name;
        if (BindTypeName(name)?.Identity is BoundTypeIdentity.Declared declared)
            return QualifiedTypeName(declared.ModuleName, declared.Name);
        return name;
    }

    private Dictionary<(string Type, string Field), TypeRef>? _fieldTypesByIdentity;
    private readonly ConcurrentDictionary<(TypeRef Type, bool ThroughAliases), string?> _typeNamesHere = new();

    private static string QualifiedTypeName(string module, string name) => $"{module}.{name}";

    /// <summary>
    /// The name a value of the declared type <paramref name="type"/> is read
    /// under here, bound where the type is written: a built-in's name; a
    /// declaration's bare name where this module's names bind it to that
    /// declaration or to nothing; else, where the bare name binds another type
    /// here, its module-qualified name, which
    /// <see cref="FieldTypesByIdentity"/> reads and nothing keyed by a bare
    /// name answers (Codex round 3 on #1286). Through its aliases with
    /// <paramref name="throughAliases"/>. Null where the type binds to no
    /// declaration, such as a type parameter.
    /// </summary>
    private string? TypeNameHere(TypeRef type, bool throughAliases)
    {
        if (_typeNamesHere.TryGetValue((type, throughAliases), out var known))
            return known;
        string? name = null;
        try
        {
            var bound = BindType(type);
            var target = bound is null ? null : throughAliases ? ResolveBaseType(bound)?.Base : bound;
            name = target?.Identity switch
            {
                BoundTypeIdentity.BuiltIn builtIn => builtIn.Name,
                BoundTypeIdentity.Declared declared => DeclaredNameHere(declared),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            name = null;
        }
        _typeNamesHere[(type, throughAliases)] = name;
        return name;
    }

    private string DeclaredNameHere(BoundTypeIdentity.Declared declared)
    {
        BoundType? here;
        try
        {
            here = BindType(TypeRef.Simple(declared.Name));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            here = null;
        }
        // A name this module binds to nothing is read by name as before, where
        // the lookups keyed by it find the one declaration of that name in
        // scope; only a name that binds another type here is qualified.
        return here is null || here.Identity == declared
            ? declared.Name
            : QualifiedTypeName(declared.ModuleName, declared.Name);
    }

    /// <summary>
    /// The <em>declared</em> type name of a member — the field's <c>TypeRef.Name</c>
    /// as written, without resolving through the alias chain (contrast
    /// <see cref="MemberBaseTypeName"/>, which resolves to the primitive base).
    /// A member-access decision-table column (<c>state.Rate</c>) needs the
    /// declared refined-alias name so its inherited <c>check</c> clauses can be
    /// asserted (#394). The <c>(type, member)</c> key resolves shape/entity
    /// fields and — when no colliding aggregate owns the key — union variant
    /// payload fields, so a column bound from an event field (<c>evt.Amount</c>)
    /// types. Null when neither a shape/entity nor a visible variant owns the key.
    /// </summary>
    public string? MemberDeclaredTypeName(string typeName, string memberName) =>
        MemberDeclaredTypeRef(typeName, memberName) is { } fieldType
            ? TypeNameHere(fieldType, throughAliases: false) ?? fieldType.Name
            : null;

    /// <summary>Whether <paramref name="type"/> is a declaration's own
    /// type parameter as written in that declaration, such as the <c>T</c>
    /// of <c>Payload: T</c> in <c>shape Box&lt;T&gt;</c>.</summary>
    public bool IsTypeParameter(TypeRef type) => _typeParameters.ContainsKey(type);

    public TypeRef? MemberDeclaredTypeRef(string typeName, string memberName)
    {
        var key = FieldOwnerKey(typeName);
        if (key is null) return null;
        if (FieldTypesByIdentity().TryGetValue((key, memberName), out var byIdentity))
            return byIdentity;
        if (!_fieldTypes.TryGetValue((typeName, memberName), out var fieldType))
            return null;
        var bound = BindType(fieldType);
        return !HasContestedFieldType(fieldType, bound)
            && (bound is not null
                || !VariantDomains.ResolveTypeOwnership(ScopeOf(fieldType), fieldType.Name, _moduleLookup).IsContested)
            ? fieldType : null;
    }

    private bool HasContestedFieldType(TypeRef type, BoundType? bound) =>
        bound?.Identity is not BoundTypeIdentity.TypeParameter
        && (VariantDomains.ResolveTypeOwnership(ScopeOf(type), type.Name, _moduleLookup).IsContested
            || (bound is not null && DeclarationOf(bound)?.Declaration is TypeAliasDecl
                && FieldAliasBasesDisagree(_module, type.Name, accessibleOnly: true)));

    private bool FieldAliasBasesDisagree(ModuleDecl scope, string name, bool accessibleOnly) =>
        VariantDomains.ResolveTypeOwnership(scope, name, _moduleLookup).IsContested
        && scope.Imports.Where(i => i.TypeList.Count == 0 || i.TypeList.Contains(name))
            .Where(i => _moduleLookup.ContainsKey(i.ModulePath))
            .SelectMany(i => _moduleLookup[i.ModulePath].Declarations.OfType<TypeAliasDecl>())
            .Where(a => a.Name == name && (!accessibleOnly || VisibilityRules.IsImportable(a)))
            .Select(a => a.BaseType.Name).Distinct(StringComparer.Ordinal).Skip(1).Any();

    /// <summary>
    /// The example a dotted name's root names, and how many segments the root
    /// spans: <c>Holder.Sample</c> (two), or the same root after an import
    /// qualifier: <c>L.Holder.Sample</c> or <c>Probe.Lib.Holder.Sample</c>,
    /// through any spelling <see cref="ImportBindings.QualifiersOf"/> binds
    /// (#1138). Null when no prefix of <paramref name="parts"/> names an
    /// example, and when two prefixes do (<see cref="ExampleRootReadings"/>,
    /// #1153). A consumer that walks a path from an example asks here, so
    /// the qualified root and the bare root type alike, and no consumer picks
    /// one of two readings.
    /// </summary>
    public (TypeRef Type, int Length)? ExampleRoot(IReadOnlyList<string> parts) =>
        ExampleRootReadings(parts) is [var only] ? (only.Type, only.Length) : null;

    /// <summary>
    /// The bound type of a path rooted at an example (<c>Box.Text.Payload</c>),
    /// each member read through the instantiation the example's annotation
    /// spells (#700): a field typed <c>T</c> of <c>example Text: Box&lt;String&gt;</c>
    /// is a <c>String</c>. Null when no single example roots the path, the
    /// root does not bind, or a segment is no member of the type before it.
    /// Every reading of an example path asks here, so none reduces the root
    /// to its bare declaration and answers a type parameter.
    /// </summary>
    public BoundType? ExamplePathType(IReadOnlyList<string> parts, bool unselected = false)
    {
        if (ExampleRootReadings(parts, unselected) is not [var root] || ExampleRootType(root) is not { } current)
            return null;
        for (var i = root.Length; i < parts.Count && current is not null; i++)
            current = MemberTypeOf(current, parts[i]);
        return current;
    }

    /// <summary>
    /// Every reading of the root of <paramref name="parts"/> as an example:
    /// the bare <c>Wrap.Holder</c>, then each import spelling followed by a
    /// type and its example, such as <c>Wrap.Holder.Sample</c> under
    /// <c>import Probe.Lib as Wrap</c>. More than one reading is
    /// <c>TRULIC2130</c>.
    /// </summary>
    /// <para>
    /// With <paramref name="unselected"/>, a qualified reading also reaches a
    /// type the import does not select by name (<c>L.Item.Ex</c> under
    /// <c>import Lib.Items as L { LibTotal }</c>), as the typing pass reads it
    /// (#1210); the lowering keeps the qualifier for such a path.
    /// </para>
    public IReadOnlyList<ExampleRootReading> ExampleRootReadings(IReadOnlyList<string> parts, bool unselected = false)
    {
        var readings = new List<ExampleRootReading>();
        if (parts.Count >= 2 && ExampleTypeRef(parts[0], parts[1]) is { } bare)
            readings.Add(new(bare, 2, null, null));
        for (var length = 1; length + 2 <= parts.Count; length++)
        {
            var prefix = string.Join(".", parts.Take(length));
            _importBindings ??= ImportBindings.For(_module, _moduleLookup);
            if (_importBindings.Bind(prefix, parts[length]) is { } declaring
                && (ExampleTypeRef(parts[length], parts[length + 1])
                    ?? (unselected ? DeclaredExampleTypeRef(declaring, parts[length], parts[length + 1]) : null)) is { } qualified)
            {
                readings.Add(new(qualified, length + 2, prefix, declaring));
            }
        }
        return readings;
    }

    /// <summary>The bound type of an example root: a qualified reading binds
    /// its type in the declaring module, since the import need not select
    /// the type by name (#1210).</summary>
    public BoundType? ExampleRootType(ExampleRootReading reading) =>
        reading.DeclaringModule is { } declaring && _moduleLookup.TryGetValue(declaring, out var scope)
            ? BindType(reading.Type, scope)
            : BindType(reading.Type);

    /// <summary>Whether the root of <paramref name="parts"/> names an example
    /// in two ways. <c>TRULIC2130</c> refuses such a path, and no other rule
    /// judges it.</summary>
    public bool HasTwoExampleRoots(IReadOnlyList<string> parts) =>
        ExampleRootReadings(parts).Count >= 2;

    /// <summary>
    /// Whether <paramref name="spelling"/> reaches <paramref name="declaringModule"/>
    /// only as the <c>as</c> alias of an import of it, so that a rename of the
    /// alias removes the reading. An import whose last segment or path is the
    /// same spelling (<c>import Probe.Wrap</c>, or <c>import Probe.Lib as Lib</c>)
    /// keeps the reading after such a rename.
    /// </summary>
    public bool AliasAloneSupplies(string spelling, string declaringModule) =>
        _module.Imports.Any(import => import.Alias == spelling && import.ModulePath == declaringModule)
        && !_module.Imports.Any(import => import.ModulePath == declaringModule
            && (import.ModulePath == spelling
                || import.ModulePath.EndsWith("." + spelling, StringComparison.Ordinal)));

    /// <summary>The bound type of <c>Type.Example</c> where this module's
    /// table does not hold <paramref name="typeName"/> but exactly one module
    /// declares it with that example: a type a visible alias reaches through
    /// a type argument (<c>type Mid: List&lt;Foo&gt;</c>), which the emitted
    /// namespace-wide <c>using</c> resolves.</summary>
    public BoundType? ReachedExampleType(string typeName, string exampleName)
    {
        var declaring = _moduleLookup.Keys
            .Where(name => DeclaredExampleTypeRef(name, typeName, exampleName) is not null)
            .ToList();
        return declaring is [var only] && _moduleLookup.TryGetValue(only, out var scope)
            ? BindType(DeclaredExampleTypeRef(only, typeName, exampleName)!, scope)
            : null;
    }

    /// <summary>The type of example <paramref name="exampleName"/> of the
    /// aggregate <paramref name="typeName"/> declared in
    /// <paramref name="moduleName"/>: a qualified path reaches a type the
    /// import does not select by name (#1210).</summary>
    private TypeRef? DeclaredExampleTypeRef(string moduleName, string typeName, string exampleName)
    {
        if (!_moduleLookup.TryGetValue(moduleName, out var declaring)) return null;
        foreach (var declaration in declaring.Declarations)
        {
            var examples = declaration switch
            {
                ShapeDecl shape when shape.Name == typeName => shape.Examples,
                EntityDecl entity when entity.Name == typeName => entity.Examples,
                _ => null,
            };
            if (examples?.FirstOrDefault(e => e.Name == exampleName) is { } example)
                return example.Type ?? TypeRef.Simple(typeName, declaration.Location);
        }
        return null;
    }

    public TypeRef? ExampleTypeRef(string typeName, string exampleName) =>
        _exampleTypes.TryGetValue($"{typeName}.{exampleName}", out var type)
            && !_ambiguousAggregates.Contains(typeName)
                ? type : null;

    /// <summary>
    /// The <c>check</c> clauses a member projection carries: every clause
    /// inherited along the bound alias chain of the member's <em>declared</em>
    /// type (<see cref="MemberDeclaredTypeRef"/> then
    /// <see cref="AliasChecksOf(TypeRef)"/>), each expressed against
    /// <c>value</c>. The field's type binds in the module that declares the
    /// field, so an alias this module declares under the same name is never
    /// assumed in its place (#1276). Empty when the member is unknown,
    /// ambiguous, or typed by a primitive or an unrefined alias. A projection <c>order.Total</c> over
    /// <c>Total: Money</c> with <c>type Money: Decimal check value &gt;= 0.0</c>
    /// otherwise ranges over the whole base sort, and the solver answers with
    /// a total the type excludes (#946). The field's type is read where its
    /// declaration writes it (<see cref="AliasChecksOf(TypeRef)"/>): an
    /// imported record's <c>Amount: Signed</c> carries its own module's
    /// alias's checks, never those of this module's alias of that name
    /// (Codex P2 on #1286).
    /// </summary>
    public IReadOnlyList<CheckClause> MemberAliasChecks(string typeName, string memberName) =>
        MemberDeclaredTypeRef(typeName, memberName) is { } declared
            ? AliasChecksOf(declared)
            : Array.Empty<CheckClause>();

    /// <summary>The shape or the entity with checks a member of
    /// <paramref name="typeName"/> holds, read where its declaration writes
    /// the field's type; null for any other member (#751).</summary>
    internal CheckedType? MemberRecordOf(string typeName, string memberName) =>
        MemberDeclaredTypeRef(typeName, memberName) is { } declared ? RecordOf(declared) : null;

    /// <summary>The shape or the entity with checks a type the binder
    /// resolved names through any alias; null for any other type.</summary>
    internal CheckedType? RecordOf(BoundType type) =>
        ResolvedDeclarationOf(type) is { } declared ? CheckedType.OfRecord(declared.Declaration) : null;

    /// <summary>The shape or the entity with checks <paramref name="type"/>
    /// names through any alias, bound where it is written; null for any other
    /// type (#751).</summary>
    internal CheckedType? RecordOf(TypeRef type)
    {
        try
        {
            return BindType(type) is { } bound ? RecordOf(bound) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Why a member read keyed by its receiver's NAME would misread
    /// <paramref name="typeName"/>.<paramref name="memberName"/> in this
    /// module, or null when it would not (#1276). A projection hands its
    /// result on by the bare name of its type, and the next read looks that
    /// name up in this module. The field binds where it is declared, so a
    /// record of another module whose name this module gives to a
    /// different declaration, and an alias chain whose name walk ends
    /// elsewhere than its bound one, would read a different type's fields or
    /// sort. Either refuses.
    /// </summary>
    public string? MemberReadRefusal(string typeName, string memberName)
    {
        if (MemberDeclaredTypeRef(typeName, memberName) is not { } written
            || BindType(written) is not { } bound
            || ResolveBaseType(bound)?.Base is not { } baseType)
            return null;
        if (ShadowedDeclarationRefusal(baseType, $"`{typeName}.{memberName}`") is { } shadowed)
            return shadowed;
        var boundName = baseType.Identity switch
        {
            BoundTypeIdentity.Declared d => d.Name,
            BoundTypeIdentity.BuiltIn b => b.Name,
            _ => null,
        };
        if (boundName is not null
            && MemberBaseTypeName(typeName, memberName) is { } walked
            && !string.Equals(walked, written.Name, StringComparison.Ordinal)
            && !string.Equals(walked, boundName, StringComparison.Ordinal)
            && !NameReadsAs(walked, baseType))
            return $"`{typeName}.{memberName}` is a `{boundName}` where it is declared, "
                + $"and its type's name reads `{walked}` here";
        return null;
    }

    // Whether `name` is the name `type` is read under here: the walk hands a
    // record of another module on by the name the identity-keyed field index
    // reads (TypeNameHere, its module-qualified name where the bare one binds
    // another type, #1286), and such a read is no misread.
    private bool NameReadsAs(string name, BoundType type) =>
        type.Identity is BoundTypeIdentity.Declared declared
        && string.Equals(name, DeclaredNameHere(declared), StringComparison.Ordinal);

    /// <summary>
    /// Why an input of <paramref name="type"/> would misread in this module,
    /// or null when it would not (#1276, review B9). The encoder tags an
    /// input with the bare name of its bound base, and every read off it
    /// looks that name up here, so an alias chain that ends at another
    /// module's record (or union) whose name this module gives to a
    /// declaration that does not read alike refuses. The input's own type is
    /// spelled here; the base its chain binds need not be.
    /// </summary>
    public string? InputReadRefusal(BoundType type) =>
        ResolveBaseType(type)?.Base is { } baseType
            ? ShadowedDeclarationRefusal(baseType, $"`{type.Type.Name}`")
            : null;

    private string? ShadowedDeclarationRefusal(BoundType baseType, string subject) =>
        baseType.Identity is BoundTypeIdentity.Declared declared
        && VariantDomains.TypeDeclaringModule(_module, declared.Name, _moduleLookup) is { } here
        && !string.Equals(here.Name, declared.ModuleName, StringComparison.Ordinal)
        && !FieldsReadAlike(DeclarationOf(baseType)?.Declaration, NamedRecord(here, declared.Name))
            ? $"{subject} is `{declared.ModuleName}`'s `{declared.Name}`, "
              + $"and `{declared.Name}` here names `{here.Name}`'s"
            : null;

    private static AstNode? NamedRecord(ModuleDecl module, string name) =>
        module.Declarations.FirstOrDefault(d =>
            d is ShapeDecl shape && string.Equals(shape.Name, name, StringComparison.Ordinal)
            || d is EntityDecl entity && string.Equals(entity.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// Whether every read off a record of <paramref name="bound"/> by name
    /// reads what the same read off <paramref name="named"/> does: two
    /// non-generic records of one kind, with the same fields in the same
    /// order, each binding the same non-generic base through the same alias
    /// declarations, and, for two entities, the same identity: the encoder
    /// reads a record's declared equality by name too (review B10). A record
    /// check is not a member read: the domains read it off the bound
    /// declaration (#1241). Anything else is not alike.
    /// </summary>
    private bool FieldsReadAlike(AstNode? bound, AstNode? named)
    {
        static (IReadOnlyList<FieldDecl>? Fields, int Arity) Shape(AstNode? d) => d switch
        {
            ShapeDecl shape => (shape.Fields, shape.TypeParams.Count),
            EntityDecl entity => (entity.Fields, entity.TypeParams.Count),
            _ => (null, 0),
        };
        if (bound is null || named is null || bound.GetType() != named.GetType()) return false;
        if (bound is EntityDecl boundEntity && named is EntityDecl namedEntity
            && !EntityIdentityAnalyzer.ResolveForCodeGen(boundEntity)
                .SequenceEqual(EntityIdentityAnalyzer.ResolveForCodeGen(namedEntity), StringComparer.Ordinal))
            return false;
        var (boundFields, boundArity) = Shape(bound);
        var (namedFields, namedArity) = Shape(named);
        if (boundFields is null || namedFields is null || boundArity != 0 || namedArity != 0
            || boundFields.Count != namedFields.Count)
            return false;
        for (var i = 0; i < boundFields.Count; i++)
        {
            if (!string.Equals(boundFields[i].Name, namedFields[i].Name, StringComparison.Ordinal)
                || BindType(boundFields[i].Type) is not { } a
                || BindType(namedFields[i].Type) is not { } b
                || ResolveBaseType(a)?.Base is not { TypeArguments.Count: 0 } aBase
                || ResolveBaseType(b)?.Base is not { TypeArguments.Count: 0 } bBase
                || !Equals(aBase.Identity, bBase.Identity)
                || !AliasDeclarationsOf(a).Select(hop => hop.Declaration)
                    .SequenceEqual(AliasDeclarationsOf(b).Select(hop => hop.Declaration), DeclarationReference.Instance))
                return false;
        }
        return true;
    }

    private sealed class DeclarationReference : IEqualityComparer<AstNode>
    {
        public static readonly DeclarationReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>
    /// The <em>declared</em> type name of a union variant's payload field at
    /// positional index <paramref name="index"/> (0-based) — so a positional
    /// match-arm binding (<c>Bumped(amount)</c> binds <c>amount</c> to field 0)
    /// types its decision-table column (#394). Returns <see langword="null"/>
    /// when the variant is unknown, the index is out of range, or the variant
    /// name is poisoned (declared with conflicting payload shapes across unions),
    /// so the binding un-types and the table Refuses honestly.
    /// </summary>
    public string? VariantPayloadTypeName(string variantName, int index) =>
        _variantPositionalFieldTypes.TryGetValue(variantName, out var types)
            && index >= 0 && index < types.Count
            ? types[index]
            : null;

    /// <summary>
    /// The <em>declared</em> type name of a union variant's payload field
    /// <paramref name="fieldName"/> — so a NAMED match-arm binding
    /// (<c>Bumped { Amount: a }</c>) types its column against the VARIANT, not a
    /// same-named shape/entity that owns the aggregate <c>(name, field)</c> key
    /// (contrast <see cref="MemberDeclaredTypeName"/>, which is aggregate-owned).
    /// <see langword="null"/> when the variant is unknown, has no such field, or
    /// the (variant, field) is poisoned (declared with conflicting types across
    /// visible variants), so the binding un-types and the table Refuses honestly.
    /// </summary>
    public string? VariantNamedFieldTypeName(string variantName, string fieldName) =>
        _variantNamedFieldTypes.TryGetValue(variantName, out var byField)
            && byField.TryGetValue(fieldName, out var type)
            ? type
            : null;

    /// <summary>
    /// The declared payload-field type at positional index
    /// <paramref name="index"/> of variant <paramref name="variantName"/> in the
    /// NAMED union <paramref name="unionName"/> — for a match pattern that
    /// qualifies its union (<c>SomeUnion.Variants.Bumped(x)</c>). Because the
    /// owner disambiguates, this bypasses the bare-name poison, so a qualified
    /// pattern types even when the bare variant name collides across unions
    /// (#394 :1449). Null when unknown, out of range, or the (union, variant)
    /// key is poisoned by two same-named unions.
    /// </summary>
    public string? VariantPayloadTypeName(string unionName, string variantName, int index) =>
        VariantPayloadTypeRef(unionName, variantName, index)?.Name;

    public TypeRef? VariantPayloadTypeRef(string unionName, string variantName, int index)
    {
        if (DeclaredOwnerPayload(unionName, variantName) is { } fields)
            return index >= 0 && index < fields.Count ? fields[index].Type : null;
        return _ownerPositionalFieldTypes.TryGetValue((LastSegment(unionName), variantName), out var types)
               && index >= 0 && index < types.Count
            ? types[index]
            : null;
    }

    /// <summary>The named analog of the owner-qualified positional lookup — the
    /// declared type of field <paramref name="fieldName"/> on variant
    /// <paramref name="variantName"/> of union <paramref name="unionName"/>.</summary>
    public string? VariantNamedFieldTypeName(string unionName, string variantName, string fieldName) =>
        VariantNamedFieldTypeRef(unionName, variantName, fieldName)?.Name;

    public TypeRef? VariantNamedFieldTypeRef(string unionName, string variantName, string fieldName) =>
        DeclaredOwnerPayload(unionName, variantName) is { } payload
            ? payload.FirstOrDefault(field => string.Equals(field.Name, fieldName, StringComparison.Ordinal))?.Type
            : _ownerNamedFieldTypes.TryGetValue((LastSegment(unionName), variantName), out var byField)
              && byField.TryGetValue(fieldName, out var type)
                ? type
                : null;

    private static string LastSegment(string spelling) => spelling[(spelling.LastIndexOf('.') + 1)..];

    /// <summary>
    /// The payload of <paramref name="variantName"/> in the union an owner
    /// spelling names by declaration, where the name-keyed index cannot:
    /// a module-qualified owner (<c>L.Status</c>), whose qualifier and owner
    /// resolve as a pair (<see cref="ConstructType"/>), and an alias that
    /// renames a union (<c>LBox</c>). A local namesake of the union never
    /// answers for either. Null for any other spelling, which the index reads
    /// by its owner segment.
    /// </summary>
    private IReadOnlyList<FieldDecl>? DeclaredOwnerPayload(string ownerSpelling, string variantName)
    {
        var owner = ownerSpelling.IndexOf('.') >= 0
            ? ConstructType(TypeRef.Simple(ownerSpelling))
            : BindType(TypeRef.Simple(ownerSpelling)) is { } bound && ResolveBaseType(bound) is { AliasHops: > 0 }
                ? bound
                : null;
        return owner is null ? null : VariantDomainOf(owner, VariantInjectionScope())?.PayloadOf(variantName);
    }

    /// <summary>
    /// The EFFECTIVE variants of a visible union or error, in domain order,
    /// each with its payload field names in declaration order — or
    /// <see langword="null"/> when no visible declaration owns the name, or two
    /// same-named ones disagree about it.
    /// </summary>
    /// <remarks>
    /// <b>This is the list a consumer reasoning over "these are all the
    /// variants" must read.</b> It comes from the variant-domain owner, so an
    /// extern's injected <c>Unexpected</c> is in it; reading <c>UnionDecl.Variants</c> raw
    /// under-reports the domain. A poisoned owner answers null rather than a
    /// shortened list, because a list one variant short is the unsound answer:
    /// a caller asserting "the value is one of these" would exclude a value the
    /// type has.
    /// </remarks>
    internal IReadOnlyList<EffectiveVariant>? EffectiveVariantsOf(string unionName) =>
        _ownerEffectiveVariants.TryGetValue(unionName, out var variants) ? variants : null;

    /// <summary>Whether <paramref name="name"/> is a visible enum rather than a
    /// union. Both have an effective variant list, but an enum member lowers to
    /// a C# constant with no <c>Variants</c> holder, so a consumer that reads a
    /// variant pattern as a union's must tell the two apart.</summary>
    internal bool IsVisibleEnum(string name) =>
        VisibleUnions(_module, _moduleLookup)
            .OfType<EnumDecl>()
            .Any(e => string.Equals(e.Name, name, StringComparison.Ordinal));

    /// <summary>The module whose declaration the bare type name
    /// <paramref name="name"/> binds in this module, or null for a built-in or
    /// a name that binds nothing.</summary>
    internal string? DeclaringModuleOfTypeName(string name) =>
        VariantDomains.TypeDeclaringModule(_module, name, _moduleLookup)?.Name;

    /// <summary>Whether the alias chain from <paramref name="aliasName"/>,
    /// read by name in this module, is the chain the author declared. The
    /// name-keyed lookups (<see cref="BaseTypeName(TypeRef, int)"/>,
    /// <see cref="CollectInheritedChecks"/>, <see cref="EffectiveVariantsOf"/>)
    /// read each hop by its bare name, while each hop's base binds in the
    /// module that declared that hop. Where a hop's name binds another
    /// declaration here (a local `Base` beside an imported `Public: Base`, or
    /// a same-named union beside a hidden one, #644), they answer for the
    /// wrong type.</summary>
    internal bool AliasChainReadsAsDeclared(string aliasName)
    {
        // The owner walks the chain with each hop's base bound in the module
        // that declared the hop; compare each hop with the name-keyed reading.
        var chain = VariantDomains.AliasBaseChain(aliasName, _module, _moduleLookup);
        if (chain.Count == 0) return false;
        var hop = aliasName;
        foreach (var (next, scope) in chain)
        {
            var declared = scope.Declarations.OfType<TypeAliasDecl>()
                .FirstOrDefault(alias => string.Equals(alias.Name, hop, StringComparison.Ordinal));
            var here = VariantDomains.ResolveTypeOwnership(_module, hop, _moduleLookup);
            var read = here.IsContested
                ? AliasesByName.TryGetValue(hop, out var local) ? local
                    : _allAliasesByName.TryGetValue(hop, out var imported) ? imported : null
                : LookupAlias(hop);
            if (declared is null
                || ((here.IsAccessible || here.IsContested) && !Equals(declared, read))) return false;
            hop = next.Name;
        }
        // The terminal names no alias by name here, and the same declaration
        // (or none, for a built-in) from the last hop's scope as from this one.
        return LookupAlias(hop) is null
            && VariantDomains.SameTypeOwner(chain[^1].Scope, _module, hop, _moduleLookup);
    }

    // One line per variant, so two domains claiming a name are compared by what
    // they DECLARE rather than by list identity.
    private static IEnumerable<string> RenderVariants(IEnumerable<EffectiveVariant> variants) =>
        variants.Select(v => v.Name + "(" + string.Join(",", v.PayloadFields) + ")"
                             + (v.Holds is null ? "" : ":" + v.Holds.Format()));

    /// <summary>
    /// Whether a VISIBLE union or error named <paramref name="unionName"/>
    /// declares a variant named <paramref name="variantName"/> — the positive
    /// evidence that a two-segment value (<c>Channel.RowFailure</c>) or
    /// construction target (<c>Status.Ready(…)</c>) denotes a variant of that
    /// union. Reads the owner-keyed payload index, so it covers nullary
    /// variants (their entry is an empty payload list) and inherits its
    /// visibility (own + direct imports, selective lists honored) and
    /// poison-on-conflict rule: a <c>(union, variant)</c> key two same-named
    /// unions declare with differing payload shapes is removed, so this
    /// refuses rather than pin either declaration.
    /// </summary>
    public bool VisibleUnionDeclaresVariant(string unionName, string variantName) =>
        _ownerPositionalFieldTypes.ContainsKey((unionName, variantName));

    /// <summary>
    /// The name an alias chain ends on: the underlying primitive (Integer,
    /// Decimal, Boolean, String, …) for a refined alias, so type-mapping and
    /// sort-gate decisions don't degrade it to an uninterpreted sort. Each link
    /// is read in the module that declares it, not in this one (#856): an
    /// imported alias's base is the type its own module names. TRULIC2127
    /// refuses a cyclic alias, but analysis still runs on the refused module,
    /// so <paramref name="maxDepth"/> ends the walk on <c>type A: B; type B: A</c>.
    /// It returns the name it stopped on.
    /// </summary>
    public string BaseTypeName(TypeRef type, int maxDepth = 32)
    {
        var current = type;
        var scope = ScopeOf(type);
        for (var i = 0; i < maxDepth; i++)
        {
            var declaring = VariantDomains.TypeDeclaringModule(scope, current.Name, _moduleLookup);
            var alias = declaring?.Declarations.OfType<TypeAliasDecl>()
                .FirstOrDefault(candidate => string.Equals(candidate.Name, current.Name, StringComparison.Ordinal));
            if (alias is null) return current.Name;
            current = alias.BaseType;
            scope = declaring!;
        }
        return current.Name;
    }

    /// <summary>The base of a type name as this module spells it
    /// (<see cref="BaseTypeName(TypeRef, int)"/>).</summary>
    public string BaseTypeName(string typeName, int maxDepth = 32) =>
        BaseTypeName(TypeRef.Simple(typeName), maxDepth);

    private ModuleDecl ScopeOf(TypeRef type) =>
        _typeScopes.TryGetValue(type, out var scope) ? scope : _module;

    private BoundType? BindType(TypeRef type, ModuleDecl scope, ModuleDecl? qualifiedFrom = null)
    {
        if (_boundTypes.TryGetValue(type, out var existing)) return existing;
        if (_typeParameters.TryGetValue(type, out var typeParameter))
            return Remember(new BoundType(type, typeParameter, Array.Empty<BoundType>()));

        var ownership = VariantDomains.ResolveTypeOwnership(scope, type.Name, _moduleLookup, qualifiedFrom);
        var declaring = ownership.Declaring;
        var declaration = declaring?.Declarations.FirstOrDefault(candidate =>
            string.Equals(DeclaredTypeName(candidate), type.Name, StringComparison.Ordinal));
        BoundTypeIdentity identity;
        if (declaring is not null && declaration is not null)
        {
            identity = new BoundTypeIdentity.Declared(declaring.Name, type.Name);
        }
        else if (SymbolTable.IsBuiltInTypeName(type.Name, includeErrorTypes: true))
        {
            identity = new BoundTypeIdentity.BuiltIn(type.Name);
        }
        else
        {
            return null;
        }

        var arguments = new List<BoundType>(type.TypeArgs.Count);
        foreach (var argument in type.TypeArgs)
        {
            var bound = BindType(argument, ScopeOf(argument));
            if (bound is null) return null;
            arguments.Add(bound);
        }
        return Remember(BoundTypeOrigins.Record(new BoundType(
            type,
            identity,
            arguments), ownership));
    }

    private BoundType Remember(BoundType type)
    {
        _boundTypes[type.Type] = type;
        return type;
    }

    private BoundType SubstituteTypeParameters(
        BoundType type,
        string moduleName,
        string declarationName,
        IReadOnlyDictionary<string, BoundType> substitutions)
    {
        if (type.Identity is BoundTypeIdentity.TypeParameter parameter
            && string.Equals(parameter.ModuleName, moduleName, StringComparison.Ordinal)
            && string.Equals(parameter.DeclarationName, declarationName, StringComparison.Ordinal)
            && substitutions.TryGetValue(parameter.Name, out var replacement))
        {
            return Relocate(replacement, type.Type.Location);
        }
        if (type.TypeArguments.Count == 0) return type;
        var arguments = type.TypeArguments
            .Select(argument => SubstituteTypeParameters(
                argument, moduleName, declarationName, substitutions))
            .ToList();
        return Remember(BoundTypeOrigins.Derived(new BoundType(
            new TypeRef(type.Type.Name, arguments.Select(argument => argument.Type).ToList(), type.Type.Location),
            type.Identity,
            arguments), type));
    }

    private static bool SameIdentity(BoundType left, BoundType right)
    {
        if (!Equals(left.Identity, right.Identity)
            || left.TypeArguments.Count != right.TypeArguments.Count)
        {
            return false;
        }
        for (var i = 0; i < left.TypeArguments.Count; i++)
            if (!SameIdentity(left.TypeArguments[i], right.TypeArguments[i]))
                return false;
        return true;
    }

    private static Dictionary<TypeRef, ModuleDecl> BuildTypeScopes(
        IReadOnlyList<ModuleDecl> modules,
        out Dictionary<TypeRef, BoundTypeIdentity.TypeParameter> typeParameters)
    {
        var scopes = new Dictionary<TypeRef, ModuleDecl>(TypeRefReferenceComparer.Instance);
        var parameterIdentities =
            new Dictionary<TypeRef, BoundTypeIdentity.TypeParameter>(TypeRefReferenceComparer.Instance);
        void Add(
            TypeRef type,
            ModuleDecl scope,
            string declarationName,
            IReadOnlyCollection<string>? parameters = null)
        {
            scopes[type] = scope;
            if (parameters?.Contains(type.Name) == true)
            {
                parameterIdentities[type] = new BoundTypeIdentity.TypeParameter(
                    scope.Name, declarationName, type.Name);
            }
            foreach (var argument in type.TypeArgs)
                Add(argument, scope, declarationName, parameters);
        }
        void AddFields(
            IEnumerable<FieldDecl> fields,
            ModuleDecl scope,
            string declarationName,
            IReadOnlyCollection<string>? parameters = null)
        {
            foreach (var field in fields)
                Add(field.Type, scope, declarationName, parameters);
        }
        // A transition entry's parameters are locals of the declaring type,
        // so they name its type parameters (#1241).
        void AddEntryParameters(
            TransitionsBlock? transitions,
            ModuleDecl scope,
            string declarationName,
            IReadOnlyCollection<string> parameters)
        {
            if (transitions is null || parameters.Count == 0)
                return;
            foreach (var entry in transitions.Entries)
                foreach (var parameter in entry.Params)
                    Add(parameter.Type, scope, declarationName, parameters);
        }
        // An example's type is a static member outside the generic record,
        // so its arguments name no type parameter.
        void AddExampleTypes(IEnumerable<ExampleBlock> examples, ModuleDecl scope, string declarationName)
        {
            foreach (var example in examples)
                if (example.Type is { } type)
                    Add(type, scope, declarationName);
        }
        foreach (var scope in modules)
            foreach (var declaration in scope.Declarations)
                switch (declaration)
                {
                    case TypeAliasDecl alias:
                        Add(alias.BaseType, scope, alias.Name);
                        break;
                    case FunctionDecl function:
                        Add(function.ReturnType, scope, function.Name);
                        foreach (var parameter in function.Params)
                            Add(parameter.Type, scope, function.Name);
                        break;
                    case ShapeDecl shape:
                        AddFields(shape.Fields, scope, shape.Name, shape.TypeParams);
                        AddEntryParameters(shape.Transitions, scope, shape.Name, shape.TypeParams);
                        AddExampleTypes(shape.Examples, scope, shape.Name);
                        // A conformance entry names a trait in the module
                        // that writes it (TraitConformance, #698).
                        foreach (var trait in shape.TraitImpls)
                            Add(trait, scope, shape.Name, shape.TypeParams);
                        break;
                    case EntityDecl entity:
                        AddFields(entity.Fields, scope, entity.Name, entity.TypeParams);
                        AddEntryParameters(entity.Transitions, scope, entity.Name, entity.TypeParams);
                        AddExampleTypes(entity.Examples, scope, entity.Name);
                        foreach (var trait in entity.TraitImpls)
                            Add(trait, scope, entity.Name, entity.TypeParams);
                        break;
                    case UnionDecl union:
                        AddEntryParameters(union.Transitions, scope, union.Name, union.TypeParams);
                        // A type case names the union's type parameters
                        // (#1241, D8): `List<T>` in `union Loaded<T>(List<T>,
                        // Card)` is a list of the instantiation's `T`.
                        foreach (var typeCase in union.TypeCases)
                            Add(typeCase, scope, union.Name, union.TypeParams);
                        break;
                    case TraitDecl trait:
                        AddFields(trait.Fields, scope, trait.Name);
                        break;
                }
        var byName = modules.ToDictionary(module => module.Name, StringComparer.Ordinal);
        foreach (var domain in VariantDomains.BuildIndex(modules, owner: null).Domains)
            if (domain.DeclaringModule is { } owner && byName.TryGetValue(owner, out var scope))
            {
                foreach (var variant in domain.EffectiveVariants)
                    AddFields(variant.Fields, scope, domain.Name, domain.TypeParameters);
            }
        typeParameters = parameterIdentities;
        return scopes;
    }

    private sealed class TypeRefReferenceComparer : IEqualityComparer<TypeRef>
    {
        public static readonly TypeRefReferenceComparer Instance = new();
        public bool Equals(TypeRef? x, TypeRef? y) => ReferenceEquals(x, y);
        public int GetHashCode(TypeRef obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static string? DeclaredTypeName(AstNode declaration) => declaration switch
    {
        TypeAliasDecl alias => alias.Name,
        ShapeDecl shape => shape.Name,
        EntityDecl entity => entity.Name,
        UnionDecl union => union.Name,
        EnumDecl en => en.Name,
        ErrorDecl error => error.Name,
        TraitDecl trait => trait.Name,
        _ => null,
    };

    /// <summary>Whether <paramref name="typeName"/> names a declared
    /// constrained alias — locally or through the import closure — resolved
    /// exactly as <see cref="BaseTypeName(TypeRef, int)"/> resolves a chain hop.
    /// Recovery follows <see cref="VariantDomains.ResolveTypeOwnership"/>.</summary>
    public bool IsAliasName(string typeName) =>
        BindTypeName(typeName) is { } bound
            ? DeclarationOf(bound)?.Declaration is TypeAliasDecl
            : !_ambiguousFieldAliases.Contains(typeName) && LookupAlias(typeName) is not null;

    /// <summary>
    /// Whether <paramref name="candidate"/> appears on the alias chain
    /// STRICTLY BELOW <paramref name="typeName"/> — i.e. <paramref
    /// name="typeName"/> widens to it. For <c>type A: B; type B: Integer</c>,
    /// the chain below <c>A</c> contains <c>B</c> and <c>Integer</c>; it never
    /// contains <c>A</c> itself. Consumers use this to distinguish
    /// chain-related aliases (widening, legal) from siblings (nominally
    /// distinct). An ambiguity-poisoned name anywhere on the walk — the start,
    /// a hop, or the matched candidate — refuses the whole walk (<c>false</c>):
    /// first-wins resolution could otherwise thread a chain through the WRONG
    /// module's same-named alias. Bounded like
    /// <see cref="BaseTypeName(TypeRef, int)"/>.
    /// </summary>
    public bool AliasChainContains(string typeName, string candidate, int maxDepth = 32)
    {
        // Each name is the type it binds to here (Codex round 3 on #1286); a
        // name this module binds to nothing keeps the walk by name.
        if (BindTypeName(typeName) is { } bound && BindTypeName(candidate) is { } target)
            return AliasChainContains(bound, target, maxDepth);
        var current = typeName;
        for (int i = 0; i < maxDepth; i++)
        {
            if (_ambiguousFieldAliases.Contains(current)) return false;
            var alias = LookupAlias(current);
            if (alias is null) return false;
            current = alias.BaseType.Name;
            if (string.Equals(current, candidate, StringComparison.Ordinal))
                return !_ambiguousFieldAliases.Contains(current);
        }
        return false;
    }

    /// <summary>
    /// Whether <paramref name="candidate"/> is on the alias chain strictly
    /// below <paramref name="type"/>, each link the base its alias's
    /// declaration writes, bound where it is written, and each compared by the
    /// type it is rather than by its name.
    /// </summary>
    internal bool AliasChainContains(BoundType type, BoundType candidate, int maxDepth = 32)
    {
        var current = type;
        for (int i = 0; i < maxDepth; i++)
        {
            if (DeclarationOf(current)?.Declaration is not TypeAliasDecl alias)
                return false;
            BoundType? next;
            try
            {
                next = BindType(alias.BaseType);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return false;
            }
            if (next is null)
                return false;
            if (SameType(next, candidate))
                return true;
            current = next;
        }
        return false;
    }

    private readonly ConcurrentDictionary<string, BoundType?> _typesByName = new(StringComparer.Ordinal);

    /// <summary>
    /// The type a name read here binds to (Codex round 3 on #1286): the type
    /// this module's names bind it to, or, for a module-qualified name
    /// (<see cref="TypeNameHere"/> gives one where a declaration's bare name
    /// binds another type here), that declaration. Null for a name neither
    /// binds.
    /// </summary>
    internal BoundType? BindTypeName(string name)
    {
        if (_typesByName.TryGetValue(name, out var known))
            return known;
        BoundType? bound = null;
        try
        {
            bound = BindType(TypeRef.Simple(name));
            var dot = name.LastIndexOf('.');
            if (bound is null && dot > 0 && _moduleLookup.ContainsKey(name.Substring(0, dot)))
                bound = BindTypeIn(TypeRef.Simple(name.Substring(dot + 1)), name.Substring(0, dot));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            bound = null;
        }
        _typesByName[name] = bound;
        return bound;
    }

    private TypeAliasDecl? LookupAlias(string name) =>
        VariantDomains.TypeDeclaringModule(_module, name, _moduleLookup)?.Declarations
            .OfType<TypeAliasDecl>().FirstOrDefault(alias => alias.Name == name);

    /// <summary>
    /// Collect every <c>check</c> clause inherited along the alias chain
    /// starting at <paramref name="typeName"/>. Each clause is expressed
    /// against the same <c>value</c> binding, so the caller can feed them
    /// all into one Z3 conjunction. A refined alias
    /// (<c>type Quantity: PositiveInt check value > 0</c>) inherits the
    /// base alias's check, so any satisfiability discharge against
    /// <c>Quantity</c> must assert <c>value &gt; 0</c> on the base
    /// <strong>and</strong> any check on <c>Quantity</c> itself.
    /// <para>
    /// Only the first name is read here, as the type this module's names bind
    /// it to (<see cref="BindTypeName"/>). Each link
    /// after it is the base its alias's declaration writes, bound in the
    /// module that writes it (<see cref="AliasChecksOf(BoundType)"/>): an
    /// imported <c>type Mid: Base</c> reads its own module's <c>Base</c>, never
    /// this module's alias of that name (the sweep after Codex P2 on #1286).
    /// A caller that holds the type itself asks <see cref="AliasChecksOf(TypeRef)"/>.
    /// </para>
    /// </summary>
    public IReadOnlyList<CheckClause> CollectInheritedChecks(string typeName, int maxDepth = 32)
    {
        // The first name is the type it binds to here, or the declaration a
        // module-qualified name names (Codex round 3 on #1286); a name this
        // module binds to nothing is the alias of that name in scope, as before.
        TypeAliasDecl? alias;
        if (BindTypeName(typeName) is { } bound)
            alias = DeclarationOf(bound)?.Declaration as TypeAliasDecl;
        else
            alias = _ambiguousFieldAliases.Contains(typeName) ? null : LookupAlias(typeName);
        if (alias is null)
            return Array.Empty<CheckClause>();
        var result = new List<CheckClause>(alias.Checks);
        if (maxDepth > 1)
            result.AddRange(AliasChecksOf(alias.BaseType));
        return result;
    }
}

/// <summary>An enum member read through a <c>Variants</c> holder
/// (<see cref="ModuleAnalysis.EnumReadThroughAHolder"/>): the enum, the index
/// of the <c>Variants</c> segment, and whether the enum declares a member
/// named <c>Variants</c>, so that the segment is that member, a value.</summary>
internal readonly record struct EnumHolder(VariantDomain Enum, int Holder, bool MemberNamedVariants);

/// <summary>A dotted spelling that reads a member off a case
/// (<see cref="ModuleAnalysis.CaseMemberReadOf"/>): the index of the first
/// member its value lacks, if one does, and of an
/// intrinsic that does not type on the value before it, if one does not.</summary>
internal readonly record struct CaseMemberRead(int? Lacks, int? Untyped);
