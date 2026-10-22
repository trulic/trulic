using System;
using System.IO;
using System.Security.Cryptography;
using Trulic.Cli.Docs;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The Mermaid the docs page inlines is the file <c>VERSION</c> pins (#922):
/// a replaced or hand-edited <c>mermaid.min.js</c> fails here until
/// <c>eng/update-mermaid.sh</c> records it.
/// </summary>
public class MermaidScriptTests
{
    [Fact]
    public void TheEmbeddedScript_HasTheSha256_ItsVersionFileRecords()
    {
        Assert.Equal(
            MermaidScript.Version["sha256"],
            Convert.ToHexStringLower(SHA256.HashData(MermaidScript.Raw)));
    }

    [Fact]
    public void TheVersionFile_NamesTheVersion_AndTheHash_AndNothingElse()
    {
        Assert.Equal(["sha256", "version"], MermaidScript.Version.Keys.Order(StringComparer.Ordinal));
        Assert.Matches(@"^\d+\.\d+\.\d+$", MermaidScript.Version["version"]);
    }

    [Fact]
    public void TheEmbeddedScript_IsTheCommittedFile()
    {
        var committed = File.ReadAllBytes(Path.Combine(RepoRoot(), "src", "Trulic.Cli", "Docs", "Mermaid", "mermaid.min.js"));

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(committed)), Convert.ToHexStringLower(SHA256.HashData(MermaidScript.Raw)));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "THIRD-PARTY-NOTICES.md")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("no repo root above " + AppContext.BaseDirectory);
    }
}
