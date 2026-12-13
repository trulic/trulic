using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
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
        var tree = SyntaxTree.Parse(source);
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

        var edits = new List<TextChange>();
        var applied = 0;

        foreach (var func in module.Declarations.OfType<FunctionDecl>())
        {
            if (func.Body is null) continue;
            var uses = new Dictionary<LetStatement, int>(
                RejectionSites.ReferenceComparer<LetStatement>.Instance);
            CountLetReads(func.Body, analysis.Facts, uses);

            CollectBlockEdits(func.Body, tree, uses, matchScopes,
                flaggedArmLocations, symbols, functions, conversions, analysis, edits, ref applied);
        }

        if (applied == 0)
            return new RewriteResult(source, 0);

        return TextChange.Overlap(edits)
            ? new RewriteResult(source, 0)
            : new RewriteResult(TextChange.Apply(source, edits), applied);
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
        SyntaxTree tree,
        Dictionary<LetStatement, int> uses,
        Dictionary<MatchExpr, IReadOnlyDictionary<string, string>> matchScopes,
        HashSet<SourceLocation> flaggedArmLocations,
        SymbolTable symbols,
        IReadOnlyDictionary<string, FunctionDecl> functions,
        IReadOnlyDictionary<CallExpr, TemporalMembers.Member> conversions,
        ModuleAnalysis analysis,
        List<TextChange> edits,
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

                if (!TryPlanEdit(tree, letStmt, subjectId, out var removeEdit, out var replaceEdit))
                    continue;

                edits.Add(removeEdit);
                edits.Add(replaceEdit);
                applied++;
            }
        }

        foreach (var child in AstWalk.Children(node))
            CollectBlockEdits(child, tree, uses, matchScopes,
                flaggedArmLocations, symbols, functions, conversions, analysis, edits, ref applied);
    }

    /// <summary>Removes the <c>let</c> statement, with its line when it is alone there, and puts its value in
    /// place of the match subject. False when a comment is on the statement's lines.</summary>
    private static bool TryPlanEdit(
        SyntaxTree tree,
        LetStatement letStmt,
        IdentifierExpr subjectId,
        out TextChange removeEdit,
        out TextChange replaceEdit)
    {
        removeEdit = default;
        replaceEdit = default;

        if (tree.FindNode(letStmt.Location, kind: SyntaxKind.LetStatement) is not { } let
            || let.ChildToken(TokenKind.Semicolon) is null
            || let.ChildToken(TokenKind.Equals) is not { } equals
            || let.ChildNodes().FirstOrDefault(n => n.Span.Start >= equals.Span.End) is not { } value)
            return false;

        var subjectOffset = tree.GetOffset(subjectId.Location);
        if (subjectOffset < 0
            || tree.FindToken(subjectOffset) is not { Kind: TokenKind.Identifier } subject
            || subject.Span.Start != subjectOffset
            || TrulicIdentifier.Canonicalize(subject.Text) != subjectId.Name)
            return false;

        // A comment on the statement's lines blocks the rewrite.
        if (SyntaxEdits.Remove(let) is not { } removal || removal.Span.End > subject.Span.Start)
            return false;

        removeEdit = removal;
        replaceEdit = SyntaxEdits.Replace(subject, value.ToString());
        return true;
    }
}
