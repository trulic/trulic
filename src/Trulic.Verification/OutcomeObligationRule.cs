using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Verification.Coverage;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using Obligation = Trulic.Compiler.Analysis.ObligationPolicy;

namespace Trulic.Verification;

public static class OutcomeObligationRule
{
    public sealed record Finding(int ModuleIndex, string Target, OutcomeKey? Key, CompilerDiagnostic Diagnostic)
    {
        public RowSuggestion.Suggested? Row { get; init; }
    }

    public static IReadOnlyList<Finding> Check(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<FunctionCoverage> coverage,
        bool suggest = false,
        Func<IReadOnlyDictionary<string, IReadOnlyList<OutcomeKey>>, IReadOnlyDictionary<(string Target, OutcomeKey Key), RowSuggestion.Suggested>>? rows = null,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null,
        CallerContext? callerContext = null,
        System.Threading.CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(coverage);
        var byTarget = new Dictionary<string, FunctionCoverage>(StringComparer.Ordinal);
        foreach (var fn in coverage)
            byTarget.TryAdd(fn.Target, fn);

        var rejections = PrivateRejectionObligations(modules, coverage, config);
        var findings = new List<Finding>();
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            var functions = CheckOwners.Of(module)
                .GroupBy(owner => owner.Target, StringComparer.Ordinal)
                .Where(g => g.Count() == 1)
                .Select(g => g.Single())
                .Where(owner => owner.Evaluates);
            foreach (var fn in functions)
            {
                var target = fn.Target;
                if (!byTarget.TryGetValue(target, out var covered)) continue;
                if (rejections.TryGetValue(target, out var rejectionObligations))
                    foreach (var missing in rejectionObligations.Missing)
                        findings.Add(new Finding(i, target, null, new CompilerDiagnostic(
                            DiagnosticCodes.MissingRejectionVerification,
                            $"Rejection '{missing}' is used in function '{fn.Name}' but has no verification",
                            DiagnosticSeverity.Error, fn.Location)
                        {
                            Help = rejectionObligations.MissingHelp?.GetValueOrDefault(missing),
                        }));
                var untaken = covered.Outcomes
                    .Where(o => o.RequiresEvidence && o.Evidence != CoverageEvidence.Dead && !o.MeetsObligation)
                    .Select(o => o.Key)
                    .Distinct()
                    .OrderBy(k => k.Line).ThenBy(k => k.Column).ThenBy(k => k.Kind).ThenBy(k => k.OutcomeId)
                    .ToList();
                switch (Obligation.ObligationPolicyFunctions.JudgeRun(untaken.Count))
                {
                    case Obligation.HappyPathObligation.Variants.UntakenOutcomes:
                        var decisions = Decisions.Of(fn);
                        foreach (var key in untaken)
                        {
                            var (what, at) = decisions.Describe(key) is { } described
                                ? ($"{described.What} (line {described.At.Line})", described.At)
                                : ($"outcome {key.OutcomeId} of the decision at {key.Line}:{key.Column}", new SourceLocation(key.Line, key.Column));
                            findings.Add(new Finding(i, target, key, Untaken(fn, what, at)));
                        }
                        break;
                }
            }
        }
        foreach (var (i, target, _) in TransitionOwners.TargetsByModule(modules))
            if (byTarget.TryGetValue(target, out var covered))
                foreach (var outcome in covered.UnmetObligations().DistinctBy(o => o.Key)
                    .OrderBy(o => o.Key.Line).ThenBy(o => o.Key.Column).ThenBy(o => o.Key.Kind).ThenBy(o => o.Key.OutcomeId))
                {
                    var key = outcome.Key;
                    findings.Add(new Finding(i, target, key, new CompilerDiagnostic(
                        DiagnosticCodes.UntakenOutcome,
                        $"{target}: {key.Kind} outcome {key.OutcomeId} is reached by no verify row",
                        DiagnosticSeverity.Error, new SourceLocation(key.Line, key.Column))));
                }
        if (callerContext is not null)
        {
            findings = [.. findings.Select(f => f.Key is { } key
                ? f with { Diagnostic = f.Diagnostic with { Message = f.Diagnostic.Message + callerContext.Sentence(f.Target, key) } }
                : f)];
        }
        if (!suggest) return findings;

        var asked = findings
            .Where(f => f.Key is not null)
            .GroupBy(f => f.Target, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<OutcomeKey>)[.. g.Select(f => f.Key!.Value)], StringComparer.Ordinal);
        var suggested = rows is null ? RowSuggestion.Rows(modules, asked, cancellationToken) : rows(asked);
        return [.. findings.Select(f =>
        {
            if (f.Key is not { } key) return f;
            var row = suggested.GetValueOrDefault((f.Target, key));
            var loss = (suggested as RowSuggestion.RowBatch)?.OperationalLosses.GetValueOrDefault(f.Target);
            return f with
            {
                Row = row,
                Diagnostic = f.Diagnostic with
                {
                    Message = $"{f.Diagnostic.Message}. {RowSuggestion.Sentence(row)}" + (loss is null ? "" : $"; outcome analysis could not complete: {loss}"),
                    SuggestedRow = row is null ? null : new SuggestedVerifyRow(CheckOwners.LocalTarget(f.Target), row.Row),
                },
            };
        })];
    }

    internal static IReadOnlyDictionary<string, FunctionObligations> PrivateRejectionObligations(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<FunctionCoverage> coverage,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(coverage);
        var byTarget = coverage.GroupBy(f => f.Target, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var measured = new Dictionary<string, FunctionObligations>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var functions = module.Declarations.OfType<FunctionDecl>()
                .GroupBy(f => module.Name + "." + f.Name, StringComparer.Ordinal).Where(g => g.Count() == 1).Select(g => g.Single())
                .Where(f => f.Body is not null && f.Visibility == Visibility.Private && f.Rejects is not null
                    && byTarget.ContainsKey($"{module.Name}.{f.Name}")).ToList();
            if (functions.Count == 0) continue;
            var analysis = ModuleAnalysis.Build(module, modules);
            var conversions = TemporalRejectionSites.Collect(module, analysis).ByNode;
            var own = ContractValidator.ObligationsOf(module, analysis, conversions)
                .GroupBy(o => o.Function, StringComparer.Ordinal).Where(g => g.Count() == 1)
                .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
            foreach (var function in functions)
            {
                var covered = byTarget[$"{module.Name}.{function.Name}"];
                var required = ContractValidator.RejectionsRequiringEvidence(function, analysis, conversions)
                    .OrderBy(kind => kind.Spelling, StringComparer.Ordinal).ToList();
                var missing = new List<string>();
                foreach (var kind in required)
                {
                    var runtimeType = RuntimeRejectionType(kind, modules, config);
                    if (!covered.Runs.Any(run => HasRejectionEvidence(run.Row, covered.Target, runtimeType)))
                        missing.Add(kind.Spelling);
                }
                measured[covered.Target] = own[function.Name] with
                {
                    Rejections = required.Select(kind => kind.Spelling).ToList(), Missing = missing,
                    MissingHelp = missing
                        .Select(kind => (Kind: kind, Help: ContractValidator.MissingRejectionHelp(function, kind, analysis, conversions)))
                        .Where(entry => entry.Help is not null)
                        .ToDictionary(entry => entry.Kind, entry => entry.Help!, StringComparer.Ordinal),
                };
            }
        }
        return measured;
    }

    internal static string RuntimeRejectionType(RejectionKind kind, IReadOnlyList<ModuleDecl> modules,
        Trulic.Compiler.Config.TrulicProjectConfig? config)
    {
        var declaring = modules.FirstOrDefault(m => m.Name == kind.Group.DeclaringModule);
        var ns = declaring is null ? "Trulic.Runtime" : EmitNamespaceResolver.Resolve(declaring, config);
        return $"{ns}.{kind.Group.Name}+Variants+{kind.Variant.Name}";
    }

    internal static bool HasRejectionEvidence(VerificationResult row, string target, string runtimeType)
    {
        if (row.State != VerificationState.Verified) return false;
        var credited = TrulicCoverage.SubjectCalls(row);
        var calls = row.Calls ?? [];
        for (var i = 0; i < calls.Count; i++)
            if (credited[i] && calls[i].Function == target
                && calls[i].Exit == Trulic.Runtime.Internal.Verification.CallExit.Rejected
                && calls[i].RejectionType == runtimeType)
                return true;
        return false;
    }

    private static CompilerDiagnostic Untaken(CheckOwner fn, string what, SourceLocation at) =>
        new(DiagnosticCodes.UntakenOutcome,
            $"{fn.Name}: {what} is reached by no verify row",
            DiagnosticSeverity.Error,
            at)
        {
            Help = $"add a verify row whose path takes it, or a `verify … forall` claim that reaches it; "
                + "a row of a function that calls `" + fn.Name + "` counts too",
        };

    private sealed class Decisions
    {
        private readonly Dictionary<(SourceLocation, BranchSiteKind), AstNode> _at = new();

        public static Decisions Of(CheckOwner fn)
        {
            var decisions = new Decisions();
            foreach (var check in fn.Checks)
            {
                decisions._at.TryAdd((check.Condition.Location, BranchSiteKind.Check), check.Condition);
                decisions.Visit(check.Condition);
            }
            if (fn.Body is not null) decisions.Visit(fn.Body);
            return decisions;
        }

        private void Visit(AstNode node)
        {
            switch (node)
            {
                case IfStatement or IfExpr:
                    _at.TryAdd((node.Location, BranchSiteKind.If), node);
                    var condition = node is IfStatement s ? s.Condition : ((IfExpr)node).Condition;
                    if (condition is BinaryExpr { Operator: "&&" or "||" })
                        _at.TryAdd((condition.Location, BranchSiteKind.Condition), condition);
                    break;
                case MatchExpr match:
                    _at.TryAdd((match.Location, BranchSiteKind.Match), match);
                    foreach (var arm in match.Arms)
                        if (arm.Guard is { } guard)
                            _at.TryAdd((guard.Location, BranchSiteKind.Guard), guard);
                    break;
                case TableExpr table:
                    _at.TryAdd((table.Location, BranchSiteKind.Table), table);
                    break;
            }
            foreach (var child in AstWalk.EvaluatedChildren(node))
                Visit(child);
        }

        public (string What, SourceLocation At)? Describe(OutcomeKey key)
        {
            if (!_at.TryGetValue((new SourceLocation(key.Line, key.Column), key.Kind), out var node))
                return null;
            switch (node)
            {
                case IfStatement s when key.Kind == BranchSiteKind.If:
                    var condition = Condition(s.Condition);
                    return key.OutcomeId switch
                    {
                        1 => ($"then branch of {condition}", s.ThenBlock.Location),
                        _ when s.ElseBlock is { } e => ($"else branch of {condition}", e.Location),
                        _ => ($"the false side of {condition}", s.Location),
                    };
                case IfExpr e when key.Kind == BranchSiteKind.If:
                    var expression = Condition(e.Condition);
                    return key.OutcomeId == 1
                        ? ($"then branch of {expression}", e.ThenBranch.Location)
                        : ($"else branch of {expression}", e.ElseBranch.Location);
                case MatchExpr match when key.Kind == BranchSiteKind.Match && key.OutcomeId >= 0 && key.OutcomeId < match.Arms.Count:
                    var arm = match.Arms[key.OutcomeId];
                    return ($"arm `{Formatter.FormatMatchArm(AstFragmentText.MatchArm(arm))}`", arm.Location);
                case TableExpr table when key.Kind == BranchSiteKind.Table && key.OutcomeId >= 0 && key.OutcomeId < table.Rows.Count:
                    var row = table.Rows[key.OutcomeId];
                    return ($"table row `{Formatter.FormatTableRow(AstFragmentText.TableRow(row))}`", row.Location);
                case AstNode guard when key.Kind is BranchSiteKind.Guard or BranchSiteKind.Condition or BranchSiteKind.Check:
                    var leaves = GuardLeaves.Of(guard);
                    if (key.OutcomeId / 2 >= leaves.Count) return null;
                    var leaf = leaves[key.OutcomeId / 2];
                    var side = key.OutcomeId % 2 == 0 ? "false" : "true";
                    return ($"the {side} side of {(key.Kind == BranchSiteKind.Guard ? "guard" : key.Kind == BranchSiteKind.Check ? "check" : "condition")} `{FormatExpr(leaf)}`", leaf.Location);
                default:
                    return null;
            }
        }

        private static string Condition(AstNode condition) => $"`if ({FormatExpr(condition)})`";

        private static string FormatExpr(AstNode node)
        {
            if (IsSimpleScalarExpr(node))
            {
                var spelled = TrulicExpressionFormatter.Format(node);
                if (spelled.Length <= 80)
                    return spelled;
            }
            return Formatter.FormatExpression(AstFragmentText.Expression(node));
        }

        private static bool IsSimpleScalarExpr(AstNode node) => node switch
        {
            IdentifierExpr or ItExpr => true,
            LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal or LiteralKind.Boolean } => true,
            UnaryExpr { Operator: "!" or "-" } unary => IsSimpleScalarExpr(unary.Operand)
                && unary.Operand is not (BinaryExpr or UnaryExpr),
            BinaryExpr binary => IsSimpleScalarExpr(binary.Left) && IsSimpleScalarExpr(binary.Right)
                && (binary.Right is not BinaryExpr right || BinaryPrec(right.Operator) > BinaryPrec(binary.Operator)),
            _ => false,
        };

        private static int BinaryPrec(string op) => op switch
        {
            "||" => 1,
            "&&" => 2,
            "==" or "!=" => 3,
            "<" or "<=" or ">" or ">=" => 4,
            "+" or "-" => 5,
            "*" or "/" or "%" => 6,
            _ => 0,
        };
    }
}
