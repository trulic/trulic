using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Docs;

/// <summary>
/// A <c>///</c> note above a <c>forall</c> law, a tag declaration and a <c>transitions</c> block reaches the
/// documentation model and the Markdown guide beside the notes a command and a row block already carry (#1671).
/// </summary>
public sealed class DocNoteTests
{
    private const string Source = """
        module Shop.Retry

        /// Marks a value only the support team sees.
        tag Internal

        error RetryError {
          GaveUp
        }

        union Status {
          Candidate
          Failed

          /// Returns the item to review after a failed attempt.
          transitions {
            init Failed

            /// Tries once more.
            Retry(attempts: Integer) {
              Failed => Candidate when attempts < 3
              otherwise rejects RetryError.GaveUp
            }

            verify "retries" {
              Retry(Failed, 2) == Candidate
              Retry(Failed, 3) rejects RetryError.GaveUp
            }
          }
        }

        pure Double(n: Integer): Integer {
          return n * 2

          /// The rows a reader checks first.
          verify "doubles" { (2) == 4 }

          /// Doubling keeps the sign of a positive number.
          verify "keeps the sign" forall (n: Integer) where n > 0 && n <= 1000 {
            (n) > 0
          }
        }
        """;

    [Fact]
    public void ATypeLinksToItself_WhenAConstantHasItsName()
    {
        var module = TrulicParser.Parse("""
            module Shop.Rates

            type Rate: Integer

            const Rate: Integer = 3

            shape Offer { Cost: Rate }
            """);

        var docs = DocSystemBuilder.Build([module], SemanticAnalyzer.Analyze([module])).System;

        var links = Assert.Single(Assert.Single(docs.Modules).DeclarationLinks!, l => l.Target.Name == "Offer");
        Assert.Equal("alias", Assert.Single(Assert.Single(links.Types, t => t.Text == "Rate").Parts).Target!.Kind);
    }

    /// <summary>A value, a name and an id are text. Markdown must not read `*a*` in a value as emphasis, or lose the
    /// tag `b` that it holds.</summary>
    [Fact]
    public void TextThatLooksLikeMarkdown_ReadsAsTheSourceWritesIt()
    {
        var module = TrulicParser.Parse("""
            module Shop.Text

            pure Mark(n: Integer): String {
              return n > 0 ? "*a* <b>|&lt; `c` ~~d~~" : ""

              verify "marks `*` and <i>" fulfills("A`<1>") {
                (1) == "*a* <b>|&lt; `c` ~~d~~"
              }

              verify "law `x`" forall (n: Integer) where n > 0 && "`" != "|" { (n) != "" }
            }
            """);
        var docs = DocSystemBuilder.Build([module], SemanticAnalyzer.Analyze([module])).System;

        var guide = DocumentationMarkdownEmitter.Emit(docs, Assert.Single(docs.Modules));
        Assert.Contains("- **marks \\`\\*\\` and \\<i\\>**", guide);
        Assert.Contains(" — fulfills ``A`<1>``", guide);
        Assert.Contains(@"`1` == ""\*a* \<b>\|\&lt; \`c\` \~\~d\~\~""", guide);
        Assert.Contains("**law \\`x\\`** ", guide);
        Assert.Contains(" — ``forall (n: Integer) where n > 0 && \"`\" != \"|\"``", guide);
        Assert.Contains("## A\\`\\<1\\>", DocumentationMarkdownEmitter.EmitRequirements(docs));
        Assert.Contains("<code>1</code> == \"*a* &lt;b&gt;|&amp;lt; `c` ~~d~~\"", DocumentationHtmlEmitter.Emit(docs, [new("text", "Shop.Text", guide, "Shop.Text")], ""));
    }

    [Fact]
    public void TheDigestOfTheSource_IsTheSameForEachLineEnd()
    {
        var lf = Source.Replace("\r\n", "\n");

        Assert.Equal(
            DocSystemBuilder.SourceDigest([TrulicParser.Parse(lf)]),
            DocSystemBuilder.SourceDigest([TrulicParser.Parse(lf.Replace("\n", "\r\n"))]));
    }

    [Fact]
    public void EachNote_ReachesTheModelAndTheGuide()
    {
        var module = TrulicParser.Parse(Source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var docs = DocSystemBuilder.Build([module], analysis).System;
        var docModule = Assert.Single(docs.Modules);

        var function = Assert.Single(docModule.Functions, f => f.Name == "Double");
        Assert.Equal("The rows a reader checks first.", Assert.Single(function.Verifications!).Docs);
        Assert.Equal("Doubling keeps the sign of a positive number.", Assert.Single(function.ForallClaims).Docs);
        Assert.Equal("Marks a value only the support team sees.",
            Assert.Single(Assert.Single(docs.TagGovernance, t => t.Name == "Internal").DeclaredIn).Docs);
        var graph = Assert.Single(docModule.Unions, u => u.Name == "Status").TransitionGraph!;
        Assert.Equal("Returns the item to review after a failed attempt.", graph.Docs);
        Assert.Equal(new DocTransitionNote("Retry", "Tries once more."), Assert.Single(graph.Notes));

        var markdown = DocumentationMarkdownEmitter.Emit(docs, docModule);
        foreach (var note in new[]
        {
            "The rows a reader checks first.",
            "Doubling keeps the sign of a positive number.",
            "Returns the item to review after a failed attempt.",
            "Tries once more.",
        })
            Assert.Equal(1, Count(markdown, note));
    }

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
