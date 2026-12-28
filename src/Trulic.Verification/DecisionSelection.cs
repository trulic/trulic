using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime.Internal.Verification;
using static Trulic.Verification.DecisionFingerprintBuilder;

namespace Trulic.Verification;

internal sealed class DecisionSelection
{
    private readonly HashSet<(string Target, int Line, int Column)> _sites = [];
    private readonly Dictionary<string, string> _keys = [];
    private readonly List<VerificationResult> _reused = [];
    private readonly string? _directory;
    private readonly IReadOnlyDictionary<string, ulong>? _hashes;
    internal int Reused => _reused.Count;

    internal DecisionSelection(AnalysisResult analysis, string? root)
    {
        foreach (var target in analysis.Decisions.Entries.Where(d => d.Settled).SelectMany(d => d.Targets)
            .Where(t => IsSpecification(t.Owner)))
        {
            var rows = target.Owner.Kind == SyntaxKind.VerifyBlock
                ? target.Owner.ChildNodes(SyntaxKind.VerifyRow) : History(target.Owner);
            foreach (var row in rows)
            {
                var claim = row.FirstAncestor(SyntaxKind.VerifyForallBlock) ?? row;
                var at = SyntaxView.Of(claim)?.Location ?? claim.Location;
                _sites.Add((target.Module + "." + target.Declaration, at.Line, at.Column));
            }
        }
        // External code can change without an edit to Trulic source.
        if (root is null || _sites.Count == 0 ||
            analysis.Hir.SelectMany(m => m.Declarations).OfType<BoundFunctionDecl>().Any(f => f.Kind == FunctionKind.Extern)) return;
        _directory = Path.Combine(root, ".trulic", "decision-evidence");
        _hashes = LogicHasher.ComputeBoundSpecifiedHashes(analysis.Hir);
    }

    internal bool Includes(string target, int line, int column) =>
        _sites.Contains((CheckOwners.DeclarationTarget(target), line, column));

    internal bool Execute(VerifyEntry entry, bool focused)
    {
        if (!Includes(entry.TargetFunction, entry.Line, entry.Column)) return !focused;
        if (_directory is null || !_hashes!.TryGetValue(CheckOwners.DeclarationTarget(entry.TargetFunction), out var hash))
            return true;
        var key = Digest(new { Version = typeof(DecisionSelection).Module.ModuleVersionId, entry.TargetFunction,
            entry.Name, entry.LogicHash, Hash = hash });
        _keys[VerifyRun.ClaimKey(entry.TargetFunction, entry.Name)] = key;
        if (!focused) return true;
        try
        {
            var path = Path.Combine(_directory, key + ".json");
            if (File.Exists(path) && JsonSerializer.Deserialize<RowEvidence>(File.ReadAllBytes(path)) is
                { Inputs.Length: 64, Observations.Length: 64, Strength: "example" } cached)
            {
                _reused.Add(new(entry.Name, entry.SourceFile, entry.Line, entry.Column, VerificationState.Verified,
                    TargetFunction: entry.TargetFunction) { ReviewObservation = (cached.Inputs, cached.Observations) });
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
                    var evidence = new RowEvidence(observation.Inputs, observation.Outputs, "example");
                    File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(evidence));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return _reused.Count == 0 ? results : [.. results, .. _reused];
    }
}
