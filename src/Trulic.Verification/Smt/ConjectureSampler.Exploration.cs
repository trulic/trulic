using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Verification.Coverage;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    [Flags]
    internal enum InputSource
    {
        Example = 1, Witness = 2, Trace = 4, Mutation = 8, Outcome = 16,
        Enumeration = 32, Boundary = 64, Draw = 128,
    }

    internal sealed class SearchInput(InputSource source, IReadOnlyDictionary<string, object> values)
    {
        internal InputSource Source { get; set; } = source;
        internal IReadOnlyDictionary<string, object> Values { get; } = values;

        internal static SearchInput? FromWitness(BoundFunctionDecl function, BoundModule hir, WitnessModel model)
        {
            var slots = function.Parameters.Select(p => (p.Name, ScopeType.Of(p.Type)));
            var (arguments, complete) = EquivalenceWitness.Values(slots, hir.Analysis, model, readCases: true);
            return complete && arguments is not null ? new(InputSource.Witness, arguments) : null;
        }
    }

    internal sealed class Trial(SearchInput input)
    {
        internal SearchInput Input { get; } = input;
        internal string? Origin { get; set; }
        internal List<(RouteSite Site, bool Rejected)>? Routes { get; set; }
        internal IReadOnlyList<DocExplorationStep> History { get; set; } = [];
        internal List<bool>? Rejections { get; set; }
        internal bool ProvenClaim { get; set; }
        internal SubjectOutcome? Result { get; set; }
        internal EngineComparison? Engines { get; set; }
        internal SubjectOutcome? Variant { get; set; }
        internal CaseVerdict? Assertion { get; set; }
        internal IReadOnlyList<OutcomeKey> Taken { get; set; } = [];
        internal IReadOnlyList<MissedOutcome> Hits { get; set; } = [];
        internal bool Excluded { get; set; }
        internal bool Lost { get; set; }
        internal bool Differs => Result is { } left && Variant is { } right && !Lost && !SameOutcome(left, right);
    }

    // Each search makes its own admission decisions and counts distinct inputs.
    internal sealed class Search(int budget, ulong seed)
    {
        internal const int GeneratorVersion = 5;
        internal bool? HistoryClaims { get; init; }
        internal string? HistoryDraft { get; set; }
        internal DocReach? Reach { get; set; }
        internal IReadOnlyList<(int Line, int Column, int Checked)> HistoryClaimInputs { get; set; } = [];
        internal int Executions { get; set; }
        internal int Emitted { get; set; }
        internal int Reused { get; set; }
        internal int Independent { get; set; }
        internal int Budget { get; } = budget;
        internal ulong Seed { get; } = seed;
        internal bool Withheld { get; set; } = true;
        internal long? Population { get; set; }
        internal SearchStop Stop { get; set; } = SearchStop.Unavailable;
        internal string? Reason { get; set; }
        internal List<Trial> Trials { get; } = [];
        internal int Checked => Trials.Count(t => !t.Excluded && !t.Lost && t.Assertion is not { Counted: false });
        internal int Excluded => Trials.Count(t => t.Excluded);
    }

    internal sealed record SearchOptions(int Budget, ulong Seed, bool Guided = true)
    {
        internal IReadOnlyList<SearchInput> Prior { get; init; } = [];
        internal IReadOnlyList<OutcomeKey> Missing { get; init; } = [];
        internal IReadOnlyList<OutcomeKey> Dead { get; init; } = [];
        internal BoundModule? Variant { get; init; }
        internal EquivalenceAssessment? Comparison { get; init; }
        internal BoundForall? Claim { get; init; }
        internal int Assertion { get; init; }
        internal Action<Trial>? Observe { get; init; }
        internal SearchInput? Replay { get; init; }
        internal bool PriorOnly { get; init; }
        internal IndependentInputs? Control { get; init; }
        internal SampleProgram? Program { get; init; }
    }

    internal static Search Explore(BoundFunctionDecl function, BoundModule hir, SearchOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(options.Budget);
        cancellationToken.ThrowIfCancellationRequested();
        var search = new Search(options.Budget, options.Seed);
        try
        {
            ExploreCore(function, hir, options, search, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (OperationalReason(ex) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            search.Stop = SearchStop.Incomplete;
            search.Reason = "resource limit";
        }
        return search;
    }

    internal static Search NewSearch(BoundFunctionDecl function, BoundModule hir, SearchOptions options) =>
        new(options.Budget, options.Seed) { Withheld = Disclosure(hir).ProtectsGeneratedInputs(hir, function) };

    // Protected flows track the active call chain. Each thread must traverse it independently.
    [ThreadStatic] private static ConditionalWeakTable<BoundModule, DocRedaction>? _disclosures;
    private static readonly ConditionalWeakTable<BoundModule, object> HasExternCache = new();
    private static readonly ConditionalWeakTable<BoundFunctionDecl, EquivalenceSeeds> DirectSeedsCache = new();
    [ThreadStatic] private static ConditionalWeakTable<BoundFunctionDecl, TargetSet>? _directTargets;
    private static readonly ConditionalWeakTable<BoundFunctionDecl, Domains> GuidedDomains = new();
    private static readonly ConditionalWeakTable<BoundFunctionDecl, Domains> IndependentDomains = new();

    private sealed record Domains(Axis[] Axes, long? Population);

    private static readonly object BoxedTrueFlag = true;
    private static readonly object BoxedFalseFlag = false;

    private static bool ScopeHasExtern(BoundModule hir)
    {
        if (HasExternCache.TryGetValue(hir, out var cached))
            return ReferenceEquals(cached, BoxedTrueFlag);
        var hasExtern = false;
        foreach (var m in SampleProgram.ModulesFor(hir))
        {
            if (m.IsExtern) { hasExtern = true; break; }
            if (m.SyntaxTree is { } tree && Compiler.Syntax.Views.ModuleSyntax.Of(tree) is { } syntax)
            {
                foreach (var decl in syntax.Declarations)
                {
                    if (decl is Compiler.Syntax.Views.FunctionDeclarationSyntax { FunctionKind: FunctionKind.Extern })
                    {
                        hasExtern = true;
                        break;
                    }
                }
                if (hasExtern) break;
            }
        }
        HasExternCache.TryAdd(hir, hasExtern ? BoxedTrueFlag : BoxedFalseFlag);
        return hasExtern;
    }

    private static bool Supported(BoundFunctionDecl function, BoundModule hir) =>
        function is { Body: not null, Kind: FunctionKind.Pure or FunctionKind.Contextual, Synthesized: false }
        && (!ScopeHasExtern(hir)
            || !ExternTaintAnalyzer.Analyze(SampleProgram.ModulesFor(hir)).ReachesExtern(hir.Name + "." + function.Name));

    private static string? HostInAssertion(BoundModule module, BoundForall? claim, int assertion)
    {
        if (claim is null) return null;
        if (!ScopeHasExtern(module)) return null;
        var modules = SampleProgram.ModulesFor(module);
        if (!modules.Any(m => m.IsExtern)) return null;
        var taint = ExternTaintAnalyzer.Analyze(modules);
        foreach (var call in AssertionRoots(claim, assertion).SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundCall>())
        {
            if (call.Target is not BoundDeclarationSymbol target) continue;
            var name = target.Module + "." + target.Name;
            if (module.Analysis.FunctionIn(target.Module, target.Name)?.Kind == FunctionKind.Extern) return name;
            if (taint.ReachedExtern(name) is { } host) return host;
        }
        return null;
    }

    private static DocRedaction Disclosure(BoundModule hir)
    {
        var cache = _disclosures ??= new();
        if (cache.TryGetValue(hir, out var cached)) return cached;
        var modules = SampleProgram.ModulesFor(hir).Select(hir.Declaring).ToArray();
        var redaction = DocRedaction.ForBoundModules(modules);
        cache.TryAdd(hir, redaction);
        if (hir.Analysis.OwnerSet is { } owner && owner.MatchesExactModules(modules))
            foreach (var module in modules)
                cache.TryAdd(module, redaction);
        return redaction;
    }

    /// <summary>Zero-bucket read-only dictionary view over a parameter name array and drawn tuple.</summary>
    internal sealed class ParameterTupleDictionary(string[] names, object[] tuple) : IReadOnlyDictionary<string, object>
    {
        internal object[] Tuple => tuple;
        internal string[] Names => names;

        public int Count => names.Length;

        public IEnumerable<string> Keys => names;

        public IEnumerable<object> Values => tuple;

        public object this[string key] =>
            TryGetValue(key, out var value) ? value : throw new KeyNotFoundException($"The given key '{key}' was not present.");

        public bool ContainsKey(string key) => IndexOf(key) >= 0;

        public bool TryGetValue(string key, [MaybeNullWhen(false)] out object value)
        {
            var idx = IndexOf(key);
            if (idx >= 0)
            {
                value = tuple[idx];
                return true;
            }
            value = null!;
            return false;
        }

        private int IndexOf(string key)
        {
            for (var i = 0; i < names.Length; i++)
                if (string.Equals(names[i], key, StringComparison.Ordinal))
                    return i;
            return -1;
        }

        public IEnumerator<KeyValuePair<string, object>> GetEnumerator()
        {
            for (var i = 0; i < names.Length; i++)
                yield return new KeyValuePair<string, object>(names[i], tuple[i]);
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Allocation-free structural equality and hashing over sampled input tuples matching
    /// <see cref="Identity"/> (including exact decimal scale bits).</summary>
    internal sealed class TupleIdentityComparer : IEqualityComparer<object[]>
    {
        internal static readonly TupleIdentityComparer Instance = new();

        public bool Equals(object[]? x, object[]? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null || x.Length != y.Length) return false;
            for (var i = 0; i < x.Length; i++)
                if (!ValueEquals(x[i], y[i]))
                    return false;
            return true;
        }

        public int GetHashCode(object[] obj)
        {
            var hash = new HashCode();
            for (var i = 0; i < obj.Length; i++)
                AddValueHash(ref hash, obj[i]);
            return hash.ToHashCode();
        }

        internal static bool ValueEquals(object? a, object? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a is null || b is null) return false;
            if (a is decimal da)
            {
                if (b is not decimal db) return false;
                Span<int> ba = stackalloc int[4];
                Span<int> bb = stackalloc int[4];
                decimal.GetBits(da, ba);
                decimal.GetBits(db, bb);
                return ba[0] == bb[0] && ba[1] == bb[1] && ba[2] == bb[2] && ba[3] == bb[3];
            }
            if (a is VariantValue va)
            {
                if (b is not VariantValue vb || !string.Equals(va.Union, vb.Union, StringComparison.Ordinal)
                    || !string.Equals(va.Variant, vb.Variant, StringComparison.Ordinal))
                    return false;
                var pa = va.Payload;
                var pb = vb.Payload;
                var ca = pa?.Count ?? 0;
                var cb = pb?.Count ?? 0;
                if (ca != cb) return false;
                for (var i = 0; i < ca; i++)
                    if (!ValueEquals(pa![i], pb![i])) return false;
                return true;
            }
            if (a is RecordValue ra)
            {
                if (b is not RecordValue rb || !string.Equals(ra.TypeName, rb.TypeName, StringComparison.Ordinal)
                    || ra.Fields.Count != rb.Fields.Count)
                    return false;
                foreach (var kv in ra.Fields)
                    if (!rb.Fields.TryGetValue(kv.Key, out var rv) || !ValueEquals(kv.Value, rv))
                        return false;
                return true;
            }
            if (a is Option<object?> oa)
                return b is Option<object?> ob && oa.IsSome == ob.IsSome && (oa.IsNone || ValueEquals(oa.Value, ob.Value));
            if (a is MapValue ma)
            {
                if (b is not MapValue mb || ma.Entries.Count != mb.Entries.Count) return false;
                foreach (var entry in ma.Entries)
                {
                    var found = false;
                    foreach (var other in mb.Entries)
                        found |= ValueEquals(entry.Key, other.Key) && ValueEquals(entry.Value, other.Value);
                    if (!found) return false;
                }
                return true;
            }
            if (a is IReadOnlyList<object> la)
            {
                if (b is not IReadOnlyList<object> lb || la.Count != lb.Count) return false;
                for (var i = 0; i < la.Count; i++)
                    if (!ValueEquals(la[i], lb[i])) return false;
                return true;
            }
            return Equals(a, b);
        }

        internal static void AddValueHash(ref HashCode hash, object? value)
        {
            switch (value)
            {
                case null:
                    hash.Add(0);
                    return;
                case decimal d:
                {
                    Span<int> bits = stackalloc int[4];
                    decimal.GetBits(d, bits);
                    hash.Add(bits[0]);
                    hash.Add(bits[1]);
                    hash.Add(bits[2]);
                    hash.Add(bits[3]);
                    return;
                }
                case VariantValue v:
                    hash.Add(v.Union, StringComparer.Ordinal);
                    hash.Add(v.Variant, StringComparer.Ordinal);
                    if (v.Payload is { Count: > 0 } payload)
                        for (var i = 0; i < payload.Count; i++)
                            AddValueHash(ref hash, payload[i]);
                    return;
                case RecordValue r:
                    hash.Add(r.TypeName, StringComparer.Ordinal);
                    // Order-independent combine for field hash.
                    var acc = 0;
                    foreach (var kv in r.Fields)
                    {
                        var fh = new HashCode();
                        fh.Add(kv.Key, StringComparer.Ordinal);
                        AddValueHash(ref fh, kv.Value);
                        acc ^= fh.ToHashCode();
                    }
                    hash.Add(acc);
                    return;
                case Option<object?> option:
                    hash.Add(option.IsSome);
                    if (option.IsSome) AddValueHash(ref hash, option.Value);
                    return;
                case MapValue map:
                    var entries = 0;
                    foreach (var entry in map.Entries)
                    {
                        var eh = new HashCode();
                        AddValueHash(ref eh, entry.Key);
                        AddValueHash(ref eh, entry.Value);
                        entries ^= eh.ToHashCode();
                    }
                    hash.Add(entries);
                    return;
                case IReadOnlyList<object> list:
                    hash.Add(list.Count);
                    for (var i = 0; i < list.Count; i++)
                        AddValueHash(ref hash, list[i]);
                    return;
                default:
                    hash.Add(value);
                    return;
            }
        }
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "A seed reproduces the order of verification inputs.")]
    private static void ExploreCore(BoundFunctionDecl function, BoundModule hir, SearchOptions options,
        Search search, CancellationToken token)
    {
        var disclosure = Disclosure(hir);
        search.Withheld = disclosure.ProtectsGeneratedInputs(hir, function);
        if (!hir.DeclarationsOf<BoundFunctionDecl>().Any(f => ReferenceEquals(f, function)) || !Supported(function, hir)) { search.Reason = "unsupported function"; return; }
        var claim = options.Claim;
        if (claim is not null && (options.Variant is not null || !function.Forall.Any(c => ReferenceEquals(c, claim))
            || (uint)options.Assertion >= claim.Rows.Length || claim.Bindings.Any(b => b.UsedAtTwoTypes)))
        {
            search.Reason = "the claim needs different bindings";
            return;
        }
        if (HostInAssertion(hir, claim, options.Assertion) is { } host)
        {
            search.Reason = "host call " + host;
            return;
        }
        var inputs = InputsOf(function, claim);

        EquivalenceSide? variant = null;
        if (options.Variant is { } other)
        {
            if (other.Name != hir.Name || other.Declaration<BoundFunctionDecl>(function.Name) is not { } changed
                || !Supported(changed, other) || InputsOf(changed) is not { } theirs || theirs.Length != inputs.Length
                || inputs.Zip(theirs).Any(pair => pair.First.Name != pair.Second.Name || pair.First.Capability != pair.Second.Capability
                    || !pair.First.Capability && (pair.First.Type is not { } a || pair.Second.Type is not { } b || !ModuleAnalysis.SameType(a, b))))
            {
                search.Reason = "incompatible variant";
                return;
            }
            search.Withheld |= Disclosure(other).ProtectsGeneratedInputs(other, changed);
            if (options.Comparison?.Verdict is EquivalenceVerdict.Proved or EquivalenceVerdict.EquivalentByExhaustion)
            {
                search.Stop = SearchStop.Equivalent;
                return;
            }
            variant = new EquivalenceSide(changed, other, null, token);
            search.Reason = options.Comparison?.DiagnosticCode ?? (search.Withheld ? null : options.Comparison?.Cause);
        }

        var subject = new EquivalenceSide(function, hir, null, token, prebuiltSampleProgram: options.Program);
        // A row or an example can state a protected value, and a report shows the inputs of the search.
        var authored = options.Guided && (search.Withheld || !UsesRedactingTag(hir));
        Axis[] axes;
        TargetSet? targets = null;
        List<Dictionary<string, object>>? authoredExamples = null;
        var canCacheDomains = claim is null && options.Variant is null && !search.Withheld;
        var domainCache = options.Guided ? GuidedDomains : IndependentDomains;
        if (options.Guided)
        {
            if (canCacheDomains)
            {
                targets = (_directTargets ??= new()).GetValue(function, _ =>
                {
                    var roots = function.Checks.Select(c => c.Condition).Append(function.Body!);
                    return new TargetSet([.. roots.SelectMany(HirWalk.DescendantsAndSelf)], disclosure.Results, null);
                });
            }
            else
            {
                var assertion = AssertionRoots(claim, options.Assertion).ToArray();
                var roots = assertion.Concat(function.Checks.Select(c => c.Condition)).Append(function.Body!);
                targets = new TargetSet([.. roots.SelectMany(HirWalk.DescendantsAndSelf)], disclosure.Results, claim?.Where);
            }
        }
        if (canCacheDomains && domainCache.TryGetValue(function, out var cached))
        {
            axes = cached.Axes;
            search.Population = cached.Population;
        }
        else
        {
            var assertion = AssertionRoots(claim, options.Assertion).ToArray();
            var seeds = assertion.Length == 0
                ? DirectSeedsCache.GetValue(function, _ => EquivalenceChecker.SeedsFor(hir, function, assertion))
                : EquivalenceChecker.SeedsFor(hir, function, assertion);
            if (authored)
            {
                var exampleCap = !options.PriorOnly && search.Budget > TextValueLimit ? search.Budget : TextValueLimit;
                authoredExamples = subject.Examples(exampleCap).ToList();
                seeds = seeds with { RowValues = [.. authoredExamples.Take(TextValueLimit).SelectMany(row => row.Values).SelectMany(ValuesIn)] };
            }
            axes = new Axis[inputs.Length];
            for (var i = 0; i < inputs.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (DomainOf(inputs[i], hir, seeds, targets) is not { } axis)
                {
                    search.Reason = "no generator for " + NameOf(inputs[i]);
                    return;
                }
                axes[i] = axis;
            }
            search.Population = Population(axes);
            if (canCacheDomains)
                domainCache.TryAdd(function, new Domains(axes, search.Population));
        }
        // A replay and a prior input supply their own values. A listing needs none.
        var listed = options.Guided && search.Population <= search.Budget;
        if (options.Replay is null && !options.PriorOnly && !listed
            && Array.FindIndex(axes, axis => axis.Values.Length == 0) is >= 0 and var unknown)
        {
            search.Population = null;
            search.Reason = "no valid value found for " + NameOf(inputs[unknown]);
            return;
        }
        static string NameOf(InputSlot input) => input.Type?.Name.Format() ?? input.Name;

        var inputNames = new string[inputs.Length];
        for (var i = 0; i < inputs.Length; i++) inputNames[i] = inputs[i].Name;
        var takenIndex = options.Observe is null && claim is null ? subject.BuildTakenIndex() : SampleRun.TakenSiteIndex.Empty;
        var judge = claim is null ? null : EvaluatedForall.Of(claim, function, hir, cancellationToken: token);
        var initialCap = Math.Min(search.Budget, 4096);
        if (initialCap > 0) search.Trials.EnsureCapacity(initialCap);
        var seen = new Dictionary<object[], Trial>(initialCap, TupleIdentityComparer.Instance);
        var remaining = options.Missing.Count == 0 ? null : options.Missing.Except(options.Dead).ToHashSet();
        if (remaining is { Count: 0 }) remaining = null;
        bool Full() => search.Trials.Count >= search.Budget || search.Trials.Count == search.Population
            || search.Stop == SearchStop.Distinguished;

        void Visit(object[] tuple, InputSource source)
        {
            token.ThrowIfCancellationRequested();
            // The search ends when it holds as many inputs as the population, so each one must belong to it.
            if (search.Population is not null && !axes.Zip(tuple).All(pair => pair.First.Fits(pair.Second))) return;
            if (seen.TryGetValue(tuple, out var prior)) { prior.Input.Source |= source; return; }
            if (Full()) return;
            var arguments = new ParameterTupleDictionary(inputNames, tuple);
            var trial = new Trial(new SearchInput(source, arguments));
            seen.Add(tuple, trial);
            search.Trials.Add(trial);
            trial.Lost = true;
            try
            {
                Evaluate(trial, tuple, arguments);
            }
            catch (Exception ex) when (CoreEvaluationRefusal.Within(ex) is not null || DefectOf(ex) is not null)
            {
                search.Reason = "input evaluation failed";
            }
        }

        void Evaluate(Trial trial, object[] tuple, ParameterTupleDictionary arguments)
        {
            if (judge is not null)
            {
                CaseVerdict verdict;
                try { verdict = judge.JudgeTuple(tuple, options.Assertion); }
                finally { search.Executions = judge.Executions; }
                trial.Assertion = verdict;
                trial.Excluded = verdict.Kind is CaseKind.Excluded or CaseKind.Unreached;
                trial.Lost = !trial.Excluded && verdict.Kind is not (CaseKind.Held or CaseKind.Fails or CaseKind.LandingThrew)
                    && (verdict.Escape is null || DefectOf(verdict.Escape) is null);
                return;
            }
            if (!subject.Admits(tuple) || variant is not null && !variant.Admits(tuple))
            {
                trial.Lost = false;
                trial.Excluded = true;
                return;
            }
            if (options.Observe is { } observe)
            {
                observe(trial);
                if (!trial.Lost && remaining is { Count: > 0 }) remaining.ExceptWith(trial.Taken);
                return;
            }
            trial.Result = subject.ObserveWithTaken(tuple, takenIndex, out var taken);
            trial.Taken = taken;
            trial.Variant = variant?.Observe(tuple);
            trial.Lost = trial.Result.Value.Kind == SubjectOutcomeKind.Unknown || trial.Variant?.Kind == SubjectOutcomeKind.Unknown;
            if (!trial.Lost && remaining is { Count: > 0 }) remaining.ExceptWith(trial.Taken);
            if (trial.Differs)
            {
                search.Stop = SearchStop.Distinguished;
                search.Reason = null;
            }
        }

        void Propose(IReadOnlyDictionary<string, object> arguments, InputSource source, string[]? slots = null)
        {
            var tuple = new object[axes.Length];
            var given = 0;
            for (var i = 0; i < axes.Length; i++)
            {
                // An input that names no capability uses the value a verify row uses.
                if (arguments.TryGetValue(slots?[i] ?? inputNames[i], out var item)) given++;
                else item = DefaultOf(inputs[i]);
                if (item is null || !axes[i].Fits(item)) return;
                tuple[i] = item;
            }
            if (slots is null && arguments.Count != given) return;
            Visit(tuple, source);
        }

        var useSubjectSession = judge is null && options.Observe is null && variant is null;
        var useJudgeSession = judge is not null && options.Observe is null;
        if (useSubjectSession) subject.BeginSession();
        if (useJudgeSession) judge!.BeginSession();
        try
        {
        if (options.Replay is { } replay)
        {
            Propose(replay.Values, replay.Source);
            search.Stop = SearchStop.Incomplete;
            return;
        }
        if (options.Control is { CanDraw: true } control && search.Budget > 0)
        {
            var reserve = Math.Max(1, search.Budget / 10);
            var independent = new Random(unchecked((int)search.Seed ^ 0x51ed270b));
            Draw(independent, reserve, control.Draw);
            search.Independent = search.Trials.Count;
        }
        if (options.Guided && search.Budget > 0)
        {
            if (!options.PriorOnly && authored)
            {
                var examples = authoredExamples is not null
                    ? authoredExamples.Take(search.Budget)
                    : subject.Examples(search.Budget);
                foreach (var example in examples) Propose(example, InputSource.Example);
                if (judge is not null)
                    foreach (var example in Examples(claim!, judge, search.Budget)) Propose(example, InputSource.Example);
            }
            string[]? slots = null;
            if (options.PriorOnly && claim is not null)
            {
                var names = ParameterSlots(claim, claim.Rows[options.Assertion], includeNamed: true);
                slots = inputNames.Select(input => names.FirstOrDefault(pair => pair.Value == input).Key ?? input).ToArray();
            }
            foreach (var input in options.Prior) Propose(input.Values, input.Source, slots);
            if (variant is not null && options.Comparison is { ArgumentsComplete: true, Arguments: { } args })
                Propose(args, InputSource.Mutation);
        }
        if (!options.PriorOnly && listed) Enumerate();
        else if (!options.PriorOnly && options.Guided && !Full())
        {
            var boundaries = inputs.Select((input, i) => Targets(input, hir, targets, axes[i])).ToArray();
            using var neighbours = Neighbours(boundaries).GetEnumerator();
            if (judge is null && remaining is { Count: > 0 })
            {
                while (!Full() && search.Trials.Count < Math.Max(1, search.Budget / 2) && neighbours.MoveNext())
                    Visit(neighbours.Current, InputSource.Boundary);
                if (!Full() && remaining.Count != 0) AskSolver();
            }
            while (!Full() && neighbours.MoveNext()) Visit(neighbours.Current, InputSource.Boundary);

            void AskSolver()
            {
                if (useSubjectSession) subject.EndSession();
                try
                {
                    using var scope = SolverBounds.UseExecutionCancellation(token);
                    var keys = options.Missing.Where(remaining!.Contains).Distinct().Take(search.Budget - search.Trials.Count).ToArray();
                    var models = OutcomeReachability.InputsReaching(function, hir,
                        ExternTaintAnalyzer.Analyze(SampleProgram.ModulesFor(hir)), keys);
                    foreach (var key in keys)
                        if (remaining.Contains(key) && models.TryGetValue(key, out var model)
                            && ModelArguments(function, hir, model) is { } input) Propose(input, InputSource.Outcome);
                }
                finally
                {
                    if (useSubjectSession) subject.BeginSession();
                }
            }
        }
        if (!options.PriorOnly && !Full())
        {
            var random = new Random(unchecked((int)(search.Seed ^ (search.Seed >> 32))));
            Draw(random, search.Budget, (rng, retry) => DrawTuple(axes, rng, retry));
            // The draws repeat more often as they near a finite population.
            if (options.Guided && search.Population is not null) Enumerate();
            if (!Full()) search.Reason ??= "draw limit reached";
        }
        }
        finally
        {
            if (useSubjectSession) subject.EndSession();
            if (useJudgeSession) judge!.EndSession();
        }
        if (search.Stop == SearchStop.Distinguished) return;
        search.Stop = ExplorationPolicyFunctions.AfterTraversal(search.Trials.Any(t => t.Lost),
            search.Trials.Count == search.Population,
            search.Checked > 0 || search.Trials.Any(t => t.Assertion?.Kind == CaseKind.FilterDefect),
            options.PriorOnly || search.Trials.Count == search.Budget);

        void Enumerate()
        {
            for (long i = 0; i < search.Population && !Full(); i++) Visit(TupleAt(axes, i), InputSource.Enumeration);
        }

        void Draw(Random random, int limit, Func<Random, bool, object[]> next)
        {
            var retry = false;
            for (long draw = 0; !Full() && search.Trials.Count < limit && draw < 4L * limit; draw++)
            {
                var before = search.Trials.Count;
                Visit(next(random, retry), InputSource.Draw);
                retry = search.Trials.Count == before;
            }
        }
    }
}
