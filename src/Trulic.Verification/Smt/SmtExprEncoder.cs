using System;
using System.Collections.Generic;
using Microsoft.Z3;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Shared Trulic-AST → Z3 expression encoder (ADR-0003 §Encoder
/// substrate). Owns the operator / projection / `/ 1` short-circuit
/// logic that every Z3-discharging caller in the verification cluster
/// needs.
///
/// <para>Used directly by the module-VC claim-family generators (which
/// feed raw expressions and a pre-built environment), and via
/// composition by <see cref="SmtEncoder"/> for proof discharge — the
/// proof encoder supplies the small extra surface (call inlining,
/// <c>ReturnStatement</c> unwrapping) through the
/// <see cref="_fallback"/> hook so the operator and projection
/// encoding stays in one place. Failure mode is uniform: any
/// unsupported node form raises <see cref="EncoderUnknownException"/>,
/// which the caller maps to the four-state outcome.</para>
/// </summary>
internal sealed class SmtExprEncoder
{
    private readonly Context _ctx;
    private readonly Dictionary<(Sort Sort, string Member), FuncDecl> _projections = new();
    private readonly Func<AstNode, IReadOnlyDictionary<string, Expr>, Expr>? _fallback;

    public SmtExprEncoder(Context ctx)
        : this(ctx, fallback: null) { }

    /// <summary>
    /// Construct with a fallback handler invoked for node forms this
    /// encoder doesn't natively recognise. The fallback is responsible
    /// for either returning an encoded <see cref="Expr"/> or throwing an
    /// <see cref="EncoderUnknownException"/>; it lets <see cref="SmtEncoder"/>
    /// add proof-only constructs (call inlining, return unwrapping) on
    /// top of the shared substrate without forking the operator layer.
    /// </summary>
    public SmtExprEncoder(
        Context ctx,
        Func<AstNode, IReadOnlyDictionary<string, Expr>, Expr>? fallback)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
        _fallback = fallback;
    }

    public Expr Encode(AstNode node, IReadOnlyDictionary<string, Expr> env)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(env);

        switch (node)
        {
            case LiteralExpr lit:
                return EncodeLiteral(lit);
            case IdentifierExpr id:
                if (!env.TryGetValue(id.Name, out var bound))
                {
                    throw new EncoderUnknownException($"identifier `{id.Name}` is not bound");
                }
                return bound;
            case BinaryExpr b:
                return EncodeBinary(b, env);
            case UnaryExpr u:
                return EncodeUnary(u, env);
            case IfExpr ife:
                return EncodeIfExpr(ife, env);
            case MemberAccessExpr m:
                return EncodeProjection(Encode(m.Object, env), m.MemberName);
            default:
                if (_fallback is not null)
                {
                    return _fallback(node, env);
                }
                throw new EncoderUnknownException(
                    $"expression form `{node.GetType().Name}` is not encoded by the SMT expression encoder");
        }
    }

    public BoolExpr EncodeBool(AstNode node, IReadOnlyDictionary<string, Expr> env)
    {
        var encoded = Encode(node, env);
        if (encoded is not BoolExpr bexpr)
        {
            throw new EncoderUnknownException(
                $"expression `{node.GetType().Name}` did not encode as Boolean");
        }
        return bexpr;
    }

    private Expr EncodeLiteral(LiteralExpr lit) => lit.Kind switch
    {
        LiteralKind.Integer => _ctx.MkNumeral(lit.RawValue, _ctx.IntSort),
        LiteralKind.Decimal => _ctx.MkNumeral(lit.RawValue, _ctx.RealSort),
        LiteralKind.Boolean => lit.RawValue is "true" or "True" ? _ctx.MkTrue() : _ctx.MkFalse(),
        _ => throw new EncoderUnknownException($"literal kind `{lit.Kind}` is not encoded"),
    };

    private Expr EncodeBinary(BinaryExpr b, IReadOnlyDictionary<string, Expr> env)
    {
        // `/ 1` short-circuit mirrors SmtEncoder's only accepted `/` form
        // so identical surface syntax produces identical encoder behaviour
        // across module-VC and proof discharge.
        if (b.Operator == "/" && IsLiteralOne(b.Right))
        {
            var encoded = Encode(b.Left, env);
            if (encoded is IntExpr intLeft) return _ctx.MkInt2Real(intLeft);
            return encoded;
        }

        var left = Encode(b.Left, env);
        var right = Encode(b.Right, env);

        return b.Operator switch
        {
            "+" => _ctx.MkAdd(ToArith(left), ToArith(right)),
            "-" => _ctx.MkSub(ToArith(left), ToArith(right)),
            "*" => _ctx.MkMul(ToArith(left), ToArith(right)),
            "/" => throw new EncoderUnknownException("`/` is not encoded by the SMT expression encoder"),
            "==" => _ctx.MkEq(left, right),
            "!=" => _ctx.MkNot(_ctx.MkEq(left, right)),
            "<" => _ctx.MkLt(ToArith(left), ToArith(right)),
            "<=" => _ctx.MkLe(ToArith(left), ToArith(right)),
            ">" => _ctx.MkGt(ToArith(left), ToArith(right)),
            ">=" => _ctx.MkGe(ToArith(left), ToArith(right)),
            "&&" or "and" => _ctx.MkAnd(ToBool(left), ToBool(right)),
            "||" or "or" => _ctx.MkOr(ToBool(left), ToBool(right)),
            _ => throw new EncoderUnknownException($"binary operator `{b.Operator}` is not encoded"),
        };
    }

    private Expr EncodeUnary(UnaryExpr u, IReadOnlyDictionary<string, Expr> env)
    {
        var inner = Encode(u.Operand, env);
        return u.Operator switch
        {
            "-" => _ctx.MkUnaryMinus(ToArith(inner)),
            "!" or "not" => _ctx.MkNot(ToBool(inner)),
            _ => throw new EncoderUnknownException($"unary operator `{u.Operator}` is not encoded"),
        };
    }

    private Expr EncodeIfExpr(IfExpr ife, IReadOnlyDictionary<string, Expr> env)
    {
        var cond = Encode(ife.Condition, env);
        if (cond is not BoolExpr bcond)
        {
            throw new EncoderUnknownException("if expression condition is not Boolean");
        }
        var thenE = Encode(ife.ThenBranch, env);
        var elseE = Encode(ife.ElseBranch, env);
        return _ctx.MkITE(bcond, thenE, elseE);
    }

    private Expr EncodeProjection(Expr obj, string memberName)
    {
        // Member access on uninterpreted-sort values is encoded as an
        // uninterpreted function `Field_<Member>(obj)` with a per-name range
        // sort. Day-one heuristic: assume the projection's range is Real for
        // members named like value-typed projections (Total, Amount, Value),
        // Integer otherwise. The narrow corpus we discharge today does not
        // hinge on this distinction; widening to a type-driven mapping is
        // straightforward when the encoder consults the symbol table.
        Sort rangeSort = memberName switch
        {
            "Total" or "Amount" or "Value" => _ctx.RealSort,
            _ => _ctx.IntSort,
        };

        var key = (obj.Sort, memberName);
        if (!_projections.TryGetValue(key, out var func))
        {
            func = _ctx.MkFuncDecl($"Field_{memberName}", obj.Sort, rangeSort);
            _projections[key] = func;
        }
        return _ctx.MkApp(func, obj);
    }

    private static ArithExpr ToArith(Expr e)
    {
        if (e is ArithExpr a) return a;
        throw new EncoderUnknownException($"expected arithmetic operand, got {e.Sort}");
    }

    private static BoolExpr ToBool(Expr e)
    {
        if (e is BoolExpr b) return b;
        throw new EncoderUnknownException($"expected boolean operand, got {e.Sort}");
    }

    private static bool IsLiteralOne(AstNode node)
    {
        if (node is not LiteralExpr lit) return false;
        if (lit.Kind is not (LiteralKind.Integer or LiteralKind.Decimal)) return false;
        var raw = lit.RawValue;
        if (raw is "1" or "1.0") return true;
        if (raw.Length >= 2 && raw[0] == '1' && raw[1] == '.')
        {
            for (int i = 2; i < raw.Length; i++)
            {
                if (raw[i] != '0') return false;
            }
            return true;
        }
        return false;
    }
}
