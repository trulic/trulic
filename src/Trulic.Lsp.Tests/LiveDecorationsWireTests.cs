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
/// name. The client half of the same seam is
/// pinned on the extension side, in
/// <c>vscode-extension/test/wireShape.test.ts</c>, because either end can be
/// changed alone: fixing the extension to read camelCase leaves this
/// assertion untouched. Retire both together — this one by asserting the
/// names the extension reads, or by keeping these names as the contract once
/// the extension reads them.</para>
/// </summary>
public class LiveDecorationsWireTests
{
    [Fact]
    public void LiveDecorationsParams_SerialisesEveryFieldInCamelCase_WhichTheExtensionDoesNotRead()
    {
        var payload = new LiveDecorationsParams(
            "file:///ws/A.trulic",
            [new LiveDecoration("One_one", "file:///ws/A.trulic", "Probe.One", 4, 18, LiveDecorationState.Verified)]);

        var json = LspSerializer.Instance.SerializeObject(payload);

        Assert.Equal(
            """
            {"uri":"file:///ws/A.trulic","decorations":[{"entryName":"One_one","sourceFile":"file:///ws/A.trulic","targetFunction":"Probe.One","line":4,"column":18,"state":2,"shortMessage":null,"expected":null,"actual":null,"trace":null}]}
            """.Trim(),
            json);
    }
}
