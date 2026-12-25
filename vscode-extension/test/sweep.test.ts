// Four invariants over EVERY tracked `.trulic` file, not only the eleven the
// corpus snapshot holds. The snapshot answers "did this change move anything";
// these answer "is the result right", over a population large enough to hold
// the shapes nobody wrote a case for.
//
// Git supplies the population. A sweep that builds its own file list has one
// source on both sides of the count, and cannot report that the list shrank.
// The invariants themselves live in `grammarInvariants.ts`, and
// `grammarInvariants.test.ts` puts a violating token to each one — this file
// can only report that the corpus holds no violation, never that a predicate
// would notice one.
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { beforeAll, describe, expect, it } from "vitest";
import * as textmate from "vscode-textmate";
import {
  builtInGenericNames,
  builtInTypeNames,
  hardLexerKeywords,
  lexerKeywords,
  retiredSpellings,
} from "./compilerFacts";
import {
  builtInAsVariant,
  genericOverValue,
  spuriousKeywordScope,
  unhighlightedKeyword,
} from "./grammarInvariants";
import { REPO_ROOT, Token, loadTrulicGrammar, paintedScope, tokenizeWith } from "./tokenizer";

// A retired word (#744) is still a lexer keyword, so `compile fix` can read
// it, but the grammar gives it no scope: the formatter's snapshots that keep a
// retired `projection` as written are not unhighlighted keywords.
const RETIRED = retiredSpellings();
// `from` is a keyword only after the `]` of a row of facts, so the lexer does not know it.
const KEYWORDS = new Set([...lexerKeywords(), "from"].filter((word) => !RETIRED.has(word)));
const HARD_KEYWORDS = new Set([...hardLexerKeywords()].filter((word) => !RETIRED.has(word)));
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

/** The first ten violations, as `file:line: "text" → scope`. */
function violations(holds: (token: Token) => boolean): string[] {
  return placed
    .filter((p) => holds(p.token))
    .slice(0, 10)
    .map((p) => `${p.file}:${p.line}: ${JSON.stringify(p.token.text)} → ${paintedScope(p.token)}`);
}

describe("grammar sweep over every tracked .trulic file", () => {
  it("sweeps a population git defines", () => {
    // A floor, not an exact count: files land here from every subsystem. An
    // exclusion bug that empties the list makes every sweep below vacuous, and
    // this is what reports that instead of passing on nothing.
    expect(trackedSources.length).toBeGreaterThan(150);
    expect(placed.length).toBeGreaterThan(10000);
  });

  it("leaves no hard lexer keyword unhighlighted", () => {
    expect(violations((t) => unhighlightedKeyword(t, HARD_KEYWORDS))).toEqual([]);
  });

  it("puts no keyword scope on a word the lexer does not know", () => {
    // The limit, measured: this reports a stale word only where the corpus
    // spells it. Restoring the `moment` rule turns it red.
    // `grammarScopes.test.ts` covers such words by name, `from` as an ordinary
    // name among them, over source it writes itself.
    expect(violations((t) => spuriousKeywordScope(t, KEYWORDS))).toEqual([]);
  });

  it("opens no generic type over a value", () => {
    expect(violations(genericOverValue)).toEqual([]);
  });

  it("colours no built-in type as a union variant", () => {
    expect(violations((t) => builtInAsVariant(t, BUILT_IN_TYPES))).toEqual([]);
  });
});
