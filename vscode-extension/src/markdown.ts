import { readFile } from "node:fs/promises";
import { join } from "node:path";
import type MarkdownIt from "markdown-it";
import * as oniguruma from "vscode-oniguruma";
import { INITIAL, Registry, parseRawGrammar, type IGrammar } from "vscode-textmate";

const scopeClasses = [
  ["comment", "hljs-comment"],
  ["string", "hljs-string"],
  ["constant.numeric", "hljs-number"],
  ["constant.language", "hljs-literal"],
  ["constant", "hljs-symbol"],
  ["keyword", "hljs-keyword"],
  ["storage", "hljs-keyword"],
  ["entity.name.function", "hljs-title"],
  ["entity.name", "hljs-type"],
  ["support.type", "hljs-type"],
  ["variable.parameter", "hljs-params"],
] as const;

export function highlightTrulic(grammar: IGrammar, source: string, escape: (s: string) => string): string {
  let stack = INITIAL;
  return source.split("\n").map((line) => {
    const result = grammar.tokenizeLine(line, stack);
    stack = result.ruleStack;
    return result.tokens.map((token) => {
      const text = escape(line.slice(token.startIndex, token.endIndex));
      for (const scope of [...token.scopes].reverse()) {
        const match = scopeClasses.find(([prefix]) => scope === prefix || scope.startsWith(`${prefix}.`));
        if (match) return `<span class="${match[1]}">${text}</span>`;
      }
      return text;
    }).join("");
  }).join("\n");
}

export function extendMarkdownIt(md: MarkdownIt, grammar: IGrammar): MarkdownIt {
  const previous = md.options.highlight;
  md.options.highlight = (source, language, attributes) =>
    language.toLowerCase() === "trulic"
      ? highlightTrulic(grammar, source, md.utils.escapeHtml)
      : previous?.(source, language, attributes) ?? "";
  return md;
}

let onigReady: Promise<void> | undefined;

export async function createMarkdownPlugin(extensionPath: string) {
  onigReady ??= readFile(join(extensionPath, "out", "onig.wasm"))
    .then((bytes) => oniguruma.loadWASM(bytes.buffer.slice(
      bytes.byteOffset, bytes.byteOffset + bytes.byteLength,
    )));
  const grammarPath = join(extensionPath, "syntaxes", "trulic.tmLanguage.json");
  const rawGrammar = parseRawGrammar(await readFile(grammarPath, "utf8"), grammarPath);
  const registry = new Registry({
    onigLib: onigReady.then(() => ({
      createOnigScanner: (patterns) => new oniguruma.OnigScanner(patterns),
      createOnigString: (value) => new oniguruma.OnigString(value),
    })),
    loadGrammar: async (scope) => scope === "source.trulic" ? rawGrammar : null,
  });
  try {
    const grammar = await registry.loadGrammar("source.trulic");
    if (!grammar) throw new Error("Could not load the Trulic Markdown grammar.");
    return {
      extendMarkdownIt: (md: MarkdownIt) => extendMarkdownIt(md, grammar),
      dispose: () => registry.dispose(),
    };
  } catch (error) {
    registry.dispose();
    throw error;
  }
}
