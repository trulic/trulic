using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.IntegerRangePolicy;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public static class IntegerRangeAnalyzer
{
    internal static void CheckSlotLiterals(
        BoundExpr value,
        BoundType target,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        var unwrapped = HirBinder.Unwrap(value);
        if (unwrapped is BoundBlock { Result: { } trailing })
        {
            CheckSlotLiterals(trailing, target, analysis, diagnostics);
            return;
        }
        if (analysis.ResolveBaseType(target)?.Base is not { } slot)
            return;
        if (unwrapped is BoundSome some
            && slot is
            {
                Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                TypeArguments: [var payload],
            })
        {
            CheckSlotLiterals(some.Value, payload, analysis, diagnostics);
            return;
        }
        if (slot is
            {
                Identity: BoundTypeIdentity.BuiltIn { Name: "List" },
                TypeArguments: [var element],
            })
        {
            if (unwrapped is BoundList list)
            {
                foreach (var item in list.Elements)
                    CheckSlotLiterals(item, element, analysis, diagnostics);
                return;
            }
            if (unwrapped is BoundCall
                {
                    WrittenCallPath: ["List", "Repeat"],
                    Arguments: [var repeated, _],
                })
            {
                CheckSlotLiterals(repeated, element, analysis, diagnostics);
                return;
            }
            if (unwrapped is BoundCall { Arguments: [var added] } addCall
                && AddReceiverOf(addCall) is { } receiver
                && IntrinsicCallSignatures.CollectionOperation("add") is not null)
            {
                CheckSlotLiterals(receiver, target, analysis, diagnostics);
                CheckSlotLiterals(added, element, analysis, diagnostics);
                return;
            }
        }
        if (unwrapped is BoundConditional conditional)
        {
            CheckSlotLiterals(conditional.Then, target, analysis, diagnostics);
            CheckSlotLiterals(conditional.Else, target, analysis, diagnostics);
            return;
        }
        if (unwrapped is BoundMatch match)
        {
            foreach (var arm in match.Arms)
                CheckSlotLiterals(arm.Body, target, analysis, diagnostics);
            return;
        }
        if (unwrapped is BoundTable table)
        {
            foreach (var row in table.Rows)
                CheckSlotLiterals(row.Result, target, analysis, diagnostics);
            return;
        }
        if (slot.Identity is not BoundTypeIdentity.BuiltIn { Name: "Integer" }
            || !TryIntegerLiteral(unwrapped, out var literal, out var location))
        {
            return;
        }

        var (lo, hi) = (long.MinValue, long.MaxValue);
        var judgment = IntegerRangePolicyFunctions.Judge(literal < lo || literal > hi, false);
        if (judgment is RangeJudgment.Variants.Accepted)
            return;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.IntegerCheckOutOfRange,
            $"integer literal `{literal}` is outside the runtime range [{lo}, {hi}] "
            + $"of the `{target.Name.Format()}` slot required here",
            DiagnosticSeverity.Error,
            location));
    }

    private static BoundExpr? AddReceiverOf(BoundCall call)
    {
        if (HirBinder.Unwrap(call.Callee) is BoundMemberAccess { Member: "add", Object: var obj })
            return obj;
        if (call.Receiver is { } receiver
            && call.WrittenCallPath is { Count: >= 2 } parts
            && parts[^1] == "add")
            return receiver;
        return null;
    }

    public static IReadOnlyList<Diagnostic> Analyze(ParsedModule module) =>
        Analyze(module, [module]);

    public static IReadOnlyList<Diagnostic> Analyze(ParsedModule module, IReadOnlyList<ParsedModule> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));

        return Analyze(HirBinder.Bind(module, allModules));
    }

    internal static IReadOnlyList<Diagnostic> AnalyzeWithOwner(ParsedModule module, ModuleAnalysisSet owner)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (owner is null) throw new ArgumentNullException(nameof(owner));
        return Analyze(HirBinder.BindOver(module, owner.For(module)));
    }

    internal static IReadOnlyList<Diagnostic> Analyze(BoundModule hir)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));

        var diagnostics = new List<Diagnostic>();
        foreach (var (root, label, isCheck) in Roots(hir, includeForall: false))
        {
            foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
            {
                if (node is BoundBinary binary && IsComparison(binary.Operator))
                    CheckComparison(binary, hir, diagnostics, label, isCheck);
            }
        }

        // The slot rule reads the expected value of an alias row and of a transition row.
        foreach (var row in hir.TargetDeclarations.OfType<BoundFunctionDecl>().SelectMany(function => function.VerificationRows()))
            foreach (var value in ExpectedValues(row.Expectation))
                if ((hir.Facts.SlotAt(value.Syntax) ?? hir.Facts.MisfitSlotAt(value.Syntax)) is { } slot)
                    CheckSlotLiterals(value, slot, hir.Analysis, diagnostics);

        foreach (var (root, _, _) in Roots(hir, includeForall: true))
        {
            var literals = new List<BoundExpr>();
            foreach (var node in HirWalk.EvaluatedDescendantsAndSelf(root))
            {
                if (node is BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.HexByte } lit)
                    literals.Add(lit);
                else if (node is BoundUnary { Operator: "-" } unary
                    && HirBinder.Unwrap(unary.Operand) is BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.HexByte })
                    literals.Add(unary);
            }

            if (literals.Count == 0)
                continue;

            var signedOperands = new HashSet<SourceLocation>();
            foreach (var literal in literals)
            {
                if (literal is BoundUnary unary)
                    signedOperands.Add(HirBinder.Unwrap(unary.Operand).Location);
            }

            foreach (var expr in literals)
            {
                if (expr is BoundLiteral && signedOperands.Contains(expr.Location)
                    || hir.Facts.SlotAt(expr.Syntax) is not null
                    || expr.Type is not { Identity: BoundTypeIdentity.BuiltIn { Name: "Integer" } } own
                    || diagnostics.Any(diagnostic => diagnostic.Code == DiagnosticCodes.IntegerCheckOutOfRange
                        && diagnostic.Location == expr.Location))
                    continue;
                CheckStandaloneIntegerLiteral(expr, own, diagnostics);
            }
        }

        return diagnostics;
    }

    /// <summary>The values that a row compares with a result or a field. The comparison of an <c>Option</c> reads the
    /// payload of a <c>Some</c> itself.</summary>
    private static IEnumerable<BoundExpr> ExpectedValues(BoundExpectation expected)
    {
        if (expected.Equality is { } equality && HirBinder.Unwrap(equality) is not BoundSome)
            yield return equality;
        if (expected.Law is { } law)
            yield return law;
        if (expected.PatternItems is { IsDefaultOrEmpty: false } items)
            foreach (var item in items)
                if (item.Field is { } field)
                    yield return field.Value;
    }

    private static void CheckStandaloneIntegerLiteral(
        BoundExpr expr, BoundType target, List<Diagnostic> diagnostics)
    {
        if (!TryIntegerLiteral(expr, out var literal, out var location))
            return;

        var (lo, hi) = (long.MinValue, long.MaxValue);
        var judgment = IntegerRangePolicyFunctions.Judge(literal < lo || literal > hi, false);
        if (judgment is RangeJudgment.Variants.Accepted)
            return;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.IntegerCheckOutOfRange,
            $"integer literal `{literal}` is outside the runtime range [{lo}, {hi}] "
            + $"of the `{target.Name.Format()}` slot required here",
            DiagnosticSeverity.Error,
            location));
    }

    private static IEnumerable<(BoundNode Root, string? Label, bool IsCheck)> Roots(
        BoundModule hir, bool includeForall)
    {
        foreach (var root in hir.DeclarationTagArguments(emittedOnly: !includeForall))
            yield return (root, null, false);
        foreach (var decl in hir.TargetDeclarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    if (fn.Body is { } body)
                        yield return (body, null, false);
                    foreach (var root in CheckRoots(fn.Checks))
                        yield return root;
                    foreach (var verify in fn.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false))
                                yield return root;
                    if (includeForall)
                    {
                        foreach (var forall in fn.Forall)
                            foreach (var root in ForallRoots(forall, wholeRecord: false))
                                yield return root;
                    }
                    break;

                case BoundRecordDecl record:
                    foreach (var root in CheckRoots(record.Checks))
                        yield return root;
                    if (record.Transitions is { } recordTransitions)
                        foreach (var root in TransitionRoots(recordTransitions, includeForall))
                            yield return root;
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return (field.Value, null, false);
                    break;

                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionRoots(unionTransitions, includeForall))
                        yield return root;
                    break;

                case BoundTypeAliasDecl alias:
                    foreach (var root in CheckRoots(alias.Checks))
                        yield return root;
                    foreach (var verify in alias.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false))
                                yield return root;
                    break;
            }
        }
    }

    private static IEnumerable<(BoundNode Root, string? Label, bool IsCheck)> CheckRoots(
        IEnumerable<BoundCheck> checks)
    {
        foreach (var check in checks)
        {
            yield return (check.Condition, check.Label, true);
            yield return (check.Rejects, null, false);
        }
    }

    private static IEnumerable<(BoundNode Root, string? Label, bool IsCheck)> TransitionRoots(
        BoundTransitions transitions, bool includeForall)
    {
        if (transitions.InitRecord is { } initFields)
        {
            foreach (var field in initFields)
                yield return (field.Value, null, false);
        }

        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
                foreach (var root in ArrowRoots(arrow))
                    yield return root;
            if (entry.Clauses is { } clauses)
                foreach (var root in ArrowRoots(clauses))
                    yield return root;
            if (entry.OtherwiseRejects is { } otherwise)
                yield return (otherwise, null, false);
        }

        foreach (var group in transitions.Handles)
        {
            foreach (var fact in group.Facts)
            {
                foreach (var arrow in fact.Arrows)
                    foreach (var root in ArrowRoots(arrow))
                        yield return root;
                if (fact.OtherwiseRejects is { } otherwise)
                    yield return (otherwise, null, false);
            }
        }

        foreach (var verify in transitions.Verify)
            foreach (var row in verify.Rows)
                foreach (var root in RowRoots(row, transitions.WholeRecord))
                    yield return root;

        if (includeForall)
        {
            foreach (var forall in transitions.Forall)
                foreach (var root in ForallRoots(forall, transitions.WholeRecord))
                    yield return root;
        }
    }

    private static IEnumerable<(BoundNode Root, string? Label, bool IsCheck)> ArrowRoots(BoundTransitionArrow arrow)
    {
        if (arrow.Guard is { } guard)
            yield return (guard, null, false);
        foreach (var root in CheckRoots(arrow.Checks))
            yield return root;
        if (!arrow.Inherited && arrow.Target is { } target)
            yield return (target, null, false);
        foreach (var value in arrow.WrittenValues)
            yield return (value, null, false);
    }

    private static IEnumerable<(BoundNode Root, string? Label, bool IsCheck)> ForallRoots(
        BoundForall forall, bool wholeRecord)
    {
        if (forall.Where is { } where)
            yield return (where, null, false);
        foreach (var row in forall.Rows)
            foreach (var root in RowRoots(row, wholeRecord))
                yield return root;
    }

    private static IEnumerable<(BoundNode Root, string? Label, bool IsCheck)> RowRoots(
        BoundVerifyRow row, bool wholeRecord)
    {
        var skipFromState = wholeRecord && row.HasFromState;
        for (var i = 0; i < row.Inputs.Length; i++)
        {
            if (skipFromState && i == 1)
                continue;
            yield return (row.Inputs[i].Value, null, false);
        }

        var expected = row.Expectation;
        if (expected.Equality is { } eq)
            yield return (eq, null, false);
        if (expected.Law is { } law)
            yield return (law, null, false);
        if (expected.Rejects is { } rej)
            yield return (rej, null, false);
        if (expected.Emits is { } emits)
            foreach (var emitted in emits)
                yield return (emitted, null, false);
        if (expected.PatternItems is { } items)
        {
            foreach (var item in items)
            {
                if (item.Field is { } field)
                    yield return (field, null, false);
                if (item.Predicate is { } predicate)
                    yield return (predicate, null, false);
            }
        }
    }

    private static bool IsComparison(string op) =>
        op is ">" or ">=" or "<" or "<=" or "==" or "!=";

    private static void CheckComparison(
        BoundBinary comparison,
        BoundModule hir,
        List<Diagnostic> diagnostics,
        string? label,
        bool isCheck)
    {
        if (TryIntegerLiteral(comparison.Right, out var literal, out var literalLocation)
            && TryBoundedOperand(comparison.Left, hir, out var operand))
        {
            Evaluate(
                operand, comparison.Operator, literal, literalLocation,
                diagnostics, label, isCheck);
        }
        else if (TryIntegerLiteral(comparison.Left, out literal, out literalLocation)
                 && TryBoundedOperand(comparison.Right, hir, out operand))
        {
            Evaluate(
                operand, Mirror(comparison.Operator), literal, literalLocation,
                diagnostics, label, isCheck);
        }
    }

    private static bool TryBoundedOperand(
        BoundExpr expr, BoundModule hir, out Operand operand)
    {
        operand = default;
        var analysis = hir.Analysis;
        var value = PeelValueAccess(expr, hir);
        var bound = OperandType(value, hir);
        if (bound is null
            || analysis.ResolveBaseType(bound)?.Base.Identity
                is not BoundTypeIdentity.BuiltIn { Name: "Integer" } baseType)
        {
            return false;
        }

        var text = value is BoundFieldReference { SelfObject: not null } selfField
            && hir.ScopeAt(selfField)?.Types.ContainsKey("self") != true
            ? selfField.Name
            : value.Spelling;
        operand = new Operand(
            text,
            bound.Name.Head,
            baseType.Name,
            value is BoundReference or BoundPath or BoundMemberAccess);
        return true;
    }

    private static BoundExpr PeelValueAccess(BoundExpr expr, BoundModule hir)
    {
        var current = HirBinder.Unwrap(expr);
        while (current is BoundMemberAccess { Member: "Value" } member)
        {
            var obj = HirBinder.Unwrap(member.Object);
            var objType = OperandType(obj, hir);
            if (objType is not null && hir.Analysis.ResolveBaseType(objType) is { AliasHops: > 0 })
                current = obj;
            else
                break;
        }
        return current;
    }

    private static BoundType? OperandType(BoundExpr value, BoundModule hir)
    {
        if (value.Type is { } direct)
            return direct;
        if (value is BoundFieldReference { WrittenWithSelf: true, Name: var fieldName })
            return SelfFieldType([fieldName], value, hir);
        if (value is BoundPath { Parts.Length: >= 2 } selfPath && selfPath.Parts[0] == "self")
            return SelfFieldType([.. selfPath.Parts.Skip(1)], value, hir);
        if (value is BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.HexByte })
            return hir.Analysis.BuiltInType("Integer", value.Location);
        return null;
    }

    private static BoundType? SelfFieldType(IReadOnlyList<string> path, BoundNode at, BoundModule hir)
    {
        var scope = hir.ScopeAt(at);
        if (scope is null || scope.Types.ContainsKey("self") || scope.BoundTypes.ContainsKey("self"))
            return null;
        var current = scope.BoundTypes.TryGetValue(path[0], out var bound) ? bound
            : scope.Types.TryGetValue(path[0], out var written) ? hir.Analysis.BindType(written)
            : null;
        for (var i = 1; i < path.Count && current is not null; i++)
            current = hir.MemberTypeOf(current, path[i]);
        return current;
    }

    private static bool TryIntegerLiteral(
        BoundExpr expr, out BigInteger value, out SourceLocation location)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        if (unwrapped is BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } inner })
            return TryIntegerLiteral(inner, out value, out location);
        location = unwrapped.Location;
        return TryWholeNumberLiteral(unwrapped, out value);
    }

    private static bool TryWholeNumberLiteral(BoundExpr expr, out BigInteger value)
    {
        value = default;
        var unwrapped = HirBinder.Unwrap(expr);
        if (unwrapped is BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } inner })
            return TryWholeNumberLiteral(inner, out value);
        if (unwrapped is BoundUnary { Operator: "-" } negative
            && HirBinder.Unwrap(negative.Operand) is BoundLiteral literalOperand
            && TryWholeNumberLiteral(literalOperand, out var magnitude))
        {
            value = -magnitude;
            return true;
        }
        if (unwrapped is BoundLiteral { Kind: LiteralKind.HexByte, Value: var hex })
        {
            var hexMagnitude = hex.TrimStart('+', '-');
            if (hexMagnitude.Length < 3 || !hexMagnitude.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                || !BigInteger.TryParse("0" + hexMagnitude.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                return false;
            if (hex.StartsWith("-", StringComparison.Ordinal)) value = -value;
            return true;
        }
        return unwrapped is BoundLiteral { Kind: LiteralKind.Integer, Value: var raw }
            && BigInteger.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static string Mirror(string op) => op switch
    {
        ">" => "<",
        ">=" => "<=",
        "<" => ">",
        "<=" => ">=",
        _ => op, // == and != are symmetric
    };

    private static void Evaluate(
        Operand operand,
        string op,
        BigInteger literal,
        SourceLocation literalLocation,
        List<Diagnostic> diagnostics,
        string? label,
        bool isCheck)
    {
        var (lo, hi) = (long.MinValue, long.MaxValue);
        var judgment = IntegerRangePolicyFunctions.Judge(
            literal < lo || literal > hi,
            op == ">" && literal == hi || op == "<" && literal == lo);
        if (judgment is RangeJudgment.Variants.Unrepresentable)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntegerCheckOutOfRange,
                $"integer literal `{literal}` is outside the runtime integer range "
                + $"[{long.MinValue}, {long.MaxValue}] for this `{operand.DeclaredType}` comparison",
                DiagnosticSeverity.Error,
                literalLocation));
            return;
        }

        if (!isCheck || !operand.IsPath) return;
        var checkRef = label is null ? "check" : $"check '{label}'";
        if (judgment is RangeJudgment.Variants.DeadBoundary)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntegerCheckOutOfRange,
                $"{checkRef} `{operand.Text} {op} {literal}` can never hold for type "
                + $"`{operand.BaseType}` (range [{lo}, {hi}]) — the constraint is dead in the emitted code",
                DiagnosticSeverity.Warning,
                literalLocation));
        }
    }

    private readonly record struct Operand(
        string Text, string DeclaredType, string BaseType, bool IsPath);
}
