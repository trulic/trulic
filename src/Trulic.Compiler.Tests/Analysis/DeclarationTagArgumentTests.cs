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
        {
          return "tag"

          verify "text" { (1) == "tag" }
        }

        """;

    private static Diagnostic[] Analyze(string source) =>
        [.. SemanticAnalyzer.Analyze([
            TrulicParser.Parse("module Test.Cases\nunion Answer { Number(Value: Integer) }"),
            TrulicParser.Parse("module Test.Events\npure Number(n: Integer): Integer {\n  return n\n\n  verify \"one\" { (1) == 1 }\n}"),
            TrulicParser.Parse(source),
        ]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)];

    [Fact]
    public void RowTags_CheckFieldsBeforeValues()
    {
        const string source = """
            module Test.Use
            import Test.Events
            tag Level {
              N: String
              M: Integer
            }
            pure Mid(n: Integer): Integer
            {
              return n

              verify "use" {
                (1) is 1 not tagged [@Level(N: 4)]
                (2) is 2 not tagged [@Level(M: Events.Number(2), N: "ok")]
              }
            }
            """;
        Assert.Equal(["TRULIC2153", "TRULIC2115"], Analyze(source).Select(d => d.Code));
    }

    [Fact]
    public void MissingFields_PointAtEachApplicationInDeclarationOrder()
    {
        const string source = """
            module Test.Use
            tag Level {
              N: String
              M: Integer
            }
            shape Item {
              @Level(N: "a")
              X: Integer
            }
            union U { Found(@Level X: Integer) }
            """;
        Assert.Equal([
            ("TRULIC2153", "Tag '@Level' requires field 'M'.", 7, 3),
            ("TRULIC2153", "Tag '@Level' requires fields 'N', 'M'.", 10, 17),
        ], Analyze(source).Select(d => (d.Code, d.Message, d.Location.Line, d.Location.Column)));
    }

    [Fact]
    public void VariantAndReturnTags_ReportEachWrongValue()
    {
        const string source = """
            module Test.Use
            tag Level { N: String }
            union U {
              Found(@Level(N: 5) X: Integer)
            }
            pure Mid(n: Integer): @Level(N: 1.5) Integer
            {
              return n

              verify "use" { (1) == 1 }
            }
            """;
        Assert.Equal([
            ("TRULIC2115", "Argument 'N' of '@Level' requires String, but this value has type Integer.", 4, 19),
            ("TRULIC2115", "Argument 'N' of '@Level' requires String, but this value has type Rational.", 6, 33),
        ], Analyze(source).Select(d => (d.Code, d.Message, d.Location.Line, d.Location.Column)));
    }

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

            pure Mid(n: @Level(N: "param") Integer): @Level(N: "result") Integer {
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
    [InlineData("Test.Events.Number(1)", "TRULIC2115")]
    [InlineData("TextFor()", "TRULIC2128")]
    [InlineData("TextFor(1 + true)", "TRULIC2117")]
    [InlineData("TextFor(1.mod(0))", "TRULIC2053")]
    public void ReturnTag_ChecksTheResolvedExpression(string expression, string code)
    {
        var source = Prefix + $$"""
            pure Mid(n: Integer): @Level(N: {{expression}}) Integer
            {
              return n

              verify "one" { (1) == 1 }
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
    [InlineData("pure Mid(n: @Mark Integer): Integer {\n  return n\n\n  verify \"use\" { (1) == 1 }\n}", true)]
    [InlineData("pure Mid(n: Integer): @Mark Integer {\n  return n\n\n  verify \"use\" { (1) == 1 }\n}", false)]
    [InlineData("union Item { Draft, Paid\n transitions { Pay(x: @Mark Integer): Draft => Paid } }", true)]
    public void DeclarationArguments_ResolveInTheApplyingModule(string declaration, bool attribute)
    {
        string Source(string name) => Prefix + declaration.Replace("@Mark", $"@Level(N: TextFor({name}.Number(1)))", StringComparison.Ordinal);

        var omitted = Prefix + declaration.Replace("@Mark", "@Level", StringComparison.Ordinal);
        Assert.Equal("TRULIC2153", Assert.Single(Analyze(omitted)).Code);
        var wrong = Prefix + declaration.Replace("@Mark", "@Level(N: false)", StringComparison.Ordinal);
        Assert.Equal("TRULIC2115", Assert.Single(Analyze(wrong)).Code);

        var resolved = Source("Test.Events");
        if (attribute)
        {
            var diagnostic = Assert.Single(Analyze(resolved));
            var before = resolved[..resolved.IndexOf("TextFor(Test.Events", StringComparison.Ordinal)].Split('\n');
            Assert.Equal(("TRULIC2207", "argument 'N' of '@Level' requires a constant of type String for a .NET attribute",
                before.Length, before[^1].Length + 1, "use a literal or an expression whose value fits String. Function calls are not allowed"),
                (diagnostic.Code, diagnostic.Message, diagnostic.Location.Line, diagnostic.Location.Column, diagnostic.Help));
        }
        else
            Assert.Empty(Analyze(resolved));
        foreach (var name in new[] { "Missing", "Answer" })
        {
            var body = Assert.Single(Analyze(Prefix + $"pure Use(): Integer {{\n  return {name}.Number(1)\n\n  verify \"use\" {{ () == 1 }}\n}}"));
            Assert.Equal(name == "Missing" ? "TRULIC2002" : "TRULIC2130", body.Code);
            var source = Source(name);
            var actual = Assert.Single(Analyze(source));
            var before = source[..source.IndexOf(name + ".Number", StringComparison.Ordinal)].Split('\n');
            Assert.Equal((body.Code, body.Message, before.Length, before[^1].Length + 1),
                (actual.Code, actual.Message, actual.Location.Line, actual.Location.Column));
        }
    }
}
