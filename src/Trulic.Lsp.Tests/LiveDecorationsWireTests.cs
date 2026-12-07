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
/// <para>The exact payload captures a second mismatch from #979. The state
/// travels as the enum's number while the extension groups decorations by its
/// name.</para>
///
/// <para>The serializer is constructed here rather than taken from
/// <see cref="LspSerializer.Instance"/>. That singleton is process-global, and
/// two classes reaching it at once get PascalCase out of it under contention —
/// the shape the extension reads, so the failure reads as the defect being
/// fixed. The server does not resolve it from its container either.
/// <see cref="LspWireProvenanceTests"/> is what makes a locally constructed
/// serializer honest: it takes this notification off a real server's output and
/// asserts this configuration answers byte-for-byte what the server's does, and
/// it states the two bounds on that.</para>
/// </summary>
[Collection(LspWireGroup.Name)]
public class LiveDecorationsWireTests
{
    [Fact]
    public void LiveDecorationsParams_SerialisesEveryFieldInCamelCase_WhichTheExtensionDoesNotRead()
    {
        var payload = new LiveDecorationsParams(
            "file:///ws/A.trulic",
            [new LiveDecoration("One_one", "file:///ws/A.trulic", "Probe.One", 4, 18, LiveDecorationState.Verified)]);

        var json = new LspSerializer().SerializeObject(payload);

        Assert.Equal(
            """
            {"uri":"file:///ws/A.trulic","decorations":[{"entryName":"One_one","sourceFile":"file:///ws/A.trulic","targetFunction":"Probe.One","line":4,"column":18,"state":2,"shortMessage":null,"expected":null,"actual":null,"trace":null}]}
            """.Trim(),
            json);
    }
}
