// Renders every `examples/*.trulic` module through the shipped TextMate
// grammar to one self-contained HTML page. A scope name says what a rule
// decided; a colour says what a reader sees, and only the second one answers
// "does this look right". Run it with `npm run preview` from this package.
//
// The page is generated on demand and is never committed: `out/` is git-ignored.
import { mkdirSync, readdirSync, readFileSync, writeFileSync } from "node:fs";
import { createRequire } from "node:module";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

// Both libraries ship CommonJS, so `require` them rather than relying on the
// ESM interop shape.
const require = createRequire(import.meta.url);
const oniguruma = require("vscode-oniguruma");
const textmate = require("vscode-textmate");

const PACKAGE_ROOT = join(dirname(fileURLToPath(import.meta.url)), "..");
const EXAMPLES_DIR = join(PACKAGE_ROOT, "..", "examples");
const GRAMMAR_PATH = join(PACKAGE_ROOT, "syntaxes", "trulic.tmLanguage.json");
const WASM_PATH = join(PACKAGE_ROOT, "node_modules", "vscode-oniguruma", "release", "onig.wasm");
const OUT_PATH = join(PACKAGE_ROOT, "out", "preview.html");

// One colour per top-level scope family. The families are ordered longest
// prefix first, so `entity.name` and `support.type` win over `entity` and
// `support`. A token no family claims keeps the body colour.
const FAMILIES = [
  ["invalid", "#c0392b", "invalid"],
  ["comment", "#7a8b99", "comment"],
  ["string", "#1f7a4d", "string"],
  ["constant", "#b8531a", "constant"],
  ["entity.name", "#8a4bbd", "entity.name"],
  ["support.type", "#0f7b8a", "support.type"],
  ["storage", "#1663b8", "storage"],
  ["keyword", "#c2185b", "keyword"],
  ["variable", "#2e3f52", "variable"],
  ["punctuation", "#9aa5b1", "punctuation"],
];

function familyOf(scopes) {
  for (let i = scopes.length - 1; i >= 0; i--) {
    const scope = scopes[i];
    for (const [prefix, , label] of FAMILIES) {
      if (scope === prefix || scope.startsWith(prefix + ".")) return label;
    }
  }
  return null;
}

function escapeHtml(text) {
  return text
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");
}

async function loadGrammar() {
  const wasmBin = readFileSync(WASM_PATH);
  const wasmBytes = wasmBin.buffer.slice(
    wasmBin.byteOffset,
    wasmBin.byteOffset + wasmBin.byteLength,
  );
  const onigLib = oniguruma.loadWASM(wasmBytes).then(() => ({
    createOnigScanner: (patterns) => new oniguruma.OnigScanner(patterns),
    createOnigString: (s) => new oniguruma.OnigString(s),
  }));
  const registry = new textmate.Registry({
    onigLib,
    loadGrammar: async (scopeName) =>
      scopeName === "source.trulic"
        ? textmate.parseRawGrammar(readFileSync(GRAMMAR_PATH, "utf-8"), GRAMMAR_PATH)
        : null,
  });
  const grammar = await registry.loadGrammar("source.trulic");
  if (!grammar) throw new Error("failed to load the trulic grammar");
  return grammar;
}

function renderModule(grammar, name, source) {
  let ruleStack = textmate.INITIAL;
  const rows = source.split("\n").map((line) => {
    const result = grammar.tokenizeLine(line, ruleStack);
    ruleStack = result.ruleStack;
    return result.tokens
      .map((token) => {
        const text = escapeHtml(line.substring(token.startIndex, token.endIndex));
        const family = familyOf(token.scopes);
        const title = escapeHtml(token.scopes.at(-1) ?? "");
        return family
          ? `<span class="s-${family.replace(/\./g, "-")}" title="${title}">${text}</span>`
          : text;
      })
      .join("");
  });
  return `<section><h2 id="${escapeHtml(name)}">${escapeHtml(name)}</h2><pre>${rows.join("\n")}</pre></section>`;
}

const grammar = await loadGrammar();
const names = readdirSync(EXAMPLES_DIR)
  .filter((file) => file.endsWith(".trulic"))
  .sort();

const rules = FAMILIES.map(
  ([, colour, label]) => `.s-${label.replace(/\./g, "-")} { color: ${colour}; }`,
).join("\n");
const legend = FAMILIES.map(
  ([, colour, label]) =>
    `<li><span class="swatch" style="background:${colour}"></span><code>${label}</code></li>`,
).join("");
const index = names.map((name) => `<li><a href="#${name}">${name}</a></li>`).join("");
const body = names
  .map((name) => renderModule(grammar, name, readFileSync(join(EXAMPLES_DIR, name), "utf-8")))
  .join("\n");

const html = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>Trulic grammar preview</title>
<style>
:root { color-scheme: light; }
body { margin: 0 auto; padding: 2rem; max-width: 62rem; background: #fbfbfc; color: #24292f;
  font: 14px/1.5 -apple-system, BlinkMacSystemFont, "Segoe UI", Helvetica, Arial, sans-serif; }
h1 { font-size: 1.4rem; }
h2 { font-size: 1rem; margin-top: 2.5rem; border-bottom: 1px solid #e3e6ea; padding-bottom: .3rem; }
pre { overflow-x: auto; padding: 1rem; border: 1px solid #e3e6ea; border-radius: 6px;
  background: #fff; font: 12.5px/1.55 ui-monospace, SFMono-Regular, Menlo, Consolas, monospace; }
ul.legend, ul.index { list-style: none; padding: 0; display: flex; flex-wrap: wrap; gap: .4rem 1.1rem; }
ul.legend li { display: flex; align-items: center; gap: .4rem; }
.swatch { width: .8rem; height: .8rem; border-radius: 2px; display: inline-block; }
code { font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace; }
${rules}
</style>
</head>
<body>
<h1>Trulic grammar preview</h1>
<p>Every module in <code>examples/</code>, tokenized through
<code>syntaxes/trulic.tmLanguage.json</code>. One colour per scope family; hover a
token for its exact scope. Regenerate with <code>npm run preview</code>.</p>
<ul class="legend">${legend}</ul>
<ul class="index">${index}</ul>
${body}
</body>
</html>
`;

mkdirSync(dirname(OUT_PATH), { recursive: true });
writeFileSync(OUT_PATH, html, "utf-8");
console.log(`preview written to ${OUT_PATH} (${names.length} modules)`);
