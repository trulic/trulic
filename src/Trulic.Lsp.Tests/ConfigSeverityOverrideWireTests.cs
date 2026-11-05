using System.IO;
using Trulic.Compiler.Config;
using LspSeverity = OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity;

namespace Trulic.Lsp.Tests;

/// <summary>
/// <c>trulic.json</c> severity overrides reach the editor as they reach
/// <c>trulic compile</c> (retires the #979 turnstile pin): the publish payload,
/// <c>TrulicLanguageServer.BuildMergedDiagnostics</c>, runs every channel's
/// diagnostics through the loader's <c>TryApplyOverride</c>, so a silenced
/// code is not underlined and a lowered one is shown at the severity the
/// project gave it.
///
/// <para>The assertions are taken on that method because it is the whole
/// payload: the only thing between it and the client is the facade call that
/// hands the list to <c>PublishDiagnostics</c>. The paired assertion, the
/// same document with no config, publishes the code at Error, so its absence
/// means the override arrived, not that the code stopped being raised. The
/// coordinator's channels are pinned by
/// <c>DeadOutcomeLiveTests.DeadElse_LoweredInTrulicJson_IsPublishedAtTheLoweredSeverity</c>.</para>
/// </summary>
public class ConfigSeverityOverrideWireTests
{
    private const string Source = """
        module Audit.Silenced

        pure Double(n: Integer): Integer
        {
          return n * 2;
        }
        """;

    [Theory]
    [InlineData(null, LspSeverity.Warning)]
    [InlineData("warning", LspSeverity.Warning)]
    [InlineData("error", LspSeverity.Error)]
    [InlineData("info", LspSeverity.Information)]
    [InlineData("none", null)]
    public void ComplexityCeiling_ReachesThePublishedPayload(string? severity, LspSeverity? expected)
    {
        var config = "{\"complexity\":{\"max\":1}" + (severity is null ? "" : ",\"diagnostics\":{\"TRULIC3023\":\"" + severity + "\"}") + "}";
        var source = """
            module Audit.Metrics
            pure Pick(b: Boolean): Integer
              verify "both" { (true) == 1
                (false) == 0 }
            { return if (b) { 1 } else { 0 }; }
            """;
        Assert.Equal(expected is null ? [] : new List<(string, LspSeverity, int)> { ("TRULIC3023", expected.Value, 1) }, Published(config, source));
    }

    [Fact]
    public void SilencedCode_IsLeftOutOfThePublishedSet_AsTheLoaderLeavesItOut()
    {
        Assert.Equal(
            [(DiagnosticCodes.MissingHappyPathVerification, LspSeverity.Error, 2)],
            Published(config: null));
        Assert.Empty(Published("""{ "diagnostics": { "TRULIC3001": "none" } }"""));
    }

    [Fact]
    public void LoweredCode_IsPublishedAtTheSeverityTheProjectGaveIt()
    {
        Assert.Equal(
            [(DiagnosticCodes.MissingHappyPathVerification, LspSeverity.Warning, 2)],
            Published("""{ "diagnostics": { "TRULIC3001": "warning" } }"""));
    }

    [Theory]
    [InlineData("info", LspSeverity.Information)]
    [InlineData("error", LspSeverity.Error)]
    public void RowLabelAdvisory_IsPublishedAtTheConfiguredSeverity(
        string configured, LspSeverity expected)
    {
        Assert.Equal(expected, PublishedRowLabel(configured).Single().Item2);
    }

    [Fact]
    public void SilencedRowLabelAdvisory_IsNotPublished()
    {
        Assert.Empty(PublishedRowLabel("none"));
    }

    private static List<(string, LspSeverity, int)> PublishedRowLabel(string severity)
    {
        const string source = """
            module Audit.RowLabels

            pure Sum(left: Integer, right: Integer): Integer
              verify "row" { (1, 2) == 3 }
            {
              return left + right;
            }
            """;
        return Published($$"""{ "diagnostics": { "TRULIC6006": "{{severity}}" } }""", source);
    }

    /// <summary>The published set of <see cref="Source"/>, as (code,
    /// severity, line), with <paramref name="config"/> as its project's
    /// <c>trulic.json</c>, loaded by the loader the CLI uses.</summary>
    private static List<(string, LspSeverity, int)> Published(string? config, string source = Source)
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-lsp-severity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new TrulicWorkspace();
            if (config is not null)
            {
                File.WriteAllText(Path.Combine(root, "trulic.json"), config);
                var (loaded, loaderDiagnostics) = TrulicProjectConfigLoader.Load(TrulicProjectConfigLoader.FindConfigFile(root)!);
                Assert.Empty(loaderDiagnostics);
                workspace.ProjectConfig = loaded;
            }
            var path = Path.Combine(root, "Silenced.trulic");
            File.WriteAllText(path, source);
            var uri = TrulicWorkspace.PathToUri(path);
            workspace.OpenDocument(uri, source);

            // No coordinator: this document has no live verification run, so
            // the workspace's own diagnostics are the set.
            return [.. TrulicLanguageServer.BuildMergedDiagnostics(workspace, null, uri)
                .Select(d => (d.Code!.Value.String!, d.Severity!.Value, d.Range.Start.Line))];
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }
}
