using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Analysis;

internal static class UfcsRewriter
{
    private static readonly TypeRef UnknownLambdaParameterType = TypeRef.Simple("UnknownLambdaParam");

    /// <summary>
    /// The opaque type an arm/row binding gets when its payload type cannot be
    /// positively resolved. Binding a sentinel rather than REMOVING the name
    /// keeps both halves of the decline honest: nothing resolves through the
    /// unknown type (same as absence), yet the name still reads as a VALUE —
    /// so <see cref="VariantValueUnionType"/> declines a head the pattern
    /// bound instead of mistaking it for a visible union of the same name.
    /// Same exposure model as <see cref="UnknownLambdaParameterType"/>.
    /// </summary>
    private static readonly TypeRef UnresolvedArmBindingType = TypeRef.Simple("UnresolvedArmBinding");

    /// <summary>
    /// Cross-module call qualification context, active only on the code-gen
    /// path. <see cref="_importedFunctionClasses"/> maps an imported function
    /// name to the C# static class it is emitted into (e.g. <c>Clamp</c> →
    /// <c>SharedFunctions</c>), used for bare calls.
    /// <see cref="_aliasQualifiedFunctionClasses"/> is keyed by
    /// <c>(import-alias, function-name)</c> so an alias-qualified
    /// <c>Shared.Clamp(...)</c> resolves to the class of the module that
    /// alias actually names — two imported modules exporting a same-named
    /// function therefore stay distinct. Held in thread-local state because
    /// <see cref="RewriteModule"/> walks the whole tree through many helpers;
    /// it is set for the duration of a single rewrite and cleared afterwards.
    /// The semantic-analysis path leaves it null, so name resolution there is
    /// unaffected.
    /// </summary>
    [ThreadStatic]
    private static IReadOnlyDictionary<string, string>? _importedFunctionClasses;

    [ThreadStatic]
    private static IReadOnlyDictionary<(string Alias, string Function), string>? _aliasQualifiedFunctionClasses;

    [ThreadStatic]
    private static IReadOnlyDictionary<string, string>? _declaringNamespaces;

    /// <summary>
    /// This module's own functions and the C# static class they are emitted
    /// into (<c>{ShortName}Functions</c>). A UFCS call lowers a member access to
    /// a BARE call (<c>value.Validate()</c> → <c>Validate(value)</c>), and a bare
    /// name only resolves inside that class — so every emit target that is not
    /// the functions class (an alias struct, a shape/entity record, a
    /// <c>…Transitions</c> class) needs the call qualified or
    /// the emitted C# names nothing. Set only on the C# emission path, where the
    /// emit target is known; the SMT/logic-hash and analysis paths leave it null
    /// so the verification encoding and the logic hash never see the qualifier.
    /// </summary>
    [ThreadStatic]
    private static string? _localFunctionClass;

    [ThreadStatic]
    private static HashSet<string>? _localFunctionNames;

    /// <summary>
    /// True while rewriting a declaration whose emitted code lands somewhere
    /// OTHER than the module's functions class. Inside the functions class a
    /// bare call already resolves to its sibling, so it is left alone and the
    /// emitted function bodies are unchanged.
    /// </summary>
    [ThreadStatic]
    private static bool _qualifyLocalCalls;

    /// <summary>
    /// Maps each union name to its set of variant names, so a bare
    /// identifier pattern in a <c>match</c> arm (e.g. <c>Draft</c>) can be
    /// qualified to the C# type pattern <c>OrderStatus.Draft_</c>. Held in
    /// thread-local state for the duration of a single rewrite.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<string, HashSet<string>>? _unionVariants;

    /// <summary>
    /// The variant-domain owner (#613) for this module's scope, and the single
    /// answer to "does this variant exist / who owns it / what is its payload".
    /// A variant is not a declared type, so its payload is absent from the
    /// module's shape/entity/trait field map; a fact's
    /// event-payload binding is typed by its variant, and this is what lets a
    /// member access on that binding (<c>evt.G</c>) resolve. Built on both the
    /// analysis and the code-gen path, so the two agree on what a handler
    /// body's names mean.
    /// </summary>
    [ThreadStatic]
    private static VariantDomainIndex? _variantDomains;

    /// <summary>
    /// What each spellable module prefix BINDS in this module. A qualified
    /// pattern head is judged by <see cref="QualifierNamesOwner"/>, which asks
    /// the binder rather than this map.
    /// </summary>
    [ThreadStatic]
    private static ImportBindings? _importBindings;

    /// <summary>
    /// The module prefixes this one may spell: its own name, each import's
    /// module path, its explicit alias, and the implicit last-segment alias a
    /// plain <c>import Probe.Lib</c> binds. Read by the EXPRESSION position
    /// (<see cref="ConstructsAVariantPath"/>) and by
    /// <see cref="IntentInferrer"/>, which ask only "is this prefix a module
    /// qualifier at all" — a strictly coarser question than
    /// <see cref="_importBindings"/>'s "which module does this prefix bind for
    /// THIS member", and the safe direction for both: a prefix that is not a
    /// module qualifier declines toward "call".
    /// </summary>
    [ThreadStatic]
    private static HashSet<string>? _visibleModuleQualifiers;

    /// <summary>True while rewriting for code generation (no symbol table).</summary>
    [ThreadStatic]
    private static bool _codeGenPath;

    /// <summary>
    /// True only while rewriting for C# source emission (<see cref="CodeGen.CSharpEmitter"/>).
    /// The symbol-less code-gen path is shared by SMT VC generation, forall-claim
    /// key derivation and logic hashing, so it is too broad to gate the alias-comparison
    /// <c>.Value</c> lowering: that lowering exists purely to dodge a C# overload-resolution
    /// footgun (#371) and must not perturb the verification encoding or logic hash. This
    /// flag scopes it to the one path that emits compilable C#.
    /// </summary>
    [ThreadStatic]
    private static bool _csharpEmissionPath;

    /// <summary>
    /// Whether the expression under rewrite sits in a function body, where
    /// the call-site lowering (#694) hoists an emitting call and reads it
    /// through <c>.Result</c>, so the call denotes its success type there. A
    /// verify row is not such a root: the manifest lowers it on its own and
    /// the wrapper stays (#651).
    /// </summary>
    [ThreadStatic]
    private static bool _hoistedRoot;

    [ThreadStatic]
    private static ModuleAnalysis? _moduleAnalysis;

    /// <summary>
    /// The modules a handling-form callee's error union resolves in, on both
    /// paths: the analyzers read the form as the emitter does.
    /// </summary>
    [ThreadStatic]
    private static IReadOnlyDictionary<string, ModuleDecl>? _handlingScope;

    /// <summary>
    /// The union each bare variant value takes from its slot, keyed by the
    /// location of the variant name (<see cref="BareVariants"/>, the typing pass's answer).
    /// The rewrite qualifies each one as the author could have: <c>Nothing</c>
    /// becomes <c>Holder.Nothing</c>. The code-gen path resolves it here; the
    /// analysis path passes it in, so every later analyzer reads the qualified
    /// spelling and answers as it does for that spelling.
    /// </summary>
    [ThreadStatic]
    private static IReadOnlyDictionary<SourceLocation, BareVariantValue>? _bareVariantValues;

    /// <summary>The type each <c>{ Field: … }</c> takes from its slot, as the
    /// module spells it (<see cref="BareConstructions"/>). Resolved and passed
    /// in as <see cref="_bareVariantValues"/> is.</summary>
    [ThreadStatic]
    private static IReadOnlyDictionary<SourceLocation, string>? _bareConstructions;

    /// <summary>The <c>Value</c> each guarded <c>Option</c> path reads
    /// through (<see cref="GuardedPaths"/>, #1360): under <c>s != None</c>,
    /// <c>s.Length</c> is written <c>s.Value.Length</c>. Resolved and passed
    /// in as <see cref="_bareVariantValues"/> is.</summary>
    [ThreadStatic]
    private static IReadOnlyDictionary<SourceLocation, GuardedPaths.Expansion>? _guardedPaths;

    /// <summary>
    /// Constrained type aliases visible to the module, mapped to their declared
    /// base type. A decision table's input variable (or a <c>match</c> subject,
    /// per #289) typed by an alias is rewritten to a <c>.Value</c> access so the
    /// table's constant and relational patterns match against the alias's
    /// primitive base. The base may itself be an alias
    /// (<c>type Cents: Integer; type Amount: Cents</c>), so the chain is walked
    /// to the underlying primitive — see <see cref="AliasChainOf"/>.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<string, AliasEntry>? _aliasBaseByName;

    /// <summary>
    /// Alias resolutions keyed by the IDENTITY of the declared <c>TypeRef</c>
    /// the name was written on, resolved in the module that wrote it (#602).
    /// <para>
    /// Reference identity, not the name: a <c>TypeRef</c> on a field or a
    /// function signature IS that occurrence in its module's source, and
    /// <c>TryResolveExprType</c> hands the same instance back — through a member
    /// access, a <c>let</c> that binds it, a call result, a <c>with</c>. So the
    /// resolution follows the type wherever it travels instead of being
    /// re-looked-up by name in whatever scope it lands in, and
    /// <c>match s.Enabled</c> and <c>let e = s.Enabled; match e</c> resolve
    /// identically. Keying by owner + field instead drops the owner the moment
    /// the type is stored under a name.
    /// </para>
    /// <para>
    /// Deliberately NOT merged into <see cref="_aliasBaseByName"/>. A field's
    /// type may be a name the consumer cannot spell; putting it in the map of
    /// "names this module can see" lets an unrelated consumer alias of the same
    /// name collide with it, poisoning a chain internal to a foreign type.
    /// Visibility governs the consumer's own namespace; this map is reachable
    /// only when resolution ARRIVES from the field that carries the type.
    /// </para>
    /// </summary>
    [ThreadStatic]
    private static Dictionary<TypeRef, AliasEntry>? _aliasByTypeRef;

    /// <summary>The declared type occurrences that name no alias in the
    /// module that wrote them, keyed by identity as <see cref="_aliasByTypeRef"/>
    /// is: a call result typed by another module's union is no alias, though
    /// this module declares an alias of the same name.</summary>
    [ThreadStatic]
    private static HashSet<TypeRef>? _notAliasByTypeRef;

    /// <summary>
    /// The AGGREGATE half of the same rule (#602). Keyed by the
    /// declared <see cref="TypeRef"/> occurrence a field was written with, it
    /// answers "what fields does the type this field is declared as have" — so
    /// a member path can take a hop through a type the CONSUMER cannot name.
    /// <para>
    /// <c>Lib: shape Info { Enabled: Boolean }  shape Settings { Info: Info }</c>
    /// exported through <c>import Lib { Settings }</c> leaves <c>Info</c>
    /// unnameable in the consumer, so a by-NAME field index — in this pass and
    /// in <c>ModuleAnalysis</c> alike, both deliberately scoped to visible
    /// declarations — stops at the second hop and <c>s.Info.Enabled</c> types to
    /// nothing. Keying by the occurrence rather than the name is what makes the
    /// hidden hop safe to index: the entry is reachable only when resolution
    /// ARRIVES through the field that carries the type, so a same-named
    /// aggregate the consumer CAN see never has its key occupied or poisoned —
    /// the hazard that scoped both indexes to visible declarations in the first
    /// place.
    /// </para>
    /// </summary>
    [ThreadStatic]
    private static Dictionary<TypeRef, IReadOnlyList<FieldDecl>>? _fieldsByTypeRef;

    /// <summary>
    /// The union a case binder's type occurrence (<see cref="CaseBinderType"/>)
    /// names a case of, so a <c>match</c> over the binder (<c>Parked p</c>
    /// then <c>match p { Parked(v) =&gt; … }</c>) qualifies its arms against
    /// that union, as a match over the subject does (#744; a source's and a
    /// fact's whole binding in a guard). Keyed by occurrence, as
    /// <see cref="_fieldsByTypeRef"/> is.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<TypeRef, VariantSubjectDomain>? _caseBinderDomains;

    /// <summary>
    /// Named <c>example</c> values, keyed by the <c>Owner.Example</c> spelling
    /// an expression writes them as, mapped to a <see cref="TypeRef"/>
    /// occurrence for the declaring aggregate. That occurrence is registered in
    /// <see cref="_fieldsByTypeRef"/>, so a hop off an example unfolds in the
    /// module that DECLARED the aggregate — the same rule every other hop
    /// follows, rather than a second one for values that happen to be static.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<string, TypeRef>? _exampleTypes;

    /// <summary>
    /// Whether each callable this module can see wraps its result in
    /// <c>DomainOutcome&lt;T&gt;</c> — <see cref="IntentInferrer"/>'s answer,
    /// which is the emitter's own oracle for the same question
    /// (<c>FunctionEmitter.BuildReturnType</c>).
    /// <para>
    /// A MISSING key means NOT DETERMINED, and <see cref="CallResultType"/>
    /// declines rather than reporting the declared type. That distinction is the
    /// whole point (#602): a decline that answers is not a
    /// decline. Reporting the declared return type of a function whose emitted
    /// signature is a wrapper is a WRONG POSITIVE — it sets
    /// <c>SubjectIsBoolean</c>, closes the match on the literal pair, and drops
    /// a live arm from both emitted code and TRULIC2049.
    /// </para>
    /// </summary>
    [ThreadStatic]
    private static IReadOnlyDictionary<(string Module, string Function), bool>? _calleeEmits;

    /// <summary>
    /// The module that DECLARED each callable this module can see, keyed by the
    /// declaration's identity — the other half of <see cref="_calleeEmits"/>'s
    /// key, recorded where the callee index is built so the two cannot resolve
    /// by different rules.
    /// <para>
    /// Identity rather than name for the same reason <c>_aliasByTypeRef</c> uses
    /// it: the question is about THIS declaration, and a name-keyed answer is
    /// exactly what conflated a local <c>Read</c> with an unrelated module's
    /// emitting one. A declaration absent from this map has no owner and
    /// therefore no entry, which declines.
    /// </para>
    /// </summary>
    [ThreadStatic]
    private static Dictionary<FunctionDecl, string>? _calleeOwners;

    /// <summary>
    /// Variant domains visible inside a module OTHER than the one being
    /// rewritten, built on demand and cached for the rewrite. Needed because an
    /// alias chain that ENDS outside the consumer's scope must have its terminal
    /// name resolved where that link was written — the scope
    /// <see cref="AliasEntry.UltimateOwner"/> names.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<string, VariantDomainIndex>? _domainsByModule;

    [ThreadStatic]
    private static IReadOnlyDictionary<string, ModuleDecl>? _moduleLookup;

    /// <summary>The name of the module being rewritten, so a chain whose
    /// terminal link was written HERE is resolved against the index the emitter
    /// already built rather than a second one built the same way.</summary>
    [ThreadStatic]
    private static string? _rewrittenModuleName;

    /// <summary>The value names in scope where a pattern is qualified. A C#
    /// name lookup finds a local or a parameter before a type, so a union that
    /// shares a value's name is emitted by its global name there (#1127).</summary>
    [ThreadStatic]
    private static IReadOnlyDictionary<string, TypeRef>? _patternValueNames;

    /// <summary>
    /// Shape field names that an unqualified identifier inside the current
    /// transition entry should resolve to — rewritten to <c>self.&lt;field&gt;</c>
    /// so the generated transition method (which receives the shape as
    /// <c>self</c>) compiles. Null outside a transition entry.
    /// </summary>
    [ThreadStatic]
    private static HashSet<string>? _transitionFieldRefs;

    /// <summary>
    /// The function whose verify rows, with or without forall, are being
    /// rewritten, which the subject keyword <c>it</c> applies (ADR-0012). Read
    /// only to find the handling form of a <c>match it(args)</c> subject, so
    /// analysis judges the same match the emitter lowers. Null elsewhere.
    /// </summary>
    [ThreadStatic]
    private static FunctionDecl? _subjectFunction;

    /// <summary>
    /// Build a reusable module-name lookup with first-wins semantics so duplicate
    /// module names don't throw. Orchestrators that emit per-module should call
    /// this once and pass the result to <see cref="RewriteModule"/> via
    /// <c>moduleLookup</c> to avoid rebuilding on every call.
    /// </summary>
    public static IReadOnlyDictionary<string, ModuleDecl> BuildModuleLookup(IReadOnlyList<ModuleDecl> modules)
    {
        var lookup = new Dictionary<string, ModuleDecl>(modules.Count, StringComparer.Ordinal);
        foreach (var m in modules)
        {
            if (!lookup.ContainsKey(m.Name))
                lookup[m.Name] = m;
        }
        return lookup;
    }

    /// <summary>
    /// A rewrite closure with <paramref name="replacement"/> standing in for the
    /// module at <paramref name="index"/>, together with its name lookup, built
    /// in ONE pass. For a caller that must rewrite a LOWERED or SYNTHETIC module
    /// against the project it came from: the scope has to carry the stand-in
    /// (else the module being rewritten is absent from its own closure) and the
    /// lookup has to be over that same scope (else the two disagree about which
    /// declaration a name denotes).
    /// <para>
    /// It sits HERE, immediately below <see cref="BuildModuleLookup"/>, because
    /// it is the second spelling of that method's first-wins rule and the two
    /// must not drift — <c>ModuleLookupAgreementTests</c> asserts they agree
    /// key-for-key and reference-for-reference, duplicate module names and a
    /// substituted index included, so an edit to either that changes the
    /// tie-break fails rather than silently keying claims off a different tree.
    /// </para>
    /// <para>
    /// Substitution is by INDEX, not by reference or by equality. A
    /// <c>ModuleDecl</c> is a record, so <c>IndexOf</c> would match the first
    /// STRUCTURALLY equal module, and a reference test would replace every
    /// occurrence of an instance the caller happened to list twice — both change
    /// which tree a claim key is computed over, which is the one thing this
    /// path may not do.
    /// </para>
    /// </summary>
    internal static (IReadOnlyList<ModuleDecl> Scope, IReadOnlyDictionary<string, ModuleDecl> Lookup)
        BuildSubstitutedScope(IReadOnlyList<ModuleDecl> modules, int index, ModuleDecl replacement)
    {
        var scope = new List<ModuleDecl>(modules.Count);
        var lookup = new Dictionary<string, ModuleDecl>(modules.Count, StringComparer.Ordinal);
        for (var i = 0; i < modules.Count; i++)
        {
            var m = i == index ? replacement : modules[i];
            scope.Add(m);
            if (!lookup.ContainsKey(m.Name))
                lookup[m.Name] = m;
        }
        return (scope, lookup);
    }

    /// <summary>
    /// Whether each function in <paramref name="modules"/> wraps its result in
    /// <c>DomainOutcome&lt;T&gt;</c> — <see cref="IntentInferrer"/>'s answer,
    /// which is the emitter's own oracle for the same question
    /// (<c>FunctionEmitter.BuildReturnType</c>).
    /// <para>
    /// Orchestrators that rewrite a whole project should call this ONCE and pass
    /// the result to <see cref="RewriteModule"/>, exactly as they do for
    /// <see cref="BuildModuleLookup"/>. Inferring per rewrite runs a
    /// whole-project inference N times over N modules — measured at 0.7 / 4 / 40
    /// / 211 ms for 4 / 8 / 16 / 32 modules, i.e. super-linear in the module
    /// count on a fixed per-module body size (#602).
    /// </para>
    /// <para>
    /// Keyed by the DECLARING MODULE and the function name, because the emitted
    /// signature is a property of a declaration and not of a name. Keying by
    /// simple name and ORing across the project marked every same-named function
    /// as emitting the moment ONE of them did: a module calling its own
    /// non-emitting <c>Read(): Boolean</c> was told the call returns
    /// <c>DomainOutcome&lt;Boolean&gt;</c>, its exhaustive <c>true</c>/<c>false</c>
    /// match went unannotated, the emitter appended the wildcard fallback, and
    /// the local <c>Read</c> still emitted as bare <c>bool</c> — CS8510 on an
    /// analysis-clean program, with the emitting twin in a module the caller
    /// does not even import (#602).
    /// </para>
    /// <para>
    /// "Might emit" is NOT a safe decline here. A decline must return nothing,
    /// and a decline is only conservative when the declining BRANCH is. On
    /// this path neither an optimistic wrap nor an absent answer is harmless:
    /// both leave the subject unannotated, both append the fallback, and on a
    /// callee whose emitted type really is <c>bool</c> that fallback is the
    /// unreachable pattern #602 exists to remove. The answer has to be right,
    /// not merely cautious.
    /// </para>
    /// <para>
    /// Duplicate module names take the FIRST declaration, matching
    /// <see cref="BuildModuleLookup"/>; duplicate-module diagnostics elsewhere
    /// handle the error case.
    /// </para>
    /// </summary>
    public static IReadOnlyDictionary<(string Module, string Function), bool> BuildCalleeEmits(
        IReadOnlyList<ModuleDecl> modules)
    {
        var emits = new Dictionary<(string Module, string Function), bool>();
        // Built once and handed to every per-module inference below: rebuilding
        // it inside the loop is a whole-project build run once per module
        // (#602).
        var lookup = BuildModuleLookup(modules);
        foreach (var scoped in modules)
        {
            // `InferEmits` already answers only for the module's OWN
            // declarations, so this is that answer recorded against its owner
            // rather than folded into a project-wide name.
            var emitting = IntentInferrer.InferEmits(scoped, modules, lookup);
            foreach (var declared in scoped.Declarations.OfType<FunctionDecl>())
            {
                var key = (scoped.Name, declared.Name);
                if (!emits.ContainsKey(key))
                    emits[key] = emitting.ContainsKey(declared.Name);
            }
        }
        return emits;
    }

    public static ModuleDecl RewriteModule(
        ModuleDecl module,
        SymbolTable? symbols = null,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null,
        IReadOnlyDictionary<string, string>? importedFunctionClasses = null,
        IReadOnlyDictionary<(string Alias, string Function), string>? aliasQualifiedFunctionClasses = null,
        IReadOnlyDictionary<string, string>? declaringNamespaces = null,
        bool csharpEmission = false,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits = null,
        IReadOnlyDictionary<SourceLocation, BareVariantValue>? bareVariantValues = null,
        IReadOnlyDictionary<SourceLocation, string>? bareConstructions = null,
        IReadOnlyDictionary<SourceLocation, GuardedPaths.Expansion>? guardedPaths = null)
    {
        var canCacheDefault = symbols is null
            && !csharpEmission
            && importedFunctionClasses is null
            && aliasQualifiedFunctionClasses is null
            && declaringNamespaces is null
            && bareVariantValues is null
            && bareConstructions is null
            && guardedPaths is null
            && (allModules is not null || moduleLookup is null);
        if (canCacheDefault)
        {
            return PreRewriteCache.GetOrAddDefaultRewrite(module, allModules, moduleLookup, () =>
            {
                var pre = PreRewriteCache.Resolve(module, allModules, moduleLookup, calleeEmits);
                return ExecuteRewrite(
                    module, symbols: null, allModules, moduleLookup,
                    importedFunctionClasses: null, aliasQualifiedFunctionClasses: null,
                    declaringNamespaces: null, csharpEmission: false, calleeEmits,
                    pre.BareVariants, pre.BareConstructions, pre.GuardedPaths);
            });
        }

        // Resolved before this rewrite's thread state is set: the resolution
        // runs the analysis rewrite itself. The analysis path passes its own.
        IReadOnlyDictionary<SourceLocation, BareVariantValue>? bareVariants;
        IReadOnlyDictionary<SourceLocation, string>? bareConstructs;
        IReadOnlyDictionary<SourceLocation, GuardedPaths.Expansion>? guarded;
        if (symbols is null && bareVariantValues is null && bareConstructions is null && guardedPaths is null)
        {
            var pre = PreRewriteCache.Resolve(module, allModules, moduleLookup, calleeEmits);
            bareVariants = pre.BareVariants;
            bareConstructs = pre.BareConstructions;
            guarded = pre.GuardedPaths;
        }
        else
        {
            bareVariants = bareVariantValues ?? (symbols is null
                ? BareVariants.Resolve(module, allModules, moduleLookup, calleeEmits)
                : null);
            bareConstructs = bareConstructions ?? (symbols is null
                ? BareConstructions.Resolve(module, allModules, moduleLookup, calleeEmits, bareVariants)
                : null);
            guarded = guardedPaths ?? (symbols is null
                ? GuardedPaths.Resolve(module, allModules, moduleLookup, calleeEmits)
                : null);
        }
        return ExecuteRewrite(
            module, symbols, allModules, moduleLookup,
            importedFunctionClasses, aliasQualifiedFunctionClasses,
            declaringNamespaces, csharpEmission, calleeEmits,
            bareVariants, bareConstructs, guarded);
    }

    private static ModuleDecl ExecuteRewrite(
        ModuleDecl module,
        SymbolTable? symbols,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        IReadOnlyDictionary<string, string>? importedFunctionClasses,
        IReadOnlyDictionary<(string Alias, string Function), string>? aliasQualifiedFunctionClasses,
        IReadOnlyDictionary<string, string>? declaringNamespaces,
        bool csharpEmission,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        IReadOnlyDictionary<SourceLocation, BareVariantValue>? bareVariants,
        IReadOnlyDictionary<SourceLocation, string>? bareConstructs,
        IReadOnlyDictionary<SourceLocation, GuardedPaths.Expansion>? guarded)
    {
        _bareVariantValues = bareVariants;
        _bareConstructions = bareConstructs;
        _guardedPaths = guarded;
        _importedFunctionClasses = importedFunctionClasses;
        _aliasQualifiedFunctionClasses = aliasQualifiedFunctionClasses;
        _declaringNamespaces = declaringNamespaces;
        _csharpEmissionPath = csharpEmission;
        try
        {
            return RewriteModuleCore(module, symbols, allModules, moduleLookup, calleeEmits);
        }
        finally
        {
            _importedFunctionClasses = null;
            _aliasQualifiedFunctionClasses = null;
            _declaringNamespaces = null;
            _unionVariants = null;
            _variantDomains = null;
            _importBindings = null;
            _visibleModuleQualifiers = null;
            _codeGenPath = false;
            _csharpEmissionPath = false;
            _hoistedRoot = false;
            _transitionFieldRefs = null;
            _aliasBaseByName = null;
            _aliasByTypeRef = null;
            _notAliasByTypeRef = null;
            _fieldsByTypeRef = null;
            _caseBinderDomains = null;
            _exampleTypes = null;
            _calleeEmits = null;
            _calleeOwners = null;
            _domainsByModule = null;
            _moduleLookup = null;
            _rewrittenModuleName = null;
            _localFunctionClass = null;
            _localFunctionNames = null;
            _qualifyLocalCalls = false;
            _moduleAnalysis = null;
            _handlingScope = null;
            _bareVariantValues = null;
            _bareConstructions = null;
            _guardedPaths = null;
        }
    }

    private static ModuleDecl RewriteModuleCore(
        ModuleDecl module,
        SymbolTable? symbols,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits)
    {
        var analysisModules = allModules?.ToList()
            ?? moduleLookup?.Values.ToList()
            ?? [module];
        if (!analysisModules.Any(candidate => ReferenceEquals(candidate, module)))
            analysisModules.Insert(0, module);
        _moduleAnalysis = ModuleAnalysis.Build(module, analysisModules);

        // Every function this module can CALL, whatever its kind — one
        // derivation, two questions.
        //
        // Not `FunctionKind.Pure` only. Purity IS the UFCS eligibility rule,
        // and `TryRewriteUfcsCall` applies it below — but "what does this call
        // RETURN" does not care whether the callee is pure. A map admitting
        // only pure callees types a `contextual` callee as null, and an
        // unannotated subject starves all three consumers at once: the Boolean
        // annotation (CS8510), the alias `.Value` depth (CS9135) and the
        // variant qualification (CS0103). The kind filter belongs to the
        // consumer whose question it is.
        //
        // Zero-arg functions are included: they can never be UFCS *targets*
        // (`LowersUfcsCall` enforces Params.Count > 0), but TryResolveExprType
        // needs their return types so a `let x = ZeroArgFn()` binding can
        // resolve, allowing a downstream `x.OtherFn()` UFCS call to lower.
        var functionsByName = module.Declarations
            .OfType<FunctionDecl>()
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // The declaring module of every callable this index can hand back —
        // recorded HERE, beside the resolution that selects the declaration, so
        // "which `Read` did we resolve" and "does that `Read` wrap its result"
        // are answered from one place. Every insertion below registers its owner
        // in the same statement, because an unregistered declaration declines
        // and a decline is not free on this path (see `BuildCalleeEmits`).
        var functionOwners = new Dictionary<FunctionDecl, string>(FunctionDeclIdentity.Instance);
        foreach (var own in module.Declarations.OfType<FunctionDecl>())
            functionOwners[own] = module.Name;

        // Supplement with imported functions from the symbol table so that UFCS
        // lowering and return-type resolution both reach across modules
        // (semantic analysis path).
        if (symbols is not null)
        {
            foreach (var entry in symbols.AllFunctions)
            {
                if (entry.Declaration is not FunctionDecl importedFunc)
                    continue;
                // The symbol table carries the declaring module name, so this
                // path needs no instance identity with the module set.
                if (!functionOwners.ContainsKey(importedFunc))
                    functionOwners[importedFunc] = entry.ModuleName;
                if (!functionsByName.ContainsKey(entry.Name))
                    functionsByName[entry.Name] = importedFunc;
            }
        }
        else if (moduleLookup is not null || allModules is not null)
        {
            // Fallback for code-gen and test-emitter call sites that have module
            // declarations available but no symbol table.
            // Prefer a precomputed lookup (orchestrators should pass one to avoid
            // O(N²) when emitting per module). If only `allModules` is supplied,
            // build a first-wins map so duplicate module names don't throw —
            // duplicate-module diagnostics elsewhere handle the error case.
            // Through the same visibility walk as the field and alias indexes,
            // so this method has ONE answer to "what can this module see" rather
            // than one per index (#602). The module's own
            // functions are already in the map above, and first-wins keeps them
            // ahead of an imported same-named one.
            foreach (var (decl, owner) in VisibleDeclarations(module, allModules, moduleLookup))
            {
                if (ReferenceEquals(owner, module))
                    continue;
                if (decl is not FunctionDecl func)
                    continue;
                if (!functionOwners.ContainsKey(func))
                    functionOwners[func] = owner.Name;
                if (!functionsByName.ContainsKey(func.Name))
                    functionsByName[func.Name] = func;
            }
        }

        _calleeOwners = functionOwners;

        // Field lookup for member-access resolution, over shapes, entities and
        // traits (a trait-typed subject resolves its fields too).
        //
        // The module PLUS its direct imports, filters honoured — the same
        // visibility rule the variant-domain index below and the alias scope
        // apply, via the same helper, so the three cannot drift apart. It was
        // current-module-only, three lines above a comment documenting the
        // correct scope, and that is #602 itself surviving on an ordinary
        // program: a subject like `s.Enabled` where `s` is an IMPORTED shape
        // could not be typed, so the Boolean pair did not close the match.
        // Measured on the shape, entity and unfiltered-import
        // spellings; the same program with the shape declared locally is always
        // clean, so the locality of the declaration is its own axis.
        //
        // First-wins, so a local declaration shadows an imported one of the same
        // name — `ImportGraphAnalyzer`'s and `BuildModuleLookup`'s rule. A
        // program where two are BOTH visible is refused before codegen
        // (TRULIC2003 / TRULIC2082), the same reason the alias scope's
        // poison branch is defensive rather than load-bearing.
        var typeFieldsByName = new Dictionary<string, IReadOnlyList<FieldDecl>>(StringComparer.Ordinal);
        foreach (var (decl, _) in VisibleDeclarations(module, allModules, moduleLookup))
        {
            var (fieldOwner, fields) = decl switch
            {
                ShapeDecl sd => (sd.Name, (IReadOnlyList<FieldDecl>?)sd.Fields),
                EntityDecl ed => (ed.Name, ed.Fields),
                TraitDecl td => (td.Name, td.Fields),
                _ => (null, null),
            };
            if (fieldOwner is not null && fields is not null && !typeFieldsByName.ContainsKey(fieldOwner))
                typeFieldsByName[fieldOwner] = fields;
        }

        // The variant-domain owner (#613) indexes the module itself plus its
        // *direct* imports only. Imports are not transitive — a module does not
        // re-export what it imports (SymbolTable.ImportFrom binds only the
        // source module's own declarations) — and each import's type filter is
        // honored, so only actually-visible domains contribute.
        //
        // Built on BOTH paths from the SAME module set (#622), because its
        // payload half types a fact's event-payload binding and
        // its value half types a `let` bound from a variant value. Its name half
        // feeds bare-pattern qualification and is read code-gen-only (below), so
        // the match exhaustiveness analyzer keeps seeing variant names directly.
        //
        // The module set is what makes the two paths agree, so neither may build
        // this from the module alone. A UFCS call whose receiver types through an
        // IMPORTED union (`let g = Grade.Pass; g.Risky()`) must lower for the
        // analyzers exactly as it does for code gen, or TRULIC2095 fires for a
        // local union and stays silent for an imported one on the same program
        // (#622). `RewriteInputAgreementTests` holds the two paths against each
        // other on both spellings.
        var variantDomains = VariantDomains.BuildIndex(module, allModules, moduleLookup);
        _variantDomains = variantDomains;

        // Module prefixes this module may spell, read by the EXPRESSION
        // position (see the field docs).
        _visibleModuleQualifiers = ModuleQualifiers(module);

        // The name -> module map every scope question in this pass resolves
        // through, materialised ONCE. Two callers deriving the same fallback
        // from `allModules` is two chances for them to derive it differently.
        var scopeLookup = moduleLookup
            ?? (allModules is not null ? BuildModuleLookup(allModules) : null);

        // What each spellable prefix.member binds (see the field docs). Built
        // by the shared owner from exactly what SymbolTable.ImportFrom binds:
        // the implicit alias of a plain `import Probe.Lib` (`Lib`) is a
        // spelling, and selective type lists are honoured per MEMBER, so two
        // disjoint selective imports under one alias stay distinct.
        _importBindings = ImportBindings.For(module, scopeLookup);

        // The emitted-shape oracle for every callable in view. Built from the
        // module set when there is one, and from this module alone when there is
        // not (the manifest and logic-hash paths) — in which case an IMPORTED
        // callee simply has no entry, and declines. Same-named functions in
        // different modules OR together: "might emit" is the safe answer,
        // because it declines rather than claiming a bare type.
        // Precomputed by the orchestrator when there is one; otherwise inferred
        // here from whatever module set this call was given.
        _calleeEmits = calleeEmits
            ?? BuildCalleeEmits(allModules ?? moduleLookup?.Values.ToList() ?? (IReadOnlyList<ModuleDecl>)[module]);

        // The module's own functions, and the class they emit into. Read only by
        // QualifyCrossModuleCall, and only for declarations that emit outside
        // that class (see `_qualifyLocalCalls`).
        if (_csharpEmissionPath)
        {
            var localNames = new HashSet<string>(
                module.Declarations.OfType<FunctionDecl>().Select(f => f.Name), StringComparer.Ordinal);
            if (localNames.Count > 0)
            {
                _localFunctionNames = localNames;
                _localFunctionClass = EmittedTypeNames.FunctionsClass(module.Name);
            }
        }

        _codeGenPath = symbols is null;
        var everyModule = scopeLookup ?? BuildModuleLookup([module]);
        _handlingScope = everyModule;

        // Built on both paths, from the SAME module set on each (#602). The
        // Boolean-subject annotation gates
        // `MatchArmSubsumption.ClosingArmIndex`, and the analysis-path consumers
        // (TRULIC2049) read it too. Leaving the analysis path with this
        // module's own aliases only is NOT the conservative choice an
        // unresolved import looks like: the analyzers then read arms codegen
        // removes, and a diagnostic that fires only because a declaration
        // moved modules is not conservative, it is wrong.
        _aliasBaseByName = BuildVisibleAliasIndex(module, allModules, moduleLookup);

        if (symbols is null)
        {
            // The scope a chain's TERMINAL name resolves in is a module the
            // consumer may not import, so the domain lookup needs that module's
            // own index — built on demand by DomainsVisibleIn and cached for the
            // rewrite. The chain itself is already unfolded, per link in its own
            // declaring scope, by BuildVisibleAliasIndex above; nothing here
            // walks it a second time.
            _moduleLookup = everyModule;
            _domainsByModule = new Dictionary<string, VariantDomainIndex>(StringComparer.Ordinal);
            _rewrittenModuleName = module.Name;

            // Index every visible variant domain — the module itself plus its
            // *direct* imports only (imports are not transitive, and each
            // import's type filter is honored), via the single variant-domain
            // owner (#613). The owner covers unions AND errors, with the
            // EFFECTIVE error variants (with the extern
            // faults), so a match on an error-typed subject qualifies
            // its arms exactly like a union subject's.
            // Each name's cases come from the domain that owns the name here,
            // the owner ResolveVariantDomain pairs them with: an imported
            // private namesake never lends its cases to a public type.
            var unionVariants = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var domain in variantDomains.Domains)
            {
                if (!unionVariants.ContainsKey(domain.Name) && variantDomains.DomainOf(domain.Name) is { } owner)
                    unionVariants[domain.Name] = new HashSet<string>(
                        owner.EffectiveVariants.Select(v => v.Name), StringComparer.Ordinal);
            }
            _unionVariants = unionVariants;
        }

        var declarations = module.Declarations
            .Select(decl => RewriteDeclaration(decl, functionsByName, typeFieldsByName))
            .ToList();

        return module with { Declarations = declarations };
    }

    private static AstNode RewriteDeclaration(
        AstNode decl,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        // A function's body and checks emit INTO the module's functions class,
        // where a bare call already resolves; every other declaration emits into
        // a type of its own, where it does not.
        _qualifyLocalCalls = decl is not FunctionDecl;
        try
        {
            return decl switch
            {
                FunctionDecl func => RewriteFunctionDecl(func, functionsByName, typeFieldsByName),
                ShapeDecl shape => RewriteShapeDecl(shape, functionsByName, typeFieldsByName),
                EntityDecl entity => RewriteEntityDecl(entity, functionsByName, typeFieldsByName),
                UnionDecl { Transitions: { } unionTransitions } union => union with
                {
                    // A union's block has no fields in scope: the state is
                    // the whole value (#744).
                    Transitions = RewriteTransitionsBlock(
                        unionTransitions, union.Name, NewScope(), functionsByName, typeFieldsByName),
                },
                TypeAliasDecl alias => RewriteTypeAliasDecl(alias, functionsByName, typeFieldsByName),
                _ => decl,
            };
        }
        finally
        {
            _qualifyLocalCalls = false;
        }
    }

    private static Dictionary<string, TypeRef> NewScope() =>
        new(StringComparer.Ordinal);

    private static Dictionary<string, TypeRef> CopyScope(IReadOnlyDictionary<string, TypeRef> scope)
    {
        var copy = new Dictionary<string, TypeRef>(scope.Count, StringComparer.Ordinal);
        foreach (var kv in scope)
            copy[kv.Key] = kv.Value;
        return copy;
    }

    private static Dictionary<string, TypeRef> ScopeFromParams(IEnumerable<ParamDecl> parameters)
    {
        var scope = NewScope();
        foreach (var param in parameters)
            scope[param.Name] = param.Type;
        return scope;
    }

    private static FunctionDecl RewriteFunctionDecl(
        FunctionDecl func,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var paramScope = ScopeFromParams(func.Params);

        var body = func.Body is null
            ? null
            : RewriteHoistedRoot(func.Body, new Dictionary<string, TypeRef>(paramScope, StringComparer.Ordinal), functionsByName, typeFieldsByName);

        var checks = func.Checks
            .Select(c => RewriteCheckClause(c, paramScope, functionsByName, typeFieldsByName))
            .ToList();

        // A Result-returning function's verify subject is its unwrapped success
        // type (the manifest binds `__value = __result.Value`), so seed the
        // predicate scope from that type rather than the `Result` wrapper.
        var verifySubjectScope = BuildSubjectScope(ExternContracts.GetSuccessType(func), typeFieldsByName);
        List<VerifyBlock> verifyBlocks;
        List<ForallBlock> forallBlocks;
        var outerSubject = _subjectFunction;
        _subjectFunction = func;
        try
        {
            verifyBlocks = func.VerifyBlocks
                .Select(vb => RewriteVerifyBlock(vb, verifySubjectScope, functionsByName, typeFieldsByName))
                .ToList();

            forallBlocks = func.ForallBlocks
                .Select(fb => RewriteForallBlock(fb, func, functionsByName, typeFieldsByName))
                .ToList();
        }
        finally
        {
            _subjectFunction = outerSubject;
        }

        return func with
        {
            Body = body,
            Checks = checks,
            VerifyBlocks = verifyBlocks,
            ForallBlocks = forallBlocks,
        };
    }

    private static ForallBlock RewriteForallBlock(
        ForallBlock block,
        FunctionDecl enclosingFunction,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var scope = BuildBindingScope(block.Bindings, enclosingFunction);
        var where = block.Where is null
            ? null
            : RewriteExpr(block.Where, scope, functionsByName, typeFieldsByName);
        var assertions = block.Assertions
            .Select(a => RewriteVerifyAssertion(a, scope, functionsByName, typeFieldsByName))
            .ToList();
        return block with { Where = where, Assertions = assertions };
    }

    /// <summary>
    /// Forall bindings carry an optional <c>: Type</c>; when absent the
    /// binding inherits the enclosing function parameter that shares its
    /// name (per <c>ForallBinding</c> docs). The resolved scope is what
    /// UFCS lowering needs to pick a receiver type for a chained call like
    /// <c>n.Double()</c> in a forall row.
    /// </summary>
    private static Dictionary<string, TypeRef> BuildBindingScope(
        IReadOnlyList<ForallBinding> bindings, FunctionDecl enclosingFunction)
    {
        var scope = NewScope();
        foreach (var binding in bindings)
        {
            var type = ForallBindingTypes.BeforeTyping(binding, enclosingFunction);
            if (type is not null) scope[binding.Name] = type;
        }
        return scope;
    }

    /// <summary>
    /// Rewrites a verify block's assertions under <paramref name="subjectScope"/>
    /// — the field-name → type map of the verify subject. Seeding it lets UFCS
    /// lowering pick a receiver for a call on a bare subject field (e.g.
    /// <c>Amount.IsPositive()</c> -&gt; <c>IsPositive(Amount)</c>); without it the
    /// call stays a member access and the emitted manifest, after rooting to
    /// <c>__value.Amount.IsPositive()</c>, fails to compile on a primitive field.
    /// The subject is the function's result or the transition's host shape, so
    /// this is shared across both contexts.
    /// </summary>
    private static VerifyBlock RewriteVerifyBlock(
        VerifyBlock block,
        IReadOnlyDictionary<string, TypeRef> subjectScope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var assertions = block.Assertions
            .Select(a => RewriteVerifyAssertion(a, CopyScope(subjectScope), functionsByName, typeFieldsByName))
            .ToList();
        return block with { Assertions = assertions };
    }

    /// <summary>
    /// Field name -&gt; type scope for a verify subject (a shape/entity/trait
    /// return type). Empty when the type has no known fields, leaving bare
    /// identifiers unresolved exactly as before.
    /// </summary>
    private static Dictionary<string, TypeRef> BuildSubjectScope(
        TypeRef? subjectType,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var scope = NewScope();
        if (subjectType is not null && typeFieldsByName.TryGetValue(subjectType.Name, out var fields))
            foreach (var f in fields)
                scope[f.Name] = f.Type;
        // The predicate reads the subject's built-in members as fields too
        // (#1353), so `Length.Above(1)` lowers with `Length` typed.
        if (_moduleAnalysis is { } analysis)
            foreach (var member in Binding.SubjectMemberBindings.FieldTypes(subjectType, analysis))
                if (!scope.ContainsKey(member.Key))
                    scope[member.Key] = member.Value;
        return scope;
    }

    private static VerifyAssertion RewriteVerifyAssertion(
        VerifyAssertion assertion,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        // Verify assertion inputs and expectations have no named scope —
        // they're standalone expressions. UFCS lowering still applies when
        // the receiver type is statically resolvable (e.g. nested CallExpr,
        // ConstructExpr, qualified example reference). Forall
        // bodies pass a populated `scope` so UFCS calls receiving a forall
        // binding (e.g. `n.Double()`) can lower too.
        var inputs = assertion.Inputs
            .Select(i => RewriteExpr(i, scope, functionsByName, typeFieldsByName)
                with { WrittenLocation = i.WrittenLocation })
            .ToList();
        var expected = RewriteVerifyExpectation(assertion.Expected, scope, functionsByName, typeFieldsByName);
        return assertion with { Inputs = inputs, Expected = expected };
    }

    /// <summary>
    /// A row of a transitions block. Its head names the entry
    /// (<see cref="VerifyAssertion.TransitionHead"/>), not a function, so only
    /// its arguments take the call rewrite, as
    /// <c>SiblingCallQualifier.RewriteTransitionRow</c> does one stage later:
    /// a function of the entry's name, local or imported, must not claim it.
    /// </summary>
    private static VerifyAssertion RewriteTransitionRow(
        VerifyAssertion assertion,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        if (assertion.TransitionHead() is not { } head)
            return RewriteVerifyAssertion(assertion, scope, functionsByName, typeFieldsByName);
        var rest = RewriteVerifyAssertion(
            assertion with { Inputs = [.. assertion.Inputs.Skip(1)] }, scope, functionsByName, typeFieldsByName);
        var arguments = head.Arguments
            .Select(a => RewriteExpr(a, scope, functionsByName, typeFieldsByName))
            .ToList();
        return rest with { Inputs = [head with { Arguments = arguments }, .. rest.Inputs] };
    }

    /// <summary>
    /// A rejection expectation. Its HEAD names an error member, so it is
    /// exempt from call rewriting BY POSITION — the same rule
    /// <c>SiblingCallQualifier</c> and <c>ManifestEmitter</c> apply one stage
    /// later. A member whose name a visible function shares is still the
    /// member: rewriting it to that function's emitted class makes the row's
    /// owner the class, and a true claim reports Failed against a C# name the
    /// author never wrote.
    /// <para>
    /// Everything UNDER the head is an ordinary value and takes the ordinary
    /// rewrite — exactly what that rewrite covers, and no more. The shared
    /// expression-type owner determines whether a UFCS receiver fits the
    /// callee's first parameter, including a literal receiver. The same rule
    /// applies in this payload and in a body construction.
    /// </para>
    /// </summary>
    private static AstNode RewriteRejection(
        AstNode value,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        switch (value)
        {
            case IdentifierExpr or QualifiedIdentifierExpr:
                return value;

            case CallExpr { Target: IdentifierExpr or QualifiedIdentifierExpr } call:
                return call with
                {
                    Arguments = call.Arguments
                        .Select(a => RewriteExpr(a, scope, functionsByName, typeFieldsByName))
                        .ToList(),
                };

            case ConstructExpr construct:
                return construct with
                {
                    Assignments = construct.Assignments
                        .Select(a => (FieldAssignment)RewriteExpr(
                            a, scope, functionsByName, typeFieldsByName))
                        .ToList(),
                };

            default:
                return RewriteExpr(value, scope, functionsByName, typeFieldsByName);
        }
    }

    private static VerifyExpectation RewriteVerifyExpectation(
        VerifyExpectation expected,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        return expected with
        {
            EqualityValue = expected.EqualityValue is null
                ? null
                : RewriteExpr(expected.EqualityValue, scope, functionsByName, typeFieldsByName),
            PatternItems = expected.PatternItems?
                .Select(item => item.Field is not null
                    ? item with { Field = (FieldAssignment)RewriteExpr(item.Field, scope, functionsByName, typeFieldsByName) }
                    : item with { Predicate = RewriteExpr(item.Predicate!, scope, functionsByName, typeFieldsByName) })
                .ToList(),
            RejectsValue = expected.RejectsValue is null
                ? null
                : RewriteRejection(
                    expected.RejectsValue, scope, functionsByName, typeFieldsByName),
            EmitsValues = expected.EmitsValues?
                .Select(e => RewriteExpr(e, scope, functionsByName, typeFieldsByName))
                .ToList(),
        };
    }

    private static ShapeDecl RewriteShapeDecl(
        ShapeDecl shape,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        // Shape checks and transition arrow checks reference fields by bare
        // name (e.g. `check amount == Total ...`), so the field set forms
        // the implicit scope.
        var fieldScope = NewScope();
        foreach (var field in shape.Fields)
            fieldScope[field.Name] = field.Type;

        var checks = shape.Checks
            .Select(c => RewriteCheckClause(c, fieldScope, functionsByName, typeFieldsByName))
            .ToList();

        var examples = shape.Examples
            .Select(e => RewriteExampleBlock(e, functionsByName, typeFieldsByName))
            .ToList();

        var transitions = shape.Transitions is null
            ? null
            : RewriteTransitionsBlock(
                shape.Transitions, shape.Name, fieldScope, functionsByName, typeFieldsByName);

        return shape with
        {
            Checks = checks,
            Examples = examples,
            Transitions = transitions,
        };
    }

    private static EntityDecl RewriteEntityDecl(
        EntityDecl entity,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var fieldScope = NewScope();
        foreach (var field in entity.Fields)
            fieldScope[field.Name] = field.Type;

        var checks = entity.Checks
            .Select(c => RewriteCheckClause(c, fieldScope, functionsByName, typeFieldsByName))
            .ToList();

        var examples = entity.Examples
            .Select(e => RewriteExampleBlock(e, functionsByName, typeFieldsByName))
            .ToList();

        var transitions = entity.Transitions is null
            ? null
            : RewriteTransitionsBlock(
                entity.Transitions, entity.Name, fieldScope, functionsByName, typeFieldsByName);

        return entity with
        {
            Checks = checks,
            Examples = examples,
            Transitions = transitions,
        };
    }

    private static CheckClause RewriteCheckClause(
        CheckClause check,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var localScope = CopyScope(scope);
        return check with
        {
            Condition = RewriteExpr(check.Condition, localScope, functionsByName, typeFieldsByName),
            RejectsExpr = RewriteExpr(check.RejectsExpr, localScope, functionsByName, typeFieldsByName),
        };
    }

    private static ExampleBlock RewriteExampleBlock(
        ExampleBlock example,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var emptyScope = NewScope();
        var assignments = example.Assignments
            .Select(a => (FieldAssignment)RewriteExpr(a, emptyScope, functionsByName, typeFieldsByName))
            .ToList();
        return example with { Assignments = assignments };
    }

    private static TransitionsBlock RewriteTransitionsBlock(
        TransitionsBlock transitions,
        string hostTypeName,
        IReadOnlyDictionary<string, TypeRef> shapeFieldScope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        // The block's state union, which an arrow's source patterns match
        // (#744, #1241 D16): the union a union's block governs, or the
        // governed field's.
        var stateType = transitions.TargetField is { } governed
            ? shapeFieldScope.Where(field => field.Key == governed).Select(field => field.Value).FirstOrDefault()
            : transitions.WholeRecord ? null : TypeRef.Simple(hostTypeName, transitions.Location);
        var entries = transitions.Entries
            .Select(e => RewriteTransitionEntry(
                e, hostTypeName, shapeFieldScope, functionsByName, typeFieldsByName, stateType: stateType))
            .ToList();
        // A transition's verify subject is the host shape, so its fields seed
        // the predicate scope (e.g. `Amount.IsPositive()` lowers the same way
        // it does for a function verify).
        var verifyBlocks = transitions.VerifyBlocks
            .Select(vb => vb with
            {
                Assertions = vb.Assertions
                    .Select(a => RewriteTransitionRow(a, CopyScope(shapeFieldScope), functionsByName, typeFieldsByName))
                    .ToList(),
            })
            .ToList();
        // A claim row (#744) sees its bindings, which shadow a field of the
        // same name, typed as the analysis types them.
        var host = TypeRef.Simple(hostTypeName, transitions.Location);
        var forallBlocks = transitions.ForallBlocks
            .Select(block =>
            {
                var scope = CopyScope(shapeFieldScope);
                foreach (var binding in TransitionClaims.Scope(block, transitions, host).Types)
                    scope[binding.Key] = binding.Value;
                var where = block.Where is null
                    ? null
                    : RewriteExpr(block.Where, CopyScope(scope), functionsByName, typeFieldsByName);
                var assertions = block.Assertions
                    .Select(a => RewriteTransitionRow(a, CopyScope(scope), functionsByName, typeFieldsByName))
                    .ToList();
                return block with { Where = where, Assertions = assertions };
            })
            .ToList();
        // A fact (#744) reads the record as a transition does, and its
        // binding, typed by its variant.
        var handles = transitions.Handles
            .Select(group => group with
            {
                Facts = group.Facts
                    .Select(fact => RewriteFact(fact, group, hostTypeName, shapeFieldScope, functionsByName, typeFieldsByName, stateType))
                    .ToList(),
            })
            .ToList();
        var initRecord = transitions.InitRecord?
            .Select(a => (FieldAssignment)RewriteExpr(a, NewScope(), functionsByName, typeFieldsByName))
            .ToList();
        return transitions with
        {
            Entries = entries,
            VerifyBlocks = verifyBlocks,
            ForallBlocks = forallBlocks,
            Handles = handles,
            InitRecord = initRecord,
        };
    }

    private static TransitionEntry RewriteFact(
        TransitionEntry fact,
        HandlesGroup group,
        string hostTypeName,
        IReadOnlyDictionary<string, TypeRef> shapeFieldScope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName,
        TypeRef? stateType)
    {
        if (fact.Binding is not { } binding)
            return RewriteTransitionEntry(fact, hostTypeName, shapeFieldScope, functionsByName, typeFieldsByName,
                stateType: stateType, group: group);
        var bindingTypeName = $"{group.Union.Name}.Variants.{fact.Name}";
        var scope = CopyScope(shapeFieldScope);
        scope.Remove(binding);
        var bindingScope = new Dictionary<string, TypeRef>(scope, StringComparer.Ordinal)
        {
            [binding] = TypeRef.Simple(bindingTypeName),
        };
        var factTypeFields = typeFieldsByName;
        if (LookupVariantFields(group.Union.Name, fact.Name) is { } payload)
        {
            var overlay = new Dictionary<string, IReadOnlyList<FieldDecl>>(typeFieldsByName.Count + 1, StringComparer.Ordinal);
            foreach (var kv in typeFieldsByName)
                overlay[kv.Key] = kv.Value;
            overlay[bindingTypeName] = payload;
            factTypeFields = overlay;
        }
        var rewritten = RewriteTransitionEntry(fact, hostTypeName, scope, functionsByName, factTypeFields, bindingScope,
            stateType, group);
        return rewritten;
    }

    private static TransitionEntry RewriteTransitionEntry(
        TransitionEntry entry,
        string hostTypeName,
        IReadOnlyDictionary<string, TypeRef> shapeFieldScope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName,
        IReadOnlyDictionary<string, TypeRef>? locals = null,
        TypeRef? stateType = null,
        HandlesGroup? group = null)
    {
        var scope = CopyScope(locals ?? shapeFieldScope);
        foreach (var param in entry.Params)
            scope[param.Name] = param.Type;

        // Inside a transition, an unqualified shape-field reference must be
        // rewritten to `self.<field>` for code gen. Transition parameters
        // shadow fields and stay unqualified.
        var prevFieldRefs = _transitionFieldRefs;
        if (_codeGenPath)
        {
            var paramNames = new HashSet<string>(entry.Params.Select(p => p.Name), StringComparer.Ordinal);
            _transitionFieldRefs = new HashSet<string>(
                shapeFieldScope.Keys.Where(k => !paramNames.Contains(k)), StringComparer.Ordinal);

            // `self` is the receiver the line above SYNTHESIZES, so it must be
            // typeable — every consumer that resolves an expression's declared
            // type now meets `self.<field>` wherever a transition body reads a
            // field, and a receiver nothing can type resolves the whole path to
            // nothing. Seeded after the field-ref set is built, so `self` is
            // never itself treated as a field to rewrite (`self.self`).
            //
            // #602: this is the transition-shaped dual of the UFCS
            // subject. Both are a name the rewrite REPLACES with a form the
            // scope had no entry for, and in both the symptom was a match
            // subject that silently stopped resolving — there, a dropped
            // Boolean annotation; here, variant patterns emitted unqualified.
            if (!scope.ContainsKey("self"))
                scope["self"] = TypeRef.Simple(hostTypeName, entry.Location);
        }

        // A fact's head that binds by position or by field (#744, #1241 D16)
        // is a `match` arm's pattern over its group's union: qualified as one,
        // and its names in scope on each of the fact's arrows. A whole-value
        // binding keeps its own reading (RewriteFact).
        var head = entry.HeadPattern;
        var headScope = scope;
        if (group is not null && head is not null && head is not BindingPattern && TransitionPatterns.Binds(head))
        {
            var domain = TransitionDomain(group.Union, out var bound);
            headScope = ArmScope(scope, head, domain, group.Union);
            head = QualifyPayloadPattern(QualifyVariantPattern(head, domain), domain, bound);
        }
        var headShadowed = ShadowTransitionFields(entry.HeadPattern is BindingPattern || entry.HeadPattern is null ? [] : [entry.HeadPattern]);

        var arrows = entry.Arrows
            .Select(a => RewriteTransitionArrow(a, headScope, functionsByName, typeFieldsByName, stateType))
            .ToList();
        RestoreShadowedTransitionFields(headShadowed);

        var otherwise = entry.OtherwiseRejects is { } o
            ? RewriteExpr(o, CopyScope(scope), functionsByName, typeFieldsByName)
            : null;

        _transitionFieldRefs = prevFieldRefs;
        return entry with { Arrows = arrows, OtherwiseRejects = otherwise, HeadPattern = head };
    }

    /// <summary>
    /// Whether a path rooted on <paramref name="parts"/>'s head reads a field of
    /// the transition subject, so the rewrite roots it on <c>self</c>. The head
    /// must be a field that the walk has not shadowed, and the path must not be
    /// the Color Color static reading: <c>Phase.Open</c> over <c>Phase: Phase</c>
    /// names a variant, and <c>Bytes.Empty</c> over <c>Bytes: Bytes</c> the
    /// built-in value (docs/language-reference.md, "Qualified names").
    /// <see cref="Binding.ValueHeadedQualifiedNames.KeepsTheStaticReading(IReadOnlyList{string}, TypeRef?, ModuleAnalysis)"/>
    /// owns that rule for the binder and the emitter.
    /// </summary>
    private static bool RootsOnTransitionField(
        IReadOnlyList<string> parts, Dictionary<string, TypeRef> scope) =>
        _transitionFieldRefs is not null
        && _transitionFieldRefs.Contains(parts[0])
        && !(_moduleAnalysis is not null
            && Binding.ValueHeadedQualifiedNames.KeepsTheStaticReading(
                parts, scope.TryGetValue(parts[0], out var type) ? type : null, _moduleAnalysis));

    private static TransitionArrow RewriteTransitionArrow(
        TransitionArrow arrow,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName,
        TypeRef? stateType = null)
    {
        // A source that binds (#744, #1241 D16) is a `match` arm's pattern
        // over the block's state: qualified as one, and its names in scope
        // on the arrow, where they shadow a field of the same name. A source
        // list's patterns bind the same names (TRULIC2174), so its first
        // pattern that binds types them.
        var sourcePatterns = arrow.SourcePatterns;
        List<string>? shadowed = null;
        if (sourcePatterns is not null && stateType is not null && !arrow.Inherited)
        {
            var domain = TransitionDomain(stateType, out var bound);
            if (sourcePatterns.FirstOrDefault(TransitionPatterns.Binds) is { } binding)
                scope = ArmScope(CopyScope(scope), binding, domain, stateType);
            sourcePatterns = sourcePatterns
                .Select(source => source is IdentifierExpr
                    ? source
                    : QualifyPayloadPattern(QualifyVariantPattern(source, domain), domain, bound))
                .ToList();
            shadowed = ShadowTransitionFields(arrow.SourcePatterns!.Where(TransitionPatterns.Binds));
        }
        try
        {
            return RewriteArrowClauses(arrow, scope, functionsByName, typeFieldsByName, stateType) with { SourcePatterns = sourcePatterns };
        }
        finally
        {
            RestoreShadowedTransitionFields(shadowed);
        }
    }

    /// <summary>The variant domain of a union an arrow's pattern matches,
    /// and its bound type, as a <c>match</c> subject's is resolved.</summary>
    private static VariantSubjectDomain? TransitionDomain(TypeRef union, out BoundType? bound)
    {
        bound = _moduleAnalysis?.BindType(union);
        var resolved = bound is null ? null : _moduleAnalysis!.ResolveBaseType(bound);
        return resolved is not null
            ? ResolveVariantDomain(resolved)
            : ResolveVariantDomain(union, SubjectAlias.None);
    }

    private static TransitionArrow RewriteArrowClauses(
        TransitionArrow arrow,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName,
        TypeRef? stateType = null)
    {
        var guard = arrow.Guard is { } g
            ? RewriteExpr(g, CopyScope(scope), functionsByName, typeFieldsByName)
            : null;

        var checks = arrow.Checks
            .Select(c => RewriteCheckClause(c, scope, functionsByName, typeFieldsByName))
            .ToList();

        var withUpdates = arrow.WithUpdates
            .Select(w => (FieldAssignment)RewriteExpr(w, CopyScope(scope), functionsByName, typeFieldsByName))
            .ToList();

        // The target's payload takes the same rewrite as a guard and a `with`
        // value; the HEAD does not, because `TransitionEmitter.QualifyTargetVariant`
        // reads it by shape and a rewrite there changes which qualification it
        // applies (#979). A case's record literal carries its payload as field
        // values (#744, local review N5). A target that is a value entering a
        // type case (#744 with #1241, D8; Codex 4401337120) is no state's
        // head: a call of a function, bare or qualified, and an `if` or a
        // `match` take the rewrite whole, as a `with` value does, so the
        // function is called where the emitter lowers it.
        // A call through a module qualifier (`Cards.Deal(n)`) is a function's
        // when its last segment names no state of a known domain. Every
        // other form that is no state's spelling (a call through a receiver,
        // `n.ToCard()`, an arithmetic, an index, a member read; Codex
        // 4406570139 sweep) is a value too, and takes the rewrite whole.
        // Which call builds a state is TransitionTargets.ConstructsState's
        // answer, the Typer's too: a bare head naming a state builds it
        // whatever function shares the name, and a call through a module's
        // qualifier is the function's whatever state its last segment
        // names (Codex 4408041126).
        var states = stateType is null ? null : TransitionDomain(stateType, out _)?.Variants;
        bool Builds(CallExpr call) =>
            states is not null
            && TransitionTargets.ConstructsState(call, states.Contains, _visibleModuleQualifiers ?? []);
        var target = arrow.Inherited ? arrow.TargetVariant : arrow.TargetVariant switch
        {
            CallExpr { Target: IdentifierExpr head } value
                when functionsByName.ContainsKey(head.Name) && !Builds(value) =>
                RewriteExpr(value, CopyScope(scope), functionsByName, typeFieldsByName),
            CallExpr { Target: QualifiedIdentifierExpr } value
                when states is not null && !Builds(value) =>
                RewriteExpr(value, CopyScope(scope), functionsByName, typeFieldsByName),
            CallExpr { Target: not (IdentifierExpr or QualifiedIdentifierExpr) } value =>
                RewriteExpr(value, CopyScope(scope), functionsByName, typeFieldsByName),
            CallExpr call => call with
            {
                Arguments = call.Arguments
                    .Select(a => RewriteExpr(a, CopyScope(scope), functionsByName, typeFieldsByName))
                    .ToList(),
            },
            ConstructExpr construct => construct with
            {
                Assignments = construct.Assignments
                    .Select(a => (FieldAssignment)RewriteExpr(a, CopyScope(scope), functionsByName, typeFieldsByName))
                    .ToList(),
            },
            IdentifierExpr or QualifiedIdentifierExpr or null => arrow.TargetVariant,
            var value => RewriteExpr(value, CopyScope(scope), functionsByName, typeFieldsByName),
        };

        return arrow with { TargetVariant = target, Guard = guard, Checks = checks, WithUpdates = withUpdates };
    }



    /// <summary>A block the emitter lowers through <c>EmitBlock</c>; see
    /// <see cref="_hoistedRoot"/>.</summary>
    private static Block RewriteHoistedRoot(
        Block block,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var outer = _hoistedRoot;
        _hoistedRoot = true;
        try
        {
            return RewriteBlock(block, scope, functionsByName, typeFieldsByName);
        }
        finally
        {
            _hoistedRoot = outer;
        }
    }

    /// <summary>
    /// The declared payload fields of <paramref name="variantName"/> in
    /// <paramref name="unionName"/>, or null when the union or the variant is
    /// not visible. The name is looked up in the variant-domain index as
    /// written.
    /// </summary>
    private static IReadOnlyList<FieldDecl>? LookupVariantFields(string unionName, string variantName)
        => _variantDomains?.DomainOf(unionName)?.PayloadOf(variantName);

    /// <summary>
    /// A refined alias's <c>check</c> clauses range over the implicit subject
    /// <c>value</c>, typed by the alias's base — the same scope
    /// <c>TransitionAnalyzer.CheckGovernedFieldWrites</c> and
    /// <c>CodeRootEnumerator</c> already bind. Leaving it empty was the same
    /// defect as #595's: over a union-based alias a bare
    /// variant pattern in <c>check match value { … }</c> had no subject type to
    /// qualify against and emitted an unqualified name (CS0103).
    /// </summary>
    private static TypeAliasDecl RewriteTypeAliasDecl(
        TypeAliasDecl alias,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var scope = NewScope();
        scope["value"] = alias.BaseType;
        var checks = alias.Checks
            .Select(c => RewriteCheckClause(c, scope, functionsByName, typeFieldsByName))
            .ToList();
        var verifyBlocks = alias.VerifyBlocks
            .Select(v => RewriteVerifyBlock(v, NewScope(), functionsByName, typeFieldsByName))
            .ToList();
        return alias with { Checks = checks, VerifyBlocks = verifyBlocks };
    }

    private static Block RewriteBlock(
        Block block,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var statements = new List<AstNode>(block.Statements.Count);
        foreach (var statement in block.Statements)
            statements.Add(RewriteStatement(statement, scope, functionsByName, typeFieldsByName));

        var trailingExpr = block.TrailingExpr is null
            ? null
            : RewriteExpr(block.TrailingExpr, scope, functionsByName, typeFieldsByName);

        return block with { Statements = statements, TrailingExpr = trailingExpr };
    }

    private static AstNode RewriteStatement(
        AstNode statement,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        switch (statement)
        {
            case LetStatement let:
            {
                var value = RewriteExpr(let.Value, scope, functionsByName, typeFieldsByName);
                var rewritten = let with { Value = value };
                var inferredType = let.TypeAnnotation
                    ?? TryResolveExprType(value, scope, functionsByName, typeFieldsByName)
                    ?? ModuleQualifiedVariantType(value, scope);
                if (inferredType is not null)
                    scope[let.Name] = inferredType;
                return rewritten;
            }
            case ReturnStatement ret:
                return ret with { Value = RewriteExpr(ret.Value, scope, functionsByName, typeFieldsByName) };
            case RejectStatement reject:
                return reject with { Error = RewriteExpr(reject.Error, scope, functionsByName, typeFieldsByName) };
            case EmitStatement emit:
                return emit with { Event = RewriteExpr(emit.Event, scope, functionsByName, typeFieldsByName) };
            case ExprStatement expr:
                return expr with { Expression = RewriteExpr(expr.Expression, scope, functionsByName, typeFieldsByName) };
            case IfStatement ifs:
                return ifs with
                {
                    Condition = RewriteExpr(ifs.Condition, scope, functionsByName, typeFieldsByName),
                    ThenBlock = RewriteBlock(ifs.ThenBlock, CopyScope(scope), functionsByName, typeFieldsByName),
                    ElseBlock = ifs.ElseBlock is null
                        ? null
                        : RewriteBlock(ifs.ElseBlock, CopyScope(scope), functionsByName, typeFieldsByName),
                };
            default:
                return statement;
        }
    }

    private static AstNode RewriteExpr(
        AstNode expr,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        switch (expr)
        {
            // A member of a guarded `Option` reads its payload's member
            // (#1360): the path takes the `Value` it reads through.
            case QualifiedIdentifierExpr guardedPath
                when _guardedPaths is { Count: > 0 } guarded
                     && guarded.TryGetValue(guardedPath.Location, out var expansion)
                     && expansion.Apply(guardedPath) is { } expanded:
                return RewriteExpr(expanded, scope, functionsByName, typeFieldsByName);
            // The access spans the name it replaces, so a reader of the typed
            // table reaches the name's entry at its place (TypedModule's
            // SiteKey); the synthesized `self` keeps no end.
            case IdentifierExpr fieldId
                when _transitionFieldRefs is not null && _transitionFieldRefs.Contains(fieldId.Name):
                return new MemberAccessExpr(
                    new IdentifierExpr("self", fieldId.Location), fieldId.Name, fieldId.Location) { End = fieldId.End };

            // The same rewrite for a DOTTED path whose head is a subject field.
            // A capitalized head parses as a `QualifiedIdentifierExpr` rather
            // than a member-access chain — the parser branches on casing, not on
            // meaning — and this walk had no case for that node at all, so it
            // fell through unchanged and the head was emitted verbatim into the
            // transitions class, which has no such name (CS0103, #652).
            //
            // The rewrite reached a dotted path only through the qualified-call
            // branch below, and only when `TryRewriteUfcsCall` SUCCEEDED. That
            // is a lowering-eligibility test standing in for a scoping
            // question: the branch refuses reserved intrinsic names, and never
            // fires at all for a path that is not a call target. Measured on
            // analysis-clean
            // programs, all four spellings emitted CS0103 — `Info.N` in a `with`
            // value, `Info.N > 0` in a guard, `Info.Flags.contains(1)`, and
            // `Tags.contains(1)` at depth one — while the bare `Count` beside
            // them was correct. Only the last two were reported.
            //
            // The head decides, exactly as everywhere else in this file: a name
            // bound in the transition's field scope makes the path a member
            // path, except in the Color Color form (`RootsOnTransitionField`).
            // `SelfFieldNormalizer`, which performs the INVERSE rewrite,
            // has handled both node shapes since it was written; this walk is
            // the side that was asymmetric.
            case QualifiedIdentifierExpr fieldPath
                when fieldPath.Parts.Count >= 2 && RootsOnTransitionField(fieldPath.Parts, scope):
            {
                AstNode path = new MemberAccessExpr(
                    new IdentifierExpr("self", fieldPath.Location),
                    fieldPath.Parts[0],
                    fieldPath.Location);
                for (var i = 1; i < fieldPath.Parts.Count; i++)
                    path = new MemberAccessExpr(path, fieldPath.Parts[i], fieldPath.Location);
                return path;
            }

            case IdentifierExpr bareVariant when BareVariantUnion(bareVariant) is { } bareUnion:
                return new QualifiedIdentifierExpr(
                    [EmittedUnionName(bareUnion.Name, bareUnion.DeclaringModule), bareVariant.Name],
                    bareVariant.Location) { End = bareVariant.End, QualifiesABareName = true };

            // A Color Color variant under a value of its union's name: C# reads
            // the head as the value, so the union is named by its global name.
            case QualifiedIdentifierExpr colorColor
                when ColorColorVariantOwner(colorColor.Parts, scope) is { } owner:
                return new QualifiedIdentifierExpr(
                    [owner, .. colorColor.Parts.Skip(1)], colorColor.Location) { End = colorColor.End };

            case QualifiedIdentifierExpr aliasVariant
                when AliasVariantValue(aliasVariant.Parts, scope) is { } domain:
                return new QualifiedIdentifierExpr(
                    [EmittedUnionName(domain.UnionName, domain.DeclaringModule), aliasVariant.Parts[1]],
                    aliasVariant.Location) { End = aliasVariant.End };

            case CallExpr call:
            {
                var target = call.Target is QualifiedIdentifierExpr aliasCall
                             && AliasVariantValue(aliasCall.Parts, scope) is { } aliasDomain
                    ? new QualifiedIdentifierExpr(
                        [EmittedUnionName(aliasDomain.UnionName, aliasDomain.DeclaringModule), aliasCall.Parts[1]],
                        aliasCall.Location) { End = aliasCall.End }
                    : RewriteExpr(call.Target, scope, functionsByName, typeFieldsByName);
                // The types this call's callback parameters take, read off the
                // one owner of "what does this intrinsic hand its lambda".
                // Empty when the call is not a collection operation, when the
                // receiver does not resolve, or when the argument is not the
                // callback.
                var callback = CallbackParameterTypes(call, scope, functionsByName, typeFieldsByName);
                var arguments = call.Arguments
                    .Select((arg, index) => arg is LambdaExpr lambdaArg && index == callback.Index
                        ? RewriteCallbackLambda(
                            lambdaArg, callback.Parameters, scope, functionsByName, typeFieldsByName)
                        : RewriteExpr(arg, scope, functionsByName, typeFieldsByName))
                    .ToList();

                if (target is MemberAccessExpr memberAccess &&
                    TryRewriteUfcsCall(call, memberAccess, arguments, scope, functionsByName, typeFieldsByName, out var rewrittenCall))
                {
                    return rewrittenCall is CallExpr ufcsCall ? QualifyCrossModuleCall(ufcsCall, scope) : rewrittenCall;
                }

                // A bare-identifier receiver parses as a qualified call target
                // (`Amount.IsPositive()` -> CallExpr(QualifiedIdentifierExpr)),
                // not a member access. Treat a two-part target whose head is a
                // scoped value as the same UFCS form; the receiver-type guard in
                // TryRewriteUfcsCall keeps module/type qualifiers (whose head is
                // not a value) from lowering.
                // Any DEPTH of receiver path, not just one segment: `Info.Amount.Big()`
                // is the same UFCS form as `Amount.Big()` with a longer path, and
                // pinning the branch to two parts left the deeper spelling with
                // neither the UFCS lowering nor the `self` rewrite — it emitted the
                // bare head (`Info`) into the transitions class (CS0103). Path
                // DEPTH is an axis of this rewrite; the receiver-type guard in
                // TryRewriteUfcsCall is what separates a value path from a module
                // or type qualifier, and it does that at any length.
                // A call on a Color Color value that a static member also
                // answers keeps its written spelling; TRULIC2130 refuses it.
                if (target is QualifiedIdentifierExpr { Parts.Count: >= 2 } qualifiedTarget
                    && (_moduleAnalysis is null
                        || ColorColorCalls.TwoReadings(
                            qualifiedTarget,
                            scope.TryGetValue(qualifiedTarget.Parts[0], out var headType) ? headType : null,
                            _moduleAnalysis) == ColorColorCalls.StaticMember.None))
                {
                    // The receiver is TYPED from the raw identifier path — scope is
                    // keyed by the source name — but EMITTED through the
                    // expression walk. Inside a transition an unqualified shape
                    // field must reach the generated method's `self`, and
                    // lowering `V.BigEnough()` straight to `BigEnough(V)`
                    // skipped that rewrite, emitting a receiver the transitions
                    // class has no name for (CS0103). The member-access spelling
                    // never had this hole: its receiver arrives already
                    // rewritten.
                    // A receiver rooted at a declared example, bare or through an
                    // import qualifier (`L.Holder.Sample.Name`), stays one dotted
                    // path: its head names a type, not a value (#1138).
                    var prefix = qualifiedTarget.Parts.Take(qualifiedTarget.Parts.Count - 1).ToList();
                    AstNode receiver = !scope.ContainsKey(prefix[0])
                                       && _moduleAnalysis?.ExampleRoot(prefix) is not null
                        ? new QualifiedIdentifierExpr(prefix, qualifiedTarget.Location)
                        : new IdentifierExpr(qualifiedTarget.Parts[0], qualifiedTarget.Location);
                    if (receiver is IdentifierExpr)
                    {
                        for (var i = 1; i < qualifiedTarget.Parts.Count - 1; i++)
                            receiver = new MemberAccessExpr(receiver, qualifiedTarget.Parts[i], qualifiedTarget.Location);
                    }

                    if (TryRewriteUfcsCall(
                            call,
                            new MemberAccessExpr(receiver, qualifiedTarget.Parts[^1], qualifiedTarget.Location),
                            arguments, scope, functionsByName, typeFieldsByName, out var qualifiedUfcs))
                    {
                        if (qualifiedUfcs is not CallExpr qufcsCall)
                            return qualifiedUfcs;
                        var loweredArguments = new List<AstNode>(qufcsCall.Arguments);
                        loweredArguments[0] = RewriteExpr(receiver, scope, functionsByName, typeFieldsByName);
                        return QualifyCrossModuleCall(qufcsCall with { Arguments = loweredArguments }, scope);
                    }
                }

                return QualifyCrossModuleCall(call with { Target = target, Arguments = arguments }, scope);
            }
            case MemberAccessExpr member:
                return member with { Object = RewriteExpr(member.Object, scope, functionsByName, typeFieldsByName) };
            case IndexExpr index:
                return index with
                {
                    Collection = RewriteExpr(index.Collection, scope, functionsByName, typeFieldsByName),
                    Index = RewriteExpr(index.Index, scope, functionsByName, typeFieldsByName),
                };
            case BinaryExpr binary:
            {
                var left = RewriteExpr(binary.Left, scope, functionsByName, typeFieldsByName);
                var right = RewriteExpr(binary.Right, scope, functionsByName, typeFieldsByName);
                (left, right) = UnwrapAliasComparisonOperands(
                    binary, left, right, scope, functionsByName, typeFieldsByName);
                return binary with { Left = left, Right = right };
            }
            case UnaryExpr unary:
                return unary with { Operand = RewriteExpr(unary.Operand, scope, functionsByName, typeFieldsByName) };
            case WithExpr withExpr:
                return withExpr with
                {
                    Base = RewriteExpr(withExpr.Base, scope, functionsByName, typeFieldsByName),
                    Assignments = withExpr.Assignments
                        .Select(a => RewriteExpr(a, scope, functionsByName, typeFieldsByName))
                        .ToList(),
                };
            case FieldAssignment field:
                return field with { Value = RewriteExpr(field.Value, scope, functionsByName, typeFieldsByName) };
            case IndexedFieldAssignment indexed:
                return indexed with
                {
                    Segments = indexed.Segments
                        .Select(segment => segment.Index is null
                            ? segment
                            : segment with { Index = RewriteExpr(segment.Index, scope, functionsByName, typeFieldsByName) })
                        .ToList(),
                    Value = RewriteExpr(indexed.Value, scope, functionsByName, typeFieldsByName),
                };
            case SomeExpr some:
                return some with { Value = RewriteExpr(some.Value, scope, functionsByName, typeFieldsByName) };
            case IfExpr ifExpr:
                return ifExpr with
                {
                    Condition = RewriteExpr(ifExpr.Condition, scope, functionsByName, typeFieldsByName),
                    ThenBranch = RewriteExpr(ifExpr.ThenBranch, scope, functionsByName, typeFieldsByName),
                    ElseBranch = RewriteExpr(ifExpr.ElseBranch, scope, functionsByName, typeFieldsByName),
                };
            case MatchExpr match:
            {
                // Lower FIRST, then type the lowered subject — never
                // `match.Subject` (#602). A UFCS call (`s.Read()`)
                // parses as a CallExpr with a MemberAccessExpr target, which
                // TryResolveExprType cannot type; its lowered form (`Read(s)`)
                // resolves to the function's return type. Typing pre-lowering
                // left the subject untyped and silently starved all THREE
                // consumers below — the Boolean annotation (CS8510), the alias
                // `.Value` depth (CS9135) and the variant qualification
                // (CS0103) — on a spelling the analysis accepts. The two other
                // typing sites in this file (`LetStatement`,
                // `UnwrapAliasComparisonOperands`) already read the lowered
                // node; this was the one that did not.
                var subject = RewriteExpr(match.Subject, scope, functionsByName, typeFieldsByName);
                var modeledSubject = ResolveOwnedResult(subject, scope);
                var ownedSubject = modeledSubject;
                if (!modeledSubject.IsAuthoritative)
                    ownedSubject = ResolveOwnedType(subject, scope);
                var subjectBoundType = ownedSubject.Type;
                var subjectType = ownedSubject.IsAuthoritative
                    ? subjectBoundType?.Type
                    : TryResolveExprType(subject, scope, functionsByName, typeFieldsByName);
                var subjectResolution = subjectBoundType is null
                    ? null
                    : _moduleAnalysis?.ResolveBaseType(subjectBoundType);
                var legacySubject = !modeledSubject.IsAuthoritative
                                    && subjectResolution is null;
                if (legacySubject && subjectType is null)
                {
                    subjectType = TryResolveExprType(
                        subject, scope, functionsByName, typeFieldsByName);
                }
                var subjectAlias = legacySubject
                    ? SubjectAliasEntry(subjectType)
                    : SubjectAlias.None;
                // A subject typed by an ALIAS over a union denotes that union's
                // variants (#620): the alias renames the union, so `Draft` is
                // as much a pattern of `type SA: Status` as it is of `Status`.
                var domain = subjectResolution is not null
                    ? ResolveVariantDomain(subjectResolution)
                    : legacySubject
                        ? ResolveVariantDomain(subjectType, subjectAlias)
                        : null;
                // A call into another module returns a union that module
                // declares, and a selective import may hide it here: read it
                // where the callee was written, as a `let` of the call is.
                // Only for C#, which emits the owner with its namespace: other
                // consumers read a bare owner, which a same-named union of
                // this module would answer.
                // A case binder's occurrence names its union's case: its
                // arms are that union's (#744).
                if (domain is null && _caseBinderDomains is not null
                    && subject is IdentifierExpr named && scope.TryGetValue(named.Name, out var binderType)
                    && _caseBinderDomains.TryGetValue(binderType, out var binderDomain))
                    domain = binderDomain;
                if (_codeGenPath)
                    domain ??= CalleeResultDomain(subject, scope, functionsByName);
                // A rejecting call is the handling form: its arms name the
                // kinds of the error union and a binding arm takes the value.
                var handling = HandlingFormOfSubject(subject, scope, functionsByName, out var handledErrors);
                // An arm of the success value is qualified as it would be
                // over a subject of the success type (§4.2, the handling form).
                BoundType? successBound = null;
                VariantSubjectDomain? successDomain = null;
                if (handling is not null)
                {
                    successBound = subjectBoundType is
                    {
                        Identity: BoundTypeIdentity.BuiltIn { Name: "Result" },
                        TypeArguments: [var successArgument, _],
                    }
                        ? successArgument
                        : subjectBoundType ?? _moduleAnalysis?.BindType(handling.Success);
                    successDomain = (successBound is null
                            ? null
                            : ResolveVariantDomain(_moduleAnalysis?.ResolveBaseType(successBound)))
                        ?? domain;
                    domain = handledErrors;
                    // A literal or comparison arm tests the primitive the
                    // success alias wraps, as over an alias-typed subject.
                    if (SubjectAliasEntry(handling.Success).Entry is { Depth: > 0 } successAlias)
                        handling = handling with { SuccessAliasHops = successAlias.Depth };
                }
                var outerPatternValueNames = _patternValueNames;
                var arms = match.Arms
                    .Select(arm =>
                    {
                        // The arm's own bindings shadow the host shape's
                        // fields across BOTH the guard and the body — a
                        // guard reads the payload the pattern bound just as
                        // the body does.
                        // Over the handling form a bare binding takes the
                        // success value, and shadows a field of its name too.
                        var shadowed = ShadowTransitionFields(
                            [arm.Pattern], RejectionSites.ValueBinding(handling, arm.Pattern)?.Name);
                        // The pattern's payload bindings enter the guard/body
                        // scope, typed from the subject's variant domain (#664)
                        // — this is what lets a NESTED match over a payload
                        // binding resolve its own union and qualify its arms,
                        // and what lets a nested `match` INSIDE an arm body
                        // type its own subject (`Set(enabled) => match enabled
                        // { … }`, #602). An unresolvable
                        // binding is bound to the opaque sentinel, never left
                        // bound to an outer (shadowed) type.
                        var subjectBound = subjectBoundType
                            ?? (subjectType is { } typed ? _moduleAnalysis?.BindType(typed) : null);
                        var pattern = arm.Pattern;
                        var armDomain = domain;
                        var armSubjectType = subjectType;
                        if (handling is not null && RejectionSites.IsValueArm(handling, pattern, _moduleAnalysis))
                        {
                            armDomain = successDomain;
                            armSubjectType = handling.Success;
                            subjectBound = successBound;
                        }
                        var armScope = ArmScope(scope, pattern, armDomain, armSubjectType);
                        if (RejectionSites.ValueBinding(handling, pattern) is { } valueBinding)
                        {
                            armScope = CopyScope(scope);
                            armScope[valueBinding.Name] = handling!.Success;
                        }
                        try
                        {
                            _patternValueNames = scope;
                            var qualifiedPattern = QualifyPayloadPattern(
                                QualifyVariantPattern(pattern, armDomain), armDomain, subjectBound);
                            _patternValueNames = outerPatternValueNames;
                            return arm with
                            {
                                Pattern = qualifiedPattern,
                                Guard = arm.Guard is null ? null : RewriteExpr(arm.Guard, armScope, functionsByName, typeFieldsByName),
                                Body = RewriteExpr(arm.Body, armScope, functionsByName, typeFieldsByName),
                            };
                        }
                        finally
                        {
                            _patternValueNames = outerPatternValueNames;
                            RestoreShadowedTransitionFields(shadowed);
                        }
                    })
                    .ToList();
                // A name at the top binds the subject as its type states
                // (#1241, D16), so the subject is not unwrapped to the value an
                // alias holds: each other arm reads through the alias's
                // `Value` instead, as a payload field typed by an alias does.
                var bindsAlias = _codeGenPath && handling is null
                    && subjectResolution is { AliasHops: > 0 } aliased
                    && arms.Any(arm => HoldsTheWholeValue(arm.Pattern));
                if (bindsAlias)
                    arms = arms
                        .Select(arm => HoldsTheWholeValue(arm.Pattern)
                                       || Binding.ExpressionTypes.IsWildcard(arm.Pattern)
                            ? arm
                            : arm with { Pattern = ThroughAliasValue(arm.Pattern, subjectResolution!) })
                        .ToList();
                var declaredSubject = subjectBoundType
                    ?? (subjectType is { } typedSubject ? _moduleAnalysis?.BindType(typedSubject) : null);
                var emittedSubjectResolution = subjectResolution
                    ?? (declaredSubject is null ? null : _moduleAnalysis?.ResolveBaseType(declaredSubject));
                var emittedSubjectType = bindsAlias
                    ? declaredSubject
                    : emittedSubjectResolution?.Base ?? declaredSubject;
                var aggregateAliasHops = _codeGenPath && handling is null && !bindsAlias
                    && emittedSubjectResolution is { AliasHops: > 0, Base: var aggregate }
                    && _moduleAnalysis?.IsRecord(aggregate) == true
                    && arms.Any(arm => ExpressionTypes.CaseOf(arm.Pattern) is ConstructExpr)
                        ? emittedSubjectResolution.AliasHops : 0;
                if (subject is CallExpr && emittedSubjectType is
                    {
                        Identity: BoundTypeIdentity.BuiltIn { Name: "Result" },
                        TypeArguments: [var success, _],
                    })
                {
                    emittedSubjectType = success;
                }
                return match with
                {
                    // #602: the pass that resolved the subject records Boolean
                    // for semantic coverage and the exact direct-switch form.
                    SubjectIsBoolean = subjectResolution is not null
                        ? subjectResolution?.Base is
                            {
                                Identity: BoundTypeIdentity.BuiltIn { Name: "Boolean" },
                                TypeArguments.Count: 0,
                            }
                        : legacySubject && subjectType is not null
                          && ResolvesToBoolean(subjectType, subjectAlias.Entry),
                    SubjectIsScalar = handling is null && subjectResolution?.Base is { } subjectBase
                        && _moduleAnalysis is { } scalarAnalysis
                        && ScalarMemberPatterns.ScalarOf(subjectBase, scalarAnalysis) is not null,
                    CoverageDomain = handling is null
                        && subjectResolution?.Base is { } coverageBase
                        && _moduleAnalysis is { } coverageAnalysis
                            ? TransitionAnalyzer.CoverageDomainOf(coverageBase, coverageAnalysis)
                            : null,
                    EmissionSubjectType = handling is null ? emittedSubjectType : null,
                    EmissionSubjectAliasHops = aggregateAliasHops,
                    Handling = handling,
                    Subject = handling is not null || bindsAlias || aggregateAliasHops > 0
                        ? subject : MaybeUnwrapMatchSubject(
                            match, subject, subjectType, subjectAlias.Entry,
                            subjectResolution?.AliasHops, domain, arms,
                            optionAliasHops: subjectResolution is
                            {
                                AliasHops: > 0 and var optionHops,
                                Base.Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                            }
                                ? optionHops
                                : subjectAlias.Entry is { UltimateBase.Name: "Option" } optionEntry
                                    ? optionEntry.Depth
                                    : 0),
                    Arms = arms,
                };
            }
            case TableExpr table:
            {
                // A bare variant name in a table row (e.g. `Refused` in a
                // column whose input is a union) needs the same
                // `Union.Variants.Name` qualification a match arm gets —
                // resolved per column, since each input var has its own type.
                // An alias-typed column resolves through its chain to the union
                // it renames (#620), exactly as a match subject does. The
                // column's own `.Value` unwrap is already unconditional in
                // RewriteTableInputVar, so only the qualification was missing.
                var columnTypes = table.InputVars
                    .Select(v => TryResolveExprType(v, scope, functionsByName, typeFieldsByName))
                    .ToList();
                var columns = table.InputVars
                    .Select((v, i) => ColumnDomain(v, columnTypes[i], scope))
                    .ToList();
                var columnBounds = columnTypes
                    .Select(t => t is null ? null : _moduleAnalysis?.BindType(t))
                    .ToList();
                // A column a row binds at the top keeps the type it states, as a
                // match subject does (#1241, D16): it is not unwrapped to the
                // value an alias holds, and each other row's pattern in it reads
                // through the alias's `Value`.
                var boundAliases = table.InputVars
                    .Select((_, i) => _codeGenPath
                        && i < columnBounds.Count && columnBounds[i] is { } bound
                        && _moduleAnalysis?.ResolveBaseType(bound) is { AliasHops: > 0 } aliased
                        && table.Rows.Any(row => i < row.Patterns.Count
                                                 && HoldsTheWholeValue(row.Patterns[i]))
                            ? aliased
                            : null)
                    .ToList();
                var inputs = table.InputVars
                    .Select((v, i) => boundAliases[i] is null ? RewriteTableInputVar(v, scope) : (Var: v, Hops: 0))
                    .ToList();
                return table with
                {
                    InputVars = inputs.Select(input => input.Var).ToList(),
                    EmissionColumnTypes = inputs
                        .Select((input, i) => (object?)(input.Hops > 0 && columnBounds[i] is { } bound
                            && _moduleAnalysis?.ResolveBaseType(bound) is { } resolved
                                ? resolved.AliasPath[Math.Min(input.Hops, resolved.AliasHops)]
                                : null))
                        .ToList(),
                    ColumnCoverageDomains = columnBounds
                        .Select(bound => (object?)(bound is not null && _moduleAnalysis is { } coverageAnalysis
                            ? TransitionAnalyzer.CoverageDomainOf(bound, coverageAnalysis)
                            : null))
                        .ToList(),
                    Rows = table.Rows
                        .Select(row =>
                        {
                            // Every column's bindings are in scope for the row
                            // RESULT, so they shadow the host shape's fields
                            // across the whole row — including the patterns
                            // themselves, since an unqualified pattern falls
                            // through to the expression walk below.
                            var shadowed = ShadowTransitionFields(row.Patterns);
                            // Each column pattern's payload bindings enter the
                            // row RESULT's scope, typed from that column's own
                            // domain (#664) — folded left-to-right so a name
                            // repeated across columns takes its LAST column's
                            // type, matching the emitted single-tuple pattern.
                            var rowPatterns = row.Patterns;
                            var rowScope = scope;
                            for (var i = 0; i < rowPatterns.Count; i++)
                                rowScope = ArmScope(
                                    rowScope, rowPatterns[i], i < columns.Count ? columns[i] : null);
                            try
                            {
                                return row with
                                {
                                    Patterns = rowPatterns
                                        .Select((p, i) =>
                                        {
                                            var outer = _patternValueNames;
                                            _patternValueNames = scope;
                                            AstNode qualified;
                                            try
                                            {
                                                qualified = i < columns.Count
                                                    ? QualifyPayloadPattern(
                                                        QualifyVariantPattern(p, columns[i]), columns[i], columnBounds[i])
                                                    : p;
                                            }
                                            finally
                                            {
                                                _patternValueNames = outer;
                                            }
                                            var rewritten = ReferenceEquals(qualified, p)
                                                ? RewriteExpr(p, rowScope, functionsByName, typeFieldsByName)
                                                : qualified;
                                            return i < boundAliases.Count && boundAliases[i] is { } alias
                                                   && !HoldsTheWholeValue(p)
                                                   && !Binding.ExpressionTypes.IsWildcard(p)
                                                ? ThroughAliasValue(rewritten, alias)
                                                : rewritten;
                                        })
                                        .ToList(),
                                    Result = RewriteExpr(row.Result, rowScope, functionsByName, typeFieldsByName),
                                };
                            }
                            finally
                            {
                                RestoreShadowedTransitionFields(shadowed);
                            }
                        })
                        .ToList(),
                };
            }
            case ListExpr list:
                return list with { Elements = list.Elements.Select(e => RewriteExpr(e, scope, functionsByName, typeFieldsByName)).ToList() };
            case ConstructExpr { Bare: true, Type.Name.Length: 0 } bare
                when _bareConstructions is not null && _bareConstructions.TryGetValue(bare.Location, out var named):
                return RewriteExpr(
                    bare with { Type = bare.Type with { Name = named } }, scope, functionsByName, typeFieldsByName);
            case ConstructExpr construct
                when HiddenVariantConstruction(construct) is { } positional:
                return RewriteExpr(positional, scope, functionsByName, typeFieldsByName);
            case ConstructExpr construct:
                var typeParts = construct.Type.Name.Split('.');
                var aliasVariantDomain = AliasVariantValue(typeParts, scope);
                // A generic union an import list hides is left bare on the code-gen
                // path: its global name carries no instance, which the emitter
                // reads from the typing pass (EmitConstruct).
                var bareConstructUnion = BareVariantUnion(construct) is { } constructUnion
                    && !(_codeGenPath && constructUnion.TypeParameters.Count > 0
                         && HiddenHere(constructUnion.Name, constructUnion.DeclaringModule))
                    ? constructUnion
                    : null;
                return construct with
                {
                    // A rejection head is written as its author could write
                    // it, `E.Range { … }`: the contract rules read the owner
                    // from the spelling.
                    Type = bareConstructUnion is not null && IsBareRejectionHead(construct)
                        ? construct.Type with
                        {
                            Name = $"{EmittedUnionName(bareConstructUnion.Name, bareConstructUnion.DeclaringModule)}.{construct.Type.Name}",
                        }
                        : bareConstructUnion is not null
                        ? construct.Type with
                        {
                            Name = $"{EmittedUnionName(bareConstructUnion.Name, bareConstructUnion.DeclaringModule)}"
                                + $".Variants.{construct.Type.Name}",
                        }
                        : aliasVariantDomain is null
                        ? construct.Type
                        : construct.Type with
                        {
                            Name = $"{EmittedUnionName(aliasVariantDomain.UnionName, aliasVariantDomain.DeclaringModule)}"
                                + $".Variants.{typeParts[1]}",
                        },
                    HolderWrittenByTheRewrite = !(bareConstructUnion is not null && IsBareRejectionHead(construct))
                        && (bareConstructUnion is not null || aliasVariantDomain is not null)
                        || construct.HolderWrittenByTheRewrite,
                    Assignments = construct.Assignments
                        .Select(a => (FieldAssignment)RewriteExpr(a, scope, functionsByName, typeFieldsByName))
                        .ToList(),
                };
            case LambdaExpr lambda:
                // Reached as a lambda nobody typed — a nested one, or an
                // argument to a call whose receiver did not resolve. The
                // element-typed route is the CallExpr case below, which is the
                // only place the receiver is in hand.
                return RewriteLambda(
                    lambda, UnknownLambdaParameterType, scope, functionsByName, typeFieldsByName);
            // A match arm body is never a bare expression: the parser wraps it
            // as a BLOCK or as a STATEMENT node (`ParseMatchArmBody` ->
            // `ParseStandaloneStatement`, so even `X => 1` arrives as an
            // ExprStatement). Falling through to the default therefore left the
            // contents of EVERY arm body un-rewritten — a nested match kept its
            // bare patterns, a UFCS call stayed a member access, an alias
            // comparison kept its #371 footgun, and a bare shape-field reference
            // inside a transition never became `self.<field>`. The scope is
            // copied so a `let` in one arm cannot leak into its siblings.
            case Block armBlock:
                return RewriteBlock(armBlock, CopyScope(scope), functionsByName, typeFieldsByName);
            case LetStatement or ReturnStatement or RejectStatement
                or EmitStatement or ExprStatement or IfStatement:
                return RewriteStatement(expr, CopyScope(scope), functionsByName, typeFieldsByName);
            case RoundedExpr rounded:
                return rounded with
                {
                    Operand = RewriteExpr(rounded.Operand, scope, functionsByName, typeFieldsByName),
                };
            default:
                return expr;
        }
    }

    /// <summary>
    /// Rewrite a lambda body with its parameter bound to
    /// <paramref name="parameterType"/>.
    /// </summary>
    /// <remarks>
    /// One owner for the lambda body, so a parameter the caller COULD type and
    /// one it could not take the same route and differ only in what the name is
    /// bound to. Everything downstream reads the scope: a <c>match</c> over the
    /// parameter resolves its variant domain from it and qualifies its arms
    /// through <see cref="QualifyVariantPattern"/>, exactly as a match over a
    /// function parameter does. There is no lambda-specific spelling anywhere,
    /// and that is the point — the defect this closes was the parameter being
    /// bound to an opaque sentinel, not the match being inside a lambda.
    /// </remarks>
    private static AstNode RewriteLambda(
        LambdaExpr lambda,
        TypeRef parameterType,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var nestedScope = CopyScope(scope);
        nestedScope[lambda.Parameter] = parameterType;
        // A lambda parameter that shares a shape-field name must
        // shadow the field for the duration of the body — without
        // this the inner reference is silently retargeted from the
        // lambda's argument to the surrounding shape.
        var wasField = _transitionFieldRefs?.Remove(lambda.Parameter) ?? false;
        try
        {
            return lambda with { Body = RewriteExpr(lambda.Body, nestedScope, functionsByName, typeFieldsByName) };
        }
        finally
        {
            if (wasField) _transitionFieldRefs!.Add(lambda.Parameter);
        }
    }

    /// <summary>
    /// Rewrite a callback lambda, binding each stage's parameter to the type
    /// the intrinsic hands it.
    /// </summary>
    /// <remarks>
    /// <para>One list, one stage each. <c>map</c> and <c>filter</c> hand their
    /// lambda one element and the list has one entry; <c>fold</c> and
    /// <c>reduce</c> take theirs curried (<c>acc =&gt; e =&gt; …</c>) and the list
    /// has two, so the accumulator types the outer parameter and the element
    /// the inner one. A stage the caller could not type is the sentinel, which
    /// is what the parameter was ALWAYS bound to before this — the defect this
    /// closes was every stage being the sentinel, not the lambda being a
    /// lambda.</para>
    /// <para>A body that is not the next lambda ends the walk: the shape is
    /// then not what the contract said whatever the table holds, and inventing
    /// a binding for a parameter that is not there would be a guess.</para>
    /// </remarks>
    private static AstNode RewriteCallbackLambda(
        LambdaExpr lambda,
        IReadOnlyList<TypeRef> parameters,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var head = parameters.Count > 0 ? parameters[0] : UnknownLambdaParameterType;
        if (parameters.Count <= 1 || lambda.Body is not LambdaExpr inner)
            return RewriteLambda(lambda, head, scope, functionsByName, typeFieldsByName);

        var outerScope = CopyScope(scope);
        outerScope[lambda.Parameter] = head;
        var wasField = _transitionFieldRefs?.Remove(lambda.Parameter) ?? false;
        try
        {
            return lambda with
            {
                Body = RewriteCallbackLambda(
                    inner, parameters.Skip(1).ToList(), outerScope, functionsByName, typeFieldsByName),
            };
        }
        finally
        {
            if (wasField) _transitionFieldRefs!.Add(lambda.Parameter);
        }
    }

    /// <summary>
    /// Which argument of this call is the callback, and the type each of its
    /// stages takes.
    /// </summary>
    /// <remarks>
    /// <para>Read from <see cref="IntrinsicCallSignatures.CollectionOperation"/>
    /// — the dogfooded contract that already says, per member, which argument
    /// is the callback, whether it is curried, and where the seed is. A second
    /// list of member names here would be the duplicate-owner defect this
    /// repository gates against, and the two copies would disagree the first
    /// time a member joined one of them.</para>
    /// <para>The ELEMENT still comes from the declared <c>TypeRef</c>, because
    /// that is the vocabulary this rewrite works in and because the declared
    /// name is what a match must resolve: an element typed
    /// <c>type Level: Status</c> resolves to <c>Status</c> through the alias
    /// chain in the one place that already does it (#620). The binder's
    /// <see cref="IntrinsicCallSignatures.ResolveCollectionReceiver"/> gives
    /// it, so a <c>Map</c> hands an entry and a <c>String</c> a
    /// <c>String</c> here as in analysis.</para>
    /// </remarks>
    private static (int Index, IReadOnlyList<TypeRef> Parameters) CallbackParameterTypes(
        CallExpr call,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var none = (-1, (IReadOnlyList<TypeRef>)Array.Empty<TypeRef>());

        // A receiver rooted in a value and one on a declaration's path are the
        // same member path to the binder (#1036), so both type the callback.
        if (_moduleAnalysis is null
            || ExpressionTypes.ResolveMemberPath(
                    call.Target,
                    scope.ToDictionary(pair => pair.Key, pair => ExpressionTypes.ScopeName(pair.Value, _moduleAnalysis!), StringComparer.Ordinal),
                    scope,
                    _moduleAnalysis) is not { } member)
            return none;
        if (IntrinsicCallSignatures.CollectionOperation(member.MemberName) is not { } contract)
            return none;
        if (!IntrinsicCallSignatures.Accepts(contract, call.Arguments.Count)) return none;
        if (contract.CallbackKind == CollectionCallbackKind.None) return none;

        // The element is the binder's (#1103): a list's element, a map's
        // entry and a string's one-code-point `String`, from the one owner
        // that types a callback parameter for analysis too.
        if (_moduleAnalysis is null
            || ResolveOwnedType(member.Object, scope).Type is not { } receiver
            || IntrinsicCallSignatures.ResolveCollectionReceiver(contract, receiver, _moduleAnalysis)
                is not { Element: { } boundElement })
            return none;
        var element = boundElement.Type;

        return contract.CallbackKind switch
        {
            CollectionCallbackKind.Element => (contract.CallbackArgumentIndex, new[] { element }),
            // The seed types the accumulator. A seed that does not resolve
            // leaves that stage on the sentinel and still types the element:
            // the two stages are independent questions.
            CollectionCallbackKind.Fold when contract.SeedArgumentIndex >= 0
                    && contract.SeedArgumentIndex < call.Arguments.Count =>
                (contract.CallbackArgumentIndex, new[]
                {
                    TryResolveExprType(
                        call.Arguments[contract.SeedArgumentIndex], scope, functionsByName, typeFieldsByName)
                        ?? UnknownLambdaParameterType,
                    element,
                }),
            // `reduce` folds elements, so both stages are one.
            CollectionCallbackKind.Reduce => (contract.CallbackArgumentIndex, new[] { element, element }),
            _ => none,
        };
    }

    private static bool TryRewriteUfcsCall(
        CallExpr written,
        MemberAccessExpr memberAccess,
        List<AstNode> arguments,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName,
        out AstNode rewritten)
    {
        rewritten = memberAccess;

        if (IntrinsicMemberCalls.IsReserved(memberAccess.MemberName))
            return false;

        if (!functionsByName.TryGetValue(memberAccess.MemberName, out var function))
            return false;

        var ownedReceiver = ResolveOwnedType(memberAccess.Object, scope);
        if (ownedReceiver.IsAuthoritative)
        {
            if (!LowersUfcsCallee(function))
                return false;

            // Owned identity is stricter than LowersUfcsCall's structural TypeMatches:
            // two TypeRefs can match and still name declarations from different modules.
            var ownedSlot = _moduleAnalysis?.BindType(function.Params[0].Type);
            if (ownedReceiver.Type is null
                || ownedSlot is null
                || !ModuleAnalysis.SameType(ownedReceiver.Type, ownedSlot))
            {
                return false;
            }
        }
        else
        {
            var receiverType = TryResolveExprType(
                memberAccess.Object, scope, functionsByName, typeFieldsByName);
            if (receiverType is null || !LowersUfcsCall(function, receiverType))
                return false;
        }

        var rewrittenArguments = new List<AstNode>(arguments.Count + 1) { memberAccess.Object };
        rewrittenArguments.AddRange(arguments);
        // The lowered call keeps the written call's span. Every call in a chain
        // starts where the chain starts, so the end is what tells two of them
        // apart for a consumer that keys a site on its span.
        rewritten = new CallExpr(new IdentifierExpr(function.Name, memberAccess.Location), rewrittenArguments, written.Location)
        {
            End = written.End,
        };
        return true;
    }

    private readonly record struct OwnedTypeResolution(bool IsAuthoritative, BoundType? Type);

    private static OwnedTypeResolution ResolveOwnedResult(
        AstNode expr,
        IReadOnlyDictionary<string, TypeRef> scope)
    {
        if (_moduleAnalysis is null) return default;
        var namedScope = scope.ToDictionary(
            pair => pair.Key, pair => ExpressionTypes.ScopeName(pair.Value, _moduleAnalysis), StringComparer.Ordinal);
        if (!ExpressionTypes.OwnsBoundResult(expr, namedScope, _moduleAnalysis)) return default;
        return ResolveOwnedType(expr, scope) with { IsAuthoritative = true };
    }

    /// <summary>
    /// A named-record construction of a variant of a union the import list
    /// leaves out, <c>L.Fig.Circle { R: n }</c>, as the positional call
    /// <c>L.Fig.Circle(n)</c> in declaration order, or null. A module
    /// qualifier reaches every type its module declares (#694), but the C#
    /// emitter's variant factories hold only the visible unions; the call form
    /// lowers through the module-qualified path. Only on an emission path
    /// (the C# source and the verification manifest), with every declared
    /// field written once and nothing else.
    /// </summary>
    private static CallExpr? HiddenVariantConstruction(ConstructExpr construct)
    {
        var parts = construct.Type.Name.Split('.');
        if (!_codeGenPath
            || parts.Length < 3
            || construct.Type.TypeArgs.Count > 0
            || _importBindings is null
            || _moduleLookup is null)
            return null;
        var owner = parts[^2];
        var prefix = string.Join(".", parts.Take(parts.Length - 2));
        if (_importBindings.Bind(prefix, owner) is not { } declaring
            || _variantDomains?.DomainOf(owner) is { DeclaringModule: var visible }
               && string.Equals(visible, declaring, StringComparison.Ordinal)
            || !_moduleLookup.TryGetValue(declaring, out var declaringModule)
            || LookupDomain(declaringModule, owner)?.Owner is not { } domain
            // A generic union's case is built at the instance the typing pass
            // gave it, which a new call node no longer carries (EmitConstruct).
            || domain.TypeParameters.Count > 0
            || domain.PayloadOf(parts[^1]) is not { } fields
            || construct.Assignments.Count != fields.Count
            || construct.Assignments.Any(a => a.Path.Count != 1 || a.IsMapEntry))
            return null;
        var byName = construct.Assignments.ToDictionary(a => a.Path[0], a => a.Value, StringComparer.Ordinal);
        if (fields.Any(f => !byName.ContainsKey(f.Name)))
            return null;
        return new CallExpr(
            new QualifiedIdentifierExpr(parts, construct.Location),
            fields.Select(f => byName[f.Name]).ToList(),
            construct.Location);
    }

    /// <summary>
    /// The union a module-qualified variant value or construction denotes
    /// (<c>L.Fig.Circle(n)</c>, <c>L.Fig.Empty</c>), as the binder types it in
    /// the module its prefix binds, or null. An import list may leave the
    /// union out of this module's own index (#694), so a <c>let</c> of one
    /// takes the binder's type and a <c>match</c> over the name finds its
    /// variants.
    /// </summary>
    private static TypeRef? ModuleQualifiedVariantType(AstNode value, IReadOnlyDictionary<string, TypeRef> scope) =>
        value is CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 3 } }
            or QualifiedIdentifierExpr { Parts.Count: >= 3 }
            ? ResolveOwnedType(value, scope).Type?.Type
            : null;

    private static OwnedTypeResolution ResolveOwnedType(
        AstNode expr,
        IReadOnlyDictionary<string, TypeRef> scope)
    {
        if (_moduleAnalysis is null) return default;
        var namedScope = scope.ToDictionary(
            pair => pair.Key, pair => ExpressionTypes.ScopeName(pair.Value, _moduleAnalysis), StringComparer.Ordinal);
        var boundTypes = new Dictionary<string, BoundType>(StringComparer.Ordinal);
        foreach (var pair in scope)
            if (_moduleAnalysis.BindType(pair.Value) is { } bound)
                boundTypes[pair.Key] = bound;
        var resolvedType = ExpressionTypes.Read(
            expr, namedScope, scope, boundTypes, _moduleAnalysis);
        return new OwnedTypeResolution(resolvedType is not null, resolvedType);
    }

    private static TypeRef? TryResolveExprType(
        AstNode expr,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        var ownedResult = ResolveOwnedResult(expr, scope);
        if (ownedResult.IsAuthoritative)
            return ownedResult.Type?.Type;

        switch (expr)
        {
            case IdentifierExpr id:
                return scope.TryGetValue(id.Name, out var type) ? type : null;
            case ConstructExpr construct:
                return construct.Type;
            case MemberAccessExpr member:
                return FieldTypeOf(
                    TryResolveExprType(member.Object, scope, functionsByName, typeFieldsByName),
                    member.MemberName,
                    typeFieldsByName);
            // A dotted path whose head is a VALUE is a member path
            // (`Cfg.Enabled` where `Cfg` is a parameter), and one whose head is
            // a TYPE carrying the named example is that example's value
            // (`Settings.On.Enabled`). Both parse to this node rather than to a
            // member-access chain — the parser branches on the head's casing,
            // not on what it denotes — so a resolver that handles only
            // `MemberAccessExpr` types one spelling of the same path and
            // declines the other. A path that is NEITHER may still be a nullary
            // variant VALUE (`Channel.RowFailure`), which denotes a value of
            // the UNION, so an un-annotated `let` bound from one types — and a
            // `match` over that binding resolves its variant domain. Mirrors
            // the binder (ExpressionTypes.VariantValueUnion) with the same
            // positive-or-decline rule; the helper declines whenever the head
            // carries any competing claim.
            case QualifiedIdentifierExpr qualifiedPath:
                return TryResolveQualifiedPath(qualifiedPath, scope, typeFieldsByName)
                    ?? VariantValueUnionType(qualifiedPath.Parts, scope, functionsByName, typeFieldsByName);
            // An element read is the collection's element type. Nothing else in
            // this resolver descends into a type ARGUMENT, which is why the
            // indexed subject was the one route that stayed undetermined long
            // after the member, `let`, call and nested-aggregate routes were
            // fixed (#602).
            case IndexExpr index:
                return CollectionElementType(
                    TryResolveExprType(index.Collection, scope, functionsByName, typeFieldsByName));
            // `at.in(zone)` gives a zoneless label (#795, ADR-0029). Like the
            // Boolean intrinsics above, it never lowers to a `functionsByName`
            // entry, so the CallExpr cases below cannot see it.
            case CallExpr { Target: MemberAccessExpr projection } projectionCall
                when TemporalMembers.Of(
                         TryResolveExprType(
                             projection.Object, scope, functionsByName, typeFieldsByName)?.Name,
                         projection.MemberName) is { } component
                     && component.Arity == projectionCall.Arguments.Count:
                return new TypeRef(component.Result, [], projectionCall.Location);
            case CallExpr call when call.Target is IdentifierExpr id && functionsByName.TryGetValue(id.Name, out var function):
                return CallResultType(function);
            // A UFCS-spelled call the rewrite did NOT lower. Purity is the
            // lowering rule, but a `contextual` callee over an extension-eligible
            // receiver is emitted as an EXTENSION METHOD
            // (`static bool Read(this Settings s)`), so `s.Read()` is valid C#
            // with no lowering at all — and "type the lowered subject" leaves
            // an unlowered node untyped.
            //
            // "Extension-eligible" is load-bearing rather than universal:
            // `FunctionEmitter.IsEligibleForThisModifier` refuses the `this`
            // modifier for every primitive receiver, so `n.Read()` over an
            // Integer is neither lowered nor emitted as an extension method
            // (CS1061, #658). Typing it is still right — what a call RETURNS
            // does not depend on whether it can be spelled — and the typing is
            // what keeps #658 to one error instead of two. Same round-19 lesson at the other consumer: what a call
            // RETURNS does not depend on whether it was eligible to be
            // rewritten. Positively determined — the receiver must type and
            // match the callee's first parameter, the same test the lowering
            // makes — so a member access that merely shares a name declines.
            case CallExpr ufcsShaped
                when ufcsShaped.Target is MemberAccessExpr ufcsTarget
                    && functionsByName.TryGetValue(ufcsTarget.MemberName, out var ufcsFunction)
                    && ufcsFunction.Params.Count > 0
                    && TryResolveExprType(ufcsTarget.Object, scope, functionsByName, typeFieldsByName)
                        is { } ufcsReceiver
                    && TypeMatches(ufcsReceiver, ufcsFunction.Params[0].Type):
                return CallResultType(ufcsFunction);
            case CallExpr call when call.Target is QualifiedIdentifierExpr qid:
            {
                // Qualified function call (e.g. Shared.Clamp(...)) parses to
                // CallExpr(QualifiedIdentifierExpr). Resolve via the joined
                // alias-qualified name first, then fall back to the bare name
                // for the common case where only the unqualified key is in
                // functionsByName.
                var qualifiedName = string.Join(".", qid.Parts);
                if (functionsByName.TryGetValue(qualifiedName, out var qFunction))
                    return CallResultType(qFunction);
                // A payload variant CONSTRUCTION (`Status.Ready(1)`) types as
                // its UNION, exactly like the nullary value spelling. Checked
                // BEFORE the bare-name fallback: the fallback is a heuristic
                // over the last segment alone, and a sibling function that
                // happens to share the variant's name must not re-type a
                // construction the union positively owns.
                if (VariantValueUnionType(qid.Parts, scope, functionsByName, typeFieldsByName) is { } constructedUnion)
                    return constructedUnion;
                // The bare-name fallback is the SAME over-widening the emits
                // inference carried (#602): `Status.Ready(n)`
                // constructs a payload variant and calls nothing, so reporting
                // the return type of a function that merely shares the final
                // segment is a wrong positive — and here it is the annotation
                // itself, which measured `SubjectIsBoolean = true` on a subject
                // whose emitted type is `Status`, closing the match on the
                // literal pair and dropping a LIVE arm (2 of 3). The head is the
                // discriminator, and `scope` answers it exactly at this site: a
                // head bound as a value is a member path, anything else naming a
                // variant domain is a construction. `VariantValueUnionType`
                // above is the positive half; this is the decline residual for
                // a construction it could not positively type (a competing
                // claim on the head), which must still not fall through to the
                // last-segment heuristic.
                if (ConstructsAVariantPath(qid, scope))
                    return null;


                if (functionsByName.TryGetValue(qid.Parts[^1], out var lastPartFunction))
                    return CallResultType(lastPartFunction);
                return null;
            }
            // An expression statement is transparent to the remaining legacy
            // identifier, member, and call adapters.
            case ExprStatement wrapped:
                return TryResolveExprType(wrapped.Expression, scope, functionsByName, typeFieldsByName);
            case LiteralExpr { Kind: LiteralKind.Boolean } literal:
                return BooleanType(literal.Location);
            default:
                return null;
        }
    }

    /// <summary>
    /// True when a dotted call-shaped path constructs a union or error variant
    /// rather than calling a function. The head decides: a name bound as a value
    /// in <paramref name="scope"/> makes the path a member access (a UFCS
    /// receiver), and anything else naming a visible variant domain that
    /// declares the final segment is a construction.
    /// <para>
    /// Asked of <see cref="VariantDomains"/>, the single owner of "does this
    /// variant exist" (#613) — the same index the pattern-qualification rewrite
    /// reads, so the two cannot drift apart.
    /// </para>
    /// <para>
    /// The domain is named by the segment BEFORE the variant, after any module
    /// or alias prefix: `Lib.Status.Ready(n)` and `L.Status.Ready(n)` are legal
    /// spellings of the same construction, so `Parts[0]` names the QUALIFIER
    /// there, not the domain. The qualifier set is the same
    /// `_visibleModuleQualifiers` a variant pattern is allowed to carry, so the
    /// expression and pattern positions agree.
    /// </para>
    /// </summary>
    private static bool ConstructsAVariantPath(
        QualifiedIdentifierExpr path, IReadOnlyDictionary<string, TypeRef> scope)
    {
        if (path.Parts.Count < 2 || _variantDomains is null) return false;
        if (scope.ContainsKey(path.Parts[0])) return false;

        var ownerIndex = path.Parts.Count - 2;
        if (ownerIndex > 0)
        {
            // A prefix that is not a module qualifier means some other member
            // path; decline toward "call", the safe direction.
            var prefix = string.Join(".", path.Parts.Take(ownerIndex));
            if (_visibleModuleQualifiers is null
                || !_visibleModuleQualifiers.Contains(prefix)) return false;
        }

        var domain = _variantDomains.DomainOf(path.Parts[ownerIndex]);
        return domain is not null && domain.Declares(path.Parts[^1]);
    }

    /// <summary>
    /// What a call to <paramref name="callee"/> DENOTES — the shape the emitter
    /// gives it, not the return type the author wrote.
    /// <para>
    /// A rejecting function emits <c>Result&lt;T, E&gt;</c> and an <c>extern</c>
    /// one is rejecting by construction (the injected <c>ExternFault</c>), so
    /// reporting the bare <c>T</c> would tell every consumer the subject is a
    /// <c>Boolean</c> when the emitted scrutinee is a wrapper. That is the
    /// dangerous direction: <c>SubjectIsBoolean</c> would be set, the closer
    /// would fire, and <c>LiveArms</c> would DROP arms that can still run. A
    /// missing type costs a redundant fallback; a wrong one costs an arm.
    /// </para>
    /// <para>
    /// The wrapper is returned rather than <see langword="null"/> because it is
    /// the honest answer and it declines for free: <see cref="ResolvesToBoolean"/>
    /// refuses any generic instantiation, so no consumer can mistake it for the
    /// success type it wraps.
    /// </para>
    /// <para>
    /// <c>DomainOutcome&lt;T&gt;</c> — the wrapper an <c>emit</c>ting function
    /// gets — comes from <see cref="_calleeEmits"/>, which
    /// <see cref="IntentInferrer"/> answers over the module set the caller
    /// supplies. A callee with no entry there is NOT DETERMINED and declines;
    /// narrowing it blindly would be the guess this rule exists to prevent.
    /// </para>
    /// <para>
    /// The verify subject keyword reaches this method: <c>ManifestEmitter</c>
    /// lowers <c>it(args)</c> to a call on the function under test before the
    /// rewrite runs, so the subject of a <c>match it(x)</c> is typed here and
    /// carries its wrapper (#651).
    /// <c>SubjectApplicationEmissionPhaseE2ETests</c> crosses the four emitted
    /// shapes against the fallback the switch keeps.
    /// </para>
    /// </summary>
    private static TypeRef? CallResultType(FunctionDecl callee)
    {
        var location = callee.ReturnType.Location;
        var success = ExternContracts.GetSuccessType(callee);
        var rejects = ExternContracts.GetEffectiveRejects(callee);

        // Does the emitted signature wrap the success type? Only IntentInferrer
        // knows, and only over a module set. A miss is NOT DETERMINED.
        // In a hoisted root an emitting callee's call is read through
        // `.Result` (#694), so it denotes the success type there; the wrapper
        // remains where the manifest lowers the call itself. A callee that
        // also rejects keeps `Result<DomainOutcome<T>, E>`: its handling
        // `match` is not hoisted.
        TypeRef? inner = null;
        if (_calleeEmits is not null
            && _calleeOwners is not null
            && _calleeOwners.TryGetValue(callee, out var owner)
            && _calleeEmits.TryGetValue((owner, callee.Name), out var emits))
            inner = emits && !(_hoistedRoot && rejects is null)
                ? new TypeRef("DomainOutcome", [success], location)
                : success;

        // No rejection: the decline PROPAGATES. Returning `declared` here would
        // be an optimistic decline, which is a positive claim wearing a
        // decline's name.
        if (rejects is null)
            return inner;

        // A rejecting callee is `Result<…, E>` whatever sits inside, and any
        // generic instantiation already declines downstream, so an undetermined
        // inner shape costs precision and not soundness.
        return new TypeRef("Result", [inner ?? success, rejects], location);
    }

    /// <summary>
    /// The handling form a lowered <c>match</c> subject is, decided by
    /// <see cref="RejectionSites.HandlingFormOf(FunctionDecl, bool, VariantDomainIndex, out VariantDomain?)"/>
    /// for a called function and by <see cref="TemporalRejectionSites.RejectingMember"/>
    /// for a civil conversion, with the error union's domain the arms are
    /// qualified against. A callee whose emits answer is missing declines.
    /// </summary>
    private static RejectionHandling? HandlingFormOfSubject(
        AstNode subject,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        out VariantSubjectDomain? errors)
    {
        errors = null;
        var subjectApplication = SubjectApplicationLowerer.AppliedFunction(subject, _subjectFunction);
        if (subjectApplication is null && subject is not CallExpr)
            return null;
        if ((subjectApplication ?? CalledFunction((CallExpr)subject, scope, functionsByName)) is { } callee)
        {
            if (ExternContracts.GetEffectiveRejects(callee) is not { } rejects
                || _calleeOwners is null || !_calleeOwners.TryGetValue(callee, out var owner)
                || _calleeEmits is null || !_calleeEmits.TryGetValue((owner, callee.Name), out var emits)
                || _handlingScope is null || !_handlingScope.TryGetValue(owner, out var ownerModule))
                return null;
            var form = RejectionSites.HandlingFormOf(
                callee, emits, VariantDomains.BuildIndex(ownerModule, null, _handlingScope), out var declared);
            errors = SubjectDomainOf(declared) is { } calleeErrors ? calleeErrors with { Handling = true } : null;
            return form;
        }
        if (_moduleAnalysis is null || subject is not CallExpr call)
            return null;
        if (AliasCallHandling(call, out var aliasErrors) is { } aliasForm)
        {
            errors = aliasErrors;
            return aliasForm;
        }
        var namedScope = scope.ToDictionary(
            pair => pair.Key, pair => ExpressionTypes.ScopeName(pair.Value, _moduleAnalysis), StringComparer.Ordinal);
        if (TemporalRejectionSites.RejectingMember(call, namedScope, _moduleAnalysis) is not { } member
            || RejectionSites.HandlingFormOf(member, call.Location) is not { } conversion)
            return null;
        errors = SubjectDomainOf(VariantDomains.BuiltInErrorDomains.FirstOrDefault(d =>
            string.Equals(d.Name, conversion.Errors.Name, StringComparison.Ordinal)));
        return conversion;
    }

    /// <summary>
    /// The union a call into another module returns, read in the module that
    /// declares the callee, or null. A selective import that names only the
    /// callee hides the union from this module's own index, so the subject's
    /// arms would stay unqualified and reach the host compiler as names it
    /// cannot resolve.
    /// </summary>
    private static VariantSubjectDomain? CalleeResultDomain(
        AstNode subject,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName)
    {
        if (subject is not CallExpr call
            || CalledFunction(call, scope, functionsByName) is not { } callee
            || callee.ReturnType is not { TypeArgs.Count: 0 } returned
            || _calleeOwners is null || !_calleeOwners.TryGetValue(callee, out var owner)
            || string.Equals(owner, _rewrittenModuleName, StringComparison.Ordinal)
            || _moduleLookup is null || !_moduleLookup.TryGetValue(owner, out var ownerModule))
            return null;
        return LookupDomain(ownerModule, returned.Name);
    }

    /// <summary>
    /// The handling form of an explicit alias call, <c>match WireId(i)</c>
    /// (#751): the arms name the rejections the alias's checks name, and a
    /// binding arm takes the checked value. An alias whose checks name
    /// rejections of several owners (its inline names, members of declared
    /// errors and other types' inline rejections) is the form too: the call
    /// is <c>Create</c>, whose error wraps each owner's value in its
    /// <c>Kind</c>, and each arm is qualified
    /// against the owner that declares the kind it names
    /// (<see cref="RejectionHandling.Owners"/>).
    /// </summary>
    private static RejectionHandling? AliasCallHandling(CallExpr call, out VariantSubjectDomain? errors)
    {
        errors = null;
        if (_moduleAnalysis is null
            || !LandingSites.IsHandledAliasCall(call, _moduleAnalysis)
            || _moduleAnalysis.AliasCall(call.Target) is not { } plan
            || _moduleAnalysis.DeclarationOf(plan.AliasType) is not { Declaration: TypeAliasDecl alias } declaration
            || AliasRejectionKinds.HandledOwners(alias, declaration.Module, _moduleAnalysis) is not { } domains)
            return null;

        // Each part carries its owner's declaring module, so a reader binds
        // the owner there, never by its name in this module.
        var parts = domains.Select(domain => new RejectionHandling(
            plan.AliasType.Type,
            TypeRef.Simple(domain.Name, call.Location),
            domain.DeclaringModule,
            domain.EffectiveVariants.Select(v => v.Name).ToList())).ToList();
        var subjects = domains.Select(domain => SubjectDomainOf(domain)! with { Handling = true }).ToList();
        if (parts.Count == 1)
        {
            errors = subjects[0];
            return parts[0];
        }

        var merged = new VariantDomain(
            alias.Name, IsError: true, RejectionSites.DistinctByName(domains.SelectMany(d => d.EffectiveVariants)))
        {
            DeclaringModule = declaration.Module.Name,
        };
        errors = SubjectDomainOf(merged)! with { Handling = true, Parts = subjects };
        return new RejectionHandling(
            plan.AliasType.Type,
            TypeRef.Simple(alias.Name + ".CreateRejection", call.Location),
            declaration.Module.Name,
            merged.EffectiveVariants.Select(v => v.Name).ToList())
        {
            Owners = parts,
        };
    }

    private static VariantSubjectDomain? SubjectDomainOf(VariantDomain? domain) =>
        domain is null
            ? null
            : new VariantSubjectDomain(
                domain.Name,
                new HashSet<string>(domain.EffectiveVariants.Select(v => v.Name), StringComparer.Ordinal),
                0,
                domain.DeclaringModule,
                domain);

    /// <summary>The function a bare or qualified call names, resolved as
    /// <see cref="TryResolveExprType"/> resolves it.</summary>
    private static FunctionDecl? CalledFunction(
        CallExpr call,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName)
    {
        switch (call.Target)
        {
            case IdentifierExpr id:
                return functionsByName.TryGetValue(id.Name, out var function) ? function : null;
            case QualifiedIdentifierExpr qid:
                if (functionsByName.TryGetValue(string.Join(".", qid.Parts), out var qualified))
                    return qualified;
                if (ConstructsAVariantPath(qid, scope))
                    return null;
                return functionsByName.TryGetValue(qid.Parts[^1], out var lastPart) ? lastPart : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// The fields of <paramref name="instantiation"/>, each typed at the type
    /// arguments it writes: <c>Payload: T</c> of <c>Box&lt;Flag&gt;</c> is a
    /// <c>Flag</c>, and the <c>Flag</c> is the written argument occurrence, not
    /// a copy. A declaration that is not generic, or an arity that does not
    /// match (TRULIC2019's), keeps its declared fields. Each composite type
    /// built here is added to <paramref name="synthesized"/>.
    /// </summary>
    private static IReadOnlyList<FieldDecl> InstantiatedFields(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<string> typeParams,
        TypeRef instantiation,
        HashSet<TypeRef> synthesized)
    {
        if (typeParams.Count == 0 || instantiation.TypeArgs.Count != typeParams.Count)
            return fields;
        var arguments = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        for (var i = 0; i < typeParams.Count; i++)
            arguments[typeParams[i]] = instantiation.TypeArgs[i];
        TypeRef Substitute(TypeRef type)
        {
            if (type.TypeArgs.Count == 0)
                return arguments.TryGetValue(type.Name, out var argument) ? argument : type;
            var substituted = type.TypeArgs.Select(Substitute).ToList();
            if (!substituted.Where((argument, i) => !ReferenceEquals(argument, type.TypeArgs[i])).Any())
                return type;
            var built = type with { TypeArgs = substituted };
            synthesized.Add(built);
            return built;
        }
        return fields
            .Select(field => Substitute(field.Type) is var type && !ReferenceEquals(type, field.Type)
                ? field with { Type = type }
                : field)
            .ToList();
    }

    /// <summary>
    /// One field hop, identity first — exactly as the alias half does: when the
    /// receiver's type IS a declared occurrence it unfolds in the module that
    /// wrote it, so a hop through a type the consumer cannot name still types
    /// (#602). Only then the consumer's own visible names. Shared by
    /// the member-access and dotted-path cases so the two spellings of one path
    /// cannot resolve by different rules.
    /// </summary>
    private static TypeRef? FieldTypeOf(
        TypeRef? objectType,
        string memberName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        if (objectType is null)
            return null;

        // A map's entry (#1103), asked of the bound type before any field
        // index, so a module's own `Entry` cannot answer for it.
        if (_moduleAnalysis?.BindType(objectType) is { } boundObject
            && _moduleAnalysis.ResolveBaseType(boundObject)?.Base is { } objectBase
            && MapEntry.FieldOf(objectBase, memberName) is { } entryField)
            return entryField.Type;

        if (_fieldsByTypeRef is not null
            && _fieldsByTypeRef.TryGetValue(objectType, out var ownFields))
        {
            return ownFields.FirstOrDefault(f => f.Name == memberName)?.Type;
        }

        if (typeFieldsByName.TryGetValue(objectType.Name, out var fields))
            return fields.FirstOrDefault(f => f.Name == memberName)?.Type;

        // A time component (#795, ADR-0029). Last, so a DECLARED field of a
        // same-named shape keeps the name. This is the one place both the
        // member-access route and the dotted-path route pass through, so a
        // `match` over `d.DayOfWeek` resolves its variant domain and its arms
        // are qualified — without it the arms emit bare names (CS0103).
        var component = TemporalMembers.Of(objectType.Name, memberName);
        return component is null
            ? null
            : new TypeRef(component.Value.Result, [], objectType.Location);
    }

    /// <summary>
    /// A dotted name written with a capitalized head, which the parser produces
    /// as a <see cref="QualifiedIdentifierExpr"/> rather than a member-access
    /// chain. Two heads denote a value, and only those two resolve:
    /// <list type="bullet">
    ///   <item>a name BOUND in the current scope — a parameter, a <c>let</c>,
    ///   an arm binding — after which the remaining segments are field
    ///   hops;</item>
    ///   <item>a visible aggregate carrying the named <c>example</c>
    ///   (<c>Settings.On</c>), whose value has the aggregate's own type.</item>
    /// </list>
    /// Everything else is declined, positively: a module path
    /// (<c>Alpha.Lib.Fn</c>), a union variant (<c>Status.Draft</c>) and a type
    /// name with no such example denote no value this resolver can type, and
    /// guessing from the segments alone is what re-binds a reference to the
    /// wrong thing.
    /// <para>
    /// A head that is BOTH a bound value and a visible module qualifier resolves
    /// as the VALUE, and that is a match rather than a choice: the emitter's
    /// import-qualifier strip already leaves such a path as a member access, so
    /// its emitted scrutinee is the field. A parameter named after an imported
    /// module (or its alias) is a legal, analysis-clean program, and declining
    /// on that collision gives the emitted subject the wrong type.
    /// The rule that a qualified name must decline on a collision governs a
    /// consumer that REWRITES the path, where a guess changes what the code
    /// means; this one only annotates a type, where declining against the
    /// emitter is itself the defect.
    /// </para>
    /// </summary>
    private static TypeRef? TryResolveQualifiedPath(
        QualifiedIdentifierExpr path,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        if (path.Parts.Count < 2)
            return null;

        TypeRef? current;
        int next;
        if (scope.TryGetValue(path.Parts[0], out var bound))
        {
            current = bound;
            next = 1;
        }
        else if (_moduleAnalysis?.ExampleRoot(path.Parts) is { } exampleRoot)
        {
            current = exampleRoot.Type;
            next = exampleRoot.Length;
        }
        // `ExampleRoot` owns the root, and its decline stands. The name-keyed
        // table answers only where no analysis was built.
        else if (_moduleAnalysis is null
            && _exampleTypes is not null
            && _exampleTypes.TryGetValue($"{path.Parts[0]}.{path.Parts[1]}", out var exampleType))
        {
            current = exampleType;
            next = 2;
        }
        else
        {
            return null;
        }

        for (var i = next; i < path.Parts.Count; i++)
        {
            current = FieldTypeOf(current, path.Parts[i], typeFieldsByName);
            if (current is null)
                return null;
        }
        return current;
    }

    /// <summary>
    /// The element a subscript reads: <c>List&lt;T&gt;</c> yields <c>T</c>.
    /// Any other shape — an unparameterized name, a wrong arity, a type this
    /// resolver could not determine — declines.
    /// <para>
    /// <c>Map&lt;K, V&gt;</c> is deliberately NOT here. The emitter lowers
    /// <c>c[i]</c> to a C# indexer and the runtime's map has none — a map is
    /// read with <c>m.get(k)</c>, which returns <c>Option&lt;V&gt;</c> — so
    /// <c>m[k]</c> does not emit compilable C# at any typing. Answering for a
    /// spelling that cannot be emitted would be a claim nothing can check.
    /// </para>
    /// <para>
    /// The element <see cref="TypeRef"/> handed back is the OCCURRENCE written
    /// inside the collection's declared type argument, so an element type the
    /// consumer cannot spell still unfolds in its own module, the same way a
    /// field's type does.
    /// </para>
    /// </summary>
    private static TypeRef? CollectionElementType(TypeRef? collectionType) => collectionType switch
    {
        { Name: "List", TypeArgs.Count: 1 } list => list.TypeArgs[0],
        _ => null,
    };

    /// <summary>
    /// The declared type a NAME takes inside an arm pattern, resolved by
    /// walking the pattern and the subject's type down together: a variant's
    /// argument takes that variant's field type, and a <c>Some(…)</c> argument
    /// takes the option's type argument, at whatever depth the two are nested.
    /// So <c>Some(Some(x))</c> over an <c>Option&lt;Option&lt;T&gt;&gt;</c>
    /// answers <c>T</c>, and <c>Holds(Some(x))</c> over a union answers
    /// <c>Holds</c>'s payload peeled once.
    /// <para>
    /// Null is the DECLINE, and the caller then drops the name rather than
    /// leaving it carrying an enclosing declaration's type. It is reached where
    /// the two sides run out of step: a subject spelled as an ALIAS over
    /// <c>Option&lt;T&gt;</c> hides the argument from this walk, and a subject
    /// whose type is unknown resolves nothing. Both are #881, each with a probe.
    /// </para>
    /// </summary>
    private static TypeRef? BinderType(AstNode pattern, TypeRef? type, string name)
    {
        switch (pattern)
        {
            case IdentifierExpr id:
                return string.Equals(id.Name, name, StringComparison.Ordinal) ? type : null;

            case SomeExpr some when type is { Name: "Option", TypeArgs.Count: 1 }:
                return BinderType(some.Value, type.TypeArgs[0], name);

            case CallExpr call when VariantFieldsFor(pattern, type) is { } positional:
                for (var i = 0; i < call.Arguments.Count && i < positional.Count; i++)
                    if (BinderType(call.Arguments[i], positional[i].Type, name) is { } found)
                        return found;
                return null;

            case ConstructExpr ctor when VariantFieldsFor(pattern, type) is { } named:
                foreach (var assignment in ctor.Assignments)
                {
                    if (assignment is not FieldAssignment { Path.Count: 1 } fa)
                        continue;
                    var field = named.FirstOrDefault(
                        f => string.Equals(f.Name, fa.Path[0], StringComparison.Ordinal));
                    if (field is not null && BinderType(fa.Value, field.Type, name) is { } found)
                        return found;
                }
                return null;

            default:
                return null;
        }
    }

    /// <summary>
    /// The payload fields of the variant a pattern names, taken from this
    /// pass's own owner. The union is read off the pattern where it is written
    /// there (<c>Sig.Ready(v)</c>) and off the subject's type where it is not
    /// (<c>Ready(v)</c>).
    /// </summary>
    private static IReadOnlyList<FieldDecl>? VariantFieldsFor(AstNode pattern, TypeRef? type)
    {
        var variant = MatchArmSubsumption.VariantName(pattern);
        var owner = ExpressionTypes.PatternUnionOwner(pattern, _moduleAnalysis) ?? type?.Name;
        return owner is null || variant is null ? null : LookupVariantFields(owner, variant);
    }


    /// <summary>
    /// The union/error type a two-segment variant VALUE
    /// (<c>Channel.RowFailure</c>) or variant CONSTRUCTION target
    /// (<c>Status.Ready(…)</c>) denotes, or null — the rewriter's mirror of
    /// <c>Binding.ExpressionTypes.VariantValueUnion</c>, read from the
    /// variant-domain owner (#613) so both paths agree. Positive determination
    /// only; every competing claim on the head declines:
    /// <list type="bullet">
    ///   <item>the head is a VALUE in scope (a param, let, lambda param, or an
    ///   arm binding — including one whose payload type did not resolve, which
    ///   the arm scope binds to an opaque sentinel precisely so it still reads
    ///   as a value here);</item>
    ///   <item>the pair spells a module-qualified TYPE reference
    ///   (<see cref="_importBindings"/> binds it);</item>
    ///   <item>the head names a visible shape/entity/trait (whose dotted
    ///   members are example references), a declared function, or (on the
    ///   code-gen path) a constrained alias.</item>
    /// </list>
    /// Anything longer than two segments declines exactly as before.
    /// </summary>
    private static TypeRef? VariantValueUnionType(
        IReadOnlyList<string> parts,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        if (parts.Count != 2) return null;
        var union = parts[0];
        if (scope.ContainsKey(union)) return null;
        var domain = _variantDomains?.DomainOf(union);
        if (domain is null || !domain.Declares(parts[1])) return null;
        if (_importBindings?.Bind(union, parts[1]) is not null) return null;
        if (typeFieldsByName.ContainsKey(union)
            || functionsByName.ContainsKey(union)
            || (_aliasBaseByName is not null && _aliasBaseByName.ContainsKey(union)))
        {
            return null;
        }
        return TypeRef.Simple(union);
    }

    /// <summary>The global C# name of the union a Color Color path names a
    /// variant of (<see cref="Binding.ValueHeadedQualifiedNames.IsColorColorVariant"/>),
    /// on the C# path only; null otherwise.</summary>
    private static string? ColorColorVariantOwner(
        IReadOnlyList<string> parts, Dictionary<string, TypeRef> scope)
    {
        if (!_csharpEmissionPath
            || _moduleAnalysis is null
            || parts.Count < 2
            || !scope.TryGetValue(parts[0], out var headType)
            // A value of the union's own type: C# reads the name as the type too.
            || headType.Name == parts[0]
            || !Binding.ValueHeadedQualifiedNames.IsColorColorVariant(parts, headType, _moduleAnalysis)
            || _variantDomains?.DomainOf(parts[0]) is not { DeclaringModule: { } declaringModule }
            || _declaringNamespaces is null
            || !_declaringNamespaces.TryGetValue(declaringModule, out var declaringNamespace))
        {
            return null;
        }
        return $"global::{declaringNamespace}.{parts[0]}";
    }

    private static VariantSubjectDomain? AliasVariantValue(
        IReadOnlyList<string> parts,
        Dictionary<string, TypeRef> scope)
    {
        if (parts.Count != 2 || scope.ContainsKey(parts[0])
            || _aliasBaseByName is null
            || !_aliasBaseByName.TryGetValue(parts[0], out var alias))
        {
            return null;
        }
        var domain = TerminalDomain(alias);
        return domain is not null && domain.Variants.Contains(parts[1]) ? domain : null;
    }

    /// <summary>
    /// Rewrites a variant pattern that names a variant of the match subject's
    /// union into the qualified C# type pattern that reaches the variant's
    /// backing record inside its nested <c>Variants</c> holder (#402):
    /// <list type="bullet">
    ///   <item>bare <c>Draft</c> → <c>OrderStatus.Variants.Draft</c>;</item>
    ///   <item>user-written qualified <c>OrderStatus.Draft</c> →
    ///   <c>OrderStatus.Variants.Draft</c> (#465) — without this the emitter
    ///   renders the static factory member, a value, which is not a valid type
    ///   pattern (CS0150);</item>
    ///   <item>alias- or module-qualified <c>L.OrderStatus.Draft</c> →
    ///   <c>OrderStatus.Variants.Draft</c> — the prefix is a Trulic-level name
    ///   with no C# counterpart and was spliced verbatim (CS0103).</item>
    /// </list>
    /// The wildcard <c>_</c> and patterns already routed through the
    /// <c>Variants</c> holder are left untouched (idempotent). A destructuring
    /// pattern's sub-patterns are qualified against the declared type of the
    /// field they sit in (<see cref="QualifySubPattern"/>), not against
    /// <paramref name="domain"/>.
    /// </summary>
    private static AstNode QualifyVariantPattern(AstNode pattern, VariantSubjectDomain? domain)
    {
        if (domain is null)
            return pattern;
        // A subject of several owners: the owner that declares the kind the
        // arm names qualifies it. A qualified arm matches its own owner alone;
        // a bare name two owners declare matches both, names two rejections,
        // and stays as written for TRULIC2170.
        if (domain.Parts is { } owners)
        {
            AstNode? only = null;
            foreach (var part in owners)
            {
                var qualified = QualifyVariantPattern(pattern, part);
                if (ReferenceEquals(qualified, pattern))
                    continue;
                if (only is not null)
                    return pattern;
                only = qualified;
            }
            return only ?? pattern;
        }
        // A case that binds qualifies its case; the name stays (#1241, D16).
        if (pattern is BindingPattern binding)
        {
            var matched = QualifyVariantPattern(binding.Case, domain);
            return ReferenceEquals(matched, binding.Case) ? binding : binding with { Case = matched };
        }
        var unionName = domain.UnionName;
        var variants = domain.Variants;
        var declaringModule = domain.DeclaringModule;
        var emittedUnion = EmittedUnionName(unionName, declaringModule);
        // An enum member is a C# constant, `Enum.Member` (#353): there is no
        // `Variants` holder to route through, and the two-segment spelling is
        // what a `switch` constant pattern takes.
        var isEnum = domain.Owner?.IsEnum == true;
        if (pattern is IdentifierExpr id && id.Name != "_" && variants.Contains(id.Name))
            return isEnum
                ? new QualifiedIdentifierExpr([emittedUnion, id.Name], id.Location)
                : new QualifiedIdentifierExpr([emittedUnion, "Variants", id.Name], id.Location) { ReRootedOnTheSubjectUnion = true };
        // A qualified head is re-rooted only when its qualifier names the
        // subject's union DECLARATION in this module (`QualifierNamesOwner`):
        // the owner segment, a type alias of it, or either under a visible
        // module prefix (`L.Ev.Stopped`, `Alpha.Lib.Ev.Stopped`). The prefix is
        // a Trulic-level name with no C# counterpart, so it is dropped and the
        // emitted owner is qualified to its resolved namespace. Any other
        // qualifier is a different union, or nothing, and stays verbatim.
        // A holder the author writes (`L.Status.Variants.Ready`) is re-rooted
        // too; a pattern already rooted at the emitted union is left alone, so
        // the rewrite is idempotent. An enum holds no `Variants` (§3.5.2), so
        // a holder after one is never dropped: analysis refuses it.
        if (pattern is QualifiedIdentifierExpr { Parts.Count: >= 2 } qid
            && (qid.Parts[^2] != "Variants"
                || !isEnum && !(qid.ReRootedOnTheSubjectUnion || qid.Parts.Count == 3 && qid.Parts[0] == emittedUnion)
                || isEnum && _moduleAnalysis?.NamesCaseAsWritten(qid.Parts) == true)
            && variants.Contains(qid.Parts[^1])
            && QualifierNamesOwner(qid, domain))
            return isEnum
                ? new QualifiedIdentifierExpr([emittedUnion, qid.Parts[^1]], qid.Location)
                : new QualifiedIdentifierExpr([emittedUnion, "Variants", qid.Parts[^1]], qid.Location) { ReRootedOnTheSubjectUnion = true };
        // Named-record destructuring pattern `Variant { … }` / `Union.Variant { … }`
        // (ADR-0013): qualify the construct type to the backing record
        // `Union.Variants.Variant` so it emits as a C# property pattern. The
        // owner rule is the same one applied above, visibility included — a
        // pattern like `Other.Rect { … }` over `Shape` must not be silently
        // re-rooted under `Shape.Variants`, and neither must
        // `Gamma.Other.Shape.Rect { … }` naming a module that was never
        // imported.
        if (pattern is ConstructExpr ctor)
        {
            var parts = ctor.Type.Name.Split('.');
            var variant = parts[^1];
            var alreadyQualified = ctor.Type.Name.StartsWith($"{emittedUnion}.Variants.", StringComparison.Ordinal);
            var ownerMatches = alreadyQualified || parts.Length < 2
                || QualifierNamesOwner(ctor, domain);
            if (ownerMatches && variants.Contains(variant))
            {
                var payload = domain.Owner?.PayloadOf(variant);
                return ctor with
                {
                    Type = alreadyQualified
                        ? ctor.Type
                        : ctor.Type with { Name = $"{emittedUnion}.Variants.{variant}" },
                    HolderWrittenByTheRewrite = !alreadyQualified || ctor.HolderWrittenByTheRewrite,
                    Assignments = ctor.Assignments
                        .Select(a => a.Path.Count == 1
                            ? a with
                            {
                                Value = QualifySubPattern(
                                    a.Value,
                                    payload?.FirstOrDefault(f => string.Equals(
                                        f.Name, a.Path[0], StringComparison.Ordinal))?.Type),
                            }
                            : a)
                        .ToList(),
                };
            }
        }
        // Positional destructuring pattern `Variant(binding)` /
        // `Union.Variant(binding)` (#586): qualify the TARGET by the same rules,
        // so the emitter reads the owner off the pattern instead of guessing it
        // from a bare-name registry. Without this a variant name shared by two
        // unions resolved to whichever was declared first, and a match on the
        // other union emitted a type pattern the host rejects (CS8121) — while
        // the bare spelling of the same pattern was already correct here.
        // Arguments are sub-patterns, not variants of the subject's union.
        if (pattern is CallExpr call)
        {
            var qualifiedTarget = QualifyVariantPattern(call.Target, domain);
            if (!ReferenceEquals(qualifiedTarget, call.Target) || NamesVariantOf(call, domain))
            {
                var payload = MatchArmSubsumption.VariantName(call) is { } variant
                    ? domain.Owner?.PayloadOf(variant)
                    : null;
                return call with
                {
                    Target = qualifiedTarget,
                    Arguments = call.Arguments
                        .Select((argument, i) => QualifySubPattern(
                            argument, payload is not null && i < payload.Count ? payload[i].Type : null))
                        .ToList(),
                };
            }
        }
        return pattern;
    }

    /// <summary>
    /// Qualifies the payloads of a top-level pattern over a subject with no
    /// variants: a <c>Some(…)</c> payload against the <c>Option</c>'s type
    /// argument, and each field of a shape or entity destructure against the
    /// field's declared type, as <see cref="QualifySubPattern(AstNode, BoundType)"/>
    /// does in a variant payload. The subject's own alias hops are its unwrap.
    /// </summary>
    private static AstNode QualifyPayloadPattern(
        AstNode pattern, VariantSubjectDomain? domain, BoundType? subject)
    {
        if (pattern is BindingPattern binding)
        {
            var matched = QualifyPayloadPattern(binding.Case, domain, subject);
            return ReferenceEquals(matched, binding.Case) ? binding : binding with { Case = matched };
        }
        if (subject is null || _moduleAnalysis?.ResolveBaseType(subject)?.Base is not { } resolved)
            return pattern;
        if (pattern is SomeExpr
            && resolved is
            {
                Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                TypeArguments.Count: 1,
            })
        {
            return QualifySubPattern(pattern, resolved);
        }
        return domain is null && pattern is ConstructExpr ctor
            ? QualifyAggregatePattern(ctor, resolved)
            : pattern;
    }

    /// <summary>
    /// Qualifies each field of a destructure whose head names the shape or
    /// entity <paramref name="aggregate"/> resolves to, against the declared
    /// type of the field (#1130). A name that binds a field is left alone.
    /// </summary>
    private static ConstructExpr QualifyAggregatePattern(ConstructExpr ctor, BoundType aggregate)
    {
        if (_moduleAnalysis is not { } analysis)
            return ctor;
        // A field over a built-in scalar is one of its members (#1249). A
        // pattern with no head there reads the scalar's members, so its head
        // is written in. No module declares a built-in name (TRULIC2003), so
        // no import or local declaration can hide or shadow that head.
        var scalarMeaning = analysis.Typed.ScalarPatternOf(ctor);
        var scalar = scalarMeaning?.Scalar.Type.Name;
        if (ctor is { Bare: true, Type.Name.Length: 0 } && scalar is not null)
            ctor = ctor with { Type = ctor.Type with { Name = scalar } };
        var headless = ctor is { Bare: true, Type.Name.Length: 0 };
        var written = headless ? null : analysis.ConstructType(ctor.Type);
        var namesAggregate = headless || (written is not null
            ? analysis.ResolveBaseType(written)?.Base is { } writtenBase
              && ModuleAnalysis.SameType(writtenBase, aggregate)
            : string.Equals(
                analysis.BaseTypeName(ctor.Type), aggregate.Type.Name, StringComparison.Ordinal));
        var aggregateDeclared = aggregate.Identity as BoundTypeIdentity.Declared;
        var aggregateDeclaration = aggregateDeclared is not null
            && analysis.DeclarationOf(aggregate)?.Declaration is ShapeDecl or EntityDecl;
        if (_csharpEmissionPath && aggregateDeclaration && namesAggregate
            && aggregateDeclared is { } declared
            && (headless || !string.Equals(ctor.Type.Name, declared.Name, StringComparison.Ordinal)))
        {
            ctor = ctor with
            {
                Type = ctor.Type with
                {
                    Name = EmittedUnionName(declared.Name, declared.ModuleName),
                    TypeArgs = aggregate.Type.TypeArgs,
                },
            };
        }
        if (scalar is null && (!aggregateDeclaration || !namesAggregate))
            return ctor;
        BoundType? FieldType(string name) =>
            scalar is null ? analysis.MemberTypeOf(aggregate, name)
            : ScalarMemberPatterns.Reads(scalar, name)
                ? ScalarMemberPatterns.MemberTypeOf(
                    scalarMeaning!.Scalar, name, ctor.Location, analysis)
                : null;
        return ctor with
        {
            Assignments = ctor.Assignments
                .Select(a => a.Path.Count == 1
                             && (a.Value is ConstructExpr or CallExpr or SomeExpr or NoneExpr or QualifiedIdentifierExpr
                                     or BindingPattern
                                 || IsCaseName(a.Value)
                                 || PatternNeedsPrimitiveSubject(a.Value))
                             && FieldType(a.Path[0]) is { } fieldType
                    ? a with { Value = QualifySubPattern(a.Value, fieldType) }
                    : a)
                .ToList(),
        };
    }

    /// <summary>A PascalCase name in a pattern: a case, which binds nothing
    /// (#1241, D16).</summary>
    private static bool IsCaseName(AstNode node) =>
        node is IdentifierExpr { Name: not "_" } id && !Binding.ExpressionTypes.IsValueName(id.Name);

    /// <summary>
    /// Qualifies a destructuring sub-pattern (<c>Box { X: r }</c>,
    /// <c>Box(r)</c>, or one inside <c>Some(…)</c>) against
    /// <paramref name="fieldType"/>, the declared type of the payload field it
    /// sits in, bound in the module that declared that field (#627). A bare
    /// name leaf binds and is left alone. A qualified name naming a variant of
    /// the field's union is a nullary variant head and is qualified like one;
    /// any other qualified name lowers as a constant pattern (#688). On the C#
    /// path, a field typed through an alias wraps the qualified terminal
    /// pattern, or a literal, signed literal or comparison in a <c>Some(…)</c>, in the alias
    /// chain's generated <c>Value</c> property patterns (#679, #1108).
    /// <see cref="Binding.PatternPositions"/> is not reused: it reports leaf
    /// positions, not the interior variant nodes this rewrites.
    /// </summary>
    private static AstNode QualifySubPattern(AstNode subPattern, TypeRef? fieldType)
    {
        if (fieldType is null || _moduleAnalysis is null)
            return subPattern;
        return (subPattern is ConstructExpr or CallExpr or SomeExpr or NoneExpr or QualifiedIdentifierExpr
                   or BindingPattern || IsCaseName(subPattern))
               && (_moduleAnalysis.Typed.PatternSlotOf(subPattern) ?? _moduleAnalysis.BindType(fieldType)) is { } bound
            ? QualifySubPattern(subPattern, bound)
            : subPattern;
    }

    private static AstNode QualifySubPattern(AstNode subPattern, BoundType fieldType)
    {
        if (_moduleAnalysis?.ResolveBaseType(fieldType) is not { } resolved)
            return subPattern;
        if (subPattern is BindingPattern binding)
        {
            var matched = QualifySubPattern(binding.Case, fieldType);
            return ReferenceEquals(matched, binding.Case) ? binding : binding with { Case = matched };
        }
        if (subPattern is ConstructExpr scalarPattern
            && _moduleAnalysis.Typed.ScalarPatternOf(scalarPattern) is not null)
            return QualifyAggregatePattern(scalarPattern, fieldType);
        var qualified = subPattern switch
        {
            SomeExpr some when resolved.Base is
                {
                    Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                    TypeArguments.Count: 1,
                }
                && (some.Value is ConstructExpr or CallExpr or SomeExpr or NoneExpr or QualifiedIdentifierExpr
                        or BindingPattern
                    || IsCaseName(some.Value)
                    || PatternNeedsPrimitiveSubject(some.Value)) =>
                some with { Value = QualifySubPattern(some.Value, resolved.Base.TypeArguments[0]) },
            ConstructExpr ctor when _moduleAnalysis.DeclarationOf(resolved.Base)?.Declaration
                    is ShapeDecl or EntityDecl =>
                QualifyAggregatePattern(ctor, resolved.Base),
            ConstructExpr or CallExpr or QualifiedIdentifierExpr =>
                QualifyVariantPattern(subPattern, ResolveVariantDomain(resolved)),
            // A PascalCase name in a payload is a case of the position's
            // type, never a binding (#1241, D16).
            IdentifierExpr when IsCaseName(subPattern) =>
                QualifyVariantPattern(subPattern, ResolveVariantDomain(resolved)),
            _ => subPattern,
        };
        // The `Value` wrap is the shape of the emitted alias record, so only the
        // C# path writes it; analysis reads the payload as the author wrote it.
        return _csharpEmissionPath ? ThroughAliasValue(qualified, resolved, subPattern) : qualified;
    }

    /// <summary>
    /// Whether, on an emission path, the union <paramref name="unionName"/> of
    /// <paramref name="declaringModule"/> is one this module's import list
    /// leaves out (#694). The verification manifest then emits it by its
    /// global name too, as the C# source emits every foreign union: no bare
    /// name reaches it there.
    /// </summary>
    private static bool HiddenOnEmission(string unionName, string? declaringModule) =>
        _codeGenPath && HiddenHere(unionName, declaringModule);

    /// <summary>Whether this module's import list leaves out the union
    /// <paramref name="unionName"/> of <paramref name="declaringModule"/>: the
    /// name names another declaration here, or none.</summary>
    private static bool HiddenHere(string unionName, string? declaringModule) =>
        declaringModule is not null
        && !string.Equals(declaringModule, _rewrittenModuleName, StringComparison.Ordinal)
        && !string.Equals(
            _variantDomains?.DomainOf(unionName)?.DeclaringModule, declaringModule, StringComparison.Ordinal);

    private static string EmittedUnionName(
        string unionName, string? declaringModule)
    {
        var shadowed = _patternValueNames?.ContainsKey(unionName) == true;
        if (!_csharpEmissionPath && !HiddenOnEmission(unionName, declaringModule)
            || declaringModule is null
            || string.Equals(declaringModule, _rewrittenModuleName, StringComparison.Ordinal) && !shadowed
            || _declaringNamespaces is null
            || !_declaringNamespaces.TryGetValue(declaringModule, out var declaringNamespace))
        {
            return unionName;
        }
        return $"global::{declaringNamespace}.{unionName}";
    }

    /// <summary>
    /// The variant domain a subject / table-column type denotes: the name
    /// itself when it is a union or error, otherwise the domain the END of its
    /// alias chain names (#620). <c>AliasHops</c> is how many <c>.Value</c>
    /// unwraps the emitted subject needs to reach that domain — zero for a
    /// direct union subject, one per alias hop otherwise.
    /// <para>
    /// ONE walk, and it is not here. <paramref name="viaAlias"/> is the entry
    /// <see cref="BuildVisibleAliasIndex"/> already unfolded — each link
    /// resolved in the scope of the module that DECLARED it, import filters
    /// honoured, poisoned on a name the consumer cannot resolve unambiguously —
    /// so this reader takes one lookup rather than re-walking the chain with a
    /// second termination rule. It is also why <see cref="AliasEntry.Owner"/>
    /// is not the scope used below: the chain's terminal name was written by
    /// whoever declared the LAST link, which is
    /// <see cref="AliasEntry.UltimateOwner"/>. Resolving it in the first link's
    /// scope — or the consumer's — is the same class of error as the unscoped
    /// index this replaced, one hop further along.
    /// </para>
    /// <para>
    /// PRECEDENCE IS THE PARAMETER'S, not this method's statement order. A
    /// <see cref="SubjectAlias"/> carries how it was found, and
    /// <see cref="SubjectAlias.OutranksVisibleNames"/> is the whole rule: an
    /// entry keyed by the declared OCCURRENCE names the type the subject
    /// actually has, so it beats every simple name the consumer happens to
    /// bind; an entry keyed by simple NAME is itself a consumer-scope lookup
    /// and ranks WITH the consumer's unions, where
    /// <see cref="_unionVariants"/>'s first-wins order decides and a program
    /// declaring both is already TRULIC2003. Reading `type.Name` first would
    /// resolve `Lib.Settings.Current` — typed by a hidden `type Status: Remote`
    /// — as a consumer-local `union Status`, qualifying the arms against the
    /// wrong union with zero <c>.Value</c> hops (CS8121, on a program
    /// analysis accepts).
    /// </para>
    /// <para>
    /// Returns null off the code-gen path, where <see cref="_unionVariants"/>
    /// is not built and pattern qualification is a no-op.
    /// </para>
    /// </summary>
    private static VariantSubjectDomain? ResolveVariantDomain(TypeRef? type, SubjectAlias viaAlias)
    {
        if (type is null || _unionVariants is null)
            return null;

        if (viaAlias.OutranksVisibleNames)
            return TerminalDomain(viaAlias.Entry);

        if (_unionVariants.TryGetValue(type.Name, out var direct))
        {
            // The resolved owner rides along as the payload source for typing
            // arm bindings (#664) — a null owner makes ArmScope bind the
            // sentinel, so every consumer declines rather than guesses.
            var owner = _variantDomains?.DomainOf(type.Name);
            return new VariantSubjectDomain(
                type.Name, direct, 0, owner?.DeclaringModule, owner);
        }

        return TerminalDomain(viaAlias.Entry);
    }

    /// <summary>
    /// The union a table column's bare row patterns are qualified against:
    /// the column's union by its name, unless the binder types the column as
    /// another module's union that this name misses (a local <c>Status</c>
    /// beside a column of an imported one), which is read by its declaration,
    /// as a match subject is.
    /// </summary>
    private static VariantSubjectDomain? ColumnDomain(
        AstNode input, TypeRef? type, IReadOnlyDictionary<string, TypeRef> scope)
    {
        var byName = ResolveVariantDomain(type, SubjectAliasEntry(type));
        return ResolveOwnedType(input, scope).Type is { } owned
               && _moduleAnalysis?.ResolveBaseType(owned) is { Base.Identity: BoundTypeIdentity.Declared declared } resolved
               && !string.Equals(byName?.DeclaringModule, declared.ModuleName, StringComparison.Ordinal)
               && ResolveVariantDomain(resolved) is { } byDeclaration
            ? byDeclaration
            : byName;
    }

    private static VariantSubjectDomain? ResolveVariantDomain(ResolvedBoundType? resolved)
    {
        if (resolved is null || _unionVariants is null)
            return null;

        if (resolved.Base.Identity is BoundTypeIdentity.Declared declared
            && _moduleLookup is not null
            && _moduleLookup.TryGetValue(declared.ModuleName, out var owner))
        {
            return LookupDomain(owner, declared.Name) is { } domain
                ? domain with { AliasHops = resolved.AliasHops }
                : null;
        }

        if (resolved.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
            && _unionVariants.TryGetValue(builtIn.Name, out var variants))
        {
            var domainOwner = _variantDomains?.DomainOf(builtIn.Name);
            return new VariantSubjectDomain(
                builtIn.Name, variants, resolved.AliasHops,
                domainOwner?.DeclaringModule, domainOwner);
        }

        return null;
    }

    /// <summary>
    /// The domain an already-unfolded alias entry ENDS at, resolved in the
    /// scope of whoever declared its last link, with the chain's own
    /// <c>.Value</c> hop count attached. One lookup, no walk.
    /// </summary>
    private static VariantSubjectDomain? TerminalDomain(AliasEntry? entry)
    {
        if (entry is null || string.IsNullOrEmpty(entry.UltimateBase.Name))
            return null;

        var terminal = LookupDomain(entry.UltimateOwner, entry.UltimateBase.Name);
        return terminal is null ? null : terminal with { AliasHops = entry.Depth };
    }

    /// <summary>
    /// The variant domain <paramref name="name"/> denotes inside
    /// <paramref name="scopeModule"/>. The module being rewritten answers from
    /// the index the emitter already built; any other module gets its own,
    /// because a chain that ends outside the consumer's scope must have its
    /// terminal name resolved where that link was written.
    /// </summary>
    private static VariantSubjectDomain? LookupDomain(ModuleDecl scopeModule, string name)
    {
        var index = string.Equals(scopeModule.Name, _rewrittenModuleName, StringComparison.Ordinal)
            ? _variantDomains
            : DomainsVisibleIn(scopeModule.Name);
        var found = index?.DomainOf(name);
        return found is null
            ? null
            : new VariantSubjectDomain(
                found.Name,
                new HashSet<string>(found.EffectiveVariants.Select(v => v.Name), StringComparer.Ordinal),
                0,
                found.DeclaringModule,
                found);
    }

    /// <summary>The variant domains visible inside <paramref name="moduleName"/>,
    /// built once per rewrite and cached.</summary>
    private static VariantDomainIndex? DomainsVisibleIn(string moduleName)
    {
        if (_domainsByModule is null || _moduleLookup is null)
            return null;
        if (_domainsByModule.TryGetValue(moduleName, out var cached))
            return cached;
        if (!_moduleLookup.TryGetValue(moduleName, out var declaring))
            return null;
        var built = VariantDomains.BuildIndex(declaring, null, _moduleLookup);
        _domainsByModule[moduleName] = built;
        return built;
    }

    /// <summary>The union a match subject / table column denotes, its variant
    /// names, the number of alias <c>.Value</c> unwraps between the two, and
    /// the resolved <see cref="VariantDomain"/> (#613's owner) — the payload
    /// source for typing arm bindings (#664). <see cref="Owner"/> is null only
    /// when the owner index is unavailable; every consumer must decline
    /// (bind nothing) rather than guess.</summary>
    /// <param name="Handling">The error union of a handling-form subject, whose
    /// kind patterns are lowered through the module that declares it
    /// (<see cref="ModuleAnalysis.HandlingQualifierNames"/>).</param>
    /// <param name="Parts">For a handling-form subject of several owners
    /// (<see cref="RejectionHandling.Owners"/>): each owner's domain, which an
    /// arm naming one of its kinds is qualified against.</param>
    private sealed record VariantSubjectDomain(
        string UnionName, HashSet<string> Variants, int AliasHops, string? DeclaringModule,
        VariantDomain? Owner = null, bool Handling = false, IReadOnlyList<VariantSubjectDomain>? Parts = null);

    /// <summary>
    /// The scope a match arm's guard/body (or a table row's result) see: the
    /// outer scope with the pattern's payload bindings threaded in (#664),
    /// mirroring the binder's <see cref="Binding.ExpressionTypes.ExtendWithArmBindings"/>.
    /// A positional binding takes the matched variant's i-th declared payload
    /// field type, a named binding that field's declared type — both read from
    /// the subject's variant domain (#613's owner), never guessed. A binding
    /// whose type cannot be positively resolved (unknown subject domain, a
    /// NESTED binder position, a wrong-arity extra) is bound to the opaque
    /// <see cref="UnresolvedArmBindingType"/> sentinel rather than left bound
    /// to an outer shadowed type: downstream resolution declines honestly
    /// (nothing resolves through the sentinel) while the name still reads as
    /// a value, so a binding named like a visible union cannot be re-bound to
    /// the union by <see cref="VariantValueUnionType"/>. Returns
    /// <paramref name="scope"/> itself when the pattern binds nothing.
    /// </summary>
    private static Dictionary<string, TypeRef> ArmScope(
        Dictionary<string, TypeRef> scope, AstNode pattern, VariantSubjectDomain? domain,
        TypeRef? subjectType = null)
    {
        // A case that binds (#1241, D16): the case's own bindings, then the
        // name, which holds the value the case matches. The wildcard case,
        // `Some`, `None` and a headless destructure hold the subject; a
        // variant holds its case, whose fields are its payload.
        if (pattern is BindingPattern binding)
        {
            var inner = ArmScope(scope, binding.Case, domain, subjectType);
            var bindingScope = ReferenceEquals(inner, scope) ? CopyScope(scope) : inner;
            bindingScope[binding.Name.Name] = CaseBinderType(binding.Case, domain, subjectType) ?? UnresolvedArmBindingType;
            return bindingScope;
        }
        var bindsAnything = false;
        foreach (var _ in Binding.ExpressionTypes.ArmBoundNames(pattern))
        {
            bindsAnything = true;
            break;
        }
        if (!bindsAnything)
            return scope;

        var armScope = CopyScope(scope);
        var variantName = MatchArmSubsumption.VariantName(pattern);
        var payload = variantName is null ? null : domain?.Owner?.PayloadOf(variantName);

        void Bind(string name, TypeRef? type)
        {
            if (name == "_") return;
            armScope[name] = type ?? UnresolvedArmBindingType;
        }

        // A nested binder (`Holds(Box(r))`, `Holds(Some(x))`) rebinds its name
        // like a top-level one. Typing it needs the type at the position it
        // sits in, which is the enclosing field's — so the sub-pattern is
        // walked down against that field's type. The sentinel is the residual
        // for what the walk cannot follow: nothing resolves through it, but
        // the name stays a value, so an absent name never resolves in the
        // ENCLOSING scope instead.
        void BindNested(AstNode subPattern, TypeRef? fieldType)
        {
            foreach (var nested in Binding.ExpressionTypes.ArmBoundNames(subPattern))
                Bind(nested, BinderType(subPattern, fieldType, nested));
        }

        switch (pattern)
        {
            case CallExpr call:
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var fieldType = payload is not null && i < payload.Count ? payload[i].Type : null;
                    if (call.Arguments[i] is IdentifierExpr id)
                        Bind(id.Name, fieldType);
                    else
                        BindNested(call.Arguments[i], fieldType);
                }
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                {
                    if (assignment is FieldAssignment { Path.Count: 1 } fa && fa.Value is IdentifierExpr id)
                        Bind(id.Name, payload?.FirstOrDefault(f => f.Name == fa.Path[0])?.Type);
                    else if (assignment is FieldAssignment nested)
                        BindNested(nested.Value, nested.Path.Count == 1
                            ? payload?.FirstOrDefault(f => f.Name == nested.Path[0])?.Type
                            : null);
                }
                break;
            // `Some(x)` is its own node, not a call over `Some`, and this is the
            // third switch over what an arm binds. Its payload type is the
            // subject's type argument, which `MatchArmSubsumption.VariantName`
            // does not answer for the kind, so `BinderType` reads it off the
            // subject's type; a subject with no type leaves the sentinel. So
            // `Some(e)` over `m.min(f)` binds an entry (#1103).
            // The top-level binder is spelled out rather than left to
            // `BindNested`: that routes through `ArmBoundNames`, which reads a
            // bare `IdentifierExpr` as a pattern that binds nothing, so
            // `Some(x)` would bind NOTHING — and an absent name resolves in the
            // enclosing scope, which is the silent under-typing this reader
            // exists to avoid.
            case SomeExpr some:
                if (some.Value is IdentifierExpr bound) Bind(bound.Name, BinderType(some, subjectType, bound.Name));
                else BindNested(some.Value, subjectType is { Name: "Option", TypeArgs.Count: 1 } option
                    ? option.TypeArgs[0]
                    : null);
                break;
        }
        return armScope;
    }

    /// <summary>
    /// The type the name of a case that binds holds, in the rewrite's scope:
    /// the subject for the wildcard case, <c>Some</c>, <c>None</c> and a
    /// headless destructure; for a variant, a type occurrence whose fields
    /// are the variant's payload (registered in <see cref="_fieldsByTypeRef"/>),
    /// so a member read off the name resolves; null where nothing is known.
    /// </summary>
    private static TypeRef? CaseBinderType(AstNode matched, VariantSubjectDomain? domain, TypeRef? subjectType)
    {
        if (matched is IdentifierExpr { Name: "_" } or SomeExpr or NoneExpr or ConstructExpr { Bare: true })
            return subjectType;
        if (MatchArmSubsumption.VariantName(matched) is not { } variant
            || domain?.Owner is not { } owner
            || !owner.Declares(variant))
            return null;
        if (domain.Owner.IsEnum)
            return subjectType;
        var caseType = new TypeRef($"{domain.UnionName}.{variant}", [], matched.Location);
        if (_fieldsByTypeRef is not null && owner.PayloadOf(variant) is { } payload)
            _fieldsByTypeRef[caseType] = payload;
        (_caseBinderDomains ??= new Dictionary<TypeRef, VariantSubjectDomain>(TypeRefIdentity.Instance))[caseType] = domain;
        return caseType;
    }

    /// <summary>
    /// Adds the alias <c>.Value</c> unwraps an already-lowered match subject
    /// needs for its arms' patterns to apply, in the three cases the emitted C#
    /// needs them:
    /// <list type="bullet">
    ///   <item>any arm uses a comparison or literal pattern (#289) — C# permits
    ///   relational and constant patterns only over primitives, so a
    ///   predicate-dispatch match over an alias (e.g. <c>Money</c>) must switch
    ///   on the base value, the same rewrite a decision-table input receives;</item>
    ///   <item>the subject is an alias over a UNION and an arm names one of its
    ///   variants (#620). The alias emits as a <c>readonly record struct</c>
    ///   wrapping the union, and a C# type pattern does not see through the
    ///   implicit conversion — so an unwrapped subject produced CS8121 for a
    ///   positional arm, CS9135 for a qualified one, and (with the pattern left
    ///   bare for want of a resolved union) CS0103 for a nullary one.</item>
    ///   <item>the subject is an alias over an <c>Option</c> and an arm is a
    ///   <c>Some</c> or <c>None</c> pattern (#1146), which tests the
    ///   <c>Option</c> the record wraps.</item>
    /// </list>
    /// The first two are disjoint: an alias whose chain ends in a union carries no
    /// primitive to compare against, and one ending in a primitive names no
    /// variants. <paramref name="qualifiedArms"/> are the arms AFTER
    /// qualification, so "an arm names a variant" is read off the rewritten
    /// pattern rather than guessed from the source spelling.
    /// <para>
    /// Takes the LOWERED subject rather than lowering it: the caller must lower
    /// before typing (#602), so this step never sees the pre-lowering
    /// node and cannot disagree with the type the caller resolved.
    /// </para>
    /// </summary>
    private static AstNode MaybeUnwrapMatchSubject(
        MatchExpr match,
        AstNode loweredSubject,
        TypeRef? subjectType,
        AliasEntry? subjectAlias,
        int? ownedAliasHops,
        VariantSubjectDomain? domain,
        IReadOnlyList<MatchArm> qualifiedArms,
        int optionAliasHops)
    {
        if (!_codeGenPath)
            return loweredSubject;

        // An alias over an `Option` emits as a record wrapping the `Option`, and
        // a `Some` or `None` pattern tests the `Option` itself (#1146).
        if (optionAliasHops > 0 && qualifiedArms.Any(a => a.Pattern is SomeExpr or NoneExpr))
            return UnwrapAlias(loweredSubject, optionAliasHops, match.Subject.Location);

        if (domain is { AliasHops: > 0 } aliased
            && qualifiedArms.Any(a => NamesVariantOf(a.Pattern, aliased)))
        {
            return UnwrapAlias(loweredSubject, aliased.AliasHops, match.Subject.Location);
        }

        // The DEPTH comes from the entry the subject actually resolved through —
        // the field-keyed one when the subject is a member access, so a field
        // typed by an alias the consumer cannot name still unwraps (#602).
        var primitiveAliasHops = ownedAliasHops ?? subjectAlias?.Depth ?? 0;
        if (subjectType is not null && primitiveAliasHops > 0
            && match.Arms.Any(a => PatternNeedsPrimitiveSubject(a.Pattern)))
        {
            return UnwrapAlias(loweredSubject, primitiveAliasHops, match.Subject.Location);
        }

        return loweredSubject;
    }

    /// <summary>
    /// Whether a pattern names the whole value it matches: a lowercase name at
    /// the top (#1241, D16), or a name around a scalar pattern the typing pass
    /// recorded (`Name whole { Length: n }`). Either reads the subject as its
    /// type states, so the subject keeps its alias, and the emitter reads the
    /// name through the alias chain to the head's type.
    /// </summary>
    private static bool HoldsTheWholeValue(AstNode pattern) =>
        Binding.ExpressionTypes.TopBinder(pattern) is not null
        || pattern is BindingPattern { Case: var @case }
           && _moduleAnalysis?.Typed.ScalarPatternOf(@case) is not null;

    /// <summary>
    /// <paramref name="pattern"/> read through the <c>Value</c> of each alias
    /// on <paramref name="subject"/>'s chain, outermost first: the shape of
    /// the emitted alias record, as a payload field typed by an alias reads
    /// (<see cref="QualifySubPattern(AstNode, BoundType)"/>).
    /// </summary>
    private static AstNode ThroughAliasValue(AstNode pattern, ResolvedBoundType subject, AstNode? source = null)
    {
        source ??= pattern;
        if (_moduleAnalysis is { } analysis
            && analysis.Typed.ScalarPatternOf(source) is not null)
            return pattern;
        var overOption = subject.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" };
        var wrapped = pattern;
        for (var i = subject.AliasPath.Count - 2; i >= 0; i--)
        {
            var alias = subject.AliasPath[i];
            var type = _csharpEmissionPath && alias.Identity is BoundTypeIdentity.Declared declared
                ? alias.Type with { Name = EmittedUnionName(declared.Name, declared.ModuleName) }
                : alias.Type;
            wrapped = new ConstructExpr(
                type,
                [new FieldAssignment(["Value"], wrapped, source.Location)],
                source.Location) { End = source.End, OptionAliasWrap = overOption };
        }
        return wrapped;
    }

    /// <summary>
    /// Whether an ALREADY-QUALIFIED pattern names a variant of
    /// <paramref name="domain"/> — the <c>Union.Variants.Variant</c> form
    /// <see cref="QualifyVariantPattern"/> produces, in its identifier,
    /// named-record and positional spellings, or the <c>Enum.Member</c> form
    /// of an enum, whose member lowers to a host enum constant that matches
    /// the enum and not the alias record over it (#1130). Reading the qualified pattern
    /// rather than the source one means a pattern the qualifier declined (a
    /// wildcard, a literal, a foreign qualifier left verbatim) does not drag
    /// the subject through an unwrap the emitted arm would then not match.
    /// </summary>
    private static bool NamesVariantOf(AstNode pattern, VariantSubjectDomain domain) =>
        domain.Owner?.IsEnum == true
            ? pattern is QualifiedIdentifierExpr { Parts.Count: 2 } member
              && NamesOwner(member.Parts[0], domain.UnionName)
              && domain.Variants.Contains(member.Parts[1])
            : NamesVariantOf(pattern, domain.UnionName);

    private static bool NamesOwner(string emitted, string unionName) =>
        emitted == unionName || emitted.EndsWith($".{unionName}", StringComparison.Ordinal);

    private static bool NamesVariantOf(AstNode pattern, string unionName) => pattern switch
    {
        QualifiedIdentifierExpr { Parts.Count: 3 } qid =>
            (qid.Parts[0] == unionName
             || qid.Parts[0].EndsWith($".{unionName}", StringComparison.Ordinal))
            && qid.Parts[1] == "Variants",
        ConstructExpr ctor =>
            ctor.Type.Name.StartsWith($"{unionName}.Variants.", StringComparison.Ordinal)
            // Only the rewrite writes a dotted owner, and it spells it globally.
            || ctor.Type.Name.StartsWith("global::", StringComparison.Ordinal)
               && ctor.Type.Name.IndexOf($".{unionName}.Variants.", StringComparison.Ordinal) >= 0,
        CallExpr call => NamesVariantOf(call.Target, unionName),
        _ => false,
    };

    /// <summary>
    /// The alias chain a type OCCURRENCE resolves through — the ONE reader for
    /// "is this an alias, and how deep". It is
    /// <see cref="SubjectAliasEntry"/>'s answer, so identity outranks the
    /// consumer's simple names here exactly as it does for a match subject: a
    /// field typed by a hidden <c>type Money: Integer</c> unwrapped by the
    /// consumer's own two-link <c>Money</c> emitted <c>.Value.Value</c> over a
    /// <c>long</c> (CS1061), on a program analysis accepts.
    /// </summary>
    private static AliasEntry? AliasChainOf(TypeRef? type) => SubjectAliasEntry(type).Entry;

    /// <summary>Wraps <paramref name="subject"/> in <paramref name="depth"/>
    /// nested <c>.Value</c> accesses to reach an alias chain's primitive.</summary>
    private static AstNode UnwrapAlias(AstNode subject, int depth, SourceLocation location)
    {
        for (var i = 0; i < depth; i++)
            subject = new MemberAccessExpr(subject, "Value", location);
        return subject;
    }

    private static bool IsComparisonOperator(string op) =>
        op is "==" or "!=" or "<" or "<=" or ">" or ">=";

    /// <summary>
    /// One visible alias, with its chain already unfolded: the base the author
    /// wrote, the type the chain ENDS at, and how many <c>.Value</c> unwraps
    /// reach it. Resolved once at index-build time so every reader — the
    /// <c>.Value</c> unwraps, <see cref="AliasChainOf"/> and
    /// <see cref="ResolvesToBoolean"/> — reads one answer instead of walking
    /// separately and disagreeing (#602).
    /// </summary>
    /// <param name="Owner">
    /// The module that DECLARED this alias — not the one that can name it. The
    /// walk below already hops through it (an alias's chain unfolds in its
    /// declaring module's scope, never the consumer's), and it is surfaced on
    /// the entry so any other index that has to continue resolution from a
    /// visible name has the scope to continue it IN. Without it the hand-off
    /// has nothing to hand off to and a filtered-out intermediate silently ends
    /// the resolution — the shape of #602 and of #639's union-index
    /// mirror.
    /// </param>
    /// <param name="UltimateOwner">
    /// The module that declared the LAST link, and therefore the scope
    /// <see cref="UltimateBase"/> is written in. <see cref="Owner"/> answers
    /// "where does this chain START"; a reader that has to resolve what the
    /// chain ENDS at needs the other end, and the two differ the moment a chain
    /// crosses a module. Handing the terminal name to the first link's scope is
    /// the round-3 mistake displaced by one hop, which is why both ends are on
    /// the entry rather than one being inferred from the other.
    /// </param>
    private sealed record AliasEntry(
        TypeRef Base, TypeRef UltimateBase, int Depth, ModuleDecl Owner, ModuleDecl UltimateOwner);

    /// <summary>
    /// Constrained type aliases <b>visible to this module</b>, each with its
    /// chain unfolded. Two different questions, kept apart on purpose:
    /// <list type="number">
    ///   <item><b>Visibility</b> — which simple names may the CONSUMER spell?
    ///   Its own declarations plus its <b>direct</b> imports, each import's type
    ///   filter honored; the same rule <see cref="VariantDomains.BuildIndex"/>
    ///   applies to variant domains and the symbol table enforces for
    ///   everything (imports are not transitive). Poison-on-conflict lives
    ///   here, because ambiguity is a property of what the consumer can
    ///   name.</item>
    ///   <item><b>Unfolding</b> — how does a visible alias unwrap? Each hop
    ///   continues in the DECLARING module's own scope, never the consumer's.
    ///   A chain's intermediate links are internal to the module that declares
    ///   them: <c>type Bit: Boolean; type Flag: Bit</c> exported through
    ///   <c>import B { Flag }</c> still unfolds two links deep, even though the
    ///   consumer cannot name <c>Bit</c> and an unrelated <c>Bit</c> elsewhere
    ///   cannot poison it.</item>
    /// </list>
    /// <para>
    /// Gating the unfolding on the consumer's import filter — as the first
    /// scoped version did — broke exactly that case: the walk stopped at the
    /// filtered-out intermediate, so the subject was unwrapped once instead of
    /// twice and Boolean literal patterns landed on the wrapper (CS9135), on a
    /// legal import (#602). Indexing the intermediates into the
    /// consumer's flat map would have been the wrong repair: it would subject
    /// <c>Bit</c> to poison-on-conflict against names the consumer can spell,
    /// letting an unrelated alias break a chain that is entirely internal to
    /// its own module. Both mistakes are the same one — one map answering two
    /// questions — which is also the shape of the defect this index replaced,
    /// where "is this an alias" and "what is its base" came from a
    /// project-wide first-wins map and disagreed.
    /// </para>
    /// <para>
    /// Scoping the VISIBILITY half is what fixed that: a project-wide index
    /// keyed by the simple name resolved the wrong declaration whenever two
    /// modules declare an alias of the same name, with the winner chosen by the
    /// module ORDER <c>CodeGenPipeline.EmitProject</c> sorts into. Measured:
    /// an unimported <c>type Flag: Integer</c> made an imported
    /// <c>type Flag: Boolean</c> read as non-Boolean while still unwrapping to
    /// <c>bool</c> (CS8510), and an unimported alias-over-alias made the unwrap
    /// depth answer 2 for a depth-1 subject (CS1061), with no Boolean involved.
    /// </para>
    /// <para>
    /// Same name, SAME base is a harmless duplicate and resolves; different
    /// bases are POISONED — the name is dropped, so every reader declines
    /// together rather than one answering "it is an alias" while another
    /// answers a base the author never wrote. A chain that reaches a name
    /// poisoned in its own declaring module is dropped for the same reason:
    /// its depth is not knowable, and a partial unwrap is worse than none.
    /// </para>
    /// <para>
    /// That branch is DEFENSIVE, not load-bearing for accepted code: measured
    /// (#602), a program where two same-named aliases are both
    /// visible is already refused before codegen — TRULIC2003 when a local
    /// declaration collides with an import, TRULIC2082 when two imports
    /// collide — so no analysis-clean program reaches it. It stays because this
    /// rewriter also runs on ASTs that are NOT analysis-clean (the LSP's live
    /// path mid-edit, VC generation), where answering "ambiguous, decline" beats
    /// answering with whichever declaration happened to be indexed first.
    /// </para>
    /// </summary>
    private static Dictionary<string, AliasEntry> BuildVisibleAliasIndex(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        var lookup = moduleLookup
            ?? (allModules is not null ? BuildModuleLookup(allModules) : null);

        // One scope per module, built on demand and reused across hops. Keyed by
        // module NAME, matching the lookup a hop resolves its owner through.
        var scopes = new Dictionary<string, AliasScope>(StringComparer.Ordinal);
        AliasScope ScopeOf(ModuleDecl m)
        {
            if (scopes.TryGetValue(m.Name, out var cached))
                return cached;
            var built = BuildAliasScope(m, lookup);
            scopes[m.Name] = built;
            return built;
        }

        var consumerScope = ScopeOf(module);
        var index = new Dictionary<string, AliasEntry>(StringComparer.Ordinal);

        // A field's declared type is hop 1 of a resolution that BEGAN inside the
        // module declaring the field, so the consumer's import filter gets no
        // vote on it — `shape Settings { Enabled: Flag }` exported through
        // `import B { Settings }` still unfolds `Flag`. Kept in its OWN map,
        // keyed by the declared `TypeRef`'s IDENTITY, because the name may be
        // one the consumer cannot spell: merging it into the visible-names map
        // lets an unrelated consumer alias of the same name poison it.
        var byTypeRef = new Dictionary<TypeRef, AliasEntry>(TypeRefIdentity.Instance);
        var notAlias = new HashSet<TypeRef>(TypeRefIdentity.Instance);
        var fieldsByTypeRef = new Dictionary<TypeRef, IReadOnlyList<FieldDecl>>(TypeRefIdentity.Instance);

        // Aggregates each module can see, by name — the scope a type written IN
        // that module unfolds in. Built on demand; a hop never consults the
        // consumer's scope, which is the whole point of the rule.
        var aggregates = new Dictionary<string, Dictionary<string, (IReadOnlyList<FieldDecl> Fields, IReadOnlyList<string> TypeParams, ModuleDecl Owner)>>(StringComparer.Ordinal);
        Dictionary<string, (IReadOnlyList<FieldDecl> Fields, IReadOnlyList<string> TypeParams, ModuleDecl Owner)> AggregatesOf(ModuleDecl m)
        {
            if (aggregates.TryGetValue(m.Name, out var cached))
                return cached;
            var built = new Dictionary<string, (IReadOnlyList<FieldDecl>, IReadOnlyList<string>, ModuleDecl)>(StringComparer.Ordinal);
            foreach (var (d, o) in VisibleDeclarations(m, allModules, moduleLookup))
            {
                var (name, fields, typeParams) = d switch
                {
                    ShapeDecl sd => (sd.Name, (IReadOnlyList<FieldDecl>?)sd.Fields, sd.TypeParams),
                    EntityDecl ed => (ed.Name, ed.Fields, ed.TypeParams),
                    TraitDecl td => (td.Name, td.Fields, (IReadOnlyList<string>)Array.Empty<string>()),
                    _ => (null, null, null),
                };
                if (name is not null && fields is not null && typeParams is not null && !built.ContainsKey(name))
                    built[name] = (fields, typeParams, o);
            }
            aggregates[m.Name] = built;
            return built;
        }

        // The unfolding walk. A field's declared type is hop 1 of a resolution
        // that BEGAN in the module declaring the field, so each hop resolves in
        // its own owner's scope and the walk continues into types the consumer
        // never imported. `byTypeRef` doubles as the visited set for the alias
        // half; `fieldsByTypeRef` for the aggregate half, which is what bounds
        // the walk on a recursive shape.
        var pending = new Queue<(TypeRef Type, ModuleDecl Owner)>();
        var synthesized = new HashSet<TypeRef>(TypeRefIdentity.Instance);
        void SeedType(TypeRef? type, ModuleDecl owner)
        {
            if (type is null || string.IsNullOrEmpty(type.Name))
                return;
            if (!byTypeRef.ContainsKey(type) && !notAlias.Contains(type))
            {
                if (ResolveChain(owner, type.Name, ScopeOf, lookup) is { } resolved)
                    byTypeRef[type] = resolved;
                else
                    notAlias.Add(type);
            }
            if (!fieldsByTypeRef.ContainsKey(type))
                pending.Enqueue((type, owner));
            // A type ARGUMENT is written in the same module as the type that
            // carries it, so `List<Flag>` seeds `Flag` with the same owner. An
            // element read hands that occurrence back (#602), and
            // without this seeding it would arrive with no provenance and fall
            // back to the consumer's names — the round-11 defect one construct
            // over.
            foreach (var argument in type.TypeArgs)
                SeedType(argument, owner);
        }

        // Named `example` values, keyed by the `Owner.Example` spelling a body
        // writes them as. The aggregate's own name gets a synthesized TypeRef
        // OCCURRENCE, seeded like any declared one, so a hop off the example
        // unfolds in the module that declared the aggregate rather than in the
        // consumer's scope.
        var exampleTypes = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        void SeedExamples(string name, IReadOnlyList<ExampleBlock> examples, ModuleDecl owner, SourceLocation location)
        {
            if (examples.Count == 0)
                return;
            var self = TypeRef.Simple(name, location);
            SeedType(self, owner);
            foreach (var example in examples)
            {
                var key = $"{name}.{example.Name}";
                if (example.Type is { } spelled)
                    SeedType(spelled, owner);
                if (!exampleTypes.ContainsKey(key))
                    exampleTypes[key] = example.Type ?? self;
            }
        }

        // Variant PAYLOAD occurrences, seeded through the variant-domain owner
        // (#613) rather than by reading declarations. `VisibleDeclarations`
        // deliberately excludes variant-carrying kinds —
        // `VariantOwnershipRatchetTests` refuses a second answer to "what
        // variants exist" — so reading them here would leave a payload's
        // declared type with no owner-provenance entry: a payload typed by a
        // library-private `Flag: Boolean` falls back to the consumer's visible
        // names, where the name is absent by design, and the arm binding loses
        // its alias depth (CS9135) or its variant qualification (CS0103).
        //
        // Reading `EffectiveVariants` is what keeps this on the owner's side of
        // that boundary: it is the set the emitted type actually carries,
        // including the injected `Unexpected`, so a payload the
        // author never wrote is seeded exactly like one they did.
        if (_variantDomains is not null)
        {
            foreach (var domain in _variantDomains.Domains)
            {
                var declaring = domain.DeclaringModule is not null && lookup is not null
                    && lookup.TryGetValue(domain.DeclaringModule, out var domainOwner)
                        ? domainOwner
                        : module;
                foreach (var variant in domain.EffectiveVariants)
                    foreach (var payload in variant.Fields)
                        SeedType(payload.Type, declaring);
            }
        }

        foreach (var (decl, owner) in VisibleDeclarations(module, allModules, moduleLookup))
        {
            switch (decl)
            {
                case ShapeDecl sd:
                    foreach (var f in sd.Fields) SeedType(f.Type, owner);
                    SeedExamples(sd.Name, sd.Examples, owner, sd.Location);
                    break;
                case EntityDecl ed:
                    foreach (var f in ed.Fields) SeedType(f.Type, owner);
                    SeedExamples(ed.Name, ed.Examples, owner, ed.Location);
                    break;
                case TraitDecl td:
                    foreach (var f in td.Fields) SeedType(f.Type, owner);
                    break;
                case FunctionDecl fd:
                    // A call result carries the callee's OWN return-type
                    // occurrence, so it resolves where the callee was written.
                    SeedType(fd.ReturnType, owner);
                    // A parameter's own occurrence, so a hop off `b: Box<Flag>`
                    // reads the instantiated field as an example's does.
                    foreach (var parameter in fd.Params)
                        SeedType(parameter.Type, owner);
                    break;
            }
        }

        while (pending.Count > 0)
        {
            var (type, owner) = pending.Dequeue();
            if (fieldsByTypeRef.ContainsKey(type))
                continue;
            if (!AggregatesOf(owner).TryGetValue(type.Name, out var hit))
                continue;
            // An instantiation (`Box<Flag>`, an example's spelled type) reads its
            // fields at the arguments it writes (#700). The argument occurrence
            // itself takes the parameter's place, so it keeps the provenance it
            // was seeded with: the module that wrote `Box<Flag>`.
            // Only a WRITTEN instantiation is substituted. A type the substitution
            // itself built keeps its declared fields, which bounds the walk on a
            // recursive generic (`Next: Node<Node<T>>` builds a new type per hop).
            var fields = synthesized.Contains(type)
                ? hit.Fields
                : InstantiatedFields(hit.Fields, hit.TypeParams, type, synthesized);
            fieldsByTypeRef[type] = fields;
            // Continue from the module that DECLARED the aggregate, so the next
            // hop unfolds where IT was written rather than where we arrived from.
            foreach (var f in fields)
                SeedType(f.Type, hit.Owner);
        }

        _aliasByTypeRef = byTypeRef;
        _notAliasByTypeRef = notAlias;
        _fieldsByTypeRef = fieldsByTypeRef;
        _exampleTypes = exampleTypes;
        foreach (var pair in consumerScope.Visible)
        {
            // The SAME walk the field-occurrence half runs, started in the
            // consumer's scope instead of a field owner's. Two walks over one
            // chain is the shape that lets a hop count and a terminal name
            // disagree, and there is nothing about "the consumer wrote this
            // name" that changes how the chain unfolds.
            if (ResolveChain(module, pair.Key, ScopeOf, lookup) is { } resolved)
                index[pair.Key] = resolved;
        }

        return index;
    }

    /// <summary>
    /// Unfolds <paramref name="name"/> starting in <paramref name="startModule"/>'s
    /// scope, each hop continuing in the scope of the module that DECLARED that
    /// link — the one walk behind both the consumer's own aliases and the types
    /// its visible fields are declared with. Null when the name is not an alias
    /// there, or when the chain reaches a name its own declaring module cannot
    /// resolve unambiguously, because a partial unwrap is worse than none.
    /// <para>
    /// Termination and scope continuation come from
    /// <see cref="VariantDomains.ResolveThroughAliases{TDomain}"/>, which owns
    /// both (#639). This pass supplies only the LOOKUP — what does this name
    /// bind in this scope — because that is the one thing about it that is
    /// genuinely its own: an emitter-side scope with poison-on-conflict, built
    /// from declarations rather than a symbol table. It resolves to no
    /// <c>TDomain</c> at all; the answer is the chain's end, captured per hop,
    /// with the owner's hop count as the <c>.Value</c> unwrap depth. A walk that
    /// stops for a different reason than every other walk is precisely how a hop
    /// count and a terminal name come to disagree.
    /// </para>
    /// </summary>
    private static AliasEntry? ResolveChain(
        ModuleDecl startModule,
        string name,
        Func<ModuleDecl, AliasScope> scopeOf,
        IReadOnlyDictionary<string, ModuleDecl>? lookup)
    {
        var startScope = scopeOf(startModule);
        if (!startScope.Visible.TryGetValue(name, out var first))
            return null;

        var poisoned = false;
        var ultimate = first.Base;
        var ultimateOwner = first.Owner;

        (object? Domain, TypeRef? AliasBase, string? DeclaringModule) Step(AliasScope scope, string current)
        {
            // A name this scope cannot resolve unambiguously ends the whole
            // resolution rather than the chain: a partial unwrap emits the wrong
            // number of `.Value` accesses, which is worse than none.
            if (scope.Poisoned.Contains(current))
            {
                poisoned = true;
                return (null, null, null);
            }
            // `current` is never null or empty: a malformed base name ends the
            // walk at its OWNER (`VariantDomains.ResolveThroughAliases`), which
            // is the one place that decides what the next hop is called. This
            // step guarded it locally for one round and the guard was dropped in
            // the next — a rule kept in a consumer is a rule one edit from
            // gone, and it covered one of the owner's five consumers.
            if (!scope.Visible.TryGetValue(current, out var link))
                return (null, null, null);
            // The terminal travels with the walk: the chain's end is whatever
            // the LAST hop read, in the scope that hop read it in. Reading it
            // back in `first.Owner`'s scope — or the consumer's — is the round-3
            // mistake one hop along.
            ultimate = link.Base;
            ultimateOwner = link.Owner;
            return (null, link.Base, link.Owner.Name);
        }

        VariantDomains.ResolveThroughAliases<object>(
            name,
            startModule.Name,
            stepAtHome: current => Step(startScope, current),
            stepInDeclaringModule: (current, scopeModule) =>
                lookup is not null && lookup.TryGetValue(scopeModule, out var owner)
                    ? Step(scopeOf(owner), current)
                    : (null, null, null),
            out var depth);

        return poisoned || depth == 0
            ? null
            : new AliasEntry(first.Base, ultimate, depth, first.Owner, ultimateOwner);
    }

    /// <summary>
    /// Reference identity for <c>TypeRef</c>. The record's own equality is
    /// structural, which is exactly wrong here: two occurrences of the name
    /// `Flag` in different modules compare EQUAL under it and would collapse
    /// into one entry, re-creating by the back door the name-keyed collision
    /// this map exists to avoid.
    /// </summary>
    private sealed class TypeRefIdentity : IEqualityComparer<TypeRef>
    {
        public static readonly TypeRefIdentity Instance = new();
        public bool Equals(TypeRef? x, TypeRef? y) => ReferenceEquals(x, y);
        public int GetHashCode(TypeRef obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>
    /// Reference equality over declarations, for the same reason
    /// <see cref="TypeRefIdentity"/> exists: <c>FunctionDecl</c> is a record, and
    /// its generated equality would collapse two structurally identical
    /// declarations from different modules into one entry — which is the very
    /// conflation <see cref="_calleeOwners"/> is there to prevent.
    /// </summary>
    private sealed class FunctionDeclIdentity : IEqualityComparer<FunctionDecl>
    {
        public static readonly FunctionDeclIdentity Instance = new();
        public bool Equals(FunctionDecl? x, FunctionDecl? y) => ReferenceEquals(x, y);
        public int GetHashCode(FunctionDecl obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>One module's alias scope: the aliases it can name, and the names
    /// it cannot resolve because two visible declarations disagree.</summary>
    private sealed record AliasScope(
        Dictionary<string, AliasLink> Visible,
        HashSet<string> Poisoned);

    /// <summary>An alias as seen from one scope: its declared base and the
    /// module that declared it — the scope the NEXT hop resolves in.</summary>
    private sealed record AliasLink(TypeRef Base, ModuleDecl Owner);

    /// <summary>
    /// The aliases <paramref name="module"/> itself can name: its own
    /// declarations plus its direct imports, filters honored, poison-on-conflict
    /// on differing bases. This is the VISIBILITY half; see
    /// <see cref="BuildVisibleAliasIndex"/> for why the unfolding half must not
    /// share it.
    /// </summary>
    private static AliasScope BuildAliasScope(
        ModuleDecl module, IReadOnlyDictionary<string, ModuleDecl>? lookup)
    {
        var visible = new Dictionary<string, AliasLink>(StringComparer.Ordinal);
        var poisoned = new HashSet<string>(StringComparer.Ordinal);

        void Add(TypeAliasDecl alias, ModuleDecl owner)
        {
            // A recovered declaration can be nameless; it binds nothing, so it
            // neither enters the scope nor poisons anything.
            if (string.IsNullOrEmpty(alias.Name))
                return;
            if (poisoned.Contains(alias.Name))
                return;
            if (!visible.TryGetValue(alias.Name, out var existing))
            {
                visible[alias.Name] = new AliasLink(alias.BaseType, owner);
                return;
            }
            // `TypeRef.StructurallyEquals`, NOT the record's own `Equals`:
            // `TypeRef` declares no equality override, so the compiler-generated
            // one folds in `Location` (always different across two modules) and
            // compares `TypeArgs` with the default comparer, which is REFERENCE
            // equality for a list. Both make two identical bases compare unequal
            // and poison a name that nothing is actually ambiguous about.
            // The structural helper exists for
            // exactly this, and the alias-comparison lowering further down this
            // file already uses it.
            if (!TypeRef.StructurallyEquals(existing.Base, alias.BaseType))
            {
                poisoned.Add(alias.Name);
                visible.Remove(alias.Name);
            }
        }

        foreach (var (decl, owner) in VisibleDeclarations(module, allModules: null, lookup))
            if (decl is TypeAliasDecl a)
                Add(a, owner);

        return new AliasScope(visible, poisoned);
    }

    /// <summary>
    /// Every name that may qualify a type or variant reference in
    /// <paramref name="module"/>: its own name, each import's module path, its
    /// explicit alias, and the IMPLICIT alias every import carries — the last
    /// segment of its path, which is what <c>SymbolTable.ImportFrom</c> binds
    /// and what lets `import Lib.Util` spell `Util.Status.Ready(1)`.
    /// <para>
    /// One helper because two consumers ask this question — the pattern
    /// position and the construction position — so they cannot answer it
    /// differently.
    /// </para>
    /// </summary>
    internal static HashSet<string> ModuleQualifiers(ModuleDecl module)
    {
        // The import spellings come from the ONE owner. The module's OWN name is
        // this consumer's addition, not an import spelling, so it is added here
        // rather than folded into the owner.
        var qualifiers = new HashSet<string>(StringComparer.Ordinal) { module.Name };
        foreach (var import in module.Imports)
            qualifiers.UnionWith(ImportBindings.QualifiersOf(import));
        return qualifiers;
    }

    /// <summary>
    /// Every declaration visible to <paramref name="module"/>, paired with the
    /// module that declared it: its own first, then those its <b>direct</b>
    /// imports expose, each import's type filter honoured. Imports are not
    /// transitive — a module does not re-export what it imports — matching
    /// <c>SymbolTable.ImportFrom</c> and <see cref="VariantDomains.BuildIndex"/>.
    /// <para>
    /// Every index in this file that answers "what can this module see" goes
    /// through here, so a scope decision is made once instead of once per index
    /// — a field lookup that was current-module-only beside a variant index
    /// that was module-plus-imports silently lost a cross-module match subject.
    /// Own declarations come first so callers can apply first-wins and get
    /// local-shadows-imported for free.
    /// </para>
    /// <para>
    /// Variant-carrying kinds are absent from the import filter by design: see
    /// <see cref="DeclaredName"/>, which returns null for them so the filter
    /// never admits one. A consumer that needs variants asks
    /// <see cref="VariantDomains.BuildIndex"/>.
    /// </para>
    /// </summary>
    internal static IEnumerable<(AstNode Decl, ModuleDecl Owner)> VisibleDeclarations(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        foreach (var decl in module.Declarations)
            yield return (decl, module);

        var lookup = moduleLookup
            ?? (allModules is not null ? BuildModuleLookup(allModules) : null);
        if (lookup is null)
            yield break;

        foreach (var import in module.Imports)
        {
            if (!lookup.TryGetValue(import.ModulePath, out var imported)
                || ReferenceEquals(imported, module))
                continue;
            var filter = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var decl in imported.Declarations)
                if ((filter is null || filter.Contains(DeclaredName(decl) ?? string.Empty))
                    && VisibilityRules.IsImportable(decl))
                    yield return (decl, imported);
        }
    }

    /// <summary>
    /// The capabilities each <c>contextual</c> callee this module can SEE
    /// declares (ADR-0011), by BARE name, first declaration wins.
    /// <para>
    /// This is the map <c>ExpressionEmitter</c> threads capability arguments
    /// from, so it is the answer to "does this spelling name a capability-bearing
    /// callee" — and both the emitter and
    /// <see cref="ModuleAnalysis.CallCallee"/> read it FROM HERE. Two builders
    /// over one fact is the drift #648 names; a rule more precise than this one
    /// declines a spelling the emitter still lowers, which ADR-0030 calls the
    /// bug rather than the caution.
    /// </para>
    /// <para>
    /// The key is the bare name and nothing else, because that is the key the
    /// emitter uses. A member spelling carries no receiver test here for the
    /// same reason: <see cref="TryRewriteUfcsCall"/> never reaches its receiver
    /// check for a <c>contextual</c> callee — the kind gate above it returns
    /// first — so the emitted call binds the spelling whatever the receiver is.
    /// </para>
    /// </summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> VisibleCalleeCapabilities(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        var capabilities = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (decl, _) in VisibleDeclarations(module, allModules, moduleLookup))
        {
            if (decl is FunctionDecl { Kind: FunctionKind.Contextual } contextual
                && contextual.Capabilities.Count > 0
                && !capabilities.ContainsKey(contextual.Name))
            {
                capabilities[contextual.Name] = contextual.Capabilities;
            }
        }
        return capabilities;
    }

    /// <summary>
    /// The bare names whose visible function (first declaration wins, own
    /// before imported, as the rewrite's function map reads them) passes
    /// <see cref="LowersUfcsCallee"/>, so <see cref="ModuleAnalysis.TakesAReceiver"/>
    /// answers from the rule the rewrite applies.
    /// </summary>
    internal static IReadOnlyCollection<string> VisibleReceiverCallees(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var callees = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (decl, _) in VisibleDeclarations(module, allModules, moduleLookup))
            if (decl is FunctionDecl function && seen.Add(function.Name) && LowersUfcsCallee(function))
                callees.Add(function.Name);
        return callees;
    }

    /// <summary>
    /// The declared name of a kind the visibility indexes in this method key on
    /// — field owners, aliases and pure functions — or null for anything else,
    /// which the import filter then never admits.
    /// <para>
    /// Variant-carrying declarations are deliberately absent. Their visibility
    /// is <see cref="VariantDomains.BuildIndex"/>'s question, and it answers it
    /// with the EFFECTIVE variants (with the extern faults) that
    /// a raw read of the declaration would miss — the single-owner rule
    /// `VariantOwnershipRatchetTests` enforces. A consumer that needs them asks
    /// that owner; listing them here would put a second, rawer answer in this
    /// file, which is the exact drift the ratchet exists to catch (and did).
    /// </para>
    /// </summary>
    private static string? DeclaredName(AstNode decl) => decl switch
    {
        ShapeDecl s => s.Name,
        EntityDecl e => e.Name,
        TraitDecl t => t.Name,
        TypeAliasDecl a => a.Name,
        FunctionDecl f => f.Name,
        _ => null,
    };

    /// <summary>The <c>Boolean</c> type at an expression's own location, so a
    /// derived type carries the span of the expression it came from.</summary>
    private static TypeRef BooleanType(SourceLocation location) =>
        TypeRef.Simple("Boolean", location);

    /// <summary>
    /// The alias resolution a match subject actually goes through. A type
    /// OCCURRENCE the rewrite has seen declared resolves through
    /// <c>_aliasByTypeRef</c>, keyed by that <see cref="TypeRef"/>'s IDENTITY
    /// and resolved in the module that wrote it — so a type the consumer cannot
    /// spell still unfolds, however the occurrence travelled here (member
    /// access, <c>let</c> binding, call result). Anything else resolves through
    /// the consumer's own visible names. The two maps are never merged: a name
    /// the consumer cannot spell must not be able to affect one it wrote.
    /// </summary>
    private static SubjectAlias SubjectAliasEntry(TypeRef? subjectType)
    {
        // Identity first: when the subject's type IS a declared occurrence it
        // resolves in the module that wrote it, however the type travelled here
        // — member access, `let` binding, call result. Only then fall back to
        // the consumer's own visible names.
        if (subjectType is not null && _aliasByTypeRef is not null
            && _aliasByTypeRef.TryGetValue(subjectType, out var byIdentity))
        {
            return SubjectAlias.ByIdentity(byIdentity);
        }
        if (subjectType is not null && _notAliasByTypeRef?.Contains(subjectType) == true)
            return SubjectAlias.None;

        return subjectType is not null && _aliasBaseByName is not null
            && _aliasBaseByName.TryGetValue(subjectType.Name, out var entry)
            ? SubjectAlias.ByName(entry)
            : SubjectAlias.None;
    }

    /// <summary>
    /// An alias entry TOGETHER WITH how it was resolved, so no reader has to
    /// remember which of the two lookups outranks the consumer's own visible
    /// names. Both maps answer with the same <see cref="AliasEntry"/> type, and
    /// flattening them into one nullable is what let
    /// <see cref="ResolveVariantDomain"/> consult a simple-name domain ahead of
    /// a provenance-bearing entry. The precedence now travels WITH the value:
    /// an entry keyed by the declared occurrence
    /// (<see cref="OutranksVisibleNames"/>) is authoritative about what type
    /// the subject has, whatever the consumer binds that spelling to; an entry
    /// found by simple name is itself a consumer-scope lookup and carries no
    /// such claim.
    /// </summary>
    private readonly record struct SubjectAlias(AliasEntry? Entry, bool OutranksVisibleNames)
    {
        public static SubjectAlias None => default;

        public static SubjectAlias ByIdentity(AliasEntry entry) => new(entry, true);

        public static SubjectAlias ByName(AliasEntry entry) => new(entry, false);
    }

    /// <summary>
    /// Whether a declared type is <c>Boolean</c>, following its alias chain
    /// (<c>type Flag: Boolean</c>) to the base — the same walk
    /// <see cref="AliasChainOf"/> makes, and the same one
    /// <c>TransitionAnalyzer.ResolveSubjectDomain</c> makes over the symbol
    /// table, so an alias-typed match subject is recognised identically by
    /// TRULIC2097 and by codegen. A generic instantiation
    /// (<c>Option&lt;Boolean&gt;</c>) is NOT Boolean: its emitted scrutinee is
    /// the wrapper, which no pair of literal patterns exhausts.
    /// </summary>
    private static bool ResolvesToBoolean(TypeRef type, AliasEntry? viaEntry)
    {
        if (type.TypeArgs.Count > 0)
            return false;
        if (string.Equals(type.Name, "Boolean", StringComparison.Ordinal))
            return true;
        return viaEntry is not null
            && viaEntry.UltimateBase.TypeArgs.Count == 0
            && string.Equals(viaEntry.UltimateBase.Name, "Boolean", StringComparison.Ordinal);
    }

    /// <summary>Two alias chains that END the same way, in the same scope,
    /// after the same number of hops.</summary>
    private static bool SameChain(AliasEntry a, AliasEntry b) =>
        a.Depth == b.Depth
        && string.Equals(a.UltimateBase.Name, b.UltimateBase.Name, StringComparison.Ordinal)
        && string.Equals(a.UltimateOwner.Name, b.UltimateOwner.Name, StringComparison.Ordinal);

    /// <summary>
    /// For a comparison against a constrained alias, unwrap the alias operand to
    /// its primitive (<c>.Value</c>) so the comparison runs in the base domain
    /// rather than forcing the other operand through the validating
    /// <c>base → alias</c> conversion (#371) — which throws for any value outside
    /// the alias's domain (e.g. a <c>q != 0</c> guard on a positive-only
    /// quantity). Two operands of the same alias are left alone: alias-to-alias
    /// equality and ordering compare directly without constructing anything.
    /// Scoped to C# source emission (<see cref="_csharpEmissionPath"/>): the SMT
    /// VC encoding and logic hash compare aliases mathematically and must not see
    /// this codegen-only lowering.
    /// </summary>
    private static (AstNode Left, AstNode Right) UnwrapAliasComparisonOperands(
        BinaryExpr binary,
        AstNode left,
        AstNode right,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>> typeFieldsByName)
    {
        if (!_csharpEmissionPath || _aliasBaseByName is null || !IsComparisonOperator(binary.Operator))
            return (left, right);

        // Resolve types from the rewritten operands, not binary.Left/Right: a
        // UFCS call (`q.Abs() != 0`) parses as a CallExpr with a MemberAccessExpr
        // target, which TryResolveExprType cannot type, but its rewritten form
        // (`Abs(q)`) resolves to the function's return type. Typing the pre-rewrite
        // operand would leave such alias operands un-lowered and reintroduce the
        // #371 footgun.
        var leftType = TryResolveExprType(left, scope, functionsByName, typeFieldsByName);
        var rightType = TryResolveExprType(right, scope, functionsByName, typeFieldsByName);
        var leftChain = AliasChainOf(leftType);
        var rightChain = AliasChainOf(rightType);

        // Same alias on both sides: compare directly (no construction involved).
        // "Same" is the spelling AND the chain it resolves through — one simple
        // name can be two declarations (a hidden alias of an imported field and
        // the consumer's own), and those do not compare directly.
        if (leftChain is not null && rightChain is not null
            && string.Equals(leftType!.Name, rightType!.Name, StringComparison.Ordinal)
            && SameChain(leftChain, rightChain))
            return (left, right);

        if (leftChain is not null)
            left = UnwrapAlias(left, leftChain.Depth, left.Location);
        if (rightChain is not null)
            right = UnwrapAlias(right, rightChain.Depth, right.Location);
        return (left, right);
    }

    /// <summary>A comparison-predicate or literal pattern — the pattern shapes
    /// C# only permits over primitive subjects.</summary>
    private static bool PatternNeedsPrimitiveSubject(AstNode pattern) =>
        ComparisonPatterns.IsLeadingOperatorPattern(pattern)
        || pattern is LiteralExpr;

    /// <summary>
    /// Rewrites a decision-table input variable typed by a constrained alias
    /// into a <c>.Value</c> access on the alias's primitive base type, so the
    /// table's constant and relational patterns (which C# only permits over
    /// primitives) match. Non-alias variables are left untouched. A name whose
    /// scope type names no alias chain here, such as a type case's binder
    /// (<c>Years y =&gt;</c>, whose scope type is the case of its union), is
    /// read as the binder types it, as a match subject is: the depth is the
    /// bound type's alias hops. The hops are the number of <c>.Value</c>
    /// reads the rewrite adds.
    /// </summary>
    private static (AstNode Var, int Hops) RewriteTableInputVar(
        AstNode inputVar, Dictionary<string, TypeRef> scope)
    {
        if (!_codeGenPath || _aliasBaseByName is null)
            return (inputVar, 0);
        if (inputVar is IdentifierExpr id
            && scope.TryGetValue(id.Name, out var type))
        {
            if (AliasChainOf(type) is { } chain)
                return (UnwrapAlias(id, chain.Depth, id.Location), chain.Depth);
            if (ResolveOwnedType(id, scope).Type is { } bound
                && _moduleAnalysis?.ResolveBaseType(bound) is { AliasHops: > 0 and var hops })
                return (UnwrapAlias(id, hops, id.Location), hops);
        }
        return (inputVar, 0);
    }

    /// <summary>
    /// True when a qualified pattern's qualifier names, in this module, the
    /// DECLARATION of the subject's union — the one condition under which the
    /// pattern may be re-rooted to <c>Union.Variants.Variant</c>. The module
    /// prefix and the owner segment are one question
    /// (<see cref="ModuleAnalysis.PatternQualifierNames"/>), and a type alias
    /// is followed to the union it renames.
    /// <para>
    /// Comparing the owner segment with the union's NAME re-roots a spelling
    /// of a different, same-named union onto the subject's: clean C#, no
    /// diagnostic, and an arm that fires for a union the source did not name.
    /// A qualifier that names another declaration, or nothing, leaves the
    /// pattern verbatim; TRULIC2098 or TRULIC2100 refuses it, and the emitted
    /// C# is the refusal where the subject does not type.
    /// </para>
    /// <para>
    /// On the C# emission path the qualifier only has to reach the module that
    /// declares the subject's union, through any import of it
    /// (<see cref="ModuleAnalysis.HandlingQualifierNames"/>): over the handling
    /// form, and over a call whose result union a selective import leaves out,
    /// analysis judges the arm against that union, so the emitted pattern names
    /// it too. Only on
    /// the C# emission path, where the owner is emitted with its namespace: the
    /// analysis pass keeps the spelling, because a bare re-rooted owner would
    /// bind to a same-named union of this module.
    /// </para>
    /// <para>
    /// For the same reason the analysis pass keeps a qualified spelling whose
    /// bare owner names another declaration here. A module qualifier reaches a
    /// type the import list leaves out (#694), so <c>L.MathError.Bad</c> can
    /// name the callee's union while a bare <c>MathError</c> names this
    /// module's own.
    /// </para>
    /// </summary>
    private static bool QualifierNamesOwner(AstNode pattern, VariantSubjectDomain domain) =>
        _moduleAnalysis is not null
        && (_csharpEmissionPath || HiddenOnEmission(domain.UnionName, domain.DeclaringModule)
            ? _moduleAnalysis.HandlingQualifierNames(pattern, domain.UnionName, domain.DeclaringModule)
            : _moduleAnalysis.PatternQualifierNames(pattern, domain.UnionName, domain.DeclaringModule)
              && _moduleAnalysis.PatternQualifierNames(
                  new QualifiedIdentifierExpr([domain.UnionName, "_"], pattern.Location),
                  domain.UnionName,
                  domain.DeclaringModule));

    /// <summary>
    /// The value names a <c>match</c> arm or <c>table</c> row pattern binds:
    /// the identifier sub-patterns of a positional pattern
    /// (<c>Wrapped(V)</c>) and the assigned values of a named-record pattern
    /// (<c>Rect { Width: w }</c>). The wildcard binds nothing, and literal or
    /// comparison sub-patterns are not bindings.
    /// <para>
    /// Sub-patterns NEST — <c>Wrap(Box(V))</c>, <c>Rect { Corner: Point(X) }</c>
    /// — and a nested binder shadows an enclosing shape field exactly as a
    /// top-level one does, so the walk recurses through every sub-pattern
    /// position instead of reading one level. Field names are uppercase and
    /// <c>let</c>/lambda parameters are lowercase-only, which makes a nested
    /// positional binder the one binder that can collide with a field.
    /// </para>
    /// </summary>
    private static void CollectPatternBindings(AstNode pattern, List<string> into)
    {
        switch (pattern)
        {
            case CallExpr call:
                foreach (var argument in call.Arguments)
                {
                    if (argument is IdentifierExpr { Name: not "_" } positional)
                        into.Add(positional.Name);
                    else
                        CollectPatternBindings(argument, into);
                }
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                {
                    if (assignment.Value is IdentifierExpr { Name: not "_" } named)
                        into.Add(named.Name);
                    else
                        CollectPatternBindings(assignment.Value, into);
                }
                break;
        }
    }

    /// <summary>
    /// Removes the names <paramref name="patterns"/> bind from the transition
    /// field set for the extent of the arm/row they govern, returning what was
    /// removed so <see cref="RestoreShadowedTransitionFields"/> can put it back.
    /// <para>
    /// Inside a transition an unqualified shape-field reference is rewritten to
    /// <c>self.&lt;field&gt;</c>, and that rewrite runs BEFORE scope is
    /// consulted. A pattern binding sharing a field's name must therefore
    /// shadow the field exactly as a lambda parameter does — otherwise
    /// <c>Wrapped(V) =&gt; V &gt; 100</c> over a shape that also has a field
    /// <c>V</c> emits <c>self.V &gt; 100</c> and silently reads the shape
    /// instead of the payload the pattern bound. Both spellings compile, so
    /// only executing the verify catches it.
    /// </para>
    /// </summary>
    /// <param name="valueBinding">The name a handling-form arm binds to the
    /// success value, which no payload walk finds.</param>
    private static List<string>? ShadowTransitionFields(IEnumerable<AstNode> patterns, string? valueBinding = null)
    {
        if (_transitionFieldRefs is null)
            return null;

        var bindings = new List<string>();
        foreach (var pattern in patterns)
            CollectPatternBindings(pattern, bindings);
        if (valueBinding is not null)
            bindings.Add(valueBinding);

        List<string>? removed = null;
        foreach (var name in bindings)
            if (_transitionFieldRefs.Remove(name))
                (removed ??= []).Add(name);
        return removed;
    }

    private static void RestoreShadowedTransitionFields(List<string>? removed)
    {
        if (removed is null)
            return;
        foreach (var name in removed)
            _transitionFieldRefs!.Add(name);
    }

    private static bool TypeMatches(TypeRef left, TypeRef right) =>
        TypeRef.StructurallyEquals(left, right);

    /// <summary>
    /// Whether <paramref name="function"/> is a callee the UFCS spelling can
    /// lower, before the receiver's type is asked. The rest of
    /// <see cref="LowersUfcsCall"/> is the type match.
    /// </summary>
    private static bool LowersUfcsCallee(FunctionDecl function) =>
        function.Params.Count > 0
        && function.Kind != FunctionKind.Extern
        && (function.Kind == FunctionKind.Pure
            || !CodeGen.FunctionEmitter.EmitsAsExtensionMethod(function));

    /// <summary>
    /// Whether the UFCS spelling <c>receiver.F(…)</c> LOWERS to <c>F(receiver, …)</c>
    /// when the receiver has <paramref name="receiverType"/>. Settled by #658: a
    /// callee takes a receiver when it declares a first parameter that
    /// structurally matches; an <c>extern</c> never does, because its result is a
    /// <c>Result&lt;T, ExternFault&gt;</c> the spelling does not unwrap; and a
    /// <c>contextual</c> callee whose emitted form carries <c>this</c>
    /// (<see cref="CodeGen.FunctionEmitter.EmitsAsExtensionMethod"/>) is left as
    /// written, because lowering it would only move where the capability
    /// arguments are threaded.
    /// <para>
    /// This is the whole structural rule, so a consumer that asks it cannot hold
    /// half of it. <c>TryRewriteUfcsCall</c> asks it for a receiver the binder
    /// does not own, and asks <see cref="LowersUfcsCallee"/> plus owned identity
    /// when the binder does. <c>SelfReceiverMemberAgreementTests</c> crosses the
    /// answer against what the emitted C# compiles, per ADR-0030.
    /// </para>
    /// </summary>
    internal static bool LowersUfcsCall(FunctionDecl function, TypeRef receiverType) =>
        LowersUfcsCallee(function)
        && TypeMatches(receiverType, function.Params[0].Type);

    /// <summary>
    /// What a name resolves to on a receiver. The two are not interchangeable at
    /// a call site — a field is not callable and a function is not a value — so
    /// a consumer asking about <c>receiver.X</c> reads the KIND rather than mere
    /// membership.
    /// </summary>
    [System.Flags]
    internal enum ReceiverMember
    {
        None = 0,
        Field = 1,
        Function = 2,
    }

    /// <summary>
    /// Whether the UFCS spelling <c>receiver.F(…)</c> RESOLVES on a receiver of
    /// <paramref name="receiverType"/>. Two emitted forms accept it, and this is
    /// the union of them.
    /// <list type="bullet">
    ///   <item><see cref="LowersUfcsCall"/> — the rewriter turns it into
    ///   <c>F(receiver, …)</c>.</item>
    ///   <item>An extension method over the receiver's type or an implemented
    ///   trait. <see cref="CodeGen.ExpressionEmitter"/> threads capabilities;
    ///   <see cref="CallCapabilityAnalyzer"/> checks that the caller holds them.</item>
    /// </list>
    /// <paramref name="receiverTraits"/> is the relation the declaration owns
    /// (<c>ShapeDecl.TraitImpls</c> / <c>EntityDecl.TraitImpls</c>), so the
    /// widening comes from the type system rather than from a list kept here.
    /// </summary>
    internal static bool ResolvesOnReceiver(
        FunctionDecl function, TypeRef receiverType, IReadOnlyList<TypeRef> receiverTraits,
        CodeGen.EmitContext emitContext)
    {
        if (LowersUfcsCall(function, receiverType))
            return true;
        if (function.Kind == FunctionKind.Extern || function.Params.Count == 0)
            return false;
        if (!CodeGen.FunctionEmitter.EmitsAsExtensionMethod(function, emitContext))
            return false;
        if (TypeMatches(receiverType, function.Params[0].Type))
            return true;
        foreach (var trait in receiverTraits)
            if (TypeMatches(trait, function.Params[0].Type))
                return true;
        return false;
    }

    /// <summary>
    /// Every member name that resolves on a receiver of
    /// <paramref name="receiverType"/>: the receiver's own fields, plus every
    /// visible function <see cref="LowersUfcsCall"/> admits.
    /// <para>
    /// A consumer that runs BEFORE the rewrite cannot read the rewritten tree,
    /// and a name after a receiver's dot is exactly one of these or nothing at
    /// all — so it asks here instead of deciding for itself what the spelling
    /// denotes. <c>SelfReceiverMemberAgreementTests</c> crosses the answer
    /// against what the emitted C# actually compiles, per ADR-0030's rule that
    /// a decline site states which side of the check/emit line it lands on.
    /// </para>
    /// </summary>
    internal static Dictionary<string, ReceiverMember> MembersResolvingOn(
        TypeRef receiverType,
        IReadOnlyList<TypeRef> receiverTraits,
        IReadOnlyList<FieldDecl> receiverFields,
        IEnumerable<FunctionDecl> visibleFunctions,
        CodeGen.EmitContext emitContext)
    {
        // A name can be BOTH. A field and a function occupy different
        // declaration scopes, so `Note` may be a field the value position reads
        // and a function the call position lowers, and one answer per name would
        // suppress whichever was inserted second.
        var members = new Dictionary<string, ReceiverMember>(StringComparer.Ordinal);
        foreach (var field in receiverFields)
            members[field.Name] = Add(members, field.Name, ReceiverMember.Field);
        foreach (var function in visibleFunctions)
            if (ResolvesOnReceiver(function, receiverType, receiverTraits, emitContext))
                members[function.Name] = Add(members, function.Name, ReceiverMember.Function);
        return members;

        static ReceiverMember Add(
            Dictionary<string, ReceiverMember> map, string name, ReceiverMember kind) =>
            map.TryGetValue(name, out var existing) ? existing | kind : kind;
    }

    /// <summary>
    /// Qualifies a bare call target with the C# static class the called function
    /// is emitted into, so the emitted call names something that exists at the
    /// site it is emitted at.
    /// <list type="bullet">
    ///   <item>An IMPORTED function: <c>Clamp(...)</c> →
    ///   <c>SharedFunctions.Clamp(...)</c>, and the alias-qualified
    ///   <c>Shared.Clamp(...)</c> the same way. Without this the emitted call
    ///   references a name absent from the consuming module's namespace.</item>
    ///   <item>A function of THIS module, when the emit target is not this
    ///   module's own functions class (<see cref="_qualifyLocalCalls"/>):
    ///   <c>Validate(value)</c> → <c>OrdersFunctions.Validate(value)</c>. UFCS
    ///   lowering turns a member access into a bare call, and a bare call
    ///   resolves only inside the functions class — inside an alias struct,
    ///   a shape/entity record or a transitions class it named
    ///   nothing (CS0103), or, worse, bound to a same-named member of the
    ///   emitted type itself: an alias's own generated
    ///   <c>static bool Validate(TBase)</c> swallowed a lowered call to a
    ///   user function named <c>Validate</c> and recursed until the stack
    ///   overflowed.</item>
    /// </list>
    /// Calls to union-variant constructors (always qualified by their union) are
    /// untouched. A no-op when no emission context is active (semantic analysis,
    /// SMT VC generation, logic hashing, test emitter), so neither name
    /// resolution nor the verification encoding sees the qualifier.
    /// </summary>
    /// <param name="scope">
    /// The bindings in view, so a dotted target's head can be checked for
    /// being a VALUE. A dotted name is a member path exactly when its head is
    /// a value, and the qualifier map alone cannot tell the two apart: a
    /// binding spelled like an import's short name over a member spelled like
    /// an imported function has the same segments as a module-qualified call.
    /// </param>
    private static CallExpr QualifyCrossModuleCall(
        CallExpr call, Dictionary<string, TypeRef> scope)
    {
        switch (call.Target)
        {
            case IdentifierExpr id
                when _importedFunctionClasses is not null
                    && _importedFunctionClasses.TryGetValue(id.Name, out var functionsClass):
                return call with
                {
                    Target = new QualifiedIdentifierExpr([functionsClass, id.Name], id.Location),
                };

            case IdentifierExpr localId
                when _qualifyLocalCalls
                    && _localFunctionClass is not null
                    && _localFunctionNames is not null
                    && _localFunctionNames.Contains(localId.Name):
                return call with
                {
                    Target = new QualifiedIdentifierExpr(
                        [_localFunctionClass, localId.Name], localId.Location),
                };

            // Any qualifier DEPTH, not just one segment: `Alpha.Lib.Double(n)`
            // spells the same call as `Lib.Double(n)` with the module's full
            // path, and pinning the branch to two parts left it spliced out
            // verbatim — a namespace-qualified name for a member that lives on
            // the generated functions class, so Roslyn reported CS0234 on a
            // program analysis had passed (#650).
            // The widening is bounded by two things, not by segment shape: the
            // joined prefix must be a key the import scan registered (an alias,
            // a short name, or a full module path — nothing else is in the
            // map), and the head must not be a value, which is what separates
            // a module path from a member path.
            // The head check is DEFENSIVE, not load-bearing, and measured as
            // such: no program was found that reaches it, because a
            // value-headed path is rewritten to a member access by the walk
            // above before this switch sees it. It is kept because the bound it
            // states is the one the widening actually needs — see
            // `ModulePathQualifiedCallE2ETests`, which pins the shape it
            // defends and records that removing it moves no test.
            case QualifiedIdentifierExpr qid
                when qid.Parts.Count >= 2
                    && !scope.ContainsKey(qid.Parts[0])
                    && _aliasQualifiedFunctionClasses is not null
                    && _aliasQualifiedFunctionClasses.TryGetValue(
                        (string.Join(".", qid.Parts.Take(qid.Parts.Count - 1)), qid.Parts[^1]),
                        out var aliasedClass):
                return call with
                {
                    Target = new QualifiedIdentifierExpr([aliasedClass, qid.Parts[^1]], qid.Location),
                };

            default:
                return call;
        }
    }

    /// <summary>Whether <paramref name="node"/> is a bare rejection head the
    /// table resolved (<see cref="BareVariantValue.RejectionHead"/>).</summary>
    private static bool IsBareRejectionHead(AstNode node) =>
        _bareVariantValues is { Count: > 0 } resolved
        && resolved.TryGetValue(TypeChecker.BareVariantNameLocation(node), out var value)
        && value.RejectionHead;

    /// <summary>The union a bare variant value resolved to, or null — see
    /// <see cref="_bareVariantValues"/>. The analysis path writes a union in
    /// by its name, so a union this module cannot name (one an alias reaches,
    /// `type SB: Status` behind `import R { SB }`) stays bare there, and the
    /// typing pass reads its slot again. The code-gen path writes its global
    /// name (<see cref="EmittedUnionName"/>).</summary>
    private static VariantDomain? BareVariantUnion(AstNode node) =>
        _bareVariantValues is { Count: > 0 } resolved
        && TypeChecker.BareVariantSpelling(node) is { } name
        && resolved.TryGetValue(TypeChecker.BareVariantNameLocation(node), out var value)
        && string.Equals(value.Variant, name, StringComparison.Ordinal)
        && (_codeGenPath || !HiddenHere(value.Union.Name, value.Union.DeclaringModule))
            ? value.Union
            : null;
}
