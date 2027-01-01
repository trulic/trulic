using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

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
        ProjectBoundaries? projects = null,
        AnalysisResult? precomputedAnalysis = null)
    {
        if (sources is null) throw new ArgumentNullException(nameof(sources));
        var unchanged = sources.Select(s => new RewriteResult(s, 0)).ToList();
        var parsed = new SourceModule[sources.Count];
        var trees = new SyntaxTree[sources.Count];
        var hasCandidate = new bool[sources.Count];
        var anyCandidate = false;
        for (var i = 0; i < sources.Count; i++)
        {
            var (sourceModule, _, tree) = SourceModule.TryParseWithTree(sources[i]);
            if (sourceModule is null)
                return unchanged;
            parsed[i] = sourceModule;
            trees[i] = tree;
            if (HasCandidate(tree))
            {
                hasCandidate[i] = true;
                anyCandidate = true;
            }
        }
        if (!anyCandidate)
            return unchanged;

        var analysisResult = precomputedAnalysis ?? SemanticAnalyzer.Analyze(parsed.Select(m => m.Module).ToList(), config, paths, configDirectory, projects);
        if (analysisResult.Analyses is null)
            return unchanged;
        var boundModules = analysisResult.Hir;

        var results = new List<RewriteResult>(sources.Count);
        for (var i = 0; i < sources.Count; i++)
        {
            if (!hasCandidate[i] || i >= boundModules.Count)
            {
                results.Add(unchanged[i]);
                continue;
            }
            results.Add(RewriteOne(sources[i], trees[i], boundModules[i]));
        }
        return results;
    }

    private static bool HasCandidate(SyntaxTree tree) =>
        ModuleSyntax.Of(tree)?.Declarations.OfType<FunctionDeclarationSyntax>()
            .Any(f => f.Body is not null && BlockHasCandidate(f.Body)) == true;

    private static bool BlockHasCandidate(SyntaxView view)
    {
        if (view is BlockSyntax block)
        {
            var statements = block.Statements;
            for (var i = 0; i < statements.Count - 1; i++)
            {
                if (statements[i] is LetStatementSyntax { TypeAnnotation: null, Value: CallExpressionSyntax }
                    && TopMatchOf(statements[i + 1]) is { IsFold: false, Subject: NameExpressionSyntax })
                    return true;
            }
        }
        foreach (var child in SyntaxWalk.Children(view))
            if (BlockHasCandidate(child))
                return true;
        return false;
    }

    private static MatchExpressionSyntax? TopMatchOf(SyntaxView view) => view switch
    {
        ReturnStatementSyntax { Value: MatchExpressionSyntax match } => match,
        LetStatementSyntax { Value: MatchExpressionSyntax match } => match,
        ExpressionStatementSyntax { Expression: MatchExpressionSyntax match } => match,
        MatchExpressionSyntax match => match,
        _ => null,
    };

    private static BoundMatch? TopMatchOf(BoundNode node) => node switch
    {
        BoundReturn ret => HirBinder.Unwrap(ret.Value) as BoundMatch,
        BoundLet let => HirBinder.Unwrap(let.Value) as BoundMatch,
        BoundExpressionStatement expr => HirBinder.Unwrap(expr.Expression) as BoundMatch,
        BoundExpr expr => HirBinder.Unwrap(expr) as BoundMatch,
        _ => null,
    };

    private static RewriteResult RewriteOne(string source, SyntaxTree tree, BoundModule hir)
    {
        var plans = Plans(tree, hir);
        var edits = plans.SelectMany(plan => plan.Changes).ToList();
        return plans.Count == 0 || TextChange.Overlap(edits)
            ? new RewriteResult(source, 0)
            : new RewriteResult(TextChange.Apply(source, edits), plans.Count);
    }

    /// <param name="Arms">Where the diagnostics report the arms that name a rejection.</param>
    internal sealed record Plan(IReadOnlyList<SourceLocation> Arms, IReadOnlyList<TextChange> Changes);

    internal static IReadOnlyList<Plan> Plans(SyntaxTree tree, BoundModule hir)
    {
        var analysis = hir.Analysis;
        var symbols = SymbolTable.ForModule(hir.Syntax, analysis.ModuleLookup);
        var flaggedArmLocations = new HashSet<SourceLocation>(
            ForeignVariantPatternAnalyzer.Analyze(hir, symbols)
                .Where(d => d.Code is DiagnosticCodes.ForeignUnionVariantPattern
                    or DiagnosticCodes.QualifiedPatternOverNonUnion)
                .Select(d => d.Location));
        if (flaggedArmLocations.Count == 0)
            return [];

        var functions = RejectionSites.IndexModuleFunctions(hir.Syntax);
        var conversions = TemporalRejectionSites.Collect(analysis.Module, analysis).ByNode;

        var plans = new List<Plan>();
        foreach (var func in hir.DeclarationsOf<BoundFunctionDecl>())
        {
            if (func.Body is null) continue;
            var uses = new Dictionary<SourceLocation, int>();
            CountLetReads(func.Body, uses);

            CollectBlockEdits(func.Body, hir, tree, uses,
                flaggedArmLocations, symbols, functions, conversions, analysis, plans);
        }
        return plans;
    }

    private static void CountLetReads(BoundNode root, Dictionary<SourceLocation, int> uses)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(root))
        {
            var local = node switch
            {
                BoundLocalReference { Symbol: BoundLocalSymbol s } => s,
                BoundPath { Head: BoundLocalSymbol s } => s,
                _ => null,
            };
            if (local is not null)
            {
                var loc = local.Declaration.Location;
                uses[loc] = uses.TryGetValue(loc, out var count) ? count + 1 : 1;
            }
        }
    }

    private static void CollectBlockEdits(
        BoundBlock body,
        BoundModule hir,
        SyntaxTree tree,
        Dictionary<SourceLocation, int> uses,
        HashSet<SourceLocation> flaggedArmLocations,
        SymbolTable symbols,
        Dictionary<string, FunctionDeclarationSyntax> functions,
        IReadOnlyDictionary<CallExpressionSyntax, TemporalMembers.Member> conversions,
        ModuleAnalysis analysis,
        List<Plan> plans)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(body))
        {
            if (node is not BoundBlock block)
                continue;
            var count = block.Statements.Length + (block.Result is null ? 0 : 1);
            for (var i = 0; i < count - 1; i++)
            {
                var current = block.Statements[i];
                var next = i + 1 < block.Statements.Length ? (BoundNode)block.Statements[i + 1] : block.Result!;
                if (current is not BoundLet { Annotation: null } letStmt
                    || HirBinder.Unwrap(letStmt.Value) is not BoundCall)
                    continue;
                if (!uses.TryGetValue(letStmt.Location, out var useCount) || useCount != 1)
                    continue;
                if (TopMatchOf(next) is not { } match
                    || HirBinder.Unwrap(match.Subject) is not BoundLocalReference { Symbol: BoundLocalSymbol subjectLocal } subjectRef)
                    continue;
                if (match.IsFold || match.Handled is not null)
                    continue;
                if (subjectLocal.Declaration.Location != letStmt.Location)
                    continue;
                if (hir.ScopeAt(match) is not { } boundScope)
                    continue;
                var scope = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var entry in boundScope.TypeSpellings)
                    scope[entry.Key] = entry.Value;
                var origin = ForeignVariantPatternAnalyzer.LetRejectionOriginOf(
                    subjectRef, scope, symbols, functions, conversions, analysis);
                if (origin is null || origin.Binding.Location != letStmt.Location || !origin.HasHandlingForm)
                    continue;
                var arms = match.Arms.Where(arm => origin.MatchesPattern(arm.Pattern, analysis))
                    .SelectMany(arm => new[] { arm.Pattern.Location, arm.Pattern.Case.Location })
                    .Where(flaggedArmLocations.Contains)
                    .Distinct()
                    .ToList();
                if (arms.Count == 0)
                    continue;

                if (!TryPlanEdit(tree, letStmt.Location, subjectRef.Location, subjectRef.Name, out var removeEdit, out var replaceEdit))
                    continue;

                plans.Add(new Plan(arms, [removeEdit, replaceEdit]));
            }
        }
    }

    /// <summary>Removes the <c>let</c> statement, with its line when it is alone there, and puts its value in
    /// place of the match subject. False when a comment is on the statement's lines.</summary>
    private static bool TryPlanEdit(
        SyntaxTree tree,
        SourceLocation letLocation,
        SourceLocation subjectLocation,
        string subjectName,
        out TextChange removeEdit,
        out TextChange replaceEdit)
    {
        removeEdit = default;
        replaceEdit = default;

        if (tree.FindNode(letLocation, kind: SyntaxKind.LetStatement) is not { } let
            || let.ChildToken(TokenKind.Equals) is not { } equals
            || let.ChildNodes().FirstOrDefault(n => n.Span.Start >= equals.Span.End) is not { } value)
            return false;

        if (tree.FindToken(subjectLocation) is not { Kind: TokenKind.Identifier } subject
            || TrulicIdentifier.Canonicalize(subject.Text) != subjectName)
            return false;

        // A comment on the statement's lines blocks the rewrite.
        if (SyntaxEdits.Remove(let) is not { } removal || removal.Span.End > subject.Span.Start)
            return false;

        removeEdit = removal;
        replaceEdit = SyntaxEdits.Replace(subject, value.ToString());
        return true;
    }
}
