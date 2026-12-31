using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Lowering;

namespace Trulic.Verification.Internal;

/// <summary>Runs the rows of a Core-IR evaluator and compares their evidence with the evidence of the emitted C#.
/// <para>Each side numbers its branch sites in its own tables, so a branch step is compared as the site it names (its
/// target, kind and place) and the outcome taken there. Every other field of a result is compared as it is.</para></summary>
internal static class CoreEvaluatorParity
{
    /// <summary>The result of one row the evaluator ran, or the reason it refused the row.</summary>
    internal sealed record EvaluatedRow(CoreRowEntry Row, VerificationResult? Result, string? Refusal);

    /// <summary>Runs each row of <paramref name="evaluator"/> as the verification executor runs an emitted entry.</summary>
    internal static IReadOnlyList<EvaluatedRow> Run(
        CoreEvaluator evaluator, Func<CoreRowEntry, bool>? filter, CancellationToken cancellationToken)
    {
        var rows = new List<EvaluatedRow>();
        foreach (var row in evaluator.Rows)
        {
            if (filter is not null && !filter(row))
                continue;
            var result = VerificationExecutor.Run([row.Entry], recordCalls: true, captureTraceOnFailure: true, cancellationToken)[0];
            rows.Add(row.Refusal is { } refusal ? new EvaluatedRow(row, null, refusal) : new EvaluatedRow(row, result, null));
        }
        return rows;
    }

    /// <summary>The key a result is matched by on both sides: its entry name and its place.</summary>
    internal static string KeyOf(VerificationResult result) =>
        string.Create(CultureInfo.InvariantCulture, $"{result.EntryName}@{result.SourceFile}:{result.Line}:{result.Column}");

    /// <summary>How the evaluator's evidence for a set of modules compares with the emitted C#'s.</summary>
    internal sealed record Comparison(
        int Emitted, int Evaluated, int Compared, IReadOnlyList<string> Mismatches, IReadOnlyDictionary<string, int> Refusals,
        IReadOnlyList<string> Diagnostics)
    {
        public bool Ran => Diagnostics.Count == 0;

        public string Report
        {
            get
            {
                var report = new System.Text.StringBuilder();
                report.AppendLine(FormattableString.Invariant(
                    $"rows: {Emitted} emitted, {Evaluated} evaluated, {Compared} compared, {Refusals.Values.Sum()} refused, {Mismatches.Count} mismatched"));
                foreach (var diagnostic in Diagnostics)
                    report.AppendLine("diagnostic: " + diagnostic);
                foreach (var (reason, count) in Refusals.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal))
                    report.AppendLine(FormattableString.Invariant($"  refused {count}: {reason}"));
                foreach (var mismatch in Mismatches)
                    report.AppendLine(mismatch);
                return report.ToString();
            }
        }
    }

    /// <summary>Runs every row of <paramref name="modules"/> as emitted C# and on the evaluator, and compares each row the
    /// evaluator runs.</summary>
    internal static Comparison Compare(
        IReadOnlyList<Trulic.Compiler.Syntax.ParsedModule> modules, IReadOnlyList<string> paths, Trulic.Compiler.Config.TrulicProjectConfig? config,
        CancellationToken cancellationToken = default)
    {
        var emitted = ExecutionStage.Run(
            modules, paths, config, VerificationPipeline.BuildReferences(), entryFilter: null, cancellationToken);
        if (!emitted.Executed)
            return new Comparison(0, 0, 0, [], new Dictionary<string, int>(), emitted.Diagnostics.Select(d => d.Message).ToList());
        var evaluator = CoreEvaluator.Build(modules, paths, config);
        return Compare(emitted.Results, emitted.BranchTables, evaluator, Run(evaluator, filter: null, cancellationToken));
    }

    /// <summary>Compares the rows the evaluator ran with the results of the emitted C#.</summary>
    internal static Comparison Compare(
        IReadOnlyList<VerificationResult> emittedResults,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> emittedTables,
        CoreEvaluator evaluator,
        IReadOnlyList<EvaluatedRow> evaluated)
    {
        var emittedByKey = new Dictionary<string, VerificationResult>(StringComparer.Ordinal);
        foreach (var result in emittedResults)
            emittedByKey.TryAdd(KeyOf(result), result);
        var mismatches = new List<string>();
        var refusals = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var evaluatedKeys = new HashSet<string>(StringComparer.Ordinal);
        var compared = 0;
        foreach (var row in evaluated)
        {
            var key = KeyOf(row.Row.Entry);
            evaluatedKeys.Add(key);
            if (row.Refusal is { } refusal)
            {
                refusals[refusal] = refusals.TryGetValue(refusal, out var count) ? count + 1 : 1;
                continue;
            }
            if (!emittedByKey.TryGetValue(key, out var expected))
            {
                mismatches.Add($"{key}: the emitted C# has no such entry");
                continue;
            }
            compared++;
            var differences = Differences(expected, emittedTables, row.Result!, evaluator.BranchTables);
            if (differences.Count > 0)
                mismatches.Add($"{key}:{Environment.NewLine}    {string.Join(Environment.NewLine + "    ", differences)}");
        }
        foreach (var key in emittedByKey.Keys.Where(key => !evaluatedKeys.Contains(key)))
            mismatches.Add($"{key}: the evaluator has no such entry");
        return new Comparison(emittedResults.Count, evaluated.Count, compared, mismatches, refusals, []);
    }

    /// <summary>The key an entry is matched by.</summary>
    internal static string KeyOf(Trulic.Runtime.Internal.Verification.VerifyEntry entry) =>
        string.Create(CultureInfo.InvariantCulture, $"{entry.Name}@{entry.SourceFile}:{entry.Line}:{entry.Column}");

    /// <summary>Where the evidence of <paramref name="evaluated"/> differs from <paramref name="emitted"/>, one line per
    /// field; empty when they agree.</summary>
    internal static IReadOnlyList<string> Differences(
        VerificationResult emitted,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> emittedTables,
        VerificationResult evaluated,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> evaluatedTables) =>
        Differences(emitted, SitesOf(emittedTables), evaluated, SitesOf(evaluatedTables));

    internal static IReadOnlyList<string> Differences(
        VerificationResult emitted,
        Dictionary<int, (string Target, EmittedBranchSite Site)> emittedSites,
        VerificationResult evaluated,
        Dictionary<int, (string Target, EmittedBranchSite Site)> evaluatedSites)
    {
        var differences = new List<string>();
        void Field<T>(string name, T left, T right)
        {
            if (!EqualityComparer<T>.Default.Equals(left, right))
                differences.Add($"{name}: emitted {Show(left)}, evaluated {Show(right)}");
        }

        Field("State", emitted.State, evaluated.State);
        Field("Message", emitted.Message, evaluated.Message);
        Field("Actual", emitted.Actual, evaluated.Actual);
        Field("Expected", emitted.Expected, evaluated.Expected);
        Field("TargetFunction", emitted.TargetFunction, evaluated.TargetFunction);
        Field("Reason", emitted.Reason, evaluated.Reason);
        Field("Subject", emitted.Subject, evaluated.Subject);
        Field("ThrownValidation", emitted.ThrownValidation, evaluated.ThrownValidation);
        Field("TraceHashes.Count", emitted.TraceHashes?.Count, evaluated.TraceHashes?.Count);
        Field("BranchPath", Path(emitted.BranchPath, emittedSites), Path(evaluated.BranchPath, evaluatedSites));
        Field("Trace.Branches", Path(emitted.Trace?.Branches, emittedSites), Path(evaluated.Trace?.Branches, evaluatedSites));
        Field("Trace.Bindings", Bindings(emitted.Trace), Bindings(evaluated.Trace));
        Field("Calls", Calls(emitted.Calls), Calls(evaluated.Calls));
        return differences;
    }

    /// <summary>Flat array + fallback map for O(1) branch-site lookup during high-volume dual-engine parity checks.</summary>
    internal sealed class IndexedSites
    {
        private readonly (string Target, EmittedBranchSite Site)?[] _fast;
        private readonly Dictionary<int, (string Target, EmittedBranchSite Site)>? _overflow;

        private IndexedSites((string Target, EmittedBranchSite Site)?[] fast, Dictionary<int, (string Target, EmittedBranchSite Site)>? overflow)
        {
            _fast = fast;
            _overflow = overflow;
        }

        public static IndexedSites Build(IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> tables)
        {
            var maxId = -1;
            foreach (var (_, table) in tables)
                foreach (var site in table)
                    if (site.BranchId >= 0 && site.BranchId < 4096 && site.BranchId > maxId)
                        maxId = site.BranchId;
            var fast = maxId >= 0 ? new (string Target, EmittedBranchSite Site)?[maxId + 1] : [];
            Dictionary<int, (string Target, EmittedBranchSite Site)>? overflow = null;
            foreach (var (target, table) in tables)
            {
                foreach (var site in table)
                {
                    if ((uint)site.BranchId < (uint)fast.Length)
                        fast[site.BranchId] = (target, site);
                    else
                        (overflow ??= new Dictionary<int, (string, EmittedBranchSite)>())[site.BranchId] = (target, site);
                }
            }
            return new IndexedSites(fast, overflow);
        }

        public bool TryGet(int branchId, out (string Target, EmittedBranchSite Site) found)
        {
            if ((uint)branchId < (uint)_fast.Length && _fast[branchId] is { } entry)
            {
                found = entry;
                return true;
            }
            if (_overflow is not null && _overflow.TryGetValue(branchId, out found))
                return true;
            found = default;
            return false;
        }
    }

    internal static Dictionary<int, (string Target, EmittedBranchSite Site)> IndexSites(
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> tables) => SitesOf(tables);

    internal static string? Decisions(IReadOnlyList<BranchStep> steps,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> tables)
    {
        var sites = SitesOf(tables);
        if (steps.Any(step => !sites.ContainsKey(step.BranchId)))
            throw new CoreEvaluationRefusal("missing source decision");
        return Path(steps, sites);
    }

    /// <summary>Zero-allocation structural comparison of two branch paths against pre-indexed site tables,
    /// matching <see cref="Decisions"/> semantics including missing-site refusal.</summary>
    internal static bool SameDecisions(
        IReadOnlyList<BranchStep> leftSteps,
        IndexedSites leftSites,
        IReadOnlyList<BranchStep> rightSteps,
        IndexedSites rightSites)
    {
        if (leftSteps.Count != rightSteps.Count)
        {
            for (var i = 0; i < leftSteps.Count; i++)
                if (!leftSites.TryGet(leftSteps[i].BranchId, out _))
                    throw new CoreEvaluationRefusal("missing source decision");
            for (var i = 0; i < rightSteps.Count; i++)
                if (!rightSites.TryGet(rightSteps[i].BranchId, out _))
                    throw new CoreEvaluationRefusal("missing source decision");
            return false;
        }
        var same = true;
        for (var i = 0; i < leftSteps.Count; i++)
        {
            var ls = leftSteps[i];
            var rs = rightSteps[i];
            if (!leftSites.TryGet(ls.BranchId, out var lf) || !rightSites.TryGet(rs.BranchId, out var rf))
                throw new CoreEvaluationRefusal("missing source decision");
            if (!same) continue;
            if (ls.OutcomeId != rs.OutcomeId
                || !string.Equals(lf.Target, rf.Target, StringComparison.Ordinal)
                || lf.Site.Kind != rf.Site.Kind
                || lf.Site.Location.Line != rf.Site.Location.Line
                || lf.Site.Location.Column != rf.Site.Location.Column)
            {
                same = false;
                continue;
            }
            Trulic.Compiler.Syntax.SourceLocation? lo = null;
            var leftOutcomes = lf.Site.Outcomes;
            for (var j = 0; j < leftOutcomes.Count; j++)
                if (leftOutcomes[j].OutcomeId == ls.OutcomeId) { lo = leftOutcomes[j].Location; break; }
            Trulic.Compiler.Syntax.SourceLocation? ro = null;
            var rightOutcomes = rf.Site.Outcomes;
            for (var j = 0; j < rightOutcomes.Count; j++)
                if (rightOutcomes[j].OutcomeId == rs.OutcomeId) { ro = rightOutcomes[j].Location; break; }
            if ((lo is null) != (ro is null)
                || (lo is not null && (lo.Line != ro!.Line || lo.Column != ro.Column)))
            {
                same = false;
            }
        }
        return same;
    }

    private static string Show<T>(T value) => value is null ? "null" : value.ToString() ?? "null";

    private static Dictionary<int, (string Target, EmittedBranchSite Site)> SitesOf(
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> tables)
    {
        var sites = new Dictionary<int, (string, EmittedBranchSite)>();
        foreach (var (target, table) in tables)
            foreach (var site in table)
                sites[site.BranchId] = (target, site);
        return sites;
    }

    /// <summary>A branch path as the sites it steps through: each one's target, kind, place, and the place of the
    /// outcome taken.</summary>
    private static string? Path(IReadOnlyList<BranchStep>? steps, Dictionary<int, (string Target, EmittedBranchSite Site)> sites)
    {
        if (steps is null)
            return null;
        return string.Join(" > ", steps.Select(step =>
        {
            if (!sites.TryGetValue(step.BranchId, out var found))
                return string.Create(CultureInfo.InvariantCulture, $"?{step.BranchId}/{step.OutcomeId}");
            var outcome = found.Site.Outcomes.FirstOrDefault(each => each.OutcomeId == step.OutcomeId);
            return FormattableString.Invariant($"{found.Target}:{found.Site.Kind}@{found.Site.Location.Line}:{found.Site.Location.Column}/{step.OutcomeId}")
                + (outcome is null ? "" : FormattableString.Invariant($"@{outcome.Location.Line}:{outcome.Location.Column}"));
        }));
    }

    private static string? Bindings(ExecutionTrace? trace) =>
        trace is null
            ? null
            : string.Join("; ", trace.Bindings.Select(binding =>
                string.Create(CultureInfo.InvariantCulture, $"{binding.BindingId}:{binding.Name}={binding.RenderedValue} {string.Join(" ", binding.Tags)}")));

    private static string? Calls(IReadOnlyList<CallRecord>? calls) =>
        calls is null
            ? null
            : string.Join(" | ", calls.Select(call => FormattableString.Invariant($"{call.Function}({string.Join(", ", call.Arguments)})[{string.Join(", ", call.Capabilities.Select(c => c.Name + "=" + c.Value))}]")
                + FormattableString.Invariant($" checks={call.ChecksReached} body={call.BodyEntered} line={call.LastLine} exit={call.Exit} result={call.Result}")
                + FormattableString.Invariant($" path={call.PathFrom}..{call.PathTo} parent={call.Parent} clause={call.CheckClause} rejection={WithoutAssemblies(call.RejectionType)}")));

    /// <summary>A type's full name without the assemblies its type arguments load from: an emitted generic rejection
    /// names the in-process assembly of its run, which no other run shares.</summary>
    internal static string? WithoutAssemblies(string? fullName) =>
        fullName is null ? null : AssemblyQualifier.Replace(fullName, string.Empty);

    private static readonly System.Text.RegularExpressions.Regex AssemblyQualifier = new(
        @", [^\[\],]+, Version=[^\[\],]+, Culture=[^\[\],]+, PublicKeyToken=[^\[\],]+",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}
