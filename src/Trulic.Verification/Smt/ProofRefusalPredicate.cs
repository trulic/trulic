using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Declines unsupported constructs before a quantified proof enters the solver.
/// Typed arithmetic, quantization and explicit conversions are encoded by
/// <see cref="SmtExprEncoder"/> with their operational defect obligations.
/// </summary>
public static class ProofRefusalPredicate
{
    /// <summary>What kind of construct blocked the proof.</summary>
    public enum Kind
    {
        /// <summary>An operator the current typed encoding cannot express.</summary>
        Operator,

        /// <summary>A call into a function whose body the module cannot see
        /// (an imported pure helper not yet inlinable, #66). Maps to
        /// <c>Refused</c> — also "can't-yet".</summary>
        OutOfModule,

        /// <summary>A call that transitively reaches an <c>extern</c>. Maps to
        /// <c>Unverified</c> / <c>ExternTaint</c> / TRULIC3013 — a permanent
        /// "can't-ever".</summary>
        ExternTaint,
    }

    /// <summary>The reason a proof was refused, along with the source span
    /// of the offending sub-expression for diagnostics. For
    /// <see cref="Kind.ExternTaint"/>, <see cref="ExternFqn"/> names the
    /// reached extern.</summary>
    public sealed record Refusal(string Reason, SourceLocation Location, Kind RefusalKind = Kind.Operator, string? ExternFqn = null);

    /// <summary>
    /// Decide whether the given proof can be dispatched to the SMT encoder.
    /// Returns <c>null</c> when no refusing construct is reachable. Extern
    /// taint takes precedence: if any reachable call crosses the extern
    /// boundary, that <see cref="Kind.ExternTaint"/> refusal is returned even
    /// when a widenable refusal (Decimal operator, out-of-module call) appears
    /// earlier in the walk — a permanent "can't-ever" must not be masked by a
    /// "can't-yet". Otherwise the first refusal hit during the walk
    /// (left-to-right, depth-first) is returned.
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
    /// proof in the same module. When <paramref name="externTaint"/> is
    /// supplied, out-of-module calls that transitively reach an <c>extern</c>
    /// are reported as <see cref="Kind.ExternTaint"/> rather than collapsed
    /// into the generic out-of-module refusal — the cross-module resolution
    /// that distinguishes an imported extern from an imported pure helper.
    /// </summary>
    internal static Refusal? Check(
        AstNode? proofWhere,
        IReadOnlyList<VerifyAssertion> proofAssertions,
        FunctionDecl enclosingFunction,
        ModuleDecl module,
        ModuleAnalysis analysis,
        ExternTaintAnalyzer? externTaint = null)
    {
        ArgumentNullException.ThrowIfNull(proofAssertions);
        ArgumentNullException.ThrowIfNull(enclosingFunction);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(analysis);

        // Pass 1 — extern taint only. The permanent "can't-ever" classification
        // (Unverified / TRULIC3013) must win over any widenable refusal that the
        // depth-first walk would otherwise hit first.
        var buildsCase = BuildsPayloadCase(analysis);
        var taintWalker = new Walker(
            analysis, externTaint, module.Name, buildsCase, taintOnly: true);
        var taintRefusal = Walk(taintWalker, proofWhere, proofAssertions, enclosingFunction);
        if (taintRefusal is not null) return taintRefusal;

        // Pass 1.5 — extern taint the AST walk cannot see. The cross-module
        // taint analysis flows over body AND check-clause edges, but the walk
        // above only descends into bodies — so an extern reached solely
        // through a `check` clause (the enclosing function's own, or a
        // transitive callee's) escapes it. Query the analyzer for the
        // enclosing function directly so the proof verdict stays consistent
        // with docs/TRULIC3013 `reachesExtern`: without this, the same
        // function would be documented as permanently undischargeable while
        // its proof gets dispatched and possibly verified. Runs after pass 1
        // so the precise call-site location wins whenever the walk can see
        // the offending call.
        if (externTaint is not null
            && externTaint.ReachedExtern(module.Name + "." + enclosingFunction.Name) is { } reachedExtern)
        {
            return new Refusal(
                $"function `{enclosingFunction.Name}` transitively reaches extern `{reachedExtern}`{externTaint.TrustedBecause(reachedExtern)} through a check clause, " +
                "whose body the SMT encoder cannot see through; " +
                "use `verify` rows (they execute against the bundled implementation)",
                enclosingFunction.Location,
                Kind.ExternTaint,
                reachedExtern);
        }

        // Pass 2 — full walk: first widenable refusal (operator / out-of-module).
        var walker = new Walker(
            analysis, externTaint, module.Name, buildsCase);
        return Walk(walker, proofWhere, proofAssertions, enclosingFunction);
    }

    /// <summary>Whether a call builds an inline case with a payload
    /// (<see cref="PayloadCaseConstruction"/>), which the encoder states as the
    /// case's constructor (#744): no function, so nothing out of the module.</summary>
    private static Func<CallExpr, bool> BuildsPayloadCase(ModuleAnalysis analysis)
    {
        var bareUnion = PayloadCaseConstruction.TableUnionOf(analysis);
        var calls = PayloadCaseConstruction.CallsOf(analysis);
        return call => PayloadCaseConstruction.Of(call, analysis.EffectiveVariantsOf, bareUnion, calls) is not null;
    }

    private static Refusal? Walk(
        Walker walker,
        AstNode? proofWhere,
        IReadOnlyList<VerifyAssertion> proofAssertions,
        FunctionDecl enclosingFunction)
    {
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

        // The enclosing function's own `check … rejects` preconditions are
        // assumed as antecedents by the encoder (#499), so a refusing construct
        // in a check (a non-exact `/`, an out-of-module or extern call) would
        // otherwise be encoded — or silently dropped — behind the gate. Walk
        // the check conditions here so such proofs refuse rather than dispatch.
        foreach (var check in enclosingFunction.Checks)
        {
            var r = walker.WalkExpression(check.Condition);
            if (r is not null) return r;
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
        private readonly ModuleAnalysis _analysis;
        private readonly IReadOnlyDictionary<string, FunctionDecl> _byName;
        private readonly ExternTaintAnalyzer? _externTaint;
        private readonly string _module;
        private readonly bool _taintOnly;
        private readonly Func<CallExpr, bool> _buildsPayloadCase;
        private readonly HashSet<string> _visiting = new(StringComparer.Ordinal);

        /// <summary>
        /// How many PATTERN edges the walk is currently inside. A pattern head
        /// is a binder, so call resolution is suppressed below this depth
        /// while the operation-shape refusals keep reading the text (#979).
        /// </summary>
        private int _patternDepth;

        public Walker(
            ModuleAnalysis analysis,
            ExternTaintAnalyzer? externTaint,
            string module,
            Func<CallExpr, bool> buildsPayloadCase,
            bool taintOnly = false)
        {
            _buildsPayloadCase = buildsPayloadCase;
            _analysis = analysis;
            _byName = analysis.FunctionsByName;
            _externTaint = externTaint;
            _module = module;
            // Taint-only mode: walk past widenable refusals (Decimal operators,
            // out-of-module calls) and report only extern-taint refusals, so
            // the caller can give extern taint precedence.
            _taintOnly = taintOnly;
        }

        public Refusal? WalkExpression(AstNode? node)
        {
            if (node is null) return null;

            switch (node)
            {
                case RoundedExpr rounded:
                {
                    return WalkExpression(rounded.Operand)
                        ?? (rounded.Increment is null ? null : WalkExpression(rounded.Increment));
                }

                case BinaryExpr b when b.Operator == "/":
                    return WalkExpression(b.Left) ?? WalkExpression(b.Right);

                // An ordering over `Some(…)` or `None` orders two `Option`
                // values (#1148). The encoder states no `Option` sort with an
                // order, so the claim is refused, as a typed `Option` operand is.
                case BinaryExpr { Operator: "<" or "<=" or ">" or ">=" } ordering
                    when !_taintOnly
                         && (ordering.Left is SomeExpr or NoneExpr || ordering.Right is SomeExpr or NoneExpr):
                    return new Refusal(
                        $"this tier cannot state `{ordering.Operator}` over an `Option`: the sort it encodes "
                        + "carries no ordering",
                        ordering.Location);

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

                // This walk asks TWO questions, and a pattern answers only one
                // of them (#979). "Does this reach an extern" is an EDGE
                // question, and a pattern is a binder: `Hash(a) =>` parses as
                // a call over `Hash` and destructures the subject, so reading
                // it as a call refused a proof for a boundary the emitted
                // switch never crosses — and contradicted the `reachesExtern`
                // the docs publish. "Does this text hold an operation the
                // encoder cannot model" is a question about the TEXT, and a
                // pattern is text the encoder still reads, so an operation it
                // cannot model written there must still refuse.
                //
                // So both edges are walked, and the pattern edges are walked
                // with call resolution suppressed (see WalkCallTarget). The
                // node kinds themselves come from the shared walk, which
                // partitions Children into the two sets.
                //
                // The full walk reads only the arms and rows the emitter keeps:
                // one it drops never runs and the encoder never reads it
                // (§3.15.12). The taint pass reads every arm, as the call graph
                // behind `reachesExtern` does, so its refusal names the call.
                case MatchExpr or TableExpr:
                    AstNode kept = _taintOnly ? node : node switch
                    {
                        MatchExpr match => match with { Arms = [.. MatchArmSubsumption.LiveArms(match, _analysis).Select(live => live.Arm)] },
                        TableExpr table => table with { Rows = [.. MatchArmSubsumption.LiveRows(table, _analysis).Select(live => live.Row)] },
                        _ => node,
                    };
                    foreach (var child in AstWalk.EvaluatedChildren(kept))
                    {
                        var r = WalkExpression(child);
                        if (r is not null) return r;
                    }
                    _patternDepth++;
                    try
                    {
                        foreach (var pattern in AstWalk.PatternChildren(kept))
                        {
                            var r = WalkExpression(pattern);
                            if (r is not null) return r;
                        }
                    }
                    finally
                    {
                        _patternDepth--;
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

                // A match arm whose body is a statement reads it as a block
                // reads that statement.
                case ReturnStatement or ExprStatement or LetStatement or RejectStatement or EmitStatement or IfStatement:
                    return WalkStatement(node);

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
            // Inside a pattern the head is a BINDER, so it resolves against
            // the subject's variants and never against a function of the same
            // name (ADR-0030). Resolving it here refused a proof for an extern
            // the emitted switch never calls (#979). The arguments are already
            // walked by the caller, so the operation-shape refusals still see
            // every subterm a pattern holds.
            //
            // The suppression covers the whole pattern SUBTREE, not the head
            // alone, so a call in a relational pattern operand — `(> Limit(x))`
            // — resolves to no callee either, and neither its extern reach nor
            // its callee's body reaches this gate. The host bounds that
            // silence: C# requires a constant pattern, so a pattern operand
            // holding a call does not emit, and no such program reaches a
            // discharge. `probes/874-a-pattern-division-needs-a-constant`
            // records that line and owns any move of it — the same bound
            // `CallGraph.CollectCalleeRefs` cites for the same skip.
            if (_patternDepth > 0) return null;

            // A built-in scalar's constructor is a VALUE SPELLING, not a call
            // to a function this module could show a body for. Reading it as
            // one refused the proof naming `Months` — a name that says neither
            // which type nor which member, and hides the encoder's own reason
            // for the member the span is handed to (#798).
            if (call.Target is QualifiedIdentifierExpr { Parts.Count: 2 } spelling
                && BuiltInConstructors.Named(spelling.Parts[0], spelling.Parts[1])
                    is { IsValue: false })
            {
                return null;
            }

            var (qualifier, name) = ResolveCalleeRef(call.Target);
            if (name is null) return null;

            // Cross-module extern reach takes precedence: if the callee is — or
            // transitively reaches — an extern, the proof can never be
            // discharged symbolically. This is the permanent "can't-ever" line,
            // reported distinctly from the widenable refusals below.
            if (_externTaint is not null
                && _externTaint.CallReachesExtern(qualifier, name, _module, out var externFqn))
            {
                var externName = externFqn ?? name;
                return new Refusal(
                    $"call to `{name}` transitively reaches extern `{externName}`{_externTaint.TrustedBecause(externName)}, whose body the SMT encoder cannot see through; " +
                    "use `verify` rows (they execute against the bundled implementation)",
                    call.Location,
                    Kind.ExternTaint,
                    externName);
            }

            // In-module function call: recurse into its body so we catch
            // transitive non-exact ops through #268's category (4).
            if (!_byName.TryGetValue(name, out var callee))
            {
                // Out-of-module / intrinsic: conservative refuse. Without
                // visibility we cannot prove the callee exact under the
                // Real encoding. Not a taint — the extern-aware check above
                // already ruled that out.
                // A call that builds a case with a payload is no function at
                // all: the encoder states the case's constructor (#744).
                if (_buildsPayloadCase(call)) return null;
                if (_taintOnly) return null;
                // `Union.Variants.Case(…)` that builds no case this tier reads
                // (an arity the case does not take) still names what it is.
                if (call.Target is QualifiedIdentifierExpr { Parts: [.., var owner, "Variants", _] })
                {
                    return new Refusal(
                        $"`{name}` is a case of `{owner}` with a payload, which this tier does not encode",
                        call.Location,
                        Kind.OutOfModule);
                }
                return new Refusal(
                    $"call to `{name}` reaches a function whose body is not visible in this module",
                    call.Location,
                    Kind.OutOfModule);
            }

            // A genuine extern has no body the encoder can walk; its behaviour
            // is opaque under any encoding. Even without the cross-module taint
            // analyzer, an in-module extern is known here via _byName.
            if (callee.Kind == FunctionKind.Extern)
            {
                var fqn = _module + "." + name;
                return new Refusal(
                    $"call to `{name}` reaches extern `{name}`, whose body the SMT encoder cannot see through; " +
                    "use `verify` rows (they execute against the bundled implementation)",
                    call.Location,
                    Kind.ExternTaint,
                    fqn);
            }

            // A bodyless non-extern function is degenerate (the parser requires
            // a body for pure/contextual); there is nothing to inspect, so
            // refuse generically rather than mislabel it extern taint.
            if (callee.Body is null)
            {
                if (_taintOnly) return null;
                return new Refusal(
                    $"call to `{name}` reaches a function with no visible body",
                    call.Location,
                    Kind.OutOfModule);
            }

            // Recursion ban (#278) means the visiting-set is for defence
            // against malformed source, not for real cycles.
            if (!_visiting.Add(name)) return null;
            try
            {
                // The callee's own preconditions are assumed when its body is
                // inlined (#499), so a refusing construct in a callee check must
                // refuse the whole proof — mirror the enclosing-function walk.
                foreach (var check in callee.Checks)
                {
                    var cr = WalkExpression(check.Condition);
                    if (cr is not null) return cr;
                }
                return WalkBlock(callee.Body);
            }
            finally
            {
                _visiting.Remove(name);
            }
        }

        // Intrinsic member calls (`xs.first()`, `.Length`) surface as a
        // MemberAccessExpr target and are deliberately ignored — they are
        // built-in collection operations, not user functions or externs. The
        // dispatcher lowers UFCS extern calls to direct calls before discharge,
        // so a real extern reached through `data.Hash()` is already a plain
        // IdentifierExpr / QualifiedIdentifierExpr target by the time it
        // reaches here.
        private static (string? Qualifier, string? Name) ResolveCalleeRef(AstNode target) => target switch
        {
            IdentifierExpr i => (null, i.Name),
            QualifiedIdentifierExpr q when q.Parts.Count >= 2 =>
                (string.Join(".", q.Parts.Take(q.Parts.Count - 1)), q.Parts[^1]),
            QualifiedIdentifierExpr q => (null, q.Parts[0]),
            _ => (null, null),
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
