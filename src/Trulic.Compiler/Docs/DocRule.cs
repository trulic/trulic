using System.ComponentModel;
using System.Text.Json.Serialization;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Docs;

/// <summary>
/// The rule a function's body states (#1384): one of a closed set. A body
/// that returns a <c>table</c> is a <see cref="Table"/>, one that returns a
/// <c>match</c> is <see cref="Cases"/>, one that returns another expression is
/// a <see cref="Formula"/>, and any other body is its <see cref="Source"/>.
/// Every text is canonical source; the docs summarize nothing.
/// </summary>
[Description("The rule a function's body states: one formula, a decision table, the cases of a match, or the source of any other body.")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Formula), "formula")]
[JsonDerivedType(typeof(Table), "table")]
[JsonDerivedType(typeof(Cases), "cases")]
[JsonDerivedType(typeof(Source), "source")]
public abstract record DocRule
{
    private DocRule() { }

    /// <summary>A body that returns one expression, other than a table or a match.</summary>
    [Description("A body that returns one expression other than a table or a match: the expression.")]
    public sealed record Formula(
        [property: Description("The returned expression as canonical source.")]
        DocValue Text) : DocRule;

    /// <summary>A body that returns a decision table.</summary>
    [Description("A body that returns a decision table: its columns and its rows, in source order.")]
    public sealed record Table(
        [property: Description("The value each column matches, in source order. Empty for a table with no input column (`table () { () => 7 }`), whose rows have no cell.")]
        IReadOnlyList<DocValue> Columns,
        [property: DocNonEmpty]
        [property: Description("Every row the source writes, in source order, a row no run can reach included.")]
        IReadOnlyList<DocRuleRow> Rows) : DocRule;

    /// <summary>A body that returns a match.</summary>
    [Description("A body that returns a match: its subject and its cases, in source order.")]
    public sealed record Cases(
        [property: Description("The value the cases match.")]
        DocValue Subject,
        [property: DocNonEmpty]
        [property: Description("Every case the source writes, in source order, a case no run can reach included.")]
        IReadOnlyList<DocRuleCase> Arms) : DocRule;

    /// <summary>Any other body, which a page shows collapsed.</summary>
    [Description("Any other body: a binding, more than one statement, or an effect. The docs do not inline or simplify it.")]
    public sealed record Source(
        [property: Description("The whole body as canonical source, braces included.")]
        DocValue Body) : DocRule;
}

/// <summary>One row of a decision table rule.</summary>
public sealed record DocRuleRow(
    [property: Description("The pattern of each column, as canonical source.")]
    IReadOnlyList<DocValue> Cells,
    [property: Description("The row's result, as canonical source.")]
    DocValue Result,
    [property: Description("The outcome the row selects.")]
    DocOutcomeId Outcome);

/// <summary>One case of a match rule: its pattern, its guard and its result.</summary>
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

/// <summary>
/// One outcome of a decision in an executable owner, as the build's branch
/// table names it: the owner, the decision's source position and kind, and
/// the outcome's ordinal there (a table's source row, a match's source case).
/// It is unique within the artifact and repeats for one source tree; a
/// change that moves the source moves it.
/// </summary>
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
    /// <summary><paramref name="outcomes"/> by owner, line, column, kind and ordinal.</summary>
    public static IReadOnlyList<DocOutcomeId> Sorted(IEnumerable<DocOutcomeId> outcomes) =>
        [.. outcomes.OrderBy(outcome => outcome.Owner, StringComparer.Ordinal).ThenBy(outcome => outcome.Line)
            .ThenBy(outcome => outcome.Column).ThenBy(outcome => outcome.Kind).ThenBy(outcome => outcome.Ordinal)];
}
