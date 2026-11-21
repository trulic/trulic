using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Infers intent types (emit) from function bodies and transitive calls.
/// Walks each function's AST for EmitStatement nodes, extracts the union
/// type name, and propagates through the call graph.
/// </summary>
public static class IntentInferrer
{
    /// <summary>
    /// The <em>fully-qualified</em> names (<c>"ModuleName.UnionName"</c>) of
    /// the event unions of <paramref name="modules"/>: each union the value
    /// of an <c>emit</c> statement is, anywhere in them (§7.5). Codegen marks
    /// these unions <c>IDomainEvent</c>, and <see cref="EventValueAnalyzer"/>
    /// refuses an expectation of any other union, so the manifest compares an
    /// expected event only with a case of one.
    /// <para>
    /// The union is the one the typed table gives the value
    /// (<see cref="EmittedUnion"/>), so a bare case, an alias-qualified or an
    /// import-qualified case and a value of a union each mark the union the
    /// case belongs to, under its declaring module (#1374).
    /// </para>
    /// </summary>
    public static HashSet<string> InferEventUnionNames(IReadOnlyList<ModuleDecl> modules) =>
        InferEventUnionNames(modules, module => ModuleAnalysis.Build(module, modules), out _);

    /// <summary>
    /// <see cref="InferEventUnionNames(IReadOnlyList{ModuleDecl})"/> over the
    /// analysis <paramref name="analysisOf"/> gives each module, which types
    /// that module's <c>emit</c> values. Only a module with an <c>emit</c> is
    /// asked for one. <paramref name="complete"/> is false when an <c>emit</c>
    /// has no union (analysis refuses it), so the set may lack the union that
    /// <c>emit</c> meant.
    /// </summary>
    internal static HashSet<string> InferEventUnionNames(
        IReadOnlyList<ModuleDecl> modules, Func<ModuleDecl, ModuleAnalysis> analysisOf, out bool complete)
    {
        complete = true;
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var emits = EmitStatementsOf(module).ToList();
            if (emits.Count == 0) continue;
            var analysis = analysisOf(module);
            foreach (var emit in emits)
            {
                if (EmittedUnion(emit.Event, analysis) is { } union)
                    result.Add(QualifiedName(union));
                else
                    complete = false;
            }
        }
        return result;
    }

    /// <summary>The name <see cref="InferEventUnionNames(IReadOnlyList{ModuleDecl})"/>
    /// gives <paramref name="union"/>.</summary>
    internal static string QualifiedName(VariantDomain union) => $"{union.DeclaringModule}.{union.Name}";

    /// <summary>
    /// The union <paramref name="value"/> is a value of, read from the typed
    /// table of <paramref name="analysis"/> through its aliases, or null: the
    /// value is untyped, of no union, or of an error, which is rejected and
    /// never emitted.
    /// </summary>
    internal static VariantDomain? EmittedUnion(AstNode value, ModuleAnalysis analysis) =>
        analysis.Typed.TypeOf(value) is { } type
        && analysis.ResolveBaseType(type)?.Base is { } union
        && analysis.VariantDomainOf(union, analysis.VariantInjectionScope())
            is { IsError: false, IsAliasRejection: false, DeclaringModule: not null } domain
        && analysis.ResolvedDeclarationOf(union)?.Declaration is UnionDecl
            ? domain
            : null;

    /// <summary>Every <c>emit</c> statement of a function body in
    /// <paramref name="module"/>.</summary>
    internal static IEnumerable<EmitStatement> EmitStatementsOf(ModuleDecl module)
    {
        var found = new List<EmitStatement>();
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
            if (function.Body is not null)
                CollectEmits(function.Body, found);
        return found;
    }

    /// <summary>Whether <paramref name="node"/> holds a call, a variant
    /// construction included.</summary>
    private static bool HoldsACall(AstNode node) =>
        node is CallExpr || AstWalk.EvaluatedChildren(node).Any(HoldsACall);

    private static void CollectEmits(AstNode node, List<EmitStatement> found)
    {
        if (node is EmitStatement emit)
            found.Add(emit);
        foreach (var child in AstWalk.EvaluatedChildren(node))
            CollectEmits(child, found);
    }

    /// <summary>
    /// Returns a map of function name → inferred emit type name for all
    /// functions in the module that directly or transitively emit events.
    /// <para>
    /// <paramref name="moduleLookup"/> is the module-name lookup over
    /// <paramref name="allModules"/> when the caller already has one. Omitting
    /// it is correct but rebuilds the lookup on every call, which is a
    /// whole-project build run once per module when the caller loops
    /// (#602).
    /// </para>
    /// <para>
    /// The fixed point spans modules: an imported function emits when its own
    /// module's answer marks it, so a caller of an imported function that
    /// emits only through its calls emits too (§7.4, #1374). A module already
    /// being answered (an import cycle, itself an error) contributes only its
    /// functions that emit directly.
    /// </para>
    /// <para>
    /// A module's answer is kept with the modules it read (<see cref="InputsOf"/>),
    /// so every consumer of one project pass reuses it, and a pass whose inputs
    /// differ (an edit makes a new module) computes it again (#1374).
    /// </para>
    /// </summary>
    public static IReadOnlyDictionary<string, string> InferEmits(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null)
    {
        var outermost = _answered is null;
        _answered ??= new Dictionary<ModuleDecl, IReadOnlyDictionary<string, string>?>(ByReference.Instance);
        _partial ??= new HashSet<ModuleDecl>(ByReference.Instance);
        try
        {
            if (_answered.TryGetValue(module, out var known))
            {
                // A module still being answered, or answered from one, gives
                // a partial answer, so the reader's answer is partial too.
                if (known is null || _partial!.Contains(module))
                    _cycles++;
                return known ?? new Dictionary<string, string>();
            }
            var inputs = InputsOf(module, allModules, moduleLookup);
            if (inputs is not null && Answers.GetValue(module, static _ => new KeptAnswers()).Find(inputs) is { } kept)
            {
                _answered[module] = kept;
                return kept;
            }
            _answered[module] = null;
            var cyclesBefore = _cycles;
            var answer = InferEmitsCore(module, allModules, moduleLookup);
            _answered[module] = answer;
            // An answer that read a module still being answered is partial.
            if (_cycles != cyclesBefore)
                _partial.Add(module);
            else if (inputs is not null)
                Answers.GetValue(module, static _ => new KeptAnswers()).Keep(inputs, answer);
            return answer;
        }
        finally
        {
            if (outermost)
            {
                _answered = null;
                _partial = null;
                _cycles = 0;
            }
        }
    }

    /// <summary>How often the outermost call read a partial answer.</summary>
    [ThreadStatic]
    private static int _cycles;

    /// <summary>The modules of the outermost call whose answer read a
    /// partial answer, which is partial too and is not kept.</summary>
    [ThreadStatic]
    private static HashSet<ModuleDecl>? _partial;

    /// <summary>The answers kept for each module, with the inputs each read.</summary>
    private static readonly ConditionalWeakTable<ModuleDecl, KeptAnswers> Answers = new();

    /// <summary>
    /// The modules <paramref name="module"/>'s answer reads, by reference and
    /// in name order: the module, every module its imports reach through
    /// <paramref name="moduleLookup"/>, and every module that declares an
    /// extern function, which may add a case to an error the module sees
    /// (<see cref="ExternContracts.InjectedErrors"/>). Where the lookup holds
    /// another module under the module's own name (two modules of one name),
    /// that one is read too, under <see cref="LookupEntry"/>. Null where no
    /// lookup names the modules, which keeps nothing.
    /// </summary>
    private static KeyValuePair<string, ModuleDecl>[]? InputsOf(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        if (moduleLookup is null)
            return allModules is null ? [new KeyValuePair<string, ModuleDecl>(module.Name, module)] : null;
        var scope = Scopes.GetValue(moduleLookup, static lookup => new LookupScope(lookup));
        var read = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var entry in scope.ClosureOf(module))
            read[entry.Key] = entry.Value;
        if (moduleLookup.TryGetValue(module.Name, out var named) && !ReferenceEquals(named, module))
            read[LookupEntry + module.Name] = named;
        foreach (var entry in scope.Externs)
            if (!read.ContainsKey(entry.Key))
                read[entry.Key] = entry.Value;
        return [.. read.OrderBy(entry => entry.Key, StringComparer.Ordinal)];
    }

    /// <summary>The prefix of the input naming the module a lookup holds under
    /// the answered module's own name; no module name starts with it.</summary>
    private const string LookupEntry = "\0lookup:";

    /// <summary>What every input list over one lookup shares, built once per
    /// lookup: a lookup is never changed after it is built.</summary>
    private static readonly ConditionalWeakTable<IReadOnlyDictionary<string, ModuleDecl>, LookupScope> Scopes = new();

    /// <summary>The modules of one lookup that declare an extern function, and
    /// each module's import closure through it.</summary>
    private sealed class LookupScope
    {
        private readonly IReadOnlyDictionary<string, ModuleDecl> _lookup;
        private readonly Dictionary<ModuleDecl, KeyValuePair<string, ModuleDecl>[]> _closures = new(ByReference.Instance);

        public LookupScope(IReadOnlyDictionary<string, ModuleDecl> lookup)
        {
            _lookup = lookup;
            ExternScans++;
            Externs = [.. lookup.Where(entry => entry.Value.Declarations.Any(
                declaration => declaration is FunctionDecl { Kind: FunctionKind.Extern }))];
        }

        public KeyValuePair<string, ModuleDecl>[] Externs { get; }

        /// <summary>The module under its own name and every module its imports
        /// reach, each under the name the import writes. An import whose
        /// closure is already built adds it whole.</summary>
        public KeyValuePair<string, ModuleDecl>[] ClosureOf(ModuleDecl module)
        {
            lock (_closures)
            {
                if (_closures.TryGetValue(module, out var known))
                    return known;
                var read = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal) { [module.Name] = module };
                var pending = new Queue<ModuleDecl>();
                pending.Enqueue(module);
                while (pending.Count > 0)
                    foreach (var import in pending.Dequeue().Imports)
                    {
                        if (read.ContainsKey(import.ModulePath)
                            || !_lookup.TryGetValue(import.ModulePath, out var imported))
                            continue;
                        if (_closures.TryGetValue(imported, out var built))
                        {
                            foreach (var entry in built)
                                if (!read.ContainsKey(entry.Key))
                                    read[entry.Key] = entry.Value;
                            read[import.ModulePath] = imported;
                            continue;
                        }
                        read[import.ModulePath] = imported;
                        pending.Enqueue(imported);
                    }
                return _closures[module] = [.. read];
            }
        }
    }

    /// <summary>The last answers of one module, each with the inputs it read,
    /// the most recently used first.</summary>
    private sealed class KeptAnswers
    {
        private const int Kept = 8;

        // Weak, so a kept answer holds no module it read alive: a collected
        // input can never be the same object as a live one, so it misses.
        private readonly List<((string Name, WeakReference<ModuleDecl> Module)[] Inputs, IReadOnlyDictionary<string, string> Answer)> _entries = [];

        public IReadOnlyDictionary<string, string>? Find(KeyValuePair<string, ModuleDecl>[] inputs)
        {
            lock (_entries)
            {
                _entries.RemoveAll(entry => entry.Inputs.Any(input => !input.Module.TryGetTarget(out _)));
                var at = _entries.FindIndex(entry => Same(entry.Inputs, inputs));
                if (at < 0) return null;
                var hit = _entries[at];
                _entries.RemoveAt(at);
                _entries.Insert(0, hit);
                return hit.Answer;
            }
        }

        public void Keep(KeyValuePair<string, ModuleDecl>[] inputs, IReadOnlyDictionary<string, string> answer)
        {
            lock (_entries)
            {
                if (_entries.Exists(entry => Same(entry.Inputs, inputs))) return;
                _entries.Insert(0, ([.. inputs.Select(input => (input.Key, new WeakReference<ModuleDecl>(input.Value)))], answer));
                if (_entries.Count > Kept) _entries.RemoveAt(_entries.Count - 1);
            }
        }

        private static bool Same((string Name, WeakReference<ModuleDecl> Module)[] kept, KeyValuePair<string, ModuleDecl>[] inputs)
        {
            if (kept.Length != inputs.Length) return false;
            for (var i = 0; i < kept.Length; i++)
                if (!string.Equals(kept[i].Name, inputs[i].Key, StringComparison.Ordinal)
                    || !kept[i].Module.TryGetTarget(out var module)
                    || !ReferenceEquals(module, inputs[i].Value))
                    return false;
            return true;
        }
    }

    /// <summary>The modules <see cref="InferEmits"/> answered within the
    /// outermost call on this thread, null while one is being answered.</summary>
    [ThreadStatic]
    private static Dictionary<ModuleDecl, IReadOnlyDictionary<string, string>?>? _answered;

    private sealed class ByReference : IEqualityComparer<ModuleDecl>
    {
        public static readonly ByReference Instance = new();

        public bool Equals(ModuleDecl? x, ModuleDecl? y) => ReferenceEquals(x, y);

        public int GetHashCode(ModuleDecl obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>How many times this thread computed a module's answer: the
    /// work counter <c>IntentInferenceWorkTests</c> reads.</summary>
    [ThreadStatic]
    internal static int ComputedAnswers;

    /// <summary>How many times this thread scanned a lookup for the modules
    /// that declare an extern function.</summary>
    [ThreadStatic]
    internal static int ExternScans;

    private static Dictionary<string, string> InferEmitsCore(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        ComputedAnswers++;
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();

        // The callee index is keyed by SIMPLE NAME, so its scope decides which
        // `Ready` a call named `Ready` resolves to, and that scope is fixed
        // HERE rather than at the three call sites — so they agree by
        // construction instead of by comment. An emitting function in a module
        // the caller does not import must not claim a same-named call in it:
        // an unimported `Far.Ready` otherwise turns `App.Caller`'s emitted
        // signature from `bool` into `DomainOutcome<bool>` (#602).
        //
        // Visibility is `UfcsRewriter.VisibleDeclarations` — the one walk
        // behind the field index, the alias scope and this one — because it
        // honours each import's TYPE LIST. A walk that narrowed to module NAMES
        // would let `import Lib { Status }` admit every function in `Lib`, so a
        // hidden emitting `Ready` overwrites the local one.
        var visibleFunctions = UfcsRewriter.VisibleDeclarations(module, allModules, moduleLookup)
            .Where(v => v.Decl is FunctionDecl)
            .Select(v => ((FunctionDecl)v.Decl, v.Owner))
            .ToList();
        var allFunctions = visibleFunctions.Select(v => v.Item1).ToList();

        // A function emits when its body holds an `emit`, whatever the event
        // is spelled as: a bare case or a value of a union emits as much as a
        // qualified case does (#1374). Which union it marks is
        // `InferEventUnionNames`' question.
        var directCandidates = new List<(FunctionDecl Function, List<string> Types)>();
        foreach (var func in allFunctions)
        {
            if (func.Body is null) continue;
            var emits = new List<EmitStatement>();
            CollectEmits(func.Body, emits);
            if (emits.Count > 0)
                directCandidates.Add((func, emits
                    .Select(emit => ExtractEmitRef(emit.Event)?.ShortName)
                    .OfType<string>()
                    .ToList()));
        }

        // An imported function that emits only through its calls emits as its
        // own module answers. One with no call in its body emits only directly,
        // so it is not asked, and a module whose visible functions call nothing
        // scans nothing more.
        var importedEmitters = new List<(FunctionDecl Function, string Type)>();
        foreach (var (func, owner) in visibleFunctions)
        {
            if (ReferenceEquals(owner, module) || func.Body is null
                || directCandidates.Any(candidate => ReferenceEquals(candidate.Function, func))
                || !HoldsACall(func.Body))
                continue;
            if (InferEmits(owner, allModules, moduleLookup).TryGetValue(func.Name, out var type))
                importedEmitters.Add((func, type));
        }

        // Without a visible emitter, propagation cannot add an emitting function.
        if (directCandidates.Count == 0 && importedEmitters.Count == 0)
            return new Dictionary<string, string>();

        // A dotted target is a call exactly when its head is not a variant
        // domain — `Status.Ready(1)` constructs, it does not call. `BuildIndex`
        // applies the import filter itself, so it is given the raw set rather
        // than a pre-narrowed one: two filters over one question is how an index
        // ends up answering neither.
        var domains = VariantDomains.BuildIndex(module, allModules, moduleLookup);

        // NOT `BoundNames.OfModule`. That set is the module-wide
        // over-approximation — every binding anywhere in the module — and
        // AGENTS.md sends qualified-name consumers to it because for the
        // emitter's import-qualifier strip, DECLINING means leaving the path
        // alone, which is conservative. Here the decline branch reports a CALL
        // EDGE, which is a positive claim about the emits graph, so an
        // over-approximate input turns every collision into a wrong answer: a
        // shape field named `App`, in module `App`, otherwise makes
        // `App.Status.Ready(n)` in an unrelated function emit
        // `DomainOutcome<Status>` (#602). Same rule, same mechanism, opposite
        // safety.
        // The DECLARATION/SCOPE tier, not the whole analysis. Indexing a call's
        // return type asks this very method for the emitted-shape oracle, so
        // building the full analysis here closes an unbounded recursion —
        // measured as a stack overflow inside the source generator, on any
        // module, when #640's call-return index met this call. It is a
        // LAYERING, not an information cycle: the only thing read below is
        // `BoundSites.BindersUnder`, which is type-independent (a `let`'s name
        // is bound before its type is inferred; an arm's binders are
        // syntactic), so the tier that omits call return types answers this
        // question identically. Pinned by `BinderTierIndependenceTests` in both
        // directions rather than asserted here.
        //
        // The FULL module set, not `[module]`. The single-module overload
        // reports a legally-imported sibling's `entity`/`shape` as undeclared —
        // its own doc names that hazard — and `allModules` is already in hand
        // eight lines above.
        var analysis = ModuleAnalysis.BuildWithoutCallReturnTypes(
            module, allModules ?? new[] { module });

        // Qualifiers a variant construction may legally carry. The SAME helper
        // the pattern position reads, so the two cannot answer differently.
        var moduleQualifiers = UfcsRewriter.ModuleQualifiers(module);

        // Phase 1: Direct inference — find all emit statements in each function body
        var directEmits = new Dictionary<string, string>();
        foreach (var (func, emitTypes) in directCandidates)
        {
            // Use the first visible union type; multiple distinct types would
            // be a semantic error caught elsewhere.
            //
            // Asked of `VariantDomains`, the single owner of "does this variant
            // domain exist and can this module see it". Reading `UnionDecl`s
            // out of `VisibleDeclarations` could not answer it: that walk
            // filters imported declarations through
            // `UfcsRewriter.DeclaredName`, which returns null for every
            // variant-carrying kind by design, so `import Lib { Status }` made
            // an imported union invisible here while an unfiltered
            // `import Lib` did not. `IsError` keeps the question to unions —
            // an error domain is not an emit target.
            // An emit that spells no union (a bare case, a value) names none.
            var validType = emitTypes.FirstOrDefault(t => domains.DomainOf(t) is { IsError: false })
                            ?? emitTypes.FirstOrDefault()
                            ?? string.Empty;
            directEmits[func.Name] = validType;
        }
        foreach (var (func, type) in importedEmitters)
            if (!directEmits.ContainsKey(func.Name))
                directEmits[func.Name] = type;

        // Phase 2: Transitive inference — propagate through call graph
        // Only produce results for functions in the current module
        var result = new Dictionary<string, string>();
        foreach (var kvp in directEmits)
            if (functions.Any(f => f.Name == kvp.Key))
                result[kvp.Key] = kvp.Value;

        // Memoised by POSITION, and computed at most once per function. The
        // binders of a function do not change as the fixed point iterates, but
        // `FunctionBinders` is a full `BoundSites` walk over the body — inside
        // `while (changed)` that is O(F^2) walks per module, paid again on each
        // whole-project pass. Indexed rather than keyed by `FunctionDecl`:
        // that is a record, so a dictionary would hash the entire body subtree
        // and two same-shaped functions would collide onto one entry.
        var bindersByFunction = new HashSet<string>?[functions.Count];

        bool changed = true;
        while (changed)
        {
            changed = false;
            for (var i = 0; i < functions.Count; i++)
            {
                var func = functions[i];
                if (func.Body is null || result.ContainsKey(func.Name)) continue;

                // The binder's answer for THIS function, not the module. A name
                // bound in another declaration cannot shadow a qualifier here.
                var boundNames = bindersByFunction[i] ??= FunctionBinders(func, analysis);

                foreach (var calleeName in FindCallTargets(func.Body, domains, boundNames, moduleQualifiers))
                {
                    if (directEmits.TryGetValue(calleeName, out var emitType)
                        || result.TryGetValue(calleeName, out emitType))
                    {
                        result[func.Name] = emitType;
                        changed = true;
                        break;
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Extracts the union reference from an <c>emit</c> expression.
    /// e.g. <c>OrderEvent.OrderSubmitted(...)</c> → <c>(null, "OrderEvent")</c>;
    /// <c>App.Inventory.OrderEvent.OrderSubmitted(...)</c> → <c>("App.Inventory", "OrderEvent")</c>.
    /// The optional qualifier preserves any module-or-alias path the
    /// author wrote so the caller can resolve aliased imports.
    /// </summary>
    private static (string? Qualifier, string ShortName)? ExtractEmitRef(AstNode eventExpr)
    {
        switch (eventExpr)
        {
            // emit OrderEvent.OrderSubmitted(...) — CallExpr with QualifiedIdentifierExpr target
            case CallExpr { Target: QualifiedIdentifierExpr qid } when qid.Parts.Count >= 2:
                return ExtractQualifiedRef(qid.Parts);

            // emit OrderEvent.OrderSubmitted { ... } — ConstructExpr with dotted type name
            case ConstructExpr ctor when ctor.Type.Name.Contains('.'):
                {
                    var parts = ctor.Type.Name.Split('.');
                    return ExtractQualifiedRef(parts);
                }

            // emit OrderEvent.OrderSubmitted — bare QualifiedIdentifierExpr (no args)
            case QualifiedIdentifierExpr qid when qid.Parts.Count >= 2:
                return ExtractQualifiedRef(qid.Parts);

            default:
                return null;
        }
    }

    /// <summary>
    /// Given a dotted path of length ≥2 like
    /// <c>["App", "Inventory", "OrderEvent", "OrderSubmitted"]</c>, return
    /// <c>(qualifier, unionShortName)</c> where the qualifier is the module
    /// (or alias) prefix if any. For a two-segment path
    /// <c>["OrderEvent", "OrderSubmitted"]</c> the qualifier is null and the
    /// short name is <c>"OrderEvent"</c>.
    /// </summary>
    private static (string? Qualifier, string ShortName) ExtractQualifiedRef(IReadOnlyList<string> parts)
    {
        // parts[^1] is the variant; parts[^2] is the union short name;
        // everything before parts[^2] is the module/alias qualifier.
        var shortName = parts[parts.Count - 2];
        if (parts.Count == 2)
            return (null, shortName);
        var qualifier = string.Join(".", parts.Take(parts.Count - 2));
        return (qualifier, shortName);
    }

    /// <summary>
    /// The names bound inside one function: its parameters plus every binder the
    /// binder's own walk finds under its body (lets, lambda parameters, match-arm
    /// and table-row payload bindings).
    /// <para>
    /// Function-scoped rather than per-site, and that is a stated narrowing: a
    /// name bound in one branch is reported for the whole body, so a variant
    /// domain colliding with a binding elsewhere in the SAME function still
    /// declines to "call". That residual is far smaller than the module-wide set
    /// it replaces — which collided across unrelated declarations — and it is
    /// pinned by a test rather than left implicit.
    /// </para>
    /// </summary>
    private static HashSet<string> FunctionBinders(FunctionDecl func, ModuleAnalysis analysis)
    {
        // A COPY of the binder's answer, never the instance it returned. The
        // owner's contract is `ISet<string>`; casting that to `HashSet<string>`
        // and adding the parameters to it writes through to whatever the owner
        // handed back, so the day `BindersUnder` returns a cached or immutable
        // set this either corrupts it or throws.
        var bound = new HashSet<string>(StringComparer.Ordinal);
        if (func.Body is not null)
        {
            bound.UnionWith(BoundSites.BindersUnder(
                func.Body,
                new Dictionary<string, string>(StringComparer.Ordinal),
                analysis));
        }

        foreach (var parameter in func.Params)
            bound.Add(parameter.Name);
        return bound;
    }

    /// <summary>
    /// True when a dotted call-shaped target constructs a union or error variant
    /// rather than calling anything — <c>Status.Ready(1)</c>, not
    /// <c>Shared.Ready(1)</c>.
    /// <para>
    /// Positively determined through <see cref="VariantDomains"/>, the single
    /// owner of "does this variant exist" (#613). A head that is ALSO a bound
    /// value is a genuine collision, and there the answer is "call": a member
    /// path whose head is a value is a UFCS receiver, and dropping a real call
    /// edge under-marks the caller, which emits a body returning a wrapper from
    /// an unwrapped signature. Declining toward "call" keeps that direction
    /// safe.
    /// </para>
    /// <para>
    /// The owner is the segment BEFORE the variant, not the first segment.
    /// <c>Parts[0]</c> is the MODULE QUALIFIER in <c>Lib.Status.Ready(n)</c>
    /// and <c>L.Status.Ready(n)</c> — both legal — so reading it there misses
    /// the domain and reports a call edge for a constructor (#602). Qualifier
    /// DEPTH is an axis of its own, independent of the construct kind.
    /// </para>
    /// </summary>
    private static bool ConstructsAVariant(
        QualifiedIdentifierExpr path,
        VariantDomainIndex domains,
        ISet<string> boundNames,
        ISet<string> moduleQualifiers)
    {
        if (path.Parts.Count < 2) return false;
        if (boundNames.Contains(path.Parts[0])) return false;

        var ownerIndex = path.Parts.Count - 2;

        // Anything before the owner has to be a module path or alias. If it is
        // not, this is a member path of some other shape and we decline toward
        // "call", which is the safe direction.
        if (ownerIndex > 0)
        {
            var prefix = string.Join(".", path.Parts.Take(ownerIndex));
            if (!moduleQualifiers.Contains(prefix)) return false;
        }

        var domain = domains.DomainOf(path.Parts[ownerIndex]);
        return domain is not null && domain.Declares(path.Parts[path.Parts.Count - 1]);
    }

    /// <summary>
    /// Every call target under <paramref name="node"/>, as the called NAME.
    /// <para>
    /// The traversal is <see cref="AstWalk.EvaluatedChildren"/>, the shared
    /// child enumeration, never a switch of this walk's own. A hand-rolled one
    /// stops descending for whichever node kinds it forgets —
    /// `if`/`table`/index/list/`Some`/unary/rounded-division expressions were
    /// the seven measured live — and an emitting callee nested in any of them
    /// leaves the enclosing function's signature and its advertised intent
    /// UNWRAPPED (#602), where the control wraps to
    /// <c>DomainOutcome&lt;bool&gt;</c>.
    /// </para>
    /// <para>
    /// This walk owns only the classification — which spellings of a call
    /// target name a callee — never the child shape of a node kind. A construct
    /// added to <see cref="AstWalk.Children"/> is inherited here rather than
    /// predicted; <c>IntentInferrer_OwnsNoTraversalOfItsOwn</c> is the gate.
    /// </para>
    /// </summary>
    private static IEnumerable<string> FindCallTargets(
        AstNode node,
        VariantDomainIndex domains,
        ISet<string> boundNames,
        ISet<string> moduleQualifiers)
    {
        // The called NAME, in every spelling the parser produces. A
        // member-access target (`n.Inner()`) and a dotted one
        // (`Info.Amount.Big()`) are calls to `Inner` / `Big` just as much as a
        // bare identifier is — the UFCS lowering only changes how they are
        // WRITTEN, not who is called.
        //
        // Reading only the bare spelling makes this inference disagree with
        // itself across the rewrite (#602): on the source tree it misses the
        // edge, on the lowered tree it finds it, so a caller is annotated
        // Boolean by the rewriter and emitted as `DomainOutcome<bool>` by the
        // emitter. The call graph must not depend on which side of the lowering
        // it is taken from.
        if (node is CallExpr call)
        {
            switch (call.Target)
            {
                case IdentifierExpr id:
                    yield return id.Name;
                    break;
                case MemberAccessExpr member:
                    yield return member.MemberName;
                    break;
                // A dotted target is a call only when it is not a variant
                // construction. `Status.Ready(1)` and `Shared.Ready(1)` are the
                // same syntax and different constructs; classifying from the
                // final segment makes an unrelated emitting `Ready` anywhere
                // in scope wrap the CONSTRUCTOR's containing function in
                // `DomainOutcome<T>` and advertise an intent it does not have
                // (#602). The segments never say which — the head does.
                case QualifiedIdentifierExpr { Parts.Count: >= 1 } qualified
                    when !ConstructsAVariant(qualified, domains, boundNames, moduleQualifiers):
                    yield return qualified.Parts[qualified.Parts.Count - 1];
                    break;
            }
        }

        foreach (var child in AstWalk.EvaluatedChildren(node))
            foreach (var target in FindCallTargets(child, domains, boundNames, moduleQualifiers))
                yield return target;
    }
}
