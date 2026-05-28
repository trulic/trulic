using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Encodes a Trulic <c>proof</c> body into a Z3 formula whose unsatisfiability
/// means the proof is discharged. The encoder is intentionally narrow on
/// day one: it covers linear arithmetic over <c>Integer</c> / <c>Decimal</c>,
/// boolean connectives, equality / ordering comparisons, member access (as
/// uninterpreted projections), conditional expressions, and call inlining
/// for in-module functions whose bodies survive the refusal predicate.
///
/// <para>The encoder assumes the refusal predicate has already cleared the
/// proof — division and rounded operators are not handled here and trigger
/// an <see cref="EncoderUnknownException"/> if encountered.</para>
///
/// <para>The unit of work is a single <c>proof</c> over a single enclosing
/// <see cref="FunctionDecl"/>. Each call constructs a fresh Z3
/// <see cref="Context"/>; callers dispose the result so native resources
/// are released even when the discharge throws.</para>
/// </summary>
internal sealed class SmtEncoder : IDisposable
{
    private readonly Context _ctx;
    private readonly FunctionDecl _function;
    private readonly ModuleDecl _module;
    private readonly Dictionary<string, FunctionDecl> _functionsByName;
    private readonly Dictionary<string, Sort> _aliasBaseSort;
    // Keyed by (domain sort, member name): the same member name accessed
    // on values of different sorts must produce DIFFERENT uninterpreted
    // projections, or `MkApp` will throw a sort-mismatch Z3Exception
    // when the first-seen-sort doesn't match a later use.
    private readonly Dictionary<(Sort Sort, string Member), FuncDecl> _projections = new();

    public SmtEncoder(FunctionDecl function, ModuleDecl module)
        : this(function, module, ModuleAnalysis.Build(module)) { }

    /// <summary>
    /// Internal overload that reuses pre-built per-module lookups. Called
    /// from <see cref="ProofConjectureDispatcher.Run"/>, which constructs
    /// the analysis once per module so the encoder doesn't rebuild it for
    /// every proof block.
    /// </summary>
    internal SmtEncoder(FunctionDecl function, ModuleDecl module, ModuleAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(analysis);

        _function = function;
        _module = module;
        _ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
        _functionsByName = new Dictionary<string, FunctionDecl>(analysis.FunctionsByName, StringComparer.Ordinal);

        // Each constrained alias `type Foo: Decimal check ...` is encoded as
        // its base sort. The Z3 sort depends on the per-encoder Context, so
        // it can't be cached cross-encoder, but we can amortise the alias
        // *lookup* by walking the pre-built name → alias map.
        _aliasBaseSort = analysis.AliasesByName.ToDictionary(
            kv => kv.Key,
            kv => SmtTypeMapping.SortFor(_ctx, kv.Value.BaseType.Name),
            StringComparer.Ordinal);
    }

    public Context Context => _ctx;

    /// <summary>
    /// Discharge attempt result. <see cref="Status"/> mirrors the four-state
    /// model used across the verification cluster.
    /// </summary>
    public readonly record struct DischargeResult(DischargeStatus Status, string? Detail);

    public enum DischargeStatus
    {
        Verified,
        Failed,
        Unverified,
    }

    /// <summary>
    /// Attempt to discharge a single proof. Caller is responsible for having
    /// run <see cref="ProofRefusalPredicate"/> first; this method assumes the
    /// proof passed the refusal gate.
    /// </summary>
    public DischargeResult Discharge(ProofBlock proof)
    {
        ArgumentNullException.ThrowIfNull(proof);

        try
        {
            return DischargeInternal(proof);
        }
        catch (EncoderUnknownException ex)
        {
            return new DischargeResult(DischargeStatus.Unverified,
                $"encoder could not translate construct: {ex.Message}");
        }
        catch (Z3Exception ex)
        {
            return new DischargeResult(DischargeStatus.Unverified,
                $"Z3 reported error: {ex.Message}");
        }
    }

    private DischargeResult DischargeInternal(ProofBlock proof)
    {
        var env = new Environment();

        foreach (var binding in proof.Bindings)
        {
            var resolvedType = ResolveBindingType(binding);
            if (resolvedType is null)
            {
                throw new EncoderUnknownException(
                    $"binding `{binding.Name}` has no resolvable type");
            }
            var sort = SortForType(resolvedType);
            var z3Const = _ctx.MkConst(_ctx.MkSymbol(binding.Name), sort);
            env.Bind(binding.Name, z3Const);
        }

        // For every parameter of the enclosing function not already bound by
        // forall, introduce a fresh universally-quantified Z3 constant. The
        // body and assertion tuples then refer to a uniform name → Z3
        // constant table.
        foreach (var param in _function.Params)
        {
            if (env.Has(param.Name)) continue;
            var sort = SortForType(param.Type);
            var z3Const = _ctx.MkConst(_ctx.MkSymbol(param.Name), sort);
            env.Bind(param.Name, z3Const);
        }

        BoolExpr? whereAssumption = null;
        if (proof.Where is not null)
        {
            var encoded = Encode(proof.Where, env);
            if (encoded is not BoolExpr w)
            {
                throw new EncoderUnknownException("`where` clause did not encode as Boolean");
            }
            whereAssumption = w;
        }

        // Conjoin all assertion goals; the proof holds iff every row holds
        // under the universal envelope.
        var goals = new List<BoolExpr>();
        foreach (var assertion in proof.Assertions)
        {
            goals.Add(EncodeAssertion(assertion, env));
        }

        BoolExpr conjunction = goals.Count switch
        {
            0 => _ctx.MkTrue(),
            1 => goals[0],
            _ => _ctx.MkAnd(goals.ToArray()),
        };

        BoolExpr fullGoal = whereAssumption is null
            ? conjunction
            : _ctx.MkImplies(whereAssumption, conjunction);

        using var solver = _ctx.MkSolver();
        // Bound solver work: even after the refusal predicate prunes
        // non-linear / rounded constructs, pathological formulas can drive
        // Z3 into a long search. A 5s cap converts that case into the
        // UNKNOWN status the switch below maps to Unverified, instead of
        // hanging compilation / CI.
        using (var solverParams = _ctx.MkParams())
        {
            solverParams.Add("timeout", 5000U);
            solver.Parameters = solverParams;
        }
        solver.Assert(_ctx.MkNot(fullGoal));
        var status = solver.Check();

        return status switch
        {
            Status.UNSATISFIABLE => new DischargeResult(DischargeStatus.Verified, null),
            Status.SATISFIABLE => new DischargeResult(DischargeStatus.Failed, FormatModel(solver.Model)),
            _ => new DischargeResult(DischargeStatus.Unverified, "solver returned unknown"),
        };
    }

    private BoolExpr EncodeAssertion(VerifyAssertion assertion, Environment env)
    {
        // The implicit LHS is `EnclosingFunction(tuple)`. We inline the
        // function's body with each parameter substituted by the
        // corresponding tuple expression.
        var paramCount = _function.Params.Count;
        if (assertion.Inputs.Count != paramCount)
        {
            throw new EncoderUnknownException(
                $"assertion tuple has {assertion.Inputs.Count} input(s) but function expects {paramCount}");
        }

        // Tuple inputs are encoded in the proof's `env` (so bare names like
        // `n` resolve to their forall Z3 const). The enclosing function's
        // body is then inlined in a FRESH environment that contains only
        // its own parameters — lexical scoping forbids the function body
        // from seeing the proof's forall bindings or any other proof-level
        // names, which would let an unrelated identifier silently bind to
        // a caller value.
        var callEnv = new Environment();
        for (int i = 0; i < paramCount; i++)
        {
            var inputExpr = Encode(assertion.Inputs[i], env);
            callEnv.Bind(_function.Params[i].Name, inputExpr);
        }

        var lhsValue = EncodeFunctionBody(_function, callEnv);
        var expectation = assertion.Expected;

        if (expectation.RejectsValue is not null)
        {
            // The day-one encoder does not represent the partiality of
            // rejecting functions; treat such assertions as undischarged.
            throw new EncoderUnknownException("`rejects` expectations are not yet encoded by the SMT tier");
        }

        if (expectation.EqualityValue is null)
        {
            throw new EncoderUnknownException("expectation has no comparable value");
        }

        var rhsValue = Encode(expectation.EqualityValue, env);

        return BuildComparison(lhsValue, rhsValue, expectation.ComparisonOp);
    }

    private BoolExpr BuildComparison(Expr lhs, Expr rhs, string op)
    {
        if (op == "==") return _ctx.MkEq(lhs, rhs);
        if (op == "!=") return _ctx.MkNot(_ctx.MkEq(lhs, rhs));

        if (lhs is ArithExpr la && rhs is ArithExpr ra)
        {
            return op switch
            {
                "<" => _ctx.MkLt(la, ra),
                "<=" => _ctx.MkLe(la, ra),
                ">" => _ctx.MkGt(la, ra),
                ">=" => _ctx.MkGe(la, ra),
                _ => throw new EncoderUnknownException($"unsupported comparison `{op}`"),
            };
        }

        throw new EncoderUnknownException($"comparison `{op}` requires arithmetic operands");
    }

    private Expr EncodeFunctionBody(FunctionDecl fn, Environment env)
    {
        if (fn.Body is null)
        {
            throw new EncoderUnknownException($"function `{fn.Name}` has no body to inline");
        }
        return EncodeBlock(fn.Body, env);
    }

    private Expr EncodeBlock(Block block, Environment env)
    {
        var localEnv = env.Fork();
        foreach (var stmt in block.Statements)
        {
            switch (stmt)
            {
                case LetStatement let:
                    localEnv.Bind(let.Name, Encode(let.Value, localEnv));
                    break;
                case ReturnStatement ret:
                    return Encode(ret.Value, localEnv);
                case IfStatement ifs:
                    // Day-one encoder treats an if-statement at body level
                    // as a value-producing if-then-else, by requiring both
                    // branches to be Block expressions whose tail value is
                    // returned.
                    var cond = Encode(ifs.Condition, localEnv);
                    if (cond is not BoolExpr bcond)
                    {
                        throw new EncoderUnknownException("if condition is not Boolean");
                    }
                    var thenE = EncodeBlock(ifs.ThenBlock, localEnv);
                    var elseE = ifs.ElseBlock is null
                        ? throw new EncoderUnknownException("if without else cannot be encoded")
                        : EncodeBlock(ifs.ElseBlock, localEnv);
                    return _ctx.MkITE(bcond, thenE, elseE);
                default:
                    // Other statement kinds (reject, emit, expr) are
                    // out-of-day-one and produce an unknown.
                    throw new EncoderUnknownException($"statement form `{stmt.GetType().Name}` is not encoded");
            }
        }

        if (block.TrailingExpr is null)
        {
            throw new EncoderUnknownException("block has no trailing expression and no return");
        }
        return Encode(block.TrailingExpr, localEnv);
    }

    private Expr Encode(AstNode node, Environment env)
    {
        switch (node)
        {
            case LiteralExpr lit:
                return EncodeLiteral(lit);

            case IdentifierExpr id:
                if (!env.TryGet(id.Name, out var bound))
                {
                    throw new EncoderUnknownException($"identifier `{id.Name}` is not bound");
                }
                return bound!;

            case BinaryExpr b:
                return EncodeBinary(b, env);

            case UnaryExpr u:
                return EncodeUnary(u, env);

            case IfExpr ife:
                var cond = Encode(ife.Condition, env);
                if (cond is not BoolExpr bcond)
                {
                    throw new EncoderUnknownException("if expression condition is not Boolean");
                }
                var thenE = Encode(ife.ThenBranch, env);
                var elseE = Encode(ife.ElseBranch, env);
                return _ctx.MkITE(bcond, thenE, elseE);

            case MemberAccessExpr m:
                var inner = Encode(m.Object, env);
                return EncodeProjection(inner, m.MemberName);

            case CallExpr call:
                return EncodeCall(call, env);

            case ReturnStatement ret:
                return Encode(ret.Value, env);

            default:
                throw new EncoderUnknownException($"expression form `{node.GetType().Name}` is not encoded");
        }
    }

    private Expr EncodeLiteral(LiteralExpr lit)
    {
        switch (lit.Kind)
        {
            case LiteralKind.Integer:
                // Trulic integers are 64-bit, and Z3 `Int` is arbitrary-precision —
                // routing the raw text through `MkNumeral` keeps both surfaces
                // aligned and avoids the int.Parse overflow that crashed
                // discharge on any literal above `int.MaxValue`.
                return _ctx.MkNumeral(lit.RawValue, _ctx.IntSort);
            case LiteralKind.Decimal:
                // Z3 MkReal(string) accepts decimal text; route through there
                // so e.g. `1.5` becomes the real 3/2 exactly, not via double.
                return _ctx.MkNumeral(lit.RawValue, _ctx.RealSort);
            case LiteralKind.Boolean:
                return lit.RawValue is "true" or "True" ? _ctx.MkTrue() : _ctx.MkFalse();
            default:
                throw new EncoderUnknownException($"literal kind `{lit.Kind}` is not encoded");
        }
    }

    private Expr EncodeBinary(BinaryExpr b, Environment env)
    {
        // `/` short-circuit must happen BEFORE we encode the right operand
        // — the right operand is the literal `1` whose identity we use to
        // pass the encoder. Encoding it eagerly would just discard the
        // value below; left here for clarity that this is intentional.
        if (b.Operator == "/" && IsLiteralOne(b.Right))
        {
            // `x / 1` mirrors the only `/` case the refusal predicate
            // currently accepts (ProofRefusalPredicate.IsTriviallyExactDivision);
            // without this short-circuit, a proof body containing `x / 1`
            // would pass the gate but surface as Unverified, contradicting
            // the gate's contract.
            //
            // Trulic `/` over numerics always returns Decimal (§4.8.7), so
            // the result sort must be Real — including `Integer / 1`. Z3's
            // arithmetic operators auto-coerce Int → Real for `==` / `>=`,
            // so an unliftedInt expression often still discharges through
            // arithmetic comparisons; but downstream `MkEq` paths against
            // a Real-typed uninterpreted projection (e.g. a Decimal-shaped
            // member access) are strict and would surface Unverified. Lift
            // an Int operand to Real so the encoder's output sort matches
            // the language's `/` result type unconditionally.
            var encoded = Encode(b.Left, env);
            if (encoded is IntExpr intLeft) return _ctx.MkInt2Real(intLeft);
            return encoded;
        }

        var left = Encode(b.Left, env);
        var right = Encode(b.Right, env);

        switch (b.Operator)
        {
            case "+":
                return _ctx.MkAdd(ToArith(left), ToArith(right));
            case "-":
                return _ctx.MkSub(ToArith(left), ToArith(right));
            case "*":
                return _ctx.MkMul(ToArith(left), ToArith(right));
            case "/":
                throw new EncoderUnknownException("`/` reached the encoder despite refusal predicate");
            case "==":
                return _ctx.MkEq(left, right);
            case "!=":
                return _ctx.MkNot(_ctx.MkEq(left, right));
            case "<":
                return _ctx.MkLt(ToArith(left), ToArith(right));
            case "<=":
                return _ctx.MkLe(ToArith(left), ToArith(right));
            case ">":
                return _ctx.MkGt(ToArith(left), ToArith(right));
            case ">=":
                return _ctx.MkGe(ToArith(left), ToArith(right));
            case "&&":
            case "and":
                return _ctx.MkAnd(ToBool(left), ToBool(right));
            case "||":
            case "or":
                return _ctx.MkOr(ToBool(left), ToBool(right));
            default:
                throw new EncoderUnknownException($"binary operator `{b.Operator}` is not encoded");
        }
    }

    private Expr EncodeUnary(UnaryExpr u, Environment env)
    {
        var inner = Encode(u.Operand, env);
        return u.Operator switch
        {
            "-" => _ctx.MkUnaryMinus(ToArith(inner)),
            "!" or "not" => _ctx.MkNot(ToBool(inner)),
            _ => throw new EncoderUnknownException($"unary operator `{u.Operator}` is not encoded"),
        };
    }

    private Expr EncodeCall(CallExpr call, Environment env)
    {
        var name = call.Target switch
        {
            IdentifierExpr i => i.Name,
            QualifiedIdentifierExpr q => q.Parts[^1],
            _ => throw new EncoderUnknownException("call target is not a name"),
        };

        if (!_functionsByName.TryGetValue(name, out var callee))
        {
            throw new EncoderUnknownException($"call to `{name}` is not in-module");
        }

        if (callee.Params.Count != call.Arguments.Count)
        {
            throw new EncoderUnknownException(
                $"call to `{name}` has {call.Arguments.Count} arg(s); expected {callee.Params.Count}");
        }

        // Lexical scoping: the callee body sees ONLY its own parameters,
        // not the caller's locals or proof-level forall bindings. Arguments
        // are still encoded in the caller's `env` (that's where they're
        // bound), but the callee frame starts fresh.
        var callEnv = new Environment();
        for (int i = 0; i < callee.Params.Count; i++)
        {
            callEnv.Bind(callee.Params[i].Name, Encode(call.Arguments[i], env));
        }

        return EncodeFunctionBody(callee, callEnv);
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
        var rangeSort = memberName switch
        {
            "Total" or "Amount" or "Value" => (Sort)_ctx.RealSort,
            _ => (Sort)_ctx.IntSort,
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
        // Allow `1.00`, `1.000`, ... mirroring ProofRefusalPredicate.IsLiteralOne.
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

    private TypeRef? ResolveBindingType(ForallBinding binding)
    {
        if (binding.Type is not null) return binding.Type;
        // Match by name against the enclosing function's parameters.
        var match = _function.Params.FirstOrDefault(p => p.Name == binding.Name);
        return match?.Type;
    }

    private Sort SortForType(TypeRef typeRef)
    {
        if (_aliasBaseSort.TryGetValue(typeRef.Name, out var sort)) return sort;
        return SmtTypeMapping.SortFor(_ctx, typeRef.Name);
    }

    private static string FormatModel(Model model)
    {
        var entries = model.Decls
            .Select(d => $"{d.Name} = {model.ConstInterp(d)}")
            .Take(8)
            .ToList();
        return entries.Count == 0 ? "counter-example (no named witnesses)"
            : "counter-example: " + string.Join(", ", entries);
    }

    public void Dispose() => _ctx.Dispose();

    /// <summary>Per-frame symbol → Z3 expression table; supports nested let-scopes.</summary>
    private sealed class Environment
    {
        private readonly Dictionary<string, Expr> _table;

        public Environment() => _table = new Dictionary<string, Expr>(StringComparer.Ordinal);
        private Environment(Dictionary<string, Expr> seed) => _table = seed;

        public void Bind(string name, Expr value) => _table[name] = value;

        public bool TryGet(string name, out Expr? value)
        {
            if (_table.TryGetValue(name, out var v)) { value = v; return true; }
            value = null;
            return false;
        }

        public bool Has(string name) => _table.ContainsKey(name);

        public Environment Fork() => new(new Dictionary<string, Expr>(_table, StringComparer.Ordinal));
    }
}

internal sealed class EncoderUnknownException : Exception
{
    public EncoderUnknownException(string message) : base(message) { }
}
