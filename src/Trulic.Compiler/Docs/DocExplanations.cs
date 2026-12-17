using System.ComponentModel;

namespace Trulic.Compiler.Docs;

public sealed record DocExplanations(
    [property: DocConst("en")] string Language,
    [property: Description("Branch conditions keyed by the fully qualified function name. Each pair follows the conditional in source order.")]
    IReadOnlyDictionary<string, DocBranchLabels> Items)
{
    internal static DocExplanations? English(IReadOnlyList<DocModule> modules)
    {
        var items = new SortedDictionary<string, DocBranchLabels>(StringComparer.Ordinal);
        foreach (var module in modules)
            foreach (var function in module.Functions)
                if (function.Rule is DocRule.Conditional { Test: { } test } rule)
                    items.Add(rule.ThenOutcome.Owner, Labels(test));
        return items.Count == 0 ? null : new("en", items);
    }

    private static DocBranchLabels Labels(DocParameterTest test)
    {
        var (yes, no) = test.Operator switch
        {
            DocComparison.Greater => ("greater than", "at most"),
            DocComparison.GreaterOrEqual => ("at least", "less than"),
            DocComparison.Less => ("less than", "at least"),
            DocComparison.LessOrEqual => ("at most", "greater than"),
            DocComparison.Equal => ("equal to", "different from"),
            DocComparison.NotEqual => ("different from", "equal to"),
            _ => throw new ArgumentOutOfRangeException(nameof(test)),
        };
        return test.Literal is "true" or "false"
            ? new($"{test.Parameter} is {test.Literal}", $"{test.Parameter} is {(test.Literal == "true" ? "false" : "true")}")
            : new($"{test.Parameter} is {yes} {test.Literal}", $"{test.Parameter} is {no} {test.Literal}");
    }
}

public sealed record DocBranchLabels(string WhenTrue, string WhenFalse);
