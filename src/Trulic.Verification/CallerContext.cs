using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Verification.Coverage;

namespace Trulic.Verification;

public sealed class CallerContext
{
    private const int CurrentFormat = 2;
    private static readonly Caller Protected = new(null, "a protected example");
    public sealed record Caller(string? Target, string Label);
    public sealed record Entry(string Target, ulong Hash, OutcomeKey Outcome, Caller[] Callers);
    public sealed record Snapshot(int Format, string Version, Entry[] Entries);

    private readonly Dictionary<(string, OutcomeKey), Entry> _entries = new();
    private readonly Dictionary<string, HashSet<OutcomeKey>> _keysByTarget = new(StringComparer.Ordinal);

    public static CallerContext ForRoot(string root)
    {
        var context = new CallerContext();
        try
        {
            var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(PathFor(root)));
            if (snapshot is { Format: CurrentFormat, Entries: not null } && snapshot.Version == TrulicVersion.ProofCacheKey
                && snapshot.Entries.All(e => e is not null && e.Target is not null
                    && e.Callers is { Length: > 0 } && e.Callers.All(c => c is not null && !string.IsNullOrWhiteSpace(c.Label))))
                foreach (var entry in snapshot.Entries)
                    context.SetEntryLocked(entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return context;
    }

    public void Update(IReadOnlyList<ParsedModule> modules, IReadOnlyList<FunctionCoverage> coverage,
        bool completePopulation = true) =>
        Update(modules, coverage, completePopulation, preboundModules: null);

    internal void Update(IReadOnlyList<ParsedModule> modules, IReadOnlyList<FunctionCoverage> coverage,
        bool completePopulation, IReadOnlyList<BoundModule>? preboundModules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(coverage);
        var hashes = IncrementalDriver.DeadOutcomeHashes(modules);
        var hosts = TransitionOwners.Targets(modules)
            .GroupBy(o => o.Target, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Host, StringComparer.Ordinal);
        Update(modules, coverage, completePopulation, hashes, hosts, workspaceModuleNames: null, preboundModules);
    }

    internal void Update(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<FunctionCoverage> coverage,
        bool completePopulation,
        IReadOnlyDictionary<string, ulong> hashes,
        IReadOnlyDictionary<string, string> hosts,
        IReadOnlySet<string>? workspaceModuleNames,
        IReadOnlyList<BoundModule>? preboundModules = null)
    {
        var hidden = modules.Any(m => m.Declarations.OfType<FunctionDeclarationSyntax>().Any(f => f.Tags.Count > 0))
            ? DocRedaction.ProtectedImplementations(
                HirBinder.ReuseOrBind(modules, preboundModules))
            : null;
        Caller Disclose(Caller caller) => caller.Target is { } target && hidden?.Contains(target) == true ? Protected : caller;
        static Caller[] Sorted(IEnumerable<Caller> callers) =>
            callers.Distinct().OrderBy(c => c.Label, StringComparer.Ordinal).ToArray();

        lock (_entries)
        {
            // A caller can acquire a confidential tag after its row stops covering this outcome.
            if (hidden is { Count: > 0 })
                foreach (var entry in _entries.Values.Where(e => e.Callers.Any(c => Disclose(c) != c)).ToList())
                    SetEntryLocked(entry with { Callers = Sorted(entry.Callers.Select(Disclose)) });
            ulong? Hash(string target) => hashes.TryGetValue(hosts.GetValueOrDefault(target, target), out var hash) ? hash : null;
            var measured = coverage.Select(f => f.Target).ToHashSet(StringComparer.Ordinal);
            if (_entries.Count > 0)
            {
                if (!completePopulation)
                {
                    foreach (var target in measured)
                    {
                        if (!_keysByTarget.TryGetValue(target, out var outcomeKeys)) continue;
                        var currentHash = Hash(target);
                        List<OutcomeKey>? stale = null;
                        foreach (var outcomeKey in outcomeKeys)
                        {
                            if (_entries.TryGetValue((target, outcomeKey), out var entry) && currentHash != entry.Hash)
                                (stale ??= []).Add(outcomeKey);
                        }
                        if (stale is not null)
                            foreach (var outcomeKey in stale)
                                RemoveEntryLocked((target, outcomeKey));
                    }
                }
                else
                {
                    HashSet<string>? componentModuleNames = workspaceModuleNames is not null
                        ? modules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal)
                        : null;
                    List<(string, OutcomeKey)>? stale = null;
                    foreach (var (key, entry) in _entries)
                    {
                        if (measured.Contains(entry.Target))
                        {
                            if (Hash(entry.Target) != entry.Hash)
                                (stale ??= []).Add(key);
                        }
                        else if (workspaceModuleNames is null)
                        {
                            if (Hash(entry.Target) != entry.Hash)
                                (stale ??= []).Add(key);
                        }
                        else
                        {
                            var ownerModule = LongestMatchingModule(entry.Target, workspaceModuleNames);
                            if (ownerModule is null
                                || (componentModuleNames!.Contains(ownerModule) && Hash(entry.Target) != entry.Hash))
                                (stale ??= []).Add(key);
                        }
                    }
                    if (stale is not null)
                        foreach (var key in stale)
                            RemoveEntryLocked(key);
                }
            }
            foreach (var function in coverage)
            {
                if (Hash(function.Target) is not { } hash) continue;
                var keys = function.Outcomes.Select(o => o.Key).ToHashSet();
                if (_keysByTarget.TryGetValue(function.Target, out var existingKeys))
                {
                    List<OutcomeKey>? removed = null;
                    foreach (var outcomeKey in existingKeys)
                        if (!keys.Contains(outcomeKey))
                            (removed ??= []).Add(outcomeKey);
                    if (removed is not null)
                        foreach (var outcomeKey in removed)
                            RemoveEntryLocked((function.Target, outcomeKey));
                }
                foreach (var outcome in function.Outcomes)
                {
                    var key = (function.Target, outcome.Key);
                    var callers = Sorted(outcome.ThroughCallers.Where(r => r.State == VerificationState.Verified)
                        .Select(r => Disclose(new Caller(r.TargetFunction, CallerRows.Identity(modules, r)))));
                    if (callers.Length > 0) SetEntryLocked(new Entry(function.Target, hash, outcome.Key, callers));
                    else if (outcome.MeetsObligation || outcome.Evidence == CoverageEvidence.Dead) RemoveEntryLocked(key);
                }
            }
        }
    }

    private void SetEntryLocked(Entry entry)
    {
        _entries[(entry.Target, entry.Outcome)] = entry;
        if (!_keysByTarget.TryGetValue(entry.Target, out var keys))
            _keysByTarget[entry.Target] = keys = new HashSet<OutcomeKey>();
        keys.Add(entry.Outcome);
    }

    private void RemoveEntryLocked((string Target, OutcomeKey Outcome) key)
    {
        if (!_entries.Remove(key)) return;
        if (_keysByTarget.TryGetValue(key.Target, out var keys))
        {
            keys.Remove(key.Outcome);
            if (keys.Count == 0)
                _keysByTarget.Remove(key.Target);
        }
    }

    private static string? LongestMatchingModule(string target, IReadOnlySet<string> moduleNames)
    {
        var decl = CheckOwners.DeclarationTarget(target);
        var dot = decl.LastIndexOf('.');
        while (dot > 0)
        {
            var prefix = decl[..dot];
            if (moduleNames.Contains(prefix))
                return prefix;
            dot = decl.LastIndexOf('.', dot - 1);
        }
        return null;
    }

    public string Sentence(string target, OutcomeKey outcome)
    {
        lock (_entries) return _entries.TryGetValue((target, outcome), out var entry)
            ? ". Previously reached through " + string.Join("; ", entry.Callers.Select(c => c.Label))
            : "";
    }

    public void Save(string root)
    {
        lock (_entries)
        {
            try
            {
                var path = PathFor(root);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var entries = _entries.Values.OrderBy(e => e.Target, StringComparer.Ordinal)
                    .ThenBy(e => e.Outcome.Line).ThenBy(e => e.Outcome.Column)
                    .ThenBy(e => e.Outcome.Kind).ThenBy(e => e.Outcome.OutcomeId).ToArray();
                File.WriteAllText(path, JsonSerializer.Serialize(new Snapshot(CurrentFormat, TrulicVersion.ProofCacheKey, entries)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
    }

    private static string PathFor(string root) => Path.Combine(root, ".trulic", "caller-context.json");
}
