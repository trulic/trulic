using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A name written in one module that reaches another module's declaration
/// through an import qualifier or past a private namesake (language reference
/// §2, "Visibility", and §4.2, "Qualified names"). Each program builds, its
/// C# compiles and its rows pass:
/// <list type="bullet">
/// <item>A qualifier reaches every public type of its module, whatever its
/// list names (#1210): an example, a construction and a member read of an
/// example, through <c>L</c> whose list leaves the type out.</item>
/// <item>The example of a public type read through a qualifier, down a member
/// (#1441). The same read of a private type is TRULIC2176
/// (<c>probes/1441-a-qualified-read-of-a-private-example</c>).</item>
/// <item>A private error of an imported module holds no name there, so the
/// one public error with that name owns the channel, in both import orders and
/// for both clause spellings (#1457). With only the private one imported the
/// clause is TRULIC2176.</item>
/// <item>Two imports of one module that both list a declaration bring that
/// one declaration, bare and under each qualifier, with no conflict.</item>
/// </list>
/// </summary>
public sealed class CrossModuleNamePinTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-cross-module-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private VerifyRun Run(params (string File, string Text)[] files)
    {
        foreach (var (file, text) in files)
            File.WriteAllText(Path.Combine(_root, file), text);
        return VerifyRunner.Run(_root);
    }

    private static void AssertBuildsAndPasses(VerifyRun run, int rows)
    {
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}"));
        var authored = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
        Assert.Equal(rows, authored.Count);
        Assert.Empty(authored.Where(r => r.State != VerificationState.Verified)
            .Select(r => $"{r.State} {r.EntryName}: {r.Message}"));
    }

    [Fact]
    public void AQualifierWhoseListLeavesTheTypeOut_ReachesItsExampleConstructionAndMember()
    {
        const string library = """
            module Lib.Items

            shape Item {
              Total: Integer

              example Ex {
                Total: 4
              }
            }

            pure LibTotal(i: Item): Integer
              verify "lib" {
                (Item.Ex) == 4
              }
            {
              return i.Total;
            }

            """;
        const string app = """
            module App.Q

            import Lib.Items as L { LibTotal }

            pure FromExample(): Integer
              verify "example" {
                () == 4
              }
            {
              return L.LibTotal(L.Item.Ex);
            }

            pure Built(n: Integer): Integer
              verify "built" {
                (3) == 3
              }
            {
              return L.LibTotal(L.Item { Total: n });
            }

            pure Member(): Integer
              verify "member" {
                () == 4
              }
            {
              return L.Item.Ex.Total;
            }

            """;

        AssertBuildsAndPasses(Run(("Lib.trulic", library), ("App.trulic", app)), rows: 4);
    }

    [Fact]
    public void APublicExampleReadThroughAQualifier_DownAMember_Runs()
    {
        const string library = """
            module Audit.Lib

            shape Leaf {
              V: Integer
            }

            shape Item {
              Part: Leaf

              example One {
                Part: Leaf { V: 1 }
              }
            }

            """;
        const string app = """
            module Audit.Use

            import Audit.Lib as L

            pure Read(): Integer
              verify "read" {
                () == 1
              }
            {
              return L.Item.One.Part.V;
            }

            pure ReadWhole(): Integer
              verify "whole" {
                () == 1
              }
            {
              return Audit.Lib.Item.One.Part.V;
            }

            """;

        AssertBuildsAndPasses(Run(("Lib.trulic", library), ("Use.trulic", app)), rows: 2);
    }

    private const string Hidden = "module P.Hidden\n\nprivate error E { Low }\n";
    private const string Public = "module P.Lib\n\nerror E { Low }\n";

    private static string App(string imports, string clause) => $$"""
        module P.App

        {{imports}}

        pure F(n: Integer): Integer
          rejects {{clause}}
          check n > 0 rejects E.Low
          verify "f" {
            (1) == 1
            (0) rejects Low
          }
        {
          return n;
        }

        """;

    [Theory]
    [InlineData(true, "E")]
    [InlineData(true, "E.Low")]
    [InlineData(false, "E")]
    [InlineData(false, "E.Low")]
    public void APublicError_OwnsTheChannel_OverAPrivateNamesake(bool privateFirst, string clause)
    {
        var imports = privateFirst ? "import P.Hidden\nimport P.Lib" : "import P.Lib\nimport P.Hidden";

        AssertBuildsAndPasses(
            Run(("Hidden.trulic", Hidden), ("Lib.trulic", Public), ("App.trulic", App(imports, clause))),
            rows: 2);
    }

    [Theory]
    [InlineData("E")]
    [InlineData("E.Low")]
    public void APrivateErrorAlone_IsRefusedAtTheClause(string clause)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Hidden), TrulicParser.Parse(App("import P.Hidden", clause))]);

        var refused = analysis.ModuleDiagnostics
            .Where(d => d.ModuleName == "P.App" && d.Diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Diagnostic)
            .ToList();
        Assert.NotEmpty(refused);
        Assert.All(refused, d => Assert.Equal(DiagnosticCodes.PrivateDeclarationImported, d.Code));
        Assert.Contains(refused, d => d.Location.Line == 6);
    }
    [Fact]
    public void TwoImportsOfOneModule_ThatListTheSameDeclaration_BringItOnce()
    {
        const string library = """
            module P.Lib

            error E { Low }

            shape Other {
              N: Integer
            }

            pure Twice(n: Integer): Integer
              verify "twice" {
                (1) == 2
              }
            {
              return n * 2;
            }

            """;
        const string app = """
            module P.App

            import P.Lib as L { Other, E, Twice }
            import P.Lib as A { E, Other, Twice }

            pure F(n: Integer): Integer
              rejects E.Low
              check n > 0 rejects A.E.Low
              verify "f" {
                (1) == 2
                (0) rejects L.E.Low
              }
            {
              return L.Twice(A.Twice(n)) - 2 * n;
            }

            pure Read(o: Other): Integer
              verify "read" {
                (L.Other { N: 3 }) == 6
              }
            {
              return Twice(o.N);
            }

            """;

        AssertBuildsAndPasses(Run(("Lib.trulic", library), ("App.trulic", app)), rows: 4);
    }
}
