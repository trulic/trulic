using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A bare case in braces with no slot, whose public owner an import list
/// leaves out, is TRULIC2157 that names the owner, the import list and a
/// qualified spelling that binds (#1518). <see cref="PayloadCaseGrid"/>
/// crosses it with two owners, both kinds and every payload.
/// </summary>
public class HiddenCaseOwnerE2ETests
{
    private const string Library = """
        module P.Lib

        union Status {
          Held(N: Integer)
        }

        pure Make(): Status
          verify "m" {
            () == Held(1)
          }
        {
          return Held(1);
        }
        """;

    private static string App(string import, string body) => $$"""
        module P.App

        {{import}}

        pure F(): Boolean
          verify "f" {
            () == true
          }
        {
          {{body}}
        }
        """;

    private static List<string> Errors(params string[] sources) =>
        [.. SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}) {d.Message}")];

    [Fact]
    public void ABareBraceWhoseOwnerAnImportListLeavesOut_NamesTheOwnerAndASpelling()
    {
        Assert.Equal(
            ["TRULIC2157 (10,11) the type of `Held { N: 1 }` cannot be inferred here: `Held` is a case of `P.Lib.Status`, "
                + "which the import list of `P.Lib` leaves out; write `Right.Status.Held { … }`"],
            Errors(Library, App("import P.Lib as Right { Make }", "let h = Held { N: 1 };\n  return true;")));
    }

    /// <summary>The cited spelling, a later use that supplies the slot, and a
    /// case whose owner the list names each type the value.</summary>
    [Theory]
    [InlineData("import P.Lib as Right { Make }", "let h = Right.Status.Held { N: 1 };\n  return h == Make();")]
    [InlineData("import P.Lib as Right { Make }", "let h = Held { N: 1 };\n  return h == Make();")]
    [InlineData("import P.Lib as Right { Make, Status }", "let h = Held { N: 1 };\n  return h == Make();")]
    public void AValueTheOwnerTypes_Compiles(string import, string body) =>
        Assert.Empty(Errors(Library, App(import, body)));

    /// <summary>An owner no import list leaves out keeps the ordinary
    /// refusal: a private one no import can bring in, and one only a module
    /// the consumer does not import declares.</summary>
    [Theory]
    [InlineData("module P.Lib\n\nprivate union Status {\n  Held(N: Integer)\n}\n\npure Make(): Integer\n  verify \"m\" {\n    () == 1\n  }\n{\n  return 1;\n}\n", "")]
    [InlineData("module P.Deep\n\nunion Status {\n  Held(N: Integer)\n}\n",
        "module P.Lib\n\nimport P.Deep\n\npure Make(): Status\n  verify \"m\" {\n    () == Held(1)\n  }\n{\n  return Held(1);\n}\n")]
    public void AnOwnerNoImportListHides_KeepsTheOrdinaryRefusal(string library, string other) =>
        Assert.Equal(
            ["TRULIC2157 (10,11) the type of `Held { N: 1 }` cannot be inferred here"],
            Errors([.. new[] { library, other }.Where(source => source.Length > 0),
                App("import P.Lib as Right { Make }", "let h = Held { N: 1 };\n  return true;")]));
}
