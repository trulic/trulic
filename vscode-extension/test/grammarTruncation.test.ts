// THE TRUNCATION INVARIANT.
//
// A structural rule is a stack of begin/end rules, and each one has its own
// unfinished state: a header stopped after `forall`, a binding list stopped
// after a comma, a shape body stopped inside a field, a `verify` row stopped
// inside an `is { … }` group. This derives that axis instead of listing it:
// every prefix of every construct the grammar claims — cut at every character,
// which is a superset of every token boundary — is tokenized with a top-level
// declaration after it. The declaration must carry the exact scope stack it
// carries at the top of a file, so a rule that runs past its own construct
// fails here unwritten.
import { beforeAll, describe, expect, it } from "vitest";
import * as textmate from "vscode-textmate";
import { Token, loadTrulicGrammar, tokenizeWith } from "./tokenizer";

let grammar: textmate.IGrammar;

beforeAll(async () => {
  grammar = await loadTrulicGrammar();
});

/** Headers the quantified contract claims, including the ones the corpus writes. */
const HEADERS = [
  'verify "p" forall (a)',
  'verify "p" fulfills("REQ-14") forall (amount)',
  'verify "p" forall (n: Integer)',
  'verify "p" forall (a, b: Money)',
  'verify "p" forall (n: Integer) where n >= 0',
  'verify "p" fulfills("REQ-1", "REQ-2") forall (a, b: Money) where a >= 0.0',
  'verify "c" forall (amount, rate: Decimal) where rate >= 0.0',
  'verify "no discount leaves the total unchanged" forall (order)',
  'verify "doubling equals self addition" forall (n) where n >= -1000000000 && n <= 1000000000',
  'verify "non-negative rate" forall (amount, rate) where amount >= 0.0 && rate <= 1.0',
  // The three extra shapes, written over lines.
  'verify "p" forall (n)\n  where n >= 0',
  'verify "p" forall (n) where n >= 0\n',
  'verify "p" forall (a,\n  b: Integer)',
  // A header with the trivia the rule takes.
  'verify "p" forall (a, // note\n  b: Integer) // note',
];

/** Quantified blocks, so the sweep also covers every unfinished state of a body. */
const BLOCKS = [
  'verify "p" forall (a) {\n  (a) == a\n}',
  'verify "p" forall (o) {\n  (o) is { Total < 50.00 }\n}',
  'verify "p" forall (a) {\n  (a) == a\n  (a) != a\n}',
  'verify "c" forall (a) {\n  (a) == a\n}',
];

// Every declaration kind that nests a braced body, written the way the
// formatter writes it: the declaration in column 0 and every member indented.
// Each one is cut at every character, so every body in it — and every body
// nested in that body — is swept in every unfinished state it has.
const DECLARATIONS = [
  [
    "an alias with verification",
    [
      "type RadiusKm: Integer",
      '  check value > 0 rejects NotARadius("a radius must be positive")',
      '  verify "boundary" {',
      "    (0) rejects NotARadius",
      "    (1) == 1",
      "  }",
    ],
  ],
  ["a shape", ["shape Order {", "  Total: Money", "  check Total >= 0.0 rejects Bad", "}"]],
  ["an entity", ["entity Account(Id) {", "  Id: Uuid", "  Balance: Money", "}"]],
  ["a union", ["union OrderStatus {", "  Draft", "  Cancelled(Reason: String)", "}"]],
  ["an error", ["error OrderError {", "  InvalidMoney", "  InvalidPayment(Expected: Money)", "}"]],
  ["a trait", ["trait Billable {", "  Total: Money", "}"]],
  [
    "a shape with an example",
    ["shape Order {", "  Total: Money", "  example Draft {", "    Total: 20.00", "  }", "}"],
  ],
  [
    "an entity with an implement block",
    ["entity Order {", "  Total: Money", "  implement Billable {", "    Total = Total", "  }", "}"],
  ],
  [
    "an entity with transitions",
    [
      "entity Order {",
      "  Status: OrderStatus",
      "  transitions on Status {",
      "    Pay(amount: Money) {",
      "      Draft => Paid",
      "        check amount == Total",
      "          rejects OrderError.InvalidPayment { Received: amount }",
      "    }",
      '    verify "lifecycle" {',
      "      Pay(Order.Draft, 20.00) is { Status: OrderStatus.Paid }",
      "    }",
      "  }",
      "}",
    ],
  ],
  [
    "a read model",
    [
      "shape Dashboard {",
      "  Count: Integer",
      "  transitions {",
      "    init { Count: 0 }",
      "    OrderEvent {",
      "      Submitted: _ => with { Count: Count + 1 }",
      "    }",
      '    verify "counts submissions" {',
      "      [OrderEvent.Submitted] is { Count: 1 }",
      "    }",
      "  }",
      "}",
    ],
  ],
  [
    "a function with a body",
    [
      "pure AmountDue(order: Order, discount: Decimal): Money {",
      "  return order.Total * (1.0 - discount);",
      "",
      '  verify "discount applies to the total" {',
      "    (Order.Draft, 0.10) == 18.00",
      "  }",
      "}",
    ],
  ],
  [
    "a verify with a fulfills list",
    [
      "pure Add(a: Integer): Integer {",
      "  return a + 1;",
      "",
      '  verify "adds" fulfills("REQ-1", "REQ-2") {',
      "    (1) == 2",
      "  }",
      "}",
    ],
  ],
  [
    "a verify with an escaped quote in its label",
    [
      "pure Add(a: Integer): Integer {",
      "  return a + 1;",
      "",
      '  verify "adds \\"one\\"" {',
      "    (1) == 2",
      "  }",
      "}",
    ],
  ],
  [
    "a contextual function with a using clause",
    [
      "contextual IsOverdue(order: Order): Boolean",
      "  using [Moment]",
      "{",
      "  return Moment > order.DueAt;",
      "",
      '  verify "judged against the clock" {',
      '    (Order.Draft, moment: "2026-03-02T00:00:00Z") == true',
      "  }",
      "}",
    ],
  ],
] as const satisfies ReadonlyArray<readonly [string, readonly string[]]>;

/** The declaration every case appends. It scopes one way at the top of a file. */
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

const ALL_SOURCES = [...HEADERS, ...BLOCKS, ...DECLARATIONS.map(([, lines]) => lines.join("\n"))];

/** The two declaration lines, which are always the last two. */
function declarationTokens(source: string): Token[] {
  return tokenizeWith(grammar, source).slice(-2).flat();
}

/** One token as `"text"→scope stack`, which is what a violation names. */
function print(token: Token): string {
  return `${JSON.stringify(token.text)}→${token.scopes.join(" ")}`;
}

/**
 * The whole scope stack of every token of the declaration, read at the top of a
 * file. One side of the comparison comes from the subject in a context no rule
 * can be open in; the other from the same declaration after a truncated prefix.
 */
function baseline(): string[] {
  return declarationTokens(DECLARATION).map(print);
}

/** The three anchors, so a baseline that itself went wrong cannot pass a sweep. */
const ANCHORS: ReadonlyArray<readonly [string, string]> = [
  ["pure", "storage.type.function.trulic"],
  ["Other", "entity.name.function.trulic"],
  ["x", "variable.parameter.trulic"],
];

/**
 * The index of the first token that differs. `findIndex` answers -1 when one
 * list is a prefix of the other, which names no token at all, so a list that
 * ran short reports at its own end instead.
 */
function firstDifference(actual: string[], expected: string[]): number {
  const at = actual.findIndex((token, index) => token !== expected[index]);
  return at === -1 ? Math.min(actual.length, expected.length) : at;
}

/** Why this prefix is a violation, or null when it is clean. */
function violation(expected: string[], prefix: string, continuation: string): string | null {
  const actual = declarationTokens(prefix + continuation).map(print);
  if (actual.join("\n") === expected.join("\n")) return null;
  const at = firstDifference(actual, expected);
  return `${actual[at] ?? "(no token)"}, wanted ${expected[at] ?? "(no token)"}`;
}

describe("the mismatch reporter", () => {
  // A failure names the first divergent token. A report that names none sends
  // the reader to the wrong place, so the three shapes are pinned here.
  it.each([
    ["a divergence in the middle", ["a", "X", "c"], ["a", "b", "c"], 1],
    ["a list that ran short", ["a"], ["a", "b"], 1],
    ["a list that ran long", ["a", "b"], ["a"], 1],
  ])("points at the first difference for %s", (_name, actual, expected, at) => {
    expect(firstDifference(actual as string[], expected as string[])).toBe(at);
  });
});

describe("the truncation invariant", () => {
  it("anchors the declaration's scopes at the top of a file", () => {
    // The baseline is derived, so this states what it must hold. A grammar that
    // stopped scoping the declaration everywhere would agree with itself.
    const all = declarationTokens(DECLARATION);
    for (const [text, scope] of ANCHORS) {
      const hit = all.find((t) => t.text.trim() === text);
      expect(hit?.scopes.at(-1), `${text} at the top of a file`).toBe(scope);
    }
  });

  it("sweeps a population the sources define", () => {
    // The source counts are EXACT, because a floor cannot report that the
    // population moved: a source deleted below a floor passes in silence, and
    // any surface that cites the number goes stale with it. The cut count
    // stays a floor, since it follows the length of the text each source
    // holds, and an empty source list is what it reports.
    expect(DECLARATIONS.length).toBe(14);
    expect(HEADERS.length).toBe(14);
    expect(BLOCKS.length).toBe(4);
    expect(ALL_SOURCES.length).toBe(32);
    const count = ALL_SOURCES.reduce((n, s) => n + prefixes(s).length, 0);
    expect(count).toBeGreaterThan(2000);
  });

  it.each(CONTINUATIONS)("hands the declaration back after %s", (_name, continuation) => {
    const expected = baseline();
    const violations: string[] = [];
    for (const source of ALL_SOURCES) {
      for (const prefix of prefixes(source)) {
        const why = violation(expected, prefix, continuation);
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
