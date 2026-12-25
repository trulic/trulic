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

    /// <summary>A payload field typed by a parameter takes the instance's argument, in both spellings of the case and
    /// whether or not a declaration has the parameter's name.</summary>
    [Theory]
    [InlineData("enum T { Solo }")]
    [InlineData("union T { Red, Solo }")]
    [InlineData("shape T<Q> { Kept: Q }")]
    [InlineData("tag T")]
    [InlineData("enum Other { Solo }")]
    public void ParameterField_TakesTheTypeArgument(string declaration)
    {
        var source = $$"""
            module Test.ParameterField
            {{declaration}}
            enum Color { Red, Blue }
            union Two<T> { Both(Left: T, Right: T), Neither }
            union Deep<T> { Full(Items: List<T>, May: Option<T>), Bare }
            union Bag<T> { Of(Items: List<T>), Bare }
            union Shelf<T> { Of(Items: Option<List<T>>), Bare }
            pure Paired(n: Integer): Two<Integer> {
              return Two.Both { Left: n, Right: 2 }

              verify "scalar" { (1) == Two.Both { Left: 1, Right: 2 } }
            }
            pure Filled(n: Integer): Deep<Integer> {
              return Deep.Full { Items: [n], May: Some(n) }

              verify "containers" { (1) == Deep.Full { Items: [1], May: Some(1) } }
            }
            pure Widened(n: Integer): Bag<Decimal> {
              return n > 0 ? Bag.Of([n]) : Bag.Of { Items: [n, 1] }

              verify "positional" { (1) == Bag.Of([1.0]) }
              verify "named" { (0) == Bag.Of([0, 1]) }
              verify "different" { (0) == Bag.Of([0]) }
            }
            pure Nested(n: Integer): Shelf<Decimal> {
              return Shelf.Of { Items: Some([n]) }

              verify "nested" { (1) == Shelf.Of(Some([1.0])) }
            }
            pure Coloured(red: Boolean): Two<Color> {
              return red ? Two.Both { Left: Color.Red, Right: Color.Blue } : Both { Left: Color.Blue, Right: Color.Blue }

              verify "declared" { (true) == Two.Both { Left: Color.Red, Right: Color.Blue } }
            }
            pure Boxed(color: Color): Bag<Color> {
              return color == Color.Red ? Bag.Of([Color.Red]) : Of([Color.Blue])

              verify "listed" { (Color.Blue) == Bag.Of([Color.Blue]) }
            }
            """;

        Assert.Equal(["scalar: Pass", "containers: Pass", "positional: Pass", "named: Pass", "different: Fail", "nested: Pass", "declared: Pass", "listed: Pass"],
            ListSlotElementGridTests.RunRows([source], withActual: false));
    }

    /// <summary>A wrong value gets one report, the same in each spelling and in a shape, also when another module
    /// declares the type.</summary>
    [Theory]
    [MemberData(nameof(WrongPayloads))]
    public void ParameterField_ReportsAWrongValueOnce(string field, string argument, string value, string code, string declaration)
    {
        var types = $$"""
            union Held<T> { One(Item: {{field}}), Empty }
            shape Kept<T> { Item: {{field}} }
            """;
        string[] forms = [$"Held.One {{ Item: {value} }}", $"Held.One({value})", $"Kept {{ Item: {value} }}"];
        foreach (var form in forms)
            foreach (var imported in new[] { false, true })
            {
                var host = $$"""
                    module Test.ParameterField
                    {{(imported ? "import Test.Library" : types)}}
                    enum {{declaration}} { Solo }
                    pure Build(n: Integer, x: {{declaration}}): {{(form.StartsWith("Kept", StringComparison.Ordinal) ? "Kept" : "Held")}}<{{argument}}> {
                      return {{form}}
                    }
                    """;
                string[] sources = imported ? [host, $"module Test.Library\n{types}"] : [host];
                var errors = SemanticAnalyzer.Analyze([.. sources.Select(source => TrulicParser.Parse(source))]).Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
                    .Select(d => d.Code);

                Assert.Equal([code], errors);
            }
    }

    public static TheoryData<string, string, string, string, string> WrongPayloads()
    {
        var data = new TheoryData<string, string, string, string, string>();
        foreach (var declaration in new[] { "T", "Other" })
        {
            data.Add("T", "Integer", "\"a\"", DiagnosticCodes.ScalarSlotTypeMismatch, declaration);
            data.Add("T", "Integer", "x", DiagnosticCodes.DeclaredTypeMismatch, declaration);
            data.Add("T", "Integer", "9223372036854775808", DiagnosticCodes.IntegerCheckOutOfRange, declaration);
            data.Add("List<T>", "Integer", "[\"a\"]", DiagnosticCodes.ScalarSlotTypeMismatch, declaration);
            data.Add("List<T>", "Decimal", "[n, x]", DiagnosticCodes.DeclaredTypeMismatch, declaration);
            data.Add("List<T>", "Integer", "[9223372036854775808]", DiagnosticCodes.IntegerCheckOutOfRange, declaration);
            data.Add("Option<T>", "Integer", "Some(\"a\")", DiagnosticCodes.ScalarSlotTypeMismatch, declaration);
        }
        return data;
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
