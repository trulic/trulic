using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using static Trulic.Verification.Smt.ExplorationFeedback;

namespace Trulic.Lsp.Verification;

internal static class ExplorationStatus
{
    internal static Report? Build(TrulicWorkspace workspace, string module)
    {
        if (workspace.RootPath is not { } root) return null;
        var scope = workspace.GetProjectScopes().FirstOrDefault(s => s.Owned.Contains(module));
        if (scope is not null) root = scope.Key;
        if (!File.Exists(Path.Combine(root, RelativePath))) return null;

        var snapshot = workspace.CaptureAnalysisSnapshot();
        var project = snapshot.ScopeOf(module);
        if (!project.Owned.Contains(module)) return null;
        var report = Read(root, project.Modules, project.Config);
        if (report is null || !workspace.IsCurrent(project)) return null;
        return report;
    }

    internal static IEnumerable<string> Describe(Report report, string target)
    {
        foreach (var q in report.Questions.Where(q => q.Target == target)
                     .OrderByDescending(q => q.Failed).ThenByDescending(q => q.Open))
        {
            var name = q.Line is null ? "protected check" : q.Assertion is { } assertion ? $"claim at line {q.Line}, assertion {assertion}" : "rule";
            var status = q.Failed ? $"**{q.Finding}**" : q.Open ? "unresolved" : "checked";
            var line = $"Build exploration · {name} · {status}";
            if (q.Search is { } s)
            {
                if (q.Detail is not null) line += $" · {q.Detail}";
                if (s.Input is { Length: > 0 } input) line += $" · `{input}`";
                line += $" · {s.Stop}, {s.Checked} checked, {s.Excluded} excluded, {s.Lost} lost";
                if (s.Engines == "both")
                    line += $" · {s.Agreements} agreements, {s.SharedDefects} shared defects, {s.Disagreements} disagreements";
                else line += " · evaluator only";
                if (s.ProofControl) line += " · proof control";
                if (s.Reason is not null) line += $" · {s.Reason}";
            }
            else line += " · evidence withheld";
            yield return line;
        }
        foreach (var draft in report.Drafts.Where(d => d.Target == target))
        {
            var overlap = draft.Overlap.Length == 0 ? "" : $" · already suggested · {string.Join(", ", draft.Overlap)}";
            yield return $"Draft `{draft.Row}` · new gaps · {string.Join(", ", draft.Gaps)}{overlap}";
        }
    }

    internal static Dictionary<string, string>? AfterEdit(LiveMutationBatchRequest request, CancellationToken token)
    {
        if (request.Config?.Verify?.Explore is not { } config) return null;
        var remaining = Math.Min(24, config.Budget);
        var results = new Dictionary<string, string>(StringComparer.Ordinal);
        // No requested outcomes means the search never asks a solver. Only the evaluator runs here.
        foreach (var target in request.Targets.Where(t => t.InEditedFile && !t.HasHostCode
                     && (config.Rule is null || config.Rule == t.TargetFqn)))
        {
            if (remaining <= 0) break;
            token.ThrowIfCancellationRequested();
            var module = request.AllModules.FirstOrDefault(m => m.Name == target.ModuleName);
            if (module is null) continue;
            var bound = EngineModules.Bind(module, request.AllModules);
            var name = target.TargetFqn[(target.ModuleName.Length + 1)..];
            if (bound.Declaration<BoundFunctionDecl>(name) is not { Kind: FunctionKind.Pure } fn) continue;
            var budget = Math.Min(8, remaining);
            remaining -= budget;
            var search = ConjectureSampler.Explore(fn, bound, new(budget, (ulong)config.Seed), token);
            if (search.Withheld) continue;
            var defect = search.Trials.Select(ProjectExploration.Failure).FirstOrDefault(f => f is not null);
            results[target.TargetFqn] = $"Local evaluator · {search.Stop}, {search.Checked} checked, {search.Excluded} excluded, {search.Trials.Count(t => t.Lost)} lost"
                + (search.Reason is null ? "" : $" · {search.Reason}")
                + (defect is null ? "" : $" · possible {defect}, confirm with the build");
        }
        return results;
    }
}
