using OmniSharp.Extensions.LanguageServer.Protocol.Serialization;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests;

/// <summary>
/// The <c>trulic/references</c> half of the same seam
/// <see cref="LiveDecorationsWireTests"/> pins. It travels through the same
/// serializer and camel-cases the same way, and
/// <c>vscode-extension/src/references.ts</c> reads <c>response.References</c>,
/// <c>reference.Usage</c>, <c>reference.Uri</c> and <c>reference.Line</c>,
/// so the grouped-references tree gets nothing back either.
///
/// <para>Serialized through a locally constructed serializer, for the reason
/// the live-decorations pin gives, and licensed by
/// <see cref="LspWireProvenanceTests"/> the same way.</para>
///
/// <para>Turnstile pin for #979, pinning the whole payload for the reason
/// given on the live-decorations pin — which also carries why the client half
/// of this seam is deliberately unpinned. Retire it with that one, in the
/// change that extracts the extension's decoder.</para>
/// </summary>
[Collection(LspWireGroup.Name)]
public class TrulicReferencesWireTests
{
    [Fact]
    public void TrulicReferencesResponse_SerialisesEveryFieldInCamelCase_WhichTheExtensionDoesNotRead()
    {
        var payload = new TrulicReferencesResponse(
            "Money",
            "Type",
            "Refs.Lib",
            "",
            new TrulicReferenceDto("file:///ws/Lib.trulic", 2, 5, 5, "Definition"),
            [new TrulicReferenceDto("file:///ws/App.trulic", 9, 12, 5, "TypePosition")]);

        var json = new LspSerializer().SerializeObject(payload);

        Assert.Equal(
            """
            {"name":"Money","kind":"Type","module":"Refs.Lib","container":"","definition":{"uri":"file:///ws/Lib.trulic","line":2,"character":5,"length":5,"usage":"Definition"},"references":[{"uri":"file:///ws/App.trulic","line":9,"character":12,"length":5,"usage":"TypePosition"}]}
            """.Trim(),
            json);
    }
}
