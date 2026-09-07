using System.IO;
using Trulic.Compiler.Config;

namespace Trulic.Lsp.Tests;

/// <summary>
/// Turnstile pin for #979: <c>trulic.json</c> severity overrides do not reach
/// the editor. <c>compile check</c> runs the loader's <c>ApplyOverrides</c>
/// over its diagnostics; nothing in <c>src/Trulic.Lsp</c> calls it, so a
/// project that has silenced a code still sees it underlined.
///
/// <para>The assertion is taken on
/// <c>TrulicLanguageServer.BuildMergedDiagnostics</c>, which is the whole
/// publish payload — the only thing between it and the client is the facade
/// call that hands the list to <c>PublishDiagnostics</c>. That matters for
/// retirement: it is also the seam a fix would apply the overrides at, so
/// applying them there turns this pin red, which reading the workspace and
/// converting one diagnostic by hand would not.</para>
///
/// <para>The paired assertion is what makes a green run mean something: the
/// same config, applied through the loader the CLI uses, DROPS the
/// diagnostic. So a silent publish here would mean the override arrived, not
/// that the code stopped being raised. Retire by asserting the published set
/// no longer carries the code.</para>
/// </summary>
public class ConfigSeverityOverrideWireTests
{
    [Fact]
    public void SilencedCode_StillReachesThePublishedSet_ThoughTheLoaderWouldDropIt()
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-lsp-severity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(
                Path.Combine(root, "trulic.json"),
                """{ "diagnostics": { "TRULIC3001": "none" } }""");

            var source = """
                module Audit.Silenced

                pure Double(n: Integer): Integer
                {
                  return n * 2;
                }
                """;
            var path = Path.Combine(root, "Silenced.trulic");
            File.WriteAllText(path, source);

            var configPath = TrulicProjectConfigLoader.FindConfigFile(root);
            var (config, loaderDiagnostics) = TrulicProjectConfigLoader.Load(configPath!);
            Assert.Empty(loaderDiagnostics);
            Assert.True(config.Diagnostics.ContainsKey(DiagnosticCodes.MissingHappyPathVerification));

            var workspace = new TrulicWorkspace();
            workspace.ProjectConfig = config;
            var uri = TrulicWorkspace.PathToUri(path);
            workspace.OpenDocument(uri, source);

            // The payload the server publishes, built by the same method the
            // publish path calls. No coordinator: this document has no live
            // verification run, so the workspace's own diagnostics are the set.
            var published = TrulicLanguageServer.BuildMergedDiagnostics(workspace, null, uri);
            var silenced = Assert.Single(
                published, d => d.Code!.Value.String == DiagnosticCodes.MissingHappyPathVerification);
            Assert.Equal(
                OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error,
                silenced.Severity);

            // The override the editor ignored is real: the loader the CLI runs
            // over the same diagnostics with the same config removes it.
            var afterOverride = TrulicProjectConfigLoader.ApplyOverrides(
                workspace.GetDiagnostics(uri), config);
            Assert.DoesNotContain(
                afterOverride, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }
}
