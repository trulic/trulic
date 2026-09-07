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
/// <para>Turnstile pin for #979, and it pins the WHOLE payload rather than a
/// handful of names: a substring check sees a casing change and misses a
/// field the client needs being renamed or dropped, which the plan's Phase 5
/// could do while this stayed green. Pinning all of it also records a second
/// mismatch the name checks did not reach — the state travels as the enum's
/// number while the extension keys its decoration groups by the state's
/// name.</para>
///
/// <para>The serializer is constructed here rather than taken from
/// <see cref="LspSerializer.Instance"/>. The singleton is process-global, two
/// wire classes racing its lazy configuration occasionally got PascalCase out
/// of it — the shape the extension reads, so the red read as "the mismatch is
/// fixed" — and the server never uses it anyway.
/// <see cref="LspWireProvenanceTests"/> is what makes a locally constructed
/// serializer honest: it takes the real notification off a real server's
/// output and asserts this configuration answers byte-for-byte the same.</para>
///
/// <para>This is the SOLE turnstile for its half of the seam, and the client
/// half is deliberately unpinned. Nothing executes
/// <c>vscode-extension/src/extension.ts</c>: it imports <c>vscode</c> at
/// module scope and the extension's test setup declares no alias for that
/// module, so there is no seam a client-side pin could sit downstream of. A
/// fix that normalises the payload on the way in would leave any such pin
/// green while production started working, which is worse than none. Phase 5
/// of <c>audit-2026-09-remediation-plan.md</c> extracts that decoder and pins
/// it in the same change; retire this one there, by asserting the names the
/// extension reads or by keeping these as the contract once it reads
/// them.</para>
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
