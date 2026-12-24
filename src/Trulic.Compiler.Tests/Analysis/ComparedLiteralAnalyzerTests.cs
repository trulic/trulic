using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>What a comparison with a literal of another type reports: one error, the same in a body and in a
/// row.</summary>
public sealed class ComparedLiteralAnalyzerTests
{
    [Theory]
    [InlineData("Option<Integer>", "5", "TRULIC2116 `Option<Integer> == Integer` is not an equality this language defines. "
        + "A value of type `Option<Integer>` is not an `Integer`, and this language defines no conversion between them.")]
    [InlineData("List<Integer>", "[\"x\"]", "TRULIC2116 `List<Integer> == List<String>` is not an equality this language defines. "
        + "Its element equality `Integer == String` is not defined. Bring both element values to one type first, then compare.")]
    [InlineData("List<Integer>", "Some(5)", "TRULIC2116 `List<Integer> == Option<Integer>` is not an equality this language defines. "
        + "`List` and `Option` are different containers, and neither converts to the other. Compare two values of one type.")]
    [InlineData("Option<Integer>", "Some([5])", "TRULIC2116 `Option<Integer> == Option<List<Integer>>` is not an equality this language defines. "
        + "Its payload types `Integer` and `List<Integer>` do not have one equality. Bring both payload values to one type first, then compare.")]
    [InlineData("List<List<Integer>>", "[5]", "TRULIC2115 A value of type `Integer` cannot fill the `List<Integer>` slot required here: "
        + "`Integer` and `List<Integer>` have incompatible kinds. Pass a value of type `List<Integer>`.")]
    public void ALiteralOfAnotherType_IsReportedOnce(string type, string literal, string expected)
    {
        string[] Errors(string function) =>
            [.. SemanticAnalyzer.Analyze([TrulicParser.Parse("module Test.Compared\n" + function)]).Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
                .Select(d => $"{d.Code} {d.Message}")];

        Assert.Equal([expected], Errors($"pure Is(v: {type}): Boolean {{\n  return v == {literal}\n}}"));
        Assert.Equal([expected], Errors($"pure Same(v: {type}): {type} {{\n  return v\n\n  verify \"row\" {{ ({(type[0] == 'L' ? "[]" : "None")}) == {literal} }}\n}}"));
    }

    /// <summary>A text inside a list is read as the type it is compared with, as a text alone is.</summary>
    [Theory]
    [InlineData("Date", "\"x\"", 1)]
    [InlineData("Option<Date>", "Some(\"x\")", 1)]
    [InlineData("List<Date>", "[\"2024-01-01\", \"x\"]", 1)]
    [InlineData("List<Option<Date>>", "[Some(\"x\"), Some(\"y\")]", 2)]
    [InlineData("List<Date>", "[\"2024-01-01\"]", 0)]
    public void ATextThatNamesNoDate_IsReported_BesideAnyContainer(string type, string literal, int count)
    {
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(
                $"module Test.Compared\npure Is(v: {type}): Boolean {{\n  return v == {literal}\n}}")]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.ScalarLiteralNamesNoValue).ToList();

        Assert.Equal(count, errors.Count);
        Assert.All(errors, error => Assert.Contains("cannot be a `Date` — the `Date` it is compared with", error.Message, System.StringComparison.Ordinal));
    }
}
