using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A row's expected value is written at the function's result type, so each
/// stored container it holds under a branch or a builder lands there as a
/// returned one does (#1465), and a stored <c>Result</c> payload is judged at a
/// slot as the other containers' elements are. The branch and builder axes
/// are crossed with a declared family in <see cref="DeclaredSlotEqualityJoinGridTests"/>.
/// </summary>
public sealed class ContainerRowExpectationTests
{
    private const string Helpers =
        "private pure Flag(): Boolean { return true; }\n"
        + "private pure Other(): List<String> { return [\"a\"]; }\n"
        + "private pure Valid(): List<Integer> { return [1]; }\n"
        + "private pure Others(): List<List<String>> { return [[\"a\"]]; }\n"
        + "private pure Valids(): List<List<Integer>> { return [[1]]; }\n";

    [Theory]
    [InlineData("if (Flag()) { Other() } else { Valid() }", "List<Integer>", "[1]")]
    [InlineData("if (Flag()) { Valid() } else { Other() }", "List<Integer>", "[1]")]
    [InlineData("match Flag() { true => Valid(), false => Other() }", "List<Integer>", "[1]")]
    [InlineData("[Other(), Valid()]", "List<List<Integer>>", "[[1]]")]
    [InlineData("Map { \"a\": Other(), \"b\": Valid() }", "Map<String, List<Integer>>", "Map { \"a\": [1] }")]
    [InlineData("Some(if (Flag()) { Valid() } else { Other() })", "Option<List<Integer>>", "Some([1])")]
    [InlineData("List.Repeat(if (Flag()) { Other() } else { Valid() }, 1)", "List<List<Integer>>", "[[1]]")]
    [InlineData("[1].map(i => if (i == 1) { Other() } else { Valid() })", "List<List<Integer>>", "[[1]]")]
    [InlineData("if (Flag()) { Others() } else { Valids() }", "List<List<Integer>>", "[[1]]")]
    public void AStoredResultOnTheExpectedSide_IsRefusedAsAReturnOfItIs(string form, string type, string actual)
    {
        var row = $"module Probe.Row\n{Helpers}pure F(): {type}\n  verify \"v\" {{ () == {form} }}\n{{ return {actual}; }}\n";
        var returned = $"module Probe.Row\n{Helpers}private pure F(): {type} {{ return {form}; }}\n";

        var rowError = Assert.Single(Errors(row));
        var returnError = Assert.Single(Errors(returned));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, returnError.Code);
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, rowError.Code);
        Assert.Equal(returnError.Message, rowError.Message);
        var stored = form.Contains("Others()", StringComparison.Ordinal) ? "Others()" : "Other()";
        var at = row.IndexOf("verify", StringComparison.Ordinal);
        at = row.IndexOf(stored, at, StringComparison.Ordinal);
        Assert.Equal(row[..at].Count(c => c == '\n') + 1, rowError.Location.Line);
        Assert.Equal(at - row.LastIndexOf('\n', at), rowError.Location.Column);
    }

    /// <summary>A value the comparison or another rule already refuses keeps
    /// that one refusal: a stored value alone, results of one type, a
    /// receiver its own items type, and an added item.</summary>
    [Theory]
    [InlineData("Other()", "List<Integer>", "[1]", "TRULIC2116")]
    [InlineData("if (Flag()) { Other() } else { Other() }", "List<Integer>", "[1]", "TRULIC2116")]
    [InlineData("[Other(), Other()]", "List<List<Integer>>", "[[1]]", "TRULIC2116")]
    [InlineData("[Valid(), Other()].add(Valid())", "List<List<Integer>>", "[[1]]", "TRULIC2121")]
    [InlineData("[Valid()].add(Other())", "List<List<Integer>>", "[[1]]", "TRULIC2132")]
    public void AValueAnotherRuleRefuses_KeepsThatOneRefusal(string form, string type, string actual, string code)
    {
        var row = $"module Probe.Row\n{Helpers}pure F(): {type}\n  verify \"v\" {{ () == {form} }}\n{{ return {actual}; }}\n";
        Assert.Equal(code, Assert.Single(Errors(row)).Code);
    }

    [Fact]
    public void AnAliasElementBesideItsBase_OnTheExpectedSide_StillRuns()
    {
        var source = "module Probe.Row\ntype UserId: Integer\n"
            + "private pure A(): List<UserId> { return [1]; }\n"
            + "private pure Valid(): List<Integer> { return [1]; }\n"
            + "pure Same(f: Boolean): List<Integer>\n"
            + "  verify \"mixed\" { (true) == if (1 == 1) { Valid() } else { A() } }\n{ return [1]; }\n";
        Assert.Equal(["mixed: Pass"], ListSlotElementGridTests.RunRows([source], withActual: true));
    }

    [Fact]
    public void AStoredResultPayloadAtASlotOfAnotherPayload_IsRefusedAtTheValue()
    {
        var source = "module Probe.Payload\n"
            + "private pure Base(): List<Result<Integer, String>> { return []; }\n"
            + "private pure Same(): List<Result<String, String>> { return Base(); }\n";
        var error = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, error.Code);
        Assert.Equal("A value of type `List<Result<Integer, String>>` cannot fill the `List<Result<String, String>>` slot "
            + "required here: a list converts its elements one by one, and an `Integer` element does not convert to a `String` one. "
            + "Declare the value as a `List<Result<String, String>>` (a `let` takes an annotation), "
            + "or declare the slot as a `List<Result<Integer, String>>`.", error.Message);
        Assert.Equal(3, error.Location.Line);
        Assert.Equal(source.Split('\n')[2].IndexOf("Base()", StringComparison.Ordinal) + 1, error.Location.Column);
    }

    [Fact]
    public void AStoredResultPayloadAsARowExpectation_IsTheEqualityRefusal()
    {
        var source = "module Probe.Payload\n"
            + "private pure Base(): List<Result<Integer, String>> { return []; }\n"
            + "pure Same(): List<Result<String, String>>\n  verify \"base\" { () == Base() }\n{ return []; }\n";
        var error = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.MismatchedScalarEquality, error.Code);
        Assert.Equal("`List<Result<String, String>> == List<Result<Integer, String>>` is not an equality this language "
            + "defines. Its element equality `String == Integer` is not defined. Bring both element values to one type "
            + "first, then compare.", error.Message);
        Assert.Equal(4, error.Location.Line);
        Assert.Equal(source.Split('\n')[3].IndexOf("()", StringComparison.Ordinal) + 1, error.Location.Column);
    }

    /// <summary>A payload of a narrower number is refused as a list element
    /// of one is: a stored container converts its parts one by one, and
    /// nothing narrows.</summary>
    [Fact]
    public void AStoredResultPayloadOfANarrowerNumber_IsRefusedAsAListElementIs()
    {
        string Source(string inner) => "module Probe.Payload\n"
            + $"private pure Base(): List<{inner}> {{ return []; }}\n"
            + $"private pure Same(): List<{inner.Replace("Decimal", "Integer", StringComparison.Ordinal)}> {{ return Base(); }}\n";
        var result = Assert.Single(Errors(Source("Result<Decimal, String>")));
        var list = Assert.Single(Errors(Source("List<Decimal>")));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, result.Code);
        Assert.Equal(list.Code, result.Code);
        Assert.Equal(list.Message.Replace("List<List<", "List<Result<", StringComparison.Ordinal)
                .Replace("Integer>>", "Integer, String>>", StringComparison.Ordinal)
                .Replace("Decimal>>", "Decimal, String>>", StringComparison.Ordinal),
            result.Message);
    }

    /// <summary>A payload of a wider number takes it as a list element
    /// does: the stored container widens part by part.</summary>
    [Fact]
    public void AStoredResultPayloadOfAWiderNumber_LandsAsAListElementDoes()
    {
        string Source(string inner) => "module Probe.Payload\n"
            + $"private pure Base(): List<{inner}> {{ return []; }}\n"
            + $"private pure Same(): List<{inner.Replace("Integer", "Decimal", StringComparison.Ordinal)}> {{ return Base(); }}\n";
        Assert.Empty(Errors(Source("Result<Integer, String>")));
        Assert.Empty(Errors(Source("List<Integer>")));
    }

    private static Diagnostic[] Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
}
