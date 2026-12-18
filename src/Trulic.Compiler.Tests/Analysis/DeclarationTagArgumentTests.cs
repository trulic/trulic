using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public sealed class DeclarationTagArgumentTests
{
    private const string Prefix = """
        module Test.Use
        import Test.Cases { Answer }
        import Test.Events as Answer
        tag Level { N: String }
        pure TextFor(n: Integer): String
          verify "text" { (1) == "tag" }
        {
          return "tag"
        }

        """;

    private static Diagnostic[] Analyze(string source) =>
        [.. SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Test.Cases\nunion Answer { Number(Value: Integer) }"),
            TrulicParser.Parse("module Test.Events\npure Number(n: Integer): Integer verify \"one\" { (1) == 1 } { return n }"),
            TrulicParser.Parse(source),
        ]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)];

    [Fact]
    public void FormattingPreservesDeclarationArguments()
    {
        const string source = """
            module Test.Use
            tag Level { N: String }
            tag Item { @Level(N: "field") X: Integer }
            error Fault { Bad(@Level(N: "variant") X: Integer) }
            pure Mid(n: @Level(N: "param") Integer): @Level(N: "result") Integer { return n }
            """;
        var formatted = Trulic.Compiler.Formatting.Formatter.Format(source).Output;
        Assert.NotNull(formatted);
        Assert.Equal(new[] { "field", "variant", "param", "result" },
            System.Text.RegularExpressions.Regex.Matches(formatted, "@Level\\(N: \"([a-z]+)\"\\)").Select(m => m.Groups[1].Value));
    }

    [Theory]
    [InlineData("@Mark shape Item { X: Integer }")]
    [InlineData("@Mark entity Item(Id) { Id: Integer }")]
    [InlineData("shape Item { @Mark X: Integer }")]
    [InlineData("entity Item(Id) { @Mark Id: Integer }")]
    [InlineData("trait Item { @Mark X: Integer }")]
    [InlineData("tag Item { @Mark X: Integer }")]
    [InlineData("union Item { Found(@Mark X: Integer) }")]
    [InlineData("error Item { MissingItem(@Mark X: Integer) }")]
    [InlineData("pure Mid(n: @Mark Integer): Integer verify \"use\" { (1) == 1 } { return n }")]
    [InlineData("pure Mid(n: Integer): @Mark Integer verify \"use\" { (1) == 1 } { return n }")]
    [InlineData("union Item { Draft, Paid\n transitions { Pay(x: @Mark Integer): Draft => Paid } }")]
    public void DeclarationArguments_ResolveInTheApplyingModule(string declaration)
    {
        string Source(string name) => Prefix + declaration.Replace("@Mark", $"@Level(N: TextFor({name}.Number(1)))", StringComparison.Ordinal);

        Assert.Empty(Analyze(Source("Events")));
        foreach (var name in new[] { "Missing", "Answer" })
        {
            var body = Assert.Single(Analyze(Prefix + $"pure Use(): Integer verify \"use\" {{ () == 1 }} {{ return {name}.Number(1) }}"));
            var source = Source(name);
            var actual = Assert.Single(Analyze(source));
            var before = source[..source.IndexOf(name + ".Number", StringComparison.Ordinal)].Split('\n');
            Assert.Equal((body.Code, body.Message, before.Length, before[^1].Length + 1),
                (actual.Code, actual.Message, actual.Location.Line, actual.Location.Column));
        }
    }
}
