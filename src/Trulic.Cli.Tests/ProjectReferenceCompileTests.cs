using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// <c>trulic compile</c> in a project with <c>references</c> (ADR-0050): the referenced project's modules resolve
/// the imports, and the build reports, measures and documents only the project it runs in.
/// </summary>
public sealed class ProjectReferenceCompileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-references-" + Guid.NewGuid().ToString("N"));

    public ProjectReferenceCompileTests() => Directory.CreateDirectory(Path.Combine(_root, ".git"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string Write(string relativePath, string content)
    {
        var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    private const string ReceiptModule = """
        union Notice { Paid(Id: Integer) }
        union Phase { Ready }

        entity Receipt {
          Id: Integer
          Status: Phase
          transitions on Status {
            Notice by Id {
              Paid: init => Ready
              Paid: _ => unchanged
            }
          }
        }
        """;

    [Theory]
    [InlineData("App", "Lib")]
    [InlineData("Lib", "App")]
    [InlineData("Lib", "Other")]
    public void TheCurrentProjectReportsAPrefixThatHidesTheFlow(string owner, string conflict)
    {
        Write("App/trulic.json", conflict switch
        {
            "App" => """{ "references": ["../Lib"], "namespace_prefix": "A.__Trulic" }""",
            "Lib" => """{ "references": ["../Lib"] }""",
            _ => """{ "references": ["../Lib", "../Other"] }""",
        });
        if (owner == "Lib") Write("Lib/trulic.json", "{}");
        if (conflict != "App") Write(conflict + "/trulic.json", """{ "namespace_prefix": "A.__Trulic" }""");
        if (conflict == "Other") Write("App/Main.trulic", "module Main\nshape Account { Id: Integer }");
        Write(conflict + "/Flow.trulic", "module Flow\nshape Item { V: Integer }");
        Write(owner + "/A.trulic", "module A\n" + ReceiptModule);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");
        Assert.Equal(1, exit);
        Assert.Contains("TRULIC2194", output);
        Assert.Contains("A.__Trulic.Flow", output);
        Assert.Contains("namespace_prefix", output);
        Assert.DoesNotContain("TRULIC0001", output);
    }

    [Theory]
    [InlineData("App")]
    [InlineData("Other")]
    public void TwoProjectsCannotPublishTheSameFlowType(string second)
    {
        Write("Lib/trulic.json", """{ "namespace_prefix": "Vendor" }""");
        Write(second + "/trulic.json", second == "App" ? """{ "references": ["../Lib"] }""" : "{}");
        if (second != "App")
        {
            Write("App/trulic.json", """{ "references": ["../Lib", "../Other"] }""");
            Write("App/Main.trulic", "module Main\nshape Account { Id: Integer }");
        }
        Write("Lib/Shop.trulic", "module Shop\n" + ReceiptModule);
        Write(second + "/Shop.trulic", "module Vendor.Shop\n" + ReceiptModule
            .Replace("Receipt", "Shipment", StringComparison.Ordinal)
            .Replace("Notice", "Event", StringComparison.Ordinal)
            .Replace("Phase", "Stage", StringComparison.Ordinal));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");
        Assert.Equal(1, exit);
        Assert.Contains("TRULIC2045", output);
        Assert.Contains("Vendor.Shop.__Trulic.Flow", output);
        Assert.DoesNotContain("TRULIC0001", output);
    }

    private const string Money = """
        module Lib.Money

        type Amount: Rational

        pure Add(a: Amount, b: Amount): Amount
        {
          return Amount(a.Value + b.Value)

          verify "adds" {
            (Amount(1), Amount(2)) == Amount(3)
          }
        }

        pure Double(a: Amount): Amount
        {
          return Add(a, a)

          verify "doubles" {
            (Amount(2)) == Amount(4)
          }
        }
        """;

    private const string Orders = """
        module App.Orders

        import Lib.Money

        pure Total(a: Amount, b: Amount): Amount
        {
          return Amount(Add(a, a).Value + b.Value)

          verify "adds" {
            (Amount(1), Amount(2)) == Amount(4)
          }
        }
        """;

    private void LibAndApp(string money = Money)
    {
        Write("Lib/trulic.json", "{}");
        Write("Lib/Money.trulic", money);
        Write("App/trulic.json", """{ "references": ["../Lib"], "docs": { "formats": ["markdown"] } }""");
        Write("App/Orders.trulic", Orders);
    }

    [Fact]
    public void AMemberImportsAReferencedModule_AndTheBuildCountsAndDocumentsOnlyItsOwn()
    {
        LibAndApp();

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("Lib.Money", output, StringComparison.Ordinal);
        Assert.Contains("│ Total    │     1 │", output, StringComparison.Ordinal);
        Assert.Equal(
            ["App.Orders.md", "README.md"],
            Directory.GetFiles(Path.Combine(_root, "App", "docs", "generated")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(_root, "Lib", "docs")));
        var page = File.ReadAllText(Path.Combine(_root, "App", "docs", "generated", "App.Orders.md"));
        Assert.Contains("### `pure Total`(a: `Amount`, b: `Amount`): `Amount`", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Lib.Money.md", page, StringComparison.Ordinal);
    }

    [Fact]
    public void ATagOfAReferencedProject_RedactsTheMembersDocs()
    {
        Write("Lib/trulic.json", "{}");
        Write("Lib/Tags.trulic", "module Lib.Tags\n\ntag Card propagates redacts\n");
        Write("App/trulic.json", """{ "references": ["../Lib"], "docs": { "formats": ["markdown"] } }""");
        Write("App/Pay.trulic", """
            module App.Pay

            import Lib.Tags

            pure Mask(card: @Card String): String
            {
              return "****"

              verify "masks" {
                ("4111222233334444") == "****"
              }
            }
            """);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");

        Assert.True(exit == 0, output);
        var page = File.ReadAllText(Path.Combine(_root, "App", "docs", "generated", "App.Pay.md"));
        Assert.Contains(@"`[redacted]` == ""\*\*\*\*""", page, StringComparison.Ordinal);
        Assert.DoesNotContain("4111", page, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMutationBaseline_RecordsOnlyTheMembersTargets()
    {
        LibAndApp();

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile", "--update-baseline");

        Assert.True(exit == 0, output);
        var baseline = File.ReadAllText(Path.Combine(_root, "App", "mutation-baseline.json"));
        Assert.Contains("\"App.Orders.Total\"", baseline, StringComparison.Ordinal);
        Assert.DoesNotContain("Lib.Money", baseline, StringComparison.Ordinal);
    }

    [Fact]
    public void AReferencesModules_EmitUnderItsOwnNamespacePrefix()
    {
        Write("Lib/trulic.json", """{ "namespace_prefix": "Vendor" }""");
        Write("Lib/Money.trulic", """
            module Lib.Money

            pure Limit(n: Integer): Integer
            {
              return n

              verify "keeps" {
                (1) == 1
              }
            }
            """);
        Write("Lib/Host.trulic", """
            extern module Lib.Host impl "Host.impl.cs"

            public extern Cap(n: Integer): Integer
              because "the host caps"
              verify "caps" { (1) == 1 }
            """);
        Write("Lib/Host.impl.cs", """
            namespace Lib.Host;
            public static partial class HostFunctions
            {
                private static partial long Cap__Impl(long n) => Vendor.Lib.Money.MoneyFunctions.Limit(n);
            }
            """);
        Write("App/trulic.json", """{ "references": ["../Lib"] }""");
        Write("App/Use.trulic", """
            module App.Use

            import Lib.Host

            pure Use(n: Integer): Integer
              rejects ExternFault
            {
              return Cap(n)

              verify "uses" {
                (1) == 1
              }
            }
            """);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile", "--update-baseline");

        Assert.True(exit == 0, output);
        Assert.Contains("\"App.Use.Use\"", File.ReadAllText(Path.Combine(_root, "App", "mutation-baseline.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void AReferencesDiagnostics_DoNotDistinguishTheMembersVariants()
    {
        Write("Lib/trulic.json", "{}");
        Write("Lib/Math.trulic", """
            module Lib.Math

            pure Diff(a: Integer, b: Integer): Integer
            {
              if (a > b) {
                return a - b
              }
              return b - a

              verify "diffs" {
                (5, 2) == 3
                (2, 5) == 3
              }
            }
            """);
        Write("App/trulic.json", """{ "references": ["../Lib"], "complexity": { "max": 1 }, "diagnostics": { "TRULIC3023": "error" } }""");
        Write("App/Gap.trulic", """
            module App.Gap

            import Lib.Math

            pure Gap(a: Integer, b: Integer): Integer
            {
              return Diff(a, b) + a - a

              verify "gaps" {
                (2, 2) == 0
              }
            }
            """);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile", "--no-explore", "--update-baseline");

        Assert.Equal(1, exit);
        Assert.Contains("2 survivor(s)", output, StringComparison.Ordinal);
        Assert.Contains("\"ByAnalysis\": 0", File.ReadAllText(Path.Combine(_root, "App", "mutation-baseline.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void AReferenceThatNamesItsModulesFromFolders_ResolvesThemWithItsOwnSettings()
    {
        LibAndApp(Money.Replace("module Lib.Money", "module Money", StringComparison.Ordinal));
        Write("Lib/trulic.json", """{ "module_names": { "mode": "folders", "prefix": "Lib" } }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile", "--update-baseline");

        Assert.True(exit == 0, output);
        Assert.Contains("\"App.Orders.Total\"", File.ReadAllText(Path.Combine(_root, "App", "mutation-baseline.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void CompileFixInAMember_LeavesTheReferencedProjectsFilesAlone()
    {
        LibAndApp(Money.Replace("  return Amount(a.Value + b.Value)", "return Amount(a.Value + b.Value)", StringComparison.Ordinal));
        var money = File.ReadAllText(Path.Combine(_root, "Lib", "Money.trulic"));

        var (exit, output) = CliCommandHarness.RunIn<CompileFixCommand>(Path.Combine(_root, "App"), "fix");

        Assert.True(exit == 0, output);
        Assert.Equal("  fixed Orders.trulic (2 fix(es))\nFixed 1 of 1 file(s).\n", output);
        Assert.Equal(money, File.ReadAllText(Path.Combine(_root, "Lib", "Money.trulic")));
    }

    private const string OrdersWithoutImport = """
        module App.Orders

        pure Total(a: Amount, b: Amount): Amount
        {
          return Amount(Add(a, a).Value + b.Value)

          verify "adds" {
            (Amount(1), Amount(2)) == Amount(4)
          }
        }
        """;

    [Fact]
    public void CompileFix_ImportsAReferencedModuleByTheNameItsOwnSettingsGiveIt()
    {
        LibAndApp(Money.Replace("module Lib.Money", "module Money", StringComparison.Ordinal));
        Write("Lib/trulic.json", """{ "module_names": { "mode": "folders", "prefix": "Lib" } }""");
        var orders = Write("App/Orders.trulic", OrdersWithoutImport);

        var (exit, output) = CliCommandHarness.RunIn<CompileFixCommand>(Path.Combine(_root, "App"), "fix");

        Assert.True(exit == 0, output);
        Assert.StartsWith("module App.Orders\n\nimport Lib.Money { Add, Amount }\n", File.ReadAllText(orders), StringComparison.Ordinal);
    }

    [Fact]
    public void CompileFix_DoesNotImportAModuleOnlyAReferenceOfAReferenceHolds()
    {
        LibAndApp();
        Write("Mid/trulic.json", """{ "references": ["../Lib"] }""");
        Write("Mid/Pass.trulic", "module Mid.Pass\n\nimport Lib.Money\n");
        Write("App/trulic.json", """{ "references": ["../Mid"] }""");
        var orders = Write("App/Orders.trulic", OrdersWithoutImport);

        var (exit, output) = CliCommandHarness.RunIn<CompileFixCommand>(Path.Combine(_root, "App"), "fix");

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("import", File.ReadAllText(orders), StringComparison.Ordinal);
    }

    [Fact]
    public void CompileFix_DoesNotImportADeclarationTheReferenceDoesNotExport()
    {
        LibAndApp();
        Write("Lib/Hashing.trulic", """
            extern module Lib.Hashing impl "Hashing.impl.cs"

            public extern Digest(data: Bytes): Bytes
              because "the host hashes"
              verify "empty" { (Bytes.Empty) == Bytes.Empty }

            extern Mix(data: Bytes): Bytes
            """);
        Write("Lib/Hashing.impl.cs", "namespace Lib.Hashing;\n");
        var seal = Write("App/Seal.trulic", """
            module App.Seal

            pure Seal(data: Bytes): Bytes
              rejects ExternFault
            {
              return Mix(data)

              verify "empty" { (Bytes.Empty) == Bytes.Empty }
            }
            """);

        var (exit, output) = CliCommandHarness.RunIn<CompileFixCommand>(Path.Combine(_root, "App"), "fix");

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("import", File.ReadAllText(seal), StringComparison.Ordinal);
    }

    [Fact]
    public void CompileFix_FixesNothingWhileAReferenceDoesNotAnalyze()
    {
        LibAndApp(Money.Replace("return Add(a, a)", "return Add(a, missing)", StringComparison.Ordinal));
        var orders = Write("App/Orders.trulic", OrdersWithoutImport);

        var (exit, output) = CliCommandHarness.RunIn<CompileFixCommand>(Path.Combine(_root, "App"), "fix");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4018: The referenced project 'Lib' does not analyze clean", output, StringComparison.Ordinal);
        Assert.Contains("Error: a referenced project does not analyze clean; not fixing.", output, StringComparison.Ordinal);
        Assert.Equal(OrdersWithoutImport, File.ReadAllText(orders));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WorkspaceCompileFix_FixesNothingWhileAReferenceDoesNotAnalyze(bool check)
    {
        Write("trulic.json", """{ "projects": ["Lib", "App"] }""");
        LibAndApp(Money.Replace("return Add(a, a)", "return Add(a, missing)", StringComparison.Ordinal));
        // Normalize Lib's formatting first so `fix --check` reports "Nothing to fix" on Lib while Lib still has TRULIC2002.
        Assert.Equal(0, CliCommandHarness.RunIn<CompileFixCommand>(Path.Combine(_root, "Lib"), "fix").ExitCode);
        var orders = Write("App/Orders.trulic", OrdersWithoutImport);

        var (exit, output) = check
            ? CliCommandHarness.RunIn<CompileFixCommand>(_root, "fix", "--check")
            : CliCommandHarness.RunIn<CompileFixCommand>(_root, "fix");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4018: The referenced project 'Lib' does not analyze clean", output, StringComparison.Ordinal);
        Assert.Contains("Error: a referenced project does not analyze clean; not fixing.", output, StringComparison.Ordinal);
        Assert.Equal(OrdersWithoutImport, File.ReadAllText(orders));
    }

    [Fact]
    public void AReferenceThatDoesNotAnalyze_IsOneTrulic4018_AndItsOwnErrorsStayItsOwn()
    {
        LibAndApp(Money.Replace("return Add(a, a)", "return Add(a, missing)", StringComparison.Ordinal));

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");

        Assert.Equal(1, exit);
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var reported = Assert.Single(lines, line => line.Contains(" ERR ", StringComparison.Ordinal));
        Assert.Equal(
            "  ERR TRULIC4018: The referenced project 'Lib' does not analyze clean (1 error(s)); the first is Money.trulic:16:17: TRULIC2002: Value 'missing' is not defined",
            reported.TrimEnd());
    }

    private const string Bigger = """

        pure Bigger(a: Amount, b: Amount): Amount
        {
          if (a.Value > b.Value) {
            return a
          }
          return Amount(0)

          verify "picks" {
            (Amount(1), Amount(2)) == Amount(0)
            (Amount(2), Amount(2)) == Amount(0)
            (Amount(3), Amount(2)) == Amount(3)
          }
        }
        """;

    private static string ErrorLines(string output) =>
        string.Join("\n", output.Split('\n').Where(line => line.Contains(" ERR ", StringComparison.Ordinal)).Select(l => l.Trim()));

    [Fact]
    public void AReferencedProjectsRowsAndClaims_DoNotRunInTheMembersCompile()
    {
        LibAndApp(Money.Replace("(Amount(2)) == Amount(4)", "(Amount(2)) == Amount(5)", StringComparison.Ordinal) + """

            pure Same(a: Amount): Amount
            {
              return a

              verify "keeps one" {
                (Amount(1)) == Amount(1)
              }
              verify "is itself" forall (a) {
                (a) == a
              }
            }
            """);

        Write("App/Keep.trulic", """
            module App.Keep

            pure Keep(n: Integer): Integer
            {
              return n

              verify "keeps one" {
                (1) == 1
              }
              verify "is itself" forall (n) {
                (n) == n
              }
            }
            """);
        var proofs = Path.Combine(_root, "proofs");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(
            Path.Combine(_root, "App"), "compile", "--verbose", "--report", "proofs=" + proofs);

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("Lib.Money", output, StringComparison.Ordinal);
        Assert.DoesNotContain("doubles", output, StringComparison.Ordinal);
        var artifacts = Directory.GetFiles(proofs, "check-result.json", SearchOption.AllDirectories);
        Assert.Contains(artifacts, file => File.ReadAllText(file).Contains("\"Keep\"", StringComparison.Ordinal));
        Assert.DoesNotContain(artifacts, file => File.ReadAllText(file).Contains("\"Same\"", StringComparison.Ordinal));
    }

    [Fact]
    public void AReferencedExternWithNoImplementationFile_IsTrulic4018()
    {
        AReferencedExternWithNoImplementationFile();

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");

        Assert.Equal(1, exit);
        Assert.StartsWith(
            "ERR TRULIC4018: The referenced project 'Lib' does not analyze clean (1 error(s)); the first is Hashing.trulic:1:1: TRULIC3012: extern module 'Lib.Hashing' binds implementation 'Hashing.impl.cs'",
            ErrorLines(output), StringComparison.Ordinal);
    }

    private void AReferencedExternWithNoImplementationFile()
    {
        LibAndApp();
        Write("Lib/Hashing.trulic", """
            extern module Lib.Hashing impl "Hashing.impl.cs"

            public extern Digest(data: Bytes): Bytes
              because "the host hashes"
              verify "empty" { (Bytes.Empty) == Bytes.Empty }
            """);
    }

    [Fact]
    public void CompileFix_FixesNothingWhileAReferencedImplementationFileIsMissing()
    {
        AReferencedExternWithNoImplementationFile();
        var orders = Write("App/Orders.trulic", OrdersWithoutImport);

        var (exit, output) = CliCommandHarness.RunIn<CompileFixCommand>(Path.Combine(_root, "App"), "fix");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC3012", output, StringComparison.Ordinal);
        Assert.Equal(OrdersWithoutImport, File.ReadAllText(orders));
    }

    [Fact]
    public void AReferencedImplementationFileThatDoesNotCompile_IsTrulic4018()
    {
        AReferencedExternWithNoImplementationFile();
        Write("Lib/Hashing.impl.cs", "namespace Lib.Hashing; this is not C#");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");

        Assert.Equal(1, exit);
        var errors = ErrorLines(output);
        Assert.StartsWith("ERR TRULIC4018: The referenced project 'Lib' does not analyze clean", errors, StringComparison.Ordinal);
        Assert.DoesNotContain("TRULIC0001 ", errors, StringComparison.Ordinal);
    }

    [Fact]
    public void AModuleNameTheMemberAndAReferenceBothDeclare_IsTheMembersError()
    {
        LibAndApp();
        Write("App/Copy.trulic", "module Lib.Money\n\ntype Amount: Integer\n");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");

        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC2060 Copy.trulic(1,1): Module 'Lib.Money' is declared more than once", ErrorLines(output), StringComparison.Ordinal);
    }

    [Fact]
    public void AModuleNameTwoReferencesBothDeclare_IsTrulic2060()
    {
        LibAndApp();
        Write("Other/trulic.json", "{}");
        Write("Other/Money.trulic", Money);
        Write("App/trulic.json", """{ "references": ["../Lib", "../Other"] }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");

        Assert.Equal(1, exit);
        Assert.StartsWith(
            "ERR TRULIC2060: Module 'Lib.Money' is declared by the referenced projects 'Lib' and 'Other'. Module names must be unique across the projects a compile reads",
            ErrorLines(output), StringComparison.Ordinal);
    }

    [Fact]
    public void AReferenceIsAnalyzedWithItsOwnSettings_NotTheMembers()
    {
        LibAndApp(Money + Bigger);
        Write("App/trulic.json", """{ "references": ["../Lib"], "complexity": { "max": 1 }, "diagnostics": { "TRULIC3023": "error" } }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("TRULIC3023", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AReferenceWhoseOwnSettingsMakeAWarningAnError_IsTrulic4018()
    {
        LibAndApp(Money + Bigger);
        Write("Lib/trulic.json", """{ "complexity": { "max": 1 }, "diagnostics": { "TRULIC3023": "error" } }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");

        Assert.Equal(1, exit);
        Assert.StartsWith(
            "ERR TRULIC4018: The referenced project 'Lib' does not analyze clean (1 error(s)); the first is Money.trulic:22:1: TRULIC3023: Function 'Lib.Money.Bigger' has cyclomatic complexity 2",
            ErrorLines(output), StringComparison.Ordinal);
    }

    [Fact]
    public void TheMembersSettings_CannotLowerTrulic4018()
    {
        LibAndApp(Money.Replace("return Add(a, a)", "return Add(a, missing)", StringComparison.Ordinal));
        Write("App/trulic.json", """{ "references": ["../Lib"], "diagnostics": { "TRULIC4018": "none" } }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4006", output, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutTheReference_TheImportedModuleIsUnknown()
    {
        LibAndApp();
        Write("App/trulic.json", "{}");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");

        Assert.Equal(1, exit);
        Assert.Contains("Lib.Money", output, StringComparison.Ordinal);
    }

    private void Workspace(string projects = "\"App\", \"Lib\"")
    {
        Write("trulic.json", "{ \"projects\": [" + projects + "], \"docs\": { \"formats\": [\"markdown\", \"json\"] } }");
        LibAndApp();
    }

    private string Generated(string name) => Path.Combine(_root, "docs", "generated", name);

    [Fact]
    public void CompileInAWorkspaceFolder_CompilesEveryMemberInReferenceOrder_AndWritesOneMergedDocs()
    {
        Workspace();

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--docs-source", "links");

        Assert.True(exit == 0, output);
        var lib = output.IndexOf("Member Lib", StringComparison.Ordinal);
        var app = output.IndexOf("Member App", StringComparison.Ordinal);
        Assert.True(lib >= 0 && app > lib, output);
        Assert.Contains("Workspace build passed (2 member(s)).", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_root, "App", "docs")));
        Assert.False(Directory.Exists(Path.Combine(_root, "Lib", "docs")));
        Assert.True(File.Exists(Generated("App.Orders.md")), output);
        Assert.True(File.Exists(Generated("Lib.Money.md")), output);
        var json = File.ReadAllText(Generated("docs.json"));
        Assert.Contains("\"project\": \"App\"", json, StringComparison.Ordinal);
        Assert.Contains("\"project\": \"Lib\"", json, StringComparison.Ordinal);
        Assert.Contains("_Project: `App`_", File.ReadAllText(Generated("App.Orders.md")), StringComparison.Ordinal);
        Assert.Contains("[Source file](../../App/Orders.trulic)", File.ReadAllText(Generated("App.Orders.md")));
        Assert.Contains("[Source file](../../Lib/Money.trulic)", File.ReadAllText(Generated("Lib.Money.md")));
        // The edges between the members: App.Orders imports Lib.Money, and its Total calls Lib's Add.
        var money = System.Text.Json.Nodes.JsonNode.Parse(json)!["modules"]!.AsArray().Single(m => (string?)m!["name"] == "Lib.Money")!;
        Assert.Equal(["App.Orders"], money["usedBy"]!.AsArray().Select(n => (string?)n));
        var add = money["declarationLinks"]!.AsArray().Single(l => (string?)l!["target"]!["name"] == "Add")!;
        Assert.Contains(add["calledBy"]!.AsArray(), t => (string?)t!["module"] == "App.Orders" && (string?)t!["name"] == "Total");
    }

    [Fact]
    public void CompileInAProjectWithoutAWorkspace_WritesNoProjectField()
    {
        LibAndApp();
        Write("App/trulic.json", """{ "references": ["../Lib"], "docs": { "formats": ["markdown", "json"] } }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("\"project\"", File.ReadAllText(Path.Combine(_root, "App", "docs", "generated", "docs.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void AMemberThatFails_FailsTheWorkspaceBuild_AndTheOtherMembersStillRun()
    {
        Workspace();
        Write("App/Orders.trulic", Orders.Replace("== Amount(4)", "== Amount(5)", StringComparison.Ordinal));

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");

        Assert.Equal(1, exit);
        Assert.Contains("Member passed", output, StringComparison.Ordinal);
        Assert.Contains("Member failed", output, StringComparison.Ordinal);
        Assert.Contains("Workspace build failed (1 of 2 member(s) failed).", output, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoMembersThatDeclareOneModule_FailTheWorkspaceBuild_RefreshFailedDocs_AndWriteNoMergedMutationResults()
    {
        Write("trulic.json", """{ "projects": ["Lib", "Copy"] }""");
        Write("Lib/trulic.json", "{}");
        Write("Lib/Money.trulic", Money);
        Write("Copy/trulic.json", "{}");
        Write("Copy/Money.trulic", Money);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--report", "junit=out/junit.xml");

        Assert.Equal(1, exit);
        Assert.Contains(
            "TRULIC2060 Copy/Money.trulic(1,1): 'Lib/Money.trulic' and 'Copy/Money.trulic' both declare the module 'Lib.Money'.",
            ErrorLines(output).Replace('\\', '/'), StringComparison.Ordinal);
        var readme = File.ReadAllText(Generated("README.md"));
        Assert.Contains("Build failed", readme, StringComparison.Ordinal);
        Assert.Contains("TRULIC2060", readme, StringComparison.Ordinal);
        Assert.False(File.Exists(Generated("Lib.Money.md")));
        // Each member measured its own Lib.Money.Add; the workspace folder holds neither as the one it names.
        Assert.True(File.Exists(Path.Combine(_root, "Lib", ".trulic", "mutation-results.json")), output);
        Assert.Empty(MutationResults.Read(_root));
        var junit = File.ReadAllText(Path.Combine(_root, "out", "junit.xml"));
        Assert.Contains("workspace errors", junit, StringComparison.Ordinal);
        Assert.Contains("TRULIC2060", junit, StringComparison.Ordinal);
    }

    [Fact]
    public void ExcludingTheOnlyEmitterRemovesTheEventViewButKeepsTheUnion()
    {
        Write("trulic.json", """{ "projects": ["Lib", "Copy"] }""");
        Write("Lib/trulic.json", "{}");
        Write("Lib/Events.trulic", "module Events\nunion Notice { Sent, Lost }");
        Write("Lib/Sales.trulic", """
            module Sales
            import Events
            pure Send(): Integer {
              emit Notice.Sent
              return 1
              verify "sent" { () == 1 emits [Notice.Sent] }
            }
            """);
        Write("Copy/trulic.json", "{}");
        Write("Copy/Sales.trulic", "module Sales\ntype Amount: Integer");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC2060 Copy/Sales.trulic(1,1)", ErrorLines(output).Replace('\\', '/'), StringComparison.Ordinal);
        Assert.False(File.Exists(Generated("Sales.md")));
        Assert.False(File.Exists(Generated("EVENT-FLOW.md")));
        Assert.DoesNotContain("EVENT-FLOW.md", File.ReadAllText(Generated("Events.md")), StringComparison.Ordinal);
    }

    [Fact]
    public void AWorkspaceBuild_WritesOneSetOfReports_WithPathsFromTheWorkspace()
    {
        Workspace();

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(
            _root, "compile", "--report", "junit=out/junit.xml", "--report", "cobertura=out/coverage.xml");

        Assert.True(exit == 0, output);
        var junit = File.ReadAllText(Path.Combine(_root, "out", "junit.xml"));
        Assert.Contains("tests=\"3\"", junit, StringComparison.Ordinal);
        Assert.Contains("Money.trulic", junit, StringComparison.Ordinal);
        Assert.Contains("Orders.trulic", junit, StringComparison.Ordinal);
        var coverage = File.ReadAllText(Path.Combine(_root, "out", "coverage.xml"));
        Assert.Contains("filename=\"Lib/Money.trulic\"", coverage, StringComparison.Ordinal);
        Assert.Contains("filename=\"App/Orders.trulic\"", coverage, StringComparison.Ordinal);
    }

    [Fact]
    public void AMemberThatDoesNotCompile_WritesTheAbortReport_AndRefreshesFailedWorkspaceDocs()
    {
        Workspace();
        Write("Lib/Broken.trulic", "module Lib.Broken\n\npure F(: Integer\n");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--report", "junit=out/junit.xml");

        Assert.Equal(1, exit);
        Assert.Contains("Member aborted due to compilation errors.", output, StringComparison.Ordinal);
        Assert.Contains("compilation errors", File.ReadAllText(Path.Combine(_root, "out", "junit.xml")), StringComparison.Ordinal);
        var readme = File.ReadAllText(Generated("README.md"));
        Assert.Contains("Build failed", readme, StringComparison.Ordinal);
        Assert.Contains("Lib.Broken", readme, StringComparison.Ordinal);
        Assert.True(File.Exists(Generated("Lib.Money.md")));
        Assert.False(File.Exists(Generated("Lib.Broken.md")));
    }

    [Fact]
    public void CompileFixInAWorkspaceFolder_FixesEveryMember()
    {
        Workspace();
        Write("Lib/Money.trulic", Money.Replace("pure Add(a: Amount, b: Amount)", "pure Add(a:Amount,  b: Amount)", StringComparison.Ordinal));
        Write("App/Orders.trulic", Orders.Replace("pure Total(a: Amount, b: Amount)", "pure Total(a:Amount,  b: Amount)", StringComparison.Ordinal));

        var (exit, output) = CliCommandHarness.RunIn<CompileFixCommand>(_root, "fix");

        Assert.True(exit == 0, output);
        Assert.Contains("pure Add(a: Amount, b: Amount)", File.ReadAllText(Path.Combine(_root, "Lib", "Money.trulic")), StringComparison.Ordinal);
        Assert.Contains("pure Total(a: Amount, b: Amount)", File.ReadAllText(Path.Combine(_root, "App", "Orders.trulic")), StringComparison.Ordinal);
    }

    private const string Check = """
        module Lib.Check

        error Fault { Bad }

        private pure Guard(n: Integer): Integer rejects Fault
        {
          if (n == 2) { reject Fault.Bad }
          return n
        }

        pure Use(n: Integer): Integer rejects Fault
        {
          return Guard(n)

          verify "uses" {
            (1) == 1
            (2) rejects Fault.Bad
          }
        }
        """;

    private const string Pick = """
        module Other.Pick

        pure Bigger(a: Integer, b: Integer): Integer
        {
          if (a > b) {
            return a
          }
          return b

          verify "picks" {
            (1, 2) == 2
            (3, 2) == 3
          }
        }
        """;

    private static System.Text.Json.Nodes.JsonObject ModuleOf(string docsJson, string name) =>
        System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(docsJson))!["modules"]!.AsArray()
            .Single(m => (string?)m!["name"] == name)!.AsObject();

    [Fact]
    public void AWorkspacesDocs_ShowEachModuleAsItsMembersOwnCompileDoes()
    {
        Write("trulic.json", """{ "projects": ["Lib", "Other"], "docs": { "formats": ["markdown", "json"] } }""");
        Write("Lib/trulic.json", """{ "namespace_prefix": "Vendor" }""");
        Write("Lib/Money.trulic", Money + Bigger);
        Write("Lib/Check.trulic", Check);
        Write("Other/trulic.json", "{}");
        Write("Other/Pick.trulic", Pick);
        foreach (var member in new[] { "Lib", "Other" })
        {
            var (memberExit, memberOutput) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, member), "compile");
            Assert.True(memberExit == 0, memberOutput);
        }

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");

        Assert.True(exit == 0, output);
        foreach (var (member, module) in new[] { ("Lib", "Lib.Money"), ("Lib", "Lib.Check"), ("Other", "Other.Pick") })
        {
            var alone = ModuleOf(Path.Combine(_root, member, "docs", "generated", "docs.json"), module);
            var merged = ModuleOf(Generated("docs.json"), module);
            Assert.Equal(member, (string?)merged["project"]);
            merged.Remove("project");
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(alone, merged), $"{module}\n{alone}\n---\n{merged}");
        }
    }

    [Fact]
    public void AMembersDocFindings_FollowTheMembersOwnSettings()
    {
        Workspace();
        Write("Lib/trulic.json", """{ "trackers": { "ABC": "https://abc.example/{id}" } }""");
        Write("App/trulic.json", """{ "references": ["../Lib"], "diagnostics": { "TRULIC4007": "error" } }""");
        Write("App/Orders.trulic", Orders.Replace("verify \"adds\" {", "verify \"adds\" fulfills(\"ABC-1\") {", StringComparison.Ordinal));

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");

        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC4007 App/Orders.trulic", ErrorLines(output).Replace('\\', '/'), StringComparison.Ordinal);
    }

    [Fact]
    public void TwoMembersThatLinkOneTrackerTwoWays_FailTheWorkspaceBuild()
    {
        Workspace();
        Write("Lib/trulic.json", """{ "trackers": { "GH": "https://a.example/{id}" } }""");
        Write("App/trulic.json", """{ "references": ["../Lib"], "trackers": { "GH": "https://b.example/{id}" } }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--report", "junit=out/junit.xml");

        Assert.Equal(1, exit);
        Assert.Contains(
            "TRULIC4021 App/trulic.json: The members 'Lib' and 'App' link the tracker 'GH' to different URLs.",
            ErrorLines(output).Replace('\\', '/'), StringComparison.Ordinal);
        Assert.Contains("TRULIC4021", File.ReadAllText(Path.Combine(_root, "out", "junit.xml")), StringComparison.Ordinal);
        var readme = File.ReadAllText(Generated("README.md"));
        Assert.Contains("Build failed", readme, StringComparison.Ordinal);
        Assert.Contains("TRULIC4021", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void AMemberAndAProjectAnotherMemberReferences_CannotDeclareOneModule()
    {
        Write("ws/trulic.json", """{ "projects": ["App", "Other"] }""");
        Write("Ext/trulic.json", "{}");
        Write("Ext/Money.trulic", Money);
        Write("ws/App/trulic.json", """{ "references": ["../../Ext"] }""");
        Write("ws/App/Orders.trulic", Orders);
        Write("ws/Other/trulic.json", "{}");
        Write("ws/Other/Money.trulic", Money);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "ws"), "compile");

        Assert.Equal(1, exit);
        Assert.Contains(
            "ERR TRULIC2060 Other/Money.trulic(1,1): '../Ext/Money.trulic' and 'Other/Money.trulic' both declare the module 'Lib.Money'.",
            ErrorLines(output).Replace('\\', '/'), StringComparison.Ordinal);
        var readme = File.ReadAllText(Path.Combine(_root, "ws", "docs", "generated", "README.md"));
        Assert.Contains("Build failed", readme, StringComparison.Ordinal);
        Assert.Contains("TRULIC2060", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void AMemberReachedThroughAFolderLink_KeepsTheWorkspacesSettings()
    {
        Write("ws/trulic.json", """{ "projects": ["App", "Lib"], "namespace_prefix": "Acme", "docs": { "formats": ["json"] } }""");
        Write("ws/Lib/trulic.json", "{}");
        Write("ws/Lib/Money.trulic", Money);
        Write("ws/App/trulic.json", """{ "references": ["../../lib-link"] }""");
        Write("ws/App/Orders.trulic", Orders);
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_root, "lib-link"), Path.Combine(_root, "ws", "Lib"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows needs a privilege to create a link; the Linux and macOS runs pin the rule.
            return;
        }

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "ws"), "compile");

        Assert.True(exit == 0, output);
        var money = ModuleOf(Path.Combine(_root, "ws", "docs", "generated", "docs.json"), "Lib.Money");
        Assert.Equal("Acme.Lib.Money", (string?)money["emitNamespace"]);
    }

    [Fact]
    public void ATagAnotherMemberDeclares_PropagatesThroughThisMembersFunctions()
    {
        Write("trulic.json", """{ "projects": ["Lib", "App"], "docs": { "formats": ["json"] } }""");
        Write("Lib/trulic.json", "{}");
        Write("Lib/Tags.trulic", "module Lib.Tags\n\ntag Card propagates redacts\n");
        Write("App/trulic.json", """{ "references": ["../Lib"] }""");
        Write("App/Pay.trulic", """
            module App.Pay

            import Lib.Tags

            pure Mask(card: @Card String): String
            {
              return "****"

              verify "masks" {
                ("4111222233334444") == "****"
              }
            }
            """);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");

        Assert.True(exit == 0, output);
        var card = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Generated("docs.json")))!["tagGovernance"]!.AsArray()
            .Single(t => (string?)t!["name"] == "Card")!;
        Assert.Equal(["Lib.Tags"], card["declaredIn"]!.AsArray().Select(d => (string?)d!["module"]));
        Assert.Equal(["App.Pay.Mask"], card["propagatesThrough"]!.AsArray().Select(n => (string?)n));
    }

    [Theory]
    [InlineData("warning")]
    [InlineData("info")]
    [InlineData("none")]
    public void Workspace_KeepsRequiredRejectionsAndDropsOnlyTheSkippedMembersResults(string severity)
    {
        Write("trulic.json", $$"""{ "projects": ["Lib", "App"], "diagnostics": { "TRULIC3002": "{{severity}}" } }""");
        Write("Lib/trulic.json", "{}");
        Write("Lib/Money.trulic", Money);
        Write("App/trulic.json", "{}");
        const string source = """
            module App.Shipping
            error Fault { Negative }
            pure Fee(n: Integer): Integer
              rejects Fault
            {
              if (n < 0) { reject Fault.Negative }
              return 5

              verify "rates" {
                (0) == 5
                (-1) rejects Fault.Negative
              }
            }
            """;
        Write("App/Fee.trulic", source);
        var passing = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(passing.ExitCode == 0, passing.Output);
        var current = MutationResults.Read(_root).Keys.Order().ToArray();
        Assert.Contains("App.Shipping.Fee", current);
        Write("App/Fee.trulic", source.Replace("(-1) rejects Fault.Negative", "", StringComparison.Ordinal));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.Equal(1, exit);
        Assert.Contains("WRN TRULIC4006: Diagnostic 'TRULIC3002'", output, StringComparison.Ordinal);
        Assert.Equal("ERR TRULIC3002 App/Fee.trulic(3,1): Rejection 'Negative' is used in function 'Fee' but has no verification",
            ErrorLines(output).Replace('\\', '/').TrimEnd());
        Assert.True(MutationResults.TryRead(_root, out var failed));
        Assert.Equal(["App"], failed.SkippedProjects ?? []);
        Assert.Equal(current.Where(k => k.StartsWith("Lib.", StringComparison.Ordinal)), failed.Declarations.Keys.Order());
        Assert.Empty(MutationResults.Read(Path.Combine(_root, "App")));
        Write("App/Fee.trulic", source);
        Assert.Equal(0, CliCommandHarness.RunIn<CompileCommand>(_root, "compile").ExitCode);
        Assert.Equal(current, MutationResults.Read(_root).Keys.Order());
    }

    [Fact]
    public void AWorkspaceBuild_WritesEveryMembersMutationResults_InTheWorkspaceFolder()
    {
        Workspace();

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");

        Assert.True(exit == 0, output);
        var results = File.ReadAllText(Path.Combine(_root, ".trulic", "mutation-results.json"));
        Assert.Contains("\"Lib.Money.Add\"", results, StringComparison.Ordinal);
        Assert.Contains("\"App.Orders.Total\"", results, StringComparison.Ordinal);
    }
}
