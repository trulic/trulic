using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>Adds omitted function parameters to a claim's binding list.</summary>
public static class ForallBindingRewriter
{
    public sealed record Plan(
        SourceLocation BlockLocation,
        SourceLocation InsertAt,
        string Text,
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

        var starts = LineStartOffsets(source);
        var output = new StringBuilder(source);
        foreach (var plan in planned.Plans.OrderByDescending(p => Offset(starts, source.Length, p.InsertAt)))
            output.Insert(Offset(starts, source.Length, plan.InsertAt), plan.Text);
        return planned with { Output = output.ToString(), Applied = planned.Plans.Count };
    }

    public static RewriteResult Plans(
        string source, IReadOnlyList<ModuleDecl>? systemModules = null)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var lex = Lexer.Tokenize(source);
        if (lex.Diagnostics.Count > 0)
            return new RewriteResult(null, 0, lex.Diagnostics, []);
        var (module, parseDiagnostics) = Syntax.Parsing.Parser.ParseModule(lex.Tokens);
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
                var close = ClosingBindingParen(lex.Tokens, block);
                if (close is null) continue;
                plans.Add(new Plan(
                    block.Location,
                    new SourceLocation(close.Line, close.Column),
                    (block.Bindings.Count == 0 ? "" : ", ") + string.Join(", ", names),
                    names,
                    blockFindings.Select(d => d.Location).ToList()));
            }
        }
        return new RewriteResult(source, 0, Array.Empty<Diagnostic>(), plans);
    }

    private static Token? ClosingBindingParen(IReadOnlyList<Token> tokens, ForallBlock block)
    {
        var verify = tokens.FindIndex(t => t.Kind == TokenKind.Verify
            && t.Line == block.Location.Line && t.Column == block.Location.Column);
        if (verify < 0) return null;
        var forall = -1;
        for (var i = verify + 1; i < tokens.Count; i++)
        {
            if (tokens[i].Kind == TokenKind.Forall)
            {
                forall = i;
                break;
            }
            if (tokens[i].Kind == TokenKind.LBrace) return null;
        }
        if (forall < 0) return null;
        for (var i = forall + 1; i < tokens.Count; i++)
        {
            if (tokens[i].Kind == TokenKind.RParen) return tokens[i];
            if (tokens[i].Kind == TokenKind.LBrace) return null;
        }
        return null;
    }

    private static int FindIndex(this IReadOnlyList<Token> tokens, Func<Token, bool> predicate)
    {
        for (var i = 0; i < tokens.Count; i++)
            if (predicate(tokens[i])) return i;
        return -1;
    }

    private static int[] LineStartOffsets(string source)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n') starts.Add(i + 1);
        return starts.ToArray();
    }

    private static int Offset(int[] starts, int length, SourceLocation location)
    {
        if (location.Line < 1 || location.Line > starts.Length) return length;
        return Math.Min(length, starts[location.Line - 1] + Math.Max(0, location.Column - 1));
    }
}
