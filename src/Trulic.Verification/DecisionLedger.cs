using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification.DecisionPolicy;
using static Trulic.Verification.DecisionFingerprintBuilder;

namespace Trulic.Verification;

internal sealed record Acknowledgement(string[] Entries, string Reviewer, DateOnly Date, string Reason);
internal sealed record PendingReview(string Path, ReviewedTarget Previous, string Change, string Selector)
{
    /// <summary>The public decision of a lost approval.</summary>
    internal BusinessDecision? Decision { get; init; }
    internal DocLostApproval? Approval { get; init; }
}

internal sealed class DecisionLedger
{
    internal HashSet<ReviewSubject> LiveSubjects { get; } = [];

    /// <summary>The new names of functions whose examples a review still knows by the old name.</summary>
    internal HashSet<ReviewSubject> Renamed { get; } = [];
    internal DecisionFingerprintBuilder? Fingerprints { get; set; }
    internal DecisionExamples? Examples { get; set; }

    /// <summary>The review of a target as the file keeps it.</summary>
    internal ReviewedTarget Reviewed(DecisionComparison item, string reviewer, DateOnly date, string? comment = null)
    {
        var text = item.Target.Example?.Text;
        var fingerprint = item.Current with { Peers = Fingerprints?.Peers(item.Target), Protection = text is null ? null : Examples?.Protection };
        return new(fingerprint, reviewer, date, comment) { Example = text };
    }

    internal Dictionary<string, ReviewFile> Files { get; } = new(ProjectFolders.Comparer);
    private readonly HashSet<ReviewedTarget> _ambiguous = new(ReferenceEqualityComparer.Instance);
    internal List<PendingReview> Pending { get; } = [];
    private readonly HashSet<ReviewedTarget> _matched = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(string Definition, string Decision), BusinessDecision> _renamed = [];

    internal void Record(List<DecisionComparison> current)
    {
        foreach (var item in current)
        {
            if (item.Previous is { Fingerprint: var old })
            {
                _matched.Add(item.Previous);
                // A target that stays shows the new name of the decision to one that is gone.
                if (old.Decision != item.Current.Decision) _renamed.TryAdd((old.Definition, old.Decision), item.Decision);
                if (item.Evidence is not null && old.Declaration != item.Current.Declaration)
                    Renamed.Add(new(item.Current.Module, item.Current.Declaration));
            }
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

    internal void FindPending(DecisionIndex index, Action<ModuleDiagnostic> report, DecisionExamples? examples = null)
    {
        foreach (var entry in index.Entries) entry.LostApprovals.Clear();
        foreach (var (path, file) in Files)
        {
            for (var i = 0; i < file.Reviews.Length; i++)
            {
                var prior = file.Reviews[i];
                if (_matched.Contains(prior)) continue;
                var old = prior.Fingerprint;
                var entry = index.Entries.FirstOrDefault(e => Digest(e.Module) == old.Definition && Digest(e.Marker.Name) == old.Decision)
                    ?? _renamed.GetValueOrDefault((old.Definition, old.Decision));
                var ambiguous = _ambiguous.Contains(prior);
                var change = ambiguous ? "Ambiguous match" : DecisionPolicyFunctions.PendingChange(entry is not null, entry?.Settled == true);
                var id = Digest(new { prior.Fingerprint, change, File = Path.GetFileName(path), Index = i });
                var pending = new PendingReview(path, prior, change, id[..16]);
                var example = old.Evidence is not null;
                var code = example ? DiagnosticCodes.DecisionApprovalLost : DiagnosticCodes.DecisionNeedsReview;
                if (example && entry?.Review is { } review && !review.Reasons.Contains(DecisionReviews.LostApproval))
                    entry.Review = new(DocReviewStatus.NeedsReview, [.. review.Reasons, DecisionReviews.LostApproval]);
                if (example && entry is { Restricted: false })
                {
                    var reason = ambiguous ? "The match with the current examples is ambiguous." : entry.Settled ? "No current example matches it."
                        : "The question is open again.";
                    var text = examples?.Stored(prior, entry);
                    pending = pending with { Decision = entry, Approval = new(reason) { Text = text } };
                    entry.LostApprovals.Add(pending.Approval);
                    report(new(entry.Module, new Diagnostic(code, $"Decision #{entry.Module}.{entry.Marker.Name}. Approval lost. {reason}" +
                        (text is null ? "" : " " + DecisionReviews.Approved(text)), DiagnosticSeverity.Warning, entry.Marker.Location)));
                }
                // The old record may have been protected. Do not recover its name or location for display.
                else report(new(null, new Diagnostic(code,
                    ambiguous ? "A prior review has several possible targets. Resolve the match or acknowledge it."
                        : $"{change} of {(example ? "an approved example" : "a reviewed target")} needs acknowledgement.", DiagnosticSeverity.Warning,
                    new SourceLocation(1, 1)) { RestrictedDecision = true }));
                Pending.Add(pending);
            }
        }
    }

    internal sealed record Update(string Path, ReviewFile Expected, ReviewFile Updated)
    {
        internal string Staged { get; } = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        internal string Backup => Staged + ".bak";

        internal void Validate()
        {
            if (File.Exists(Path) && (File.GetAttributes(Path) & FileAttributes.ReadOnly) != 0)
                throw new UnauthorizedAccessException();
            if (Digest(ReviewFile.Read(Path)) != Digest(Expected))
                throw new InvalidDataException("The reviews changed. Preview the selection again.");
        }
    }

    internal static void Save(List<Update> writes)
    {
        var applied = new Stack<(Update Write, bool Existed)>();
        try
        {
            foreach (var write in writes)
            {
                write.Validate();
                File.WriteAllBytes(write.Staged, JsonSerializer.SerializeToUtf8Bytes(write.Updated, ReviewFile.Options));
            }
            foreach (var write in writes)
            {
                write.Validate();
                var existed = File.Exists(write.Path);
                if (existed) File.Replace(write.Staged, write.Path, write.Backup);
                else File.Move(write.Staged, write.Path);
                applied.Push((write, existed));
            }
        }
        catch
        {
            var restored = true;
            foreach (var (write, existed) in applied)
            {
                try
                {
                    if (Digest(ReviewFile.Read(write.Path)) != Digest(write.Updated)) restored = false;
                    else if (existed) File.Move(write.Backup, write.Path, overwrite: true);
                    else File.Delete(write.Path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    restored = false;
                }
            }
            if (!restored) throw new InvalidDataException("Could not restore all review files. Check the files and their .tmp.bak copies.");
            throw;
        }
        finally
        {
            foreach (var write in writes) File.Delete(write.Staged);
        }
        foreach (var (write, existed) in applied)
            if (existed) File.Delete(write.Backup);
    }
}
