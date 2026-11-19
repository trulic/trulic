using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

/// <summary>
/// A transition arrow's update is a landing of its record (#751, S6b): the
/// arrow rebuilds the record, and the record's guard runs each of its checks
/// over the new fields. A check the arrow's update or target can break owes a
/// proof. A command and a fact follow one rule (Q2 = A, and Anders' answer on
/// commands): the arrow is proven, or it checks the condition itself with its
/// own <c>check … rejects E.Member</c>, which then discharges it. A record
/// check never refuses an arrow implicitly, and an arrow Z3 cannot prove is
/// <see cref="DiagnosticCodes.UnprovenLanding"/>.
/// <para>
/// <b>What the proof may assume.</b> The state the arrow starts from is a
/// valid record, so each check holds of the fields before the update. Each
/// name the arrow reads is a value of its type with that type's checks. The
/// arrow's guards hold: the <c>when</c> guard, the arrow's own checks, and the
/// negations of the earlier arrows' guards in its chain. Each field after the
/// update is the value the update sets it to, the target for the governed
/// field, or the field as it was.
/// </para>
/// <para>
/// A check that a condition holding on the arrow restates over the updated
/// fields (<see cref="RestatedGuards"/>) is discharged without Z3. A field
/// the arrow rebuilds with no value read here (a nested path, an inherited
/// arrow's state) has no spelling, so a check that reads it is left to Z3.
/// </para>
/// </summary>
internal static partial class LandingProofGenerator
{
    /// <summary>One arrow, with what its block says about it.</summary>
    /// <param name="Host">The record the arrow rebuilds.</param>
    /// <param name="Name">The transition's or the fact's name, as messages show it.</param>
    /// <param name="TargetField">The field the block governs, or null for a whole record.</param>
    /// <param name="IsFact">Whether the arrow takes a fact.</param>
    /// <param name="ErrorUnion">The error union the block's (or the fact group's) checks reject, or null.</param>
    /// <param name="ErrorImport">The import that brings <paramref name="ErrorUnion"/> into the module by that
    /// name, where the module does not import it (O5-S1), or null.</param>
    /// <param name="ErrorFreeName">How the module gives up that name, where another type holds it there and the
    /// import would collide (O5-S3), or null.</param>
    /// <param name="ErrorValue">A field's value of the error the block already rejects with, which an arrow can
    /// write without the name, offered where another type holds it (O5-S3), or null.</param>
    internal sealed record ArrowObligation(
        ModuleDecl Module,
        CheckedType Host,
        TransitionArrow Arrow,
        string Name,
        string? TargetField,
        bool IsFact,
        string? ErrorUnion,
        string? ErrorImport = null,
        string? ErrorFreeName = null,
        string? ErrorValue = null);

    /// <summary>One check's answer on an arrow.</summary>
    internal sealed record ArrowCheckAnswer(
        VerificationState State, VerificationFailureReason? Reason, string? Message, string? Help, WitnessModel? Witness = null);

    /// <summary>An arrow's answers, by check index, and the one error it
    /// reports: the first check it cannot prove, in the order the guard reads
    /// them. <paramref name="DiagnosticCheck"/> is that check's index.</summary>
    internal sealed record ArrowAnswer(
        IReadOnlyDictionary<int, ArrowCheckAnswer> Checks, Diagnostic? Diagnostic, int DiagnosticCheck);

    /// <summary>
    /// Proves each check in <paramref name="owed"/> (by index into the host's
    /// checks) of the record the arrow rebuilds.
    /// </summary>
    internal static ArrowAnswer ProveArrow(
        ArrowObligation arrow, IReadOnlyList<int> owed, ModuleAnalysis analysis)
    {
        var checks = arrow.Host.Checks;
        var answers = new Dictionary<int, ArrowCheckAnswer>();
        if (ArrowRoot(arrow, analysis) is not { } root)
        {
            foreach (var index in owed)
                answers[index] = Unproven(arrow, checks[index],
                    $"cannot prove that {Owner(arrow)} `{ShownText(arrow)}` is a valid {arrow.Host.Name}: "
                    + "Z3 reads no code of this arrow.",
                    VerificationState.Refused, VerificationFailureReason.RefusedOperator);
            return Answer(arrow, answers, owed);
        }

        try
        {
            using var ctx = new Context(new Dictionary<string, string> { ["model"] = "true" });
            var sites = RootSites.Collect(root, analysis);
            var node = root.Node;
            var found = BoundSites.Collect(root, analysis,
                at => at.GetType() == node.GetType() && at.Location == node.Location && at.End == node.End);
            var site = found.Count > 0 ? found[0] : default;
            var proof = new RootProof(ctx, root, sites, analysis, arrow.Module);
            foreach (var index in owed)
                answers[index] = site.Node is null
                    ? Unproven(arrow, checks[index],
                        $"cannot prove that {Owner(arrow)} `{ShownText(arrow)}` is a valid {arrow.Host.Name}: "
                        + "Z3 reads no code of this arrow.",
                        VerificationState.Refused, VerificationFailureReason.RefusedOperator)
                    : proof.ProveArrowCheck(arrow, site, checks[index]);
        }
        catch (EncoderResourceException exception)
        {
            foreach (var index in owed)
                answers[index] = new ArrowCheckAnswer(
                    VerificationState.Unverified, VerificationFailureReason.OperationalResourceFailure,
                    "the mandatory landing proof could not complete: " + exception.Message,
                    "the landing still requires proof; samples cannot replace an aborted encoding");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            foreach (var index in owed)
                answers[index] = Unproven(arrow, checks[index],
                    $"cannot prove that {Owner(arrow)} `{ShownText(arrow)}` is a valid {arrow.Host.Name}: "
                    + $"Z3 does not read the arrow (the gate failed to encode it: {ex.Message}).",
                    VerificationState.Unverified, VerificationFailureReason.EncoderError);
        }
        return Answer(arrow, answers, owed);
    }

    private static ArrowAnswer Answer(
        ArrowObligation arrow, Dictionary<int, ArrowCheckAnswer> answers, IReadOnlyList<int> owed)
    {
        foreach (var index in owed.OrderBy(i => i))
        {
            var answer = answers[index];
            if (answer.State == VerificationState.Verified)
                continue;
            var diagnostic = new Diagnostic(DiagnosticCodes.UnprovenLanding, answer.Message!, DiagnosticSeverity.Error,
                ArrowLocation(arrow.Arrow))
            {
                Help = answer.Help,
            };
            return new ArrowAnswer(answers, diagnostic, index);
        }
        return new ArrowAnswer(answers, null, -1);
    }

    /// <summary>The root the arrow's update runs in: its first update's
    /// value, or its target. Each has the arrow's scope and its guards.</summary>
    private static CodeRoot? ArrowRoot(ArrowObligation arrow, ModuleAnalysis analysis)
    {
        var values = arrow.Arrow.WithUpdates.Select(u => u.Value).ToList();
        foreach (var root in CodeRootEnumerator.Enumerate(arrow.Module, arrow.Host.Declaration, analysis.BuiltOver))
        {
            if (root.Kind == CodeRootKind.TransitionWithUpdate && values.Any(v => ReferenceEquals(v, root.Node)))
                return root;
            if (root.Kind == CodeRootKind.TransitionTarget && ReferenceEquals(root.Node, arrow.Arrow.TargetVariant))
                return root;
        }
        return null;
    }

    /// <summary>Where the arrow's error stands: its update, else its target.</summary>
    private static SourceLocation ArrowLocation(TransitionArrow arrow) =>
        arrow.WithUpdates.Count > 0 ? arrow.WithUpdates[0].Location
        : arrow.TargetVariant?.Location ?? arrow.Location;

    /// <summary>The arrow's update as the author wrote it:
    /// <c>with { Balance: Balance + amount }</c>, or <c>=&gt; Target</c>
    /// where it sets the governed field alone.</summary>
    private static string ShownText(ArrowObligation arrow)
    {
        var updates = arrow.Arrow.WithUpdates;
        if (updates.Count > 0)
            return "with { " + string.Join(", ", updates.Select(u => $"{string.Join(".", u.Path)}: {Written(u.Value)}")) + " }";
        return arrow.Arrow.TargetVariant is { } target ? $"=> {Written(target)}" : "=> unchanged";
    }

    private static string Owner(ArrowObligation arrow) => $"`{arrow.Name}`'s";

    /// <summary>A node as the author wrote it: analysis reads a field of the
    /// record a transition runs on as <c>self.Field</c>, which the author
    /// wrote as <c>Field</c>.</summary>
    private static string Written(AstNode node) => Written(Describe(node));

    private static string Written(string spelled) => Spelling.Replace(SelfRead.Replace(spelled, ""), ".");

    // Analysis spells a variant `Union.Variants.Case`; the author writes `Union.Case`.
    private static readonly System.Text.RegularExpressions.Regex Spelling = new(
        @"\.Variants\.(?=[A-Za-z_])", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Whether <paramref name="node"/> reads the record's field
    /// <paramref name="field"/>, as <c>self.Field</c> or bare.</summary>
    private static bool ReadsField(AstNode node, string field) => node switch
    {
        IdentifierExpr id => id.Name == field,
        QualifiedIdentifierExpr dotted => dotted.Parts.Count > 1 && dotted.Parts[0] == "self" && dotted.Parts[1] == field
            || dotted.Parts[0] == field,
        MemberAccessExpr { Object: IdentifierExpr { Name: "self" } } member when member.MemberName == field => true,
        _ => AstWalk.Children(node).Any(child => ReadsField(child, field)),
    };

    private static readonly System.Text.RegularExpressions.Regex SelfRead = new(
        @"\bself\.(?=[A-Za-z_])", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>What each field a check reads stands for after the update:
    /// the value the update sets it to, or the target for the governed field.
    /// A field the arrow keeps reads as itself.</summary>
    private static Dictionary<string, AstNode> ArrowBindings(ArrowObligation arrow)
    {
        var bindings = new Dictionary<string, AstNode>(StringComparer.Ordinal);
        foreach (var update in arrow.Arrow.WithUpdates)
            if (update.Path.Count == 1)
                bindings[update.Path[0]] = update.Value;
        if (arrow.TargetField is { } governed && arrow.Arrow.TargetVariant is { } target && !arrow.Arrow.Inherited)
            bindings[governed] = target;
        return bindings;
    }

    /// <summary>
    /// The fields of the record the arrow rebuilds that have no value read
    /// here: each a nested path of its <c>with</c> rebuilds
    /// (<see cref="RestatedGuards.RebuiltFields"/>), and the governed field
    /// where the arrow is inherited, whose state the union's block computes.
    /// <see cref="ArrowBindings"/> gives such a field no value, and read bare
    /// it is the field before the update, so a check that reads it is
    /// restated by no guard (Codex P1 on #1286, the rule review N3 set for a
    /// function's <c>with</c>).
    /// </summary>
    private static HashSet<string> ArrowUnbound(ArrowObligation arrow)
    {
        var unbound = RestatedGuards.RebuiltFields(arrow.Arrow.WithUpdates);
        if (arrow.TargetField is { } governed && arrow.Arrow.Inherited && !arrow.Arrow.IsUnchanged)
            unbound.Add(governed);
        return unbound;
    }

    private static ArrowCheckAnswer Unproven(
        ArrowObligation arrow, CheckClause check, string message, VerificationState state, VerificationFailureReason reason) =>
        new(state, reason, message, ArrowRemedies(arrow, check));

    /// <summary>
    /// The remedies for an arrow: guard it with <c>when</c>, or check it on
    /// the arrow with <c>check … rejects E.Member</c> against the block's
    /// error type, each spelled with the check read over the updated fields.
    /// A fact refuses no state, so its guarded arrow needs one below it for
    /// the states the guard leaves.
    /// </summary>
    internal static string ArrowRemedies(ArrowObligation arrow, CheckClause check)
    {
        var spelled = RestatedGuards.Spelled(check.Condition, ArrowBindings(arrow), ArrowUnbound(arrow)) is { } bound
            ? Written(bound)
            : null;
        var when = spelled is null
            ? $"a `when` under which `{Written(check.Condition)}` holds after the update"
            : $"`when {spelled}`";
        var guard = arrow.IsFact
            ? $"guard the arrow with {when}, and add an arrow below it for when it does not hold, since a fact refuses no state"
            : $"guard the arrow with {when}";
        var condition = spelled ?? "<condition>";
        var checkIt = arrow.ErrorUnion is { } union
            ? $"check it on the arrow: `check {condition} rejects {union}.<Member>`, with a member of {union}, "
                + $"the error type {(arrow.IsFact ? "the group" : "the block")} rejects with"
                + (arrow.ErrorImport is { } import
                    ? $", once this module {(arrow.ErrorFreeName is { } free ? $"{free} and " : "")}imports it: `{import}`"
                    : "")
                + (arrow.ErrorValue is { } value
                    ? $"; or reject with the value the block reads, which needs no import: `check {condition} rejects {value}`"
                    : "")
            : $"check it on the arrow: `check {condition} rejects <Error>.<Member>`, with a member of an error union of yours";
        return $"Remedies, in order: 1) {guard}; 2) {checkIt}.";
    }

    private sealed partial class RootProof
    {
        /// <summary>
        /// Proves one check of the record <paramref name="arrow"/> rebuilds,
        /// over the fields after its update, at <paramref name="site"/>, the
        /// root of its update. A check a condition on the arrow restates holds
        /// without Z3.
        /// </summary>
        public ArrowCheckAnswer ProveArrowCheck(ArrowObligation arrow, BoundSite site, CheckClause check)
        {
            var host = arrow.Host;
            var fieldNames = host.Fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            var hostFields = _root.HostFields ?? new HashSet<string>(StringComparer.Ordinal);
            var bindings = ArrowBindings(arrow);
            var unbound = ArrowUnbound(arrow);

            // A field the check reads is the field itself where nothing on the
            // arrow shadows its name and the arrow does not rebuild it, so a
            // restated guard reads the same value.
            var read = new HashSet<string>(StringComparer.Ordinal);
            FreeIdentifiers.CollectEvaluatedHeads(check.Condition, read);
            read.IntersectWith(fieldNames);
            // Analysis reads a field as `self.Field` in the arrow's code, and
            // the check reads it bare, so both are compared as written.
            var holding = RestatedGuards.HoldingConditions(site.Guards).Select(Written).ToHashSet(StringComparer.Ordinal);
            var restates = read.All(field => bindings.ContainsKey(field) || hostFields.Contains(field) && !unbound.Contains(field))
                && RestatedGuards.Spelled(check.Condition, bindings, unbound) is { } restated
                && holding.Contains(Written(restated));

            string Shown() => ShownText(arrow);
            ArrowCheckAnswer CannotProve(string what, VerificationState state, VerificationFailureReason reason) =>
                Unproven(arrow, check,
                    $"cannot prove that {Owner(arrow)} `{Shown()}` is a valid {host.Name}: Z3 does not read {Written(what)}.",
                    state, reason);

            // The state the arrow starts from: the record, valid, so each of
            // its checks holds of it, and each field its projection.
            if (Self(host) is not { } self)
                return CannotProve($"a value of {host.Name}", VerificationState.Refused, VerificationFailureReason.RefusedOperator);
            var before = new Dictionary<string, Expr>(StringComparer.Ordinal);
            foreach (var field in host.Fields)
            {
                try
                {
                    before[field.Name] = _encoder.Project(self.Term, field.Name);
                }
                catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                {
                    // A field Z3 has no sort for is read by no check it proves.
                }
            }
            var definitionMark = _encoder.OverflowObligations.Count;
            var reading = ReadArrow(site, arrow, hostFields, self.Term, before);
            var facts = new List<BoolExpr>(_baseFacts);
            facts.AddRange(self.Facts);
            facts.AddRange(reading.Facts);
            try { EnsureGuardsDefined(reading, facts.Concat(StandingAxioms())); }
            catch (EncoderUnknownException exception) when (exception is not EncoderResourceException)
            {
                return CannotProve(exception.Message, VerificationState.Refused, ModuleVcGenerator.RefusalReasonFor(exception));
            }
            if (restates)
            {
                try { _encoder.EnsureDefined(facts.Concat(StandingAxioms()), definitionMark); }
                catch (EncoderUnknownException exception) when (exception is not EncoderResourceException)
                {
                    return CannotProve(exception.Message, VerificationState.Refused, ModuleVcGenerator.RefusalReasonFor(exception));
                }
                return new ArrowCheckAnswer(VerificationState.Verified, null, null, null);
            }
            foreach (var invariant in host.Checks)
            {
                var depth = _encoder.PathDepth;
                try
                {
                    facts.Add(_encoder.EncodeBool(invariant.Condition, before));
                }
                catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                {
                    // A check Z3 does not read gives no fact about the state.
                    _encoder.TrimPath(depth);
                }
            }

            // The state after: each field the update sets, read where the
            // arrow's names are.
            var after = new Dictionary<string, Expr>(before, StringComparer.Ordinal);
            var unread = new Dictionary<string, string>(StringComparer.Ordinal);
            _encoder.PathFactRecorded = facts.Add;
            try
            {
                foreach (var update in arrow.Arrow.WithUpdates)
                {
                    if (update.Path.Count != 1)
                    {
                        unread.TryAdd(update.Path[0], $"the nested update `{string.Join(".", update.Path)}`");
                        continue;
                    }
                    var type = host.Fields.FirstOrDefault(f => f.Name == update.Path[0])?.Type;
                    if (TryEncode(update.Value, reading.Env, type is null ? null : BaseTypeName(type), out var term, out var failure))
                        after[update.Path[0]] = term!;
                    else
                        unread[update.Path[0]] = failure!;
                }
                if (arrow.TargetField is { } governed && read.Contains(governed))
                {
                    if (arrow.Arrow.Inherited || arrow.Arrow.TargetVariant is not { } target)
                    {
                        if (!arrow.Arrow.IsUnchanged)
                            unread[governed] = "the state an inherited arrow enters";
                    }
                    else
                    {
                        var type = host.Fields.FirstOrDefault(f => f.Name == governed)?.Type;
                        if (TryEncode(StateValue(target, type), reading.Env, type is null ? null : BaseTypeName(type), out var term, out var failure))
                            after[governed] = term!;
                        else
                            unread[governed] = failure!;
                    }
                }
            }
            finally
            {
                _encoder.PathFactRecorded = null;
            }

            if (read.FirstOrDefault(unread.ContainsKey) is { } lost)
                return CannotProve(unread[lost], VerificationState.Refused, VerificationFailureReason.RefusedOperator);
            if (read.FirstOrDefault(field => !after.ContainsKey(field)) is { } unsorted)
                return CannotProve($"the field `{unsorted}`", VerificationState.Refused, VerificationFailureReason.RefusedOperator);

            BoolExpr holds;
            try
            {
                holds = _encoder.EncodeBool(check.Condition, after);
            }
            catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
            {
                return CannotProve(Unreadable(check.Condition, ex), VerificationState.Refused, VerificationFailureReason.RefusedOperator);
            }
            facts.AddRange(StandingAxioms());
            using var solver = SolverBounds.NewSolver(_ctx, coreFallback: true);
            foreach (var fact in facts)
                solver.Assert(fact);
            foreach (var guard in reading.Guards)
                solver.Assert(guard);
            solver.Assert(_ctx.MkNot(holds));

            // The arrow's own names first, then the fields in the record's
            // order: the counterexample reads as the call, then the state.
            var inputs = reading.Env
                .Where(e => e.Key != "self" && (!fieldNames.Contains(e.Key) || !hostFields.Contains(e.Key)))
                .OrderBy(e => e.Key, StringComparer.Ordinal)
                .Select(e => (Name: e.Key, Term: e.Value))
                .Concat(host.Fields.Where(f => before.ContainsKey(f.Name)).Select(f => (Name: f.Name, Term: before[f.Name])))
                .ToList();
            // A field of a name the update reads (a fact's payload binding,
            // `evt.Amount`) is shown by its value too (review N5).
            var shownNodes = arrow.Arrow.WithUpdates.Select(u => u.Value)
                .Concat(arrow.Arrow.TargetVariant is { } shownTarget ? [shownTarget] : Array.Empty<AstNode>())
                .ToList();
            var fieldReads = FieldReadTerms(shownNodes, reading.Env);
            var evaluations = new List<Expr> { holds };
            evaluations.AddRange(inputs.Select(i => i.Term));
            evaluations.AddRange(reading.Env.Values);
            evaluations.AddRange(after.Values);
            evaluations.AddRange(fieldReads.Select(r => r.Term));
            Status status;
            try { status = _encoder.CheckWitness(solver, facts.Concat(reading.Guards), evaluations.ToArray(), definitionMark); }
            catch (EncoderUnknownException exception) when (exception is not EncoderResourceException)
            {
                return CannotProve(exception.Message, VerificationState.Refused, ModuleVcGenerator.RefusalReasonFor(exception));
            }
            switch (status)
            {
                case Status.UNSATISFIABLE:
                    return new ArrowCheckAnswer(VerificationState.Verified, null, null, null);
                case Status.SATISFIABLE when reading.Unread.Count == 0:
                {
                    var found = solver.Model;
                    var model = SmallModel(solver, evaluations, inputs, found);
                    // The names the update reads, the fields the check reads,
                    // and the fields of a name the update reads.
                    var shownInputs = inputs
                        .Where(input => read.Contains(input.Name) && fieldNames.Contains(input.Name)
                            || shownNodes.Any(node => FreeIdentifiers.ReferencesName(node, input.Name)
                                || (fieldNames.Contains(input.Name) && ReadsField(node, input.Name))))
                        .Select(input => (input.Name, Value: Z3Values.Render(model.Eval(input.Term))))
                        .Where(input => Z3Values.IsLiteral(input.Value))
                        .Select(input => $"{input.Name} = {input.Value}")
                        .ToList();
                    shownInputs.AddRange(fieldReads
                        .Select(read => (read.Spelled, Value: Z3Values.Render(model.Eval(read.Term))))
                        .Where(read => Z3Values.IsLiteral(read.Value))
                        .Select(read => $"{read.Spelled} = {read.Value}"));
                    var rejection = LandingConstantJudge.RejectionSpelling(check, host.Name);
                    var found2 = shownInputs.Count > 0
                        ? $"Z3 found that for {string.Join(", ", shownInputs)} it fails"
                        : "Z3 found a state for which it fails";
                    var message = $"{Owner(arrow)} `{Shown()}` may not be a valid {host.Name}: "
                        + $"{found2} `{Written(check.Condition)}`"
                        + (rejection is null ? "." : $" ({rejection}).");
                    var witness = reading.Env.Where(pair => pair.Key != "self").ToDictionary(pair => pair.Key,
                        pair => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: Z3Values.Render(model.Eval(pair.Value))));
                    witness["__state"] = new WitnessModel(WitnessKind.Shape, Fields: before.ToDictionary(pair => pair.Key,
                        pair => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: Z3Values.Render(model.Eval(pair.Value)))));
                    witness["__after"] = new WitnessModel(WitnessKind.Shape, Fields: after.ToDictionary(pair => pair.Key,
                        pair => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: Z3Values.Render(model.Eval(pair.Value)))));
                    witness["__condition"] = new WitnessModel(WitnessKind.Primitive, PrimitiveValue: model.Eval(holds));
                    return Unproven(arrow, check, message, VerificationState.Failed, VerificationFailureReason.ProofDisproven)
                        with { Witness = new WitnessModel(WitnessKind.Shape, Fields: witness) };
                }
                case Status.SATISFIABLE:
                    return CannotProve(reading.Unread[0], VerificationState.Refused, VerificationFailureReason.RefusedOperator);
                default:
                    return CannotProve($"an answer in its bounds{SolverUnknown.Describe(solver.ReasonUnknown)}",
                        VerificationState.Unverified, SolverUnknown.Classify(solver.ReasonUnknown));
            }
        }

        private (Expr Term, List<BoolExpr> Facts)? _self;
        private bool _selfBound;

        /// <summary>The record the arrow starts from, as one term with the
        /// facts its checks state: a value of the record passed its checks
        /// where it was built (§3.6).</summary>
        private (Expr Term, List<BoolExpr> Facts)? Self(CheckedType host)
        {
            if (!_selfBound)
            {
                _selfBound = true;
                _self = Bind("self", TypeRef.Simple(host.Name, host.Declaration.Location));
            }
            return _self;
        }

        /// <summary>A target that names a state of the governed field's union
        /// with no payload, in the spelling the encoder reads a variant value
        /// in (<c>Union.Variants.State</c>); any other target as written.</summary>
        private AstNode StateValue(AstNode target, TypeRef? type)
        {
            if (type is null || target is not IdentifierExpr { Name: var name })
                return target;
            var variants = _analysis.EffectiveVariantsOf(type.Name);
            return variants is not null && variants.Any(v => v.Name == name && v.IsPayloadFree)
                ? new QualifiedIdentifierExpr([type.Name, "Variants", name], target.Location)
                : target;
        }

        /// <summary>What Z3 reads on an arrow: a term per name its update,
        /// its target and its guards read, and each field the block's record
        /// has, with the facts their types state; and the guards.</summary>
        private SiteReading ReadArrow(
            BoundSite site, ArrowObligation arrow, HashSet<string> hostFields, Expr self, Dictionary<string, Expr> fields)
        {
            var reading = new SiteReading();
            reading.Env["self"] = self;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var update in arrow.Arrow.WithUpdates)
                FreeIdentifiers.CollectEvaluatedHeads(update.Value, names);
            if (arrow.Arrow.TargetVariant is { } target && !arrow.Arrow.Inherited)
                FreeIdentifiers.CollectEvaluatedHeads(target, names);
            foreach (var guard in site.Guards)
                GuardNames(guard, names);
            names.Remove("self");

            foreach (var name in names.OrderBy(n => n, StringComparer.Ordinal))
            {
                // A field's name the arrow leaves readable is the field.
                if (hostFields.Contains(name) && fields.TryGetValue(name, out var field))
                {
                    reading.Env[name] = field;
                    continue;
                }
                if (TypeAt(site, name) is not { } type || TermFor(site, name, type) is not { } bound)
                    continue;
                reading.Env[name] = bound.Term;
                reading.Facts.AddRange(bound.Facts);
            }

            _encoder.PathFactRecorded = reading.Facts.Add;
            try
            {
                foreach (var guard in site.Guards)
                {
                    var depth = _encoder.PathDepth;
                    var mark = _encoder.OverflowObligations.Count;
                    var earlier = reading.Guards.ToArray();
                    try
                    {
                        reading.Guards.Add(ReadGuard(guard, reading.Env));
                    }
                    catch (Exception ex) when (ex is not EncoderResourceException && (ex is EncoderUnknownException or Z3Exception))
                    {
                        _encoder.TrimPath(depth);
                        reading.Unread.Add(GuardUnread(guard, ex));
                    }
                    reading.GuardDefinitions.Add((mark, _encoder.OverflowObligations.Count, earlier));
                }
            }
            finally
            {
                _encoder.PathFactRecorded = null;
            }
            if (site.UnrecordedCondition)
                reading.Unread.Add("the condition that leads here");
            return reading;
        }
    }
}
