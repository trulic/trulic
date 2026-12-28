using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Trulic.Compiler.Diagnostics;
using Trulic.Testing;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class ExplainCommandTests
{
    private static string Doc(params string[] path) =>
        File.ReadAllText(Path.Combine([GoldenFile.RepoRoot(), "docs", .. path])).ReplaceLineEndings("\n");

    [Theory]
    [InlineData("TRULIC3020")]
    [InlineData("trulic3020")]
    [InlineData("TRULIC3017")]
    public void ACodeWithAnExplanation_PrintsTheWholeText(string code)
    {
        var (exit, output) = CliCommandHarness.Run<ExplainCommand>("explain", code);

        Assert.Equal(0, exit);
        Assert.Equal(
            Doc("explanations", code.ToUpperInvariant() + ".md")
                .Replace($"```trulic fails {code.ToUpperInvariant()}\n", "```trulic\n", StringComparison.Ordinal)
                .Replace("```trulic emit\n", "```trulic\n", StringComparison.Ordinal),
            output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ACodeWithoutAnExplanation_SaysSoAndNamesIt()
    {
        var (exit, output) = CliCommandHarness.Run<ExplainCommand>("explain", "TRULIC2001");

        Assert.Equal(0, exit);
        Assert.Equal(
            $"""
            TRULIC2001 ({nameof(DiagnosticCodes.UndefinedType)}) has no explanation yet. The diagnostic message and its help line say what to change.
            All codes: {DiagnosticLinks.For("TRULIC2001")}

            """.ReplaceLineEndings("\n"),
            output.ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("TRULIC9999")]
    [InlineData("[3020]")]
    public void AnUnknownCode_IsAnError(string code)
    {
        var (exit, output) = CliCommandHarness.Run<ExplainCommand>("explain", code);

        Assert.Equal(1, exit);
        Assert.Equal($"Error: {code} is not a diagnostic code of Trulic {TrulicVersion.Current}.\n", output.ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("TRULIC3020", "0.5.0", "https://github.com/trulic/trulic/blob/v0.5.0/docs/explanations/TRULIC3020.md")]
    [InlineData("TRULIC3020", "0.5.0-alpha.0.57", "https://github.com/trulic/trulic/blob/main/docs/explanations/TRULIC3020.md")]
    [InlineData("TRULIC2001", "0.5.0", "https://github.com/trulic/trulic/blob/v0.5.0/docs/diagnostic-codes.md#trulic2001")]
    [InlineData("TRULIC2001", "0.0.0", "https://github.com/trulic/trulic/blob/main/docs/diagnostic-codes.md#trulic2001")]
    public void ALink_GoesToTheDocumentationOfItsRelease(string code, string version, string expected) =>
        Assert.Equal(expected, DiagnosticLinks.For(code, version).AbsoluteUri);

    [Fact]
    public void EveryCode_HasALinkThatResolves()
    {
        var reference = Doc("diagnostic-codes.md");
        var codes = typeof(DiagnosticCodes).GetFields().Select(field => (string)field.GetRawConstantValue()!).ToList();
        Assert.Contains(DiagnosticCodes.UnprovenLanding, codes);

        Assert.All(codes, code =>
        {
            var link = DiagnosticLinks.For(code, "0.5.0");
            var path = link.AbsolutePath["/trulic/trulic/blob/v0.5.0/".Length..];
            Assert.True(File.Exists(Path.Combine(GoldenFile.RepoRoot(), path)), link.AbsoluteUri);
            if (link.Fragment.Length > 0)
                Assert.Contains($"<a id=\"{link.Fragment[1..]}\"></a>", reference, StringComparison.Ordinal);
        });
    }
}
