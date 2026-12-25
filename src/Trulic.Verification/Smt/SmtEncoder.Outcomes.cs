using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Z3Exception = Microsoft.Z3.Z3Exception;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Verification.Coverage;
using Trulic.Compiler.Lowering;

namespace Trulic.Verification.Smt;

internal sealed partial class SmtEncoder
{
    private sealed record RecordCheckAssumption(
        BoolExpr Term,
        string TypeName,
        int ObligationStart,
        int ObligationEnd);

    internal sealed record OutcomeReach(
        OutcomeKey Key,
        int Row,
        IReadOnlyList<(BoolExpr Term, IReadOnlyList<int> Lines)> Path,
        IReadOnlyList<OutcomeFact> Facts,
        OutcomeKey? Parent)
    {
        public IReadOnlyList<BoolExpr> InRange { get; init; } = [];
        public IReadOnlyList<(BoolExpr Term, int Line)>? Checks { get; init; }
    }

    internal sealed record OutcomeFact(BoolExpr Term, string? Callee, int Line, bool IsRejection = false);

    internal sealed record OutcomeEncoding(
        IReadOnlyList<BoolExpr> Domain,
        IReadOnlyList<(BoolExpr Term, string TypeName)> Aliases,
        IReadOnlyList<IReadOnlyList<(BoolExpr Term, int Line)>?> RowChecks,
        IReadOnlyList<OutcomeReach> Outcomes)
    {
        public IReadOnlyList<(string Name, Expr Constant)> Inputs { get; init; } = [];
    }

    internal OutcomeEncoding? EncodeOutcomes(BoundForall? claim, bool boundaryParser = false)
    {
        _calleeCheckAssumptions.Clear();
        _calleeCheckEvidence.Clear();
        _calleeCheckFloors.Clear();
        _calleeCheckSources.Clear();
        _calleeCheckOwners.Clear();
        _inputWidthBounds.Clear();
        _representableInputBounds.Clear();
        _exprEncoder.DropObligationsSince(0);

        var env = new Environment();
        var domain = new List<BoolExpr>();
        var aliases = new List<(BoolExpr, string)>();
        var constants = new List<(string, Expr)>();
        try
        {
            var inputs = new List<(string Name, ScopeType Type)>();
            foreach (var binding in claim?.Bindings ?? [])
            {
                var type = _hir.RangeOf(binding)
                    ?? throw new EncoderUnknownException($"binding `{binding.Name}` has no resolvable type");
                inputs.Add((binding.Name, type));
            }
            if (claim is null)
                inputs.AddRange(Function.Parameters.Select(param => (param.Name, ScopeTypeOf(param.Type))));
            foreach (var (name, type) in inputs)
            {
                var z3Const = _ctx.MkConst(_ctx.MkSymbol(name), SortForType(type));
                constants.Add((name, z3Const));
                var width = BindIntoSlot(z3Const, type, name);
                SeedInputBaseType(z3Const, type);
                AddInputWidthBound(z3Const, width);
                AddRepresentableInputBound(z3Const, type);
                env.Bind(name, z3Const);
                var aliasEnv = new Environment();
                aliasEnv.Bind("value", z3Const);
                var checks = new List<BoolExpr>();
                var aliasObligations = _exprEncoder.OverflowObligations.Count;
                AssumeChecks(_hir.Checks(type.AliasChecks(_analysis)), aliasEnv, checks);
                for (var i = aliasObligations; i < _exprEncoder.OverflowObligations.Count; i++)
                    checks.Add(_exprEncoder.InRange(_exprEncoder.OverflowObligations[i]));
                _exprEncoder.DropObligationsSince(aliasObligations);
                aliases.AddRange(checks.Select(c => (c, type.Head)));
                if (_analysis.IsAmbiguousAggregate(type.Head))
                    throw new EncoderUnknownException($"`{type.Head}` names two records");
                var recordChecks = new List<RecordCheckAssumption>();
                AssumeRecordChecks(
                    SynthesizedName(name, type.Location),
                    type.Bind(_analysis),
                    env,
                    recordChecks,
                    depth: 0,
                    includeNested: true,
                    tolerateUnknownChecks: false);
                aliases.AddRange(recordChecks.Select(check => (check.Term, check.TypeName)));
                var union = _analysis.BaseTypeName(type);
                if (_analysis.EffectiveVariantsOf(union) is { Count: > 0 } variants)
                {
                    if (union != type.Head && !_analysis.AliasChainReadsAsDeclared(type.Head))
                        throw new EncoderUnknownException($"the alias chain of `{type.Head}` does not read as declared here");
                    _exprEncoder.AssertVariantDomain(z3Const, union, variants);
                }
            }
            domain.AddRange(_representableInputBounds);
            domain.AddRange(_inputWidthBounds);
            if (claim?.Where is { } where)
                domain.Add(Encode(where, env) as BoolExpr
                    ?? throw new EncoderUnknownException("`where` clause did not encode as Boolean"));
            domain.AddRange(_calleeCheckAssumptions);
            AssumeAntecedentObligations(0, domain);
        }
        catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException)
        {
            return null;
        }
        catch (Z3Exception)
        {
            return null;
        }
        _exprEncoder.DropObligationsSince(0);

        var rows = claim?.Rows.Select(assertion => (BoundVerifyRow?)assertion).ToList()
            ?? [null];
        var rowChecks = new List<IReadOnlyList<(BoolExpr, int)>?>();
        var outcomes = new List<OutcomeReach>();
        var rejecting = Rejecting(Function);
        for (var row = 0; row < rows.Count; row++)
        {
            var landingChecks = new List<(BoolExpr, int)>();
            var checks = new List<(BoolExpr, int)>();
            rowChecks.Add(null);
            var calleeMark = _calleeCheckAssumptions.Count;
            var open = new List<(OutcomeKey Key, int Depth)>();
            var rowIndex = row;
            IReadOnlyList<(BoolExpr, int)>? outcomeChecks = null;
            try
            {
                var callEnv = new Environment();
                if (rows[row] is { } assertion)
                {
                    foreach (var parameterInput in ParameterInputsOf(assertion))
                    {
                        var parameter = Function.Parameters.FirstOrDefault(candidate =>
                                string.Equals(candidate.Name, parameterInput.Name, StringComparison.Ordinal))
                            ?? throw new EncoderUnknownException(
                                $"row input names no parameter `{parameterInput.Name}`");
                        var value = Encode(parameterInput.Input, env, BaseTypeNameOf(parameter.Type));
                        RefuseSlotMismatch(value, parameter, $"row input `{parameter.Name}`", parameterInput.Input);
                        BindIntoSlot(value, ScopeTypeOf(parameter.Type), parameter.Name);
                        callEnv.Bind(parameter.Name, value);
                        landingChecks.AddRange(EncodeRowSlotLandingChecks(
                                parameter,
                                value,
                                callEnv,
                                tolerateUnknownChecks: false)
                            .Select(landing => (landing.Term, parameter.Location.Line)));
                    }
                }
                else
                {
                    foreach (var param in Function.Parameters)
                        if (env.TryGet(param.Name, out var bound)) callEnv.Bind(param.Name, bound);
                }
                _rejectionArms = rejecting ? new List<(BoolExpr, string?)>() : null;
                _rejectionArmLines = rejecting ? new List<(string?, int)>() : null;
                _modelledLandings.Clear();
                _exprEncoder.OutcomeEntered = (key, extra, lines) =>
                {
                    if (_bodyDepth != 1) return;
                    var path = _exprEncoder.PathTerms().ToList();
                    if (extra is not null) path.Add((extra, lines));
                    var depth = _exprEncoder.PathDepth;
                    while (open.Count > 0 && open[^1].Depth >= depth) open.RemoveAt(open.Count - 1);
                    var facts = new List<OutcomeFact>();
                    for (var i = calleeMark; i < _calleeCheckAssumptions.Count; i++)
                        facts.Add(new OutcomeFact(
                            _calleeCheckAssumptions[i],
                            _calleeCheckOwners[i],
                            _calleeCheckSources[i].Clause.Location.Line));
                    for (var i = 0; i < (_rejectionArms?.Count ?? 0); i++)
                        facts.Add(new OutcomeFact(
                            (BoolExpr)_ctx.MkNot(_rejectionArms![i].When),
                            _rejectionArmLines![i].Callee,
                            _rejectionArmLines[i].Line,
                            IsRejection: true));
                    var inRange = _exprEncoder.OverflowObligations
                        .Select(_exprEncoder.InRange)
                        .ToList();
                    outcomes.Add(new OutcomeReach(key, rowIndex, path, facts, open.Count > 0 ? open[^1].Key : null)
                    {
                        InRange = inRange,
                        Checks = outcomeChecks,
                    });
                    open.Add((key, depth));
                };
                foreach (var check in Function.Checks)
                {
                    (BoolExpr, int)[] entryChecks;
                    if (TransitionClaimFunctions.IsHidden(Function.Name))
                    {
                        entryChecks = checks.ToArray();
                    }
                    else
                    {
                        var roots = CodeRootEnumerator.Enumerate(_analysis.Module, _analysis.BuiltOver, boundaryParser);
                        var root = roots
                            .FirstOrDefault(root => root.Kind == CodeRootKind.CheckCondition
                                && root.TargetFqn == _analysis.Module.Name + "." + Function.Name
                                && root.Node.Location == check.Condition.Location);
                        if (root.Node is null) throw new EncoderUnknownException("check has no code root");
                        entryChecks = checks.Where((_, index) => root.InitialGuards.Any(guard =>
                            !guard.Negated && guard.Node.Location == Function.Checks[index].Condition.Location)).ToArray();
                    }
                    // A rejection claim can reach a failed check. Only earlier checks gate that decision.
                    outcomeChecks = claim is null || rows[row]!.Expectation.ObservesRejection
                        ? [.. landingChecks, .. entryChecks] : null;
                    _exprEncoder.PushPathGuard(Conjoin(entryChecks.Select(c => c.Item1).ToList()), entryChecks.Select(c => c.Item2).ToArray());
                    _bodyDepth++;
                    try
                    {
                        checks.Add((_exprEncoder.EncodeCondition(check.Condition, callEnv.Table, BranchSiteKind.Check) as BoolExpr
                            ?? throw new EncoderUnknownException("`check` precondition did not encode as Boolean"), check.Location.Line));
                    }
                    finally { _bodyDepth--; _exprEncoder.PopPathGuard(); }
                }
                outcomeChecks = null;
                rowChecks[row] = [.. landingChecks, .. checks];
                EncodeFunctionBody(Function, callEnv);
            }
            catch (Exception e) when (e is not EncoderResourceException && (e is EncoderUnknownException or Z3Exception))
            {
            }
            finally
            {
                _exprEncoder.OutcomeEntered = null;
                _rejectionArms = null;
                _rejectionArmLines = null;
                _exprEncoder.TrimPath(0);
                _exprEncoder.DropObligationsSince(0);
            }
        }

        var recordAxioms = _exprEncoder.RecordAxioms.Select(r => r.Term.Id).ToHashSet();
        domain.AddRange(_exprEncoder.DomainAxioms.Where(term => !recordAxioms.Contains(term.Id)));
        aliases.AddRange(_exprEncoder.RecordAxioms);
        return new OutcomeEncoding(domain, aliases, rowChecks, outcomes) { Inputs = constants };
    }

    private void AssumeRecordChecks(
        BoundExpr receiver, BoundType? type, Environment env,
        List<RecordCheckAssumption> aliases, int depth, bool includeNested,
        bool tolerateUnknownChecks,
        bool preserveCheckObligations = false)
    {
        // A type parameter declares no check.
        if (type?.Identity is BoundTypeIdentity.TypeParameter) return;
        if (type is null || _analysis.ResolveBaseType(type) is not { Base: var record })
            throw new EncoderUnknownException("a record input's type does not bind");
        if (_analysis.DeclarationOf(record) is not { } declared) return;
        if (_hir.Declaring(declared.Module).Declaration<BoundRecordDecl>(declared.Name) is not { } recordDecl) return;
        var name = recordDecl.Name;
        var fields = recordDecl.Fields;
        var checks = recordDecl.Checks;
        if (depth > 2)
            throw new EncoderUnknownException($"`{name}` is nested deeper than this domain reads");
        if (!ReferenceEquals(declared.Module, _analysis.Module)
            && checks.Any(check => ReadsBeyond(check.Condition, fields)))
            throw new EncoderUnknownException($"the checks of `{name}` read names of `{declared.Module.Name}`");
        var fieldEnv = new Environment();
        foreach (var field in fields)
        {
            var access = SynthesizedField(receiver, field.Name);
            if (includeNested)
                AssumeRecordChecks(access,
                    _analysis.MemberTypeOf(record, field.Name) ?? field.Type.Type
                        ?? throw new EncoderUnknownException($"the field `{name}.{field.Name}` does not bind"),
                    env, aliases, depth + 1, includeNested: true,
                    tolerateUnknownChecks: tolerateUnknownChecks,
                    preserveCheckObligations: preserveCheckObligations);
            if (checks.Length == 0) continue;
            var fieldMark = _exprEncoder.OverflowObligations.Count;
            try
            {
                fieldEnv.Bind(field.Name, Encode(access, env));
            }
            catch (EncoderUnknownException resourceCandidate) when (resourceCandidate is not EncoderResourceException)
            {
            }
            finally
            {
                _exprEncoder.DropObligationsSince(fieldMark);
            }
        }
        if (checks.Length == 0) return;
        foreach (var check in checks)
        {
            var mark = _exprEncoder.OverflowObligations.Count;
            try
            {
                void EncodeCheck()
                {
                    var stated = new List<BoolExpr>();
                    AssumeChecks([check], fieldEnv, stated);
                    if (!preserveCheckObligations)
                        for (var i = mark; i < _exprEncoder.OverflowObligations.Count; i++)
                            stated.Add(_exprEncoder.InRange(_exprEncoder.OverflowObligations[i]));
                    var end = _exprEncoder.OverflowObligations.Count;
                    aliases.AddRange(stated.Select(term => new RecordCheckAssumption(
                        term,
                        name,
                        mark,
                        end)));
                }

                if (!tolerateUnknownChecks)
                {
                    EncodeCheck();
                    continue;
                }
                try
                {
                    EncodeCheck();
                }
                catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                {
                    _exprEncoder.LeaveOutCheck(name, ex.Message);
                    _exprEncoder.DropObligationsSince(mark);
                }
            }
            finally
            {
                if (!preserveCheckObligations)
                    _exprEncoder.DropObligationsSince(mark);
            }
        }
    }

    private static bool ReadsBeyond(BoundExpr condition, ImmutableArray<BoundField> fields)
    {
        var names = new HashSet<string>(fields.Select(f => f.Name), StringComparer.Ordinal);
        var pending = new Stack<BoundNode>();
        var scratch = new List<BoundNode>(8);
        pending.Push(condition);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is BoundExpr expr)
                node = HirBinder.Unwrap(expr);
            switch (node)
            {
                case BoundCall:
                case BoundPath:
                case BoundFieldReference { WrittenWithSelf: true }:
                    return true;
                case BoundReference reference when !names.Contains(reference.Name):
                    return true;
            }
            scratch.Clear();
            HirWalk.AppendChildren(node, scratch);
            for (var i = scratch.Count - 1; i >= 0; i--)
                pending.Push(scratch[i]);
        }
        return false;
    }

    internal BoolExpr Recognises(Expr subject, string union, string variant) =>
        (BoolExpr)_ctx.MkApp(_exprEncoder.RecogniserFor(subject, union, variant), subject);

    private static bool Mentions(Expr term, HashSet<uint> ids, HashSet<uint> seen)
    {
        if (ids.Contains(term.Id)) return true;
        if (!seen.Add(term.Id)) return false;
        foreach (var arg in term.Args)
            if (Mentions(arg, ids, seen)) return true;
        return false;
    }
}
