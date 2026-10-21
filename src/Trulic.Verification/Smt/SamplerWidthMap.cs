using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Per-operation runtime integer width for the conjecture sampler (ADR-0009).
/// A single width per conjecture is unsound: an unused <c>Integer</c> parameter
/// would widen every operation to 64-bit and miss a genuine <c>Int32</c>
/// overflow (a too-wide width = missed narrow overflow = false Verified). This
/// pass statically computes the width of every integer <c>+ - *</c> (and unary
/// <c>-</c>) node from the declared types in scope. It also carries the typed
/// return, row slot, and annotated-local context into rounded <c>to 0</c>
/// results. Each operation is then checked at the width generated code uses.
/// </summary>
internal sealed class SamplerWidthMap
{
    private readonly Dictionary<AstNode, SmtExprEncoder.IntWidth> _widths = new();
    private readonly IReadOnlyDictionary<string, FunctionDecl> _functionsByName;
    private readonly ModuleAnalysis _analysis;
    private readonly HashSet<string> _visiting = new(System.StringComparer.Ordinal);

    private SamplerWidthMap(
        IReadOnlyDictionary<string, FunctionDecl> functionsByName, ModuleAnalysis analysis)
    {
        _functionsByName = functionsByName;
        _analysis = analysis;
    }

    /// <summary>Width an arithmetic node is checked at; 64-bit default when the
    /// operands committed no width (a pure-literal / untyped result).</summary>
    public SmtExprEncoder.IntWidth WidthOf(AstNode node) =>
        _widths.TryGetValue(node, out var w) && w != SmtExprEncoder.IntWidth.Unset
            ? w
            : SmtExprEncoder.IntWidth.Bits64;

    public static SamplerWidthMap Build(
        FunctionDecl enclosing,
        ConjectureBlock conjecture,
        IReadOnlyList<(string Name, string TypeName, IReadOnlyList<CheckClause> AliasChecks)> bindings,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        ModuleAnalysis analysis)
    {
        var map = new SamplerWidthMap(functionsByName, analysis);

        // Conjecture-scope env: the forall bindings, resolved to their base
        // width. Tuple inputs, the `where` clause, and expectation RHS are
        // evaluated here.
        var bindingEnv = new Dictionary<string, SmtExprEncoder.IntWidth>(System.StringComparer.Ordinal);
        foreach (var b in bindings)
            bindingEnv[b.Name] = SmtExprEncoder.WidthForBaseType(analysis.ResolveBaseTypeName(b.TypeName));

        if (conjecture.Where is not null)
            map.Compute(conjecture.Where, bindingEnv, SmtExprEncoder.IntWidth.Unset);
        foreach (var assertion in conjecture.Assertions)
        {
            for (int i = 0; i < assertion.Inputs.Count; i++)
            {
                var slotWidth = i < enclosing.Params.Count
                    ? map.DeclaredWidth(enclosing.Params[i].Type)
                    : SmtExprEncoder.IntWidth.Unset;
                map.Compute(assertion.Inputs[i], bindingEnv, slotWidth);
            }
            if (assertion.Expected.EqualityValue is { } rhs)
                map.Compute(rhs, bindingEnv, map.DeclaredWidth(enclosing.ReturnType));
        }

        // Function-scope env: the parameters at their declared widths. The body
        // runs with the parameters, not the caller's expressions, so an Int32
        // parameter's body arithmetic is checked at 32-bit regardless of the
        // tuple that supplied it.
        map.ComputeFunctionBody(enclosing);
        return map;
    }

    private void ComputeFunctionBody(FunctionDecl fn)
    {
        if (fn.Body is null) return;
        if (!_visiting.Add(fn.Name)) return; // recursion is banned (#278); guard malformed source
        try
        {
            var env = new Dictionary<string, SmtExprEncoder.IntWidth>(System.StringComparer.Ordinal);
            foreach (var p in fn.Params)
                env[p.Name] = SmtExprEncoder.WidthForBaseType(_analysis.ResolveBaseTypeName(p.Type.Name));
            var resultWidth = DeclaredWidth(fn.ReturnType);
            foreach (var check in fn.Checks)
                Compute(check.Condition, env, resultWidth);
            Compute(fn.Body, env, resultWidth);
        }
        finally
        {
            _visiting.Remove(fn.Name);
        }
    }

    private static SmtExprEncoder.IntWidth Combine(SmtExprEncoder.IntWidth a, SmtExprEncoder.IntWidth b)
    {
        if (a == SmtExprEncoder.IntWidth.Bits64 || b == SmtExprEncoder.IntWidth.Bits64) return SmtExprEncoder.IntWidth.Bits64;
        if (a == SmtExprEncoder.IntWidth.Bits32 || b == SmtExprEncoder.IntWidth.Bits32) return SmtExprEncoder.IntWidth.Bits32;
        return SmtExprEncoder.IntWidth.Unset;
    }

    // Returns the integer width of an expression, populating the node→width map
    // for each arithmetic node encountered. Non-integer expressions return Unset.
    private SmtExprEncoder.IntWidth Compute(
        AstNode? node,
        Dictionary<string, SmtExprEncoder.IntWidth> env,
        SmtExprEncoder.IntWidth integerResultWidth)
    {
        switch (node)
        {
            case null:
                return SmtExprEncoder.IntWidth.Unset;
            case IdentifierExpr id:
                return env.TryGetValue(id.Name, out var w) ? w : SmtExprEncoder.IntWidth.Unset;
            case LiteralExpr:
                return SmtExprEncoder.IntWidth.Unset;
            case UnaryExpr u:
                var uw = Compute(u.Operand, env, integerResultWidth);
                if (u.Operator == "-") _widths[node] = uw;
                return u.Operator is "-" ? uw : SmtExprEncoder.IntWidth.Unset;
            case BinaryExpr b:
                var lw = Compute(b.Left, env, integerResultWidth);
                var rw = Compute(b.Right, env, integerResultWidth);
                if (b.Operator is "+" or "-" or "*")
                {
                    var combined = Combine(lw, rw);
                    _widths[node] = combined;
                    return combined;
                }
                // `/` yields Decimal, comparisons/booleans are non-integer.
                return SmtExprEncoder.IntWidth.Unset;
            case RoundedExpr rounded:
                var operandWidth = Compute(rounded.Operand, env, integerResultWidth);
                if (rounded.Increment is not null)
                    Compute(rounded.Increment, env, integerResultWidth);
                if (!Rounding.YieldsWholeNumber(rounded, operandWidth != SmtExprEncoder.IntWidth.Unset))
                    return SmtExprEncoder.IntWidth.Unset;
                var roundedWidth = integerResultWidth == SmtExprEncoder.IntWidth.Unset
                    ? SmtExprEncoder.IntWidth.Bits64
                    : integerResultWidth;
                _widths[node] = roundedWidth;
                return roundedWidth;
            case IfExpr ife:
                Compute(ife.Condition, env, integerResultWidth);
                // The ITE result is either branch, so its width combines both —
                // an Int32 flowing through one branch keeps the result 32-bit.
                return Combine(
                    Compute(ife.ThenBranch, env, integerResultWidth),
                    Compute(ife.ElseBranch, env, integerResultWidth));
            case CallExpr call:
                foreach (var arg in call.Arguments)
                    Compute(arg, env, integerResultWidth);
                return CallResultWidth(call);
            case Block block:
                return ComputeBlock(block, env, integerResultWidth);
            case ReturnStatement ret:
                return Compute(ret.Value, env, integerResultWidth);
            default:
                return SmtExprEncoder.IntWidth.Unset;
        }
    }

    private SmtExprEncoder.IntWidth CallResultWidth(CallExpr call)
    {
        var name = call.Target switch
        {
            IdentifierExpr i => i.Name,
            QualifiedIdentifierExpr q => q.Parts[^1],
            _ => null,
        };
        if (name is null || !_functionsByName.TryGetValue(name, out var callee))
            return SmtExprEncoder.IntWidth.Unset;

        // Populate the callee's body node widths once (its params fix the widths
        // independent of this call site), then report its declared return width.
        ComputeFunctionBody(callee);
        return callee.ReturnType is { } rt
            ? SmtExprEncoder.WidthForBaseType(_analysis.ResolveBaseTypeName(rt.Name))
            : SmtExprEncoder.IntWidth.Unset;
    }

    private SmtExprEncoder.IntWidth DeclaredWidth(TypeRef? type) => type is null
        ? SmtExprEncoder.IntWidth.Unset
        : SmtExprEncoder.WidthForBaseType(_analysis.ResolveBaseTypeName(type.Name));

    private SmtExprEncoder.IntWidth ComputeBlock(
        Block block,
        Dictionary<string, SmtExprEncoder.IntWidth> env,
        SmtExprEncoder.IntWidth integerResultWidth)
    {
        // Fork so let-bindings don't leak out of the block.
        var local = new Dictionary<string, SmtExprEncoder.IntWidth>(env, System.StringComparer.Ordinal);
        SmtExprEncoder.IntWidth result = SmtExprEncoder.IntWidth.Unset;
        foreach (var stmt in block.Statements)
        {
            switch (stmt)
            {
                case LetStatement let:
                    var declared = DeclaredWidth(let.TypeAnnotation);
                    // An unannotated `let` over a rounded term infers
                    // `Integer` for a whole result (#749), and the emitter
                    // writes it as a `long` whatever the function returns.
                    var valueWidth = Compute(
                        let.Value,
                        local,
                        declared != SmtExprEncoder.IntWidth.Unset ? declared
                        : Rounding.InAnyResult(let.Value) ? SmtExprEncoder.IntWidth.Bits64
                        : integerResultWidth);
                    local[let.Name] = let.TypeAnnotation is null ? valueWidth : declared;
                    break;
                case ReturnStatement ret:
                    result = Combine(result, Compute(ret.Value, local, integerResultWidth));
                    break;
                case IfStatement ifs:
                    Compute(ifs.Condition, local, integerResultWidth);
                    result = Combine(
                        result,
                        ComputeBlock(ifs.ThenBlock, local, integerResultWidth));
                    if (ifs.ElseBlock is not null)
                        result = Combine(
                            result,
                            ComputeBlock(ifs.ElseBlock, local, integerResultWidth));
                    break;
                default:
                    Compute(stmt, local, integerResultWidth);
                    break;
            }
        }
        if (block.TrailingExpr is not null)
            result = Combine(
                result,
                Compute(block.TrailingExpr, local, integerResultWidth));
        return result;
    }
}
