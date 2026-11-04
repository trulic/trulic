using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>Applies the mechanical fixes for verify-row label diagnostics.</summary>
public static class VerifyRowLabelRewriter
{
    public sealed record RewriteResult(string Output, int Applied);

    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null)
    {
        var unchanged = sources.Select(source => new RewriteResult(source, 0)).ToList();
        var modules = new List<ModuleDecl>();
        foreach (var source in sources)
        {
            var (module, _) = TrulicParser.TryParse(source);
            if (module is null)
                return unchanged;
            modules.Add(module);
        }

        var analysis = SemanticAnalyzer.Analyze(modules, config, paths, configDirectory);
        var diagnostics = analysis.ModuleDiagnostics
            .Where(item => item.ModuleName is not null)
            .GroupBy(item => item.ModuleName, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key!,
                group => group.Select(item => item.Diagnostic)
                    .Where(diagnostic => config is null
                        || TrulicProjectConfigLoader.TryApplyOverride(diagnostic, config, out _))
                    .ToList(),
                StringComparer.Ordinal);
        var results = new List<RewriteResult>(sources.Count);
        for (var i = 0; i < sources.Count; i++)
        {
            diagnostics.TryGetValue(analysis.Modules[i].Name, out var moduleDiagnostics);
            results.Add(Apply(sources[i], analysis.Modules[i], moduleDiagnostics ?? []));
        }
        return results;
    }

    private static RewriteResult Apply(
        string source, ModuleDecl module, IReadOnlyList<Diagnostic> diagnostics)
    {
        var edits = new SortedDictionary<int, (int Length, string Text)>();
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code == DiagnosticCodes.CapabilityLabelCaseMismatch
                && diagnostic.Expected is [var spelling]
                && OffsetOf(source, diagnostic.Location) is var capabilityOffset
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
                    var positional = 0;
                    var started = false;
                    foreach (var input in row.Inputs)
                    {
                        if (input is FieldAssignment)
                            continue;
                        if (input.Location == diagnostic.Location)
                            started = true;
                        if (started && positional < function.Params.Count
                            && OffsetOf(source, input.Location) is var offset && offset >= 0)
                        {
                            if (!edits.ContainsKey(offset))
                                edits[offset] = (0, function.Params[positional].Name + ": ");
                        }
                        positional++;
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

    private static int OffsetOf(string source, SourceLocation location)
    {
        if (location.Line < 1 || location.Column < 1)
            return -1;
        var line = 1;
        var offset = 0;
        while (line < location.Line && offset < source.Length)
        {
            if (source[offset++] == '\n')
                line++;
        }
        var result = offset + location.Column - 1;
        return line == location.Line && result <= source.Length ? result : -1;
    }
}
