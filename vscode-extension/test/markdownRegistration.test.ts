import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";

const manifest = JSON.parse(readFileSync("package.json", "utf8"));

describe("Markdown integration registration", () => {
  it("enables the preview plugin", () => {
    expect(manifest.contributes["markdown.markdownItPlugins"]).toBe(true);
  });

  it("injects Trulic fences into the Markdown editor", () => {
    expect(manifest.contributes.grammars.filter((g: { injectTo?: string[] }) =>
      g.injectTo?.includes("text.html.markdown"))).toEqual([{
      scopeName: "markdown.trulic.codeblock",
      path: "./syntaxes/markdown-trulic.tmLanguage.json",
      injectTo: ["text.html.markdown"],
      embeddedLanguages: { "meta.embedded.block.trulic": "trulic" },
    }]);
  });
});
