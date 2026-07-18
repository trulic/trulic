using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Randomised-sampling discharge for <c>conjecture</c> blocks. A conjecture
/// is never labelled "proven"; this sampler reports either a counter-example
/// (state <c>failed</c>) or "sampled N cases" with the seed for
/// reproducibility (state <c>verified</c> only in the conjecture-specific
/// sense — the unified outcome stays <c>verified</c> but the entry name
/// keeps the conjecture distinction so reporting can call it out).
///
/// <para>Day-one generator set, aligned with ADR-0002:</para>
/// <list type="bullet">
///   <item><c>Integer</c> — boundary values plus uniform random in
///   <c>[-1024, 1024]</c>.</item>
///   <item><c>Decimal</c> — boundary values plus random fractions with
///   small denominators; exact under string serialisation.</item>
///   <item><c>Boolean</c> — both values.</item>
///   <item><c>String</c> — refused per #279.</item>
///   <item>Other types — refused; the entry reports the missing generator.</item>
///   <item><c>extern</c> functions — refused regardless of domain; the
///   interpreter cannot evaluate a host body, and sampling against the
///   bundled implementation is not yet supported. The message points at
///   <c>verify</c> vectors instead.</item>
/// </list>
///
/// <para>The interpreter walks the same AST as the SMT encoder; it inlines
/// in-module function calls, evaluates arithmetic over <see cref="decimal"/>
/// for both <c>Integer</c> and <c>Decimal</c> sources, and short-circuits
/// boolean operators. Constructs it cannot evaluate trigger an Unverified
/// result rather than a crash.</para>
/// </summary>
public sealed class ConjectureSampler
{
    public const int DefaultCaseCount = 200;

    // Number of deterministic boundary values each numeric generator emits
    // (indices 0..BoundaryCount-1) before drifting into uniform random draws.
    private const int BoundaryCount = 5;

    public enum Outcome
    {
        Verified,   // No counter-example in any sample; reports evaluated case count and seed
        Failed,     // A sample produced a counter-example
        Unverified, // Interpreter could not evaluate (out-of-scope construct)
        Refused,    // Sampler declined: unsupported domain (raw String, unresolvable/unknown type), an extern or bodyless target, or no sample reached the assertions (vacuous `where`, or a caseCount that drew none)
    }

    public readonly record struct Result(
        Outcome Outcome,
        string Detail,
        ulong Seed,
        int CasesRun);

    public static Result Sample(
        ConjectureBlock conjecture,
        FunctionDecl enclosingFunction,
        ModuleDecl module,
        ulong seed,
        int caseCount = DefaultCaseCount)
        => Sample(conjecture, enclosingFunction, module, ModuleAnalysis.Build(module), seed, caseCount);

    /// <summary>
    /// Internal overload that reuses pre-built per-module lookups so the
    /// dispatcher amortises dictionary construction across every conjecture
    /// in the same module.
    /// </summary>
    internal static Result Sample(
        ConjectureBlock conjecture,
        FunctionDecl enclosingFunction,
        ModuleDecl module,
        ModuleAnalysis analysis,
        ulong seed,
        int caseCount = DefaultCaseCount)
    {
        ArgumentNullException.ThrowIfNull(conjecture);
        ArgumentNullException.ThrowIfNull(enclosingFunction);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(analysis);

        // An extern has no Trulic body the interpreter can evaluate, and
        // sampling against the bundled C# implementation is not supported
        // yet. Refuse up front (a widenable "can't-yet") with an actionable
        // message, instead of degrading to Unverified with a confusing
        // "function has no body" once the sampler reaches the implicit call.
        if (enclosingFunction.Kind == FunctionKind.Extern || enclosingFunction.Body is null)
        {
            return new Result(Outcome.Refused,
                $"conjecture on extern `{enclosingFunction.Name}` requires sampling against the bundled implementation, " +
                "which is not yet supported; use `verify` with explicit known-answer vectors",
                seed, 0);
        }

        var functionsByName = analysis.FunctionsByName;

        // Resolve each binding's effective type. Raw String is refused
        // per the day-one generator scope. A refined alias contributes its
        // inherited `check` clauses (#458b): samples are drawn from the base
        // sort, so values the alias excludes must be filtered out or they
        // surface as impossible counter-examples.
        var bindings = new List<(string Name, string TypeName, IReadOnlyList<CheckClause> AliasChecks)>();
        foreach (var b in conjecture.Bindings)
        {
            var typeRef = b.Type ?? enclosingFunction.Params
                .FirstOrDefault(p => p.Name == b.Name)?.Type;
            if (typeRef is null)
            {
                return new Result(Outcome.Refused,
                    $"binding `{b.Name}` has no resolvable type", seed, 0);
            }
            // Resolve through the alias chain across every module in scope so a
            // binding typed as a multi-hop alias, or an alias imported from a
            // sibling module (`type Rate: Decimal` in another module), collapses
            // to its primitive base — otherwise it is spuriously refused as a
            // type "for which no generator exists yet".
            var baseName = analysis.ResolveBaseTypeName(typeRef.Name);
            if (baseName == "String")
            {
                return new Result(Outcome.Refused,
                    $"binding `{b.Name}` is `String`; raw String is not in the day-one generator set (#279)",
                    seed, 0);
            }
            if (baseName is not ("Integer" or "Int32" or "Int64" or "Decimal" or "Boolean"))
            {
                return new Result(Outcome.Refused,
                    $"binding `{b.Name}` is of type `{typeRef.Name}` for which no generator exists yet",
                    seed, 0);
            }
            bindings.Add((b.Name, baseName, analysis.CollectInheritedChecks(typeRef.Name)));
        }

        // XOR-fold the 64-bit seed before casting to int so the upper
        // 32 bits aren't silently dropped. Two seeds that share the
        // lower 32 bits (e.g. derived from "X" / "Y" hashing to similar
        // truncations) would otherwise produce identical sample streams
        // and the seed-reproducibility contract would be observable
        // only up to half its bits.
        var rng = new Random(unchecked((int)(seed ^ (seed >> 32))));
        var overflowWidth = DetermineOverflowWidth(bindings, enclosingFunction, analysis);
        var interpreter = new Interpreter(enclosingFunction, functionsByName, overflowWidth);

        var casesRun = 0;
        for (int caseIdx = 0; caseIdx < caseCount; caseIdx++)
        {
            var assignment = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int bindingIdx = 0; bindingIdx < bindings.Count; bindingIdx++)
            {
                var (name, typeName, _) = bindings[bindingIdx];
                assignment[name] = Sample(typeName, rng, caseIdx, bindingIdx);
            }

            var counted = false;
            try
            {
                // Evaluating the DOMAIN FILTER (refined-alias checks + `where`).
                // A defect raised here (an overflow inside the filter predicate,
                // e.g. `where n == n + 1` at n = long.MaxValue) means the domain
                // predicate is ill-defined for this sample, so the sample is not
                // admitted — skip it, exactly like a false filter. Only a defect
                // raised later, evaluating the CLAIM itself, is a counter-example
                // (ADR-0009); that one falls through to the Failed handler below.
                try
                {
                    // #458(b) — a sampled value the binding's refined-alias
                    // constraints exclude is not a legal inhabitant of the type;
                    // skip it exactly like a failed `where` filter.
                    if (!SatisfiesAliasChecks(bindings, assignment, interpreter)) continue;

                    // Where clause acts as a filter: skip samples that don't
                    // satisfy it. Report only samples that actually reach the
                    // assertions so vacuous filters cannot masquerade as coverage.
                    if (conjecture.Where is not null)
                    {
                        var w = interpreter.Eval(conjecture.Where, assignment);
                        if (w is not bool wb || !wb) continue;
                    }
                }
                catch (DefectException)
                {
                    continue;
                }

                casesRun++;
                counted = true;
                // Rows are independent claims: a row whose invocation rejects
                // this sample (#499 — a check precondition, the enclosing
                // function's or an inlined callee's) is vacuous for it, but
                // the remaining rows must still be evaluated — skipping the
                // whole sample would let one row's precondition mask another
                // row's counter-example. A sample counts only if at least one
                // row actually evaluated.
                var anyRowEvaluated = false;
                foreach (var assertion in conjecture.Assertions)
                {
                    bool holds;
                    try
                    {
                        holds = EvaluateAssertion(assertion, enclosingFunction, assignment, interpreter);
                    }
                    catch (SampleRejectedException)
                    {
                        continue;
                    }
                    anyRowEvaluated = true;
                    if (!holds)
                    {
                        return new Result(Outcome.Failed,
                            $"counter-example at case {caseIdx}: " + FormatAssignment(assignment),
                            seed, casesRun);
                    }
                }
                if (!anyRowEvaluated)
                {
                    casesRun--;
                    continue;
                }
            }
            catch (SampleRejectedException)
            {
                // A rejection raised outside the row loop — from the `where`
                // clause's own function calls — filters the whole sample,
                // exactly like a false `where`.
                if (counted) casesRun--;
                continue;
            }
            catch (DefectException dex)
            {
                // ADR-0009: a sampled input reached a defect (overflow, divide
                // by zero, out-of-bounds). The generated code throws for it, so
                // the conjecture has a concrete counter-example — Failed, with
                // the defect named. Report the count including this case, as the
                // `!holds` path does.
                var counterCases = counted ? casesRun : casesRun + 1;
                return new Result(Outcome.Failed,
                    $"defect ({dex.Kind.Label()}) at case {caseIdx}: {dex.Message}; " + FormatAssignment(assignment),
                    seed, counterCases);
            }
            catch (InterpreterUnknownException ex)
            {
                return new Result(Outcome.Unverified,
                    $"interpreter could not evaluate: {ex.Message}", seed, casesRun);
            }
        }

        if (casesRun == 0)
        {
            // No sample reached the assertions, so nothing was actually
            // checked — Verified would be vacuous. Report the real cause: a
            // `where` clause, `check` preconditions, and/or refined-alias
            // constraints that rejected every attempt, or a degenerate
            // caseCount that drew no samples at all.
            var hasFilter = conjecture.Where is not null
                || enclosingFunction.Checks.Count > 0
                || bindings.Exists(b => b.AliasChecks.Count > 0);
            var cause = hasFilter
                ? $"where clause / check constraints rejected all {caseCount} attempted samples"
                : $"no samples were drawn (caseCount = {caseCount})";
            return new Result(Outcome.Refused,
                $"{cause}, seed 0x{seed:X8}; no assertions were evaluated",
                seed, 0);
        }

        return new Result(Outcome.Verified,
            $"sampled {casesRun} cases, seed 0x{seed:X8}, no counter-example",
            seed, casesRun);
    }

    // Evaluate each binding's inherited alias `check` clauses (expressed
    // against `value`) for the drawn sample. False → the sample is not a
    // legal inhabitant of the refined type. A clause the interpreter cannot
    // evaluate surfaces as InterpreterUnknownException → Unverified, matching
    // the encoder's failure mode for the same construct.
    private static bool SatisfiesAliasChecks(
        List<(string Name, string TypeName, IReadOnlyList<CheckClause> AliasChecks)> bindings,
        Dictionary<string, object> assignment,
        Interpreter interp)
    {
        foreach (var (name, _, aliasChecks) in bindings)
        {
            if (aliasChecks.Count == 0) continue;
            var valueEnv = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["value"] = assignment[name],
            };
            foreach (var clause in aliasChecks)
            {
                var v = interp.Eval(clause.Condition, valueEnv);
                if (v is not bool vb)
                {
                    throw new InterpreterUnknownException(
                        $"alias check on binding `{name}` did not evaluate to a boolean");
                }
                if (!vb) return false;
            }
        }
        return true;
    }

    private static bool EvaluateAssertion(
        VerifyAssertion assertion,
        FunctionDecl fn,
        Dictionary<string, object> binding,
        Interpreter interp)
    {
        // Build the implicit call site: bind each parameter to the
        // corresponding tuple input expression's evaluated value.
        if (assertion.Inputs.Count != fn.Params.Count)
        {
            throw new InterpreterUnknownException(
                $"assertion tuple has {assertion.Inputs.Count} input(s) but function expects {fn.Params.Count}");
        }

        // Tuple inputs evaluate in the conjecture's `binding` env (so a
        // bare name like `n` resolves to its sampled value), but the
        // enclosing function's body is inlined in a FRESH env containing
        // only its own parameters — the function body must not see the
        // conjecture's forall bindings or unrelated names from the caller.
        var callEnv = new Dictionary<string, object>(StringComparer.Ordinal);
        for (int i = 0; i < fn.Params.Count; i++)
        {
            callEnv[fn.Params[i].Name] = interp.Eval(assertion.Inputs[i], binding);
        }

        // #499 — the function only returns for inputs its `check … rejects`
        // preconditions accept; a rejected input can never witness a
        // counter-example against the returned value.
        Interpreter.RequireChecksPass(fn, callEnv, interp);

        var lhs = interp.EvalBlock(fn.Body ?? throw new InterpreterUnknownException(
            $"function `{fn.Name}` has no body"), callEnv);

        if (assertion.Expected.EqualityValue is null)
        {
            throw new InterpreterUnknownException("non-equality / non-comparison expectations are out of scope for conjecture day-one");
        }

        var rhs = interp.Eval(assertion.Expected.EqualityValue, binding);
        return Compare(lhs, rhs, assertion.Expected.ComparisonOp);
    }

    private static bool Compare(object lhs, object rhs, string op)
    {
        if (op == "==") return ValueEquals(lhs, rhs);
        if (op == "!=") return !ValueEquals(lhs, rhs);
        var cmp = ValueCompare(lhs, rhs);
        return op switch
        {
            "<" => cmp < 0,
            "<=" => cmp <= 0,
            ">" => cmp > 0,
            ">=" => cmp >= 0,
            _ => throw new InterpreterUnknownException($"unsupported op `{op}`"),
        };
    }

    private static bool ValueEquals(object a, object b)
    {
        if (a is bool ab && b is bool bb) return ab == bb;
        return ValueCompare(a, b) == 0;
    }

    private static int ValueCompare(object a, object b)
    {
        // `Integer` values are unbounded BigInteger (matching the proof tier's
        // unbounded-ℤ model, #358). Compare them in their own domain — a product
        // like n*n can exceed the Decimal range, so routing through ToDecimal
        // would overflow.
        if (a is BigInteger ba && b is BigInteger bb) return ba.CompareTo(bb);
        return ToDecimal(a).CompareTo(ToDecimal(b));
    }

    private static decimal ToDecimal(object v) => v switch
    {
        BigInteger bi => BigIntegerToDecimal(bi),
        long l => l,
        decimal d => d,
        int i => i,
        bool bb => bb ? 1 : 0,
        // Defensive `?.` so the diagnostic survives an unexpected null
        // rather than masking the real defect behind an NRE — Trulic
        // proof bodies don't produce `null`, but the interpreter's
        // error path should still describe what it actually got.
        _ => throw new InterpreterUnknownException($"cannot compare value of type {v?.GetType().Name ?? "null"}"),
    };

    // A value only reaches Decimal when an Integer crosses into decimal/division
    // territory. An unbounded BigInteger can exceed the Decimal range; treat that
    // as outside the verifiable domain (the outer loop maps it to Unverified)
    // rather than letting an OverflowException escape the interpreter.
    private static decimal BigIntegerToDecimal(BigInteger value)
    {
        try { return (decimal)value; }
        catch (OverflowException) { throw new InterpreterUnknownException($"value {value} is outside the Decimal range"); }
    }

    private static (BigInteger Min, BigInteger Max) WidthBounds(SmtExprEncoder.IntWidth width) =>
        width == SmtExprEncoder.IntWidth.Bits32
            ? (int.MinValue, int.MaxValue)
            // Unset (a conjecture with no integer binding, or a mixed-width one)
            // resolves to the 64-bit Integer default.
            : ((BigInteger)long.MinValue, long.MaxValue);

    private static string WidthName(SmtExprEncoder.IntWidth width) =>
        width == SmtExprEncoder.IntWidth.Bits32 ? "Int32" : "Int64";

    // The runtime width overflow is checked at for this conjecture. Integer
    // arithmetic between different widths is not valid Trulic, so the bindings
    // and parameters share one width in practice; a mixed set resolves to the
    // widest (Bits64) so a legal 64-bit intermediate is never falsely flagged
    // as a narrow overflow.
    private static SmtExprEncoder.IntWidth DetermineOverflowWidth(
        List<(string Name, string TypeName, IReadOnlyList<CheckClause> AliasChecks)> bindings,
        FunctionDecl enclosingFunction,
        ModuleAnalysis analysis)
    {
        SmtExprEncoder.IntWidth? width = null;
        void Consider(SmtExprEncoder.IntWidth w)
        {
            if (w == SmtExprEncoder.IntWidth.Unset) return;
            if (width is null) width = w;
            else if (width != w) width = SmtExprEncoder.IntWidth.Bits64; // mixed → widest
        }

        foreach (var b in bindings)
            Consider(SmtExprEncoder.WidthForBaseType(b.TypeName));
        foreach (var p in enclosingFunction.Params)
            Consider(SmtExprEncoder.WidthForBaseType(analysis.ResolveBaseTypeName(p.Type.Name)));

        return width ?? SmtExprEncoder.IntWidth.Bits64;
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "Conjecture sampling generates property-test inputs to hunt counter-examples; it is not a security context. The seed is reported for reproducibility.")]
    private static object Sample(string typeName, Random rng, int caseIdx, int bindingIdx)
    {
        // Boundary-first: the first few cases hit the obvious special values
        // so failures find them deterministically, then drift into uniform
        // random territory. `caseIdx == 0` is an all-zero smoke case across
        // every binding; the remaining boundary cases rotate each binding
        // through the non-zero boundaries by its position, so every binding
        // deterministically sees all of them — no binding silently skips a
        // value, and none is pushed past the boundary set into the random
        // branch — while the pairs stay mixed instead of moving in lockstep.
        // With `bindingIdx == 0` this reduces to the original 0,1,2,3,4 order,
        // so the single-binding sample stream is unchanged.
        var boundaryIdx =
            caseIdx == 0 ? 0
            : caseIdx < BoundaryCount ? ((caseIdx - 1 + bindingIdx) % (BoundaryCount - 1)) + 1
            : caseIdx; // >= BoundaryCount → falls through to the random branch
        return typeName switch
        {
            // `Integer` and its explicit 64-bit spelling `Int64` share the wide
            // boundary set; `Int32` uses the narrower 32-bit boundaries so a
            // sampled value stays faithful to the declared width.
            // The width boundaries are the FULL runtime extremes (ADR-0009):
            // the earlier half-max clamps were engineered so even doubling a
            // sample couldn't overflow, which made the overflow defect
            // unwitnessable. Sampling `long.MaxValue` lets `n + n` / `n * 2`
            // surface the trap as a `Failed` counter-example.
            "Integer" or "Int64" => boundaryIdx switch
            {
                0 => (BigInteger)0,
                1 => (BigInteger)1,
                2 => (BigInteger)(-1),
                3 => (BigInteger)long.MaxValue,
                4 => (BigInteger)long.MinValue,
                _ => (BigInteger)(rng.Next(-1024, 1025)),
            },
            "Int32" => boundaryIdx switch
            {
                0 => (BigInteger)0,
                1 => (BigInteger)1,
                2 => (BigInteger)(-1),
                3 => (BigInteger)int.MaxValue,
                4 => (BigInteger)int.MinValue,
                _ => (BigInteger)(rng.Next(-1024, 1025)),
            },
            "Decimal" => boundaryIdx switch
            {
                0 => 0m,
                1 => 1m,
                2 => -1m,
                3 => 0.5m,
                4 => -0.5m,
                _ => RandomDecimal(rng),
            },
            "Boolean" => rng.Next(0, 2) == 0,
            _ => throw new InvalidOperationException($"no generator for {typeName}"),
        };
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "Conjecture sampling generates property-test inputs to hunt counter-examples; it is not a security context. The seed is reported for reproducibility.")]
    private static decimal RandomDecimal(Random rng)
    {
        // Build a fraction with a small denominator so the value is exactly
        // representable as a Decimal (avoids the precision-mismatch class
        // of false failures conjecture must not surface).
        var numerator = rng.Next(-1024, 1025);
        var denom = rng.Next(1, 17);
        return (decimal)numerator / denom;
    }

    private static string FormatAssignment(Dictionary<string, object> a) =>
        string.Join(", ", a.Select(kv => $"{kv.Key} = {kv.Value}"));

    /// <summary>
    /// Tiny tree-walking interpreter — covers the same expression surface as
    /// the SMT encoder, but produces concrete CLR values instead of Z3
    /// formulas.
    /// </summary>
    private sealed class Interpreter
    {
        private readonly FunctionDecl _enclosing;
        private readonly IReadOnlyDictionary<string, FunctionDecl> _functionsByName;
        // Runtime width every integer `+ - *` (and unary `-`) result is checked
        // at (ADR-0009). A result outside [MIN_w, MAX_w] is a reachable overflow
        // defect, surfaced as a DefectException the sample loop maps to Failed.
        private readonly SmtExprEncoder.IntWidth _overflowWidth;

        public Interpreter(
            FunctionDecl enclosing,
            IReadOnlyDictionary<string, FunctionDecl> functionsByName,
            SmtExprEncoder.IntWidth overflowWidth)
        {
            _enclosing = enclosing;
            _functionsByName = functionsByName;
            _overflowWidth = overflowWidth;
        }

        public object Eval(AstNode node, Dictionary<string, object> env)
        {
            switch (node)
            {
                case LiteralExpr lit:
                    return EvalLiteral(lit);
                case IdentifierExpr id:
                    if (!env.TryGetValue(id.Name, out var v))
                    {
                        throw new InterpreterUnknownException($"unbound `{id.Name}`");
                    }
                    return v;
                case BinaryExpr b:
                    return EvalBinary(b, env);
                case UnaryExpr u:
                    return EvalUnary(u, env);
                case IfExpr ife:
                    var c = Eval(ife.Condition, env);
                    if (c is not bool cb) throw new InterpreterUnknownException("if condition not bool");
                    return Eval(cb ? ife.ThenBranch : ife.ElseBranch, env);
                case CallExpr call:
                    return EvalCall(call, env);
                case ReturnStatement ret:
                    return Eval(ret.Value, env);
                default:
                    throw new InterpreterUnknownException($"expression form `{node.GetType().Name}`");
            }
        }

        public object EvalBlock(Block block, Dictionary<string, object> env)
        {
            var local = new Dictionary<string, object>(env, StringComparer.Ordinal);
            foreach (var stmt in block.Statements)
            {
                switch (stmt)
                {
                    case LetStatement let:
                        local[let.Name] = Eval(let.Value, local);
                        break;
                    case ReturnStatement ret:
                        return Eval(ret.Value, local);
                    case IfStatement ifs:
                        var c = Eval(ifs.Condition, local);
                        if (c is not bool cb) throw new InterpreterUnknownException("if condition not bool");
                        if (cb)
                        {
                            // Then-branch may early-return; reuse EvalBlock
                            // and propagate the value out of this block.
                            return EvalBlock(ifs.ThenBlock, local);
                        }
                        else if (ifs.ElseBlock is not null)
                        {
                            return EvalBlock(ifs.ElseBlock, local);
                        }
                        break;
                    default:
                        throw new InterpreterUnknownException($"statement `{stmt.GetType().Name}`");
                }
            }
            if (block.TrailingExpr is null)
            {
                throw new InterpreterUnknownException("block has no trailing value");
            }
            return Eval(block.TrailingExpr, local);
        }

        private static object EvalLiteral(LiteralExpr lit) => lit.Kind switch
        {
            LiteralKind.Integer => (object)BigInteger.Parse(lit.RawValue, NumberStyles.Integer, CultureInfo.InvariantCulture),
            LiteralKind.Decimal => decimal.Parse(lit.RawValue, NumberStyles.Float, CultureInfo.InvariantCulture),
            LiteralKind.Boolean => lit.RawValue is "true",
            _ => throw new InterpreterUnknownException($"literal kind {lit.Kind}"),
        };

        private object EvalBinary(BinaryExpr b, Dictionary<string, object> env)
        {
            // Short-circuit boolean operators
            if (b.Operator is "&&" or "and")
            {
                var l = Eval(b.Left, env);
                if (l is not bool lb) throw new InterpreterUnknownException("non-bool && operand");
                if (!lb) return false;
                var r = Eval(b.Right, env);
                return r is bool rb ? rb : throw new InterpreterUnknownException("non-bool && operand");
            }
            if (b.Operator is "||" or "or")
            {
                var l = Eval(b.Left, env);
                if (l is not bool lb) throw new InterpreterUnknownException("non-bool || operand");
                if (lb) return true;
                var r = Eval(b.Right, env);
                return r is bool rb ? rb : throw new InterpreterUnknownException("non-bool || operand");
            }

            var left = Eval(b.Left, env);
            var right = Eval(b.Right, env);

            switch (b.Operator)
            {
                case "+": return Add(left, right);
                case "-": return Sub(left, right);
                case "*": return Mul(left, right);
                case "/": return Div(left, right);  // may raise a division-by-zero defect
                case "==": return ValueEquals(left, right);
                case "!=": return !ValueEquals(left, right);
                case "<": return ValueCompare(left, right) < 0;
                case "<=": return ValueCompare(left, right) <= 0;
                case ">": return ValueCompare(left, right) > 0;
                case ">=": return ValueCompare(left, right) >= 0;
                default: throw new InterpreterUnknownException($"op `{b.Operator}`");
            }
        }

        private object EvalUnary(UnaryExpr u, Dictionary<string, object> env)
        {
            var v = Eval(u.Operand, env);
            return u.Operator switch
            {
                "-" => Neg(v),
                "!" or "not" => v is bool bb ? !bb : throw new InterpreterUnknownException("non-bool !"),
                _ => throw new InterpreterUnknownException($"unary `{u.Operator}`"),
            };
        }

        private object EvalCall(CallExpr call, Dictionary<string, object> env)
        {
            var name = call.Target switch
            {
                IdentifierExpr i => i.Name,
                QualifiedIdentifierExpr q => q.Parts[^1],
                _ => throw new InterpreterUnknownException("call target not name"),
            };
            if (!_functionsByName.TryGetValue(name, out var callee))
            {
                throw new InterpreterUnknownException($"call to `{name}` not in module");
            }
            if (callee.Body is null)
            {
                throw new InterpreterUnknownException($"`{name}` has no body");
            }
            if (callee.Params.Count != call.Arguments.Count)
            {
                // Defence against malformed AST or future syntax that lets a
                // call escape arity checking — throw a typed exception the
                // outer loop catches and surfaces as Unverified with a clear
                // detail, rather than letting the indexer below raise
                // IndexOutOfRangeException.
                throw new InterpreterUnknownException(
                    $"call to `{name}` has {call.Arguments.Count} arg(s); expected {callee.Params.Count}");
            }
            // Lexical scoping: the callee sees only its own parameters,
            // not the caller's locals or any conjecture-level bindings.
            // Arguments are still evaluated in the caller's `env`.
            var callEnv = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i < callee.Params.Count; i++)
            {
                callEnv[callee.Params[i].Name] = Eval(call.Arguments[i], env);
            }
            // #499 — an inlined callee's preconditions gate its return the
            // same way the enclosing function's do: a rejected argument means
            // the whole evaluation rejects this sample.
            RequireChecksPass(callee, callEnv, this);
            return EvalBlock(callee.Body, callEnv);
        }

        /// <summary>
        /// Evaluate a function's `check … rejects` preconditions against a
        /// bound parameter environment. A check evaluating to <c>false</c>
        /// means the function rejects this input — the sample is skipped via
        /// <see cref="SampleRejectedException"/> (#499). A check the
        /// interpreter cannot evaluate surfaces as the usual
        /// <see cref="InterpreterUnknownException"/> → Unverified.
        /// </summary>
        public static void RequireChecksPass(
            FunctionDecl fn, Dictionary<string, object> callEnv, Interpreter interp)
        {
            foreach (var check in fn.Checks)
            {
                var v = interp.Eval(check.Condition, callEnv);
                if (v is not bool vb)
                {
                    throw new InterpreterUnknownException(
                        $"check precondition on `{fn.Name}` did not evaluate to a boolean");
                }
                if (!vb) throw new SampleRejectedException();
            }
        }

        // Integer arithmetic is computed in unbounded BigInteger but then
        // range-checked against the runtime width (ADR-0009): a result the
        // generated `checked` code would throw on is a reachable overflow
        // defect, reported as a Failed counter-example rather than silently
        // treated as a true mathematical property. Decimal operands stay decimal.
        [SuppressMessage("Performance", "CA1859",
            Justification = "Returns BigInteger for Integer operands and decimal for Decimal operands; object is the intentional common return type.")]
        private object Add(object a, object b)
        {
            if (a is BigInteger ba && b is BigInteger bb) return GuardOverflow(ba + bb);
            return ToDecimal(a) + ToDecimal(b);
        }
        [SuppressMessage("Performance", "CA1859",
            Justification = "Returns BigInteger for Integer operands and decimal for Decimal operands; object is the intentional common return type.")]
        private object Sub(object a, object b)
        {
            if (a is BigInteger ba && b is BigInteger bb) return GuardOverflow(ba - bb);
            return ToDecimal(a) - ToDecimal(b);
        }
        [SuppressMessage("Performance", "CA1859",
            Justification = "Returns BigInteger for Integer operands and decimal for Decimal operands; object is the intentional common return type.")]
        private object Mul(object a, object b)
        {
            if (a is BigInteger ba && b is BigInteger bb) return GuardOverflow(ba * bb);
            return ToDecimal(a) * ToDecimal(b);
        }
        private static object Div(object a, object b)
        {
            // Exact division in Trulic always yields a Decimal regardless of
            // operand kinds (language reference §4.8.7: `5 / 2 == 2.5`, not `2`).
            // A zero divisor is a defect (ADR-0009): the generated code throws
            // DivideByZeroException, so the sampled input is a counter-example.
            var db = ToDecimal(b);
            if (db == 0) throw new DefectException(DefectKind.DivisionByZero, "divisor is zero");
            return ToDecimal(a) / db;
        }
        [SuppressMessage("Performance", "CA1859",
            Justification = "Returns BigInteger for Integer operands and decimal for Decimal operands; object is the intentional common return type.")]
        private object Neg(object v)
        {
            if (v is BigInteger bi) return GuardOverflow(-bi);
            if (v is decimal d) return -d;
            throw new InterpreterUnknownException($"cannot negate {v.GetType().Name}");
        }

        // Range-check an integer arithmetic result against the runtime width.
        private BigInteger GuardOverflow(BigInteger result)
        {
            var (min, max) = WidthBounds(_overflowWidth);
            if (result < min || result > max)
            {
                throw new DefectException(DefectKind.ArithmeticOverflow,
                    $"result {result} exceeds the {WidthName(_overflowWidth)} range");
            }
            return result;
        }
    }
}

internal sealed class InterpreterUnknownException : Exception
{
    public InterpreterUnknownException(string message) : base(message) { }
}

/// <summary>The closed defect category (ADR-0009): a partial operation the
/// runtime <em>throws</em> on. A sampled input that triggers one renders the
/// conjecture <c>Failed</c> with the defect named as the counter-example.</summary>
internal enum DefectKind
{
    ArithmeticOverflow,
    DivisionByZero,
    OutOfBoundsIndex,
}

internal static class DefectKindExtensions
{
    public static string Label(this DefectKind kind) => kind switch
    {
        DefectKind.ArithmeticOverflow => "arithmetic overflow",
        DefectKind.DivisionByZero => "division by zero",
        DefectKind.OutOfBoundsIndex => "out-of-bounds indexing",
        _ => "defect",
    };
}

/// <summary>
/// Control-flow signal for the conjecture sampler: evaluating a sampled input
/// reached a defect (ADR-0009) — an integer arithmetic intermediate exceeded
/// its runtime width, or a divisor / index was invalid. The generated code
/// throws on these, so the conjecture is a genuine counter-example, not an
/// interpreter limitation.
/// </summary>
internal sealed class DefectException : Exception
{
    public DefectException(DefectKind kind, string detail)
        : base(detail) => Kind = kind;

    public DefectKind Kind { get; }
}

/// <summary>
/// Control-flow signal for the conjecture sampler: a `check … rejects`
/// precondition rejected the sampled input, so the function never returns for
/// it and the sample is skipped rather than evaluated (#499).
/// </summary>
internal sealed class SampleRejectedException : Exception
{
    public SampleRejectedException() : base("sample rejected by check precondition") { }
}
