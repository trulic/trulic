// THE TRUNCATION INVARIANT.
//
// A structural rule is a stack of begin/end rules, and each one has its own
// unfinished state: a header stopped after `forall`, a binding list stopped
// after a comma, a body stopped inside a row. Three review rounds each found
// one of those by hand, and each fix made the next one reachable, because only
// the states somebody happened to type had a case.
//
// This derives the axis instead of listing it. Every prefix of every header the
// contract claims — cut at every character, which is a superset of every token
// boundary — is tokenized with a declaration after it. The declaration must
// scope exactly as it does at the top of a file, and nothing in it may carry a
// proof or conjecture context. So a rule that runs past its own construct fails
// here whether or not anyone thought to write that prefix down.
import { beforeAll, describe, expect, it } from "vitest";
import * as textmate from "vscode-textmate";
import { Token, loadTrulicGrammar, paintedScope, tokenizeWith } from "./tokenizer";

let grammar: textmate.IGrammar;

beforeAll(async () => {
  grammar = await loadTrulicGrammar();
});

/** Headers the contract claims, including the ones the corpus writes. */
const HEADERS = [
  'proof "p" forall (a)',
  'proof "p" fulfills("REQ-14") forall (amount)',
  'proof "p" forall (n: Integer)',
  'proof "p" forall (a, b: Money)',
  'proof "p" forall (n: Integer) where n >= 0',
  'proof "p" fulfills("REQ-1", "REQ-2") forall (a, b: Money) where a >= 0.0',
  'conjecture "c" forall (amount, rate: Decimal) where rate >= 0.0',
  'proof "no discount leaves the total unchanged" forall (order)',
  'proof "doubling equals self addition" forall (n) where n >= -1000000000 && n <= 1000000000',
  'conjecture "non-negative rate" forall (amount, rate) where amount >= 0.0 && rate <= 1.0',
  // The three extra shapes, written over lines.
  'proof "p" forall (n)\n  where n >= 0',
  'proof "p" forall (n) where n >= 0\n',
  'proof "p" forall (a,\n  b: Integer)',
  // A header with the trivia the rule takes.
  'proof "p" forall (a, // note\n  b: Integer) // note',
];

/** Whole blocks, so the sweep also covers every unfinished state of a body. */
const BLOCKS = [
  'proof "p" forall (a) {\n  (a) == a\n}',
  'proof "p" forall (o) {\n  (o) is { Total < 50.00 }\n}',
  'proof "p" forall (a) {\n  (a) == a\n  (a) != a\n}',
  'conjecture "c" forall (a) {\n  (a) == a\n}',
];

const DECLARATION = "pure Other(x: Integer): Integer\n{ return x; }";

/** What follows the truncated text. The declaration must survive all of these. */
const CONTINUATIONS: ReadonlyArray<readonly [string, string]> = [
  ["a blank line, then a declaration", `\n\n${DECLARATION}`],
  ["a declaration on the next line", `\n${DECLARATION}`],
];

/** Every prefix of `text`, cut at every character. */
function prefixes(text: string): string[] {
  return Array.from({ length: text.length + 1 }, (_, i) => text.slice(0, i));
}

const ALL_SOURCES = [...HEADERS, ...BLOCKS];

/** The expected scope of each token the trailing declaration holds. */
const EXPECTED: ReadonlyArray<readonly [string, string]> = [
  ["pure", "storage.type.function.trulic"],
  ["Other", "entity.name.function.trulic"],
  ["x", "variable.parameter.trulic"],
];

/** The two declaration lines, which are always the last two. */
function declarationTokens(source: string): Token[] {
  return tokenizeWith(grammar, source).slice(-2).flat();
}

/** Why this prefix is a violation, or null when it is clean. */
function violation(prefix: string, continuation: string): string | null {
  const declaration = declarationTokens(prefix + continuation);
  for (const [text, scope] of EXPECTED) {
    const hit = declaration.find((t) => t.text.trim() === text);
    if (!hit) return `no ${JSON.stringify(text)} token`;
    if (paintedScope(hit) !== scope) {
      return `${JSON.stringify(text)} → ${paintedScope(hit)}, wanted ${scope}`;
    }
  }
  const claimed = declaration.filter((t) =>
    t.scopes.some((s) => s.startsWith("meta.proof") || s.startsWith("meta.conjecture")),
  );
  if (claimed.length > 0) {
    return `${JSON.stringify(claimed[0].text)} still carries a quantified context`;
  }
  const leaked = declaration.filter((t) =>
    t.scopes.some((s) => s.startsWith("string.") || s.startsWith("comment.")),
  );
  if (leaked.length > 0) {
    return `${JSON.stringify(leaked[0].text)} → ${paintedScope(leaked[0])} leaked from the prefix`;
  }
  return null;
}

describe("the truncation invariant", () => {
  it("sweeps a population the sources define", () => {
    // A floor, not an exact count. An empty source list would make every sweep
    // below vacuous, and this is what reports that instead of passing on none.
    const count = ALL_SOURCES.reduce((n, s) => n + prefixes(s).length, 0);
    expect(ALL_SOURCES.length).toBeGreaterThan(15);
    expect(count).toBeGreaterThan(700);
  });

  it.each(CONTINUATIONS)("hands the declaration back after %s", (_name, continuation) => {
    const violations: string[] = [];
    for (const source of ALL_SOURCES) {
      for (const prefix of prefixes(source)) {
        const why = violation(prefix, continuation);
        if (why) violations.push(`${JSON.stringify(prefix)}: ${why}`);
      }
    }
    // The first ten, so a failure names the shortest prefix that breaks.
    expect(violations.slice(0, 10)).toEqual([]);
  });

  it("tokenizes every prefix at the end of a file", () => {
    for (const source of ALL_SOURCES) {
      for (const prefix of prefixes(source)) {
        expect(() => tokenizeWith(grammar, prefix)).not.toThrow();
      }
    }
  });
});
