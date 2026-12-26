using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Analysis;

public static class VerifyRowLabelRewriter
{
    public sealed record RewriteResult(string Output, int Applied);

    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        TrulicProjectConfig? config = null,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null,
        ProjectBoundaries? projects = null,
        AnalysisResult? precomputedAnalysis = null)
    {
        AnalysisResult analysis;
        SyntaxTree[]? trees = null;
        if (precomputedAnalysis is not null && precomputedAnalysis.Modules.Count == sources.Count)
        {
            analysis = precomputedAnalysis;
        }
        else
        {
            var parsed = new SourceModule[sources.Count];
            trees = new SyntaxTree[sources.Count];
            for (var i = 0; i < sources.Count; i++)
            {
                var (sourceModule, _, tree) = SourceModule.TryParseWithTree(sources[i]);
                if (sourceModule is null)
                    return sources.Select(source => new RewriteResult(source, 0)).ToList();
                parsed[i] = sourceModule;
                trees[i] = tree;
            }
            analysis = SemanticAnalyzer.Analyze(
                parsed.Select(m => m.Module).ToList(), config, paths, configDirectory, projects);
        }
        var (indexOf, shared) = SourceRewriteSupport.BuildUniqueModuleIndex(analysis.Modules);

        var diagnostics = sources.Select(_ => new List<Diagnostic>()).ToList();
        foreach (var (moduleName, diagnostic) in analysis.ModuleDiagnostics)
        {
            if (moduleName is null || shared.Contains(moduleName)
                || !indexOf.TryGetValue(moduleName, out var index)
                || (config is not null
                    && !TrulicProjectConfigLoader.TryApplyOverride(diagnostic, config, out _)))
                continue;
            diagnostics[index].Add(diagnostic);
        }

        var boundModules = analysis.Hir;
        var results = new List<RewriteResult>(sources.Count);
        for (var i = 0; i < sources.Count; i++)
        {
            results.Add(diagnostics[i].Count == 0
                ? new RewriteResult(sources[i], 0)
                : Apply(sources[i], trees is not null ? trees[i] : SyntaxTree.Parse(sources[i]), boundModules[i], diagnostics[i]));
        }
        return results;
    }

    private static RewriteResult Apply(
        string source, SyntaxTree tree, BoundModule hir, List<Diagnostic> diagnostics)
    {
        var edits = new SortedDictionary<int, TextChange>();
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code is DiagnosticCodes.CapabilityLabelCaseMismatch or DiagnosticCodes.MissingCapabilityLabel
                && diagnostic.Fix?.Changes is [var change])
            {
                var start = tree.GetOffset(change.Start);
                edits[start] = new TextChange(new SourceSpan(start, tree.GetOffset(change.End) - start), change.Replacement);
                continue;
            }

            if (diagnostic.Code != DiagnosticCodes.SameTypedRowInputsShouldBeLabelled)
                continue;
            foreach (var function in hir.DeclarationsOf<BoundFunctionDecl>())
            {
                var rows = function.Verify.SelectMany(block => block.Rows)
                    .Concat(function.Forall.SelectMany(block => block.Rows));
                foreach (var row in rows)
                {
                    foreach (var edit in VerifyRowLabelFixPlan.Suffix(row, diagnostic.Location))
                    {
                        if (tree.FindToken(edit.Location) is { } input && !edits.ContainsKey(input.Span.Start))
                            edits[input.Span.Start] = TextChange.Insert(input.Span.Start, edit.Label + ": ");
                    }
                }
            }
        }

        return edits.Count == 0
            ? new RewriteResult(source, 0)
            : new RewriteResult(TextChange.Apply(source, edits.Values), edits.Count);
    }
}
