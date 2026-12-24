using System.Runtime.CompilerServices;
using System.Text.Json;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;

namespace Trulic.Verification.Smt;

/// <summary>The editor receives only the drafts that passed fresh replay in the build (ADR-0100).</summary>
internal static class ExplorationFeedback
{
    internal sealed record Draft(string Target, string Row, string[] Gaps, string[] Overlap);
    internal sealed record Question(string Target, int? Line, int? Assertion, bool Failed, bool Open,
        string? Finding, string? Detail, DocSearch? Search);
    internal sealed record Report(Question[] Questions, Draft[] Drafts);
    private sealed record FileData(string Revision, string Configuration, string Toolchain, string Runtime,
        Report Report, string Digest);

    internal static readonly string RelativePath = Path.Combine(".trulic", "exploration.json");
    private static readonly ConditionalWeakTable<IReadOnlyList<ParsedModule>, string> Revisions = new();
    private sealed record CachedFile(string Path, DateTime WrittenUtc, long Length, FileData Data, bool DigestValid);
    private static CachedFile? _lastRead;

    internal static Draft Describe(DraftChoice choice, DocMutationRedaction redaction)
    {
        var candidate = choice.Candidate;
        string Variant(MutationVariant v) =>
            $"{v.TargetFqn} {v.Op} at {v.Location.Line}:{v.Location.Column}"
            + (v.End is { } end ? $"–{end.Line}:{end.Column}" : "")
            + (redaction.ShowsEdit(v) ? $" {MutationGateRunner.RenderedEdit(v)}" : "");
        static string Outcome(MissedOutcome o) =>
            $"{o.Target} {o.Key.Kind} at {o.Key.Line}:{o.Key.Column} outcome {o.Key.OutcomeId}";
        return new(candidate.Target, candidate.Row,
            [.. choice.NewVariants.Select(Variant), .. choice.NewOutcomes.Select(Outcome)],
            [.. candidate.Variants.Except(choice.NewVariants).Select(Variant),
                .. candidate.Outcomes.Except(choice.NewOutcomes).Select(Outcome)]);
    }

    internal static void Clear(string root)
    {
        try { File.Delete(Path.Combine(root, RelativePath)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static void Write(string root, VerifyRun run, IReadOnlyList<ExplorationCheck> checks, List<Draft> drafts)
    {
        var questions = run.Searches.Zip(checks, (s, c) =>
            new Question(s.Target, s.Withheld ? null : s.Line, s.Withheld ? null : s.Assertion, s.Failed, s.Unresolved, s.Finding,
                s.Withheld ? null : c.Witness?.Engines is { Differences.Count: > 0 } engines
                    ? string.Join(", ", engines.Differences) : s.Failure,
                s.Withheld ? null : s with { Seed = null })).ToArray();
        var report = new Report(questions, [.. drafts]);
        var file = new FileData(DocSystemBuilder.SourceDigest(run.Modules), ReplayRecord.Settings(run.Config),
            TrulicVersion.ProofCacheKey, ReplayRecord.RuntimeVersion, report, ReplayRecord.Digest(report));
        var path = Path.Combine(root, RelativePath);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(file));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static Report? Read(string root, IReadOnlyList<ParsedModule> modules, TrulicProjectConfig? config)
    {
        var path = Path.Combine(root, RelativePath);
        var before = new FileInfo(path);
        if (!before.Exists) return null;
        try
        {
            var cached = _lastRead;
            FileData? file;
            bool digestValid;
            if (cached is not null && cached.Path == path && cached.WrittenUtc == before.LastWriteTimeUtc && cached.Length == before.Length)
            {
                file = cached.Data;
                digestValid = cached.DigestValid;
            }
            else
            {
                file = JsonSerializer.Deserialize<FileData>(File.ReadAllText(path));
                if (file is not { Report: { Questions: not null, Drafts: not null } })
                    return null;
                digestValid = file.Digest == ReplayRecord.Digest(file.Report);
                var after = new FileInfo(path);
                if (after.Exists && after.LastWriteTimeUtc == before.LastWriteTimeUtc && after.Length == before.Length)
                    _lastRead = new CachedFile(path, after.LastWriteTimeUtc, after.Length, file, digestValid);
            }
            if (!digestValid
                || file.Toolchain != TrulicVersion.ProofCacheKey || file.Runtime != ReplayRecord.RuntimeVersion
                || file.Configuration != ReplayRecord.Settings(config)
                || file.Revision != Revisions.GetValue(modules, DocSystemBuilder.SourceDigest)) return null;
            return file.Report;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
