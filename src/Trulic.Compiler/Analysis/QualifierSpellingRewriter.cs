using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Analysis;

/// <summary>Applies the compiler's edits to dotted names, calls and unused imports.</summary>
public static class QualifierSpellingRewriter
{
    public sealed record RewriteResult(string Output, int Applied);

    public static RewriteResult Rewrite(string source) => Rewrite([source])[0];

    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null,
        ProjectBoundaries? projects = null,
        AnalysisResult? precomputedAnalysis = null)
    {
        if (sources is null) throw new ArgumentNullException(nameof(sources));
        var initial = precomputedAnalysis;
        var (current, applied) = SourceRewriteSupport.IterateToFixpoint(sources, s =>
        {
            var reused = initial;
            initial = null;
            return Pass(s, config, paths, configDirectory, projects, reused);
        });
        return [.. current.Select((output, i) => new RewriteResult(applied[i] == 0 ? sources[i] : output, applied[i]))];
    }

    private static List<(string Output, int Applied)> Pass(
        IReadOnlyList<string> sources, Config.TrulicProjectConfig? config, IReadOnlyList<string>? paths, string? configDirectory, ProjectBoundaries? projects, AnalysisResult? precomputedAnalysis)
    {
        AnalysisResult analysis;
        if (precomputedAnalysis is not null)
        {
            analysis = precomputedAnalysis;
        }
        else
        {
            if (SourceRewriteSupport.TryParseAll(sources) is not { } modules)
                return sources.Select(s => (s, 0)).ToList();
            analysis = SemanticAnalyzer.Analyze(modules, config, paths, configDirectory, projects);
        }
        var (indexOf, shared) = SourceRewriteSupport.BuildUniqueModuleIndex(analysis.Modules);
        var fixes = sources.Select(_ => new List<SourceFix>()).ToList();
        foreach (var (moduleName, diagnostic) in analysis.ModuleDiagnostics)
        {
            if (diagnostic.Code is not (DiagnosticCodes.DeclaredMethodCall or DiagnosticCodes.VariantsHolderSpelling or DiagnosticCodes.UndefinedSymbol or DiagnosticCodes.UndefinedType
                    or DiagnosticCodes.UnusedImport)
                || diagnostic.Fix is not { } fix
                || moduleName is null || shared.Contains(moduleName) || !indexOf.TryGetValue(moduleName, out var index))
                continue;
            fixes[index].Add(fix);
        }
        return [.. sources.Select((source, i) => fixes[i].Count == 0 ? (source, 0) : Apply(source, fixes[i]))];
    }

    private static (string Output, int Applied) Apply(string source, IEnumerable<SourceFix> fixes)
    {
        var tree = SyntaxTree.Parse(source);
        var changes = new List<TextChange>();
        var applied = 0;
        foreach (var fix in fixes.Distinct())
        {
            var edits = fix.Changes.Select(change =>
            {
                var start = tree.GetOffset(change.Start);
                return new TextChange(new SourceSpan(start, tree.GetOffset(change.End) - start), change.Replacement);
            }).ToList();
            // An overlapping fix waits for the next pass, which analyzes the text this one writes.
            if (edits.Any(edit => edit.Span.Start < 0) || TextChange.Overlap(changes.Concat(edits)))
                continue;
            changes.AddRange(edits);
            applied++;
        }
        return applied == 0 ? (source, 0) : (TextChange.Apply(source, changes), applied);
    }
}
