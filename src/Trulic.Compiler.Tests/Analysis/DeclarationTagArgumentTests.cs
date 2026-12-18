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

            tag Level {
                N: String
            }

            tag Item {
                @Level(N: "field")
                X: Integer
            }

            error Fault {
                Bad(@Level(N: "variant") X: Integer)
            }

            pure Mid(n: @Level(N: "param") Integer): @Level(N: "result") Integer
            {
                return n
            }

            """;
        Assert.Equal(source, Trulic.Compiler.Formatting.Formatter.Format(source).Output);
    }

    [Fact]
    public void AttributeConstant_ChecksBothArmsWithoutExecutingACall()
    {
        const string field = """
            shape Item {
              @Level(N: true ? "public" : TextFor(1))
              X: Integer
            }
            """;
        Assert.Equal("TRULIC2207", Assert.Single(Analyze(Prefix + field)).Code);
    }

    [Theory]
    [InlineData("TextFor()", "TRULIC2128")]
    [InlineData("TextFor(1 + true)", "TRULIC2117")]
    [InlineData("TextFor(1.mod(0))", "TRULIC2053")]
    public void ReturnTag_ChecksTheResolvedExpression(string expression, string code)
    {
        var source = Prefix + $$"""
            pure Mid(n: Integer): @Level(N: {{expression}}) Integer
              verify "one" { (1) == 1 }
            {
              return n
            }
            """;
        Assert.Equal(code, Assert.Single(Analyze(source)).Code);
    }

    [Theory]
    [InlineData("@Mark shape Item { X: Integer }", false)]
    [InlineData("@Mark entity Item(Id) { Id: Integer }", false)]
    [InlineData("shape Item { @Mark X: Integer }", true)]
    [InlineData("entity Item(Id) { @Mark Id: Integer }", true)]
    [InlineData("trait Item { @Mark X: Integer }", false)]
    [InlineData("tag Item { @Mark X: Integer }", false)]
    [InlineData("union Item { Found(@Mark X: Integer) }", false)]
    [InlineData("error Item { MissingItem(@Mark X: Integer) }", false)]
    [InlineData("pure Mid(n: @Mark Integer): Integer verify \"use\" { (1) == 1 } { return n }", true)]
    [InlineData("pure Mid(n: Integer): @Mark Integer verify \"use\" { (1) == 1 } { return n }", false)]
    [InlineData("union Item { Draft, Paid\n transitions { Pay(x: @Mark Integer): Draft => Paid } }", true)]
    public void DeclarationArguments_ResolveInTheApplyingModule(string declaration, bool attribute)
    {
        string Source(string name) => Prefix + declaration.Replace("@Mark", $"@Level(N: TextFor({name}.Number(1)))", StringComparison.Ordinal);

        var resolved = Source("Events");
        if (attribute)
        {
            var diagnostic = Assert.Single(Analyze(resolved));
            var before = resolved[..resolved.IndexOf("TextFor(Events", StringComparison.Ordinal)].Split('\n');
            Assert.Equal(("TRULIC2207", "argument 'N' of '@Level' requires a constant of type String for a .NET attribute",
                before.Length, before[^1].Length + 1, "use a literal or an expression whose value fits String. Function calls are not allowed"),
                (diagnostic.Code, diagnostic.Message, diagnostic.Location.Line, diagnostic.Location.Column, diagnostic.Help));
        }
        else
            Assert.Empty(Analyze(resolved));
        foreach (var name in new[] { "Missing", "Answer" })
        {
            var body = Assert.Single(Analyze(Prefix + $"pure Use(): Integer verify \"use\" {{ () == 1 }} {{ return {name}.Number(1) }}"));
            Assert.Equal(name == "Missing" ? "TRULIC2002" : "TRULIC2130", body.Code);
            var source = Source(name);
            var actual = Assert.Single(Analyze(source));
            var before = source[..source.IndexOf(name + ".Number", StringComparison.Ordinal)].Split('\n');
            Assert.Equal((body.Code, body.Message, before.Length, before[^1].Length + 1),
                (actual.Code, actual.Message, actual.Location.Line, actual.Location.Column));
        }
    }
}
