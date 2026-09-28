import { readFileSync } from "node:fs";
import { beforeAll, describe, expect, it } from "vitest";
import * as oniguruma from "vscode-oniguruma";
import { Registry, parseRawGrammar, type IGrammar } from "vscode-textmate";
import { loadTrulicGrammar, tokenizeWith } from "./tokenizer";

let grammar: IGrammar;
beforeAll(async () => {
  await loadTrulicGrammar();
  const manifest = JSON.parse(readFileSync("package.json", "utf8"));
  const registry = new Registry({
    onigLib: Promise.resolve({
      createOnigScanner: (patterns) => new oniguruma.OnigScanner(patterns),
      createOnigString: (value) => new oniguruma.OnigString(value),
    }),
    getInjections: (scope) => manifest.contributes.grammars
      .filter((entry: { injectTo?: string[] }) => entry.injectTo?.includes(scope))
      .map((entry: { scopeName: string }) => entry.scopeName),
    loadGrammar: async (scope) => {
      const path = scope === "text.html.markdown" ? "test/fixtures/markdown.tmLanguage.json"
        : manifest.contributes.grammars.find((entry: { scopeName: string }) => entry.scopeName === scope)?.path;
      return path ? parseRawGrammar(readFileSync(path, "utf8"), path) : null;
    },
  });
  grammar = (await registry.loadGrammar("text.html.markdown"))!;
});

describe("Trulic fences in the Markdown editor", () => {
  for (const fence of ["```", "~~~", "````", "~~~~"]) {
    for (const info of ["trulic", "trulic emit", "Trulic emit no-verify"]) {
      for (const prefix of ["", "  ", "> "]) {
        it(`scopes ${JSON.stringify(prefix + fence + info)} and ends at its fence`, () => {
          const lines = tokenizeWith(grammar, [prefix + fence + info, prefix + "module Demo", prefix + fence, "", "module Outside"].join("\n"));
          expect(lines[1].filter(t => t.text.trim() && t.text !== ">").map(t => [t.text, t.scopes.at(-1)]))
            .toEqual([["module", "keyword.declaration.module.trulic"], ["Demo", prefix === "> " ? "entity.name.type.custom.trulic" : "entity.name.namespace.trulic"]]);
          expect(lines[1].filter(t => t.text.trim() && t.text !== ">").every(t => t.scopes.includes("meta.embedded.block.trulic"))).toBe(true);
          expect(lines[4].flatMap(t => t.scopes).filter(s => s.endsWith(".trulic"))).toEqual([]);
        });
      }
    }
  }

  it.each(["text", "trulic-other", "", "trulic`invalid"])("does not inject into %s fences", (info) => {
    const tokens = tokenizeWith(grammar, `\`\`\`${info}\nmodule Demo\n\`\`\``);
    expect(tokens.flat().flatMap(t => t.scopes).filter(s => s.endsWith(".trulic"))).toEqual([]);
  });

  it("does not inject a nested fence inside another code block", () => {
    const tokens = tokenizeWith(grammar, "````text\n```trulic\nmodule Demo\n```\n````");
    expect(tokens.flat().flatMap(t => t.scopes).filter(s => s.endsWith(".trulic"))).toEqual([]);
  });

  it.each(["/* unclosed", '"unclosed'])("ends a block with incomplete source: %s", (source) => {
    const tokens = tokenizeWith(grammar, `\`\`\`trulic\n${source}\n\`\`\`\n\nmodule Outside`);
    expect(tokens[4].flatMap(t => t.scopes).filter(s => s.endsWith(".trulic"))).toEqual([]);
  });

  it.each(["```", "~~~~", "    ````"])("does not close a four-backtick block at %s", (inside) => {
    const tokens = tokenizeWith(grammar, `\`\`\`\`trulic\n${inside}\nmodule Demo\n\`\`\`\`\`\n\nmodule Outside`);
    expect(tokens[2].filter(t => t.text.trim()).map(t => [t.text, t.scopes.at(-1)]))
      .toEqual([["module", "keyword.declaration.module.trulic"], ["Demo", "entity.name.namespace.trulic"]]);
    expect(tokens[5].flatMap(t => t.scopes).filter(s => s.endsWith(".trulic"))).toEqual([]);
  });

  it.each(["```", "~~~~", "    ````"])("preserves comment state across a non-closing fence: %s", (inside) => {
    const tokens = tokenizeWith(grammar, `\`\`\`\`trulic\n/* comment\n${inside}\nmodule StillComment\n*/\n\`\`\`\`\n\nOutside`);
    expect(tokens[3].map(t => [t.text, t.scopes.at(-1)]))
      .toEqual([["module StillComment", "comment.block.trulic"]]);
    expect(tokens[7].flatMap(t => t.scopes).filter(s => s.endsWith(".trulic"))).toEqual([]);
  });
});
