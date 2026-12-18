using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class GenericBraceVariantFixedFieldTests
{
    private const string Instance = "TW<List<Integer>>";

    private const string Aliases = """
        type Id: Integer
        type UserId: Id
        type ChildId: UserId
        """;

    private const string Union = """
        union TW<T> {
          Hold(V: T, Tag: Choice)
          Empty
        }
        """;

    public static IEnumerable<object[]> Readers()
    {
        (string Name, string ReturnType, string Body, string Wrap)[] readers =
        [
            ("return", Instance, "return x", "{0}"),
            ("argument", Instance, "return Pass(x)", "{0}"),
            ("some", $"Option<{Instance}>", "return Some(x)", "Some({0})"),
            ("list-element", $"List<{Instance}>", "return [x]", "[{0}]"),
            ("annotated-let", Instance, $"let y: {Instance} = x; return y", "{0}"),
        ];
        foreach (var relation in new[] { "wider", "narrower" })
        foreach (var reader in readers)
        foreach (var order in new[] { "forward", "reverse" })
            yield return [$"reader-let|fixed-field-variant|{relation}|{reader.Name}-union-{order}", relation,
                order == "reverse", reader.ReturnType, reader.Body, reader.Wrap];
    }

    [Theory]
    [MemberData(nameof(Readers))]
    public void FixedField_KeepsEachCaseWhenALaterReadPinsTheInstance(
        string cell, string relation, bool reverse, string returnType, string body, string wrap)
    {
        var other = relation == "wider" ? "Id" : "ChildId";
        var tag = reverse ? "c ? i : u" : "c ? u : i";
        var user = string.Format(System.Globalization.CultureInfo.InvariantCulture, wrap, "Expect(Choice.UserId(7))");
        var id = string.Format(System.Globalization.CultureInfo.InvariantCulture, wrap, $"Expect(Choice.{other}(7))");
        var (yes, no) = reverse ? (id, user) : (user, id);
        var source = $$"""
            module Test.FixedField
            {{Aliases}}
            union Choice(UserId, {{other}})
            {{Union}}
            private pure Pass(x: {{Instance}}): {{Instance}} { return x }
            private pure Expect(choice: Choice): {{Instance}} { return TW.Hold { V: [], Tag: choice } }
            pure Build(c: Boolean, u: UserId, i: {{other}}): {{returnType}}
            {
              let x = TW.Hold { V: [], Tag: {{tag}} }
              {{body}}

              verify "trueCase" { (true, 7, 7) == {{yes}} }
              verify "falseCase" { (false, 7, 7) == {{no}} }
              verify "swapped" { (true, 7, 7) == {{no}} }
            }
            """;

        var rows = ListSlotElementGridTests.RunRows([source], withActual: false);
        Assert.True(rows.SequenceEqual(["trueCase: Pass", "falseCase: Pass", "swapped: Fail"]),
            $"{cell}: {string.Join(", ", rows)}");
    }

    [Theory]
    [InlineData("let x = TW.Hold { V: [1], Tag: @tag }", "return x")]
    [InlineData("let x: TW<List<Integer>> = TW.Hold { V: [1], Tag: @tag }", "return x")]
    [InlineData("let x = Tagged { V: [1], Tag: @tag }", "return TW.Hold { V: x.V, Tag: x.Tag }")]
    public void FixedField_UsesTheSameCaseInEachConstructionForm(string construction, string body)
    {
        var source = $$"""
            module Test.FixedField
            {{Aliases}}
            union Choice(UserId, Id)
            {{Union}}
            shape Tagged<T> { V: T, Tag: Choice }
            private pure Expect(choice: Choice): {{Instance}} { return TW.Hold { V: [1], Tag: choice } }
            pure Build(c: Boolean, u: UserId, i: Id): {{Instance}}
            {
              {{construction.Replace("@tag", "c ? u : i", StringComparison.Ordinal)}}
              {{body}}

              verify "trueCase" { (true, 7, 7) == Expect(Choice.UserId(7)) }
              verify "falseCase" { (false, 7, 7) == Expect(Choice.Id(7)) }
            }
            """;

        Assert.Equal(["trueCase: Pass", "falseCase: Pass"], ListSlotElementGridTests.RunRows([source], withActual: false));
    }

    [Fact]
    public void PositionalVariant_UsesTheDeclaredTypeOfItsSingleFixedField()
    {
        var source = $$"""
            module Test.FixedField
            {{Aliases}}
            union Choice(UserId, Id)
            union TW<T> {
              Hold(Tag: Choice)
              Item(V: T)
            }
            pure Build(c: Boolean, u: UserId, i: Id): {{Instance}}
            {
              let x = TW.Hold(c ? u : i)
              return x

              verify "trueCase" { (true, 7, 7) == TW.Hold(Choice.UserId(7)) }
              verify "falseCase" { (false, 7, 7) == TW.Hold(Choice.Id(7)) }
            }
            """;

        Assert.Equal(["trueCase: Pass", "falseCase: Pass"], ListSlotElementGridTests.RunRows([source], withActual: false));
    }

    [Fact]
    public void FixedField_KeepsEachCaseWhenAnotherFieldPinsTheInstance()
    {
        var source = $$"""
            module Test.FixedField
            {{Aliases}}
            union Choice(UserId, Id)
            {{Union}}
            pure Build(c: Boolean, u: UserId, i: Id): Choice
            {
              let x = TW.Hold { V: [1], Tag: c ? u : i }
              return match x { Hold { V: _, Tag: choice } => choice, Empty => Choice.Id(0) }

              verify "trueCase" { (true, 7, 7) == Choice.UserId(7) }
              verify "falseCase" { (false, 7, 7) == Choice.Id(7) }
            }
            """;

        Assert.Equal(["trueCase: Pass", "falseCase: Pass"], ListSlotElementGridTests.RunRows([source], withActual: false));
    }

    [Theory]
    [InlineData("[]", "c ? u : i", DiagnosticCodes.TypeNotInferred, "`T` of `TW`", "TW.Hold")]
    [InlineData("[1]", "true", DiagnosticCodes.DeclaredTypeMismatch, "field 'Tag'", "true")]
    [InlineData("[]", "true", DiagnosticCodes.DeclaredTypeMismatch, "field 'Tag'", "true")]
    public void MissingEvidenceAndIncompatibleFields_KeepTheirDiagnostics(
        string payload, string tag, string code, string message, string site)
    {
        var construction = $"  let x = TW.Hold {{ V: {payload}, Tag: {tag} }}";
        var source = $$"""
            module Test.FixedField
            {{Aliases}}
            union Choice(UserId, Id)
            {{Union}}
            pure Build(c: Boolean, u: UserId, i: Id): Integer
            {
            {{construction}}
              return 1

            verify "row" { (true, 7, 7) == 1 }
            }
            """;

        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(code, diagnostic.Code);
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
        var line = Array.IndexOf(source.Split('\n').Select(text => text.TrimEnd('\r')).ToArray(), construction) + 1;
        Assert.Equal((line, construction.IndexOf(site, StringComparison.Ordinal) + 1),
            (diagnostic.Location.Line, diagnostic.Location.Column));
    }
}
