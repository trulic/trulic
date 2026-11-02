using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// An <c>enum</c> (#353) in the living documentation: the Markdown "Enums"
/// section with one row per member (host value, wire string, description), the
/// JSON artifact's <c>enums</c> array (schema 0.18) and its conformance to
/// <c>docs/spec/doc-artifact.schema.json</c>.
/// </summary>
public class EnumDocumentationTests
{
    private const string Source = """
        module Test.Docs

        /// Where an order was placed.
        enum Channel {
          /// Placed in the web shop.
          Web
          Store = 5
          /// Placed by phone.
          Phone as "call_center"
        }

        enum Bare {
          One
        }
        """;

    [Fact]
    public void Markdown_RendersAnEnumsSection_WithValueAndWireString()
    {
        var md = DocumentationMarkdownEmitter.Emit(TrulicParser.Parse(Source));

        Assert.Contains("## Enums", md, StringComparison.Ordinal);
        Assert.Contains("### `Channel`", md, StringComparison.Ordinal);
        Assert.Contains("Where an order was placed.", md, StringComparison.Ordinal);
        Assert.Contains("| Member | Value | Wire string | Description |", md, StringComparison.Ordinal);
        Assert.Contains("| `Web` | 0 | `Web` | Placed in the web shop. |", md, StringComparison.Ordinal);
        Assert.Contains("| `Store` | 5 | `Store` | — |", md, StringComparison.Ordinal);
        Assert.Contains("| `Phone` | 6 | `call_center` | Placed by phone. |", md, StringComparison.Ordinal);
        Assert.Contains("### `Bare`", md, StringComparison.Ordinal);

        // The section sits between Unions and Errors, in declaration-kind order.
        var enums = md.IndexOf("## Enums", StringComparison.Ordinal);
        var errors = md.IndexOf("## Errors", StringComparison.Ordinal);
        Assert.True(errors < 0 || enums < errors);
    }

    [Fact]
    public void Markdown_WithoutEnums_HasNoEnumsSection()
    {
        var md = DocumentationMarkdownEmitter.Emit(TrulicParser.Parse("module Test.Docs\nshape S { Id: String }\n"));
        Assert.DoesNotContain("## Enums", md, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_CarriesAnEnumsArray_WithValuesAndOptionalAlias()
    {
        var module = TrulicParser.Parse(Source);
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocumentationJsonEmitter.Emit([module], result);
        using var doc = JsonDocument.Parse(json);

        Assert.Equal("0.30", doc.RootElement.GetProperty("version").GetString());

        var enums = doc.RootElement.GetProperty("modules")[0].GetProperty("enums");
        Assert.Equal(2, enums.GetArrayLength());

        var channel = enums[0];
        Assert.Equal("Channel", channel.GetProperty("name").GetString());
        Assert.Equal("Where an order was placed.", channel.GetProperty("docs").GetString());

        var members = channel.GetProperty("members");
        Assert.Equal(3, members.GetArrayLength());

        Assert.Equal("Web", members[0].GetProperty("name").GetString());
        Assert.Equal(0, members[0].GetProperty("value").GetInt64());
        Assert.Equal("Placed in the web shop.", members[0].GetProperty("docs").GetString());
        Assert.False(members[0].TryGetProperty("alias", out _));

        Assert.Equal(5, members[1].GetProperty("value").GetInt64());
        Assert.False(members[1].TryGetProperty("alias", out _));

        Assert.Equal("Phone", members[2].GetProperty("name").GetString());
        Assert.Equal(6, members[2].GetProperty("value").GetInt64());
        Assert.Equal("call_center", members[2].GetProperty("alias").GetString());

        DocArtifactSchemaTests.AssertConformsToSchema(json);
    }

    [Fact]
    public void Json_ModuleWithoutEnums_HasAnEmptyEnumsArray()
    {
        var module = TrulicParser.Parse("module Test.Docs\nshape S { Id: String }\n");
        var json = DocumentationJsonEmitter.Emit([module], SemanticAnalyzer.Analyze([module]));
        using var doc = JsonDocument.Parse(json);

        var enums = doc.RootElement.GetProperty("modules")[0].GetProperty("enums");
        Assert.Equal(JsonValueKind.Array, enums.ValueKind);
        Assert.Equal(0, enums.GetArrayLength());
    }
}
