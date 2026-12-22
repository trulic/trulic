using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// End-to-end tests for folder-derived module names (ADR-0014): the
/// <c>module_names</c> <c>trulic.json</c> section that composes a module's
/// identity from <c>prefix</c> + folder segments (relative to <c>root</c>) +
/// the declared leaf. Exercised through the real CLI (parse → derive → analyse
/// → render) so the derived name is observed in the rendered docs and the
/// diagnostics exactly as a project would see it.
/// </summary>
[Collection("CliConsole")]
public sealed class ModuleNamesFolderModeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-modnames-").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static readonly string LeafModule = string.Join("\n",
        "module Orders",
        "",
        "pure Total(n: Integer): Integer",
        "{",
        "  return n;",
        "",
        "  verify \"identity\" {",
        "    (1) == 1",
        "  }",
        "}",
        "");

    private void WriteFile(string relativePath, string content)
    {
        var full = Path.Combine(_dir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private string DocsPage(string moduleName) =>
        Path.Combine(_dir, "docs", "generated", moduleName + ".md");

    [Theory]
    [InlineData("Flow", true)]
    [InlineData("Other", false)]
    public void FolderMode_ReservesOnlyTheGeneratedFlowType(string leaf, bool collision)
    {
        WriteFile("trulic.json", """{ "module_names": { "mode": "folders", "root": "domain" } }""");
        WriteFile("domain/A.trulic", """
            module A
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
            """);
        WriteFile($"domain/A/__Trulic/{leaf}.trulic", $"module {leaf}\nshape Item {{ V: Integer }}");
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");
        Assert.Equal(collision ? 1 : 0, exit);
        Assert.DoesNotContain("TRULIC0001", output);
        if (collision)
        {
            Assert.Contains("TRULIC2194", output);
            Assert.Contains("A.__Trulic.Flow", output);
        }
    }

    [Fact]
    public void FolderMode_DerivesCompositionalFqn_IntoTheModuleName()
    {
        WriteFile("trulic.json",
            """{ "module_names": { "mode": "folders", "root": "domain", "prefix": "Acme" } }""");
        WriteFile(Path.Combine("domain", "billing", "Orders.trulic"), LeafModule);

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");

        Assert.Equal(0, exit);
        // prefix (Acme) + folder segments (billing, verbatim) + leaf (Orders).
        Assert.StartsWith("# Module: Acme.billing.Orders\n", File.ReadAllText(DocsPage("Acme.billing.Orders")), StringComparison.Ordinal);
    }

    [Fact]
    public void DeclaredMode_IsDefault_UsesDeclaredNameVerbatim()
    {
        WriteFile("trulic.json", "{}");
        WriteFile(Path.Combine("billing", "Orders.trulic"),
            "module Sales.Orders\n\npure Total(n: Integer): Integer\n{\n  return n\n\n  verify \"identity\" {\n    (1) == 1\n  }\n}\n");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");

        Assert.Equal(0, exit);
        // Folder path is ignored in declared mode; the declared name wins.
        Assert.True(File.Exists(DocsPage("Sales.Orders")));
        Assert.Equal(
            new[] { "README.md", "Sales.Orders.md" },
            Directory.GetFiles(Path.Combine(_dir, "docs", "generated"), "*.md")
                .Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void FolderMode_HoldsWhenTheBuildStartsBelowTheRoot()
    {
        // The build starts in domain/ and walks up to the trulic.json above
        // it (#922). Folder mode reads paths relative to that root, not to the
        // start folder, so the file outside `root` is still refused.
        WriteFile("trulic.json",
            """{ "module_names": { "mode": "folders", "root": "domain" } }""");
        WriteFile(Path.Combine("domain", "Orders.trulic"), LeafModule);
        WriteFile("Stray.trulic", "module Stray\n");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_dir, "domain"), "compile");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC2071", output, StringComparison.Ordinal);
    }

    [Fact]
    public void FolderMode_FileOutsideRoot_IsHardError()
    {
        WriteFile("trulic.json",
            """{ "module_names": { "mode": "folders", "root": "domain" } }""");
        // Under root — fine.
        WriteFile(Path.Combine("domain", "Orders.trulic"), LeafModule);
        // Outside root — hard error.
        WriteFile("Stray.trulic", "module Stray\n");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC2071", output, StringComparison.Ordinal);
    }

    [Fact]
    public void FolderMode_UnmappableFolderSegment_IsHardError()
    {
        WriteFile("trulic.json",
            """{ "module_names": { "mode": "folders", "root": "domain" } }""");
        // A folder segment beginning with a digit is not a legal identifier.
        WriteFile(Path.Combine("domain", "9bad", "Orders.trulic"), LeafModule);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC2072", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Billing", "billing")]
    [InlineData("billing-tools", "billing_tools")]
    public void FolderMode_SiblingFolderCollisions_FollowTheFilesystem(string first, string second)
    {
        WriteFile("trulic.json",
            """{ "module_names": { "mode": "folders", "root": "domain" } }""");
        WriteFile(Path.Combine("domain", first, "Orders.trulic"), LeafModule);
        var distinctDirectories = !Directory.Exists(Path.Combine(_dir, "domain", second));
        WriteFile(Path.Combine("domain", second, "Refunds.trulic"),
            "module Refunds\n\npure Total(n: Integer): Integer\n{\n  return n\n\n  verify \"identity\" {\n    (1) == 1\n  }\n}\n");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");

        var domain = Path.Combine(_dir, "domain");
        Assert.Equal(distinctDirectories ? 2 : 1, Directory.GetDirectories(domain).Length);
        Assert.Equal(new[] { "Orders.trulic", "Refunds.trulic" },
            Directory.GetFiles(domain, "*.trulic", SearchOption.AllDirectories)
                .Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(distinctDirectories ? 1 : 0, exit);
        if (distinctDirectories)
            Assert.Contains("TRULIC2073", output, StringComparison.Ordinal);
        else
            Assert.DoesNotContain("TRULIC2073", output, StringComparison.Ordinal);
    }

    [Fact]
    public void FolderMode_FilenameLeafMismatch_IsAdvisoryLint_NotError()
    {
        WriteFile("trulic.json",
            """{ "module_names": { "mode": "folders", "root": "domain" } }""");
        // Filename stem 'invoice' does not match the declared leaf 'Orders'.
        WriteFile(Path.Combine("domain", "invoice.trulic"), LeafModule);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");

        // A lint (warning), so the build still passes.
        Assert.Equal(0, exit);
        Assert.Contains("TRULIC6005", output, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidModuleNamesConfig_IsHardError()
    {
        WriteFile("trulic.json",
            """{ "module_names": { "mode": "sideways" } }""");
        WriteFile("Orders.trulic", LeafModule);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile");

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4009", output, StringComparison.Ordinal);
    }
}
