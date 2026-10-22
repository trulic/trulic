using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The Markdown subset the doc pages use, rendered for the single HTML page
/// (#922): one line per block, table row and list item, and nothing in a doc
/// comment can become markup.
/// </summary>
public class MarkdownHtmlTests
{
    private static readonly MarkdownHtml.Options Options = new(
        url => url.Split('#')[0] == "Other.md" ? "#m-Other" : null,
        raw => raw.StartsWith('`') ? $" data-heading=\"{MarkdownHtml.Attribute(raw)}\"" : null);

    [Fact]
    public void EachConstruct_RendersOneLinePerBlock()
    {
        var html = MarkdownHtml.Render(
            """
            # Module: Test.Page

            A paragraph with `code`, **strong**, _emphasis_, *stars* and snake_case_words
            on two lines.

            > A quote
            > - with a list

            ## Functions

            ### `pure Run(n: Integer): Integer`

            | Name | Count | Note |
            |:-----|------:|:----:|
            | `a \| b` | 1 | x |

            - outer
              - inner `x`
            - second
              continued

            1. first
            2. second

            ```mermaid
            stateDiagram-v2
                A --> B : [forbidden] <no>
            ```

            ```trulic
            pure F(): Integer { return 1; }
            ```

            ### Not a declaration

            Text after.
            """,
            Options);

        Assert.Equal(
            """
            <h1>Module: Test.Page</h1>
            <p>A paragraph with <code>code</code>, <strong>strong</strong>, <em>emphasis</em>, <em>stars</em> and snake_case_words
            on two lines.</p>
            <blockquote>
            <p>A quote</p>
            <ul>
            <li>with a list</li>
            </ul>
            </blockquote>
            <h2>Functions</h2>
            <div class="decl" data-heading="`pure Run(n: Integer): Integer`">
            <h3><code>pure Run(n: Integer): Integer</code></h3>
            <table>
            <thead>
            <tr><th>Name</th><th style="text-align:right">Count</th><th style="text-align:center">Note</th></tr>
            </thead>
            <tbody>
            <tr><td><code>a | b</code></td><td style="text-align:right">1</td><td style="text-align:center">x</td></tr>
            </tbody>
            </table>
            <ul>
            <li>outer
            <ul>
            <li>inner <code>x</code></li>
            </ul>
            </li>
            <li>second
            continued</li>
            </ul>
            <ol>
            <li>first</li>
            <li>second</li>
            </ol>
            <pre class="mermaid">
            stateDiagram-v2
                A --&gt; B : [forbidden] &lt;no&gt;
            </pre>
            <pre class="code" data-lang="trulic">
            pure F(): Integer { return 1; }
            </pre>
            </div>
            <h3>Not a declaration</h3>
            <p>Text after.</p>

            """.ReplaceLineEndings("\n"),
            html);
    }

    [Fact]
    public void ADocComment_CannotInjectMarkup_OrAScriptLink()
    {
        var html = MarkdownHtml.Render(
            """
            <script>alert("x")</script> & "quotes"

            [run](javascript:alert(1)) [data](data:text/html,x) [web](https://example.com/?a=1&b="2") [mail](mailto:a@b.c) [anchor](#top)

            [page](Other.md#Run) [unknown](Missing.md) [`code`](Other.md)
            """,
            Options);

        Assert.Equal(
            """
            <p>&lt;script&gt;alert("x")&lt;/script&gt; &amp; "quotes"</p>
            <p>run data <a href="https://example.com/?a=1&amp;b=&quot;2&quot;">web</a> <a href="mailto:a@b.c">mail</a> <a href="#top">anchor</a></p>
            <p><a href="#m-Other">page</a> unknown <a href="#m-Other"><code>code</code></a></p>

            """.ReplaceLineEndings("\n"),
            html);
    }

    [Fact]
    public void ALabelledChecksAnchor_IsKept_UnderThePagesPrefix_AndNoOtherTagIs()
    {
        var html = MarkdownHtml.Render(
            """
            - <a id="/types/Quantity/check/positive"></a>`positive` `value > 0` rejects `Invalid`
            - <a href="https://example.com">x</a> <a id="x" onclick="y"></a>
            """,
            Options with { AnchorPrefix = "m-Test.Page" });

        Assert.Equal(
            """
            <ul>
            <li><a id="m-Test.Page/types/Quantity/check/positive"></a><code>positive</code> <code>value &gt; 0</code> rejects <code>Invalid</code></li>
            <li>&lt;a href="https://example.com"&gt;x&lt;/a&gt; &lt;a id="x" onclick="y"&gt;&lt;/a&gt;</li>
            </ul>

            """.ReplaceLineEndings("\n"),
            html);
    }

    [Fact]
    public void BackslashEscapes_RenderTheCharacter()
    {
        Assert.Equal(
            @"a*b_c|d &lt;e&gt;",
            MarkdownHtml.Inline(@"a\*b\_c\|d \<e\>", Options));
    }
}
