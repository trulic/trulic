using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Z3Exception = Microsoft.Z3.Z3Exception;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Verification.Smt;

internal static partial class LandingProofGenerator
{
    internal sealed record ArrowObligation(
        BoundRecordDecl Host,
        BoundTransitionArrow Arrow,
        ProtectedValues Protected,
        string Name,
        string? TargetField,
        bool IsFact,
        string? ErrorUnion,
        string? ErrorImport = null,
        string? ErrorFreeName = null,
        string? ErrorValue = null)
    {
        /// <inheritdoc cref="ProtectedValues.DecidesAt"/>
        public bool HidesValues => Protected.DecidesAt(Arrow.Location);
    }

    internal sealed record ArrowCheckAnswer(
        VerificationState State, VerificationFailureReason? Reason, string? Message, string? Help, WitnessModel? Witness = null);

    internal sealed record ArrowAnswer(
        IReadOnlyDictionary<int, ArrowCheckAnswer> Checks, Diagnostic? Diagnostic, int DiagnosticCheck);

    internal static ArrowAnswer ProveArrow(
        ArrowObligation arrow, IReadOnlyList<int> owed, BoundModule hir, bool proveOnly = false)
    {
        var checks = arrow.Host.Checks;
        var answers = new Dictionary<int, ArrowCheckAnswer>();
        if (ArrowRoot(arrow, hir) is not { } root)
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
            var sites = RootSites.Collect(root, hir);
            var node = root.Node;
            var found = hir.SitesIn(root,
                at => at.GetType() == node.GetType() && at.Location == node.Location && at.End == node.End);
            var site = found.Count > 0 ? found[0] : default;
            var proof = new RootProof(ctx, root, sites, hir, proveOnly);
            ArrowCheckAnswer? firstFailure = null;
            foreach (var index in owed)
            {
                if (proveOnly && firstFailure is not null)
                {
                    answers[index] = firstFailure;
                    continue;
                }
                var answer = site.Node is null
                    ? Unproven(arrow, checks[index],
                        $"cannot prove that {Owner(arrow)} `{ShownText(arrow)}` is a valid {arrow.Host.Name}: "
                        + "Z3 reads no code of this arrow.",
                        VerificationState.Refused, VerificationFailureReason.RefusedOperator)
                    : proof.ProveArrowCheck(arrow, site, checks[index]);
                if (proveOnly && answer.State != VerificationState.Verified)
                    firstFailure = answer;
                answers[index] = answer;
            }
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

    private static CodeRoot? ArrowRoot(ArrowObligation arrow, BoundModule hir)
    {
        var values = arrow.Arrow.Updates.Select(u => u.Value.Syntax).ToList();
        var targetSyntax = arrow.Arrow.Target?.Syntax;
        if (SyntaxView.Of(arrow.Host.Syntax) is not DeclarationSyntax hostDecl)
            return null;
        foreach (var root in CodeRootEnumerator.Enumerate(hir.Syntax, hostDecl, hir.Analysis.BuiltOver))
        {
            if (root.Kind == CodeRootKind.TransitionWithUpdate && values.Any(v => ReferenceEquals(v, root.Node.Node)))
                return root;
            if (root.Kind == CodeRootKind.TransitionTarget && targetSyntax is not null && ReferenceEquals(root.Node.Node, targetSyntax))
                return root;
        }
        return null;
    }

    private static SourceLocation ArrowLocation(BoundTransitionArrow arrow) =>
        arrow.Updates.Length > 0 ? arrow.Updates[0].Location
        : arrow.Target?.Location ?? arrow.Location;

    private static string ShownText(ArrowObligation arrow)
    {
        var updates = arrow.Arrow.Updates;
        if (updates.Length > 0)
            return updates.Any(u => arrow.Protected.Cuts(u.Value))
                ? "with { … }"
                : "with { " + string.Join(", ", updates.Select(u => $"{string.Join(".", u.Path)}: {Written(u.Value, arrow.Protected)}")) + " }";
        return arrow.Arrow.Target is not { } target ? "=> unchanged"
            : arrow.Protected.Cuts(target) ? "=> …" : $"=> {Written(target, arrow.Protected)}";
    }

    private static string Owner(ArrowObligation arrow) => $"`{arrow.Name}`'s";

    private static string Written(BoundNode node, ProtectedValues hidden) => Written(Describe(node, hidden));

    private static string Written(string spelled) => Spelling.Replace(SelfRead.Replace(spelled, ""), ".");

    // Analysis spells a variant `Union.Variants.Case`; the author writes `Union.Case`.
    private static readonly System.Text.RegularExpressions.Regex Spelling = new(
        @"\.Variants\.(?=[A-Za-z_])", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static bool ReadsField(BoundNode root, string field)
    {
        var pending = new Stack<BoundNode>();
        var scratch = new List<BoundNode>(8);
        pending.Push(root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is BoundExpr expr)
                node = HirBinder.Unwrap(expr);
            switch (node)
            {
                case BoundFieldReference f when f.Name == field:
                    return true;
                case BoundReference r when r.Name == field:
                    return true;
                case BoundPath { Parts.Length: > 0 } dotted
                    when (dotted.Parts.Length > 1 && dotted.Parts[0] == "self" && dotted.Parts[1] == field)
                        || dotted.Parts[0] == field:
                    return true;
                case BoundMemberAccess { Object: var obj, Member: var member }
                    when member == field && HirBinder.Unwrap(obj).WrittenName == "self":
                    return true;
            }
            scratch.Clear();
            HirWalk.AppendChildren(node, scratch);
            for (var i = scratch.Count - 1; i >= 0; i--)
                pending.Push(scratch[i]);
        }
        return false;
    }

    private static readonly System.Text.RegularExpressions.Regex SelfRead = new(
        @"\bself\.(?=[A-Za-z_])", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static Dictionary<string, BoundExpr> ArrowBindings(ArrowObligation arrow)
    {
        var bindings = new Dictionary<string, BoundExpr>(StringComparer.Ordinal);
        foreach (var update in arrow.Arrow.Updates)
            if (update.Path.Length == 1)
                bindings[update.Path[0]] = update.Value;
        if (arrow.TargetField is { } governed && arrow.Arrow.Target is { } target && !arrow.Arrow.Inherited)
            bindings[governed] = target;
        return bindings;
    }

    private static HashSet<string> ArrowUnbound(ArrowObligation arrow)
    {
        var unbound = RestatedGuards.RebuiltFields(arrow.Arrow.Updates);
        if (arrow.TargetField is { } governed && arrow.Arrow.Inherited && !arrow.Arrow.IsUnchanged)
            unbound.Add(governed);
        return unbound;
    }

    private static ArrowCheckAnswer Unproven(
        ArrowObligation arrow, BoundCheck check, string message, VerificationState state, VerificationFailureReason reason) =>
        new(state, reason, message, ArrowRemedies(arrow, check));

    internal static string ArrowRemedies(ArrowObligation arrow, BoundCheck check)
    {
        var spelled = Whole(RestatedGuards.Restated(check.Condition, ArrowBindings(arrow), ArrowUnbound(arrow)), arrow.Protected) is { } bound
            ? Written(bound)
            : null;
        var when = spelled is null
            ? $"a `when` under which `{Written(check.Condition, arrow.Protected)}` holds after the update"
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
        public ArrowCheckAnswer ProveArrowCheck(ArrowObligation arrow, BoundSite site, BoundCheck check)
        {
            var host = arrow.Host;
            var fieldNames = host.Fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            var hostFields = _root.HostFields ?? new HashSet<string>(StringComparer.Ordinal);
            var bindings = ArrowBindings(arrow);
            var unbound = ArrowUnbound(arrow);

            var read = new HashSet<string>(StringComparer.Ordinal);
            CollectEvaluatedHeads(check.Condition, read);
            read.IntersectWith(fieldNames);
            var holding = RestatedGuards.HoldingConditions(site.Guards).Select(Written).ToHashSet(StringComparer.Ordinal);
            var restates = read.All(field => bindings.ContainsKey(field) || hostFields.Contains(field) && !unbound.Contains(field))
                && RestatedGuards.Restated(check.Condition, bindings, unbound) is { } restated
                && holding.Contains(Written(AstShape.Format(restated)));

            string Shown() => ShownText(arrow);
            ArrowCheckAnswer CannotProve(string what, VerificationState state, VerificationFailureReason reason) =>
                Unproven(arrow, check,
                    $"cannot prove that {Owner(arrow)} `{Shown()}` is a valid {host.Name}: Z3 does not read {(arrow.HidesValues ? "all of it" : Written(what))}.",
                    state, reason);

            if (HostOf(host) is not { } self)
                return CannotProve($"a value of {host.Name}", VerificationState.Refused, VerificationFailureReason.RefusedOperator);
            var before = self.Fields;
            var definitionMark = _encoder.OverflowObligations.Count;
            var reading = ReadArrow(site, arrow, hostFields, read, self);
            var facts = new List<BoolExpr>(_baseFacts);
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
            var after = new Dictionary<string, Expr>(before, StringComparer.Ordinal);
            var unread = new Dictionary<string, string>(StringComparer.Ordinal);
            _encoder.PathFactRecorded = facts.Add;
            try
            {
                foreach (var update in arrow.Arrow.Updates)
                {
                    if (update.Path.Length != 1)
                    {
                        unread.TryAdd(update.Path[0], $"the nested update `{string.Join(".", update.Path)}`");
                        continue;
                    }
                    var type = host.Fields.FirstOrDefault(f => f.Name == update.Path[0])?.Type;
                    if (TryEncode(update.Value, reading.Env, type is null ? null : BaseTypeName(type), out var term, out var failure))
                    {
                        after[update.Path[0]] = term!;
                        // The update lands before the record's checks run, and the landing owes its own proof.
                        if (type?.Type is { } landed)
                            AddTypeFacts(landed, term!, facts);
                    }
                    else
                        unread[update.Path[0]] = failure!;
                }
                if (arrow.Arrow is { Inherited: false, Target: { } entered })
                    AddPayloadFacts(entered, reading.Env, facts);
                if (arrow.TargetField is { } governed && read.Contains(governed))
                {
                    if (arrow.Arrow.Inherited || arrow.Arrow.Target is not { } target)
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
                return CannotProve(Unreadable(check.Condition, ex.Message, _hir.Protected), VerificationState.Refused, VerificationFailureReason.RefusedOperator);
            }
            facts.AddRange(StandingAxioms());
            using var solver = SolverBounds.NewSolver(_ctx, coreFallback: true);
            foreach (var fact in facts)
                solver.Assert(fact);
            foreach (var guard in reading.Guards)
                solver.Assert(guard);
            solver.Assert(_ctx.MkNot(holds));

            var inputs = _proveOnly
                ? null
                : reading.Env
                    .Where(e => e.Key != "self" && (!fieldNames.Contains(e.Key) || !hostFields.Contains(e.Key)))
                    .OrderBy(e => e.Key, StringComparer.Ordinal)
                    .Select(e => (Name: e.Key, Term: e.Value))
                    .Concat(host.Fields.Where(f => before.ContainsKey(f.Name)).Select(f => (Name: f.Name, Term: before[f.Name])))
                    .ToList();
            var shownNodes = _proveOnly
                ? null
                : arrow.Arrow.Updates.Select(u => u.Value)
                    .Concat(arrow.Arrow.Target is { } shownTarget ? [shownTarget] : Array.Empty<BoundExpr>())
                    .ToList();
            var fieldReads = _proveOnly ? null : FieldReadTerms(shownNodes!, reading.Env);
            Expr[] evaluationArray;
            List<Expr>? evaluations = null;
            if (_proveOnly)
            {
                evaluationArray = Array.Empty<Expr>();
            }
            else
            {
                evaluations = new List<Expr> { holds };
                evaluations.AddRange(inputs!.Select(i => i.Term));
                evaluations.AddRange(reading.Env.Values);
                evaluations.AddRange(after.Values);
                evaluations.AddRange(fieldReads!.Select(r => r.Term));
                evaluationArray = evaluations.ToArray();
            }
            Status status;
            try { status = _encoder.CheckWitness(solver, facts.Concat(reading.Guards), evaluationArray, definitionMark); }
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
                    if (_proveOnly)
                        return new ArrowCheckAnswer(VerificationState.Failed, VerificationFailureReason.ProofDisproven, null, null);
                    var found = solver.Model;
                    var model = SmallModel(solver, evaluations!, inputs!, found);
                    var shownInputs = inputs!
                        .Where(input => read.Contains(input.Name) && fieldNames.Contains(input.Name)
                            || shownNodes!.Any(node => ReferencesName(node, input.Name)
                                || (fieldNames.Contains(input.Name) && ReadsField(node, input.Name))))
                        .Select(input => (input.Name, Value: _encoder.Show(model, input.Term)))
                        .Where(input => Z3Values.IsLiteral(input.Value))
                        .Select(input => $"{input.Name} = {input.Value}")
                        .ToList();
                    shownInputs.AddRange(fieldReads!
                        .Select(read => (read.Spelled, Value: _encoder.Show(model, read.Term)))
                        .Where(read => Z3Values.IsLiteral(read.Value))
                        .Select(read => $"{read.Spelled} = {read.Value}"));
                    var rejection = RejectionForms.Spelling(check, host.Name);
                    var found2 = !arrow.HidesValues && shownInputs.Count > 0
                        ? $"Z3 found that for {string.Join(", ", shownInputs)} it fails"
                        : "Z3 found a state for which it fails";
                    var message = $"{Owner(arrow)} `{Shown()}` may not be a valid {host.Name}: "
                        + $"{found2} `{Written(check.Condition, arrow.Protected)}`"
                        + (rejection is null ? "." : $" ({rejection}).");
                    if (arrow.HidesValues)
                        return Unproven(arrow, check, message, VerificationState.Failed, VerificationFailureReason.ProofDisproven);
                    var witness = reading.Env.Where(pair => pair.Key != "self").ToDictionary(pair => pair.Key,
                        pair => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: _encoder.Show(model, pair.Value)));
                    witness["__state"] = new WitnessModel(WitnessKind.Shape, Fields: before.ToDictionary(pair => pair.Key,
                        pair => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: _encoder.Show(model, pair.Value))));
                    witness["__after"] = new WitnessModel(WitnessKind.Shape, Fields: after.ToDictionary(pair => pair.Key,
                        pair => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: _encoder.Show(model, pair.Value))));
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

        // As for an update: each value of the payload lands before the record's checks run.
        private void AddPayloadFacts(BoundExpr target, Dictionary<string, Expr> env, List<BoolExpr> facts)
        {
            var values = new List<BoundNode>();
            HirWalk.AppendChildren(HirBinder.Unwrap(target), values);
            foreach (var child in values)
            {
                if ((child is BoundFieldInit init ? init.Value : child as BoundExpr) is not { Synthesized: false } value)
                    continue;
                foreach (var (type, _) in LandingSites.TypesAt(value.Syntax, _hir.Analysis))
                {
                    if (!TryEncode(ValueOf(value, type, _hir), env, null, out var term, out _))
                        continue;
                    var read = CheckEnv(type, term!);
                    foreach (var check in _hir.Checks(type.Checks))
                        TryRan(check.Condition, read, holds: true, facts, out _);
                }
            }
        }

        private BoundExpr StateValue(BoundExpr target, BoundTypeRef? type)
        {
            var unwrapped = HirBinder.Unwrap(target);
            if (type is not null && unwrapped.WrittenName is { } name
                && _hir.Analysis.EffectiveVariantsOf(type.LookupName(_hir.Analysis)) is { } variants
                && variants.Any(v => v.Name == name && v.IsPayloadFree))
            {
                return new BoundPath(Synthesis.NoSyntax, null, [type.Head, "Variants", name], null, null)
                {
                    Synthesized = true,
                    SynthesizedAt = target.Location,
                };
            }
            return target;
        }

        private SiteReading ReadArrow(
            BoundSite site, ArrowObligation arrow, HashSet<string> hostFields, IReadOnlyCollection<string> judged, Host host)
        {
            var reading = new SiteReading();
            reading.Env["self"] = host.Self;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var update in arrow.Arrow.Updates)
                CollectEvaluatedHeads(update.Value, names);
            if (arrow.Arrow.Target is { } target && !arrow.Arrow.Inherited)
                CollectEvaluatedHeads(target, names);
            foreach (var guard in site.Guards)
                GuardNames(guard, names);
            names.Remove("self");

            foreach (var name in names.OrderBy(n => n, StringComparer.Ordinal))
            {
                // A field's name the arrow leaves readable is the field.
                if (hostFields.Contains(name) && host.Fields.TryGetValue(name, out var field))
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
            ReadState(site, reading, judged, arrow.Arrow);
            if (site.UnrecordedCondition)
                reading.Unread.Add("the condition that leads here");
            return reading;
        }
    }
}
