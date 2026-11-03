using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class ResultFlowE2ETests
{
    public static IEnumerable<object[]> BuildersAndContainers()
    {
        (string Value, string Yes, string No)[] builders =
        [
            ("[if (c) { 11 } else { 23 }, 17]", "[11, 17]", "[23, 17]"),
            ("List.Repeat(if (c) { 11 } else { 23 }, 2)", "[11, 11]", "[23, 23]"),
            ("[17].add(if (c) { 11 } else { 23 })", "[17, 11]", "[17, 23]"),
            ("[if (c) { 11 } else { 23 }].add(17)", "[11, 17]", "[23, 17]"),
            ("[1, 0].map(x => if (c) { if (x > 0) { 11 } else { 17 } } else { if (x > 0) { 23 } else { 17 } })", "[11, 17]", "[23, 17]"),
            ("xs.map(x => if (c) { if (x > 0) { 11 } else { 17 } } else { if (x > 0) { 23 } else { 17 } })", "[11, 17]", "[23, 17]"),
        ];
        foreach (var builder in builders)
            foreach (var nested in new[] { false, true })
                yield return [builder.Value, builder.Yes, builder.No, nested];
    }

    [Theory]
    [MemberData(nameof(BuildersAndContainers))]
    public void NestedContainers_PreserveTheSelectedValuesThroughListBuilders(
        string value, string yes, string no, bool nested)
    {
        var actual = Wrap(value);
        var expectedYes = Wrap(yes);
        var expectedNo = Wrap(no);
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Test.ResultFlow

            pure Check(c: Boolean, xs: List<Integer>): Boolean
              verify "yes" { (true, [1, 0]) == true }
              verify "no" { (false, [1, 0]) == true }
            {
              let actual = {{actual}};
              let wanted = if (c) { {{expectedYes}} } else { {{expectedNo}} };
              return actual == wanted;
            }
            """], withActual: true);
        Assert.Equal(["yes: Pass", "no: Pass"], rows);

        string Wrap(string expression) => nested ? $"[Some({expression})]" : $"Some({expression})";
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NestedBranchDisagreement_NamesTheCompleteTypesBelowTheBranch(bool nested)
    {
        const string Branch = "if (c) { [if (d) { a } else { a }] } else { [b] }";
        var value = nested ? $"[Some({Branch})]" : $"Some({Branch})";
        var source = $$"""
            module Test.ResultFlow
            shape A { N: Integer }
            shape B { N: Integer }

            pure Check(c: Boolean, d: Boolean, a: A, b: B): Integer
              verify "row" { (true, true, A { N: 1 }, B { N: 2 }) == 0 }
            {
              let value = {{value}};
              return 0;
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var error = Assert.Single(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.Equal(
            "The branches of this `if` give `List<A>` and `List<B>`, which have no common type: "
            + "`A` and `B` are different declarations, and a declared type converts to no other. "
            + "Nothing here states the type the value fills. "
            + "Make every branch give one type, or state the type, as `let v: T = …` does.",
            error.Message);
        var preceding = source[..source.IndexOf("[b]", StringComparison.Ordinal)].Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        Assert.Equal(preceding.Length, error.Location.Line);
        Assert.Equal(preceding[^1].Length + 1, error.Location.Column);
    }
}
