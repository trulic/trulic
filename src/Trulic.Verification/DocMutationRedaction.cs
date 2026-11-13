using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Verification.Mutation;
using Policy = Trulic.Verification.MutationDisclosurePolicy;

namespace Trulic.Verification;

/// <summary>
/// The text of a mutation variant as the docs show it (ADR-0017, #1392). The
/// run writes an edit, Z3's witness, the row it names and the cause as
/// source text, and that text can hold a value at a field or a parameter
/// that carries <c>@Secret</c> or another <c>blocks</c> tag. A text that
/// renders a tagged field (<see cref="DocTaggedFields.Renders"/>) reads as
/// the placeholder whole, and so does each text that states the inputs or
/// the result of a function whose parameter or return carries such a tag.
/// An edit prints source, and <c>MutationDisclosurePolicy.trulic</c> decides
/// from its operator and its position whether it can state such a result.
/// The mutation baseline keeps the identity the run measured; only the
/// docs projection changes.
/// </summary>
internal sealed class DocMutationRedaction
{
    private readonly IReadOnlyList<ModuleDecl> _modules;
    private readonly HashSet<string> _redacting;
    private readonly DocTaggedFields _fields;
    private readonly HashSet<string> _secretSubjects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FunctionDecl> _functions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), bool>> _edits =
        new(StringComparer.Ordinal);

    public DocMutationRedaction(IReadOnlyList<ModuleDecl> modules)
    {
        _modules = modules;
        _redacting = DocRedaction.CollectRedactingTagNames(modules);
        _fields = DocTaggedFields.Of(modules, _redacting);
        foreach (var module in modules)
            foreach (var function in module.Declarations.OfType<FunctionDecl>())
            {
                var subject = module.Name + "." + function.Name;
                _functions.TryAdd(subject, function);
                if (DocRowDisclosure.RedactsResult(function, _redacting)
                    || function.Params.Any(parameter => DocRedaction.ShouldRedact(parameter.Tags, _redacting)))
                    _secretSubjects.Add(subject);
            }
    }

    /// <summary><paramref name="variant"/> with each text that may show a tagged value read as the placeholder.</summary>
    public DocMutationVariant Shown(DocMutationVariant variant)
    {
        // A witness, a row and a cause state the subject's inputs and result.
        var statesSecrets = _secretSubjects.Contains(variant.Subject);
        string? Text(string? text, bool statesInputs) =>
            text is not null && (statesInputs && statesSecrets || _fields.Renders(text)) ? DocRedaction.Placeholder : text;
        return variant with
        {
            Edit = ShowsEdit(variant) ? Text(variant.Edit, statesInputs: false)! : DocRedaction.Placeholder,
            Cause = Text(variant.Cause, statesInputs: true),
            Witness = Text(variant.Witness, statesInputs: true),
            Row = Text(variant.Row, statesInputs: true),
            ComparedInput = variant.ComparedInput?.Select(value =>
                value with { Display = Text(value.Display, statesInputs: true)! }).ToArray(),
            VariantRejectionDisplay = Text(variant.VariantRejectionDisplay, statesInputs: true),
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

    /// <summary>
    /// Whether a page shows <paramref name="variant"/>'s edit. The answer is
    /// read off the variant its identity names in the current source
    /// (<see cref="MutationRatchet.Identities"/>, as the editor places a
    /// stored survivor), so a variant this run measured and one the
    /// baseline kept for unchanged source classify alike. An identity the
    /// source no longer holds reads as an expression in a value position.
    /// </summary>
    private bool ShowsEdit(DocMutationVariant variant)
    {
        var module = _modules
            .Where(candidate => variant.Subject.StartsWith(candidate.Name + ".", StringComparison.Ordinal))
            .OrderByDescending(candidate => candidate.Name.Length)
            .FirstOrDefault();
        if (module is not null && EditsOf(module).TryGetValue((variant.Subject, variant.Op, variant.Edit, variant.Occurrence), out var shows))
            return shows;
        _functions.TryGetValue(variant.Subject, out var function);
        return Policy.MutationDisclosurePolicyFunctions.ShowsEdit(
            Policy.EditText.Expression, Policy.EditPosition.Value, DocRowDisclosure.RedactsResult(function, _redacting));
    }

    private IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), bool> EditsOf(ModuleDecl module)
    {
        if (_edits.TryGetValue(module.Name, out var known))
            return known;
        var variants = MutationRatchet.InRunOrder(MutationVariantGenerator.Generate(module, _modules));
        var identities = MutationRatchet.Identities(variants);
        var edits = new Dictionary<(string, string, string, int), bool>();
        foreach (var variant in variants)
        {
            var (op, edit, occurrence) = identities[variant];
            _functions.TryGetValue(variant.TargetFqn, out var function);
            var (position, node) = function is null ? (Policy.EditPosition.Value, null) : Locate(function, variant.Location, variant.End);
            // A rounding step edits a `by` increment's literal or a precision.
            var byIncrement = node is not RoundedExpr rounded || rounded.Increment is not null;
            var text = Policy.MutationDisclosurePolicyFunctions.TextOf(OperatorOf(variant.Op), byIncrement);
            edits[(variant.TargetFqn, op, edit, occurrence)] = Policy.MutationDisclosurePolicyFunctions.ShowsEdit(
                text, position, DocRowDisclosure.RedactsResult(function, _redacting));
        }
        _edits[module.Name] = edits;
        return edits;
    }

    /// <summary>The deepest node of <paramref name="function"/> written at
    /// exactly the edit's span, and where it stands; a value position when
    /// none is.</summary>
    private static (Policy.EditPosition Position, AstNode? Node) Locate(FunctionDecl function, SourceLocation at, SourceLocation? end)
    {
        foreach (var check in function.Checks)
        {
            if (Find(check.Condition, Policy.EditPosition.Condition) is { } condition) return condition;
            if (Find(check.RejectsExpr, Policy.EditPosition.Rejection) is { } rejection) return rejection;
        }
        if (function.Body is { } body && Find(body, Policy.EditPosition.Value) is { } found) return found;
        return (Policy.EditPosition.Value, null);

        (Policy.EditPosition, AstNode)? Find(AstNode node, Policy.EditPosition position)
        {
            foreach (var child in AstWalk.Children(node))
                if (Find(child, PositionOf(node, child, position)) is { } deeper)
                    return deeper;
            return node.Location == at && node.End == end ? (position, node) : null;
        }
    }

    /// <summary>Where <paramref name="child"/> stands under <paramref name="parent"/>:
    /// a condition, a pattern and a table key state no result, and a rejection
    /// no returned value.</summary>
    private static Policy.EditPosition PositionOf(AstNode parent, AstNode child, Policy.EditPosition position)
    {
        if (position != Policy.EditPosition.Value) return position;
        return parent switch
        {
            RejectStatement => Policy.EditPosition.Rejection,
            IfStatement statement when ReferenceEquals(child, statement.Condition) => Policy.EditPosition.Condition,
            IfExpr expression when ReferenceEquals(child, expression.Condition) => Policy.EditPosition.Condition,
            MatchExpr match when match.Arms.Any(arm => ReferenceEquals(child, arm.Pattern) || ReferenceEquals(child, arm.Guard)) =>
                Policy.EditPosition.Condition,
            TableExpr table when table.Rows.Any(row => row.Patterns.Any(pattern => ReferenceEquals(child, pattern))) =>
                Policy.EditPosition.Condition,
            _ => position,
        };
    }

    /// <summary>The policy's name for <paramref name="op"/>.</summary>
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
        MutationOp.GuardDeletion => Policy.EditOperator.GuardDeletion,
        MutationOp.CheckOperandDrop => Policy.EditOperator.CheckOperandDrop,
        MutationOp.ConditionNegation => Policy.EditOperator.ConditionNegation,
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, "unmapped mutation operator"),
    };
}
