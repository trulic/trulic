using System.Collections;
using System.Numerics;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Verification.Smt;

/// <summary>
/// The lowered program a sampler runs a claim over (ADR-0049): the modules the claim's typed IR was built over, lowered
/// once and kept for the next claim over the same modules. A lowered program is read-only; each run takes its own
/// evaluator.
/// </summary>
internal sealed class SampleProgram
{
    private const int Kept = 16;
    private static readonly object Gate = new();
    private static readonly LinkedList<(ParsedModule[] Modules, SampleProgram Program)> Recent = new();
    private static readonly LinkedList<(ParsedModule[] Modules, BoundFunctionDecl Extra, SampleProgram Program)> RecentExtra = new();
    private static readonly ConditionalWeakTable<BoundModule, SampleProgram> BoundProgramCache = new();
    private static readonly ConditionalWeakTable<IReadOnlyList<BoundModule>, SampleProgram> OfRuns = new();

    private SampleProgram(CoreProgram program, CoreBranchSites? sites = null)
    {
        Program = program;
        Sites = sites ?? CoreBranchSites.Of(program);
    }

    /// <summary>Wraps an already-lowered <see cref="CoreProgram"/> without re-lowering.</summary>
    public static SampleProgram FromCoreProgram(CoreProgram program, CoreBranchSites? sites = null) =>
        new(program, sites);

    public CoreProgram Program { get; }

    public CoreBranchSites Sites { get; }

    internal static CoreEvaluationBudget Budget(long steps = CoreEvaluationBudget.DefaultSteps) =>
        new(steps) { AllowsDecimalGrid = static places => NumericEvidencePolicy.NumericEvidencePolicyFunctions.EncodesDecimalGrid(places) };

    /// <summary>A new evaluator of the program, for one run on one thread.</summary>
    public CoreEvaluator Evaluator() => CoreEvaluator.Over(Program, Sites, Budget());

    /// <summary>The program of <paramref name="modules"/>.</summary>
    public static SampleProgram Of(IReadOnlyList<ParsedModule> modules)
    {
        var key = modules.ToArray();
        lock (Gate)
        {
            for (var node = Recent.First; node is not null; node = node.Next)
            {
                if (!Same(node.Value.Modules, key))
                    continue;
                Recent.Remove(node);
                Recent.AddFirst(node);
                return node.Value.Program;
            }
        }
        var built = new SampleProgram(CoreProgram.Build(key, [.. key.Select(module => module.Name + ".trulic")], config: null));
        lock (Gate)
        {
            Recent.AddFirst((key, built));
            while (Recent.Count > Kept)
                Recent.RemoveLast();
        }
        return built;
    }

    /// <summary>The program of a verified project, lowered once for all the searches that follow the verification, or null
    /// when an external module takes part.</summary>
    internal static SampleProgram? OfRun(VerifyRun run)
    {
        if (run.Modules.Count == 0 || run.Modules.Any(module => module.IsExtern)) return null;
        return run.Analysis?.Bound is { } bound && bound.Count == run.Modules.Count ? OfRuns.GetValue(bound, Build) : Build(HirBinder.Bind(run.Modules));

        SampleProgram Build(IReadOnlyList<BoundModule> modules) =>
            new(CoreProgram.Build(modules, extraFunctions: null, run.ModulePaths, run.Config));
    }

    /// <summary>The program a claim of <paramref name="hir"/> runs over, lowering <paramref name="function"/> directly
    /// as an extra function of <paramref name="hir"/> when it is synthesized or absent from its declarations.</summary>
    public static SampleProgram For(BoundModule hir, BoundFunctionDecl? function = null)
    {
        if (function is null
            || (!function.Synthesized
                && hir.DeclarationsOf<BoundFunctionDecl>().Any(each => ReferenceEquals(each, function))))
            return OfBound(hir);
        return OfExtra(hir, function);
    }

    private static readonly AsyncLocal<SampleProgram?> ActiveShared = new();

    internal static IDisposable UseShared(SampleProgram? shared)
    {
        if (shared is null) return NoOpScope.Instance;
        var previous = ActiveShared.Value;
        ActiveShared.Value = shared;
        return new RestoreScope(previous);
    }

    private sealed class NoOpScope : IDisposable
    {
        public static readonly NoOpScope Instance = new();
        public void Dispose() { }
    }

    private sealed class RestoreScope(SampleProgram? previous) : IDisposable
    {
        public void Dispose() => ActiveShared.Value = previous;
    }

    private static SampleProgram? TryUseActiveShared(BoundModule hir)
    {
        if (ActiveShared.Value is not { } shared)
            return null;
        if (shared.Program.Module(hir.Name) is not { } mod)
            return null;
        if (ReferenceEquals(mod.Analysis, hir.Analysis))
            return shared;
        if (hir.Analysis.ReadsShadowedSubjectsByName
            && hir.Analysis.OwnerSet is { } ownerSet
            && ReferenceEquals(mod.Analysis.OwnerSet, ownerSet))
            return shared;
        return null;
    }

    private static SampleProgram OfBound(BoundModule hir)
    {
        if (TryUseActiveShared(hir) is { } active)
            return active;
        if (hir.Analysis.ReadsShadowedSubjectsByName)
            return Of(ModulesFor(hir));
        if (BoundProgramCache.TryGetValue(hir, out var fast))
            return fast;
        var key = ModulesFor(hir).ToArray();
        lock (Gate)
        {
            for (var node = Recent.First; node is not null; node = node.Next)
            {
                if (!Same(node.Value.Modules, key))
                    continue;
                Recent.Remove(node);
                Recent.AddFirst(node);
                var hit = node.Value.Program;
                BoundProgramCache.TryAdd(hir, hit);
                return hit;
            }
        }
        var boundModules = BoundModulesFor(hir);
        var built = new SampleProgram(CoreProgram.Build(
            boundModules, extraFunctions: null, [.. boundModules.Select(m => m.Name + ".trulic")], config: null));
        lock (Gate)
        {
            Recent.AddFirst((key, built));
            while (Recent.Count > Kept)
                Recent.RemoveLast();
        }
        BoundProgramCache.TryAdd(hir, built);
        return built;
    }

    private static SampleProgram OfExtra(BoundModule hir, BoundFunctionDecl function)
    {
        var syntaxKey = ModulesFor(hir).ToArray();
        lock (Gate)
        {
            for (var node = RecentExtra.First; node is not null; node = node.Next)
            {
                if (!Same(node.Value.Modules, syntaxKey) || !ReferenceEquals(node.Value.Extra, function))
                    continue;
                RecentExtra.Remove(node);
                RecentExtra.AddFirst(node);
                return node.Value.Program;
            }
        }
        var boundModules = BoundModulesFor(hir);
        var built = new SampleProgram(CoreProgram.Build(boundModules, [(hir.Name, function)]));
        lock (Gate)
        {
            RecentExtra.AddFirst((syntaxKey, function, built));
            while (RecentExtra.Count > Kept)
                RecentExtra.RemoveLast();
        }
        return built;
    }

    private static List<BoundModule> BoundModulesFor(BoundModule hir)
    {
        var syntaxModules = hir.Analysis.BuiltOver.Count > 0 ? hir.Analysis.BuiltOver : [hir.Syntax];
        var result = new List<BoundModule>(syntaxModules.Count);
        var hasSelf = false;
        foreach (var module in syntaxModules)
        {
            if (string.Equals(module.Name, hir.Name, StringComparison.Ordinal))
            {
                result.Add(hir);
                hasSelf = true;
            }
            else
            {
                result.Add(hir.Declaring(module));
            }
        }
        if (!hasSelf)
            result.Add(hir);
        return result;
    }

    internal static IReadOnlyList<ParsedModule> ModulesFor(BoundModule hir)
    {
        var modules = hir.Analysis.BuiltOver.Count > 0 ? hir.Analysis.BuiltOver.ToList() : [hir.Syntax];
        var at = modules.FindIndex(module => string.Equals(module.Name, hir.Name, StringComparison.Ordinal));
        if (at < 0)
            modules.Add(hir.Syntax);
        return modules;
    }

    private static bool Same(ParsedModule[] left, ParsedModule[] right)
    {
        if (left.Length != right.Length)
            return false;
        for (var i = 0; i < left.Length; i++)
        {
            if (!ReferenceEquals(left[i], right[i]))
                return false;
        }
        return true;
    }
}

/// <summary>
/// One sampler run over the evaluator: the run context the evaluator records calls and branches on, and the observer
/// that records failures. A forall row observes the subject's returned rejection, including a failed landing
/// it carries. A synthetic transition signals its outcome through <see cref="SampleCheckRejectedException"/>.
/// </summary>
internal sealed partial class SampleRun : IVerificationRunContext, ICoreRunObserver
{
    private readonly List<string> _calls = new(4);
    private readonly List<(int Site, int Outcome)> _running = new(8);
    private readonly List<(int Site, int Outcome)> _taken = new(8);
    private readonly Dictionary<Exception, SampleLanding> _landings = new(ReferenceEqualityComparer.Instance);
    private bool _runEntered;
    private bool _bodyEntered;

    public SampleRun(SampleProgram program, string enclosing, CancellationToken cancellationToken = default)
    {
        Program = program;
        Evaluator = program.Evaluator();
        Enclosing = enclosing;
        CancellationToken = cancellationToken;
    }

    public bool EvaluatesForall { get; init; }

    public SampleProgram Program { get; }

    public CoreEvaluator Evaluator { get; }

    /// <summary>The target, <c>Module.Function</c>, whose body the run's branches and landings are read in.</summary>
    public string Enclosing { get; }

    /// <summary>Begins a direct run without closure allocation; pair with <see cref="EndDirectRun"/> in a finally block.</summary>
    internal IVerificationRunContext? BeginDirectRun()
    {
        var previous = VerificationContext.Current;
        if (!ReferenceEquals(previous, this)) VerificationContext.SetCurrent(this);
        Evaluator.Observer = this;
        Evaluator.BeginRun(CancellationToken);
        return previous;
    }

    internal void EndDirectRun(IVerificationRunContext? previous)
    {
        // A session that is open keeps its context and its observer.
        if (!ReferenceEquals(previous, this))
        {
            Evaluator.Observer = null;
            VerificationContext.SetCurrent(previous);
        }
        if (_calls.Count > 0) _calls.Clear();
    }

    internal void ClearCalls()
    {
        if (_calls.Count > 0) _calls.Clear();
    }

    /// <summary>Runs <paramref name="body"/> with this run as the context and the observer, its budget reset.</summary>
    public T Run<T>(Func<T> body)
    {
        var previous = BeginDirectRun();
        try
        {
            return body();
        }
        finally
        {
            EndDirectRun(previous);
        }
    }

    /// <summary>Resets all per-observation state so this run and its evaluator can be reused across trials.</summary>
    public void ResetForNextObservation()
    {
        if (_calls.Count > 0) _calls.Clear();
        if (_running.Count > 0) _running.Clear();
        if (_taken.Count > 0) _taken.Clear();
        if (_landings.Count > 0) _landings.Clear();
        _runEntered = false;
        _bodyEntered = false;
        Executions = 0;
        Reused = 0;
    }

    /// <summary>Starts a row: the branches it takes count only once <see cref="CommitRow"/> keeps them.</summary>
    public void BeginRow()
    {
        Evaluator.BeginRun(CancellationToken);
        if (_running.Count > 0) _running.Clear();
        _runEntered = false;
        if (_calls.Count > 0) _calls.Clear();
    }

    /// <summary>Keeps the branches of the row that ran.</summary>
    public void CommitRow()
    {
        if (_running.Count > 0)
            _taken.AddRange(_running);
        _bodyEntered |= _runEntered;
        BeginRow();
    }

    /// <summary>Precomputed mapping from runtime (branchId, outcomeId) to canonical <see cref="Coverage.OutcomeKey"/>
    /// and deterministic sort order so high-volume trials do not re-walk HIR decision sites per trial.</summary>
    internal sealed class TakenSiteIndex
    {
        private static readonly ConditionalWeakTable<IReadOnlyList<Compiler.Lowering.EmittedBranchSite>, TakenSiteIndex> Cache = new();
        private readonly Dictionary<(int Site, int Outcome), (Coverage.OutcomeKey Key, int Rank)> _map;
        private readonly int _minSite;
        private readonly int[]? _siteBase;
        private readonly int[]? _outcomeRanks;
        private readonly Coverage.OutcomeKey[] _byRank;
        private readonly Coverage.OutcomeKey[]?[]? _smallMaskCache;
        private readonly Dictionary<ulong, Coverage.OutcomeKey[]>? _maskCache;
        private readonly object? _maskGate;

        private TakenSiteIndex(
            Dictionary<(int Site, int Outcome), (Coverage.OutcomeKey Key, int Rank)> map,
            Coverage.OutcomeKey[] byRank)
        {
            _map = map;
            _byRank = byRank;
            if (map.Count > 0)
            {
                var minSite = int.MaxValue;
                var maxSite = int.MinValue;
                var maxOutcome = 0;
                foreach (var (site, outcome) in map.Keys)
                {
                    if (site < minSite) minSite = site;
                    if (site > maxSite) maxSite = site;
                    if (outcome > maxOutcome) maxOutcome = outcome;
                }
                var siteSpan = maxSite - minSite + 1;
                if (minSite >= 0 && siteSpan <= 64 && maxOutcome >= 0 && maxOutcome < 16)
                {
                    var stride = maxOutcome + 1;
                    var ranks = new int[siteSpan * stride];
                    Array.Fill(ranks, -1);
                    foreach (var kv in map)
                        ranks[(kv.Key.Site - minSite) * stride + kv.Key.Outcome] = kv.Value.Rank;
                    _minSite = minSite;
                    _siteBase = [siteSpan, stride];
                    _outcomeRanks = ranks;
                }
            }
            if (byRank.Length > 0 && byRank.Length <= 10)
            {
                _smallMaskCache = new Coverage.OutcomeKey[]?[1 << byRank.Length];
            }
            else if (byRank.Length > 0 && byRank.Length <= 64)
            {
                _maskCache = new Dictionary<ulong, Coverage.OutcomeKey[]>(16);
                _maskGate = new object();
            }
        }

        private int LookupRank(int site, int outcome)
        {
            if (_outcomeRanks is not null)
            {
                var s = site - _minSite;
                var span = _siteBase![0];
                var stride = _siteBase[1];
                if ((uint)s < (uint)span && (uint)outcome < (uint)stride)
                    return _outcomeRanks[s * stride + outcome];
                return -1;
            }
            return _map.TryGetValue((site, outcome), out var entry) ? entry.Rank : -1;
        }

        private Coverage.OutcomeKey[] BuildMaskArray(ulong mask)
        {
            var count = BitOperations.PopCount(mask);
            var result = new Coverage.OutcomeKey[count];
            var pos = 0;
            var bits = mask;
            while (bits != 0)
            {
                var bit = BitOperations.TrailingZeroCount(bits);
                result[pos++] = _byRank[bit];
                bits &= bits - 1;
            }
            return result;
        }

        private Coverage.OutcomeKey[] FromMask(ulong mask)
        {
            if (mask == 0) return [];
            if (_smallMaskCache is not null)
            {
                var idx = (int)mask;
                var cached = Volatile.Read(ref _smallMaskCache[idx]);
                if (cached is not null) return cached;
                var built = BuildMaskArray(mask);
                Volatile.Write(ref _smallMaskCache[idx], built);
                return built;
            }
            lock (_maskGate!)
            {
                if (_maskCache!.TryGetValue(mask, out var cached))
                    return cached;
                var result = BuildMaskArray(mask);
                if (_maskCache.Count < 1024)
                    _maskCache[mask] = result;
                return result;
            }
        }

        public static TakenSiteIndex Empty { get; } = new(new(), []);

        public bool IsEmpty => _map.Count == 0;

        public static TakenSiteIndex For(
            BoundFunctionDecl function,
            IReadOnlyDictionary<string, IReadOnlyList<Compiler.Lowering.EmittedBranchSite>> tables,
            string enclosing)
        {
            if (!tables.TryGetValue(enclosing, out var table) || table.Count == 0)
                return Empty;
            if (Cache.TryGetValue(table, out var cached))
                return cached;
            var sites = Coverage.BoundDecisionSites.Of(function);
            var pairs = new List<(int Site, int Outcome, Coverage.OutcomeKey Key)>();
            foreach (var site in table)
            {
                foreach (var outcome in site.Outcomes)
                {
                    var key = Coverage.OutcomeKey.At(site.Location, site.Kind, outcome.OutcomeId);
                    if (sites.IndexOf(key) is not null)
                        pairs.Add((site.BranchId, outcome.OutcomeId, key));
                }
            }
            if (pairs.Count == 0)
            {
                var built = new TakenSiteIndex(new(), []);
                Cache.TryAdd(table, built);
                return built;
            }
            pairs.Sort((a, b) =>
            {
                var cmp = a.Key.Line.CompareTo(b.Key.Line);
                if (cmp != 0) return cmp;
                cmp = a.Key.Column.CompareTo(b.Key.Column);
                if (cmp != 0) return cmp;
                cmp = a.Key.Kind.CompareTo(b.Key.Kind);
                if (cmp != 0) return cmp;
                return a.Key.OutcomeId.CompareTo(b.Key.OutcomeId);
            });
            var map = new Dictionary<(int Site, int Outcome), (Coverage.OutcomeKey Key, int Rank)>(pairs.Count);
            var uniqueKeys = new List<Coverage.OutcomeKey>(pairs.Count);
            var rank = 0;
            for (var i = 0; i < pairs.Count; i++)
            {
                if (i == 0 || !pairs[i].Key.Equals(pairs[i - 1].Key))
                {
                    if (i > 0) rank++;
                    uniqueKeys.Add(pairs[i].Key);
                }
                map[(pairs[i].Site, pairs[i].Outcome)] = (pairs[i].Key, rank);
            }
            var index = new TakenSiteIndex(map, uniqueKeys.ToArray());
            Cache.TryAdd(table, index);
            return index;
        }

        public IReadOnlyList<Coverage.OutcomeKey> Resolve(List<(int Site, int Outcome)> raw)
        {
            if (raw.Count == 0 || _map.Count == 0)
                return [];
            if (_smallMaskCache is not null || _maskCache is not null)
            {
                ulong mask = 0;
                for (var i = 0; i < raw.Count; i++)
                {
                    var item = raw[i];
                    var r = LookupRank(item.Site, item.Outcome);
                    if (r >= 0) mask |= 1UL << r;
                }
                return FromMask(mask);
            }
            if (raw.Count == 1)
                return _map.TryGetValue(raw[0], out var single) ? [single.Key] : [];
            var found = new List<(Coverage.OutcomeKey Key, int Rank)>(raw.Count);
            for (var i = 0; i < raw.Count; i++)
            {
                if (!_map.TryGetValue(raw[i], out var entry)) continue;
                var dup = false;
                for (var j = 0; j < found.Count; j++)
                {
                    if (found[j].Rank == entry.Rank && found[j].Key.Equals(entry.Key))
                    {
                        dup = true;
                        break;
                    }
                }
                if (!dup) found.Add(entry);
            }
            if (found.Count == 0) return [];
            if (found.Count == 1) return [found[0].Key];
            for (var i = 1; i < found.Count; i++)
            {
                var cur = found[i];
                var j = i - 1;
                while (j >= 0 && found[j].Rank > cur.Rank)
                {
                    found[j + 1] = found[j];
                    j--;
                }
                found[j + 1] = cur;
            }
            var result = new Coverage.OutcomeKey[found.Count];
            for (var i = 0; i < found.Count; i++)
                result[i] = found[i].Key;
            return result;
        }

        public IReadOnlyList<Coverage.OutcomeKey> ResolveSteps(IReadOnlyList<BranchStep> steps)
        {
            if (steps.Count == 0 || _map.Count == 0)
                return [];
            if (_smallMaskCache is not null || _maskCache is not null)
            {
                ulong mask = 0;
                for (var i = 0; i < steps.Count; i++)
                {
                    var s = steps[i];
                    var r = LookupRank(s.BranchId, s.OutcomeId);
                    if (r >= 0) mask |= 1UL << r;
                }
                return FromMask(mask);
            }
            if (steps.Count == 1)
                return _map.TryGetValue((steps[0].BranchId, steps[0].OutcomeId), out var single) ? [single.Key] : [];
            var found = new List<Coverage.OutcomeKey>(steps.Count);
            for (var i = 0; i < steps.Count; i++)
            {
                if (!_map.TryGetValue((steps[i].BranchId, steps[i].OutcomeId), out var entry)) continue;
                if (!found.Contains(entry.Key))
                    found.Add(entry.Key);
            }
            return found.Count == 0 ? [] : found;
        }
    }

    /// <summary>The failed landing that threw <paramref name="thrown"/>, or null.</summary>
    public SampleLanding? LandingOf(Exception thrown) => _landings.TryGetValue(thrown, out var landing) ? landing : null;

    /// <summary>The outcomes of <paramref name="function"/>'s decision sites the kept rows took in its body, or null
    /// when no kept row entered its body.</summary>
    public IReadOnlyList<Coverage.OutcomeKey>? Taken(BoundFunctionDecl function) =>
        _bodyEntered ? TakenSiteIndex.For(function, Evaluator.BranchTables, Enclosing).Resolve(_taken) : null;

    /// <summary>Fast-path <see cref="Taken(BoundFunctionDecl)"/> using a prebuilt <see cref="TakenSiteIndex"/>.</summary>
    internal IReadOnlyList<Coverage.OutcomeKey>? Taken(TakenSiteIndex index) =>
        _bodyEntered ? index.Resolve(_taken) : null;

    /// <summary>Resolves taken outcomes directly from the current observation's <c>_running</c> list without copying
    /// into <c>_taken</c> or re-running <see cref="BeginRow"/>.</summary>
    internal IReadOnlyList<Coverage.OutcomeKey>? TakeRunning(TakenSiteIndex index) =>
        _runEntered ? index.Resolve(_running) : null;

    private bool InEnclosingBody => _calls.Count == 1 && string.Equals(_calls[0], Enclosing, StringComparison.Ordinal);

    // ── ICoreRunObserver ────────────────────────────────────────────────────────────────────────────────────────

    public void FunctionCheckFailed(CoreProgramFunction function, int clause, Func<object?> rejection)
    {
        if (TransitionClaimFunctions.IsClaimFunction(function.Declared))
        {
            // A synthetic command has no return channel to evaluate the payload after this callback.
            if (function.Declared.Checks[clause].RejectionForm is { HasPayload: true })
                rejection();
            throw new SampleCheckRejectedException(function, clause, rejection);
        }
        // ForallRow judges the returned rejection after its payload runs.
        if (EvaluatesForall)
            return;
        if (InEnclosingBody && string.Equals(function.Target, Enclosing, StringComparison.Ordinal))
            throw new SampleCheckRejectedException(function, clause, rejection);
    }

    public void ValueCheckFailed(CoreValueCheckFailure failure) =>
        _landings[failure.Thrown] = new SampleLanding(failure, InEnclosingBody);

    public void ValueCheckCarried(Exception thrown)
    {
        if (_calls.Count == 0 || (!EvaluatesForall && InEnclosingBody))
            throw new SampleLandingRejectedException(LandingOf(thrown)?.Failure
                ?? throw new InvalidOperationException("a carried landing that failed no observed check"));
    }

    // ── IVerificationRunContext ─────────────────────────────────────────────────────────────────────────────────

    public DateTimeOffset Now => CanonicalCapabilityDefaults.Moment;

    public Guid CauseId => CanonicalCapabilityDefaults.CauseId;

    public Collation Collation => CanonicalCapabilityDefaults.Collation;

    public ulong Seed => CanonicalCapabilityDefaults.Seed;

    public CancellationToken CancellationToken { get; }

    public bool CapturesBindings => false;

    public void Pass()
    {
    }

    public void Fail(string actual, string expected, string? message = null)
    {
    }

    public void Unverified(string reason)
    {
    }

    public void Refused(string reason)
    {
    }

    public void RecordBranch(int branchId, int outcomeId)
    {
        if (InEnclosingBody)
            _running.Add((branchId, outcomeId));
    }

    public void RecordBinding(int bindingId, string name, string renderedValue, string[] tags)
    {
    }

    internal int Executions { get; private set; }
    internal int Reused { get; private set; }

    public int EnterCall(string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities)
    {
        VerificationWork.Active?.Call(function, arguments, capabilityNames.Length, evaluator: true);
        if (_calls.Count == 0 && (ReferenceEquals(function, Enclosing) || string.Equals(function, Enclosing, StringComparison.Ordinal)))
        {
            Executions++;
            _runEntered = true;
        }
        _observedCalls?.Add(function);
        _calls.Add(function);
        return _calls.Count - 1;
    }

    public void ExitCall(int call, int stage, int line, CallExit exit, object? value)
    {
        if (call >= 0 && call < _calls.Count)
            _calls.RemoveRange(call, _calls.Count - call);
    }
}

/// <summary>A failed check of an alias or a record, and whether it failed in the enclosing body itself.</summary>
internal sealed record SampleLanding(CoreValueCheckFailure Failure, bool InEnclosingBody)
{
    /// <summary>The landing failed outside every function body: in a binding, a <c>where</c>, or a row's own
    /// inputs or expected value.</summary>
    public bool OutsideBodies => Failure.Function is null;
}

/// <summary>A check of <see cref="Function"/> failed: the sample is outside its domain.</summary>
internal sealed class SampleCheckRejectedException : Exception
{
    public SampleCheckRejectedException(CoreProgramFunction function, int clause, Func<object?> rejection)
        : base("sample rejected by check precondition")
    {
        Function = function;
        Clause = clause;
        Rejection = rejection;
    }

    public CoreProgramFunction Function { get; }

    public int Clause { get; }

    public BoundCheck Check => Function.Declared.Checks[Clause];

    /// <summary>Evaluates the value the failed clause rejects with.</summary>
    public Func<object?> Rejection { get; }
}

/// <summary>A landing failed where the function that makes it carries the rejection: the sample is outside its
/// domain.</summary>
internal sealed class SampleLandingRejectedException : Exception
{
    public SampleLandingRejectedException(CoreValueCheckFailure failure)
        : base($"sample rejected by a landing at {failure.Type.Name}") => Failure = failure;

    public CoreValueCheckFailure Failure { get; }
}

/// <summary>
/// The one place sampler values and evaluator values meet. The sampler draws, shows and renders its own values
/// (<see cref="BigInteger"/> integers, <see cref="ConjectureSampler.RecordValue"/>,
/// <see cref="ConjectureSampler.VariantValue"/> and lists); the evaluator runs its own (ADR-0049).
/// </summary>
internal static class SampleValues
{
    /// <summary>The evaluator value of <paramref name="value"/> as a value of <paramref name="type"/>, read in
    /// <paramref name="module"/>: an alias's or a record's checks run on the way, and a failed one throws.</summary>
    public static object? ToEvaluator(CoreEvaluator evaluator, object? value, BoundType type, CoreProgramModule module, CoreNode at)
    {
        if (value is OpaqueValue opaque) return evaluator.History.Opaque(type, opaque, module, at);
        var analysis = module.Analysis;
        if (analysis.ResolveBaseType(type) is { AliasHops: > 0 } aliased)
            return evaluator.Land(type, ToEvaluator(evaluator, value, aliased.Base, module, at), module, at);
        switch (value)
        {
            case null:
                return null;
            case ConjectureSampler.RecordValue record:
                return evaluator.Record(type, module, (name, fieldType, fieldModule) =>
                    record.Fields.TryGetValue(name, out var field) && fieldType is not null
                        ? ToEvaluator(evaluator, field, fieldType, fieldModule, at)
                        : throw new InvalidOperationException($"the drawn {record.TypeName} has no value for `{name}`"), at);
            case ConjectureSampler.VariantValue { Payload: null or { Count: 0 } } variant:
                return evaluator.Member(type, variant.Variant, module, at);
            case ConjectureSampler.VariantValue { Payload: { } payload } variant:
                if (TypeCaseOf(type, variant.Variant, module) is { } caseType)
                    return evaluator.TypeCase(ToEvaluator(evaluator, payload[0], caseType, module, at)!, type, variant.Variant, module, at);
                return evaluator.PayloadCase(type, variant.Variant, payload.Count, (index, fieldType, owner) =>
                    ToEvaluator(evaluator, payload[index], fieldType, owner, at), module, at);
            case string or bool:
                return value;
            case IList items when type.Identity is BoundTypeIdentity.BuiltIn { Name: "Set" } && type.TypeArguments.Count == 1:
                return TrulicSet.From(items.Cast<object?>().Select(item => ToEvaluator(evaluator, item, type.TypeArguments[0], module, at)!));
            case IList items when type.Identity is BoundTypeIdentity.BuiltIn { Name: "List" } && type.TypeArguments.Count == 1:
                return TrulicList.Of([.. items.Cast<object?>().Select(item => ToEvaluator(evaluator, item, type.TypeArguments[0], module, at))]);
            case Option<object?> option when type.TypeArguments is [var held]:
                return option.IsSome ? Option.Some(ToEvaluator(evaluator, option.Value, held, module, at)) : value;
            case ConjectureSampler.MapValue map when type.TypeArguments is [var keyType, var entryType]:
                return map.Entries.Aggregate(TrulicMap.Empty<object, object?>(), (built, entry) => built.Set(
                    ToEvaluator(evaluator, entry.Key, keyType, module, at)!, ToEvaluator(evaluator, entry.Value, entryType, module, at)));
            case BigInteger integer:
                if (type.Identity is BoundTypeIdentity.BuiltIn { Name: "Integer" })
                    return (long)integer;
                return evaluator.Land(type, (long)integer, module, at);
            case decimal when type.Identity is BoundTypeIdentity.BuiltIn { Name: "Decimal" }:
            case Rational when type.Identity is BoundTypeIdentity.BuiltIn { Name: "Rational" }:
                return value;
            default:
                return evaluator.Land(type, value, module, at);
        }
    }

    /// <summary>Non-throwing conversion to an evaluator value: returns false without throwing when an alias or record
    /// check fails.</summary>
    public static bool TryToEvaluator(
        CoreEvaluator evaluator, object? value, BoundType type, CoreProgramModule module, CoreNode at, out object? result)
    {
        if (value is OpaqueValue opaque)
        {
            result = evaluator.History.Opaque(type, opaque, module, at);
            return true;
        }
        var analysis = module.Analysis;
        if (analysis.ResolveBaseType(type) is { AliasHops: > 0 } aliased)
        {
            if (!TryToEvaluator(evaluator, value, aliased.Base, module, at, out var inner))
            {
                result = null;
                return false;
            }
            return evaluator.TryLand(type, inner, module, at, out result);
        }
        switch (value)
        {
            case null:
                result = null;
                return true;
            case ConjectureSampler.RecordValue record:
                if (evaluator.TryRecord(type, module, (name, fieldType, fieldModule) =>
                {
                    if (record.Fields.TryGetValue(name, out var field) && fieldType is not null)
                        return TryToEvaluator(evaluator, field, fieldType, fieldModule, at, out var fieldVal)
                            ? (true, fieldVal)
                            : (false, null);
                    throw new InvalidOperationException($"the drawn {record.TypeName} has no value for `{name}`");
                }, at, out var evalRecord))
                {
                    result = evalRecord;
                    return true;
                }
                result = null;
                return false;
            case ConjectureSampler.VariantValue { Payload: null or { Count: 0 } } variant:
                result = evaluator.Member(type, variant.Variant, module, at);
                return true;
            case ConjectureSampler.VariantValue { Payload: { } payload } variant:
                if (TypeCaseOf(type, variant.Variant, module) is { } caseType)
                {
                    var held = TryToEvaluator(evaluator, payload[0], caseType, module, at, out var inner);
                    result = held ? evaluator.TypeCase(inner!, type, variant.Variant, module, at) : null;
                    return held;
                }
                var convertedPayload = new object?[payload.Count];
                var ok = true;
                var payloadVal = evaluator.PayloadCase(type, variant.Variant, payload.Count, (index, fieldType, owner) =>
                {
                    if (!ok) return null;
                    if (!TryToEvaluator(evaluator, payload[index], fieldType, owner, at, out var item))
                    {
                        ok = false;
                        return null;
                    }
                    convertedPayload[index] = item;
                    return item;
                }, module, at);
                if (!ok)
                {
                    result = null;
                    return false;
                }
                result = payloadVal;
                return true;
            case string or bool:
                result = value;
                return true;
            case IList items when type.Identity is BoundTypeIdentity.BuiltIn { Name: "List" or "Set" } collection && type.TypeArguments.Count == 1:
                var itemType = type.TypeArguments[0];
                var list = new object?[items.Count];
                for (var i = 0; i < items.Count; i++)
                {
                    if (!TryToEvaluator(evaluator, items[i], itemType, module, at, out list[i]))
                    {
                        result = null;
                        return false;
                    }
                }
                result = collection.Name == "Set" ? TrulicSet.From(list.Select(item => item!)) : TrulicList.Of(list);
                return true;
            case Option<object?> option when type.TypeArguments is [var optional]:
                result = value;
                if (option.IsNone) return true;
                if (!TryToEvaluator(evaluator, option.Value, optional, module, at, out var some)) return false;
                result = Option.Some(some);
                return true;
            case ConjectureSampler.MapValue map when type.TypeArguments is [var keyType, var entryType]:
                var entries = TrulicMap.Empty<object, object?>();
                result = null;
                foreach (var entry in map.Entries)
                {
                    if (!TryToEvaluator(evaluator, entry.Key, keyType, module, at, out var key)
                        || !TryToEvaluator(evaluator, entry.Value, entryType, module, at, out var mapped)) return false;
                    entries = entries.Set(key!, mapped);
                }
                result = entries;
                return true;
            case BigInteger integer:
                if (integer < long.MinValue || integer > long.MaxValue)
                {
                    result = null;
                    return false;
                }
                if (type.Identity is BoundTypeIdentity.BuiltIn { Name: "Integer" })
                {
                    result = (long)integer;
                    return true;
                }
                return evaluator.TryLand(type, (long)integer, module, at, out result);
            case decimal when type.Identity is BoundTypeIdentity.BuiltIn { Name: "Decimal" }:
            case Rational when type.Identity is BoundTypeIdentity.BuiltIn { Name: "Rational" }:
                result = value;
                return true;
            default:
                return evaluator.TryLand(type, value, module, at, out result);
        }
    }

    // The sampler names a type case by its spelling in the union and holds its value as the only payload.
    internal static BoundType? TypeCaseOf(BoundType union, string name, CoreProgramModule module) =>
        module.Analysis.DeclarationOf(union) is { TypeCaseNames: { Count: > 0 } names } && names.Contains(name)
            ? module.Analysis.CaseTypeOf(union, name, module.Analysis.VariantInjectionScope()) : null;

    /// <summary>The sampler value of the evaluator value <paramref name="value"/>, as the sampler shows and compares
    /// it.</summary>
    public static object? FromEvaluator(object? value, CoreProgram? program = null,
        Func<EvaluatedCase, IEnumerable<object?>>? payload = null) => value switch
    {
        null => null,
        long integer => new BigInteger(integer),
        int integer => new BigInteger(integer),
        EvaluatedAlias alias => FromEvaluator(alias.Value, program, payload),
        // An inline case of the union names itself; every type case is named by the case that holds it, since two
        // type cases can hold equal values (two aliases of one base, or a member of another union).
        EvaluatedTypeUnion { Value: EvaluatedCase @case } union when string.Equals(@case.Owner, union.Declaration, StringComparison.Ordinal) =>
            FromEvaluator(@case, program, payload),
        EvaluatedTypeUnion union => new ConjectureSampler.VariantValue(
            SimpleName(union.Declaration), union.CaseTag, [FromEvaluator(union.Value, program, payload)!]),
        EvaluatedRejectionUnion union => FromEvaluator(union.Kind, program, payload),
        EvaluatedRecord record => new ConjectureSampler.RecordValue(
            record.HostTypeName,
            record.FieldNames.Select((name, i) => (name, Value: FromEvaluator(record.Values[i], program, payload)!))
                .ToDictionary(pair => pair.name, pair => pair.Value, StringComparer.Ordinal),
            program is null ? null : EqualityFieldsOf(record, program)) { Declaration = record.Declaration },
        EvaluatedEnum member => new ConjectureSampler.VariantValue(SimpleName(member.Declaration), member.Member),
        EvaluatedCase @case => new ConjectureSampler.VariantValue(
            SimpleName(@case.Owner), @case.CaseName,
            @case.Values.Length == 0 ? null : [.. (payload?.Invoke(@case) ?? @case.Values).Select(each => FromEvaluator(each, program, payload)!)],
            @case.FieldNames.Count > 1 ? @case.FieldNames : null),
        EvaluatedInlineRejection inline => new ConjectureSampler.VariantValue(SimpleName(inline.Owner), inline.Variant),
        string => value,
        Option<object?> { IsSome: true } option => Option.Some(FromEvaluator(option.Value, program, payload)),
        TrulicMap<object, object?> map => new ConjectureSampler.MapValue(
            [.. map.Select(entry => KeyValuePair.Create(FromEvaluator(entry.Key, program, payload)!, FromEvaluator(entry.Value, program, payload)))]),
        IEnumerable items => items.Cast<object?>().Select(item => FromEvaluator(item, program, payload)!).ToList(),
        _ => value,
    };

    /// <summary>The kind identity of a rejection value, as <see cref="RejectionKind.Identity"/> spells it.</summary>
    public static string? IdentityOf(object? rejection) => rejection switch
    {
        EvaluatedRejectionUnion union => IdentityOf(union.Kind),
        EvaluatedCase @case => @case.Owner + "." + @case.CaseName,
        EvaluatedInlineRejection inline => inline.Owner + "." + inline.Variant,
        _ => null,
    };

    private static IReadOnlyList<string>? EqualityFieldsOf(EvaluatedRecord record, CoreProgram program)
    {
        var dot = record.Declaration.LastIndexOf('.');
        if (dot < 0)
            return null;
        var module = record.Declaration[..dot];
        var name = record.Declaration[(dot + 1)..];
        var declaration = program.Module(module)?.Core.Source.Declaration<BoundRecordDecl>(name);
        return declaration is null ? null : ConjectureSampler.EqualityFieldsOf(declaration);
    }

    private static string SimpleName(string qualified)
    {
        var dot = qualified.LastIndexOf('.');
        return dot < 0 ? qualified : qualified[(dot + 1)..];
    }
}
