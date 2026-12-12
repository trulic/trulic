using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Rewrites a single-use <c>let r = Callee(...);</c> immediately followed by a
/// <c>match r { ... }</c> that names a rejection kind of <c>Callee</c> into
/// <c>match Callee(...) { ... }</c> when <c>Callee</c> has a handling form (#1349).
/// </summary>
public static class LetMatchRejectionRewriter
{
    public sealed record RewriteResult(string Output, int Applied);

    public static RewriteResult Rewrite(string source) => Rewrite([source])[0];

    public static IReadOnlyList<RewriteResult> Rewrite(
        IReadOnlyList<string> sources,
        Config.TrulicProjectConfig? config = null,
        IReadOnlyList<string>? paths = null,
        string? configDirectory = null,
        ProjectBoundaries? projects = null)
    {
        if (sources is null) throw new ArgumentNullException(nameof(sources));
        var unchanged = sources.Select(s => new RewriteResult(s, 0)).ToList();
        if (SourceRewriteSupport.TryParseAll(sources) is not { } modules)
            return unchanged;

        var hasCandidate = modules.Select(HasCandidate).ToArray();
        if (!hasCandidate.Any(c => c))
            return unchanged;

        var analyses = SemanticAnalyzer.Analyze(modules, config, paths, configDirectory, projects).Analyses;
        if (analyses is null)
            return unchanged;

        var results = new List<RewriteResult>(sources.Count);
        for (var i = 0; i < sources.Count; i++)
        {
            if (!hasCandidate[i] || i >= analyses.Modules.Count)
            {
                results.Add(unchanged[i]);
                continue;
            }
            var rewritten = analyses.Modules[i];
            var analysis = analyses.For(rewritten);
            results.Add(RewriteOne(sources[i], rewritten, analyses.Modules, analysis));
        }
        return results;
    }

    private static bool HasCandidate(ModuleDecl module) =>
        module.Declarations.OfType<FunctionDecl>()
            .Any(f => f.Body is not null && BlockHasCandidate(f.Body));

    private static bool BlockHasCandidate(AstNode node)
    {
        if (node is Block block)
        {
            var count = block.Statements.Count + (block.TrailingExpr is null ? 0 : 1);
            for (var i = 0; i < count - 1; i++)
            {
                var current = block.Statements[i];
                var next = i + 1 < block.Statements.Count ? block.Statements[i + 1] : block.TrailingExpr!;
                if (current is LetStatement { TypeAnnotation: null, Value: CallExpr }
                    && TopMatchOf(next) is { Subject: IdentifierExpr })
                    return true;
            }
        }
        foreach (var child in AstWalk.Children(node))
            if (BlockHasCandidate(child))
                return true;
        return false;
    }

    private static MatchExpr? TopMatchOf(AstNode node) => node switch
    {
        ReturnStatement { Value: MatchExpr match } => match,
        LetStatement { Value: MatchExpr match } => match,
        ExprStatement { Expression: MatchExpr match } => match,
        MatchExpr match => match,
        _ => null,
    };

    private static RewriteResult RewriteOne(
        string source, ModuleDecl module, IReadOnlyList<ModuleDecl> allModules, ModuleAnalysis analysis)
    {
        var lex = Lexer.Tokenize(source);
        if (lex.Diagnostics.Count > 0)
            return new RewriteResult(source, 0);

        var lineStarts = SourceRewriteSupport.LineStarts(source);
        var symbols = SymbolTable.ForModule(module, analysis.ModuleLookup);
        var flaggedArmLocations = new HashSet<SourceLocation>(
            ForeignVariantPatternAnalyzer.Analyze(module, symbols, allModules, analysis)
                .Where(d => d.Code is DiagnosticCodes.ForeignUnionVariantPattern
                    or DiagnosticCodes.QualifiedPatternOverNonUnion)
                .Select(d => d.Location));
        if (flaggedArmLocations.Count == 0)
            return new RewriteResult(source, 0);

        var functions = RejectionSites.IndexModuleFunctions(module);
        var conversions = TemporalRejectionSites.Collect(module, analysis).ByNode;

        var matchScopes = new Dictionary<MatchExpr, IReadOnlyDictionary<string, string>>(
            RejectionSites.ReferenceComparer<MatchExpr>.Instance);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
            foreach (var site in HirReader.After.Collect(root, analysis, n => n is MatchExpr))
                if (site.Node is MatchExpr match && !matchScopes.ContainsKey(match))
                    matchScopes[match] = site.Scope;

        var edits = new List<(int Start, int Length, string Replacement)>();
        var applied = 0;

        foreach (var func in module.Declarations.OfType<FunctionDecl>())
        {
            if (func.Body is null) continue;
            var uses = new Dictionary<LetStatement, int>(
                RejectionSites.ReferenceComparer<LetStatement>.Instance);
            CountLetReads(func.Body, analysis.Facts, uses);

            CollectBlockEdits(func.Body, source, lex, lineStarts, uses, matchScopes,
                flaggedArmLocations, symbols, functions, conversions, analysis, edits, ref applied);
        }

        if (applied == 0)
            return new RewriteResult(source, 0);

        // Apply non-overlapping edits from end to start.
        edits.Sort((a, b) => b.Start.CompareTo(a.Start));
        var lastStart = int.MaxValue;
        foreach (var edit in edits)
        {
            if (edit.Start + edit.Length > lastStart)
                return new RewriteResult(source, 0);
            lastStart = edit.Start;
        }

        var builder = new StringBuilder(source);
        foreach (var edit in edits)
            builder.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Replacement);

        return new RewriteResult(builder.ToString(), applied);
    }

    private static void CountLetReads(
        AstNode node, BoundFacts typed, Dictionary<LetStatement, int> uses)
    {
        if (node is IdentifierExpr or QualifiedIdentifierExpr && typed.LetReadBy(node) is { } binding)
            uses[binding] = uses.TryGetValue(binding, out var count) ? count + 1 : 1;
        foreach (var child in AstWalk.Children(node))
            CountLetReads(child, typed, uses);
    }

    private static void CollectBlockEdits(
        AstNode node,
        string source,
        LexResult lex,
        List<int> lineStarts,
        Dictionary<LetStatement, int> uses,
        Dictionary<MatchExpr, IReadOnlyDictionary<string, string>> matchScopes,
        HashSet<SourceLocation> flaggedArmLocations,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDecl> functions,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions,
        ModuleAnalysis analysis,
        List<(int Start, int Length, string Replacement)> edits,
        ref int applied)
    {
        if (node is Block block)
        {
            var count = block.Statements.Count + (block.TrailingExpr is null ? 0 : 1);
            for (var i = 0; i < count - 1; i++)
            {
                var current = block.Statements[i];
                var next = i + 1 < block.Statements.Count ? block.Statements[i + 1] : block.TrailingExpr!;
                if (current is not LetStatement { TypeAnnotation: null, Value: CallExpr } letStmt)
                    continue;
                if (!uses.TryGetValue(letStmt, out var useCount) || useCount != 1)
                    continue;
                if (TopMatchOf(next) is not { Subject: IdentifierExpr subjectId } match)
                    continue;
                if (analysis.HandlingOf(match) is not null)
                    continue;
                if (!ReferenceEquals(analysis.Facts.LetReadBy(subjectId), letStmt))
                    continue;
                if (!matchScopes.TryGetValue(match, out var scope))
                    continue;
                var origin = ForeignVariantPatternAnalyzer.LetRejectionOriginOf(
                    subjectId, scope, symbols, functions, conversions, analysis);
                if (origin is null || !ReferenceEquals(origin.Binding, letStmt) || !origin.HasHandlingForm)
                    continue;
                if (!match.Arms.Any(arm =>
                        origin.MatchesPattern(arm.Pattern, analysis)
                        && (flaggedArmLocations.Contains(arm.Pattern.Location)
                            || flaggedArmLocations.Contains(HirReader.CaseOf(arm.Pattern).Location))))
                    continue;

                if (!TryPlanEdit(source, lex, lineStarts, letStmt, subjectId,
                        out var removeEdit, out var replaceEdit))
                    continue;

                edits.Add(removeEdit);
                edits.Add(replaceEdit);
                applied++;
            }
        }

        foreach (var child in AstWalk.Children(node))
            CollectBlockEdits(child, source, lex, lineStarts, uses, matchScopes,
                flaggedArmLocations, symbols, functions, conversions, analysis, edits, ref applied);
    }

    private static bool TryPlanEdit(
        string source,
        LexResult lex,
        List<int> lineStarts,
        LetStatement letStmt,
        IdentifierExpr subjectId,
        out (int Start, int Length, string Replacement) removeEdit,
        out (int Start, int Length, string Replacement) replaceEdit)
    {
        removeEdit = default;
        replaceEdit = default;

        var tokens = lex.Tokens;
        var letIndex = -1;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind == TokenKind.Let
                && tokens[i].Line == letStmt.Location.Line
                && tokens[i].Column == letStmt.Location.Column)
            {
                letIndex = i;
                break;
            }
        }
        if (letIndex < 0)
            return false;

        var eqIndex = -1;
        for (var i = letIndex + 1; i < tokens.Count; i++)
        {
            if (tokens[i].Kind == TokenKind.Equals)
            {
                eqIndex = i;
                break;
            }
            if (tokens[i].Kind == TokenKind.Semicolon)
                return false;
        }
        if (eqIndex < 0)
            return false;

        var semiIndex = -1;
        var depth = 0;
        for (var i = eqIndex + 1; i < tokens.Count; i++)
        {
            switch (tokens[i].Kind)
            {
                case TokenKind.LParen or TokenKind.LBrace or TokenKind.LBracket:
                    depth++;
                    break;
                case TokenKind.RParen or TokenKind.RBrace or TokenKind.RBracket:
                    depth--;
                    break;
                case TokenKind.Semicolon when depth == 0:
                    semiIndex = i;
                    break;
            }
            if (semiIndex >= 0)
                break;
        }
        if (semiIndex < 0 || semiIndex <= eqIndex + 1)
            return false;

        var letOffset = OffsetOf(lineStarts, tokens[letIndex].Line, tokens[letIndex].Column, source.Length);
        var eqOffset = OffsetOf(lineStarts, tokens[eqIndex].Line, tokens[eqIndex].Column, source.Length);
        var semiOffset = OffsetOf(lineStarts, tokens[semiIndex].Line, tokens[semiIndex].Column, source.Length);
        var subjectOffset = OffsetOf(lineStarts, subjectId.Location.Line, subjectId.Location.Column, source.Length);
        if (letOffset < 0 || eqOffset < 0 || semiOffset < 0 || subjectOffset < 0)
            return false;

        if (SourceRewriteSupport.WordAt(source, subjectOffset) is not { } word
            || TrulicIdentifier.Canonicalize(word) != subjectId.Name)
            return false;

        var initStart = eqOffset + 1;
        var initEnd = semiOffset;
        var initText = source.Substring(initStart, initEnd - initStart).Trim();
        if (initText.Length == 0)
            return false;

        // Guard against dropping any comment on the removed let statement.
        var letLineStart = lineStarts[tokens[letIndex].Line - 1];
        var semiLineEnd = tokens[semiIndex].Line < lineStarts.Count
            ? lineStarts[tokens[semiIndex].Line]
            : source.Length;
        foreach (var trivia in lex.Trivia)
        {
            if (trivia.Kind is not (TriviaKind.LineComment or TriviaKind.BlockComment))
                continue;
            var triviaStart = OffsetOf(lineStarts, trivia.Line, trivia.Column, source.Length);
            if (triviaStart < 0)
                continue;
            var triviaEnd = triviaStart + trivia.Value.Length;
            // Any comment on the removed let statement blocks the rewrite (prevents dropping
            // comments or moving a trailing line comment onto the match header).
            if (triviaEnd > letLineStart && triviaStart < semiLineEnd)
                return false;
        }

        // Remove the full line(s) when nothing else shares them; otherwise remove `let ...;`.
        var removeStart = letOffset;
        var removeEnd = semiOffset + 1;
        var onlyBefore = IsHorizontalWhitespace(source, letLineStart, letOffset);
        var onlyAfter = IsTrailingWhitespaceAndNewline(source, semiOffset + 1, semiLineEnd);
        if (onlyBefore && onlyAfter)
        {
            removeStart = letLineStart;
            removeEnd = semiLineEnd;
        }

        if (removeEnd > subjectOffset)
            return false;

        removeEdit = (removeStart, removeEnd - removeStart, string.Empty);
        replaceEdit = (subjectOffset, word.Length, initText);
        return true;
    }

    private static int OffsetOf(List<int> lineStarts, int line, int column, int length)
    {
        if (line < 1 || line > lineStarts.Count || column < 1)
            return -1;
        var offset = lineStarts[line - 1] + column - 1;
        return offset <= length ? offset : -1;
    }

    private static bool IsHorizontalWhitespace(string source, int start, int end)
    {
        for (var i = start; i < end; i++)
            if (source[i] is not (' ' or '\t'))
                return false;
        return true;
    }

    private static bool IsTrailingWhitespaceAndNewline(string source, int start, int end)
    {
        for (var i = start; i < end; i++)
            if (source[i] is not (' ' or '\t' or '\r' or '\n'))
                return false;
        return true;
    }
}
