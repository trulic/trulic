using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>The guide shows a module constant's value, and links each rule to the constants it reads, under the
/// rules of §9.6: <c>@Secret</c> and a tag with <c>redacts</c> hide a constant whether or not the tag propagates, a
/// constant computed from a hidden one is hidden too, and <c>@PII</c> alone hides nothing. Each hidden value is a
/// sentinel whose presence on a page is the leak. A tagged field hides its value inside a definition, and a value with
/// no literal spelling leaves out the value line rather than claim the build could not compute it.</summary>
public class DocConstantDisclosureTests
{
    private const string Source = """
        module Probe.Limits

        tag Secret propagates redacts
        tag Credential redacts
        tag PII propagates

        /// The total above which an order needs approval.
        const Limit: Integer = 10 * 2

        @Secret
        const SigningKey: Integer = 9137

        const DerivedKey: Integer = SigningKey + 1

        @Credential
        const Pin: Integer = 9139

        const DerivedPin: Integer = Pin + 1

        const ViaHelper: Integer = KeyOf()

        @PII
        const Contact: Integer = 4242

        private const Margin: Integer = 3

        shape Creds {
          @Secret Key: Integer
          Label: Integer
        }

        const Box: Creds = Creds { Key: 9142, Label: 1 }

        shape Bands {
          Low: Integer
          High: Integer
        }

        const Band: Bands = Bands { Low: 1, High: Limit }

        pure NeedsApproval(total: Integer): Boolean
        {
          return total > Limit + Margin - Margin

          verify "above the limit" {
            (21) == true
            (20) == false
          }
        }

        pure Signs(n: Integer): Boolean
        {
          return n == DerivedKey || n == DerivedPin

          verify "signs" {
            (1) == false
          }
        }

        pure KeyOf(): Integer
        {
          return SigningKey + 4

          verify "key" {
            () == 9141
          }
        }

        pure Reaches(n: Integer): Boolean
        {
          return n == Contact

          verify "reaches" {
            (1) == false
          }
        }
        """;

    private static DocValue Shown(string text) => new DocValue.Shown(text, "Integer");

    [Fact]
    public void A_constant_shows_its_value_unless_a_redacting_tag_reaches_it()
    {
        var parsed = TrulicParser.Parse(Source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([parsed]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var system = DocSystemBuilder.Build([parsed]).System;
        var module = Assert.Single(system.Modules);
        DocValue hidden = new DocValue.Redacted();

        Assert.Equal(
            [
                ("Limit", DocVisibility.Public, Shown("10 * 2"), (DocValue?)Shown("20")),
                ("SigningKey", DocVisibility.Public, hidden, hidden),
                ("DerivedKey", DocVisibility.Public, hidden, hidden),
                ("Pin", DocVisibility.Public, hidden, hidden),
                ("DerivedPin", DocVisibility.Public, hidden, hidden),
                ("ViaHelper", DocVisibility.Public, hidden, hidden),
                ("Contact", DocVisibility.Public, Shown("4242"), Shown("4242")),
                ("Margin", DocVisibility.Private, Shown("3"), Shown("3")),
                ("Box", DocVisibility.Public, new DocValue.Shown("Creds { Key: [redacted], Label: 1 }", "Creds"), hidden),
                ("Band", DocVisibility.Public, new DocValue.Shown("Bands { Low: 1, High: Limit }", "Bands"), null),
            ],
            module.Constants.Select(c => (c.Name, c.Visibility, c.Definition, c.Value)));

        string[] Reads(string function) => [.. module.DeclarationLinks
            .Single(link => link.Target.Kind == "function" && link.Target.Name == function)
            .Reads.Select(target => $"{target.Kind} {target.Module}.{target.Name}")];
        Assert.Equal(["const Probe.Limits.Limit", "const Probe.Limits.Margin"], Reads("NeedsApproval"));
        Assert.Equal(["const Probe.Limits.DerivedKey", "const Probe.Limits.DerivedPin"], Reads("Signs"));
        Assert.Equal(["const Probe.Limits.Contact"], Reads("Reaches"));

        var page = DocumentationMarkdownEmitter.Emit(system, module);
        Assert.Contains(
            "**Reads constants:** [Probe.Limits.Limit](Probe.Limits.md#/declarations/const/4c696d6974) = `20`, "
            + "[Probe.Limits.Margin](Probe.Limits.md#/declarations/const/4d617267696e) = `3`\n",
            page, StringComparison.Ordinal);
        var band = page[page.IndexOf("### `Band`", StringComparison.Ordinal)..];
        band = band[..band.IndexOf("\n### ", 1, StringComparison.Ordinal)];
        Assert.DoesNotContain("**Value:**", band, StringComparison.Ordinal);
        Assert.Contains("**Defined as:** `Bands { Low: 1, High: Limit }`\n", band, StringComparison.Ordinal);
        var json = DocumentationJsonEmitter.Emit(system);
        string Rule(string function) => System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("modules")[0]
            .GetProperty("functions").EnumerateArray().Single(f => f.GetProperty("name").GetString() == function)
            .GetProperty("rule").ToString().Replace(" ", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);
        Assert.Equal("""{"kind":"formula","text":{"kind":"redacted"}}""", Rule("Signs"));
        Assert.Equal("""{"kind":"formula","text":{"kind":"shown","text":"n==Contact"}}""", Rule("Reaches"));
        var html = DocumentationHtmlEmitter.Emit(system, [new HtmlDocPage("m-" + module.Name, module.Name, page, module.Name)], "");
        foreach (var output in new[] { page, json, html }.Select(text => text
                     .Replace(system.Revision!.SourceDigest, "", StringComparison.Ordinal)
                     .Replace(system.Revision.LogicDigest, "", StringComparison.Ordinal)))
        {
            foreach (var sentinel in new[] { "9137", "9138", "9139", "9140", "9141", "9142" })
                Assert.DoesNotContain(sentinel, output, StringComparison.Ordinal);
            Assert.Contains("4242", output, StringComparison.Ordinal);
        }
    }

    /// <summary>A constant shares its namespace with functions, not types, so a type of the same name leaves its links
    /// and its anchor in place.</summary>
    [Fact]
    public void A_type_of_the_same_name_keeps_the_constants_links()
    {
        var parsed = TrulicParser.Parse("""
            module Probe.Same

            enum Limit {
              Low
              High
            }

            const Limit: Integer = 20

            pure NeedsReview(total: Integer): Boolean
            {
              return total > Limit

              verify "review" {
                (21) == true
                (20) == false
              }
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([parsed]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var system = DocSystemBuilder.Build([parsed]).System;
        var module = Assert.Single(system.Modules);

        Assert.Equal(
            ["const Limit", "enum Limit", "function NeedsReview"],
            module.DeclarationLinks.Select(link => $"{link.Target.Kind} {link.Target.Name}"));
        Assert.Equal(
            ["const Probe.Same.Limit"],
            module.DeclarationLinks.Single(link => link.Target.Name == "NeedsReview").Reads.Select(t => $"{t.Kind} {t.Module}.{t.Name}"));
        Assert.Contains(
            "**Reads constants:** [Probe.Same.Limit](Probe.Same.md#/declarations/const/4c696d6974) = `20`\n",
            DocumentationMarkdownEmitter.Emit(system, module), StringComparison.Ordinal);
    }
}
