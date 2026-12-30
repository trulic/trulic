using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Verification.Coverage;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using Obligation = Trulic.Compiler.Analysis.ObligationPolicy;

namespace Trulic.Verification;

public static class OutcomeObligationRule
{
    public sealed record Finding(int ModuleIndex, string Target, OutcomeKey? Key, CompilerDiagnostic Diagnostic)
    {
        internal bool Reached { get; init; }
        public RowSuggestion.Suggested? Row { get; init; }
    }

    public static IReadOnlyList<Finding> Check(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<FunctionCoverage> coverage,
        bool suggest = false,
        Func<IReadOnlyDictionary<string, IReadOnlyList<OutcomeKey>>, IReadOnlyDictionary<(string Target, OutcomeKey Key), RowSuggestion.Suggested>>? rows = null,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null,
        CallerContext? callerContext = null,
        System.Threading.CancellationToken cancellationToken = default) =>
        Check(modules, coverage, suggest, rows, config, callerContext, preboundModules: null, cancellationToken);

    internal static IReadOnlyList<Finding> Check(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<FunctionCoverage> coverage,
        bool suggest,
        Func<IReadOnlyDictionary<string, IReadOnlyList<OutcomeKey>>, IReadOnlyDictionary<(string Target, OutcomeKey Key), RowSuggestion.Suggested>>? rows,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        CallerContext? callerContext,
        IReadOnlyList<BoundModule>? preboundModules,
        System.Threading.CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(coverage);
        var byTarget = new Dictionary<string, FunctionCoverage>(coverage.Count, StringComparer.Ordinal);
        var coveredModules = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fn in coverage)
        {
            byTarget.TryAdd(fn.Target, fn);
            coveredModules.Add(fn.ModuleName);
        }

        if (byTarget.Count == 0)
            return [];

        var boundModules = HirBinder.ReuseOrBind(modules, preboundModules);
        DocDiagnosticRedaction? redaction = null;
        Finding Missing(int index, string target, OutcomeCoverage outcome, string description, SourceLocation at, string? help = null)
        {
            redaction ??= DocDiagnosticRedaction.ForBoundModules(boundModules);
            if (redaction.ProtectsImplementation(target))
                description = $"{CheckOwners.LocalTarget(target)}: this outcome";
            var failed = outcome.FailedRows.Count == 0 ? null : outcome.FailedRows[0];
            string message;
            if (failed is null)
                message = $"{description} is reached by no verify row";
            else
            {
                if (redaction.ProtectsResult(modules[index].Name, at, description, null, null))
                    description = $"{CheckOwners.LocalTarget(CheckOwners.DeclarationTarget(target))}: this outcome";
                var example = redaction.ProtectsImplementation(failed.TargetFunction)
                    ? "A protected example" : FailedExample.Label(boundModules, failed);
                message = $"{description} needs passing evidence. {example} at {failed.Line}:{failed.Column} reached it and failed.";
            }
            return new Finding(index, target, outcome.Key,
                new CompilerDiagnostic(DiagnosticCodes.UntakenOutcome, message, DiagnosticSeverity.Error, at)
                {
                    Help = failed is null ? help : null,
                }) { Reached = failed is not null };
        }

        var rejections = PrivateRejectionObligations(modules, coverage, config, boundModules);
        var findings = new List<Finding>();
        for (var i = 0; i < modules.Count; i++)
        {
            if (!coveredModules.Contains(modules[i].Name)) continue;
            var module = boundModules[i];
            var owners = BoundCheckOwner.Of(module);
            var targetCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var ownerList = new List<BoundCheckOwner>();
            foreach (var owner in owners)
            {
                ownerList.Add(owner);
                targetCounts[owner.Target] = targetCounts.TryGetValue(owner.Target, out var c) ? c + 1 : 1;
            }
            foreach (var fn in ownerList)
            {
                if (!fn.Evaluates || targetCounts[fn.Target] != 1) continue;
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
                var untaken = CollectUntakenOutcomes(covered);
                switch (Obligation.ObligationPolicyFunctions.JudgeRun(untaken.Count))
                {
                    case Obligation.HappyPathObligation.Variants.UntakenOutcomes:
                        var decisions = Decisions.Of(fn, module, redaction ??= DocDiagnosticRedaction.ForBoundModules(boundModules));
                        foreach (var outcome in untaken)
                        {
                            var key = outcome.Key;
                            var (what, at) = decisions.Describe(key) is { } described
                                ? ($"{described.What} (line {described.At.Line})", described.At)
                                : ($"outcome {key.OutcomeId} of the decision at {key.Line}:{key.Column}", new SourceLocation(key.Line, key.Column));
                            findings.Add(Missing(i, target, outcome, $"{fn.Name}: {what}", at,
                                "add a verify row whose path takes it, or a `verify … forall` claim that reaches it; "
                                + $"a row of a function that calls `{fn.Name}` counts too"));
                        }
                        break;
                }
            }
        }
        for (var i = 0; i < modules.Count; i++)
        {
            if (!coveredModules.Contains(modules[i].Name)) continue;
            foreach (var owner in BoundTransitionOwner.Of(boundModules[i]))
            {
                var target = owner.Target;
                if (byTarget.TryGetValue(target, out var covered))
                    foreach (var outcome in covered.UnmetObligations().DistinctBy(o => o.Key)
                        .OrderBy(o => o.Key.Line).ThenBy(o => o.Key.Column).ThenBy(o => o.Key.Kind).ThenBy(o => o.Key.OutcomeId))
                    {
                        var key = outcome.Key;
                        findings.Add(Missing(i, target, outcome, $"{target}: {key.Kind} outcome {key.OutcomeId}",
                            new SourceLocation(key.Line, key.Column)));
                    }
            }
        }
        if (callerContext is not null)
        {
            findings = [.. findings.Select(f => !f.Reached && f.Key is { } key
                ? f with { Diagnostic = f.Diagnostic with { Message = f.Diagnostic.Message + callerContext.Sentence(f.Target, key) } }
                : f)];
        }
        if (!suggest) return findings;

        var asked = findings
            .Where(f => !f.Reached && f.Key is not null)
            .GroupBy(f => f.Target, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<OutcomeKey>)[.. g.Select(f => f.Key!.Value)], StringComparer.Ordinal);
        var suggested = rows is null ? RowSuggestion.Rows(modules, asked, cancellationToken) : rows(asked);
        return [.. findings.Select(f =>
        {
            if (f.Reached || f.Key is not { } key) return f;
            var row = suggested.GetValueOrDefault((f.Target, key));
            // The rule withholds a row on each read, so a row from a cache follows the protection of the current source.
            if (row is not null && (redaction ??= DocDiagnosticRedaction.ForBoundModules(boundModules))
                    .ProtectsEvidenceAt(modules[f.ModuleIndex].Name, f.Diagnostic.Location, generated: true))
                row = row.Withhold();
            var loss = (suggested as RowSuggestion.RowBatch)?.OperationalLosses.GetValueOrDefault(f.Target);
            return f with
            {
                Row = row,
                Diagnostic = f.Diagnostic with
                {
                    Message = $"{f.Diagnostic.Message}. {RowSuggestion.Sentence(row)}" + (loss is null ? "" : $"; outcome analysis could not complete: {loss}"),
                    SuggestedRow = row?.Written is { } written ? new SuggestedVerifyRow(CheckOwners.LocalTarget(f.Target), written) : null,
                },
            };
        })];
    }

    internal static IReadOnlyDictionary<string, FunctionObligations> PrivateRejectionObligations(
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<FunctionCoverage> coverage,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null,
        IReadOnlyList<BoundModule>? boundModules = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(coverage);
        var byTarget = new Dictionary<string, FunctionCoverage>(coverage.Count, StringComparer.Ordinal);
        var coveredModules = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fn in coverage)
        {
            byTarget.TryAdd(fn.Target, fn);
            coveredModules.Add(fn.ModuleName);
        }
        var measured = new Dictionary<string, FunctionObligations>(StringComparer.Ordinal);
        if (byTarget.Count == 0) return measured;
        var hirModules = boundModules ?? HirBinder.Bind(modules);
        for (var i = 0; i < modules.Count; i++)
        {
            if (!coveredModules.Contains(modules[i].Name)) continue;
            var hir = hirModules[i];
            var hasPrivateRejecting = false;
            foreach (var decl in hir.Declarations)
            {
                if (decl is BoundFunctionDecl f && f.Body is not null && f.Visibility == Visibility.Private && f.Rejects.Length > 0)
                {
                    hasPrivateRejecting = true;
                    break;
                }
            }
            if (!hasPrivateRejecting) continue;
            var functions = hir.DeclarationsOf<BoundFunctionDecl>()
                .GroupBy(f => hir.Name + "." + f.Name, StringComparer.Ordinal).Where(g => g.Count() == 1).Select(g => g.Single())
                .Where(f => f.Body is not null && f.Visibility == Visibility.Private && f.Rejects.Length > 0
                    && byTarget.ContainsKey($"{hir.Name}.{f.Name}")).ToList();
            if (functions.Count == 0) continue;
            var analysis = hir.Analysis;
            var conversions = TemporalRejectionSites.Collect(hir.Syntax, analysis).ByNode;
            var own = ContractValidator.ObligationsOf(hir, conversions)
                .GroupBy(o => o.Function, StringComparer.Ordinal).Where(g => g.Count() == 1)
                .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
            foreach (var function in functions)
            {
                var covered = byTarget[$"{hir.Name}.{function.Name}"];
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

    internal static string RuntimeRejectionType(RejectionKind kind, IReadOnlyList<ParsedModule> modules,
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

    private static List<OutcomeCoverage> CollectUntakenOutcomes(FunctionCoverage covered)
    {
        var untaken = new List<OutcomeCoverage>();
        HashSet<OutcomeKey>? seen = null;
        var lines = covered.Lines;
        for (var l = 0; l < lines.Count; l++)
        {
            var outcomes = lines[l].Outcomes;
            for (var o = 0; o < outcomes.Count; o++)
            {
                var outcome = outcomes[o];
                if (!outcome.RequiresEvidence || outcome.Evidence == CoverageEvidence.Dead || outcome.MeetsObligation)
                    continue;
                seen ??= new HashSet<OutcomeKey>();
                if (seen.Add(outcome.Key))
                    untaken.Add(outcome);
            }
        }
        if (untaken.Count > 1)
        {
            untaken.Sort(static (a, b) =>
            {
                var c = a.Key.Line.CompareTo(b.Key.Line);
                if (c != 0) return c;
                c = a.Key.Column.CompareTo(b.Key.Column);
                if (c != 0) return c;
                c = a.Key.Kind.CompareTo(b.Key.Kind);
                return c != 0 ? c : a.Key.OutcomeId.CompareTo(b.Key.OutcomeId);
            });
        }
        return untaken;
    }

    /// <summary>The decisions of a rule as text, with <see cref="DocRedaction.Placeholder"/> for each part that the guide
    /// hides (<see cref="RuleDisclosure"/>).</summary>
    internal sealed class Decisions
    {
        private readonly HashSet<SyntaxNode>? _hidden;
        private readonly Dictionary<(SourceLocation, BranchSiteKind), BoundNode> _at = new();

        private Decisions(HashSet<SyntaxNode>? hidden) => _hidden = hidden;

        public static Decisions Of(BoundCheckOwner fn, BoundModule hir, DocDiagnosticRedaction redaction)
        {
            var decisions = new Decisions(redaction.HiddenInRule(hir, fn.Declaration));
            var scratch = new List<BoundNode>(32);
            foreach (var check in fn.Checks)
            {
                decisions._at.TryAdd((check.Condition.Location, BranchSiteKind.Check), check.Condition);
                decisions.Visit(check.Condition, scratch);
            }
            if (fn.Body is not null) decisions.Visit(fn.Body, scratch);
            return decisions;
        }

        private void Visit(BoundNode node, List<BoundNode> scratch)
        {
            var current = node is BoundExpr expr ? HirBinder.Unwrap(expr) : node;
            switch (current)
            {
                case BoundIf statement:
                    _at.TryAdd((statement.Location, BranchSiteKind.If), statement);
                    if (HirBinder.Unwrap(statement.Condition) is BoundBinary { Operator: "&&" or "||" })
                        _at.TryAdd((statement.Condition.Location, BranchSiteKind.Condition), statement.Condition);
                    break;
                case BoundConditional conditional:
                    _at.TryAdd((conditional.DecisionLocation, BranchSiteKind.If), conditional);
                    if (HirBinder.Unwrap(conditional.Condition) is BoundBinary { Operator: "&&" or "||" })
                        _at.TryAdd((conditional.Condition.Location, BranchSiteKind.Condition), conditional.Condition);
                    break;
                case BoundMatch match:
                    _at.TryAdd((match.Location, BranchSiteKind.Match), match);
                    foreach (var arm in match.Arms)
                        if (arm.Guard is { } guard)
                            _at.TryAdd((guard.Location, BranchSiteKind.Guard), guard);
                    break;
                case BoundTable table:
                    _at.TryAdd((table.Location, BranchSiteKind.Table), table);
                    break;
            }
            var start = scratch.Count;
            HirWalk.AppendEvaluatedChildren(current, scratch);
            var end = scratch.Count;
            for (var i = start; i < end; i++)
                Visit(scratch[i], scratch);
            scratch.RemoveRange(start, end - start);
        }

        public (string What, SourceLocation At)? Describe(OutcomeKey key)
        {
            if (!_at.TryGetValue((new SourceLocation(key.Line, key.Column), key.Kind), out var node))
                return null;
            switch (node)
            {
                case BoundIf s when key.Kind == BranchSiteKind.If:
                    var condition = Condition(s.Condition);
                    return key.OutcomeId switch
                    {
                        1 => ($"then branch of {condition}", s.Then.Location),
                        _ when s.Else is { } e => ($"else branch of {condition}", e.Location),
                        _ => ($"the false side of {condition}", s.Location),
                    };
                case BoundConditional e when key.Kind == BranchSiteKind.If:
                    var expression = $"`{FormatExpr(e.Condition)} ? …`";
                    return key.OutcomeId == 1
                        ? ($"then branch of {expression}", e.Then.Location)
                        : ($"else branch of {expression}", e.Else.Location);
                case BoundMatch match when key.Kind == BranchSiteKind.Match && key.OutcomeId >= 0 && key.OutcomeId < match.Arms.Length:
                    var arm = match.Arms[key.OutcomeId];
                    return ($"arm `{FormatMatchArm(arm)}`", arm.Location);
                case BoundTable table when key.Kind == BranchSiteKind.Table && key.OutcomeId >= 0 && key.OutcomeId < table.Rows.Length:
                    var row = table.Rows[key.OutcomeId];
                    return ($"table row `{FormatTableRow(row)}`", row.Location);
                case BoundExpr guard when key.Kind is BranchSiteKind.Guard or BranchSiteKind.Condition or BranchSiteKind.Check:
                    var leaves = GuardLeaves.Of(guard);
                    if (key.OutcomeId / 2 >= leaves.Count) return null;
                    var leaf = leaves[key.OutcomeId / 2];
                    var side = key.OutcomeId % 2 == 0 ? "false" : "true";
                    return ($"the {side} side of {(key.Kind == BranchSiteKind.Guard ? "guard" : key.Kind == BranchSiteKind.Check ? "check" : "condition")} `{FormatExpr(leaf)}`", leaf.Location);
                default:
                    return null;
            }
        }

        private string Condition(BoundExpr condition) => $"`if ({FormatExpr(condition)})`";

        private bool Hides(BoundNode node) => _hidden is not null && DocHiddenSource.Hides(_hidden, node.Syntax);

        private string FormatMatchArm(BoundMatchArm arm)
        {
            if (Hides(arm)) return DocRedaction.Placeholder;
            if (!arm.Synthesized && !ReferenceEquals(arm.Syntax, Synthesis.NoSyntax))
                return Formatter.FormatMatchArmNode(arm.Syntax, _hidden);
            var guard = arm.Guard is null ? "" : " when " + FormatExpr(arm.Guard);
            if (arm.Body is BoundBlock { Form: BoundBlockForm.Block })
                return $"{FormatPattern(arm.Pattern)}{guard} => {{ … }}";
            return Formatter.FormatMatchArm($"{FormatPattern(arm.Pattern)}{guard} => {FormatExpr(arm.Body)}");
        }

        private string FormatTableRow(BoundTableRow row)
        {
            if (Hides(row)) return DocRedaction.Placeholder;
            if (!row.Synthesized && !ReferenceEquals(row.Syntax, Synthesis.NoSyntax))
                return Formatter.FormatTableRowNode(row.Syntax, _hidden);
            return Formatter.FormatTableRow($"({string.Join(", ", row.Patterns.Select(FormatPattern))}) => {FormatExpr(row.Result)}");
        }

        private string FormatPattern(BoundPattern pattern)
        {
            if (!pattern.Synthesized && !ReferenceEquals(pattern.Syntax, Synthesis.NoSyntax))
                return Formatter.FormatPatternNode(pattern.Syntax, _hidden);
            return Formatter.FormatPattern(AstShape.Format(pattern));
        }

        private string FormatExpr(BoundExpr node)
        {
            if (_hidden is { Count: > 0 } && !node.Synthesized && !ReferenceEquals(node.Syntax, Synthesis.NoSyntax))
                return Hides(node) ? DocRedaction.Placeholder : DocBoundSpelling.Format(node, _hidden);
            if (IsSimpleScalarExpr(node))
            {
                var spelled = AstShape.Format(node);
                if (spelled.Length <= 80)
                    return spelled;
            }
            var unwrapped = HirBinder.Unwrap(node);
            if (!unwrapped.Synthesized && !ReferenceEquals(unwrapped.Syntax, Synthesis.NoSyntax))
                return Formatter.FormatExpressionNode(unwrapped.Syntax);
            return Formatter.FormatExpression(AstShape.Format(node));
        }

        private static bool IsSimpleScalarExpr(BoundExpr node) => HirBinder.Unwrap(node) switch
        {
            BoundReference { SelfObject: null } and not BoundFieldReference { WrittenWithSelf: true } or BoundIt => true,
            BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal or LiteralKind.Boolean } => true,
            BoundUnary { Operator: "!" or "-" } unary => IsSimpleScalarExpr(unary.Operand)
                && HirBinder.Unwrap(unary.Operand) is not (BoundBinary or BoundUnary),
            BoundBinary binary => IsSimpleScalarExpr(binary.Left) && IsSimpleScalarExpr(binary.Right)
                && (HirBinder.Unwrap(binary.Right) is not BoundBinary right || BinaryPrec(right.Operator) > BinaryPrec(binary.Operator)),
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
