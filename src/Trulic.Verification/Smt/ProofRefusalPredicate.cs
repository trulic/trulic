using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Static AST walk that decides whether the SMT tier can soundly attempt a
/// <c>proof</c>. The walk runs <em>before</em> any Z3 invocation; per #268
/// this is a soundness gate, not an optimisation. A refused proof is
/// reported as <c>TRULIC3006</c> (<see cref="Compiler.Diagnostics.DiagnosticCodes.ProofRefusedNonExactOperation"/>)
/// and produces a <c>refused</c> verification outcome.
///
/// <para>The predicate refuses a proof when any subexpression reachable from
/// the proof body (its assertions, its <c>where</c> clause, the enclosing
/// function's body, and any function transitively called from those) matches
/// one of the categories #268 names:</para>
/// <list type="bullet">
///   <item>The Trulic <c>/</c> operator over <see cref="LiteralKind.Decimal"/>
///         operands, which under the <c>Decimal</c>-as-<c>Real</c> encoding
///         would let the solver accept a model the runtime would round or
///         reject.</item>
///   <item>The <see cref="RoundedDivisionExpr"/> form in any of its modes
///         (<c>HalfUp</c>, <c>HalfEven</c>, <c>Floor</c>, <c>Ceiling</c>,
///         <c>HalfDown</c>, <c>Truncate</c>, <c>Away</c>).</item>
///   <item>A function call whose target is not resolvable inside the visible
///         module — extern or imported functions the walk cannot inspect.</item>
/// </list>
///
/// <para>Detection runs purely on AST shape, with no type inference and no
/// solver call. A future widening (interval analysis closing some <c>/</c>
/// cases, fixed-point bit-vector tier accepting some <c>rounded</c> cases)
/// can relax the predicate without changing its contract — the gate stays a
/// pure AST walk, only the accept set grows.</para>
/// </summary>
public static class ProofRefusalPredicate
{
    /// <summary>The reason a proof was refused, along with the source span
    /// of the offending sub-expression for diagnostics.</summary>
    public sealed record Refusal(string Reason, SourceLocation Location);

    /// <summary>
    /// Decide whether the given proof can be dispatched to the SMT encoder.
    /// Returns <c>null</c> when no refusing construct is reachable; otherwise
    /// the first refusal hit during the walk (left-to-right, depth-first).
    /// </summary>
    /// <param name="proofWhere">The proof's <c>where</c> clause, if any.</param>
    /// <param name="proofAssertions">The proof's assertion rows.</param>
    /// <param name="enclosingFunction">The function the proof attaches to; its
    /// body is encoded implicitly by every assertion's <c>(args)</c> tuple
    /// and so is walked here too.</param>
    /// <param name="module">The module the function lives in, used to resolve
    /// in-module function calls so the walk can recurse into their bodies.</param>
    public static Refusal? Check(
        AstNode? proofWhere,
        IReadOnlyList<VerifyAssertion> proofAssertions,
        FunctionDecl enclosingFunction,
        ModuleDecl module)
        => Check(proofWhere, proofAssertions, enclosingFunction, module, ModuleAnalysis.Build(module));

    /// <summary>
    /// Internal overload accepting a pre-built <see cref="ModuleAnalysis"/>
    /// so the dispatcher can amortise dictionary construction across every
    /// proof in the same module.
    /// </summary>
    internal static Refusal? Check(
        AstNode? proofWhere,
        IReadOnlyList<VerifyAssertion> proofAssertions,
        FunctionDecl enclosingFunction,
        ModuleDecl module,
        ModuleAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(proofAssertions);
        ArgumentNullException.ThrowIfNull(enclosingFunction);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(analysis);

        var walker = new Walker(analysis.FunctionsByName);

        if (proofWhere is not null)
        {
            var r = walker.WalkExpression(proofWhere);
            if (r is not null) return r;
        }

        foreach (var assertion in proofAssertions)
        {
            foreach (var input in assertion.Inputs)
            {
                var r = walker.WalkExpression(input);
                if (r is not null) return r;
            }

            var expectation = assertion.Expected;
            if (expectation.EqualityValue is { } eq)
            {
                var r = walker.WalkExpression(eq);
                if (r is not null) return r;
            }
            if (expectation.RejectsValue is { } rej)
            {
                var r = walker.WalkExpression(rej);
                if (r is not null) return r;
            }
        }

        // The function body is invoked implicitly by every (args) tuple.
        if (enclosingFunction.Body is { } body)
        {
            var r = walker.WalkBlock(body);
            if (r is not null) return r;
        }

        return null;
    }

    private sealed class Walker
    {
        private readonly IReadOnlyDictionary<string, FunctionDecl> _byName;
        private readonly HashSet<string> _visiting = new(StringComparer.Ordinal);

        public Walker(IReadOnlyDictionary<string, FunctionDecl> byName) => _byName = byName;

        public Refusal? WalkExpression(AstNode? node)
        {
            if (node is null) return null;

            switch (node)
            {
                case RoundedDivisionExpr rd:
                    return new Refusal(
                        $"`rounded {rd.RoundingMode} to {rd.DecimalPlaces}` is not exact under the Decimal→Real encoding",
                        rd.Location);

                case BinaryExpr b when b.Operator == "/":
                    if (IsTriviallyExactDivision(b))
                    {
                        var leftR = WalkExpression(b.Left);
                        if (leftR is not null) return leftR;
                        return WalkExpression(b.Right);
                    }
                    return new Refusal(
                        "`/` over Decimal is refused unless the operands are statically exact",
                        b.Location);

                case BinaryExpr b:
                    return WalkExpression(b.Left) ?? WalkExpression(b.Right);

                case UnaryExpr u:
                    return WalkExpression(u.Operand);

                case CallExpr call:
                    foreach (var arg in call.Arguments)
                    {
                        var r = WalkExpression(arg);
                        if (r is not null) return r;
                    }
                    return WalkCallTarget(call);

                case MemberAccessExpr m:
                    return WalkExpression(m.Object);

                case IndexExpr i:
                    return WalkExpression(i.Collection) ?? WalkExpression(i.Index);

                case WithExpr w:
                    var wr = WalkExpression(w.Base);
                    if (wr is not null) return wr;
                    foreach (var a in w.Assignments)
                    {
                        var r = WalkExpression(a);
                        if (r is not null) return r;
                    }
                    return null;

                case FieldAssignment fa:
                    return WalkExpression(fa.Value);

                case IndexedFieldAssignment ifa:
                    foreach (var s in ifa.Segments)
                    {
                        if (s.Index is { } idx)
                        {
                            var r = WalkExpression(idx);
                            if (r is not null) return r;
                        }
                    }
                    return WalkExpression(ifa.Value);

                case MatchExpr m:
                    var rs = WalkExpression(m.Subject);
                    if (rs is not null) return rs;
                    foreach (var arm in m.Arms)
                    {
                        var pr = WalkExpression(arm.Pattern);
                        if (pr is not null) return pr;
                        var gr = WalkExpression(arm.Guard);
                        if (gr is not null) return gr;
                        var br = WalkExpression(arm.Body);
                        if (br is not null) return br;
                    }
                    return null;

                case TableExpr t:
                    foreach (var v in t.InputVars)
                    {
                        var r = WalkExpression(v);
                        if (r is not null) return r;
                    }
                    foreach (var row in t.Rows)
                    {
                        foreach (var p in row.Patterns)
                        {
                            var r = WalkExpression(p);
                            if (r is not null) return r;
                        }
                        var rr = WalkExpression(row.Result);
                        if (rr is not null) return rr;
                    }
                    return null;

                case ConstructExpr c:
                    foreach (var a in c.Assignments)
                    {
                        var r = WalkExpression(a);
                        if (r is not null) return r;
                    }
                    return null;

                case SomeExpr s:
                    return WalkExpression(s.Value);

                case IfExpr ife:
                    return WalkExpression(ife.Condition)
                        ?? WalkExpression(ife.ThenBranch)
                        ?? WalkExpression(ife.ElseBranch);

                case ReturnStatement ret2:
                    return WalkExpression(ret2.Value);

                case ListExpr l:
                    foreach (var e in l.Elements)
                    {
                        var r = WalkExpression(e);
                        if (r is not null) return r;
                    }
                    return null;

                case LambdaExpr la:
                    return WalkExpression(la.Body);

                case Block bl:
                    return WalkBlock(bl);

                // Leaf cases: literals, identifiers, none — never refused.
                default:
                    return null;
            }
        }

        public Refusal? WalkBlock(Block block)
        {
            foreach (var stmt in block.Statements)
            {
                var r = WalkStatement(stmt);
                if (r is not null) return r;
            }
            return WalkExpression(block.TrailingExpr);
        }

        private Refusal? WalkStatement(AstNode stmt)
        {
            switch (stmt)
            {
                case LetStatement let:
                    return WalkExpression(let.Value);
                case ReturnStatement ret:
                    return WalkExpression(ret.Value);
                case RejectStatement rej:
                    return WalkExpression(rej.Error);
                case EmitStatement em:
                    return WalkExpression(em.Event);
                case IfStatement ifs:
                    var rc = WalkExpression(ifs.Condition);
                    if (rc is not null) return rc;
                    var rt = WalkBlock(ifs.ThenBlock);
                    if (rt is not null) return rt;
                    return ifs.ElseBlock is null ? null : WalkBlock(ifs.ElseBlock);
                case ExprStatement es:
                    return WalkExpression(es.Expression);
                default:
                    return WalkExpression(stmt);
            }
        }

        private Refusal? WalkCallTarget(CallExpr call)
        {
            var name = ResolveCalleeName(call.Target);
            if (name is null) return null;

            // In-module function call: recurse into its body so we catch
            // transitive non-exact ops through #268's category (4).
            if (!_byName.TryGetValue(name, out var callee))
            {
                // Out-of-module / intrinsic: conservative refuse. Without
                // visibility we cannot prove the callee exact under the
                // Real encoding.
                return new Refusal(
                    $"call to `{name}` reaches a function whose body is not visible in this module",
                    call.Location);
            }

            // Extern functions have no body the encoder can walk; their
            // behaviour is opaque under any encoding, so refuse.
            if (callee.Kind == FunctionKind.Extern || callee.Body is null)
            {
                return new Refusal(
                    $"call to `{name}` reaches an extern declaration whose body is not visible in this module",
                    call.Location);
            }

            // Recursion ban (#278) means the visiting-set is for defence
            // against malformed source, not for real cycles.
            if (!_visiting.Add(name)) return null;
            try
            {
                return WalkBlock(callee.Body);
            }
            finally
            {
                _visiting.Remove(name);
            }
        }

        private static string? ResolveCalleeName(AstNode target) => target switch
        {
            IdentifierExpr i => i.Name,
            QualifiedIdentifierExpr q => q.Parts[^1],
            _ => null,
        };

        private static bool IsTriviallyExactDivision(BinaryExpr div)
        {
            // `x / 1` is the identity. `x / <integer literal>` is exact under
            // Z3 Int semantics but not under the Decimal→Real encoding, so we
            // only short-circuit the / by 1 case for now. Anything more
            // ambitious is deferred to interval analysis (out of scope here).
            if (div.Right is LiteralExpr lit
                && (lit.Kind == LiteralKind.Integer || lit.Kind == LiteralKind.Decimal)
                && IsLiteralOne(lit))
            {
                return true;
            }
            return false;
        }

        private static bool IsLiteralOne(LiteralExpr lit)
        {
            var raw = lit.RawValue;
            if (raw == "1" || raw == "1.0") return true;
            // Be a little forgiving: `1.00`, `1.000`, etc.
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
}
