// Loads the shipped TextMate grammar and tokenizes Trulic source with it.
// The grammar tests and the corpus snapshot both read the committed grammar
// file, so a test can never pass against a grammar the extension does not ship.
import { readFileSync } from "node:fs";
import { join } from "node:path";
import * as oniguruma from "vscode-oniguruma";
import * as textmate from "vscode-textmate";

export interface Token {
  text: string;
  scopes: string[];
}

// Resolved from the package root (vitest's cwd) rather than __dirname so the
// helper works under both CJS and ESM execution models.
const GRAMMAR_PATH = join(process.cwd(), "syntaxes", "trulic.tmLanguage.json");
const WASM_PATH = join(
  process.cwd(),
  "node_modules",
  "vscode-oniguruma",
  "release",
  "onig.wasm",
);

/** The repository root, one level above the extension package. */
export const REPO_ROOT = join(process.cwd(), "..");

/** The WASM loads once per process; a second `loadWASM` throws. */
let onigReady: Promise<void> | null = null;

function loadOniguruma(): Promise<void> {
  if (onigReady === null) {
    const wasmBin = readFileSync(WASM_PATH);
    // Slice to the Buffer's exact byte range: a Node Buffer can be a view into
    // a larger pooled ArrayBuffer, and loadWASM needs only these bytes.
    const wasmBytes = wasmBin.buffer.slice(
      wasmBin.byteOffset,
      wasmBin.byteOffset + wasmBin.byteLength,
    ) as ArrayBuffer;
    onigReady = oniguruma.loadWASM(wasmBytes) as Promise<void>;
  }
  return onigReady;
}

/**
 * Whether an `end` pattern matches at an end-of-line position — the position
 * TextMate reaches when a line runs out. A rule whose end matches there closes
 * on its own line and can never take the line below it. The probe RUNS the
 * pattern rather than reading its source text, so a pattern that merely holds
 * `$` or `\n` without reaching the line end cannot pass it.
 */
export async function endsOnItsOwnLine(pattern: string): Promise<boolean> {
  await loadOniguruma();
  // TextMate hands each line to the scanner with its newline, so the end-of-
  // line position is the start of a string holding only that newline.
  const match = new oniguruma.OnigScanner([pattern]).findNextMatchSync("\n", 0);
  return match !== null && match.captureIndices[0].start === 0;
}

export async function loadTrulicGrammar(): Promise<textmate.IGrammar> {
  const onigLib = loadOniguruma().then(() => ({
    createOnigScanner: (patterns: string[]) => new oniguruma.OnigScanner(patterns),
    createOnigString: (s: string) => new oniguruma.OnigString(s),
  }));

  const registry = new textmate.Registry({
    onigLib,
    loadGrammar: async (scopeName) => {
      if (scopeName === "source.trulic") {
        return textmate.parseRawGrammar(readFileSync(GRAMMAR_PATH, "utf-8"), GRAMMAR_PATH);
      }
      return null;
    },
  });

  const loaded = await registry.loadGrammar("source.trulic");
  if (!loaded) throw new Error("failed to load the trulic grammar");
  return loaded;
}

/** Tokenize lines, threading the rule stack so multi-line contexts work. */
export function tokenizeWith(grammar: textmate.IGrammar, source: string): Token[][] {
  let ruleStack = textmate.INITIAL;
  return source.split(/\r?\n/).map((line) => {
    const result = grammar.tokenizeLine(line, ruleStack);
    ruleStack = result.ruleStack;
    return result.tokens.map((t) => ({
      text: line.substring(t.startIndex, t.endIndex),
      scopes: t.scopes,
    }));
  });
}

/**
 * The scope a theme actually colours a token with: the last scope on the token,
 * with the grammar-wide `source.trulic` dropped. A token that no rule claims
 * reports the enclosing `meta.*` scope, or `-` when there is none.
 */
export function paintedScope(token: Token): string {
  const own = token.scopes.filter((s) => s !== "source.trulic");
  return own.at(-1) ?? "-";
}
