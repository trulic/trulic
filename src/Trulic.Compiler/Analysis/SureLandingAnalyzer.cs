using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime;

namespace Trulic.Compiler.Analysis;

/// <summary>Sure landing failures (<c>TRULIC2173</c>): a constant that fails a check of the alias or the record it
/// lands in fails on every path. The <see cref="CoreJudge"/> decides each landing on the Core-IR evaluator.</summary>
internal static class SureLandingAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(BoundModule hir, CoreJudge? judge = null)
    {
        var analysis = hir.Analysis;
        judge ??= CoreJudge.For(analysis);
        var diagnostics = new List<Diagnostic>();
        var judged = new HashSet<BoundNode>(SameSyntax.Instance);
        var rebuiltJudged = new HashSet<BoundNode>(SameSyntax.Instance);
        var rowInputs = RowInputs(hir);
        HashSet<BoundNode>? hidden = null;
        Func<BoundExpr, bool>? flows = null;
        string? subject = null;
        foreach (var (root, aliases) in EmittedRoots(hir))
        {
            subject = rowInputs.TryGetValue(root, out var called) ? called : null;
            Walk(root, inComparison: false, aliases);
        }
        subject = null;
        foreach (var declaration in hir.TargetDeclarations)
            if (declaration is BoundRecordDecl recordDecl)
                JudgeDeclaration(recordDecl);
        return diagnostics;

        void JudgeDeclaration(BoundRecordDecl declaration)
        {
            if (declaration.Transitions is { } transitions)
            {
                foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
                    foreach (var arrow in ArrowsAndClauses(entry))
                        foreach (var rebuilt in LandingSites.RebuiltByArrow(
                                     arrow.Updates, declaration.Fields, analysis))
                            JudgeRebuilt(rebuilt, value => $"{Quoted(value)}, which `{entry.Name}`'s `with {{ … }}` rebuilds,");
            }
            if (declaration.Checked is not { Checks.Count: > 0 } record)
                return;
            var type = CoreJudge.TypeOf(declaration, hir);
            foreach (var example in declaration.Examples)
                JudgeFields(example, example.Location, example.Fields, record, type, () => $"example `{example.Name}`");
            if (declaration.Transitions is not { } block)
                return;
            if (block.InitRecord is { IsDefaultOrEmpty: false } seed)
                JudgeFields(seed[0], seed[0].Location, seed, record, type, () => "the `init { … }` seed");
            foreach (var entry in block.Entries.Concat(block.Handles.SelectMany(group => group.Facts)))
                foreach (var arrow in ArrowsAndClauses(entry))
                    if (arrow.Updates.Length > 0)
                        JudgeFields(arrow.Updates[0], arrow.Updates[0].Location, arrow.Updates, record, type,
                            () => $"`{entry.Name}`'s `with {{ … }}`");
        }

        void JudgeRebuilt(LandingSites.Rebuilt rebuilt, Func<BoundExpr, string> what)
        {
            var declaring = hir.Declaring(rebuilt.Declaring);
            if (declaring.Node(rebuilt.Record.Declaration) is not BoundRecordDecl recordDecl)
                return;
            JudgeFields(
                rebuilt.Value, rebuilt.Value.Location,
                FieldInitsOf(rebuilt.Value),
                rebuilt.Record, CoreJudge.TypeOf(recordDecl, declaring), () => what(rebuilt.Value));
        }

        void JudgeFields(
            BoundNode key, SourceLocation at, IReadOnlyList<BoundFieldInit> fields, CheckedType record, BoundType type, Func<string> what)
        {
            if (record.Checks.Count == 0 || judged.Contains(key))
                return;
            if (judge.Record(type, fields, hir) is not { Failed: { } failed })
                return;
            judged.Add(key);
            diagnostics.Add(RecordFailure(at, what(), failed));
        }

        string Unnamed() => subject is null ? "This value" : "This input";

        string Quoted(BoundExpr value) => Hides(value) ? Unnamed() : $"`{Excerpt(value)}`";

        // The text of a value shows each constant it gives a tagged parameter or field.
        bool Hides(BoundExpr value)
        {
            hidden ??= HiddenValues(hir);
            return hidden.Count > 0 && HirWalk.DescendantsAndSelf(value).Any(hidden.Contains);
        }

        bool Protects(BoundExpr value)
        {
            if (Hides(value))
                return true;
            flows ??= TaintAnalyzer.ProtectedResults.FlowInto(hir);
            return flows(value);
        }

        void Walk(BoundNode node, bool inComparison, bool aliases)
        {
            if (node is not BoundExpr expr)
            {
                foreach (var child in HirWalk.EvaluatedChildren(node))
                    Walk(child, inComparison: false, aliases);
                return;
            }

            var inner = HirBinder.Unwrap(expr);
            var handled = inner is BoundMatch handledMatch && IsHandledMatch(handledMatch, analysis);
            if (aliases && !inComparison && !handled)
            {
                for (var wrapper = expr; wrapper is BoundLanding or BoundConversion or BoundPresentRead;)
                {
                    if (wrapper is BoundLanding { ContainerElements: false } landing)
                        foreach (var target in landing.Aliases)
                            if (analysis.TypeDeclarationIn(target.Module, target.Alias)
                                is { Declaration: TypeAliasDeclarationSyntax alias, Module: var declaring })
                                Judge(inner, alias, declaring);
                    wrapper = wrapper switch
                    {
                        BoundLanding l => l.Operand,
                        BoundConversion c => c.Operand,
                        BoundPresentRead r => r.Operand,
                        _ => null!,
                    };
                }
            }
            if (aliases && !handled && inner is BoundCall call && AliasCalled(call, analysis) is { } called)
                Judge(call.Arguments[0], called.Alias, called.Declaring);
            switch (inner)
            {
                case BoundRecord construct when construct.Type is { } built
                    && RecordLandingOf(built, analysis) is { Checks.Count: > 0 } landing:
                    JudgeFields(construct, construct.Location, construct.Fields, landing, built, () => Quoted(construct));
                    break;
                case BoundWith with when HirBinder.Unwrap(with.Base).Type is { } copied
                    && RecordLandingOf(copied, analysis) is { Checks.Count: > 0 } landing:
                    JudgeFields(with, with.Location, FieldInitsOf(with), landing, copied, () => Quoted(with));
                    break;
            }
            if (inner is BoundWith rebuilding && rebuiltJudged.Add(rebuilding))
            {
                foreach (var rebuilt in LandingSites.RebuiltAt(rebuilding, analysis))
                    JudgeRebuilt(rebuilt, Quoted);
            }
            var elements = !handled
                && (inner is BoundBinary { Operator: "==" or "!=" } || (inComparison && TakesTheOtherSide(inner)));
            if (handled && inner is BoundMatch match && HirBinder.Unwrap(match.Subject) is BoundCall subject)
            {
                foreach (var argument in subject.Arguments)
                    Walk(argument, elements, aliases);
                foreach (var arm in match.Arms)
                {
                    if (arm.Guard is { } guard)
                        Walk(guard, elements, aliases);
                    Walk(arm.Body, elements, aliases);
                }
                return;
            }
            foreach (var child in HirWalk.EvaluatedChildren(inner))
                Walk(child, elements, aliases);
        }

        void Judge(BoundExpr landed, TypeAliasDeclarationSyntax alias, ParsedModule declaring)
        {
            if (alias.Checks.Count == 0)
                return;
            var declaringBound = hir.Declaring(declaring);
            if (declaringBound.Node(alias) is not BoundTypeAliasDecl boundAlias)
                return;
            foreach (var leaf in Leaves(landed))
            {
                if (judged.Contains(leaf) || judge.Alias(boundAlias, leaf, hir, declaringBound) is not { Failed: { } failed } judgement)
                    continue;
                judged.Add(leaf);
                var spelled = Protects(leaf) ? Unnamed() : null;
                diagnostics.Add(Failure(leaf, spelled, judgement.Constant, failed, subject));
            }
        }
    }

    private static IEnumerable<(BoundNode Root, bool Aliases)> EmittedRoots(BoundModule hir)
    {
        foreach (var root in hir.DeclarationTagArguments(emittedOnly: true))
            yield return (root, true);
        foreach (var declaration in hir.TargetDeclarations)
        {
            switch (declaration)
            {
                // The build computes a constant, and TRULIC2211 names no value of it.
                case BoundFunctionDecl { Synthesized: false } fn:
                    if (fn.Body is { } body)
                        yield return (body, true);
                    foreach (var check in fn.Checks)
                    {
                        yield return (check.Condition, true);
                        yield return (check.Rejects, true);
                    }
                    foreach (var root in VerifyInputRoots(fn.Verify, wholeRecord: false, boundary: false))
                        yield return root;
                    foreach (var root in ClaimRoots(fn.Forall, wholeRecord: false))
                        yield return root;
                    break;

                case BoundRecordDecl record:
                    foreach (var check in record.Checks)
                    {
                        yield return (check.Condition, true);
                        yield return (check.Rejects, true);
                    }
                    if (record.Transitions is { } recordTransitions)
                        foreach (var root in TransitionRoots(recordTransitions))
                            yield return root;
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return (field.Value, true);
                    break;

                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionRoots(unionTransitions))
                        yield return root;
                    break;

                case BoundTypeAliasDecl alias:
                    foreach (var check in alias.Checks)
                    {
                        yield return (check.Condition, true);
                        yield return (check.Rejects, true);
                    }
                    foreach (var root in VerifyInputRoots(alias.Verify, wholeRecord: false, boundary: true))
                        yield return root;
                    break;
            }
        }
    }

    private static IEnumerable<(BoundNode Root, bool Aliases)> TransitionRoots(BoundTransitions transitions)
    {
        if (transitions.InitRecord is { IsDefaultOrEmpty: false } initFields)
            foreach (var field in initFields)
                yield return (field.Value, true);

        foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
        {
            foreach (var arrow in ArrowsAndClauses(entry))
            {
                if (arrow.Guard is { } guard)
                    yield return (guard, true);
                foreach (var check in arrow.Checks)
                {
                    yield return (check.Condition, true);
                    yield return (check.Rejects, true);
                }
                if (!arrow.Inherited && arrow.Target is { } target)
                    yield return (target, true);
                foreach (var value in arrow.WrittenValues)
                    yield return (value, true);
            }
            if (entry.OtherwiseRejects is { } otherwise)
                yield return (otherwise, true);
        }

        foreach (var root in VerifyInputRoots(transitions.Verify, transitions.WholeRecord, boundary: false))
            yield return root;
        foreach (var root in ClaimRoots(transitions.Forall, transitions.WholeRecord))
            yield return root;
    }

    // A constant that never lands leaves the claim no input, so no run and no proof would show the mistake.
    private static IEnumerable<(BoundNode Root, bool Aliases)> ClaimRoots(ImmutableArray<BoundForall> claims, bool wholeRecord)
    {
        foreach (var claim in claims)
        {
            if (claim.Where is { } where)
                yield return (where, true);
            foreach (var row in claim.Rows)
                foreach (var root in row.Roots(wholeRecord))
                    yield return (root, true);
        }
    }

    /// <summary>The inputs of each row. An input lands where the row passes it before the subject runs, so it fails
    /// there whatever the row expects (ADR-0042). Only a row of an alias's own <paramref name="boundary"/> block
    /// can expect the rejection of its input.</summary>
    private static IEnumerable<(BoundNode Root, bool Aliases)> VerifyInputRoots(
        ImmutableArray<BoundVerify> blocks, bool wholeRecord, bool boundary)
    {
        foreach (var block in blocks)
        {
            foreach (var row in block.Rows)
            {
                var aliases = !boundary || row.Expectation.Rejects is null;
                var skipFromState = wholeRecord && row.HasFromState;
                for (var i = 0; i < row.Inputs.Length; i++)
                {
                    if (skipFromState && i == 1)
                        continue;
                    yield return (row.Inputs[i].Value, aliases);
                }
            }
        }
    }

    private static IEnumerable<BoundTransitionArrow> ArrowsAndClauses(BoundTransitionEntry entry)
    {
        foreach (var arrow in entry.Arrows)
            yield return arrow;
        if (entry.Clauses is { } clauses)
            yield return clauses;
    }

    private static IEnumerable<BoundExpr> Leaves(BoundExpr value)
    {
        var inner = HirBinder.Unwrap(value);
        switch (inner)
        {
            case BoundConditional conditional:
                foreach (var leaf in Leaves(conditional.Then)) yield return leaf;
                foreach (var leaf in Leaves(conditional.Else)) yield return leaf;
                yield break;
            case BoundMatch match:
                foreach (var arm in match.Arms)
                    foreach (var leaf in Leaves(arm.Body)) yield return leaf;
                yield break;
            case BoundTable table:
                foreach (var row in table.Rows)
                    foreach (var leaf in Leaves(row.Result)) yield return leaf;
                yield break;
            case BoundBlock block:
                if (block.Result is { } trailing)
                    foreach (var leaf in Leaves(trailing)) yield return leaf;
                yield break;
            default:
                yield return inner;
                yield break;
        }
    }

    private static (TypeAliasDeclarationSyntax Alias, ParsedModule Declaring)? AliasTarget(BoundCall call, ModuleAnalysis analysis)
    {
        if (call.Arguments.Length != 1 || call.Receiver is not null)
            return null;
        if (call.Target is BoundDeclarationSymbol declared
            && analysis.TypeDeclarationIn(declared.Module, declared.Name)
                is { Declaration: TypeAliasDeclarationSyntax alias, Module: var declaring })
            return (alias, declaring);
        return !call.Callee.Synthesized
            && SyntaxView.Of(call.Callee.Syntax) is { } calleeView
            && analysis.AliasCall(calleeView) is { } plan
            && analysis.DeclarationOf(plan.AliasType) is { Declaration: TypeAliasDeclarationSyntax called } declaration
                ? (called, declaration.Module)
                : null;
    }

    private static (TypeAliasDeclarationSyntax Alias, ParsedModule Declaring)? AliasCalled(BoundCall call, ModuleAnalysis analysis) =>
        AliasTarget(call, analysis) is { Alias.Checks.Count: > 0 } found ? found : null;

    private static bool IsHandledMatch(BoundMatch match, ModuleAnalysis analysis) =>
        HirBinder.Unwrap(match.Subject) is BoundCall subject
        && AliasTarget(subject, analysis) is { } found
        && AliasRejectionKinds.HandledOwners(found.Alias, found.Declaring, analysis) is not null;

    private static CheckedType? RecordLandingOf(BoundType built, ModuleAnalysis analysis) =>
        analysis.DeclarationOf(built) is { } declaration
            ? CheckedType.OfRecord(declaration.Declaration)
            : null;

    private static List<BoundFieldInit> FieldInitsOf(BoundWith with) =>
        [.. with.Updates.Select(HirBinder.Unwrap).OfType<BoundFieldInit>()];

    private static bool TakesTheOtherSide(BoundExpr node) =>
        node is BoundList or BoundSome
            || (node is BoundCall call && HirBinder.Unwrap(call.Callee) is BoundPath { Parts: ["List", "Repeat"] });

    /// <summary>Whether the build decides <paramref name="value"/>, bound in <paramref name="hir"/>, as it lands
    /// in <paramref name="type"/>: the landing passes or fails on every path, so the gate does not prove it.</summary>
    internal static bool Decides(BoundExpr value, CheckedType type, BoundModule hir)
    {
        var judge = CoreJudge.For(hir.Analysis);
        var inner = HirBinder.Unwrap(value);
        if (type.Alias is { } alias)
            return BoundDeclarationOf<BoundTypeAliasDecl>(alias.Node, hir) is { } foundAlias
                && judge.Alias(foundAlias.Decl, inner, hir, foundAlias.Owner) is not null;
        (IReadOnlyList<BoundFieldInit>? fields, BoundType? built) = inner switch
        {
            BoundRecord construct => ((IReadOnlyList<BoundFieldInit>?)construct.Fields, construct.Type),
            BoundWith with => ((IReadOnlyList<BoundFieldInit>?)FieldInitsOf(with), HirBinder.Unwrap(with.Base).Type),
            _ => ((IReadOnlyList<BoundFieldInit>?)null, (BoundType?)null),
        };
        if (fields is null)
            return false;
        if (built is not null)
            return judge.Record(built, fields, hir) is not null;
        return BoundDeclarationOf<BoundRecordDecl>(type.Declaration, hir) is { } foundRecord
            && judge.Record(foundRecord.Decl, fields, hir, foundRecord.Owner) is not null;
    }

    private static (T Decl, BoundModule Owner)? BoundDeclarationOf<T>(SyntaxNode declaration, BoundModule hir)
        where T : BoundDecl
    {
        if (hir.Node(declaration) is T local)
            return (local, hir);
        foreach (var candidate in hir.Analysis.BuiltOver)
        {
            if (ReferenceEquals(candidate, hir.Syntax))
                continue;
            if (VariantDomains.TryModuleSyntax(candidate) is { } syntax
                && syntax.Declarations.Any(d => ReferenceEquals(d.Node, declaration)))
            {
                var owner = hir.Declaring(candidate);
                if (owner.Node(declaration) is T foreign)
                    return (foreign, owner);
            }
        }
        if (!ReferenceEquals(hir.Analysis.Module, hir.Syntax)
            && VariantDomains.TryModuleSyntax(hir.Analysis.Module) is { } expandedSyntax
            && expandedSyntax.Declarations.Any(d => ReferenceEquals(d.Node, declaration)))
        {
            var owner = hir.Declaring(hir.Analysis.Module);
            if (owner.Node(declaration) is T expanded)
                return (expanded, owner);
        }
        return null;
    }

    /// <summary>A constant of <paramref name="alias"/>'s base that every check of the alias accepts, written as
    /// Trulic source; null when no candidate the checks' own numbers and texts suggest passes.</summary>
    internal static string? AcceptedConstant(BoundTypeAliasDecl alias, ModuleAnalysis analysis)
    {
        var judge = CoreJudge.For(analysis);
        var baseType = alias.Base.BaseTypeName(analysis);
        var numbers = new List<string>();
        var texts = new List<string>();
        foreach (var check in alias.Checks)
            Gather(check.Condition);
        IEnumerable<(string Written, object Value)> candidates = baseType switch
        {
            "Integer" => IntegerSeeds.Concat(numbers
                    .Select(n => long.TryParse(n, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l) ? (long?)l : null)
                    .OfType<long>()
                    .SelectMany(l => new[] { l, l + 1, l - 1 }))
                .Select(l => (l.ToString(CultureInfo.InvariantCulture), (object)l)),
            "Decimal" => DecimalSeeds.Concat(numbers
                    .Select(n => decimal.TryParse(n, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? (decimal?)d : null)
                    .OfType<decimal>()
                    .SelectMany(d => new[] { d, d + 0.01m, d - 0.01m, d + 1m, d - 1m }))
                .Select(d => (d.ToString(d == decimal.Truncate(d) ? "0.0" : "0.0###########################", CultureInfo.InvariantCulture), (object)d)),
            "Rational" => DecimalSeeds.Select(d => d.ToString("0.0", CultureInfo.InvariantCulture))
                .Concat(numbers)
                .Select(n => (n, (object)Rational.ParseExact(n))),
            "Boolean" => [("false", false), ("true", true)],
            "String" => texts.Prepend("")
                .Concat(numbers
                    .Select(n => int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : -1)
                    .Where(i => i is > 0 and <= 64)
                    .SelectMany(i => new[] { new string('a', i), new string('a', i + 1) }))
                .Where(text => !text.Any(char.IsSurrogate) && text.IndexOfAny(Unwritable) < 0)
                .Select(text => ($"\"{text}\"", (object)text)),
            _ => [],
        };
        var tried = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
            if (tried.Add(candidate.Written) && judge.Alias(alias, candidate.Value) is { Failed: null })
                return candidate.Written;
        return null;

        void Gather(BoundExpr node)
        {
            foreach (var current in HirWalk.DescendantsAndSelf(node))
            {
                if (current is BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal } number)
                    numbers.Add(number.Value.Replace("_", ""));
                else if (current is BoundUnary { Operator: "-" } unary
                    && HirBinder.Unwrap(unary.Operand) is BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal } negated)
                    numbers.Add("-" + negated.Value.Replace("_", ""));
                else if (current is BoundLiteral { Kind: LiteralKind.String } text)
                    texts.Add(text.Value);
            }
        }
    }

    private static readonly long[] IntegerSeeds = [0, 1, -1];
    private static readonly decimal[] DecimalSeeds = [0.0m, 1.0m, -1.0m];

    private static readonly char[] Unwritable = ['"', '\\', '\n', '\r', '\t', '{', '}'];

    /// <summary>The inputs of the rows of each function and transition, each with the name of the function or
    /// transition the row calls. An input lands before that subject runs.</summary>
    private static Dictionary<BoundNode, string> RowInputs(BoundModule hir)
    {
        var inputs = new Dictionary<BoundNode, string>(SameSyntax.Instance);
        foreach (var declaration in hir.TargetDeclarations)
        {
            var (blocks, name, transitions) = declaration switch
            {
                BoundFunctionDecl function => (function.Verify, function.Name, false),
                BoundRecordDecl { Transitions: { } block } record => (block.Verify, record.Name, true),
                BoundUnionDecl { Transitions: { } block } union => (block.Verify, union.Name, true),
                _ => ([], "", false),
            };
            foreach (var row in blocks.SelectMany(block => block.Rows))
                foreach (var input in row.Inputs)
                    inputs[input.Value] = transitions ? row.CalledTransition ?? name : name;
        }
        return inputs;
    }

    /// <summary>Each value a tag hides because of where it goes, with each part of it: what a row, a call, an example, a
    /// seed, a record or an update gives a tagged parameter or field.</summary>
    private static HashSet<BoundNode> HiddenValues(BoundModule hir)
    {
        var redacting = hir.Analysis.RedactingTags;
        bool Tagged(BoundParameter? parameter) => parameter is not null && parameter.Tags.Any(tag => redacting.Contains(tag.Name));
        var hidden = new HashSet<BoundNode>(SameSyntax.Instance);
        var results = TaintAnalyzer.ProtectedResults.Reaching(hir);
        if (results.IsEmpty)
            return hidden;
        foreach (var declaration in hir.TargetDeclarations)
        {
            if (declaration is BoundFunctionDecl function)
                foreach (var row in function.Verify.SelectMany(block => block.Rows))
                    foreach (var input in row.Inputs)
                        if (input.Slot is { Kind: BoundRowSlotKind.Parameter, Name: var name }
                            && Tagged(function.Parameters.FirstOrDefault(parameter => parameter.Name == name)))
                            Hide(input.Value);
            if (declaration is BoundRecordDecl record)
                foreach (var value in results.GivenToProtected(hir, CoreJudge.TypeOf(record, hir), FieldValuesOf(record)))
                    Hide(value);
            if (declaration is BoundRecordDecl { Transitions: { } moves })
                HideTransitionArguments(moves);
            if (declaration is BoundUnionDecl { Transitions: { } states })
                HideTransitionArguments(states);
        }
        foreach (var (root, _) in EmittedRoots(hir))
            foreach (var node in HirWalk.DescendantsAndSelf(root))
                foreach (var value in results.GivenToProtected(hir, node))
                    Hide(value);
        return hidden;

        void Hide(BoundExpr value) => hidden.UnionWith(HirWalk.DescendantsAndSelf(value));

        void HideTransitionArguments(BoundTransitions transitions)
        {
            foreach (var row in transitions.Verify.SelectMany(block => block.Rows))
                if (row.Inputs.Length > 0 && HirBinder.Unwrap(row.Inputs[0].Value) is BoundCall head)
                    for (var i = 0; i < head.Arguments.Length; i++)
                        if (Tagged(transitions.ParameterPassedBy(row, i)))
                            Hide(head.Arguments[i]);
        }

        static IEnumerable<BoundFieldInit> FieldValuesOf(BoundRecordDecl record)
        {
            var written = record.Examples.SelectMany(example => example.Fields);
            if (record.Transitions is not { } transitions)
                return written;
            return written
                .Concat(transitions.InitRecord ?? [])
                .Concat(transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts))
                    .SelectMany(ArrowsAndClauses).SelectMany(arrow => arrow.Updates));
        }
    }

    private static Diagnostic Failure(BoundExpr value, string? spelled, object? constant, CoreFailedCheck failed, string? subject)
    {
        var rejection = failed.Check.SpellingFor(failed.Owner);
        var named = rejection is null ? "" : $" ({rejection})";
        var reject = rejection is null ? "" : $"write `reject {rejection}` where the code means to reject, or ";
        if (subject is not null)
            return new Diagnostic(
                DiagnosticCodes.SureLandingFailure,
                $"{spelled ?? Render(constant) ?? $"`{Excerpt(value)}`"} is not a valid {failed.Owner}: it fails `{failed.Check.Condition.Spelling}`{named}. "
                + $"The input fails before `{subject}` runs, so no rejection of `{subject}` can answer it.",
                DiagnosticSeverity.Error,
                value.Location)
            {
                Help = $"pass a value the check accepts; a row of `{failed.Owner}`'s own `verify` block shows the values it rejects.",
            };
        return new Diagnostic(
            DiagnosticCodes.SureLandingFailure,
            $"{spelled ?? Render(constant) ?? $"`{Excerpt(value)}`"} is not a valid {failed.Owner}: it fails `{failed.Check.Condition.Spelling}`{named}. "
            + "The value fails on every path, so a declared rejection does not make it valid.",
            DiagnosticSeverity.Error,
            value.Location)
        {
            Help = $"{reject}land a value the check accepts.",
        };
    }

    private static Diagnostic RecordFailure(SourceLocation at, string what, CoreFailedCheck failed)
    {
        var rejection = failed.Check.SpellingFor(failed.Owner);
        var named = rejection is null ? "" : $" ({rejection})";
        var reject = rejection is null ? "" : $"write `reject {rejection}` where the code means to reject, or ";
        return new Diagnostic(
            DiagnosticCodes.SureLandingFailure,
            $"{what} is not a valid {failed.Owner}: it fails `{failed.Check.Condition.Spelling}`{named}. "
            + "The fields it sets fail on every path, so a declared rejection does not make it valid.",
            DiagnosticSeverity.Error,
            at)
        {
            Help = $"{reject}build a {failed.Owner} its checks accept.",
        };
    }

    private static string Excerpt(BoundExpr node) => ExcerptText(node.Spelling);

    private static string ExcerptText(string formatted)
    {
        var text = formatted.Replace("\r\n", " ").Replace('\n', ' ');
        return text.Length <= 80 ? text : text[..77] + "...";
    }

    /// <summary>Whether an example or an <c>init { … }</c> seed of <paramref name="owner"/> is read in the build's row
    /// run: the build does not compute each of its <paramref name="fields"/>, or does not decide a check of its
    /// record. A value the build does not compute can fail a check, or throw, wherever it builds something.</summary>
    internal static bool NeedsRunJudgement(
        BoundRecordDecl owner, BoundModule hir, ImmutableArray<BoundFieldInit> fields) =>
        CoreJudge.For(hir.Analysis).Record(CoreJudge.TypeOf(owner, hir), fields, hir) is not { Whole: true };

    /// <summary>A constant as a diagnostic writes it, or null for a value it writes as its source.</summary>
    private static string? Render(object? value) => value switch
    {
        string text => $"\"{CSharpSpelling.EscapeStringLiteral(text)}\"",
        Rational rational => RenderRational(rational),
        long or decimal => ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
        _ => null,
    };

    private static string RenderRational(Rational value)
    {
        try { return value.ToDecimalExact().ToString(CultureInfo.InvariantCulture); }
        catch (OverflowException) { return value.ToString(); }
        catch (InvalidOperationException) { return value.ToString(); }
    }
}
