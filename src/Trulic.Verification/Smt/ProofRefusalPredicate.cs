using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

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

    internal static Refusal? Check(
        BoundExpr? proofWhere,
        IReadOnlyList<BoundVerifyRow> proofAssertions,
        BoundFunctionDecl enclosingFunction,
        BoundModule hir,
        ExternTaintAnalyzer? externTaint = null,
        IReadOnlyList<BoundFunctionDecl>? extraFunctions = null)
    {
        ArgumentNullException.ThrowIfNull(proofAssertions);
        ArgumentNullException.ThrowIfNull(enclosingFunction);
        ArgumentNullException.ThrowIfNull(hir);
        var module = hir.Syntax;

        var buildsCase = BuildsPayloadCase(hir);
        var byName = FunctionsByName(hir);
        foreach (var extra in extraFunctions ?? [])
            byName.TryAdd(extra.Name, extra);
        var taintWalker = new Walker(
            hir, byName, externTaint, module.Name, buildsCase, taintOnly: true);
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

        if (enclosingFunction.SamplesDecoratedCommand)
            return new Refusal("the SMT tier cannot compose the union and the decorating command", enclosingFunction.Location);

        // Pass 2 — full walk: first widenable refusal (operator / out-of-module).
        var walker = new Walker(
            hir, byName, externTaint, module.Name, buildsCase);
        return Walk(walker, proofWhere, proofAssertions, enclosingFunction);
    }

    private static Dictionary<string, BoundFunctionDecl> FunctionsByName(BoundModule hir)
    {
        var byName = new Dictionary<string, BoundFunctionDecl>(StringComparer.Ordinal);
        foreach (var decl in hir.Declarations)
            if (decl is BoundFunctionDecl fn && !byName.ContainsKey(fn.Name))
                byName[fn.Name] = fn;
        return byName;
    }

    private static Func<BoundCall, bool> BuildsPayloadCase(BoundModule hir)
    {
        var analysis = hir.Analysis;
        var bareUnion = PayloadCaseConstruction.TableUnionOf(hir);
        var calls = PayloadCaseConstruction.CallsOf(analysis);
        return call => PayloadCaseConstruction.Of(call, analysis.EffectiveVariantsOf, bareUnion, calls) is not null;
    }

    private static Refusal? Walk(
        Walker walker,
        BoundExpr? proofWhere,
        IReadOnlyList<BoundVerifyRow> proofAssertions,
        BoundFunctionDecl enclosingFunction)
    {
        if (proofWhere is not null)
        {
            var r = walker.WalkNode(proofWhere);
            if (r is not null) return r;
        }

        foreach (var assertion in proofAssertions)
        {
            foreach (var input in assertion.Inputs)
            {
                var r = walker.WalkNode(input.Value);
                if (r is not null) return r;
            }

            var expectation = assertion.Expectation;
            if (!enclosingFunction.CommandEvents.IsEmpty && expectation.Emits is { } events)
            {
                foreach (var value in events)
                    if (walker.WalkNode(value) is { } refused) return refused;
                expectation = expectation with { Emits = null };
            }
            if (walker.WalkNode(expectation) is { } refusal) return refusal;
        }

        foreach (var (when, events) in enclosingFunction.CommandEvents)
        {
            if (walker.WalkNode(when) is { } condition) return condition;
            foreach (var value in events)
                if (walker.WalkNode(value) is { } refused) return refused;
        }
        foreach (var check in enclosingFunction.Checks)
        {
            var r = walker.WalkNode(check.Condition);
            if (r is not null) return r;
        }

        // The function body is invoked implicitly by every (args) tuple.
        return walker.WalkBody(enclosingFunction);
    }

    private sealed class Walker
    {
        private readonly BoundModule _hir;
        private readonly IReadOnlyDictionary<string, BoundFunctionDecl> _byName;
        private readonly ExternTaintAnalyzer? _externTaint;
        private readonly string _module;
        private readonly bool _taintOnly;
        private readonly Func<BoundCall, bool> _buildsPayloadCase;
        private readonly HashSet<string> _visiting = new(StringComparer.Ordinal);

        private int _patternDepth;
        private BoundFunctionDecl? _body;

        public Refusal? WalkBody(BoundFunctionDecl function)
        {
            var previous = _body;
            _body = function;
            try { return WalkNode(function.Body); }
            finally { _body = previous; }
        }

        public Walker(
            BoundModule hir,
            IReadOnlyDictionary<string, BoundFunctionDecl> byName,
            ExternTaintAnalyzer? externTaint,
            string module,
            Func<BoundCall, bool> buildsPayloadCase,
            bool taintOnly = false)
        {
            _buildsPayloadCase = buildsPayloadCase;
            _hir = hir;
            _byName = byName;
            _externTaint = externTaint;
            _module = module;
            _taintOnly = taintOnly;
        }

        public Refusal? WalkNode(BoundNode? node)
        {
            if (node is null) return null;
            if (node is BoundConversion conv)
                return WalkNode(conv.Operand);

            switch (node)
            {
                case BoundExpectation { Emits: not null } events when !_taintOnly:
                    return new Refusal("the SMT tier cannot check an `emits` expectation", events.Location);

                case BoundBinary { Operator: "<" or "<=" or ">" or ">=" } ordering
                    when !_taintOnly
                         && (HirBinder.Unwrap(ordering.Left) is BoundSome or BoundNone
                             || HirBinder.Unwrap(ordering.Right) is BoundSome or BoundNone):
                    return new Refusal(
                        $"this tier cannot state `{ordering.Operator}` over an `Option`: the sort it encodes "
                        + "carries no ordering",
                        ordering.Location);

                case BoundComparisonPattern { Operator: "<" or "<=" or ">" or ">=" } cmp
                    when !_taintOnly
                         && (HirBinder.Unwrap(cmp.Subject) is BoundSome or BoundNone
                             || HirBinder.Unwrap(cmp.Operand) is BoundSome or BoundNone):
                    return new Refusal(
                        $"this tier cannot state `{cmp.Operator}` over an `Option`: the sort it encodes "
                        + "carries no ordering",
                        cmp.Location);

                case BoundCall call:
                    foreach (var arg in call.Inputs.IsEmpty ? call.AllArguments : call.WrittenArguments)
                        if (WalkNode(arg) is { } argRefusal) return argRefusal;
                    if (call is { IsReceiverCall: true, Target: BoundDeclarationSymbol target })
                        return WalkCallee(target.Module, target.Name, call.Location, call);
                    return WalkCallTarget(call);

                case BoundIt subject when SubjectApplied(subject) is { } applied:
                    return WalkCallee(null, applied, subject.Location, call: null);

                case BoundFieldInit fa:
                    return WalkNode(fa.Value);

                case BoundMatch match:
                    if (!_taintOnly && match.IsFold)
                        return new Refusal("a structural fold can visit a tree of arbitrary depth", match.Location);
                    if (WalkNode(match.Subject) is { } subjRefusal) return subjRefusal;
                    var arms = _taintOnly
                        ? match.Arms.AsEnumerable()
                        : _hir.Owning(match).LiveArms(match).Select(live => live.Arm);
                    var armList = arms.ToList();
                    foreach (var arm in armList)
                    {
                        if (arm.Guard is not null && WalkNode(arm.Guard) is { } guardRefusal) return guardRefusal;
                        if (WalkNode(arm.Body) is { } bodyRefusal) return bodyRefusal;
                    }
                    _patternDepth++;
                    try
                    {
                        foreach (var arm in armList)
                            if (WalkNode(arm.Pattern) is { } patRefusal) return patRefusal;
                    }
                    finally { _patternDepth--; }
                    return null;

                case BoundTable table:
                    foreach (var input in table.Inputs)
                        if (WalkNode(input) is { } inputRefusal) return inputRefusal;
                    var rows = _taintOnly
                        ? table.Rows.AsEnumerable()
                        : _hir.Owning(table).LiveRows(table).Select(live => live.Row);
                    var rowList = rows.ToList();
                    foreach (var row in rowList)
                        if (WalkNode(row.Result) is { } resRefusal) return resRefusal;
                    _patternDepth++;
                    try
                    {
                        foreach (var row in rowList)
                            foreach (var pat in row.Patterns)
                                if (WalkNode(pat) is { } patRefusal) return patRefusal;
                    }
                    finally { _patternDepth--; }
                    return null;

                case BoundRecord record:
                    foreach (var field in record.Fields)
                        if (WalkNode(field) is { } fieldRefusal) return fieldRefusal;
                    return null;

                case BoundMap map:
                    foreach (var entry in map.Entries)
                    {
                        if (entry.Key is not null && WalkNode(entry.Key) is { } keyRefusal) return keyRefusal;
                        if (WalkNode(entry.Value) is { } valRefusal) return valRefusal;
                    }
                    return null;

                case BoundLet letStmt:
                    return WalkNode(letStmt.Value);

                default:
                    foreach (var child in HirWalk.Children(node))
                    {
                        if (child is BoundTypeRef or BoundTag) continue;
                        if (WalkNode(child) is { } r) return r;
                    }
                    return null;
            }
        }

        private Refusal? WalkCallTarget(BoundCall call)
        {
            if (call.Target is BoundIntrinsicSymbol { Name: var intrinsic } && !call.IsReceiverCall
                && SmtExprEncoder.RefusalReasonFor(intrinsic) is { } reason)
                return _taintOnly ? null : new Refusal($"`{intrinsic}` is refused: {reason}", call.Location);
            if (SmtTimeLiteral.Of(call) is not null) return null;
            var callee = HirBinder.Unwrap(call.Callee);
            if (callee is BoundPath { Parts.Length: 2 } spelling
                && BuiltInConstructors.Named(spelling.Parts[0], spelling.Parts[1])
                    is { IsValue: false })
            {
                return null;
            }

            var (qualifier, name) = callee is BoundIt subject
                ? (null, SubjectApplied(subject))
                : ResolveCalleeRef(call, callee);
            if (name is null) return null;
            return WalkCallee(qualifier, name, call.Location, call);
        }

        /// <summary>The name of the function the subject <c>it</c> of a row applies, or null when it applies none.</summary>
        private string? SubjectApplied(BoundIt subject) =>
            subject.Applied is BoundDeclarationSymbol { Name: var name } ? name
                : _hir.SubjectReadByName(subject);

        /// <summary>The first refusal a call of the function <paramref name="name"/> at <paramref name="at"/> meets:
        /// <paramref name="call"/> is the call, or null for a bare <c>it</c> that applies a function taking no
        /// arguments.</summary>
        private Refusal? WalkCallee(string? qualifier, string name, SourceLocation at, BoundCall? call)
        {
            if (_patternDepth > 0) return null;

            if (_externTaint is not null
                && _externTaint.CallReachesExtern(qualifier, name, _module, out var externFqn))
            {
                var externName = externFqn ?? name;
                return new Refusal(
                    $"call to `{name}` transitively reaches extern `{externName}`{_externTaint.TrustedBecause(externName)}, whose body the SMT encoder cannot see through; " +
                    "use `verify` rows (they execute against the bundled implementation)",
                    at,
                    Kind.ExternTaint,
                    externName);
            }

            if (call is { IsReceiverCall: true, Target: BoundDeclarationSymbol target } && target.Module != _module
                || !_byName.TryGetValue(name, out var callee))
            {
                if (call is not null && _buildsPayloadCase(call)) return null;
                if (call is { Arguments.Length: 1, IsReceiverCall: false }
                    && _body is { EffectiveRejects: not null, Synthesized: false }
                    && _hir.Analysis.AliasCall(call.Callee.Syntax) is not null
                    && LandingSites.TypesAt(call.Syntax, _hir.Analysis).Any(landing =>
                        RejectionChannels.AcceptedAt(_body.ChannelsIn(_hir.Analysis.RejectionDomains),
                            landing.Type, landing.Declaring, _hir.Analysis).Count > 0))
                    return null;
                if (_taintOnly) return null;
                if (call is not null && _hir.Analysis.AliasCall(call.Callee.Syntax) is not null)
                    return new Refusal($"`{name}(…)` runs the checks of `{name}`, which the proof does not follow here", at);
                if (call is not null && VariantsOwner(call) is { } owner)
                {
                    return new Refusal(
                        $"`{name}` is a case of `{owner}` with a payload, which this tier does not encode",
                        at,
                        Kind.OutOfModule);
                }
                return new Refusal(
                    $"call to `{name}` reaches a function whose body is not visible in this module",
                    at,
                    Kind.OutOfModule);
            }

            if (callee.Kind == FunctionKind.Extern)
            {
                var fqn = _module + "." + name;
                return new Refusal(
                    $"call to `{name}` reaches extern `{name}`, whose body the SMT encoder cannot see through; " +
                    "use `verify` rows (they execute against the bundled implementation)",
                    at,
                    Kind.ExternTaint,
                    fqn);
            }

            if (callee.Body is null)
            {
                if (_taintOnly) return null;
                return new Refusal(
                    $"call to `{name}` reaches a function with no visible body",
                    at,
                    Kind.OutOfModule);
            }

            if (!_visiting.Add(name)) return null;
            try
            {
                foreach (var check in callee.Checks)
                {
                    var cr = WalkNode(check.Condition);
                    if (cr is not null) return cr;
                }
                return WalkBody(callee);
            }
            finally
            {
                _visiting.Remove(name);
            }
        }

        private static string? VariantsOwner(BoundCall call)
        {
            var callee = HirBinder.Unwrap(call.Callee);
            if (callee is BoundPath { Parts: [.., var owner, "Variants", _] })
                return owner;
            return null;
        }

        private static (string? Qualifier, string? Name) ResolveCalleeRef(BoundCall call, BoundExpr callee)
        {
            switch (callee)
            {
                case BoundReference r:
                    return (null, r.Name);
                case BoundPath p when p.Parts.Length >= 2:
                    return (string.Join(".", p.Parts.Take(p.Parts.Length - 1)), p.Parts[p.Parts.Length - 1]);
                case BoundPath p when p.Parts.Length == 1:
                    return (null, p.Parts[0]);
                case BoundMemberAccess member when call.DottedTarget is not null:
                {
                    var parts = CollectDottedParts(member);
                    if (parts is { Count: >= 2 })
                        return (string.Join(".", parts.Take(parts.Count - 1)), parts[parts.Count - 1]);
                    return (null, null);
                }
                default:
                    return (null, null);
            }
        }

        private static List<string>? CollectDottedParts(BoundExpr expr)
        {
            expr = HirBinder.Unwrap(expr);
            switch (expr)
            {
                case BoundReference r:
                    return [r.Name];
                case BoundPath p:
                    return [.. p.Parts];
                case BoundMemberAccess m:
                    var prefix = CollectDottedParts(m.Object);
                    if (prefix is null) return null;
                    prefix.Add(m.Member);
                    return prefix;
                default:
                    return null;
            }
        }
    }
}
