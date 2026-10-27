using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// A fact's guarded chain has reachability claims of its own (#744), filed
/// under <c>TransitionChains.FactChainOwner</c>. When the solver refuses
/// one, the fact's arrow is uncertified, and the page and docs.json say so
/// as the coverage matrix says it of a command's cell.
/// </summary>
public class FactChainDocsTests
{
    private const string Source = """
        module Test.FactDocs

        union Ev {
          Tagged(Label: String)
        }

        union Lamp {
          Off
          On

          transitions {
            init Off
            handles Ev {
              Tagged(evt) {
                Off => On when evt.Label < "m"
                _ => unchanged
              }
            }

            verify "tags" {
              [Ev.Tagged("a")] == On
            }
          }
        }
        """;

    private static (ModuleDecl Module, Dictionary<string, string> Status) Uncertified()
    {
        var module = TrulicParser.Parse(Source);
        var block = module.Declarations.OfType<UnionDecl>().Single(u => u.Name == "Lamp").Transitions!;
        var group = block.Handles.Single();
        var arrow = group.Facts.Single().Arrows[0];
        var owner = TransitionChains.FactChainOwner("Test.FactDocs.Lamp", group, "Tagged");
        Assert.Equal("Test.FactDocs.Lamp.Ev.Tagged", owner);
        return (module, new Dictionary<string, string>
        {
            [DocVerificationStatus.KeyFor(owner, DocVerificationStatus.Arrow, arrow.Location.Line, arrow.Location.Column)] =
                DocVerificationStatus.Uncertified,
        });
    }

    [Fact]
    public void AnUncertifiedFactArrow_IsMarkedOnThePage()
    {
        var (module, status) = Uncertified();

        var markdown = DocumentationMarkdownEmitter.Emit(module, config: null, externTaint: null, out _, verificationStatus: status);

        Assert.Contains("| `Tagged(evt)` | `Off => On when evt.Label < \"m\"` (uncertified) |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| `Tagged(evt)` | `_ => unchanged` |\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("(uncertified)", DocumentationMarkdownEmitter.Emit(module, config: null, externTaint: null, out _), StringComparison.Ordinal);
    }

    [Fact]
    public void AnUncertifiedFactArrow_IsMarkedInDocsJson()
    {
        var (module, status) = Uncertified();
        var analysis = SemanticAnalyzer.Analyze([module]);

        var json = DocumentationJsonEmitter.Emit(analysis.Modules, analysis, verificationStatus: status);
        DocArtifactSchemaTests.AssertConformsToSchema(json);

        using var doc = JsonDocument.Parse(json);
        var arrows = doc.RootElement.GetProperty("modules")[0].GetProperty("unions").EnumerateArray()
            .Single(u => u.GetProperty("name").GetString() == "Lamp")
            .GetProperty("transitionGraph").GetProperty("handles")[0].GetProperty("members")[0].GetProperty("arrows");
        Assert.True(arrows[0].GetProperty("uncertified").GetBoolean());
        Assert.False(arrows[1].TryGetProperty("uncertified", out _));
    }
}
