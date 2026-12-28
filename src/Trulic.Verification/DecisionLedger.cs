using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.DecisionPolicy;
using static Trulic.Verification.DecisionFingerprintBuilder;

namespace Trulic.Verification;

internal sealed record Acknowledgement(string[] Entries, string Reviewer, DateOnly Date, string Reason);
internal sealed record PendingReview(string Path, ReviewedTarget Previous, string Change, string Selector);

internal sealed class DecisionLedger
{
    internal Dictionary<string, ReviewFile> Files { get; } = new(ProjectFolders.Comparer);
    private readonly HashSet<ReviewedTarget> _ambiguous = new(ReferenceEqualityComparer.Instance);
    internal List<PendingReview> Pending { get; } = [];
    private readonly HashSet<ReviewedTarget> _matched = new(ReferenceEqualityComparer.Instance);

    internal void Record(List<DecisionComparison> current)
    {
        foreach (var item in current)
        {
            if (item.Previous is not null) _matched.Add(item.Previous);
            else if (item.Ambiguous) _ambiguous.UnionWith(item.AmbiguousMatches);
        }
    }

    internal bool Load(IEnumerable<string> paths, Action<ModuleDiagnostic> report,
        Dictionary<string, IGrouping<string, BusinessDecision>>? groups = null)
    {
        var complete = true;
        foreach (var path in paths.Distinct(ProjectFolders.Comparer).Order(StringComparer.Ordinal))
        {
            try { Files.Add(path, ReviewFile.Read(path)); }
            catch (InvalidDataException ex)
            {
                complete = false;
                report(InvalidReview(ex.Message, groups?.GetValueOrDefault(path)));
            }
        }
        return complete;
    }

    internal static ModuleDiagnostic InvalidReview(string message, IGrouping<string, BusinessDecision>? group) =>
        new(group?.Key, new Diagnostic(DiagnosticCodes.InvalidDecisionReview, message,
            DiagnosticSeverity.Error, group?.First().Marker.Location ?? new SourceLocation(1, 1))
        { RestrictedDecision = group is null || group.Any(d => d.Restricted) });

    internal void FindPending(DecisionIndex index, Action<ModuleDiagnostic> report)
    {
        foreach (var (path, file) in Files)
        {
            for (var i = 0; i < file.Reviews.Length; i++)
            {
                var prior = file.Reviews[i];
                if (_matched.Contains(prior)) continue;
                var old = prior.Fingerprint;
                var entry = index.Entries.FirstOrDefault(e => Digest(e.Module) == old.Definition && Digest(e.Marker.Name) == old.Decision);
                var change = _ambiguous.Contains(prior) ? "Ambiguous match"
                    : DecisionPolicyFunctions.PendingChange(entry is not null, entry?.Settled == true);
                // The old record may have been protected. Do not recover its name or location for display.
                var id = Digest(new { prior.Fingerprint, change, File = Path.GetFileName(path), Index = i });
                Pending.Add(new(path, prior, change, id[..16]));
                report(new(null, new Diagnostic(DiagnosticCodes.DecisionNeedsReview,
                    change == "Ambiguous match" ? "A prior review has several possible targets. Resolve the match or acknowledge it."
                        : $"{change} of a reviewed target needs acknowledgement.", DiagnosticSeverity.Warning,
                    new SourceLocation(1, 1)) { RestrictedDecision = true }));
            }
        }
    }

    internal static void Save(string path, ReviewFile expected, ReviewFile updated)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(updated, ReviewFile.Options));
            if (Digest(ReviewFile.Read(path)) != Digest(expected))
                throw new InvalidDataException("The reviews changed. Preview the selection again.");
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
