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
/// → emit) so the derived name is observed in emitted namespaces and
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
        "  verify \"identity\" {",
        "    (1) == 1",
        "  }",
        "{",
        "  return n;",
        "}",
        "");

    private void WriteFile(string relativePath, string content)
    {
        var full = Path.Combine(_dir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    [Fact]
    public void FolderMode_DerivesCompositionalFqn_IntoEmitNamespace()
    {
        WriteFile("trulic.json",
            """{ "module_names": { "mode": "folders", "root": "domain", "prefix": "Acme" } }""");
        WriteFile(Path.Combine("domain", "billing", "Orders.trulic"), LeafModule);

        var output = Path.Combine(_dir, "gen");
        var (exit, _) = CliCommandHarness.Run<CompileEmitCommand>(
            "emit", "--input", _dir, "--output", output);

        Assert.Equal(0, exit);
        // prefix (Acme) + folder segments (billing, verbatim) + leaf (Orders).
        var functions = File.ReadAllText(Path.Combine(output, "OrdersFunctions.g.cs"));
        Assert.Contains("namespace Acme.billing.Orders;", functions, StringComparison.Ordinal);
    }

    [Fact]
    public void DeclaredMode_IsDefault_UsesDeclaredNameVerbatim()
    {
        WriteFile("trulic.json", "{}");
        WriteFile(Path.Combine("billing", "Orders.trulic"),
            "module Sales.Orders\n\npure Total(n: Integer): Integer\n  verify \"identity\" {\n    (1) == 1\n  }\n{\n  return n;\n}\n");

        var output = Path.Combine(_dir, "gen");
        var (exit, _) = CliCommandHarness.Run<CompileEmitCommand>(
            "emit", "--input", _dir, "--output", output);

        Assert.Equal(0, exit);
        var functions = File.ReadAllText(Path.Combine(output, "OrdersFunctions.g.cs"));
        // Folder path is ignored in declared mode; the declared name wins.
        Assert.Contains("namespace Sales.Orders;", functions, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("check")]
    [InlineData("emit")]
    [InlineData("docs")]
    [InlineData("mutate")]
    public void FolderMode_HoldsUnderABareConfigFileName(string verb)
    {
        // `--config trulic.json` from the config's own directory has no
        // directory part. An empty config directory turns folder mode off, so
        // the file outside `root` passed where the discovered config refuses
        // it. Each command derives the directory itself, so each is run.
        WriteFile("trulic.json",
            """{ "module_names": { "mode": "folders", "root": "domain" } }""");
        WriteFile(Path.Combine("domain", "Orders.trulic"), LeafModule);
        WriteFile("Stray.trulic", "module Stray\n");

        var previousCwd = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_dir);
        int exit;
        string output;
        try
        {
            (exit, output) = verb switch
            {
                "check" => CliCommandHarness.Run<CompileCheckCommand>("check", "--input", ".", "--config", "trulic.json"),
                "emit" => CliCommandHarness.Run<CompileEmitCommand>("emit", "--input", ".", "--output", "gen", "--config", "trulic.json"),
                "docs" => CliCommandHarness.Run<CompileDocsCommand>("docs", "--input", ".", "--output", "out", "--config", "trulic.json"),
                "mutate" => CliCommandHarness.Run<CompileMutateCommand>("mutate", "--input", ".", "--config", "trulic.json"),
                _ => throw new ArgumentOutOfRangeException(nameof(verb), verb, "unmapped verb"),
            };
        }
        finally
        {
            Directory.SetCurrentDirectory(previousCwd);
        }

        // `compile mutate` reports an aborted analysis as 2 (MutateExitCode).
        Assert.Equal(verb == "mutate" ? 2 : 1, exit);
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

        var (exit, output) = CliCommandHarness.Run<CompileCheckCommand>("check", "--input", _dir);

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

        var (exit, output) = CliCommandHarness.Run<CompileCheckCommand>("check", "--input", _dir);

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
            "module Refunds\n\npure Total(n: Integer): Integer\n  verify \"identity\" {\n    (1) == 1\n  }\n{\n  return n;\n}\n");

        var (exit, output) = CliCommandHarness.Run<CompileCheckCommand>("check", "--input", _dir);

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

        var (exit, output) = CliCommandHarness.Run<CompileCheckCommand>("check", "--input", _dir);

        // A lint (warning), so the check still passes.
        Assert.Equal(0, exit);
        Assert.Contains("TRULIC6005", output, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidModuleNamesConfig_IsHardError()
    {
        WriteFile("trulic.json",
            """{ "module_names": { "mode": "sideways" } }""");
        WriteFile("Orders.trulic", LeafModule);

        var (exit, output) = CliCommandHarness.Run<CompileCheckCommand>("check", "--input", _dir);

        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4009", output, StringComparison.Ordinal);
    }
}
