using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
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
        internal const int GeneratorVersion = 3;
        internal bool? HistoryClaims { get; init; }
        internal string? HistoryDraft { get; set; }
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

    private static readonly ConditionalWeakTable<BoundModule, DocRedaction> DisclosureCache = new();
    private static readonly ConditionalWeakTable<BoundModule, object> HasExternCache = new();
    private static readonly ConditionalWeakTable<BoundFunctionDecl, EquivalenceSeeds> DirectSeedsCache = new();
    private static readonly ConditionalWeakTable<BoundFunctionDecl, TargetSet> DirectTargetsCache = new();
    private static readonly ConditionalWeakTable<BoundFunctionDecl, CachedDomains> DirectDomainsCache = new();

    private sealed class CachedDomains
    {
        public Axis[]? IndependentAxes;
        public object[][]? IndependentValues;
        public long? IndependentPopulation;
        public bool HasIndependent;
        public Axis[]? GuidedAxes;
        public object[][]? GuidedValues;
        public long? GuidedPopulation;
        public bool HasGuided;
    }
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
        function is { Body: not null, Kind: FunctionKind.Pure, Capabilities.Length: 0, Synthesized: false }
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

    private static DocRedaction Disclosure(BoundModule hir) =>
        DisclosureCache.GetValue(hir, static m => new DocRedaction([.. SampleProgram.ModulesFor(m).Select(mod => m.Declaring(mod))]));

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
        var parameters = claim is null
            ? function.Parameters.Select(p => (p.Name, Type: p.Type.Type)).ToArray()
            : claim.Bindings.Select(b => (b.Name, b.Type)).ToArray();

        EquivalenceSide? variant = null;
        if (options.Variant is { } other)
        {
            if (other.Name != hir.Name || other.Declaration<BoundFunctionDecl>(function.Name) is not { } changed
                || !Supported(changed, other) || changed.Parameters.Length != parameters.Length
                || function.Parameters.Zip(changed.Parameters).Any(pair => pair.First.Name != pair.Second.Name
                    || pair.First.Type.Type is not { } a || pair.Second.Type.Type is not { } b || !ModuleAnalysis.SameType(a, b)))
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

        Axis[] axes;
        object[][] values;
        TargetSet? targets = null;
        var canCacheDomains = claim is null && options.Variant is null && !search.Withheld;
        CachedDomains? domainCache = canCacheDomains ? DirectDomainsCache.GetOrCreateValue(function) : null;
        if (options.Guided)
        {
            if (canCacheDomains)
            {
                targets = DirectTargetsCache.GetValue(function, _ =>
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
        if (domainCache is not null && !options.Guided && domainCache.HasIndependent)
        {
            axes = domainCache.IndependentAxes!;
            values = domainCache.IndependentValues!;
            search.Population = domainCache.IndependentPopulation;
        }
        else if (domainCache is not null && options.Guided && domainCache.HasGuided)
        {
            axes = domainCache.GuidedAxes!;
            values = domainCache.GuidedValues!;
            search.Population = domainCache.GuidedPopulation;
        }
        else
        {
            var assertion = AssertionRoots(claim, options.Assertion).ToArray();
            var seeds = assertion.Length == 0
                ? DirectSeedsCache.GetValue(function, _ => EquivalenceChecker.SeedsFor(hir, function, assertion))
                : EquivalenceChecker.SeedsFor(hir, function, assertion);
            axes = new Axis[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (parameters[i].Type is not { } type
                    || Domain(type, hir, 0, seeds, parameters[i].Name, targets) is not { Values.Length: > 0 } axis)
                {
                    search.Reason = "no generator for " + parameters[i].Type?.Name.Head;
                    return;
                }
                axes[i] = axis;
            }
            values = new object[axes.Length][];
            var allFinite = true;
            for (var i = 0; i < axes.Length; i++)
            {
                values[i] = axes[i].Values;
                if (!axes[i].Finite) allFinite = false;
            }
            var pop = allFinite ? Population(values) : null;
            search.Population = pop;
            if (domainCache is not null)
            {
                if (options.Guided)
                {
                    domainCache.GuidedAxes = axes;
                    domainCache.GuidedValues = values;
                    domainCache.GuidedPopulation = pop;
                    domainCache.HasGuided = true;
                }
                else
                {
                    domainCache.IndependentAxes = axes;
                    domainCache.IndependentValues = values;
                    domainCache.IndependentPopulation = pop;
                    domainCache.HasIndependent = true;
                }
            }
        }

        var paramNames = new string[parameters.Length];
        for (var i = 0; i < parameters.Length; i++) paramNames[i] = parameters[i].Name;
        var subject = new EquivalenceSide(function, hir, null, token);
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
            if (seen.TryGetValue(tuple, out var prior)) { prior.Input.Source |= source; return; }
            if (Full()) return;
            var arguments = new ParameterTupleDictionary(paramNames, tuple);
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
            if (slots is null && arguments.Count != axes.Length) return;
            var tuple = new object[axes.Length];
            for (var i = 0; i < axes.Length; i++)
            {
                if (!arguments.TryGetValue(slots?[i] ?? parameters[i].Name, out var item) || !axes[i].Fits(item)) return;
                tuple[i] = item;
            }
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
        if (options.Control is { Capacity: > 0 } control && search.Budget > 0)
        {
            var reserve = Math.Max(1, search.Budget / 10);
            var independent = new Random(unchecked((int)search.Seed ^ 0x51ed270b));
            Draw(independent, reserve, control.Draw);
            search.Independent = search.Trials.Count;
        }
        if (options.Guided && search.Budget > 0)
        {
            if (!options.PriorOnly)
            {
                foreach (var example in subject.Examples(search.Budget)) Propose(example, InputSource.Example);
                if (judge is not null)
                    foreach (var example in Examples(claim!, judge, search.Budget)) Propose(example, InputSource.Example);
            }
            string[]? slots = null;
            if (options.PriorOnly && claim is not null)
            {
                var names = ParameterSlots(claim, claim.Rows[options.Assertion], includeNamed: true);
                slots = parameters.Select(p => names.FirstOrDefault(pair => pair.Value == p.Name).Key ?? p.Name).ToArray();
            }
            foreach (var input in options.Prior) Propose(input.Values, input.Source, slots);
            if (variant is not null && options.Comparison is { ArgumentsComplete: true, Arguments: { } args })
                Propose(args, InputSource.Mutation);
        }
        if (!options.PriorOnly && options.Guided && search.Population is { } size)
        {
            for (long i = 0; i < size && !Full(); i++)
                Visit(TupleAt(values, i), InputSource.Enumeration);
        }
        else if (!options.PriorOnly && options.Guided && !Full())
        {
            var boundaries = parameters.Select((p, i) => Targets(p.Name, p.Type!, hir, targets, axes[i])).ToArray();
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
