import { readFileSync } from "node:fs";
import MarkdownIt from "markdown-it";
import { beforeAll, describe, expect, it, vi } from "vitest";
import type { IGrammar } from "vscode-textmate";
import { extendMarkdownIt, highlightTrulic } from "../src/markdown";
import { loadTrulicGrammar } from "./tokenizer";

let grammar: IGrammar;
beforeAll(async () => { grammar = await loadTrulicGrammar(); });

describe("Trulic Markdown preview", () => {
  it("maps every supported scope family and leaves other scopes plain", () => {
    const cases = [
      ["comment.block.trulic", "hljs-comment"],
      ["string.quoted.double.trulic", "hljs-string"],
      ["constant.numeric.trulic", "hljs-number"],
      ["constant.language.boolean.trulic", "hljs-literal"],
      ["constant.other.trulic", "hljs-symbol"],
      ["keyword.other.trulic", "hljs-keyword"],
      ["storage.type.trulic", "hljs-keyword"],
      ["entity.name.function.trulic", "hljs-title"],
      ["entity.name.namespace.trulic", "hljs-type"],
      ["support.type.trulic", "hljs-type"],
      ["variable.parameter.trulic", "hljs-params"],
      ["variable.other.trulic", null],
      ["punctuation.separator.trulic", null],
      ["source.trulic", null],
      ["stringish.trulic", null],
    ];
    for (const [scope, cssClass] of cases) {
      const tokenizer = { tokenizeLine: () => ({
        tokens: [{ startIndex: 0, endIndex: 1, scopes: ["source.trulic", scope!] }],
      }) } as unknown as IGrammar;
      expect(highlightTrulic(tokenizer, "x", value => value)).toBe(
        cssClass ? `<span class="${cssClass}">x</span>` : "x",
      );
    }
  });

  it.each(["trulic", "trulic emit", "Trulic emit no-verify"])("renders %s with the shared grammar", (info) => {
    const md = extendMarkdownIt(new MarkdownIt(), grammar);
    expect(md.render(`\`\`\`${info}\nmodule Demo\n\`\`\`\n`)).toBe(
      `<pre><code class="language-${info.split(" ")[0]}"><span class="hljs-keyword">module</span> <span class="hljs-type">Demo</span>\n</code></pre>\n`,
    );
  });

  it("preserves and escapes the complete README example", () => {
    const readme = readFileSync("../README.md", "utf8");
    const source = readme.match(/```trulic emit\r?\n([\s\S]*?)```/)![1].replace(/\r\n/g, "\n");
    const md = extendMarkdownIt(new MarkdownIt(), grammar);
    const html = md.render(`\`\`\`trulic emit\n${source}\`\`\`\n`);
    expect(html.replace(/<span class="hljs-[a-z]+">([\s\S]*?)<\/span>/g, "$1"))
      .toBe(`<pre><code class="language-trulic">${md.utils.escapeHtml(source)}</code></pre>\n`);
    expect(html).not.toBe(new MarkdownIt().render(`\`\`\`trulic emit\n${source}\`\`\`\n`));
  });

  it("escapes HTML, preserves whitespace, and carries multiline comment state", () => {
    const source = '/* <script>\n & "quoted" */\nlet x = 1;\n';
    expect(highlightTrulic(grammar, source, new MarkdownIt().utils.escapeHtml)).toBe(
      '<span class="hljs-comment">/*</span><span class="hljs-comment"> &lt;script&gt;</span>\n' +
      '<span class="hljs-comment"> &amp; &quot;quoted&quot; </span><span class="hljs-comment">*/</span>\n' +
      '<span class="hljs-keyword">let</span> x <span class="hljs-keyword">=</span> <span class="hljs-number">1</span>;\n',
    );
  });

  it("resets grammar state between blocks", () => {
    const md = extendMarkdownIt(new MarkdownIt(), grammar);
    md.render("```trulic\n/* unclosed\n```\n");
    expect(md.render("~~~trulic\nmodule Demo\n~~~\n")).toBe(
      '<pre><code class="language-trulic"><span class="hljs-keyword">module</span> <span class="hljs-type">Demo</span>\n</code></pre>\n',
    );
  });

  it.each(["", "text", "trulic-other", "csharp"])("preserves the renderer for %s fences", (language) => {
    const previous = vi.fn(() => "previous output");
    const md = extendMarkdownIt(new MarkdownIt({ highlight: previous }), grammar);
    expect(md.render(`\`\`\`${language}\n<x>\n\`\`\`\n`)).toBe(
      `<pre><code${language ? ` class="language-${language}"` : ""}>previous output</code></pre>\n`,
    );
    expect(previous.mock.calls).toEqual([["<x>\n", language, ""]]);
  });

  it("keeps plain code escaped without a prior highlighter", () => {
    const md = extendMarkdownIt(new MarkdownIt(), grammar);
    expect(md.render("```unknown\n<script>&\n```\n")).toBe(
      '<pre><code class="language-unknown">&lt;script&gt;&amp;\n</code></pre>\n',
    );
  });
});
