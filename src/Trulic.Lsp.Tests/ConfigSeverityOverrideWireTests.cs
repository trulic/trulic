using System.IO;
using Trulic.Compiler.Config;
using Trulic.Lsp.Handlers;

namespace Trulic.Lsp.Tests;

/// <summary>
/// Turnstile pin for #979: <c>trulic.json</c> severity overrides do not reach
/// the editor. <c>compile check</c> runs the loader's <c>ApplyOverrides</c>
/// over its diagnostics; nothing in <c>src/Trulic.Lsp</c> calls it, so a
/// project that has silenced a code still sees it underlined.
///
/// <para>The pin is taken at the WORKSPACE level rather than at the publish
/// notification: the server's publish path is framework glue over
/// <c>TrulicWorkspace.GetDiagnostics</c> and
/// <c>DiagnosticsPublisher.ConvertDiagnostics</c>, and no in-memory harness
/// in this project drives the notification itself. Both halves are asserted
/// here — the workspace still carries the diagnostic, and the conversion the
/// server would apply to it publishes an error — so the seam is measured
/// end to end apart from the transport.</para>
///
/// <para>The paired assertion is what makes a green run mean something: the
/// same config, applied through the loader the CLI uses, DROPS the
/// diagnostic. So a silent workspace here would mean the override arrived,
/// not that the code stopped being raised. Retire by asserting the workspace
/// drops it too.</para>
/// </summary>
public class ConfigSeverityOverrideWireTests
{
    [Fact]
    public void SilencedCode_StillReachesTheEditor_ThoughTheLoaderWouldDropIt()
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

            var editor = workspace.GetDiagnostics(uri);
            var raised = Assert.Single(
                editor, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);

            // The override the editor ignored is real: the loader the CLI runs
            // over the same diagnostics with the same config removes it.
            var afterOverride = TrulicProjectConfigLoader.ApplyOverrides(editor, config);
            Assert.DoesNotContain(
                afterOverride, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);

            var published = DiagnosticsPublisher.ConvertDiagnostics([raised]);
            Assert.Equal(
                OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error,
                Assert.Single(published).Severity);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
