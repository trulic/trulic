using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Policy = Trulic.Verification.MutationDisclosurePolicy;

namespace Trulic.Verification;

internal sealed class DocMutationRedaction
{
    private readonly IReadOnlyList<ParsedModule> _modules;
    private readonly DocRedaction _redaction;
    private readonly Dictionary<string, HashSet<SyntaxNode>> _hiddenValues = new(StringComparer.Ordinal);
    private readonly HashSet<string> _protectedSamples = new(StringComparer.Ordinal);
    private readonly HashSet<string> _secretSubjects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BoundFunctionDecl> _functions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BoundModule> _functionOwners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), bool>> _edits =
        new(StringComparer.Ordinal);

    public DocMutationRedaction(IReadOnlyList<ParsedModule> modules, IReadOnlyList<BoundModule>? prebound = null)
    {
        _modules = modules;
        var bound = HirBinder.ReuseOrBind(modules, prebound);
        _redaction = DocRedaction.ForBoundModules(bound);
        foreach (var module in bound)
            foreach (var declaration in module.Declarations)
            {
                var subject = module.Name + "." + declaration.Name;
                if (declaration is BoundFunctionDecl function && _functions.TryAdd(subject, function))
                    _functionOwners[subject] = module;
                // The tag of a return hides a result by its position (MutationDisclosurePolicy).
                var hidden = _redaction.HiddenInRule(module, declaration, results: false);
                if (hidden is not null)
                    _hiddenValues[subject] = hidden;
                if (_redaction.ProtectsEvidence(module, declaration) || _redaction.Implementations.Contains(subject))
                    _secretSubjects.Add(subject);
                if (_redaction.ProtectsGeneratedInputs(module, declaration))
                    _protectedSamples.Add(subject);
            }
    }

    public DocMutationVariant Shown(DocMutationVariant variant) => Shown(variant, null);

    public DocMutationVariant Shown(DocMutationVariant variant, IReadOnlySet<DocEvidenceReference>? verified)
    {
        var statesSecrets = _secretSubjects.Contains(variant.Subject);
        var protectedSamples = _protectedSamples.Contains(variant.Subject);
        string? Text(string? text, bool statesInputs) =>
            text is not null && Policy.MutationDisclosurePolicyFunctions.HidesText(
                statesInputs, statesSecrets, protectedSamples, _redaction.Fields.Renders(text))
                ? DocRedaction.Placeholder : text;
        var edit = ShowsEdit(variant) ? Text(variant.Edit, statesInputs: false)! : DocRedaction.Placeholder;
        var caught = verified is not null && Policy.MutationDisclosurePolicyFunctions.ShowsCatchingRows(
            variant.Verdict == DocMutationVerdict.DistinguishedByRowFailure,
            variant.Verdict == DocMutationVerdict.DistinguishedByDefect, statesSecrets, edit != DocRedaction.Placeholder)
            ? variant.CaughtBy?.Where(row => Policy.MutationDisclosurePolicyFunctions.ShowsReference(
                verified.Contains(row), _secretSubjects.Contains(row.Target))).ToArray()
            : null;
        var shownRow = Text(variant.Row, statesInputs: true);
        var shownRejection = Text(variant.VariantRejectionDisplay, statesInputs: true);
        return variant with
        {
            Edit = edit,
            CaughtBy = caught is { Length: > 0 } ? caught : null,
            Cause = Text(variant.Cause, statesInputs: true),
            Witness = Text(variant.Witness, statesInputs: true),
            Row = shownRow is null or DocRedaction.Placeholder ? shownRow : ShownRow(shownRow, variant.Subject),
            ComparedInput = variant.ComparedInput?.Select(value =>
                value with { Display = Text(value.Display, statesInputs: true)! }).ToArray(),
            VariantRejectionDisplay = shownRejection is null or DocRedaction.Placeholder
                ? shownRejection : ShownRejection(shownRejection, variant.Subject),
            Sampling = variant.Sampling is { } sampling
                ? sampling with
                {
                    BoundaryInputs = [.. sampling.BoundaryInputs.Select(input => Text(input, statesInputs: true)!)],
                    Limitation = Text(sampling.Limitation, statesInputs: true),
                    ProverCause = Text(sampling.ProverCause, statesInputs: true),
                }
                : null,
        };
    }

    /// <summary><paramref name="row"/>, a row the run suggests for <paramref name="subject"/>, as a page shows the same
    /// row written in a verify block of the subject (<see cref="DocRedaction.HiddenIn"/>).</summary>
    private string ShownRow(string row, string subject)
    {
        if (_redaction.Results.IsEmpty && _redaction.Fields.IsEmpty)
            return row;
        if (_shownRows.TryGetValue((subject, row), out var known))
            return known;
        return _shownRows[(subject, row)] = Disclosed() ?? DocRedaction.Placeholder;

        string? Disclosed()
        {
            if (ModuleOf(subject) is not { } module)
                return null;
            var name = subject[(module.Name.Length + 1)..];
            var alias = !_functions.ContainsKey(subject);
            if (ConjectureSampler.WithRow(module, name, alias, row) is not var (edited, label, _, _, start))
                return null;
            var bound = HirBinder.Bind([.. _modules.Select(other => ReferenceEquals(other, module) ? edited : other)]);
            var owner = bound.First(candidate => ReferenceEquals(candidate.Syntax, edited));
            BoundDecl? host = alias ? owner.Declaration<BoundTypeAliasDecl>(name) : owner.Declaration<BoundFunctionDecl>(name);
            var verify = host switch
            {
                BoundFunctionDecl function => function.Verify,
                BoundTypeAliasDecl type => type.Verify,
                _ => [],
            };
            if (verify.FirstOrDefault(block => block.Name == label) is not { Rows: [var written] })
                return null;
            if (new DocRedaction(bound).HiddenIn(owner, host!, written) is not { Count: > 0 } hidden)
                return row;
            // Replace each outermost hidden value, from the last, so the earlier offsets hold.
            var text = row;
            foreach (var value in hidden.Where(node => node.Parent is not { } parent || !DocHiddenSource.Hides(hidden, parent))
                         .OrderByDescending(node => node.Span.Start))
            {
                var at = value.Span.Start - start;
                if (at < 0 || at + value.Span.Length > text.Length)
                    return null;
                text = text[..at] + DocRedaction.Placeholder + text[(at + value.Span.Length)..];
            }
            return text;
        }
    }

    private readonly Dictionary<(string Subject, string Row), string> _shownRows = [];

    /// <summary><paramref name="rejection"/>, the rejection a variant of <paramref name="subject"/> raised, with each
    /// payload field hidden that a page hides in a rejection of the subject. The subject's own protected inputs
    /// already hide the whole text, so the fields hidden here come from protected values the subject reads.</summary>
    private string ShownRejection(string rejection, string subject) =>
        _functions.TryGetValue(subject, out var function)
            && _redaction.Results.HiddenPayload(function, protectedArguments: [], PayloadKind.Rejection) is { } hidden
            ? Coverage.CallerRows.ShownRejection(
                rejection, function.ChannelsIn(_functionOwners[subject].Analysis.RejectionDomains).Kinds, hidden)
            : rejection;

    private ParsedModule? ModuleOf(string subject) =>
        _modules
            .Where(candidate => subject.StartsWith(candidate.Name + ".", StringComparison.Ordinal))
            .OrderByDescending(candidate => candidate.Name.Length)
            .FirstOrDefault();

    private bool ShowsEdit(DocMutationVariant variant)
    {
        if (_redaction.Implementations.Contains(variant.Subject)) return false;
        var module = ModuleOf(variant.Subject);
        if (module is not null && EditsOf(module).TryGetValue((variant.Subject, variant.Op, variant.Edit, variant.Occurrence), out var shows))
            return shows;
        _functions.TryGetValue(variant.Subject, out var function);
        return Policy.MutationDisclosurePolicyFunctions.ShowsEdit(
            Policy.EditText.Expression, Policy.EditPosition.Value, _hiddenValues.ContainsKey(variant.Subject) || _redaction.Results.Contains(function));
    }

    private IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), bool> EditsOf(ParsedModule module)
    {
        if (_edits.TryGetValue(module.Name, out var known))
            return known;
        var variants = MutationRatchet.InRunOrder(MutationVariantGenerator.Generate(module, _modules));
        var identities = MutationRatchet.Identities(variants);
        var edits = new Dictionary<(string, string, string, int), bool>();
        foreach (var variant in variants)
        {
            var (op, edit, occurrence) = identities[variant];
            edits[(variant.TargetFqn, op, edit, occurrence)] = ShowsSource(variant);
        }
        _edits[module.Name] = edits;
        return edits;
    }

    /// <summary>Whether a page or a build hint shows the edit of <paramref name="variant"/>.</summary>
    public bool ShowsEdit(MutationVariant variant) =>
        ShowsSource(variant) && !_redaction.Fields.Renders(MutationRatchet.EditOf(variant));

    private bool ShowsSource(MutationVariant variant)
    {
        if (_redaction.Implementations.Contains(variant.TargetFqn)) return false;
        _functions.TryGetValue(variant.TargetFqn, out var function);
        var (position, node) = function is null ? (Policy.EditPosition.Value, null) : Locate(function, variant.Location, variant.End);
        // A rounding step edits a `by` increment's literal or a precision.
        var byIncrement = node is not BoundRounded rounded || rounded.Increment is not null;
        var text = Policy.MutationDisclosurePolicyFunctions.TextOf(OperatorOf(variant.Op), byIncrement);
        // The text of a removed `if` leaves its body out.
        var shown = text == Policy.EditText.Guard && node is BoundIf decision ? decision.Condition.Syntax : node?.Syntax;
        var protectedEdit = text != Policy.EditText.Operator && _hiddenValues.TryGetValue(variant.TargetFqn, out var hidden)
            && (shown is null || hidden.Any(value => value.Span.Start < shown.Span.End && shown.Span.Start < value.Span.End));
        return !protectedEdit && Policy.MutationDisclosurePolicyFunctions.ShowsEdit(text, position, _redaction.Results.Contains(function));
    }

    private static (Policy.EditPosition Position, BoundNode? Node) Locate(BoundFunctionDecl function, SourceLocation at, SourceLocation? end)
    {
        foreach (var check in function.Checks)
        {
            if (Find(check.Condition, Policy.EditPosition.Condition) is { } condition) return condition;
            if (Find(check.Rejects, Policy.EditPosition.Rejection) is { } rejection) return rejection;
        }
        if (function.Body is { } body && Find(body, Policy.EditPosition.Value) is { } found) return found;
        return (Policy.EditPosition.Value, null);

        (Policy.EditPosition, BoundNode)? Find(BoundNode node, Policy.EditPosition position)
        {
            foreach (var child in HirWalk.Children(node))
                if (Find(child, PositionOf(node, child, position)) is { } deeper)
                    return deeper;
            return node.Location == at && node.End == end ? (position, node) : null;
        }
    }

    private static Policy.EditPosition PositionOf(BoundNode parent, BoundNode child, Policy.EditPosition position)
    {
        if (position != Policy.EditPosition.Value) return position;
        return parent switch
        {
            BoundReject => Policy.EditPosition.Rejection,
            BoundIf statement when ReferenceEquals(child, statement.Condition) => Policy.EditPosition.Condition,
            BoundConditional expression when ReferenceEquals(child, expression.Condition) => Policy.EditPosition.Condition,
            BoundMatchArm arm when ReferenceEquals(child, arm.Pattern) || ReferenceEquals(child, arm.Guard) =>
                Policy.EditPosition.Condition,
            BoundTableRow row when row.Patterns.Any(pattern => ReferenceEquals(child, pattern)) =>
                Policy.EditPosition.Condition,
            _ => position,
        };
    }

    internal static Policy.EditOperator OperatorOf(MutationOp op) => op switch
    {
        MutationOp.RelationalSwap => Policy.EditOperator.RelationalSwap,
        MutationOp.ArithmeticSwap => Policy.EditOperator.ArithmeticSwap,
        MutationOp.BooleanConnectiveSwap => Policy.EditOperator.BooleanConnectiveSwap,
        MutationOp.NegationRemoval => Policy.EditOperator.NegationRemoval,
        MutationOp.RoundingModeFlip => Policy.EditOperator.RoundingModeFlip,
        MutationOp.RejectionKindSwap => Policy.EditOperator.RejectionKindSwap,
        MutationOp.TableCellFlip => Policy.EditOperator.TableCellFlip,
        MutationOp.MatchArmResultStep => Policy.EditOperator.MatchArmResultStep,
        MutationOp.IntrinsicCallReplacement => Policy.EditOperator.IntrinsicCallReplacement,
        MutationOp.CollationCapabilityElision => Policy.EditOperator.CollationCapabilityElision,
        MutationOp.ArrowTargetSwap => Policy.EditOperator.ArrowTargetSwap,
        MutationOp.ArrowGuardEdit => Policy.EditOperator.ArrowGuardEdit,
        MutationOp.ArrowReorder => Policy.EditOperator.ArrowReorder,
        MutationOp.ArgumentTransposition => Policy.EditOperator.ArgumentTransposition,
        MutationOp.ParameterTransposition => Policy.EditOperator.ParameterTransposition,
        MutationOp.RoundingDigitStep => Policy.EditOperator.RoundingDigitStep,
        MutationOp.VariantValueStep => Policy.EditOperator.VariantValueStep,
        MutationOp.EventDeletion => Policy.EditOperator.EventDeletion,
        MutationOp.EventReorder => Policy.EditOperator.EventReorder,
        MutationOp.GuardDeletion => Policy.EditOperator.GuardDeletion,
        MutationOp.CheckOperandDrop => Policy.EditOperator.CheckOperandDrop,
        MutationOp.ConditionNegation => Policy.EditOperator.ConditionNegation,
        MutationOp.ArmReorder => Policy.EditOperator.ArmReorder,
        MutationOp.CheckReorder => Policy.EditOperator.CheckReorder,
        MutationOp.UpdateDeletion => Policy.EditOperator.UpdateDeletion,
        MutationOp.UpdateLiteralStep => Policy.EditOperator.UpdateLiteralStep,
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, "unmapped mutation operator"),
    };
}
