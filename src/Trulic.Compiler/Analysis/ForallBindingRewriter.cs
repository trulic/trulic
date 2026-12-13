using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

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
        string source, IReadOnlyList<ModuleDecl>? systemModules = null)
    {
        var planned = Plans(source, systemModules);
        if (planned.Output is null || planned.Plans.Count == 0)
            return planned;

        var output = TextChange.Apply(source, planned.Plans.Select(plan => plan.Change));
        return planned with { Output = output, Applied = planned.Plans.Count };
    }

    public static RewriteResult Plans(
        string source, IReadOnlyList<ModuleDecl>? systemModules = null)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var (module, parseDiagnostics, tree) = TrulicParser.TryParseWithTree(source);
        if (module is null || parseDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return new RewriteResult(null, 0, parseDiagnostics, []);

        var modules = systemModules is null
            ? new List<ModuleDecl> { module }
            : systemModules.Where(candidate => candidate.Name != module.Name).Append(module).ToList();
        IReadOnlyList<Diagnostic> diagnostics;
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
        var findings = diagnostics
            .Where(d => d.MissingForallBinding is not null)
            .ToList();
        var plans = new List<Plan>();
        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            foreach (var block in fn.ForallBlocks)
            {
                var blockFindings = findings
                    .Where(d => d.MissingForallBinding!.BlockLocation == block.Location)
                    .ToList();
                if (blockFindings.Count == 0) continue;
                var missing = new HashSet<string>(
                    blockFindings.Select(d => d.MissingForallBinding!.Parameter), StringComparer.Ordinal);
                var names = fn.Params.Where(p => missing.Contains(p.Name)).Select(p => p.Name).ToList();
                if (tree.FindNode(block.Location, kind: SyntaxKind.VerifyForallBlock)
                    ?.ChildNode(SyntaxKind.ForallBindingList)?.ChildToken(TokenKind.RParen) is not { } close)
                    continue;
                plans.Add(new Plan(
                    block.Location,
                    TextChange.Insert(close.Span.Start, (block.Bindings.Count == 0 ? "" : ", ") + string.Join(", ", names)),
                    names,
                    blockFindings.Select(d => d.Location).ToList()));
            }
        }
        return new RewriteResult(source, 0, Array.Empty<Diagnostic>(), plans);
    }
}
