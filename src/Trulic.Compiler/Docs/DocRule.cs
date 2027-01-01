using System.ComponentModel;
using System.Text.Json.Serialization;
using Trulic.Compiler.Lowering;

namespace Trulic.Compiler.Docs;

[Description("The rule a function's body states: one formula, a conditional, a decision table, the cases of a match or structural fold, or the source of any other body.")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Formula), "formula")]
[JsonDerivedType(typeof(Conditional), "conditional")]
[JsonDerivedType(typeof(Table), "table")]
[JsonDerivedType(typeof(Cases), "cases")]
[JsonDerivedType(typeof(Source), "source")]
public abstract record DocRule
{
    private DocRule() { }

    [DocOptional, Description("The named calculations before this result, in source order. A source rule includes them in its body instead.")]
    public IReadOnlyList<DocRuleStep> Steps { get; init; } = [];

    [Description("A body that returns one expression other than a conditional or a `match`: the expression.")]
    public sealed record Formula(
        [property: Description("The returned expression as canonical source.")]
        DocValue Text) : DocRule;

    [Description("A body that returns `condition ? whenTrue : whenFalse`, or an `if` that returns one of two values: its condition, its two results, and both outcomes.")]
    public sealed record Conditional(
        [property: Description("The condition, as canonical source.")]
        DocValue Condition,
        [property: Description("The result when the condition holds, as canonical source.")]
        DocValue Then,
        [property: Description("The result otherwise, as canonical source.")]
        DocValue Else,
        [property: Description("The outcome taken when the condition holds.")]
        DocOutcomeId ThenOutcome,
        [property: Description("The outcome taken otherwise.")]
        DocOutcomeId ElseOutcome) : DocRule
    {
        [DocOptional]
        [Description("A disclosed comparison with a numeric or Boolean literal, with the parameter on the left. The condition retains the exact expression.")]
        public DocParameterTest? Test { get; init; }

        internal bool HasLiteralBranches { get; init; }
    }

    [Description("A body that returns a decision table, a `match` over two or more inputs: its columns and its rows, in source order.")]
    public sealed record Table(
        [property: Description("The input each column matches, a name or a field path, in source order.")]
        IReadOnlyList<DocValue> Columns,
        [property: DocNonEmpty]
        [property: Description("Every row the source writes, in source order, a row no run can reach included.")]
        IReadOnlyList<DocRuleRow> Rows) : DocRule;

    [Description("A body that returns a `match` or `fold` over one input, or is a statement `match`: its subject and its cases, in source order. A `match` over two or more inputs is a rule of the kind `table`.")]
    public sealed record Cases(
        [property: Description("The value the cases match.")]
        DocValue Subject,
        [property: DocNonEmpty]
        [property: Description("Every case the source writes, in source order, a case no run can reach included.")]
        IReadOnlyList<DocRuleCase> Arms) : DocRule
    {
        [DocOptional, Description("True for a structural fold. Child fields bind the results for those children. Absent for an ordinary match.")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsFold { get; init; }
    }

    [Description("The whole body when the guide cannot separate its calculations from one result.")]
    public sealed record Source(
        [property: Description("The whole body as canonical source, braces included.")]
        DocValue Body) : DocRule;
}

public sealed record DocRuleStep(
    string Name,
    [property: DocOptional, Description("The type annotation, if the author wrote one.")]
    string? Type,
    [property: Description("The expression that computes the value, as canonical source.")]
    DocValue Value);

public sealed record DocParameterTest(string Parameter, DocComparison Operator,
    [property: Description("Canonical literal without digit separators. Numeric precision and trailing zeros are preserved.")] string Literal);

public sealed record DocRuleRow(
    [property: Description("The pattern of each column, as canonical source.")]
    IReadOnlyList<DocValue> Cells,
    [property: Description("The row's result, as canonical source: a value, or a `reject` of a declared rejection.")]
    DocValue Result,
    [property: Description("The outcome the row selects.")]
    DocOutcomeId Outcome);

public sealed record DocRuleCase(
    [property: Description("The case's pattern, as canonical source.")]
    DocValue Pattern,
    [property: DocOptional]
    [property: Description("The `when` guard, as canonical source.")]
    DocValue? Guard,
    [property: Description("The case's result: an expression, a statement, or a whole block, as canonical source.")]
    DocValue Result,
    [property: Description("The outcome the case selects.")]
    DocOutcomeId Outcome);

[Description("One outcome of a decision: its executable owner, the source position and kind of the decision, and the outcome's ordinal there.")]
public sealed record DocOutcomeId(
    [property: Description("The executable owner whose body holds the decision, as `outcomeOwners` names it.")]
    string Owner,
    [property: DocRange(1)]
    int Line,
    [property: DocRange(1)]
    int Column,
    BranchSiteKind Kind,
    [property: Description("The outcome at the decision: a table's source row or a match's source case, from 0; a pair's side for an `if`, a guard or a check.")]
    int Ordinal)
{
    public static IReadOnlyList<DocOutcomeId> Sorted(IEnumerable<DocOutcomeId> outcomes) =>
        [.. outcomes.OrderBy(outcome => outcome.Owner, StringComparer.Ordinal).ThenBy(outcome => outcome.Line)
            .ThenBy(outcome => outcome.Column).ThenBy(outcome => outcome.Kind).ThenBy(outcome => outcome.Ordinal)];
}
