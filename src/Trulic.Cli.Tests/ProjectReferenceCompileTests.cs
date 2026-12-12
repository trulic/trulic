using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// <c>trulic compile</c> in a project with <c>references</c> (ADR-0050): the referenced project's modules resolve
/// the imports, and the build reports, measures and documents only the project it runs in.
/// </summary>
[Collection("CliConsole")]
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

    private const string Money = """
        module Lib.Money

        type Amount: Integer

        pure Add(a: Amount, b: Amount): Amount
          verify "adds" {
            (Amount(1), Amount(2)) == Amount(3)
          }
        {
          return Amount(a.Value + b.Value);
        }

        pure Double(a: Amount): Amount
          verify "doubles" {
            (Amount(2)) == Amount(4)
          }
        {
          return Add(a, a);
        }
        """;

    private const string Orders = """
        module App.Orders

        import Lib.Money

        pure Total(a: Amount, b: Amount): Amount
          verify "adds" {
            (Amount(1), Amount(2)) == Amount(3)
          }
        {
          return Add(a, b);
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
        LibAndApp(Money.Replace("  return Amount(a.Value + b.Value);", "return Amount(a.Value + b.Value);", StringComparison.Ordinal));
        var money = File.ReadAllText(Path.Combine(_root, "Lib", "Money.trulic"));

        var (exit, output) = CliCommandHarness.RunIn<CompileFixCommand>(Path.Combine(_root, "App"), "fix");

        Assert.True(exit == 0, output);
        Assert.Equal("  fixed Orders.trulic (2 fix(es))\nFixed 1 of 1 file(s).\n", output);
        Assert.Equal(money, File.ReadAllText(Path.Combine(_root, "Lib", "Money.trulic")));
    }

    [Fact]
    public void AReferenceThatDoesNotAnalyze_IsOneTrulic4018_AndItsOwnErrorsStayItsOwn()
    {
        LibAndApp(Money.Replace("return Add(a, a);", "return Add(a, missing);", StringComparison.Ordinal));

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "App"), "compile");

        Assert.Equal(1, exit);
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var reported = Assert.Single(lines, line => line.Contains(" ERR ", StringComparison.Ordinal));
        Assert.Equal(
            "  ERR TRULIC4018: The referenced project 'Lib' does not analyze clean (1 error(s)); the first is Money.trulic:18:17: TRULIC2002: Value 'missing' is not defined",
            reported.TrimEnd());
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

    [Fact]
    public void CompileInAWorkspaceFolder_NamesTheWorkspace()
    {
        Write("trulic.json", """{ "projects": ["Lib", "App"] }""");
        LibAndApp();

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");

        Assert.Equal(1, exit);
        Assert.Equal(
            $"Error: {Path.Combine(_root, "trulic.json")} is a workspace. Run the command in the folder of one of its members.",
            string.Join(" ", output.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim())));
    }
}
