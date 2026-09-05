using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Serialization;
using Trulic.Lsp.Verification;

namespace Trulic.Lsp.Tests;

/// <summary>
/// The one test that crosses the serializer. Every other live-decoration
/// test hands a typed <see cref="LiveDecorationsParams"/> to a recording
/// publisher, and the extension's tests hand-build the object they expect,
/// so nothing pinned what the WIRE carries. OmniSharp's serializer camel-cases
/// property names; <c>vscode-extension/src/extension.ts</c> reads
/// <c>params.Uri</c>, <c>row.Line</c> and <c>row.State</c>.
///
/// <para>Turnstile pin for #979: asserts the current wire shape. Retire by
/// asserting the names the extension reads, or by changing the extension
/// and asserting the names below as the contract.</para>
/// </summary>
public class LiveDecorationsWireTests
{
    [Fact]
    public void LiveDecorationsParams_SerialisesWithCamelCaseNames_WhichTheExtensionDoesNotRead()
    {
        var payload = new LiveDecorationsParams(
            "file:///ws/A.trulic",
            [new LiveDecoration("One_one", "file:///ws/A.trulic", "Probe.One", 4, 18, LiveDecorationState.Verified)]);

        var json = LspSerializer.Instance.SerializeObject(payload);

        Assert.Contains("\"uri\":", json, StringComparison.Ordinal);
        Assert.Contains("\"decorations\":", json, StringComparison.Ordinal);
        Assert.Contains("\"line\":", json, StringComparison.Ordinal);
        Assert.Contains("\"state\":", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Uri\":", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Line\":", json, StringComparison.Ordinal);
    }
}
