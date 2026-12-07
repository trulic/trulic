using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

public static class ProofRefusalPredicate
{
    public enum Kind
    {
        Operator,

        OutOfModule,

        ExternTaint,
    }

    public sealed record Refusal(string Reason, SourceLocation Location, Kind RefusalKind = Kind.Operator, string? ExternFqn = null);

    public static Refusal? Check(
        AstNode? proofWhere,
        IReadOnlyList<VerifyAssertion> proofAssertions,
        FunctionDecl enclosingFunction,
        ModuleDecl module)
        => Check(proofWhere, proofAssertions, enclosingFunction, module, ModuleAnalysis.Build(module));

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

        var buildsCase = BuildsPayloadCase(analysis);
        var taintWalker = new Walker(
            analysis, externTaint, module.Name, buildsCase, taintOnly: true);
        var taintRefusal = Walk(taintWalker, proofWhere, proofAssertions, enclosingFunction);
        if (taintRefusal is not null) return taintRefusal;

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
            if (_patternDepth > 0) return null;

            if (call.Target is QualifiedIdentifierExpr { Parts.Count: 2 } spelling
                && BuiltInConstructors.Named(spelling.Parts[0], spelling.Parts[1])
                    is { IsValue: false })
            {
                return null;
            }

            var (qualifier, name) = ResolveCalleeRef(call.Target);
            if (name is null) return null;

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

            if (!_byName.TryGetValue(name, out var callee))
            {
                if (_buildsPayloadCase(call)) return null;
                if (_taintOnly) return null;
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

            if (callee.Body is null)
            {
                if (_taintOnly) return null;
                return new Refusal(
                    $"call to `{name}` reaches a function with no visible body",
                    call.Location,
                    Kind.OutOfModule);
            }

            if (!_visiting.Add(name)) return null;
            try
            {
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
