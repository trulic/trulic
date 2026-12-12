using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public static class VerifyRowLabelRewriter
{
    public sealed record RewriteResult(string Output, int Applied);

    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null,
        ProjectBoundaries? projects = null)
    {
        if (SourceRewriteSupport.TryParseAll(sources) is not { } modules)
            return sources.Select(source => new RewriteResult(source, 0)).ToList();

        var analysis = SemanticAnalyzer.Analyze(modules, config, paths, configDirectory, projects);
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
        var results = new List<RewriteResult>(sources.Count);
        for (var i = 0; i < sources.Count; i++)
        {
            var analyzedModule = analysis.Analyses!.Modules[i];
            results.Add(Apply(
                sources[i],
                analyzedModule,
                analysis.Analyses.For(analyzedModule).Facts,
                diagnostics[i]));
        }
        return results;
    }

    private static RewriteResult Apply(
        string source, ModuleDecl module, BoundFacts typed, IReadOnlyList<Diagnostic> diagnostics)
    {
        var edits = new SortedDictionary<int, (int Length, string Text)>();
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code == DiagnosticCodes.CapabilityLabelCaseMismatch
                && diagnostic.Expected is [var spelling]
                && SourceRewriteSupport.OffsetOf(source, diagnostic.Location) is var capabilityOffset
                && capabilityOffset >= 0)
            {
                edits[capabilityOffset] = (diagnostic.Length, spelling);
                continue;
            }

            if (diagnostic.Code != DiagnosticCodes.SameTypedRowInputsShouldBeLabelled)
                continue;
            foreach (var function in module.Declarations.OfType<FunctionDecl>())
            {
                var rows = function.VerifyBlocks.SelectMany(block => block.Assertions)
                    .Concat(function.ForallBlocks.SelectMany(block => block.Assertions));
                foreach (var row in rows)
                {
                    var first = row.Inputs.FirstOrDefault(input =>
                        input is not FieldAssignment && input.Location == diagnostic.Location);
                    if (first is null)
                        continue;
                    foreach (var edit in VerifyRowLabelFixPlan.Suffix(row, first, typed))
                    {
                        if (SourceRewriteSupport.OffsetOf(source, edit.Location) is var offset && offset >= 0)
                        {
                            if (!edits.ContainsKey(offset))
                                edits[offset] = (0, edit.Label + ": ");
                        }
                    }
                }
            }
        }

        if (edits.Count == 0)
            return new RewriteResult(source, 0);
        var builder = new StringBuilder(source);
        foreach (var edit in edits.Reverse())
            builder.Remove(edit.Key, edit.Value.Length).Insert(edit.Key, edit.Value.Text);
        return new RewriteResult(builder.ToString(), edits.Count);
    }
}
