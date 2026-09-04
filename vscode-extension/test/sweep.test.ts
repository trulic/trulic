// Four invariants over EVERY `.trulic` file in the repository, not only the
// eleven the corpus snapshot holds. The snapshot answers "did this change move
// anything"; these answer "is the result right", over a population large enough
// to hold the shapes nobody wrote a case for.
//
// Git supplies the population. A sweep that builds its own file list has one
// source on both sides of the count, and cannot report that the list shrank.
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { beforeAll, describe, expect, it } from "vitest";
import * as textmate from "vscode-textmate";
import { builtInGenericNames, builtInTypeNames, lexerKeywords } from "./compilerFacts";
import { REPO_ROOT, Token, loadTrulicGrammar, paintedScope, tokenizeWith } from "./tokenizer";

const KEYWORDS = lexerKeywords();
const BUILT_IN_TYPES = new Set([...builtInTypeNames(), ...builtInGenericNames()]);

const trackedSources = execFileSync("git", ["ls-files", "-z", "*.trulic"], {
  cwd: REPO_ROOT,
  encoding: "utf-8",
  maxBuffer: 32 * 1024 * 1024,
})
  .split("\0")
  .filter((path) => path.length > 0);

interface Placed {
  file: string;
  line: number;
  token: Token;
}

let placed: Placed[] = [];

beforeAll(async () => {
  const grammar: textmate.IGrammar = await loadTrulicGrammar();
  placed = trackedSources.flatMap((file) =>
    tokenizeWith(grammar, readFileSync(join(REPO_ROOT, file), "utf-8")).flatMap((tokens, index) =>
      tokens.map((token) => ({ file, line: index + 1, token })),
    ),
  );
});

/** A token is code when no comment or string rule claimed it. */
function isCode({ token }: Placed): boolean {
  return !token.scopes.some((s) => s.startsWith("comment.") || s.startsWith("string."));
}

function has(token: Token, ...prefixes: string[]): boolean {
  return token.scopes.some((s) => prefixes.some((p) => s.startsWith(p)));
}

function where(hits: Placed[]): string[] {
  return hits.slice(0, 10).map((h) => `${h.file}:${h.line}: ${JSON.stringify(h.token.text)} → ${paintedScope(h.token)}`);
}

describe("grammar sweep over every tracked .trulic file", () => {
  it("sweeps a population git defines", () => {
    // A floor, not an exact count: files land here from every subsystem. An
    // exclusion bug that empties the list makes every sweep below vacuous, and
    // this is what reports that instead of passing on nothing.
    expect(trackedSources.length).toBeGreaterThan(400);
    expect(placed.length).toBeGreaterThan(10000);
  });

  it("leaves no lexer keyword unhighlighted", () => {
    const unhighlighted = placed.filter((p) => {
      if (!isCode(p)) return false;
      if (has(p.token, "variable.", "meta.type.generic")) return false;
      if (has(p.token, "keyword.", "storage.", "constant.language", "support.type", "entity.name")) {
        return false;
      }
      return p.token.text.split(/[^A-Za-z]+/).some((word) => KEYWORDS.has(word));
    });
    expect(where(unhighlighted)).toEqual([]);
  });

  it("puts no keyword scope on a word the lexer does not know", () => {
    // The limit, measured: this reports a stale word only where the corpus
    // spells it. Restoring the `moment` rule turns it red; restoring the `from`
    // rule does not, because no tracked file names a `from`. `grammarScopes`
    // covers those five words by name, over source it writes itself.
    const spurious = placed.filter((p) => {
      const text = p.token.text.trim();
      return (
        isCode(p) &&
        /^[a-z][a-zA-Z]*$/.test(text) &&
        !KEYWORDS.has(text) &&
        has(p.token, "keyword.", "storage.type")
      );
    });
    expect(where(spurious)).toEqual([]);
  });

  it("opens no generic type over a value", () => {
    // A generic that swallowed an operator or a literal ran past the type it
    // was meant to cover.
    const swallowed = placed.filter(
      (p) => paintedScope(p.token) === "meta.type.generic.trulic" && /[0-9=!&|+\-*/"]/.test(p.token.text),
    );
    expect(where(swallowed)).toEqual([]);
  });

  it("colours no built-in type as a union variant", () => {
    const misread = placed.filter(
      (p) =>
        paintedScope(p.token) === "variable.other.variant.trulic" &&
        BUILT_IN_TYPES.has(p.token.text.trim()),
    );
    expect(where(misread)).toEqual([]);
  });
});
