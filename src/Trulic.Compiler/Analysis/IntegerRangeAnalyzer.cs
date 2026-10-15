using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.IntegerRangePolicy;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses comparison literals outside the emitted integer representation and
/// reports dead bounded-integer constraints in <c>check</c> clauses (#372).
///
/// <para>The verification tiers reason over unbounded mathematical ℤ, but
/// codegen lowers <c>Integer</c>/<c>Int64</c> to <c>long</c> and <c>Int32</c>
/// to <c>int</c> with checked arithmetic. A constraint like
/// <c>check value &gt; 9223372036854775807 rejects TooSmall</c> therefore looks
/// satisfiable to the prover yet is dead in the emitted code — no <c>long</c>
/// can exceed <c>long.MaxValue</c>, so the check rejects every value. This
/// analyzer closes that gap by reporting a literal that is out of the operand's
/// range, or a boundary comparison that can never hold, at the source location
/// rather than letting it ship as silently-dead generated code.</para>
/// </summary>
public static class IntegerRangeAnalyzer
{
    internal static IReadOnlyList<Diagnostic> CheckSlotLiterals(
        AstNode value,
        TypeRef requiredType,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, string> scope)
    {
        if (analysis.BindType(requiredType) is not { } target)
            return [];
        var diagnostics = new List<Diagnostic>();
        CheckSlotLiterals(value, target, analysis, scope, diagnostics);
        return diagnostics;
    }

    private static void CheckSlotLiterals(
        AstNode value,
        BoundType target,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, string> scope,
        List<Diagnostic> diagnostics)
    {
        if (value is ExprStatement statement)
        {
            CheckSlotLiterals(statement.Expression, target, analysis, scope, diagnostics);
            return;
        }
        if (value is Block block && block.TrailingExpr is { } trailing)
        {
            CheckSlotLiterals(trailing, target, analysis, scope, diagnostics);
            return;
        }
        if (analysis.ResolveBaseType(target)?.Base is not { } slot)
            return;
        if (value is SomeExpr some
            && slot is
            {
                Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                TypeArguments: [var payload],
            })
        {
            CheckSlotLiterals(some.Value, payload, analysis, scope, diagnostics);
            return;
        }
        if (slot is
            {
                Identity: BoundTypeIdentity.BuiltIn { Name: "List" },
                TypeArguments: [var element],
            })
        {
            if (value is ListExpr list)
            {
                foreach (var item in list.Elements)
                    CheckSlotLiterals(item, element, analysis, scope, diagnostics);
                return;
            }
            if (value is CallExpr
                {
                    Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] },
                    Arguments: [var repeated, _],
                })
            {
                CheckSlotLiterals(repeated, element, analysis, scope, diagnostics);
                return;
            }
            if (value is CallExpr { Arguments: [var added] } addCall
                && BytesMembers.AsMemberPath(addCall.Target, scope) is
                    { MemberName: "add", Object: var receiver }
                && IntrinsicCallSignatures.CollectionOperation("add") is not null)
            {
                CheckSlotLiterals(receiver, target, analysis, scope, diagnostics);
                CheckSlotLiterals(added, element, analysis, scope, diagnostics);
                return;
            }
        }
        if (value is IfExpr conditional)
        {
            CheckSlotLiterals(conditional.ThenBranch, target, analysis, scope, diagnostics);
            CheckSlotLiterals(conditional.ElseBranch, target, analysis, scope, diagnostics);
            return;
        }
        if (value is MatchExpr match)
        {
            foreach (var arm in match.Arms)
                CheckSlotLiterals(arm.Body, target, analysis, scope, diagnostics);
            return;
        }
        if (value is TableExpr table)
        {
            foreach (var row in table.Rows)
                CheckSlotLiterals(row.Result, target, analysis, scope, diagnostics);
            return;
        }
        if (slot.Identity is not BoundTypeIdentity.BuiltIn { Name: "Integer" or "Int64" or "Int32" } baseType
            || !TryIntegerLiteral(value, out var literal, out var location))
        {
            return;
        }

        var (lo, hi) = RangeOf(baseType.Name);
        var judgment = IntegerRangePolicyFunctions.Judge(
            literal < long.MinValue || literal > long.MaxValue,
            literal < lo || literal > hi,
            false);
        if (judgment is RangeJudgment.Variants.Accepted)
            return;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.IntegerCheckOutOfRange,
            $"integer literal `{literal}` is outside the runtime range [{lo}, {hi}] "
            + $"of the `{target.Type.Format()}` slot required here",
            DiagnosticSeverity.Error,
            location));
    }

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module) =>
        Analyze(module, [module]);

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));

        return AnalyzeCore(module, ModuleAnalysis.Build(module, allModules));
    }

    internal static IReadOnlyList<Diagnostic> AnalyzeWithOwner(ModuleDecl module, ModuleAnalysisSet owner)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (owner is null) throw new ArgumentNullException(nameof(owner));
        return AnalyzeCore(module, owner.For(module));
    }

    private static List<Diagnostic> AnalyzeCore(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        var checks = CheckRoots(module);
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module))
        {
            var rootKey = (root.Node.Location, root.Node.End);
            var isCheck = checks.TryGetValue(rootKey, out var label);
            foreach (var site in BoundSites.CollectEvaluated(
                         root, analysis,
                         static node => node is BinaryExpr binary && IsComparison(binary.Operator)))
            {
                CheckComparison(
                    (BinaryExpr)site.Node, site, analysis, diagnostics, label, isCheck);
            }
        }

        return diagnostics;
    }

    private static Dictionary<(SourceLocation Start, SourceLocation? End), string?> CheckRoots(
        ModuleDecl module)
    {
        var roots = new Dictionary<(SourceLocation, SourceLocation?), string?>();
        foreach (var root in CodeRootEnumerator.Enumerate(module))
        {
            if (root.Kind == CodeRootKind.CheckCondition)
                roots[(root.Node.Location, root.Node.End)] = root.CheckLabel;
        }
        return roots;
    }

    private static bool IsComparison(string op) =>
        op is ">" or ">=" or "<" or "<=" or "==" or "!=";

    private static void CheckComparison(
        BinaryExpr comparison,
        BoundSite site,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics,
        string? label,
        bool isCheck)
    {
        if (TryIntegerLiteral(comparison.Right, out var literal, out var literalLocation)
            && TryBoundedOperand(comparison.Left, site, analysis, out var operand))
        {
            Evaluate(
                operand, comparison.Operator, literal, literalLocation,
                diagnostics, label, isCheck);
        }
        else if (TryIntegerLiteral(comparison.Left, out literal, out literalLocation)
                 && TryBoundedOperand(comparison.Right, site, analysis, out operand))
        {
            Evaluate(
                operand, Mirror(comparison.Operator), literal, literalLocation,
                diagnostics, label, isCheck);
        }
    }

    private static bool TryBoundedOperand(
        AstNode node, BoundSite site, ModuleAnalysis analysis, out Operand operand)
    {
        operand = default;
        var value = ExpressionTypes.PeelValueAccess(node, site.Scope, analysis);
        var bound = ExpressionTypes.ResolveBoundType(
            value, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
        if (bound is null
            || analysis.ResolveBaseType(bound)?.Base.Identity
                is not BoundTypeIdentity.BuiltIn { Name: "Integer" or "Int64" or "Int32" } baseType)
        {
            return false;
        }

        operand = new Operand(
            TrulicExpressionFormatter.Format(value),
            bound.Type.Name,
            baseType.Name,
            value is IdentifierExpr or QualifiedIdentifierExpr or MemberAccessExpr);
        return true;
    }

    private static bool TryIntegerLiteral(
        AstNode node, out BigInteger value, out SourceLocation location)
    {
        value = default;
        location = node.Location;
        if (node is UnaryExpr { Operator: "-" } negative)
        {
            if (TryIntegerLiteral(negative.Operand, out var inner, out _))
            {
                value = -inner;
                return true;
            }
            return false;
        }
        if (node is LiteralExpr { Kind: LiteralKind.Integer } lit
            && BigInteger.TryParse(lit.RawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;
        return false;
    }

    private static (BigInteger Lo, BigInteger Hi) RangeOf(string typeName) => typeName switch
    {
        "Int32" => (int.MinValue, int.MaxValue),
        // Integer is the 64-bit default; Int64 its explicit spelling.
        _ => (long.MinValue, long.MaxValue),
    };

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
        var (lo, hi) = RangeOf(operand.BaseType);
        var judgment = IntegerRangePolicyFunctions.Judge(
            literal < long.MinValue || literal > long.MaxValue,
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
        if (judgment is RangeJudgment.Variants.OutsideOperandRange)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntegerCheckOutOfRange,
                $"{checkRef} compares `{operand.Text}` (type `{operand.BaseType}`, range [{lo}, {hi}]) "
                + $"against `{literal}`, which is outside that range — the comparison is constant "
                + "in the emitted code and the constraint is dead",
                DiagnosticSeverity.Warning,
                literalLocation));
        }
        else if (judgment is RangeJudgment.Variants.DeadBoundary)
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
