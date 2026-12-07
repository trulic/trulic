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

    /// <summary>A name the module binds itself takes the import's alias: its
    /// own module name, or a type of that name. The message cites the
    /// qualifier that still reaches the owner, and that spelling builds.</summary>
    [Theory]
    [InlineData("module Right", "union Status {\n  Other(N: Integer)\n}", "Held { N: 1 }", true)]
    [InlineData("module Right", "union Status {\n  Other(N: Integer)\n}", "Lib.Status.Held { N: 1 }", false)]
    [InlineData("module P.App", "union Right {\n  Status(N: Integer)\n}", "Held { N: 1 }", true)]
    [InlineData("module P.App", "union Right {\n  Status(N: Integer)\n}", "Lib.Status.Held { N: 1 }", false)]
    public void AQualifierTheModuleBindsItself_IsNotCited(string module, string declaration, string value, bool refused)
    {
        var app = $$"""
            {{module}}

            import P.Lib as Right { Make }

            {{declaration}}

            pure F(): Boolean
              verify "f" {
                () == true
              }
            {
              let h = {{value}};
              return true;
            }
            """;
        Assert.Equal(
            refused
                ? ["TRULIC2157 (14,11) the type of `Held { N: 1 }` cannot be inferred here: `Held` is a case of `P.Lib.Status`, "
                    + "which the import list of `P.Lib` leaves out; write `Lib.Status.Held { … }`"]
                : [],
            Errors(Library, app));
    }

    /// <summary>A hidden shape of module `Right.Status` takes the alias's
    /// spelling as a brace, so the message cites the module's last segment.</summary>
    [Fact]
    public void AQualifierAHiddenShapeTakes_IsNotCited()
    {
        var shapes = "module Right.Status\n\nshape Held {\n  N: Integer\n}\n\nshape Token {\n  T: Integer\n}\n";
        Assert.Equal(
            ["TRULIC2157 (15,11) the type of `Held { N: 1 }` cannot be inferred here: `Held` is a case of `P.Lib.Status`, "
                + "which the import list of `P.Lib` leaves out; write `Lib.Status.Held { … }`"],
            Errors(Library, shapes, App(
                "import P.Lib as Right { Make }\nimport Right.Status { Token }\n\nshape Marker<Held> {\n  Value: Held\n}",
                "let h = Held { N: 1 };\n  return true;")));
    }

    /// <summary>An extern that no import reaches still adds `Unexpected` to
    /// the error it returns, as the binder reads that error.</summary>
    [Fact]
    public void ACaseAnExternAdds_NamesItsOwner()
    {
        var errors = "module P.Lib\n\nerror E {\n  Low(N: Integer)\n}\n\npure Make(): Integer\n  verify \"m\" {\n    () == 1\n  }\n{\n  return 1;\n}\n";
        var external = "extern module P.Ext impl \"Ext.impl.cs\"\n\nimport P.Lib\n\npublic extern G(a: Integer): Result<Integer, E>\n";
        var more = "module P.More\n\nshape Token {\n  T: Integer\n}\n\nerror E2 {\n  Unexpected(Extern: String, ExceptionType: String, Detail: String)\n}\n";
        Assert.Equal(
            ["TRULIC2157 (11,11) the type of `Unexpected { Extern: \"x\", ExceptionType: \"y\", Detail: \"z\" }` cannot be inferred here: "
                + "`Unexpected` is a case of `P.Lib.E` and `P.More.E2`, which the import lists of `P.Lib` and `P.More` leave out; "
                + "write `Right.E.Unexpected { … }` or `Other.E2.Unexpected { … }`"],
            Errors(errors, external, more, App(
                "import P.Lib as Right { Make }\nimport P.More as Other { Token }",
                "let h = Unexpected { Extern: \"x\", ExceptionType: \"y\", Detail: \"z\" };\n  return true;")));
    }

    /// <summary>`Lib` qualifies both imports, so it reaches neither owner:
    /// the message names both and cites no spelling.</summary>
    [Fact]
    public void AnOwnerNoQualifierReaches_IsNamedWithoutASpelling()
    {
        var other = Library.Replace("module P.Lib", "module Q.Lib", StringComparison.Ordinal)
            .Replace("Make()", "MakeQ()", StringComparison.Ordinal);
        Assert.Equal(
            ["TRULIC2157 (11,11) the type of `Held { N: 1 }` cannot be inferred here: `Held` is a case of `Lib.Status` "
                + "and `Q.Lib.Status`, which the import lists of `Lib` and `Q.Lib` leave out"],
            Errors(
                Library.Replace("module P.Lib", "module Lib", StringComparison.Ordinal),
                other,
                App("import Lib { Make }\nimport Q.Lib { MakeQ }", "let h = Held { N: 1 };\n  return true;")));
    }

    /// <summary>An owner no import list leaves out keeps the ordinary
    /// refusal: a private one no import can bring in, one only a module the
    /// consumer does not import declares, and a member with no payload, which
    /// a brace does not build.</summary>
    [Theory]
    [InlineData("module P.Lib\n\nunion Status {\n  Held\n}\n\npure Make(): Status\n  verify \"m\" {\n    () == Held\n  }\n{\n  return Held;\n}\n", "")]
    [InlineData("module P.Lib\n\nenum Status {\n  Held\n}\n\npure Make(): Status\n  verify \"m\" {\n    () == Held\n  }\n{\n  return Held;\n}\n", "")]
    [InlineData("module P.Lib\n\nprivate union Status {\n  Held(N: Integer)\n}\n\npure Make(): Integer\n  verify \"m\" {\n    () == 1\n  }\n{\n  return 1;\n}\n", "")]
    [InlineData("module P.Deep\n\nunion Status {\n  Held(N: Integer)\n}\n",
        "module P.Lib\n\nimport P.Deep\n\npure Make(): Status\n  verify \"m\" {\n    () == Held(1)\n  }\n{\n  return Held(1);\n}\n")]
    public void AnOwnerNoImportListHides_KeepsTheOrdinaryRefusal(string library, string other) =>
        Assert.Equal(
            ["TRULIC2157 (10,11) the type of `Held { N: 1 }` cannot be inferred here"],
            Errors([.. new[] { library, other }.Where(source => source.Length > 0),
                App("import P.Lib as Right { Make }", "let h = Held { N: 1 };\n  return true;")]));
}
