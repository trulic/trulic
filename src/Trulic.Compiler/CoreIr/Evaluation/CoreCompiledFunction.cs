using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Internal;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>Compiles pure, primitive-typed CoreIR function bodies to native delegates once per
/// (<see cref="CoreProgramFunction"/>, <see cref="CoreBranchSites"/>) so high-volume fuzzing and exploration avoid
/// per-node tree interpretation, frame rental, and scalar boxing while preserving exact call, branch, and defect parity.</summary>
internal static class CoreCompiledFunction
{
    internal delegate object? CompiledBody(object?[] arguments, CoreEvaluationBudget budget, IVerificationRunContext? ctx);

    internal delegate bool CompiledAliasCheck(object? value, CoreEvaluationBudget budget, IVerificationRunContext? ctx);

    internal sealed class Entry(CompiledBody invoke, int maxSteps)
    {
        public CompiledBody Invoke { get; } = invoke;
        public int MaxSteps { get; } = maxSteps;
    }

    internal sealed class AliasCheckEntry(CompiledAliasCheck invoke, int maxSteps)
    {
        public CompiledAliasCheck Invoke { get; } = invoke;
        public int MaxSteps { get; } = maxSteps;
    }

    private static readonly string[] EmptyStrings = Array.Empty<string>();
    private static readonly object?[] EmptyObjects = Array.Empty<object?>();

    private static readonly MethodInfo EnterCallMethod = typeof(IVerificationRunContext).GetMethod(nameof(IVerificationRunContext.EnterCall))!;
    private static readonly MethodInfo ExitCallMethod = typeof(IVerificationRunContext).GetMethod(nameof(IVerificationRunContext.ExitCall))!;
    private static readonly MethodInfo RecordBranchMethod = typeof(IVerificationRunContext).GetMethod(nameof(IVerificationRunContext.RecordBranch))!;
    private static readonly MethodInfo RecordGuardMethod = typeof(CoreCompiledFunction).GetMethod(nameof(RecordGuardHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo ThrewHelperMethod = typeof(CoreCompiledFunction).GetMethod(nameof(ThrewHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo TagFaultMethod = typeof(CoreCompiledFunction).GetMethod(nameof(TagFaultSite), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo StepMethod = typeof(CoreEvaluationBudget).GetMethod(nameof(CoreEvaluationBudget.Step))!;
    private static readonly MethodInfo EnterBudgetMethod = typeof(CoreEvaluationBudget).GetMethod(nameof(CoreEvaluationBudget.Enter))!;
    private static readonly MethodInfo ExitBudgetMethod = typeof(CoreEvaluationBudget).GetMethod(nameof(CoreEvaluationBudget.Exit))!;
    private static readonly MethodInfo StringEqualsOrdinalMethod = typeof(string).GetMethod(nameof(string.Equals), [typeof(string), typeof(string), typeof(StringComparison)])!;
    private static readonly MethodInfo StringCompareMethod = ((Func<string, string, int>)TrulicOrdering.Compare<string>).Method;
    private static readonly MethodInfo AddIntegerMethod = typeof(TrulicMath).GetMethod(nameof(TrulicMath.AddInteger), [typeof(long), typeof(long)])!;
    private static readonly MethodInfo SubtractIntegerMethod = typeof(TrulicMath).GetMethod(nameof(TrulicMath.SubtractInteger), [typeof(long), typeof(long)])!;
    private static readonly MethodInfo MultiplyIntegerMethod = typeof(TrulicMath).GetMethod(nameof(TrulicMath.MultiplyInteger), [typeof(long), typeof(long)])!;
    private static readonly MethodInfo NegateMethod = ((Func<long, long>)NegateHelper).Method;
    private static readonly MethodInfo StringConcatMethod = typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!;
    private static readonly MethodInfo EnterCheckCallHelperMethod = typeof(CoreCompiledFunction).GetMethod(nameof(EnterCheckCallHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo ExitBoolCheckHelperMethod = typeof(CoreCompiledFunction).GetMethod(nameof(ExitBoolCheckHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo BoxBoolMethod = typeof(CoreCompiledFunction).GetMethod(nameof(BoxBool), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static int EnterCheckCallHelper(IVerificationRunContext? ctx, string ownerTarget, int index) =>
        ctx is IVerificationCheckRecorder recorder ? recorder.EnterCheckCall(ownerTarget, index) : -1;

    private static bool ExitBoolCheckHelper(IVerificationRunContext? ctx, int call, int line, bool holds)
    {
        if (call >= 0 && ctx is not null)
            ctx.ExitCall(call, 0, line, CallExit.Returned, holds ? BoxedTrue : BoxedFalse);
        return holds;
    }

    // .NET compiles Expression.NegateChecked over an operand that holds a try block to an invalid program.
    private static long NegateHelper(long value) => checked(-value);

    private static readonly object BoxedTrue = true;
    private static readonly object BoxedFalse = false;
    private static object BoxBool(bool value) => value ? BoxedTrue : BoxedFalse;

    private static bool RecordGuardHelper(IVerificationRunContext? ctx, int site, int falseOutcome, int trueOutcome, bool value)
    {
        if (ctx is not null)
            ctx.RecordBranch(site, value ? trueOutcome : falseOutcome);
        return value;
    }

    private static void TagFaultSite(Exception error, string faultSite)
    {
        if (error is ArithmeticException or ArgumentException or InvalidOperationException
            && CoreInterpreter.FaultSite(error) is null)
        {
            error.Data[typeof(CoreInterpreter)] = faultSite;
        }
    }

    private static void ThrewHelper(IVerificationRunContext? ctx, int call, int line, Exception thrown)
    {
        if (call >= 0 && ctx is not null)
            ctx.ExitCall(call, 0, line, CallExit.Threw, thrown);
    }

    internal static Entry? TryCompile(CoreProgramFunction function, CoreBranchSites sites)
    {
        var core = function.Core;
        if (core.Body is not { } body
            || core.Kind != FunctionKind.Pure
            || core.Capabilities.Length > 0
            || core.Checks.Length > 0
            || function.Rejects
            || function.Emits
            || function.EntryChecked)
        {
            return null;
        }

        var analysis = function.Module.Analysis;
        if (function.Declared.SuccessType.Type is not { } retBound
            || TryMapPrimitiveType(retBound, analysis) is not { } retClrType)
        {
            return null;
        }

        var argsParam = Expression.Parameter(typeof(object?[]), "args");
        var budgetParam = Expression.Parameter(typeof(CoreEvaluationBudget), "budget");
        var ctxParam = Expression.Parameter(typeof(IVerificationRunContext), "ctx");

        var callVar = Expression.Variable(typeof(int), "call");
        var lineVar = Expression.Variable(typeof(int), "line");
        var resultVar = Expression.Variable(typeof(object), "result");
        var exitLabel = Expression.Label("exit");

        var locals = new List<ParameterExpression> { callVar, lineVar, resultVar };
        var localMap = new Dictionary<int, ParameterExpression>();
        var prelude = new List<Expression>();

        for (var i = 0; i < core.Parameters.Length; i++)
        {
            var p = core.Parameters[i];
            if (p.Type is not { } pType || TryMapPrimitiveType(pType, analysis) is not { } pClrType)
                return null;
            var pVar = Expression.Variable(pClrType, "p" + p.Id);
            locals.Add(pVar);
            localMap[p.Id] = pVar;
            var argAccess = Expression.ArrayIndex(argsParam, Expression.Constant(i));
            prelude.Add(Expression.Assign(pVar, Expression.Convert(argAccess, pClrType)));
        }

        var compiler = new BodyCompiler(
            function.Module.Name, analysis, sites, budgetParam, ctxParam, lineVar, resultVar, exitLabel, locals, localMap);

        var bodyExpr = compiler.CompileBlock(body.Block, isRoot: true);
        if (bodyExpr is null || compiler.Failed)
            return null;

        var maxSteps = Math.Max(1, compiler.Steps);

        var enterCallExpr = Expression.Assign(
            callVar,
            Expression.Condition(
                Expression.ReferenceNotEqual(ctxParam, Expression.Constant(null, typeof(IVerificationRunContext))),
                Expression.Call(
                    ctxParam,
                    EnterCallMethod,
                    Expression.Constant(function.Target),
                    Expression.Constant(0),
                    argsParam,
                    Expression.Constant(EmptyStrings),
                    Expression.Constant(EmptyObjects)),
                Expression.Constant(-1)));

        var exitCallExpr = Expression.IfThen(
            Expression.GreaterThanOrEqual(callVar, Expression.Constant(0)),
            Expression.Call(
                ctxParam,
                ExitCallMethod,
                callVar,
                Expression.Constant(0),
                lineVar,
                Expression.Constant(CallExit.Returned),
                resultVar));

        var exParam = Expression.Parameter(typeof(Exception), "ex");
        var catchBlock = Expression.Catch(
            exParam,
            Expression.Block(
                typeof(object),
                Expression.Call(ThrewHelperMethod, ctxParam, callVar, lineVar, exParam),
                Expression.Rethrow(typeof(object))));

        var innerList = new List<Expression>(prelude.Count + 4);
        innerList.AddRange(prelude);
        innerList.Add(bodyExpr);
        innerList.Add(Expression.Label(exitLabel));
        innerList.Add(exitCallExpr);
        innerList.Add(resultVar);

        var tryCatchBody = Expression.TryCatch(
            Expression.Block(typeof(object), innerList),
            catchBlock);

        var fullBody = Expression.Block(
            typeof(object),
            locals,
            Expression.Call(budgetParam, EnterBudgetMethod),
            Expression.TryFinally(
                Expression.Block(
                    typeof(object),
                    Expression.Assign(lineVar, Expression.Constant(0)),
                    enterCallExpr,
                    tryCatchBody),
                Expression.Call(budgetParam, ExitBudgetMethod)));

        var lambda = Expression.Lambda<CompiledBody>(fullBody, argsParam, budgetParam, ctxParam);
        return new Entry(lambda.Compile(), maxSteps);
    }

    internal static AliasCheckEntry? TryCompileAliasCheck(
        CoreProgramModule module,
        CoreTypeAlias alias,
        int index,
        string checkTarget,
        CoreBranchSites sites)
    {
        if (alias.Base is not { } baseType || TryMapPrimitiveType(baseType, module.Analysis) is not { } clrType)
            return null;
        var check = alias.Checks[index];
        var valueParam = Expression.Parameter(typeof(object), "value");
        var budgetParam = Expression.Parameter(typeof(CoreEvaluationBudget), "budget");
        var ctxParam = Expression.Parameter(typeof(IVerificationRunContext), "ctx");

        var callVar = Expression.Variable(typeof(int), "call");
        var lineVar = Expression.Variable(typeof(int), "line");
        var valVar = Expression.Variable(clrType, "v");
        var holdsVar = Expression.Variable(typeof(bool), "holds");
        var dummyResult = Expression.Variable(typeof(object), "res");
        var dummyExit = Expression.Label("exit");

        var locals = new List<ParameterExpression> { callVar, lineVar, valVar, holdsVar };
        var localMap = new Dictionary<int, ParameterExpression> { [alias.Value.Id] = valVar };

        var compiler = new BodyCompiler(
            module.Name, module.Analysis, sites, budgetParam, ctxParam, lineVar, dummyResult, dummyExit, locals, localMap);
        var condExpr = compiler.CompileGuard(check.Condition);
        if (condExpr is null || compiler.Failed)
            return null;

        var origin = check.Condition.Origin;
        var exitLine = origin.End?.Line ?? origin.Location.Line;
        var startLine = origin.Location.Line;
        var maxSteps = Math.Max(1, compiler.Steps);

        var enterCallExpr = Expression.Assign(
            callVar,
            Expression.Condition(
                Expression.ReferenceNotEqual(ctxParam, Expression.Constant(null, typeof(IVerificationRunContext))),
                Expression.Call(EnterCheckCallHelperMethod, ctxParam, Expression.Constant(checkTarget), Expression.Constant(index)),
                Expression.Constant(-1)));

        var exParam = Expression.Parameter(typeof(Exception), "ex");
        var tryBody = Expression.TryCatch(
            Expression.Block(
                typeof(bool),
                Expression.Assign(holdsVar, condExpr),
                Expression.Call(ExitBoolCheckHelperMethod, ctxParam, callVar, Expression.Constant(exitLine), holdsVar)),
            Expression.Catch(
                exParam,
                Expression.Block(
                    typeof(bool),
                    Expression.Call(ThrewHelperMethod, ctxParam, callVar, Expression.Constant(startLine), exParam),
                    Expression.Rethrow(typeof(bool)))));

        var fullBody = Expression.Block(
            typeof(bool),
            locals,
            Expression.Assign(valVar, Expression.Convert(valueParam, clrType)),
            enterCallExpr,
            tryBody);

        var lambda = Expression.Lambda<CompiledAliasCheck>(fullBody, valueParam, budgetParam, ctxParam);
        return new AliasCheckEntry(lambda.Compile(), maxSteps);
    }

    private static Type? TryMapPrimitiveType(BoundType type, ModuleAnalysis analysis)
    {
        if (analysis.ResolveBaseType(type) is not { AliasHops: 0, Base: { Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: 0 } })
            return null;
        return name switch
        {
            "Integer" => typeof(long),
            "Boolean" => typeof(bool),
            "Decimal" => typeof(decimal),
            "String" => typeof(string),
            _ => null,
        };
    }

    private sealed class BodyCompiler(
        string moduleName,
        ModuleAnalysis analysis,
        CoreBranchSites sites,
        ParameterExpression budgetParam,
        ParameterExpression ctxParam,
        ParameterExpression lineVar,
        ParameterExpression resultVar,
        LabelTarget exitLabel,
        List<ParameterExpression> locals,
        Dictionary<int, ParameterExpression> localMap)
    {
        public int Steps { get; private set; }
        public bool Failed { get; private set; }

        private Expression? Fail()
        {
            Failed = true;
            return null;
        }

        private string FaultSiteOf(CoreNode node) =>
            $"{moduleName}:{node.Origin.Location}:{node.Origin.End}";

        private Expression StoreLine(CoreNode node) =>
            node.Origin.Location.Line > 0
                ? Expression.Assign(lineVar, Expression.Constant(node.Origin.Location.Line))
                : Expression.Empty();

        private static Expression BoxValue(Expression value)
        {
            if (value.Type == typeof(object)) return value;
            if (value.Type == typeof(bool)) return Expression.Call(BoxBoolMethod, value);
            return Expression.Convert(value, typeof(object));
        }

        public Expression? CompileBlock(CoreBlock block, bool isRoot)
        {
            var list = new List<Expression>(block.Statements.Length + 2);
            for (var i = 0; i < block.Statements.Length; i++)
            {
                var stmt = CompileStmt(block.Statements[i]);
                if (stmt is null) return Fail();
                list.Add(stmt);
            }
            if (block.Result is { } result)
            {
                var val = CompileExpr(result);
                if (val is null) return Fail();
                if (isRoot)
                {
                    if (result.Origin.Location.Line > 0)
                        list.Add(StoreLine(result));
                    list.Add(Expression.Assign(resultVar, BoxValue(val)));
                    list.Add(Expression.Goto(exitLabel));
                }
                else
                {
                    list.Add(val);
                }
            }
            else if (list.Count == 0)
            {
                list.Add(Expression.Empty());
            }
            return list.Count == 1 ? list[0] : Expression.Block(list);
        }

        private Expression? CompileStmt(CoreStmt stmt)
        {
            var lineSet = StoreLine(stmt);
            switch (stmt)
            {
                case CoreReturn ret:
                {
                    var val = CompileExpr(ret.Value);
                    if (val is null) return Fail();
                    return Expression.Block(
                        lineSet,
                        Expression.Assign(resultVar, BoxValue(val)),
                        Expression.Goto(exitLabel));
                }
                case CoreLet let:
                {
                    if (let.Local.Type is not { } localType || TryMapPrimitiveType(localType, analysis) is not { } clrType)
                        return Fail();
                    var val = CompileExpr(let.Value);
                    if (val is null || val.Type != clrType) return Fail();
                    if (!localMap.TryGetValue(let.Local.Id, out var localVar))
                    {
                        localVar = Expression.Variable(clrType, "l" + let.Local.Id);
                        locals.Add(localVar);
                        localMap[let.Local.Id] = localVar;
                    }
                    else if (localVar.Type != clrType)
                    {
                        return Fail();
                    }
                    return Expression.Block(lineSet, Expression.Assign(localVar, val));
                }
                case CoreIf @if:
                {
                    var cond = CompileCondition(@if.Condition);
                    if (cond is null) return Fail();
                    var thenExpr = CompileBlock(@if.Then, isRoot: false);
                    if (thenExpr is null) return Fail();
                    var elseExpr = @if.Else is { } otherwise ? CompileBlock(otherwise, isRoot: false) : Expression.Empty();
                    if (elseExpr is null) return Fail();
                    var site = sites.Of(@if);
                    if (site >= 0)
                    {
                        thenExpr = Expression.Block(RecordBranch(site, 1), thenExpr);
                        elseExpr = Expression.Block(RecordBranch(site, 0), elseExpr);
                    }
                    return Expression.Block(lineSet, Expression.IfThenElse(cond, thenExpr, elseExpr));
                }
                default:
                    return Fail();
            }
        }

        private ConditionalExpression RecordBranch(int site, int outcome) =>
            Expression.IfThen(
                Expression.ReferenceNotEqual(ctxParam, Expression.Constant(null, typeof(IVerificationRunContext))),
                Expression.Call(ctxParam, RecordBranchMethod, Expression.Constant(site), Expression.Constant(outcome)));

        public Expression? CompileGuard(CoreExpr guard)
        {
            var guardSite = sites.GuardOf(guard);
            if (guardSite >= 0)
                return CompileSpine(guard, guardSite);
            var expr = CompileExpr(guard);
            return expr is { Type: var t } && t == typeof(bool) ? expr : Fail();
        }

        private Expression? CompileCondition(CoreExpr condition)
        {
            if (condition is CoreBinary { Operator: CoreBinaryOperator.And or CoreBinaryOperator.Or })
            {
                var guardSite = sites.GuardOf(condition);
                if (guardSite >= 0)
                    return CompileSpine(condition, guardSite);
            }
            var expr = CompileExpr(condition);
            return expr is { Type: var t } && t == typeof(bool) ? expr : Fail();
        }

        private Expression? CompileSpine(CoreExpr node, int guardSite)
        {
            if (node is CoreBinary { Operator: CoreBinaryOperator.And or CoreBinaryOperator.Or } chain)
            {
                var left = CompileSpine(chain.Left, guardSite);
                var right = CompileSpine(chain.Right, guardSite);
                if (left is null || right is null) return Fail();
                return chain.Operator == CoreBinaryOperator.And
                    ? Expression.AndAlso(left, right)
                    : Expression.OrElse(left, right);
            }
            var leaf = sites.LeafOf(node);
            var val = CompileExpr(node);
            if (val is null || val.Type != typeof(bool)) return Fail();
            return Expression.Call(
                RecordGuardMethod,
                ctxParam,
                Expression.Constant(guardSite),
                Expression.Constant(2 * leaf),
                Expression.Constant(2 * leaf + 1),
                val);
        }

        private BlockExpression? CompileExpr(CoreExpr expr)
        {
            Steps++;
            return CompileValue(expr) is { } value
                ? Expression.Block(Expression.Call(budgetParam, StepMethod), value)
                : null;
        }

        private Expression? CompileValue(CoreExpr expr)
        {
            switch (expr)
            {
                case CoreLocalRef localRef:
                    return localMap.TryGetValue(localRef.Local.Id, out var localVar) ? localVar : Fail();

                case CoreNarrowed narrowed:
                    return CompileExpr(narrowed.Value);

                case CoreLiteral literal:
                    return CompileLiteral(literal);

                case CoreUnary unary:
                    return CompileUnary(unary);

                case CoreBinary binary:
                    return CompileBinary(binary);

                case CoreConditional conditional:
                    return CompileConditional(conditional);

                case CoreBlock { Statements.Length: 0, Result: { } inner }:
                    return CompileExpr(inner);

                default:
                    return Fail();
            }
        }

        private Expression? CompileLiteral(CoreLiteral literal)
        {
            if (literal.Type is null || TryMapPrimitiveType(literal.Type, analysis) is not { } targetClr)
                return Fail();
            var raw = literal.Value;
            switch (literal.Kind)
            {
                case LiteralKind.Integer when targetClr == typeof(long):
                {
                    var digits = raw.IndexOf('_') >= 0 ? raw.Replace("_", string.Empty) : raw;
                    if (long.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole))
                        return Expression.Constant(whole, typeof(long));
                    return Fail();
                }
                case LiteralKind.Integer or LiteralKind.Decimal when targetClr == typeof(decimal):
                {
                    if (CoreInterpreter.LiteralDigits(literal) is not { } digits) return Fail();
                    try
                    {
                        return Expression.Constant(CoreInterpreter.NumberAt("Decimal", digits), typeof(decimal));
                    }
                    catch (Exception inexact) when (inexact is InvalidOperationException or OverflowException)
                    {
                        return Fail();
                    }
                }
                case LiteralKind.Boolean when targetClr == typeof(bool):
                    return Expression.Constant(string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase), typeof(bool));
                case LiteralKind.String when targetClr == typeof(string):
                    return Expression.Constant(raw, typeof(string));
                default:
                    return Fail();
            }
        }

        private Expression? CompileUnary(CoreUnary unary)
        {
            // The interpreter reads a signed literal in the step it charges for the unary expression.
            var operand = CoreInterpreter.LiteralDigits(unary) is not null
                ? CompileValue(unary.Operand)
                : CompileExpr(unary.Operand);
            if (operand is null) return Fail();
            if (unary.Operator == CoreUnaryOperator.Not && operand.Type == typeof(bool))
                return Expression.Not(operand);
            if (unary.Operator == CoreUnaryOperator.Negate)
            {
                if (operand.Type == typeof(long))
                    return WrapArithmeticFault(Expression.Call(NegateMethod, operand), unary);
                if (operand.Type == typeof(decimal))
                    return WrapArithmeticFault(Expression.Negate(operand), unary);
            }
            return Fail();
        }

        private Expression? CompileBinary(CoreBinary binary)
        {
            if (binary.Mode == CoreNumericMode.Rational)
                return Fail();
            if (binary.Operator is CoreBinaryOperator.And or CoreBinaryOperator.Or)
            {
                var l = CompileExpr(binary.Left);
                var r = CompileExpr(binary.Right);
                if (l is null || r is null || l.Type != typeof(bool) || r.Type != typeof(bool))
                    return Fail();
                return binary.Operator == CoreBinaryOperator.And
                    ? Expression.AndAlso(l, r)
                    : Expression.OrElse(l, r);
            }

            var left = CompileExpr(binary.Left);
            var right = CompileExpr(binary.Right);
            if (left is null || right is null || left.Type != right.Type)
                return Fail();

            var t = left.Type;
            switch (binary.Operator)
            {
                case CoreBinaryOperator.Equal:
                    if (t == typeof(string))
                        return Expression.Call(StringEqualsOrdinalMethod, left, right, Expression.Constant(StringComparison.Ordinal));
                    return Expression.Equal(left, right);
                case CoreBinaryOperator.NotEqual:
                    if (t == typeof(string))
                        return Expression.Not(Expression.Call(StringEqualsOrdinalMethod, left, right, Expression.Constant(StringComparison.Ordinal)));
                    return Expression.NotEqual(left, right);
                case CoreBinaryOperator.Less:
                    if (t == typeof(string))
                        return Expression.LessThan(Expression.Call(StringCompareMethod, left, right), Expression.Constant(0));
                    if (t == typeof(long) || t == typeof(decimal))
                        return Expression.LessThan(left, right);
                    return Fail();
                case CoreBinaryOperator.LessOrEqual:
                    if (t == typeof(string))
                        return Expression.LessThanOrEqual(Expression.Call(StringCompareMethod, left, right), Expression.Constant(0));
                    if (t == typeof(long) || t == typeof(decimal))
                        return Expression.LessThanOrEqual(left, right);
                    return Fail();
                case CoreBinaryOperator.Greater:
                    if (t == typeof(string))
                        return Expression.GreaterThan(Expression.Call(StringCompareMethod, left, right), Expression.Constant(0));
                    if (t == typeof(long) || t == typeof(decimal))
                        return Expression.GreaterThan(left, right);
                    return Fail();
                case CoreBinaryOperator.GreaterOrEqual:
                    if (t == typeof(string))
                        return Expression.GreaterThanOrEqual(Expression.Call(StringCompareMethod, left, right), Expression.Constant(0));
                    if (t == typeof(long) || t == typeof(decimal))
                        return Expression.GreaterThanOrEqual(left, right);
                    return Fail();
                case CoreBinaryOperator.Add:
                    if (t == typeof(long) && binary.Type is not null && TryMapPrimitiveType(binary.Type, analysis) == typeof(long))
                        return WrapArithmeticFault(Expression.Call(AddIntegerMethod, left, right), binary);
                    if (t == typeof(decimal) && binary.Type is not null && TryMapPrimitiveType(binary.Type, analysis) == typeof(decimal))
                        return WrapArithmeticFault(Expression.Add(left, right), binary);
                    if (t == typeof(string) && binary.Type is not null && TryMapPrimitiveType(binary.Type, analysis) == typeof(string))
                        return Expression.Call(StringConcatMethod, left, right);
                    return Fail();
                case CoreBinaryOperator.Subtract:
                    if (t == typeof(long) && binary.Type is not null && TryMapPrimitiveType(binary.Type, analysis) == typeof(long))
                        return WrapArithmeticFault(Expression.Call(SubtractIntegerMethod, left, right), binary);
                    if (t == typeof(decimal) && binary.Type is not null && TryMapPrimitiveType(binary.Type, analysis) == typeof(decimal))
                        return WrapArithmeticFault(Expression.Subtract(left, right), binary);
                    return Fail();
                case CoreBinaryOperator.Multiply:
                    if (t == typeof(long) && binary.Type is not null && TryMapPrimitiveType(binary.Type, analysis) == typeof(long))
                        return WrapArithmeticFault(Expression.Call(MultiplyIntegerMethod, left, right), binary);
                    if (t == typeof(decimal) && binary.Type is not null && TryMapPrimitiveType(binary.Type, analysis) == typeof(decimal))
                        return WrapArithmeticFault(Expression.Multiply(left, right), binary);
                    return Fail();
                default:
                    return Fail();
            }
        }

        private TryExpression WrapArithmeticFault(Expression expr, CoreNode node)
        {
            var exParam = Expression.Parameter(typeof(OverflowException), "ovf");
            return Expression.TryCatch(
                expr,
                Expression.Catch(
                    exParam,
                    Expression.Block(
                        expr.Type,
                        Expression.Call(TagFaultMethod, exParam, Expression.Constant(FaultSiteOf(node))),
                        Expression.Rethrow(expr.Type))));
        }

        private Expression? CompileConditional(CoreConditional conditional)
        {
            var cond = CompileCondition(conditional.Condition);
            var thenExpr = CompileExpr(conditional.Then);
            var elseExpr = CompileExpr(conditional.Else);
            if (cond is null || thenExpr is null || elseExpr is null || thenExpr.Type != elseExpr.Type)
                return Fail();
            var site = sites.Of(conditional);
            if (site >= 0)
            {
                thenExpr = Expression.Block(thenExpr.Type, RecordBranch(site, 1), thenExpr);
                elseExpr = Expression.Block(elseExpr.Type, RecordBranch(site, 0), elseExpr);
            }
            return Expression.Condition(cond, thenExpr, elseExpr);
        }
    }
}
