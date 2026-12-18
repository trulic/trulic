using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class HiddenCaseOwnerE2ETests
{
    private const string Library = """
        module P.Lib

        union Status {
          Held(N: Integer)
        }

        pure Make(): Status
        {
          return Held(1)

          verify "m" {
            () == Held(1)
          }
        }
        """;

    private static string App(string import, string body) => $$"""
        module P.App

        {{import}}

        pure F(): Boolean
        {
          {{body}}

          verify "f" {
            () == true
          }
        }
        """;

    private static List<string> Errors(params string[] sources) =>
        [.. SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}) {d.Message}")];

    [Fact]
    public void ABareBraceWhoseOwnerAnImportListLeavesOut_NamesTheOwnerAndTheList()
    {
        Assert.Equal(
            ["TRULIC2157 (7,11) the type of `Held { N: 1 }` cannot be inferred here: `Held` is a case of `P.Lib.Status`, "
                + "which the import list of `P.Lib` leaves out; add `Status` to the list of `P.Lib`"],
            Errors(Library, App("import P.Lib as Right { Make }", "let h = Held { N: 1 };\n  return true;")));
    }

    /// <summary>A later use that supplies the slot, and a case whose owner the
    /// list names, each type the value.</summary>
    [Theory]
    [InlineData("import P.Lib as Right { Make }", "let h = Held { N: 1 };\n  return h == Make();")]
    [InlineData("import P.Lib as Right { Make, Status }", "let h = Held { N: 1 };\n  return h == Make();")]
    public void AValueTheOwnerTypes_Compiles(string import, string body) =>
        Assert.Empty(Errors(Library, App(import, body)));

    /// <summary>An extern that no import reaches still adds `Unexpected` to
    /// the error it returns, as the binder reads that error.</summary>
    [Fact]
    public void ACaseAnExternAdds_NamesItsOwner()
    {
        var errors = "module P.Lib\n\nerror E {\n  Low(N: Integer)\n}\n\npure Make(): Integer\n{\n  return 1\n\n  verify \"m\" {\n    () == 1\n  }\n}\n";
        var external = "extern module P.Ext impl \"Ext.impl.cs\"\n\nimport P.Lib\n\npublic extern G(a: Integer): Result<Integer, E>\n";
        var more = "module P.More\n\nshape Token {\n  T: Integer\n}\n\nerror E2 {\n  Unexpected(Extern: String, ExceptionType: String, Detail: String)\n}\n";
        Assert.Equal(
            ["TRULIC2157 (8,11) the type of `Unexpected { Extern: \"x\", ExceptionType: \"y\", Detail: \"z\" }` cannot be inferred here: "
                + "`Unexpected` is a case of `P.Lib.E` and `P.More.E2`, which the import lists of `P.Lib` and `P.More` leave out; "
                + "add `E` to the list of `P.Lib` or `E2` to the list of `P.More`"],
            Errors(errors, external, more, App(
                "import P.Lib as Right { Make }\nimport P.More as Other { Token }",
                "let h = Unexpected { Extern: \"x\", ExceptionType: \"y\", Detail: \"z\" };\n  return true;")));
    }

    /// <summary>An owner no import list leaves out keeps the ordinary
    /// refusal: a private one no import can bring in, one only a module the
    /// consumer does not import declares, and a member with no payload, which
    /// a brace does not build.</summary>
    [Theory]
    [InlineData("module P.Lib\n\nunion Status {\n  Held\n}\n\npure Make(): Status\n{\n  return Held\n\n  verify \"m\" {\n    () == Held\n  }\n}\n", "")]
    [InlineData("module P.Lib\n\nenum Status {\n  Held\n}\n\npure Make(): Status\n{\n  return Held\n\n  verify \"m\" {\n    () == Held\n  }\n}\n", "")]
    [InlineData("module P.Lib\n\nprivate union Status {\n  Held(N: Integer)\n}\n\npure Make(): Integer\n{\n  return 1\n\n  verify \"m\" {\n    () == 1\n  }\n}\n", "")]
    [InlineData("module P.Deep\n\nunion Status {\n  Held(N: Integer)\n}\n",
        "module P.Lib\n\nimport P.Deep\n\npure Make(): Status\n{\n  return Held(1)\n\n  verify \"m\" {\n    () == Held(1)\n  }\n}\n")]
    public void AnOwnerNoImportListHides_KeepsTheOrdinaryRefusal(string library, string other) =>
        Assert.Equal(
            ["TRULIC2157 (7,11) the type of `Held { N: 1 }` cannot be inferred here"],
            Errors([.. new[] { library, other }.Where(source => source.Length > 0),
                App("import P.Lib as Right { Make }", "let h = Held { N: 1 };\n  return true;")]));
}
