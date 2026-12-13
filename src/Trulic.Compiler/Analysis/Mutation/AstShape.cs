using System.Collections;
using System.Reflection;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis.Mutation;

/// <summary>Compares two Ast nodes by structure: the same kinds, names, operators and values, with no regard to where
/// they are written. A mutation variant's new parse is checked with it against the node the operator means to write
/// (<see cref="MutationTextEdit"/>).</summary>
internal static class AstShape
{
    /// <summary>Null when <paramref name="expected"/> and <paramref name="actual"/> have one structure, else where they
    /// first differ. Places (<see cref="SourceLocation"/>, <see cref="NameSpan"/>) compare as no difference, also
    /// where one side has none. A list compares by its items, as two parses can build one list as two collection
    /// types. Whether a block reads as <c>else if</c> is how it is written, so it is not compared: a guard deletion
    /// writes the emptied block of an <c>else if</c> as <c>else { }</c>.</summary>
    public static string? Difference(object? expected, object? actual, string path = "node")
    {
        if (expected is SourceLocation or NameSpan || actual is SourceLocation or NameSpan)
            return null;
        if (expected is null || actual is null)
            return expected is null && actual is null ? null : $"{path}: {Describe(actual)}, expected {Describe(expected)}";
        if (expected is IEnumerable expectedItems and not string && actual is IEnumerable actualItems and not string)
        {
            var left = expectedItems.Cast<object?>().ToList();
            var right = actualItems.Cast<object?>().ToList();
            if (left.Count != right.Count)
                return $"{path}: {right.Count} items, expected {left.Count}";
            for (var i = 0; i < left.Count; i++)
                if (Difference(left[i], right[i], $"{path}[{i}]") is { } difference)
                    return difference;
            return null;
        }
        var type = expected.GetType();
        if (type != actual.GetType())
            return $"{path}: {Describe(actual)}, expected {Describe(expected)}";
        if (expected is string || type.IsPrimitive || type.IsEnum)
            return Equals(expected, actual) ? null : $"{path}: {actual}, expected {expected}";
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.Name == "EqualityContract"
                || expected is Block && property.Name == nameof(Block.IsElseIf))
                continue;
            if (Difference(property.GetValue(expected), property.GetValue(actual), $"{path}.{property.Name}") is { } difference)
                return difference;
        }
        return null;
    }

    private static string Describe(object? value) => value switch
    {
        null => "none",
        AstNode node => $"{node.GetType().Name} `{Format(node)}`",
        _ => value.GetType().Name,
    };

    private static string Format(AstNode node)
    {
        try
        {
            return TrulicExpressionFormatter.Format(node);
        }
#pragma warning disable CA1031 // A node the expression formatter does not spell is described by its kind alone.
        catch (Exception)
#pragma warning restore CA1031
        {
            return "…";
        }
    }
}
