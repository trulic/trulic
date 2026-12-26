using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class ForallBindingRewriter
{
    public sealed record Plan(
        SourceLocation BlockLocation,
        TextChange Change,
        IReadOnlyList<string> Names,
        IReadOnlyList<SourceLocation> ReadLocations);

    public sealed record RewriteResult(
        string? Output,
        int Applied,
        IReadOnlyList<Diagnostic> Diagnostics,
        IReadOnlyList<Plan> Plans);

    public static RewriteResult Rewrite(
        string source, IReadOnlyList<SourceModule> systemModules, AnalysisResult? precomputedAnalysis = null, string? resolvedModuleName = null)
    {
        if (systemModules is null) throw new ArgumentNullException(nameof(systemModules));
        return Rewrite(source, [.. systemModules.Select(m => m.Module)], precomputedAnalysis, resolvedModuleName);
    }

    public static RewriteResult Rewrite(
        string source, IReadOnlyList<ParsedModule>? systemModules = null, AnalysisResult? precomputedAnalysis = null, string? resolvedModuleName = null)
    {
        var planned = Plans(source, systemModules, precomputedAnalysis, resolvedModuleName);
        if (planned.Output is null || planned.Plans.Count == 0)
            return planned;

        var output = TextChange.Apply(source, planned.Plans.Select(plan => plan.Change));
        return planned with { Output = output, Applied = planned.Plans.Count };
    }

    public static RewriteResult Plans(
        string source, IReadOnlyList<SourceModule> systemModules, AnalysisResult? precomputedAnalysis = null, string? resolvedModuleName = null)
    {
        if (systemModules is null) throw new ArgumentNullException(nameof(systemModules));
        return Plans(source, [.. systemModules.Select(m => m.Module)], precomputedAnalysis, resolvedModuleName);
    }

    public static RewriteResult Plans(
        string source, IReadOnlyList<ParsedModule>? systemModules = null, AnalysisResult? precomputedAnalysis = null, string? resolvedModuleName = null)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var (parsed, parseDiagnostics, tree) = SourceModule.TryParseWithTree(source);
        if (parsed is null || parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return new RewriteResult(null, 0, parseDiagnostics, []);

        var module = parsed.Module;
        IReadOnlyList<Diagnostic> diagnostics;
        if (precomputedAnalysis is not null)
        {
            var targetName = resolvedModuleName ?? module.Name;
            diagnostics = precomputedAnalysis.ModuleDiagnostics
                .Where(item => item.ModuleName == targetName)
                .Select(item => item.Diagnostic)
                .ToList();
        }
        else
        {
            var modules = systemModules is null
                ? new List<ParsedModule> { module }
                : systemModules.Where(candidate => candidate.Name != module.Name).Append(module).ToList();
            if (modules.Count == 1)
            {
                var symbols = new SymbolTable(module.Name);
                symbols.Register(module);
                diagnostics = UndefinedReferenceAnalyzer.Analyze(module, symbols);
            }
            else
            {
                diagnostics = SemanticAnalyzer.Analyze(modules).ModuleDiagnostics
                    .Where(item => item.ModuleName == module.Name)
                    .Select(item => item.Diagnostic)
                    .ToList();
            }
        }
        return new RewriteResult(source, 0, Array.Empty<Diagnostic>(), Plans(tree, diagnostics));
    }

    /// <summary>One plan for each <c>forall</c> block of <paramref name="tree"/> that <paramref name="diagnostics"/> report
    /// a missing binding for. It adds every binding the block misses.</summary>
    internal static IReadOnlyList<Plan> Plans(SyntaxTree tree, IEnumerable<Diagnostic> diagnostics)
    {
        var findings = diagnostics
            .Where(d => d.MissingForallBinding is not null)
            .ToList();
        var plans = new List<Plan>();
        if (ModuleSyntax.Of(tree) is { } syntaxModule)
        {
            foreach (var fn in syntaxModule.Declarations.OfType<FunctionDeclarationSyntax>())
            {
                foreach (var block in fn.ForallBlocks)
                {
                    var blockLocation = block.Location;
                    var blockFindings = findings
                        .Where(d => d.MissingForallBinding!.BlockLocation == blockLocation)
                        .ToList();
                    if (blockFindings.Count == 0) continue;
                    var missing = new HashSet<string>(
                        blockFindings.Select(d => d.MissingForallBinding!.Parameter), StringComparer.Ordinal);
                    var names = fn.Params
                        .Select(p => p.Name)
                        .Where(name => name is not null && missing.Contains(name))
                        .Select(name => name!)
                        .ToList();
                    if (block.Node.ChildNode(SyntaxKind.ForallBindingList)?.ChildToken(TokenKind.RParen) is not { } close)
                        continue;
                    plans.Add(new Plan(
                        blockLocation,
                        TextChange.Insert(close.Span.Start, (block.Bindings.Count == 0 ? "" : ", ") + string.Join(", ", names)),
                        names,
                        blockFindings.Select(d => d.Location).ToList()));
                }
            }
        }
        return plans;
    }
}
