using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Verification.Coverage;

namespace Trulic.Verification.Smt;

internal sealed partial class SmtEncoder
{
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
        OutcomeKey? Parent);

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
        IReadOnlyList<OutcomeReach> Outcomes);

    /// <summary>
    /// Encodes the function's body once per call and records, for every
    /// decision outcome the body enters, the condition under which a call
    /// reaches it. With <paramref name="claim"/>, the calls are the claim's
    /// rows over its bindings, its <c>where</c> and their aliases (a proof's
    /// domain); without, there is one call over every legal value of the
    /// parameters. Returns null when the domain itself does not encode.
    /// </summary>
    internal OutcomeEncoding? EncodeOutcomes(ForallBlock? claim)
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
        try
        {
            var inputs = new List<(string Name, TypeRef Type)>();
            foreach (var binding in claim?.Bindings ?? [])
            {
                var type = ResolveBindingType(binding)
                    ?? throw new EncoderUnknownException($"binding `{binding.Name}` has no resolvable type");
                inputs.Add((binding.Name, type));
            }
            foreach (var param in Function.Params)
                if (!inputs.Any(i => i.Name == param.Name))
                    inputs.Add((param.Name, param.Type));
            foreach (var (name, type) in inputs)
            {
                var z3Const = _ctx.MkConst(_ctx.MkSymbol(name), SortForType(type));
                var width = BindIntoSlot(z3Const, type, name);
                _exprEncoder.SeedBaseType(z3Const, _analysis.BaseTypeName(type));
                AddInputWidthBound(z3Const, width);
                AddRepresentableInputBound(z3Const, type);
                env.Bind(name, z3Const);
                var aliasEnv = new Environment();
                aliasEnv.Bind("value", z3Const);
                var checks = new List<BoolExpr>();
                var aliasObligations = _exprEncoder.OverflowObligations.Count;
                AssumeChecks(_analysis.CollectInheritedChecks(type.Name), aliasEnv, checks);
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
                AssumeRecordChecks(new IdentifierExpr(name, type.Location), _analysis.BaseTypeName(type), env, aliases, 0);
                // A union input is one of its variants and not two of them,
                // as the proof asserts of it (UnionInputs).
                var union = _analysis.BaseTypeName(type);
                if (_analysis.EffectiveVariantsOf(union) is { Count: > 0 } variants)
                    _exprEncoder.AssertVariantDomain(z3Const, union, variants);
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

        var rows = claim?.Assertions.Select(a => (IReadOnlyList<AstNode>?)a.Inputs).ToList()
            ?? [null];
        var rowChecks = new List<IReadOnlyList<(BoolExpr, int)>?>();
        var outcomes = new List<OutcomeReach>();
        var rejecting = ExternContracts.GetEffectiveRejects(Function) is not null;
        for (var row = 0; row < rows.Count; row++)
        {
            var checks = new List<(BoolExpr, int)>();
            rowChecks.Add(null);
            var calleeMark = _calleeCheckAssumptions.Count;
            var open = new List<(OutcomeKey Key, int Depth)>();
            var rowIndex = row;
            try
            {
                var callEnv = new Environment();
                if (rows[row] is { } written)
                {
                    if (written.Count != Function.Params.Count)
                        throw new EncoderUnknownException("row tuple does not match the parameters");
                    for (var i = 0; i < written.Count; i++)
                    {
                        var slot = Function.Params[i];
                        var value = Encode(written[i], env, _analysis.BaseTypeName(slot.Type));
                        RefuseSlotMismatch(value, slot, $"row input {i + 1}");
                        BindIntoSlot(value, slot.Type, slot.Name);
                        callEnv.Bind(slot.Name, value);
                    }
                }
                else
                {
                    foreach (var param in Function.Params)
                        if (env.TryGet(param.Name, out var bound)) callEnv.Bind(param.Name, bound);
                }
                foreach (var check in Function.Checks)
                {
                    checks.Add((Encode(check.Condition, callEnv) as BoolExpr
                        ?? throw new EncoderUnknownException("`check` precondition did not encode as Boolean"),
                        check.Location.Line));
                }
                rowChecks[row] = checks;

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
                    outcomes.Add(new OutcomeReach(key, rowIndex, path, facts, open.Count > 0 ? open[^1].Key : null));
                    open.Add((key, depth));
                };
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

        domain.AddRange(_exprEncoder.DomainAxioms);
        return new OutcomeEncoding(domain, aliases, rowChecks, outcomes);
    }

    /// <summary>
    /// Adds to <paramref name="aliases"/> the <c>check</c> clauses of the
    /// shape or entity <paramref name="typeName"/>, read of
    /// <paramref name="receiver"/>: a bare name in one is the value's field,
    /// as <see cref="InvariantPreservationGenerator"/> reads it. A field that
    /// is itself a record adds its own checks. The arithmetic of a check stays
    /// in range for every value built, since one it overflows on never passes
    /// the check. An alias over a record reads as the record. A record whose
    /// checks this cannot state (an ambiguous name, a record declared where
    /// this module cannot see it, a check that does not encode, a nesting
    /// deeper than three levels)
    /// stops the encoding, so no outcome is credited over a value no run
    /// holds.
    /// </summary>
    private void AssumeRecordChecks(
        AstNode receiver, string typeName, Environment env,
        List<(BoolExpr, string)> aliases, int depth)
    {
        // A value of an alias over a record is a value of the record, so it
        // passed the record's checks too.
        typeName = _analysis.BaseTypeName(typeName);
        if (_analysis.IsAmbiguousAggregate(typeName))
            throw new EncoderUnknownException($"`{typeName}` names two records");
        if (_analysis.AggregateEqualityFor(typeName) is not { } record)
        {
            // A record this module cannot see still holds its checks; not
            // knowing them, the domain would range over values no run holds.
            if (_analysis.IsDeclaredAggregateSomewhere(typeName))
                throw new EncoderUnknownException($"the record `{typeName}` is not visible here");
            return;
        }
        if (depth > 2)
            throw new EncoderUnknownException($"`{typeName}` is nested deeper than this domain reads");
        var checks = _analysis.RecordChecksFor(typeName)
            ?? throw new EncoderUnknownException($"the checks of `{typeName}` are not known");
        var fieldEnv = new Environment();
        var mark = _exprEncoder.OverflowObligations.Count;
        foreach (var (field, fieldType) in record.FieldSignature)
        {
            var access = new MemberAccessExpr(receiver, field, receiver.Location);
            AssumeRecordChecks(access, fieldType, env, aliases, depth + 1);
            if (checks.Count == 0) continue;
            try
            {
                fieldEnv.Bind(field, Encode(access, env));
            }
            catch (EncoderUnknownException)
            {
                // Unbound: a check that reads this field stops the encoding.
            }
        }
        // Reading a field is not a claim: its obligations belong to no row.
        _exprEncoder.DropObligationsSince(mark);
        if (checks.Count == 0) return;
        var stated = new List<BoolExpr>();
        AssumeChecks(checks, fieldEnv, stated);
        for (var i = mark; i < _exprEncoder.OverflowObligations.Count; i++)
            stated.Add(_exprEncoder.InRange(_exprEncoder.OverflowObligations[i]));
        _exprEncoder.DropObligationsSince(mark);
        aliases.AddRange(stated.Select(c => (c, typeName)));
    }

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
