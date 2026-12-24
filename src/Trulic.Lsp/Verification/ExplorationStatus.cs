using System.Diagnostics;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using Trulic.Verification.Smt;
using static Trulic.Verification.Smt.ExplorationFeedback;

namespace Trulic.Lsp.Verification;

internal static class ExplorationStatus
{
    internal const int DefaultOnDemandBudget = 64;
    internal const int MaxOnDemandBudget = 1000;

    internal static (Report Report, string Module)? Build(TrulicWorkspace workspace, string uri)
    {
        if (workspace.ScopeForDocument(uri) is not { } project || !File.Exists(Path.Combine(project.Key, RelativePath)))
            return null;
        var report = Read(project.Key, project.Modules, project.Config);
        if (report is null || !workspace.IsCurrent(uri, project)) return null;
        for (var i = 0; i < project.Uris.Count; i++)
            if (project.Uris[i] == uri) return (report, project.Modules[i].Name);
        return null;
    }

    internal static IReadOnlyList<Diagnostic> Diagnostics(TrulicWorkspace workspace, string uri)
    {
        if (Build(workspace, uri) is not var (report, moduleName)
            || workspace.Snapshot(uri) is not { Module: { } syntax })
            return [];

        var locationsByTarget = new Dictionary<string, SourceLocation>(StringComparer.Ordinal);
        foreach (var decl in syntax.Declarations)
        {
            if (decl.Name is { Length: > 0 } name)
                locationsByTarget.TryAdd(moduleName + "." + name, decl.Location);
        }

        var diagnostics = new List<Diagnostic>();
        foreach (var q in report.Questions)
        {
            if (!q.Failed || !locationsByTarget.TryGetValue(q.Target, out var declLocation))
                continue;

            var code = q.Finding switch
            {
                "ToolchainError" => DiagnosticCodes.ToolchainDisagreement,
                "Defect" => DiagnosticCodes.ConfirmedDefect,
                _ => DiagnosticCodes.VerifyFailed,
            };
            var location = q.Line is { } line && line > 0
                ? new SourceLocation(line, 1)
                : declLocation;
            string message;
            if (q.Search is null)
            {
                message = $"Build exploration found a confirmed {q.Finding ?? "failure"} (evidence withheld).";
            }
            else
            {
                var subject = q.Assertion is { } assertion ? $"claim assertion {assertion}" : q.Target;
                message = $"Build exploration ({q.Finding ?? "failure"}) on {subject}";
                if (q.Detail is { Length: > 0 } detail)
                    message += $": {detail}";
                if (q.Search.Input is { Length: > 0 } input)
                    message += $" for `{input}`";
            }
            diagnostics.Add(new Diagnostic(code, message, DiagnosticSeverity.Error, location));
        }
        return diagnostics;
    }

    internal static TrulicExploreResponse? ExploreRuleAt(
        TrulicWorkspace workspace,
        string uri,
        int line,
        int column,
        int? budget,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        if (workspace.Snapshot(uri) is not { Source: { } parsed, Module: { } syntax, IsReadOnly: false } snapshot)
            return null;

        var offset = snapshot.Tree.GetOffset(new SourceLocation(line, column));
        var fnSyntax = syntax.Declarations.OfType<FunctionDeclarationSyntax>()
            .FirstOrDefault(f => f.Node.Span.Start <= offset && offset <= f.Node.Span.End);
        if (fnSyntax?.Name is not { Length: > 0 } fnName || fnSyntax.Body is null)
            return null;

        var scopeModules = workspace.GetAnalyzedScope(parsed.Name);
        var bound = EngineModules.Bind(parsed.Module, scopeModules);
        if (bound.Declaration<BoundFunctionDecl>(fnName) is not { Kind: FunctionKind.Pure or FunctionKind.Contextual } fn)
            return null;

        var target = parsed.Name + "." + fnName;
        var config = workspace.ConfigFor(uri)?.Verify?.Explore;
        var effectiveBudget = Math.Clamp(budget ?? config?.Budget ?? DefaultOnDemandBudget, 1, MaxOnDemandBudget);
        var seed = (ulong)(config?.Seed ?? 0);

        var start = Stopwatch.GetTimestamp();
        var search = ConjectureSampler.Explore(fn, bound, new(effectiveBudget, seed), token);
        var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        var lost = search.Trials.Count(t => t.Lost);
        var buildFindings = Build(workspace, uri) is { } build
            ? Describe(build.Report, build.Module + "." + fnName).ToList()
            : [];

        if (search.Withheld)
        {
            return new TrulicExploreResponse(
                Target: target,
                FunctionName: fnName,
                Summary: $"Local evaluator · evidence withheld ({search.Stop}, {search.Checked} checked)",
                Stop: search.Stop.ToString(),
                Checked: search.Checked,
                Excluded: search.Excluded,
                Lost: lost,
                Withheld: true,
                Defect: null,
                SampleInput: null,
                Reason: null,
                ElapsedMs: elapsedMs,
                BuildFindings: buildFindings);
        }

        var failingTrial = search.Trials.FirstOrDefault(t => ProjectExploration.Failure(t) is not null);
        var defect = failingTrial is null ? null : ProjectExploration.Failure(failingTrial);
        var sampleInput = failingTrial is null ? null : ReplayValue.Display(failingTrial.Input.Values);
        var summary = $"Local evaluator · {search.Stop}, {search.Checked} checked, {search.Excluded} excluded, {lost} lost"
            + (search.Reason is null ? "" : $" · {search.Reason}")
            + (defect is null ? "" : $" · possible {defect} (confirm with `trulic compile`)");

        return new TrulicExploreResponse(
            Target: target,
            FunctionName: fnName,
            Summary: summary,
            Stop: search.Stop.ToString(),
            Checked: search.Checked,
            Excluded: search.Excluded,
            Lost: lost,
            Withheld: false,
            Defect: defect,
            SampleInput: sampleInput,
            Reason: search.Reason,
            ElapsedMs: elapsedMs,
            BuildFindings: buildFindings);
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
            if (bound.Declaration<BoundFunctionDecl>(name) is not { Kind: FunctionKind.Pure or FunctionKind.Contextual } fn) continue;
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
