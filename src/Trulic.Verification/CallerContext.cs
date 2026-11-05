using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Verification.Coverage;

namespace Trulic.Verification;

/// <summary>Advisory former caller identities; never verification evidence.</summary>
public sealed class CallerContext
{
    public sealed record Entry(string Target, ulong Hash, OutcomeKey Outcome, string[] Callers);
    public sealed record Snapshot(int Format, string Version, Entry[] Entries);

    private readonly Dictionary<(string, OutcomeKey), Entry> _entries = new();

    /// <summary>Read the separate, disposable caller snapshot.</summary>
    public static CallerContext ForRoot(string root)
    {
        var context = new CallerContext();
        try
        {
            var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(PathFor(root)));
            if (snapshot is { Format: 1, Entries: not null } && snapshot.Version == TrulicVersion.ProofCacheKey
                && snapshot.Entries.All(e => e is not null && e.Target is not null
                    && e.Callers is { Length: > 0 } && e.Callers.All(c => !string.IsNullOrWhiteSpace(c))))
                foreach (var entry in snapshot.Entries)
                    context._entries[(entry.Target, entry.Outcome)] = entry;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return context;
    }

    /// <summary>Reconcile current coverage. A partial population changes only measured owners;
    /// only a complete population establishes missing owners or unmeasured owner hashes.</summary>
    public void Update(IReadOnlyList<ModuleDecl> modules, IReadOnlyList<FunctionCoverage> coverage,
        bool completePopulation = true)
    {
        lock (_entries)
        {
            var hashes = IncrementalDriver.DeadOutcomeHashes(modules);
            var hosts = TransitionDecoration.Expand(modules).SelectMany(TransitionOwners.Of)
                .GroupBy(o => o.Target, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Host, StringComparer.Ordinal);
            ulong? Hash(string target) => hashes.TryGetValue(hosts.GetValueOrDefault(target, target), out var hash) ? hash : null;
            var measured = coverage.Select(f => f.Target).ToHashSet(StringComparer.Ordinal);
            foreach (var (key, entry) in _entries.ToArray())
                if ((completePopulation || measured.Contains(entry.Target)) && Hash(entry.Target) != entry.Hash)
                    _entries.Remove(key);
            foreach (var function in coverage)
            {
                if (Hash(function.Target) is not { } hash) continue;
                var keys = function.Outcomes.Select(o => o.Key).ToHashSet();
                foreach (var key in _entries.Keys.Where(k => k.Item1 == function.Target && !keys.Contains(k.Item2)).ToArray())
                    _entries.Remove(key);
                foreach (var outcome in function.Outcomes)
                {
                    var key = (function.Target, outcome.Key);
                    var callers = outcome.ThroughCallers.Where(r => r.State == VerificationState.Verified)
                        .Select(r => CallerRows.Identity(modules, r)).Distinct(StringComparer.Ordinal)
                        .OrderBy(s => s, StringComparer.Ordinal).ToArray();
                    if (callers.Length > 0) _entries[key] = new Entry(function.Target, hash, outcome.Key, callers);
                    else if (outcome.MeetsObligation || outcome.Evidence == CoverageEvidence.Dead) _entries.Remove(key);
                }
            }
        }
    }

    /// <summary>Former labels for a currently unmet outcome, in stable order.</summary>
    public string Sentence(string target, OutcomeKey outcome)
    {
        lock (_entries) return _entries.TryGetValue((target, outcome), out var entry)
            ? ". Previously reached through " + string.Join("; ", entry.Callers)
            : "";
    }

    /// <summary>Replace the bounded snapshot after a completed run.</summary>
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
                File.WriteAllText(path, JsonSerializer.Serialize(new Snapshot(1, TrulicVersion.ProofCacheKey, entries)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
    }

    private static string PathFor(string root) => Path.Combine(root, ".trulic", "caller-context.json");
}
