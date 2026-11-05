using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Verification.Coverage;

namespace Trulic.Verification.Smt;

internal sealed partial class SmtEncoder
{
    private sealed record RecordCheckAssumption(
        BoolExpr Term,
        string TypeName,
        int ObligationStart,
        int ObligationEnd);

    /// <summary>
    /// One decision outcome of the function's body as the encoder entered it
    /// for one call: the call (<see cref="Row"/>), the path guards that reach
    /// the outcome, each with the lines it states, and the facts the code
    /// before it establishes (an inlined callee's <c>check</c> held, an earlier
    /// rejection did not fire). <see cref="Parent"/> is the innermost outcome
    /// that encloses it, null at the top of the body.
    /// </summary>
    internal sealed record OutcomeReach(
        OutcomeKey Key,
        int Row,
        IReadOnlyList<(BoolExpr Term, IReadOnlyList<int> Lines)> Path,
        IReadOnlyList<OutcomeFact> Facts,
        OutcomeKey? Parent)
    {
        /// <summary>
        /// That the <c>+ - *</c> the call evaluated before the outcome (its
        /// checks, and the body up to it) stayed in its runtime range, each
        /// under its own path guard: an input it overflows on throws before
        /// the outcome. The row suggestion asks for inputs that keep them
        /// (Copilot r4441051952); the other questions read the path as the
        /// proof does, which proves overflow apart.
        /// </summary>
        public IReadOnlyList<BoolExpr> InRange { get; init; } = [];
        public IReadOnlyList<(BoolExpr Term, int Line)>? Checks { get; init; }
    }

    /// <summary>
    /// One fact the code before an outcome establishes, with what states it:
    /// a callee's <c>check</c> held (<see cref="Callee"/> names the callee and
    /// <see cref="Line"/> is the check's line), or an earlier rejection did not
    /// fire (<see cref="IsRejection"/>; <see cref="Callee"/> is the inlined
    /// callee the rejection is in, null in the function itself, and
    /// <see cref="Line"/> is the rejection's line).
    /// </summary>
    internal sealed record OutcomeFact(BoolExpr Term, string? Callee, int Line, bool IsRejection = false);

    /// <summary>
    /// What <see cref="EncodeOutcomes"/> encoded. <see cref="Domain"/> holds
    /// for every input the question ranges over (the values its slot holds,
    /// and a claim's <c>where</c>); each alias in
    /// <see cref="Aliases"/> constrains an input of that type. A call reaches
    /// the body when its <see cref="RowChecks"/> all hold; a call whose checks
    /// did not encode has none, and reaches nothing this encoding states.
    /// When the encoder stops inside the body, the outcomes it entered before
    /// stopping are still exact, and the ones after it are not listed.
    /// </summary>
    internal sealed record OutcomeEncoding(
        IReadOnlyList<BoolExpr> Domain,
        IReadOnlyList<(BoolExpr Term, string TypeName)> Aliases,
        IReadOnlyList<IReadOnlyList<(BoolExpr Term, int Line)>?> RowChecks,
        IReadOnlyList<OutcomeReach> Outcomes)
    {
        /// <summary>Each input the question ranges over, by name, as the
        /// constant a model gives a value: the row suggestion reads them
        /// (#1276 Q2).</summary>
        public IReadOnlyList<(string Name, Expr Constant)> Inputs { get; init; } = [];
    }

    /// <summary>
    /// Encodes the function's body once per call and records, for every
    /// decision outcome the body enters, the condition under which a call
    /// reaches it. With <paramref name="claim"/>, the calls are the claim's
    /// rows over its bindings, its <c>where</c> and their aliases (a proof's
    /// domain); without, there is one call over every legal value of the
    /// parameters. Returns null when the domain itself does not encode.
    /// </summary>
    internal OutcomeEncoding? EncodeOutcomes(ForallBlock? claim, bool boundaryParser = false)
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
            var inputs = new List<(string Name, TypeRef Type)>();
            foreach (var binding in claim?.Bindings ?? [])
            {
                var type = ForallBindingTypes.Resolved(binding, _analysis.Typed)
                    ?? throw new EncoderUnknownException($"binding `{binding.Name}` has no resolvable type");
                inputs.Add((binding.Name, type));
            }
            foreach (var param in Function.Params)
                if (!inputs.Any(i => i.Name == param.Name))
                    inputs.Add((param.Name, param.Type));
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
                AssumeChecks(_analysis.AliasChecksOf(type), aliasEnv, checks);
                // An alias check's arithmetic stays in range for every value
                // of the alias, as the proof assumes: one it overflows on
                // never passes the check. It is the alias's, so a dead
                // outcome's reason names the alias.
                for (var i = aliasObligations; i < _exprEncoder.OverflowObligations.Count; i++)
                    checks.Add(_exprEncoder.InRange(_exprEncoder.OverflowObligations[i]));
                _exprEncoder.DropObligationsSince(aliasObligations);
                aliases.AddRange(checks.Select(c => (c, type.Name)));
                // A shape or an entity is valid by construction (§3.6): every
                // value of one a run holds passed its checks when it was
                // built. The proof may range over more; credit may not.
                if (_analysis.IsAmbiguousAggregate(type.Name))
                    throw new EncoderUnknownException($"`{type.Name}` names two records");
                var recordChecks = new List<RecordCheckAssumption>();
                AssumeRecordChecks(
                    new IdentifierExpr(name, type.Location),
                    _analysis.BindType(type),
                    env,
                    recordChecks,
                    depth: 0,
                    includeNested: true,
                    tolerateUnknownChecks: false);
                aliases.AddRange(recordChecks.Select(check => (check.Term, check.TypeName)));
                // A union input is one of its variants and not two of them,
                // as the proof asserts of it (UnionInputs).
                // The variants are read by the union's name here, as the
                // encoder reads the body's matches; an alias chain whose
                // names bind other declarations here would name another union.
                var union = _analysis.BaseTypeName(type);
                if (_analysis.EffectiveVariantsOf(union) is { Count: > 0 } variants)
                {
                    if (union != type.Name && !_analysis.AliasChainReadsAsDeclared(type.Name))
                        throw new EncoderUnknownException($"the alias chain of `{type.Name}` does not read as declared here");
                    _exprEncoder.AssertVariantDomain(z3Const, union, variants);
                }
            }
            domain.AddRange(_representableInputBounds);
            // An input is a value its slot holds: an `Integer` is a 64-bit
            // value, which the proof's defect side assumes of every input.
            // Over unbounded integers a condition no such value passes would
            // read as reachable, and a claim would be credited with it.
            domain.AddRange(_inputWidthBounds);
            if (claim?.Where is { } where)
                domain.Add(Encode(where, env) as BoolExpr
                    ?? throw new EncoderUnknownException("`where` clause did not encode as Boolean"));
            // A callee the `where` or an alias check calls holds its checks
            // for every input of the domain: the proof assumes them, and an
            // input one rejects is outside the claim. A row's own callee
            // checks are its outcomes' facts, past each row's mark.
            domain.AddRange(_calleeCheckAssumptions);
            // So does the arithmetic of the `where`: an input on which the
            // antecedent overflows is outside the domain, as the proof
            // assumes it (AssumeAntecedentObligations), so no model of it
            // credits or reaches an outcome.
            AssumeAntecedentObligations(0, domain);
        }
        catch (EncoderUnknownException)
        {
            return null;
        }
        catch (Z3Exception)
        {
            return null;
        }
        _exprEncoder.DropObligationsSince(0);

        var rows = claim?.Assertions.Select(assertion => (VerifyAssertion?)assertion).ToList()
            ?? [null];
        var rowChecks = new List<IReadOnlyList<(BoolExpr, int)>?>();
        var outcomes = new List<OutcomeReach>();
        var rejecting = ExternContracts.GetEffectiveRejects(Function) is not null;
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
                        var parameter = Function.Params.FirstOrDefault(candidate =>
                                string.Equals(candidate.Name, parameterInput.Name, StringComparison.Ordinal))
                            ?? throw new EncoderUnknownException(
                                $"row input names no parameter `{parameterInput.Name}`");
                        var value = Encode(parameterInput.Input, env, _analysis.BaseTypeName(parameter.Type));
                        RefuseSlotMismatch(value, parameter, $"row input `{parameter.Name}`");
                        BindIntoSlot(value, parameter.Type, parameter.Name);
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
                    foreach (var param in Function.Params)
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
                    // A Decimal result's exactness is no overflow, and is
                    // never assumed (SmtExprEncoder.InRange).
                    var inRange = _exprEncoder.OverflowObligations
                        .Where(o => !o.Scale)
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
                    var roots = TransitionClaimFunctions.IsHidden(Function)
                        ? CodeRootEnumerator.Enumerate(_analysis.Module, Function, _analysis.BuiltOver, boundaryParser)
                        : CodeRootEnumerator.Enumerate(_analysis.Module, _analysis.BuiltOver, boundaryParser);
                    var root = roots
                        .FirstOrDefault(root => root.Kind == CodeRootKind.CheckCondition
                            && root.TargetFqn == CheckOwners.DeclarationTarget(CheckOwners.Target(_analysis.Module, Function))
                            && root.Node.Location == check.Condition.Location);
                    if (root.Node is null) throw new EncoderUnknownException("check has no code root");
                    var entryChecks = checks.Where((_, index) => root.InitialGuards.Any(guard =>
                        !guard.Negated && guard.Node.Location == Function.Checks[index].Condition.Location)).ToArray();
                    outcomeChecks = claim is null ? [.. landingChecks, .. entryChecks] : null;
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
            catch (Exception e) when (e is EncoderUnknownException or Z3Exception)
            {
                // The body stopped encoding here; the outcomes entered so far
                // stand, and the rest are not listed.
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

        // A record's checks stated where a field holding it is read are the
        // record's, so a dead outcome's reason names the record they belong to.
        var recordAxioms = _exprEncoder.RecordAxioms.Select(r => r.Term.Id).ToHashSet();
        domain.AddRange(_exprEncoder.DomainAxioms.Where(term => !recordAxioms.Contains(term.Id)));
        aliases.AddRange(_exprEncoder.RecordAxioms);
        return new OutcomeEncoding(domain, aliases, rowChecks, outcomes) { Inputs = constants };
    }

    /// <summary>
    /// Adds to <paramref name="aliases"/> the <c>check</c> clauses of the
    /// shape or entity <paramref name="type"/> is, read of
    /// <paramref name="receiver"/>: a bare name in one is the value's field,
    /// as <see cref="InvariantPreservationGenerator"/> reads it. A field that
    /// is itself a record adds its own checks. A domain caller assumes the
    /// arithmetic range of a built value's checks; a row-landing caller keeps
    /// each range obligation for defect discharge under earlier checks.
    /// <para>
    /// Every type is the bound one (#1241): an alias reads as the record it
    /// names, and a field's type is the one the record's own module names
    /// (<see cref="ModuleAnalysis.MemberTypeOf"/>), so a declaration this
    /// module gives the same name is never read in its place. A type that
    /// does not bind, a record whose checks read a name of another module
    /// (a call, a constant, a variant), and a nesting deeper than three
    /// records stop the encoding. A caller that only re-states a row landing
    /// can tolerate a check that does not encode; a witness-domain caller
    /// cannot credit outcomes over that unknown domain.
    /// </para>
    /// </summary>
    private void AssumeRecordChecks(
        AstNode receiver, BoundType? type, Environment env,
        List<RecordCheckAssumption> aliases, int depth, bool includeNested,
        bool tolerateUnknownChecks,
        bool preserveCheckObligations = false)
    {
        if (type is null || _analysis.ResolveBaseType(type) is not { Base: var record })
            throw new EncoderUnknownException("a record input's type does not bind");
        if (_analysis.DeclarationOf(record) is not { } declared) return;
        var (name, fields, checks) = declared.Declaration switch
        {
            ShapeDecl shape => (shape.Name, shape.Fields, shape.Checks),
            EntityDecl entity => (entity.Name, entity.Fields, entity.Checks),
            _ => (null, null, null),
        };
        if (name is null || fields is null || checks is null) return;
        if (depth > 2)
            throw new EncoderUnknownException($"`{name}` is nested deeper than this domain reads");
        // This encoder reads names in this module's scope; a field name means
        // the same in every module, any other name may not.
        if (!ReferenceEquals(declared.Module, _analysis.Module)
            && checks.Any(check => ReadsBeyond(check.Condition, fields)))
            throw new EncoderUnknownException($"the checks of `{name}` read names of `{declared.Module.Name}`");
        var fieldEnv = new Environment();
        foreach (var field in fields)
        {
            var access = new MemberAccessExpr(receiver, field.Name, receiver.Location);
            if (includeNested)
                AssumeRecordChecks(access,
                    _analysis.MemberTypeOf(record, field.Name)
                        ?? throw new EncoderUnknownException($"the field `{name}.{field.Name}` does not bind"),
                    env, aliases, depth + 1, includeNested: true,
                    tolerateUnknownChecks: tolerateUnknownChecks,
                    preserveCheckObligations: preserveCheckObligations);
            if (checks.Count == 0) continue;
            var fieldMark = _exprEncoder.OverflowObligations.Count;
            try
            {
                fieldEnv.Bind(field.Name, Encode(access, env));
            }
            catch (EncoderUnknownException)
            {
                // A strict caller stops if a check reads this field. A row
                // landing caller drops only that check's unavailable fact.
            }
            finally
            {
                // Reading a field is not a claim. Preserve only the nested
                // record's check obligations, which precede this mark.
                _exprEncoder.DropObligationsSince(fieldMark);
            }
        }
        if (checks.Count == 0) return;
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
                catch (Exception ex) when (ex is EncoderUnknownException or Z3Exception)
                {
                    // A row landing check Z3 does not read contributes no fact.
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

    private static bool ReadsBeyond(AstNode condition, IReadOnlyList<FieldDecl> fields) =>
        ModuleAnalysis.ReadsBeyond(condition, [.. fields.Select(f => f.Name)]);

    /// <summary>A check of <paramref name="solver"/> that reads its model
    /// against the host's rounding, as a discharge does (R2.11).</summary>
    internal RoundingRefinement.Answer CheckRounded(BoundedSolver solver, Expr[] evaluations) =>
        RoundingRefinement.Check(_ctx, solver, _exprEncoder, evaluations);

    /// <summary>Whether <paramref name="term"/> reads a value the host rounds
    /// (an inexact Decimal result the encoder introduced).</summary>
    internal bool MentionsRounding(Expr term)
    {
        if (_exprEncoder.Roundings.Count == 0) return false;
        var rounded = _exprEncoder.Roundings.Select(r => r.Rounded.Id).ToHashSet();
        return Mentions(term, rounded, new HashSet<uint>());
    }

    /// <summary>That <paramref name="subject"/>, a value of
    /// <paramref name="union"/>, is its variant <paramref name="variant"/>:
    /// the recogniser a match arm reads.</summary>
    internal BoolExpr Recognises(Expr subject, string union, string variant) =>
        (BoolExpr)_ctx.MkApp(_exprEncoder.RecogniserFor(subject, union, variant), subject);

    /// <summary>Whether <paramref name="axiom"/> states only what a rounded
    /// value is (<see cref="SmtExprEncoder.StatesRoundingOnly"/>).</summary>
    internal bool StatesRoundingOnly(BoolExpr axiom) => _exprEncoder.StatesRoundingOnly(axiom);

    private static bool Mentions(Expr term, HashSet<uint> ids, HashSet<uint> seen)
    {
        if (ids.Contains(term.Id)) return true;
        if (!seen.Add(term.Id)) return false;
        foreach (var arg in term.Args)
            if (Mentions(arg, ids, seen)) return true;
        return false;
    }
}
