using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime.Internal.Verification;
using static Trulic.Verification.DecisionFingerprintBuilder;

namespace Trulic.Verification;

internal sealed class DecisionSelection
{
    // One row can belong to a public decision and to a restricted one.
    private readonly Dictionary<(string Target, int Line, int Column), (string Module, bool Restricted, bool Public)> _sites = [];
    private readonly Dictionary<string, string> _keys = [];
    private readonly List<VerificationResult> _reused = [];
    private readonly string? _directory;
    private readonly Dictionary<(string Target, int Line, int Column), ulong> _hashes = [];
    internal int Reused { get; private set; }
    internal DecisionExamples Examples { get; }

    private readonly string? _namespaces;

    private sealed record Saved(string Inputs, string Observations, CallExit? Exit, string? Shown);

    internal DecisionSelection(AnalysisResult analysis, IReadOnlyList<ParsedModule> modules, string? root, TrulicProjectConfig? config)
    {
        Examples = new(analysis);
        foreach (var decision in analysis.Decisions.Entries.Where(d => d.Settled))
        foreach (var target in decision.Targets.Where(t => IsSpecification(t.Owner)))
        {
            foreach (var row in DecisionExamples.Rows(target.Owner))
            {
                var claim = row.FirstAncestor(SyntaxKind.VerifyForallBlock) ?? row;
                var at = SyntaxView.Of(claim)?.Location ?? claim.Location;
                var site = (target.Module + "." + target.Declaration, at.Line, at.Column);
                var known = _sites.TryGetValue(site, out var other);
                _sites[site] = (target.Module, decision.Restricted || known && other.Restricted, !decision.Restricted || known && other.Public);
            }
        }
        if (root is null || _sites.Count == 0) return;
        _directory = Path.Combine(root, ".trulic", "decision-evidence");
        _namespaces = Digest(new { Prefix = config?.NamespacePrefix,
            References = config?.ReferencePrefixes?.OrderBy(p => p.Key, StringComparer.Ordinal) });
        var hashes = LogicHasher.ComputeBoundTargetHashes(analysis.Hir);
        var hostCalls = ExternalCallers(analysis);
        var flowHash = new Lazy<ulong>(() => FocusedCheck.ComputeFlowHandlersHash(analysis.Hir, modules, hashes));
        var externalHandler = hostCalls.Count != 0 && analysis.Hir.Any(m => m.DeclarationsOf<BoundEntityDecl>()
            .Any(entity => entity.Transitions is { Handles.Length: > 0 } && hostCalls.Contains(m.Name + "." + entity.Name)));
        foreach (var module in analysis.Hir)
        foreach (var decl in module.Declarations.Where(d => !d.Synthesized))
        {
            var owner = module.Name + "." + decl.Name;
            if (hostCalls.Contains(owner) || !hashes.TryGetValue(owner, out var hash)) continue;
            foreach (var block in HirWalk.DescendantsAndSelf(decl).OfType<BoundVerify>())
            {
                var history = hash;
                var external = false;
                var inFlow = false;
                foreach (var row in block.Rows)
                {
                    var site = (owner, row.Location.Line, row.Location.Column);
                    if (!_sites.ContainsKey(site)) continue;
                    if (!row.ContinuesHistory)
                    {
                        inFlow = row.GivenCount is not null;
                        external = inFlow && externalHandler;
                    }
                    history = LogicHasher.RowHashWithDependencies(row.ContinuesHistory ? history : hash, row, owner, hashes,
                        out _, out var dependencies, out var examples);
                    if (inFlow) history = LogicHasher.Combine(history, flowHash.Value);
                    external |= hostCalls.Overlaps(dependencies) || hostCalls.Count != 0 && examples.Count != 0;
                    if (!external) _hashes[site] = history;
                }
            }
        }
    }

    private static HashSet<string> ExternalCallers(AnalysisResult analysis)
    {
        var external = analysis.Hir.SelectMany(m => m.Declarations.OfType<BoundFunctionDecl>()
            .Where(f => f.Kind == FunctionKind.Extern).Select(f => m.Name + "." + f.Name)).ToHashSet(StringComparer.Ordinal);
        if (external.Count == 0) return external;
        var edges = LogicHasher.BuildReferenceGraph(analysis.Hir).Refs;
        var callers = edges.SelectMany(pair => pair.Value.Select(name => (name, pair.Key))).ToLookup(e => e.name, e => e.Key);
        var pending = new Stack<string>(external);
        while (pending.TryPop(out var name))
            foreach (var caller in callers[name])
                if (external.Add(caller)) pending.Push(caller);
        return external;
    }

    internal bool Includes(string target, int line, int column) =>
        _sites.ContainsKey((CheckOwners.DeclarationTarget(target), line, column));

    internal bool Execute(VerifyEntry entry, bool focused)
    {
        if (!Includes(entry.TargetFunction, entry.Line, entry.Column)) return !focused;
        var site = (CheckOwners.DeclarationTarget(entry.TargetFunction), entry.Line, entry.Column);
        if (_directory is null || !_hashes.TryGetValue(site, out var hash))
            return true;
        var key = Digest(new { Version = typeof(DecisionSelection).Module.ModuleVersionId, entry.TargetFunction,
            entry.Name, entry.LogicHash, Hash = hash, Namespaces = _namespaces, _sites[site].Public });
        _keys[VerifyRun.ClaimKey(entry.TargetFunction, entry.Name)] = key;
        if (!focused) return true;
        try
        {
            var path = Path.Combine(_directory, key + ".json");
            if (File.Exists(path) && JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(path)) is
                { Inputs.Length: 64, Observations.Length: 64 } cached)
            {
                if (!_sites[site].Restricted) Reused++;
                _reused.Add(new(entry.Name, entry.SourceFile, entry.Line, entry.Column, VerificationState.Verified,
                    TargetFunction: entry.TargetFunction)
                { ReviewObservation = new(cached.Inputs, cached.Observations) { Reused = (cached.Exit, cached.Shown) } });
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return true;
    }

    internal IReadOnlyList<VerificationResult> Combine(IReadOnlyList<VerificationResult> results)
    {
        if (_directory is not null)
        {
            foreach (var row in results)
            {
                if (row.ReviewObservation is not { } observation ||
                    !_keys.TryGetValue(VerifyRun.ClaimKey(row.TargetFunction, row.EntryName), out var key)) continue;
                try
                {
                    Directory.CreateDirectory(_directory);
                    var path = Path.Combine(_directory, key + ".json");
                    var (module, _, shows) = _sites[(CheckOwners.DeclarationTarget(row.TargetFunction), row.Line, row.Column)];
                    var (exit, shown) = shows ? Examples.Outcome(module, row) : default;
                    File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(new Saved(observation.Inputs, observation.Outputs, exit, shown)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return _reused.Count == 0 ? results : [.. results, .. _reused];
    }
}
