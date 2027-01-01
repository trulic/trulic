// Scope tests for constructs INSIDE a declaration body. The cases in
// `grammar.test.ts` tokenize at the top level, where a shape field, a union
// variant or a verify row never appears, so a body rule that forgets an
// include stays green there. Each case below pins the scope a theme paints on
// one token, or pins that a token carries no such scope.
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { beforeAll, describe, expect, it } from "vitest";
import * as textmate from "vscode-textmate";
import { lexerKeywords, liveTopLevelDeclarationKeywords } from "./compilerFacts";
import {
  Token,
  endsOnItsOwnLine,
  loadTrulicGrammar,
  paintedScope,
  tokenizeWith,
} from "./tokenizer";

/** The committed grammar, read as data rather than tokenized. */
function grammarJson(): { repository: Record<string, Record<string, unknown>> } {
  return JSON.parse(
    readFileSync(join(process.cwd(), "syntaxes", "trulic.tmLanguage.json"), "utf-8"),
  );
}

let grammar: textmate.IGrammar;

it("paints a set literal and treats union after a dot as a member", () => {
  const all = tokens('let both = Set<String> { "read" }.union(grants)');
  expect(scopesOf(all, "Set")).toEqual(["support.type.generic.trulic"]);
  expect(scopesOf(all, "union")).toEqual(["variable.other.member.trulic"]);
});

it.each(["union", "error", "enum"])("distinguishes built-in spellings in a %s variant declaration from type uses", (kind) => {
  const members = kind === "enum" ? ["  Integer = 1", "  Decimal = 2"] : ["  Integer", "  Decimal(Value: Integer)"];
  const all = tokens([`${kind} NumericKind {`, ...members, "}", "pure After(value: Integer): Boolean"].join("\n"));
  const integers = find(all, "Integer");
  expect(integers.map(paintedScope)).toEqual(kind === "enum"
    ? ["variable.other.variant.trulic", "support.type.primitive.trulic"]
    : ["variable.other.variant.trulic", "support.type.primitive.trulic", "support.type.primitive.trulic"]);
  expect(integers.map((token) => token.scopes.includes("meta.declaration.variant.trulic"))).toEqual(kind === "enum"
    ? [true, false] : [true, false, false]);
});

it.each([
  ["tree { Leaf => 0 }", true],
  ["(tree) { Leaf => 0 }", true],
  ["rounded { Leaf => 0 }", true],
  ["rounded HalfUp to 2", false],
  ["with { Size: 1 }", false],
  ['decision "D" { title: "title" }', false],
  ['verify "rows" { (1) == 1 }', false],
])("recognizes fold in return fold %s", (rest, keyword) => {
  const all = tokens(`pure Count(tree: Tree): Integer { return fold ${rest} }`);
  const hits = all.filter(t => /\bfold\b/.test(t.text));
  expect(hits.map(t => paintedScope(t) === "keyword.control.trulic")).toEqual([keyword]);
});

beforeAll(async () => {
  grammar = await loadTrulicGrammar();
});

function tokens(source: string): Token[] {
  return tokenizeWith(grammar, source).flat();
}

/** Every token whose trimmed text equals `text`. */
function find(all: Token[], text: string): Token[] {
  const hits = all.filter((t) => t.text.trim() === text);
  if (hits.length === 0) throw new Error(`no token with the text ${JSON.stringify(text)}`);
  return hits;
}

/** The painted scope of the single token with this text. */
function scopeOf(all: Token[], text: string): string {
  const hits = find(all, text);
  if (hits.length !== 1) {
    throw new Error(`expected one ${JSON.stringify(text)} token, found ${hits.length}`);
  }
  return paintedScope(hits[0]);
}

/** The painted scope of every token with this text, in source order. */
function scopesOf(all: Token[], text: string): string[] {
  return find(all, text).map(paintedScope);
}

/** Every scope on every token with this text. */
function allScopesOn(all: Token[], text: string): string[] {
  return find(all, text).flatMap((t) => t.scopes);
}

/**
 * Every begin/end rule in the grammar as `[path, end]`, nested rules included.
 * A rule reached through a `patterns` list or a capture is as able to run past
 * the file as a repository entry, so both gates below read this one population.
 */
function everyBeginEndRule(): Array<readonly [string, string]> {
  const rules: Array<readonly [string, string]> = [];
  const walk = (node: unknown, path: string): void => {
    if (Array.isArray(node)) return node.forEach((child, i) => walk(child, `${path}[${i}]`));
    if (!node || typeof node !== "object") return;
    const rule = node as Record<string, unknown>;
    if (typeof rule.begin === "string" && typeof rule.end === "string") {
      rules.push([path, rule.end]);
    }
    for (const key of ["patterns", "beginCaptures", "endCaptures", "captures"]) {
      const child = rule[key];
      if (Array.isArray(child)) walk(child, path);
      else if (child && typeof child === "object") {
        for (const [name, value] of Object.entries(child)) walk(value, `${path}.${name}`);
      }
    }
  };
  for (const [name, rule] of Object.entries(grammarJson().repository)) walk(rule, name);
  return rules;
}

/** Whether an end carries one of the grammar's two recovery boundaries. */
function recoveryBoundary(end: string): boolean {
  return end.includes("(?=^(?:@|///|") || end.includes("(?=^[ \\t]*@)");
}

it("marks each destination as a tag across lines", () => {
  const all = tokens("tag Contact propagates redacts blocks [Public,\n  Analytics]");
  expect(scopeOf(all, "blocks")).toBe("keyword.other.blocks.trulic");
  expect(scopeOf(all, "Public")).toBe("entity.name.tag.trulic");
  expect(scopeOf(all, "Analytics")).toBe("entity.name.tag.trulic");
});

it("keeps declaration tags separate from a private function and its return tag", () => {
  const all = tokens("@Secret\nprivate pure Fee(n: Integer): @Public Integer { return n }");
  expect(scopeOf(all, "Secret")).toBe("entity.name.tag.trulic");
  expect(scopeOf(all, "Fee")).toBe("entity.name.function.trulic");
  expect(scopeOf(all, "Public")).toBe("entity.name.tag.trulic");
});

describe("alias declarations with verification", () => {
  const ALIAS = [
    "type RadiusKm: Integer",
    '  check value > 0 rejects NotARadius("a radius must be positive")',
    '  verify "boundary" {',
    "    (0) rejects NotARadius",
    "    (1) == 1",
    "  }",
    '  verify "another radius" {',
    "    (2) == 2",
    "  }",
  ];

  it("keeps the complete header, checks and verify blocks inside the alias", () => {
    const lines = tokenizeWith(grammar, ALIAS.join("\n"));
    expect(lines.map((line) => line.map((token) => token.text).join(""))).toEqual(ALIAS);
    expect(lines.map((line) => line.every((token) => token.scopes.includes("meta.type.trulic"))))
      .toEqual(ALIAS.map(() => true));
    expect(lines.slice(2).map((line) => line.filter((token) => token.text.trim())
      .every((token) => token.scopes.includes("meta.verify.attached.trulic"))))
      .toEqual([true, true, true, true, true, true, true]);
  });

  it("paints the alias boundary operators and both verification headers", () => {
    const all = tokens(ALIAS.join("\n"));
    expect(scopeOf(all, "RadiusKm")).toBe("entity.name.type.trulic");
    expect(scopeOf(all, "Integer")).toBe("support.type.primitive.trulic");
    expect(scopeOf(all, ">")).toBe("keyword.operator.comparison.trulic");
    expect(scopesOf(all, "==")).toEqual(Array(2).fill("keyword.operator.comparison.trulic"));
    expect(scopesOf(all, "verify")).toEqual(Array(2).fill("keyword.declaration.verify.trulic"));
    expect(scopesOf(all, "rejects")).toEqual(Array(2).fill("keyword.control.trulic"));
  });

  it("tokenizes CRLF and LF alias declarations identically", () => {
    expect(tokenizeWith(grammar, ALIAS.join("\r\n"))).toEqual(tokenizeWith(grammar, ALIAS.join("\n")));
  });

  it.each(["", "\n", "/// The next function.\n", "@Audited\n"])(
    "releases the next declaration after %j",
    (separator) => {
      const next = "pure After(x: Integer): Integer\n{ return x; }";
      const actual = tokenizeWith(grammar, `${ALIAS.join("\n")}\n${separator}${next}`).slice(-2);
      expect(actual).toEqual(tokenizeWith(grammar, next));
    },
  );
});

describe("P1 — field types in shape and entity bodies", () => {
  const SHAPE = [
    "shape Order {",
    "  Total: Money",
    "  Items: List<Item>",
    "  Due: Option<Instant>",
    "}",
  ].join("\n");

  it("scopes a domain field type", () => {
    expect(scopeOf(tokens(SHAPE), "Money")).toBe("entity.name.type.custom.trulic");
  });

  it("scopes a generic field type and its argument", () => {
    const all = tokens(SHAPE);
    expect(scopeOf(all, "List")).toBe("support.type.generic.trulic");
    expect(scopeOf(all, "Item")).toBe("entity.name.type.custom.trulic");
    expect(scopeOf(all, "Option")).toBe("support.type.generic.trulic");
    expect(scopeOf(all, "Instant")).toBe("support.type.primitive.trulic");
  });

  it("scopes a field type in an entity body", () => {
    const all = tokens(
      ["entity Account(Id) {", "  Id: Uuid", "  Balance: Money", "  Tags: List<Label>", "}"].join(
        "\n",
      ),
    );
    expect(scopeOf(all, "Uuid")).toBe("support.type.primitive.trulic");
    expect(scopeOf(all, "Money")).toBe("entity.name.type.custom.trulic");
    expect(scopeOf(all, "List")).toBe("support.type.generic.trulic");
    expect(scopeOf(all, "Label")).toBe("entity.name.type.custom.trulic");
  });

  it("keeps the field name a field, not a type", () => {
    const all = tokens(SHAPE);
    expect(allScopesOn(all, "Total:")).toContain("variable.other.field.trulic");
  });
});

describe("P2 — variant names, field names and types in union and error bodies", () => {
  const UNION = [
    "union AuditEvent {",
    "  Draft",
    "  Cancelled(Reason: String)",
    "  UserSeen(OrderId: String, @PII Email: String)",
    "}",
  ].join("\n");

  it("scopes a bare variant as a variant", () => {
    expect(scopeOf(tokens(UNION), "Draft")).toBe("variable.other.variant.trulic");
  });

  it("scopes a variant with a payload as a variant", () => {
    const all = tokens(UNION);
    expect(scopeOf(all, "Cancelled")).toBe("variable.other.variant.trulic");
    expect(scopeOf(all, "UserSeen")).toBe("variable.other.variant.trulic");
  });

  it("scopes a payload field name as a field", () => {
    const all = tokens(UNION);
    expect(scopeOf(all, "Reason")).toBe("variable.other.field.trulic");
    expect(scopeOf(all, "OrderId")).toBe("variable.other.field.trulic");
    expect(scopeOf(all, "Email")).toBe("variable.other.field.trulic");
  });

  it("scopes a payload field type as a type", () => {
    expect(scopesOf(tokens(UNION), "String")).toEqual([
      "support.type.primitive.trulic",
      "support.type.primitive.trulic",
      "support.type.primitive.trulic",
    ]);
  });

  it("scopes the types a union lists as its cases as types, with and without a body (#1241)", () => {
    const bare = tokens("union Payment(Card, Invoice)\n\npure After(x: Integer): Integer");
    expect(scopeOf(bare, "union")).toBe("storage.type.union.trulic");
    expect(scopeOf(bare, "Payment")).toBe("entity.name.union.trulic");
    expect(scopeOf(bare, "Card")).toBe("entity.name.type.custom.trulic");
    expect(scopeOf(bare, "Invoice")).toBe("entity.name.type.custom.trulic");
    expect(scopeOf(bare, "After")).toBe("entity.name.function.trulic");

    const mixed = tokens(
      ["union Tender(Card, List<Money>) {", "  Cash(Amount: Money)", "}"].join("\n"),
    );
    expect(scopeOf(mixed, "Tender")).toBe("entity.name.union.trulic");
    expect(scopeOf(mixed, "Card")).toBe("entity.name.type.custom.trulic");
    expect(scopeOf(mixed, "List")).toBe("support.type.generic.trulic");
    expect(scopeOf(mixed, "Cash")).toBe("variable.other.variant.trulic");
    expect(scopeOf(mixed, "Amount")).toBe("variable.other.field.trulic");
  });

  it("applies the same split in an error body", () => {
    const all = tokens(
      [
        "error OrderError {",
        "  InvalidMoney",
        "  InvalidPayment(Expected: Money, Received: List<Money>)",
        "}",
      ].join("\n"),
    );
    expect(scopeOf(all, "InvalidMoney")).toBe("variable.other.variant.trulic");
    expect(scopeOf(all, "InvalidPayment")).toBe("variable.other.variant.trulic");
    expect(scopeOf(all, "Expected")).toBe("variable.other.field.trulic");
    expect(scopeOf(all, "Received")).toBe("variable.other.field.trulic");
    expect(scopesOf(all, "Money")).toEqual([
      "entity.name.type.custom.trulic",
      "entity.name.type.custom.trulic",
    ]);
    expect(scopeOf(all, "List")).toBe("support.type.generic.trulic");
  });
});

describe("P3 — a comparison never opens a generic type", () => {
  // The repro is `src/Trulic.Compiler.Tests/Formatting/Snapshots/
  // precedence-parens/comparison-inverse.input.trulic`: the predicate row eats
  // the next verify header, because the generic rule ran from `Total <` to the
  // next `>` in the file.
  const REPRO = [
    'pure F(o: Order): Order',
    '  verify "a predicate row" {',
    "    (o) is { Total < 50.00 }",
    "  }",
    '  verify "the next header" {',
    "    (o) is { Total > 10.00 }",
    "  }",
    "{ return o; }",
  ].join("\n");

  it("opens no generic anywhere in the repro", () => {
    const generic = tokens(REPRO).filter((t) =>
      t.scopes.some((s) => s.startsWith("meta.type.generic")),
    );
    expect(generic.map((t) => t.text)).toEqual([]);
  });

  it("scopes the comparison operator as a comparison", () => {
    expect(scopeOf(tokens(REPRO), "<")).toBe("keyword.operator.comparison.trulic");
  });

  it("keeps the following verify header a declaration keyword", () => {
    expect(scopesOf(tokens(REPRO), "verify")).toEqual([
      "keyword.declaration.verify.trulic",
      "keyword.declaration.verify.trulic",
    ]);
  });

  it("still opens a generic for a real type argument list", () => {
    const all = tokens(
      "pure F(a: List<Item>, b: Map<Sku, Integer>, c: Result<Integer, E>, d: Option<Option<T>>): Integer",
    );
    for (const container of ["List", "Map", "Result"]) {
      expect(scopeOf(all, container)).toBe("support.type.generic.trulic");
    }
    expect(scopesOf(all, "Option")).toEqual([
      "support.type.generic.trulic",
      "support.type.generic.trulic",
    ]);
    expect(scopeOf(all, "Item")).toBe("entity.name.type.custom.trulic");
    expect(scopeOf(all, "Sku")).toBe("entity.name.type.custom.trulic");
    expect(scopesOf(all, "Integer")).toEqual([
      "support.type.primitive.trulic",
      "support.type.primitive.trulic",
      "support.type.primitive.trulic",
    ]);
  });
});

describe("P4 — operators inside every body that holds an expression", () => {

  it("paints else if chains in a statement body", () => {
    const all = tokens("pure Pick(n: Integer): Integer {\n  if (n < 0) { return 1 } else if (n == 0) { return 2 }\n  else\n  {\n    return 3\n  }\n}");
    expect(scopesOf(all, "if")).toEqual(Array(2).fill("keyword.control.trulic"));
    expect(scopesOf(all, "else")).toEqual(Array(2).fill("keyword.control.trulic"));
  });

  it.each([
    ["a top-level verify block", ['verify "row" {', "  (1) == 1", "}"]],
    [
      "a verify block in a function body",
      ["pure F(): Integer {", "  return 1;", "", '  verify "row" {', "    (1) == 1", "  }", "}"],
    ],
    ["an example body", ["shape S {", "  example Draft {", "    Total: 1 == 1", "  }", "}"]],
  ])("scopes `==` in %s", (_name, lines) => {
    const all = tokens(lines.join("\n"));
    expect(scopeOf(all, "==")).toBe("keyword.operator.comparison.trulic");
  });

  // The corpus holds no operator directly at a transitions or projection body
  // level, because every row sits inside a nested block. A line-broken header
  // puts one there, and the body rule must colour it like every sibling body.
  it("scopes `=>` at a transitions body level", () => {
    // A `transitions` block only exists inside a shape or an entity body, so
    // the case must nest to reach the rule at all.
    const all = tokens(
      [
        "entity Order(Id) {",
        "  transitions on Status {",
        "    Draft => Paid",
        "  }",
        "}",
      ].join("\n"),
    );
    expect(scopeOf(all, "=>")).toBe("keyword.operator.arrow.trulic");
  });

  // #744: a union declares its own `transitions` block, with no `on Field`,
  // and the one-line arrow, `never ever` and `=> unchanged` forms.
  it("scopes a union's own transitions block", () => {
    const all = tokens(
      [
        "union Door {",
        "  Open",
        "  Shut",
        "",
        "  transitions {",
        "    init Shut",
        "    Close: Open => Shut",
        "    Toggle(force: Boolean): [Open, Shut] => Opening(force)",
        "    Knock: Open => unchanged",
        "    never ever Shut => Open",
        "  }",
        "}",
      ].join("\n"),
    );
    expect(scopeOf(all, "transitions")).toBe("keyword.declaration.transitions.trulic");
    expect(scopeOf(all, "init")).toBe("keyword.declaration.trulic");
    expect(scopeOf(all, "Close")).toBe("entity.name.function.transition.trulic");
    expect(scopeOf(all, "Toggle")).toBe("entity.name.function.transition.trulic");
    expect(scopeOf(all, "Knock")).toBe("entity.name.function.transition.trulic");
    expect(scopeOf(all, "Opening")).toBe("entity.name.type.custom.trulic");
    expect(scopeOf(all, "unchanged")).toBe("constant.language.unchanged.trulic");
    expect(scopeOf(all, "never")).toBe("keyword.declaration.trulic");
    expect(scopeOf(all, "ever")).toBe("storage.modifier.ever.trulic");
    // The variant rule stops at the block: a state named inside it is a type.
    const shut = scopesOf(all, "Shut");
    expect(shut[0]).toBe("variable.other.variant.trulic");
    expect(shut.slice(1)).not.toContain("variable.other.variant.trulic");
    expect(scopesOf(all, "=>")).toEqual([
      "keyword.operator.arrow.trulic",
      "keyword.operator.arrow.trulic",
      "keyword.operator.arrow.trulic",
      "keyword.operator.arrow.trulic",
    ]);
  });

  // #744 PR 4: a whole-record block with a record seed and a group of
  // facts headed by its union's name; a fact head is a pattern (#1241 D16)
  // that names a variant and the names it binds: the whole value after the
  // case, payload fields by position in parentheses, and a closed generic
  // type case with its arguments. One line cannot tell a group's head from a
  // transition's block head, so the head takes the transition scope.
  it("scopes a fact group and its facts", () => {
    const all = tokens(
      [
        "shape Dashboard {",
        "  Visits: Integer",
        "",
        "  transitions {",
        "    init { Visits: 0 }",
        "    VisitEvent {",
        "      Visited evt: _ => with { Visits: Visits + evt.Count }",
        "        check evt.Count > 0 rejects VisitError.Empty",
        "      Ignored: _ => unchanged",
        "      Counted(n, _): _ => with { Visits: Visits + n }",
        "      List<Integer> xs: _ => with { Visits: Visits + xs.Length }",
        "      Paused {",
        "        _ => unchanged",
        "      }",
        "    }",
        "  }",
        "}",
      ].join("\n"),
    );
    expect(scopeOf(all, "VisitEvent")).toBe("entity.name.function.transition.trulic");
    expect(scopeOf(all, "VisitError")).toBe("entity.name.type.custom.trulic");
    expect(scopeOf(all, "Visited")).toBe("entity.name.function.fact.trulic");
    expect(scopesOf(all, "evt")[0]).toBe("variable.parameter.trulic");
    expect(scopeOf(all, "Ignored")).toBe("entity.name.function.fact.trulic");
    expect(scopeOf(all, "Counted")).toBe("entity.name.function.fact.trulic");
    expect(scopesOf(all, "n")[0]).toBe("variable.parameter.trulic");
    expect(scopeOf(all, "List<Integer>")).toBe("entity.name.function.fact.trulic");
    expect(scopesOf(all, "xs")[0]).toBe("variable.parameter.trulic");
    expect(scopeOf(all, "Paused")).toBe("entity.name.function.fact.trulic");
    expect(scopesOf(all, "unchanged")).toEqual([
      "constant.language.unchanged.trulic",
      "constant.language.unchanged.trulic",
    ]);
  });

  // #744: a guarded chain reads `when` on an arrow and closes with the
  // contextual `otherwise rejects`.
  it("scopes a guarded chain and its otherwise", () => {
    const all = tokens(
      [
        "union Job {",
        "  Running",
        "  Dead",
        "",
        "  transitions {",
        "    Fail(attempts: Integer) {",
        "      Running => Dead when attempts >= 3",
        "      otherwise rejects JobError.Retry",
        "    }",
        "  }",
        "}",
      ].join("\n"),
    );
    expect(scopeOf(all, "when")).toBe("keyword.declaration.trulic");
    expect(scopeOf(all, "otherwise")).toBe("storage.modifier.otherwise.trulic");
    expect(scopeOf(all, "rejects")).toBe("keyword.control.trulic");
    expect(scopeOf(all, "Fail")).toBe("entity.name.function.transition.trulic");
  });

  // #744 Q5: a shape's block over a union with its own graph names a
  // transition with no parameters on a line of its own, its clauses
  // indented below (Codex E3).
  it("scopes a parameterless clauses-only transition head", () => {
    const all = tokens(
      [
        "shape Order {",
        "  Status: OrderStatus",
        "",
        "  transitions on Status {",
        "    Ship",
        "      check Total > 0 rejects OrderError.Empty",
        "    Hold  // waits for stock",
        "      fulfills REQ-1",
        "    Pay(amount: Integer)",
        "      with { PaidAmount: amount }",
        "  }",
        "}",
      ].join("\n"),
    );
    expect(scopeOf(all, "Ship")).toBe("entity.name.function.transition.trulic");
    expect(scopeOf(all, "Hold")).toBe("entity.name.function.transition.trulic");
    expect(scopeOf(all, "Pay")).toBe("entity.name.function.transition.trulic");
    expect(scopeOf(all, "check")).toBe("keyword.control.trulic");
    expect(scopeOf(all, "OrderError")).toBe("entity.name.type.custom.trulic");
  });

  // #744 Q5: the parser takes a clauses-only head and its first clause on
  // one line (`Stop with { Level: 0 }`), which the formatter splits.
  it("scopes a one-line clauses-only head followed by its clause", () => {
    const all = tokens(
      [
        "shape Lamp {",
        "  State: Light",
        "",
        "  transitions on State {",
        "    Stop with { Level: 0 }",
        "    Dump check Level > 0 rejects LampError.Empty",
        "    Mark fulfills(\"REQ-2\")",
        "  }",
        "}",
      ].join("\n"),
    );
    expect(scopeOf(all, "Stop")).toBe("entity.name.function.transition.trulic");
    expect(scopeOf(all, "Dump")).toBe("entity.name.function.transition.trulic");
    expect(scopeOf(all, "Mark")).toBe("entity.name.function.transition.trulic");
    expect(scopeOf(all, "check")).toBe("keyword.control.trulic");
  });
});

describe("P5 — number literals the lexer accepts", () => {
  it.each([
    ["1_000", "constant.numeric.decimal.trulic"],
    ["3.141_592", "constant.numeric.decimal.trulic"],
    ["0xDEAD_BEEF", "constant.numeric.hex.trulic"],
    ["007", "constant.numeric.decimal.trulic"],
    [".5", "constant.numeric.decimal.trulic"],
    ["50.00", "constant.numeric.decimal.trulic"],
  ])("scopes %s as one numeric token", (literal, scope) => {
    const all = tokens(`  return ${literal};`);
    // One token, whole literal: a pattern that stops at the first `_` splits
    // the literal in two and fails here.
    expect(scopeOf(all, literal)).toBe(scope);
  });

  it("does not read a member path segment as a leading-dot decimal", () => {
    // The lexer keeps `.` a Dot after an identifier, so `X.5` is a path, not
    // the decimal `.5`.
    const all = tokens("  return state with { X.5: 1 };");
    const numeric = all.filter((t) => t.scopes.some((s) => s.startsWith("constant.numeric")));
    expect(numeric.map((t) => t.text.trim())).toEqual(["1"]);
  });
});

describe("P6 — words the language does not have", () => {
  it.each(["from", "context", "traceId", "moment", "foreach", "in", "and", "or", "exists"])(
    "gives the ordinary name %s no language scope",
    (word) => {
      const all = tokens(`pure F(${word}: String): String\n{ return ${word}; }`);
      const painted = allScopesOn(all, word);
      expect(painted.filter((s) => s.startsWith("keyword."))).toEqual([]);
      expect(painted.filter((s) => s.startsWith("variable.language"))).toEqual([]);
    },
  );

  it("gives the ordinary tag name Logging no capability scope", () => {
    const all = tokens("  return Logging;");
    expect(allScopesOn(all, "Logging")).not.toContain("variable.language.capability.trulic");
  });

  it.each(["Moment", "CauseId", "Collation"])("keeps %s a capability", (name) => {
    const all = tokens(`  using [${name}]`);
    expect(allScopesOn(all, name)).toContain("variable.language.capability.trulic");
  });

  it("distinguishes exact capability labels from ordinary lowercase names", () => {
    const all = tokens(
      ['verify "row" {', '  (Moment: "2024-01-01T00:00:00Z", moment: "old") == 1', "}"].join(
        "\n",
      ),
    );
    const label = (name: string) => {
      const token = all.find((t) => t.text.includes(name));
      if (!token) throw new Error(`no token holds ${name}`);
      return paintedScope(token);
    };
    expect(label("Moment")).toBe("variable.language.capability.trulic");
    expect(label("moment")).toBe("meta.verify.trulic");
  });
});

describe("P7 — the unary bang and the assignment equals", () => {
  it("scopes a unary `!`", () => {
    expect(scopeOf(tokens("  check !it;"), "!")).toBe("keyword.operator.logical.trulic");
  });

  it("scopes the `=` of a let binding", () => {
    expect(scopeOf(tokens("  let x = 1;"), "=")).toBe("keyword.operator.assignment.trulic");
  });

  it("keeps `!=` one comparison operator", () => {
    const all = tokens("  check a != b;");
    expect(scopeOf(all, "!=")).toBe("keyword.operator.comparison.trulic");
  });

  it("keeps `==` and `=>` unchanged", () => {
    expect(scopeOf(tokens("  check a == b;"), "==")).toBe("keyword.operator.comparison.trulic");
    expect(scopeOf(tokens("  return xs.map(x => x);"), "=>")).toBe(
      "keyword.operator.arrow.trulic",
    );
  });
});

describe("P8 — string escapes the lexer accepts", () => {
  const VALID = String.raw`\n \t \r \0 \\ \x41 \u00E9`.split(" ");

  it.each(VALID)("scopes %s as a valid escape", (escape) => {
    const all = tokens(`  let s = "${escape}";`);
    expect(scopeOf(all, escape)).toBe("constant.character.escape.trulic");
  });

  it("scopes an escaped quote as a valid escape", () => {
    const all = tokens(String.raw`  let s = "a\"b";`);
    expect(scopeOf(all, String.raw`\"`)).toBe("constant.character.escape.trulic");
  });

  it.each([String.raw`\q`, String.raw`\z`, String.raw`\1`])(
    "scopes %s as an illegal escape",
    (escape) => {
      const all = tokens(`  let s = "${escape}";`);
      expect(scopeOf(all, escape)).toBe("invalid.illegal.escape.trulic");
    },
  );

  it("scopes a short hex escape as illegal, and its digits as string text", () => {
    // `\x4` has one hex digit; the lexer needs two, so the escape is illegal.
    const all = tokens(String.raw`  let s = "\x4";`);
    expect(scopeOf(all, String.raw`\x`)).toBe("invalid.illegal.escape.trulic");
  });
});

describe("P9 — an import alias", () => {
  const all = () => tokens("import Finance.Common.Rates as R");

  it("scopes the namespace path", () => {
    expect(scopeOf(all(), "Finance.Common.Rates")).toBe("entity.name.namespace.trulic");
  });

  it("scopes `as` as a keyword", () => {
    expect(allScopesOn(all(), "as").some((s) => s.startsWith("keyword."))).toBe(true);
  });

  it("scopes the alias as a namespace alias", () => {
    expect(scopeOf(all(), "R")).toBe("entity.name.namespace.alias.trulic");
  });
});

describe("P10 — a rounding clause broken across lines and contextual rounding modes", () => {
  it.each(["HalfUp", "HalfEven", "HalfDown", "Truncate", "Floor", "Ceiling", "Away"])(
    "scopes `rounded` and %s when `to` is on the next line",
    (mode) => {
      const all = tokens([`  return a / b rounded ${mode}`, "    to 2;"].join("\n"));
      expect(scopeOf(all, "rounded")).toBe("keyword.operator.rounding.trulic");
      expect(scopeOf(all, mode)).toBe("support.constant.rounding-mode.trulic");
    },
  );

  it.each(["HalfUp", "HalfEven", "HalfDown", "Truncate", "Floor", "Ceiling", "Away"])(
    "scopes `rounded`, %s and `to` when the mode starts the next line",
    (mode) => {
      const all = tokens(["  return a / b rounded", `    ${mode} to 2`].join("\n"));
      expect(scopeOf(all, "rounded")).toBe("keyword.operator.rounding.trulic");
      expect(scopeOf(all, mode)).toBe("support.constant.rounding-mode.trulic");
      expect(scopeOf(all, "to")).toBe("keyword.operator.rounding.trulic");
    },
  );

  it("scopes `rounded` after a closing brace when the mode starts the next line", () => {
    const all = tokens(["  return match 1 { _ => 1 / 3 } rounded", "    HalfUp to 2"].join("\n"));
    expect(scopeOf(all, "rounded")).toBe("keyword.operator.rounding.trulic");
    expect(scopeOf(all, "HalfUp")).toBe("support.constant.rounding-mode.trulic");
  });

  it.each([
    ["after `return`", ["pure F(rounded: Integer): Integer {", "  return rounded", "}"]],
    ["alone on its line", ["pure F(rounded: Integer): Integer {", "  return", "    rounded", "}"]],
  ])("leaves a name `rounded` %s at the end of a line an ordinary identifier", (_, lines) => {
    const all = tokens((lines as string[]).join("\n"));
    expect(allScopesOn(all, "rounded")).not.toContain("keyword.operator.rounding.trulic");
  });

  it.each(["HalfUp", "HalfEven", "HalfDown", "Truncate", "Floor", "Ceiling", "Away"])(
    "leaves %s an ordinary identifier outside `rounded`",
    (mode) => {
      const all = tokens(`    ${mode}`);
      expect(scopeOf(all, mode)).not.toBe("support.constant.rounding-mode.trulic");
    },
  );

  it("scopes `?` in a ternary expression", () => {
    const all = tokens("  return x > 0 ? x : 0;");
    expect(scopeOf(all, "?")).toBe("keyword.operator.ternary.trulic");
  });

  it("leaves `it` and `where` uncoloured as ordinary identifiers in function bodies", () => {
    const itTokens = tokens("pure F(it: Integer): Integer {\n  return it;\n}");
    expect(allScopesOn(itTokens, "it")).not.toContain("variable.language.subject.trulic");

    const whereTokens = tokens("pure G(where: Integer): Integer {\n  return where;\n}");
    expect(allScopesOn(whereTokens, "where").filter((s) => s.startsWith("keyword."))).toEqual([]);
  });
});

describe("P11 — built-in error names", () => {
  it.each(["ExternFault", "DaylightSavingFault", "CalendarShiftFault"])(
    "scopes %s as a built-in error type",
    (name) => {
      const all = tokens(`pure F(): Result<Integer, ${name}>`);
      expect(scopeOf(all, name)).toBe("support.type.error.trulic");
    },
  );

  it("leaves a user error name a custom type", () => {
    const all = tokens("pure F(): Result<Integer, OrderError>");
    expect(scopeOf(all, "OrderError")).toBe("entity.name.type.custom.trulic");
  });
});

describe("P11b — the channels of a rejects clause (#751)", () => {
  const SOURCE = [
    "pure Both(i: Integer, d: Integer): WireId",
    "  rejects MathError.DivideByZero | WireId.OutOfRange",
    '  verify "both" {',
    "    (4, 0) rejects MathError.DivideByZero",
    "  }",
    "{",
    "  return i || d;",
    "}",
  ].join("\n");

  it("scopes a lone bar as the channel separator and keeps `||` logical", () => {
    const all = tokens(SOURCE);
    expect(scopeOf(all, "|")).toBe("punctuation.separator.channel.trulic");
    expect(scopeOf(all, "||")).toBe("keyword.operator.logical.trulic");
  });
});

describe("P12 — a declaration keyword outside its structural rule", () => {
  it.each([
    ["shape", "shape Foo<T>"],
    ["union", "union Status Draft, Submitted"],
    ["enum", "enum Status Draft, Submitted"],
    ["trait", "trait Billable"],
    ["error", "error OrderError"],
    ["type", "type Money"],
  ])("scopes `%s` when the declaration has no brace", (keyword, source) => {
    const all = tokens(source);
    expect(allScopesOn(all, keyword).some((s) => s.startsWith("storage.type"))).toBe(true);
  });

  it("scopes `module` and `import` when they are indented", () => {
    const all = tokens(["  module Acme.Billing", "  import Acme.Rates"].join("\n"));
    expect(allScopesOn(all, "module").some((s) => s.startsWith("keyword."))).toBe(true);
    expect(allScopesOn(all, "import").some((s) => s.startsWith("keyword."))).toBe(true);
  });

  it("keeps the structural capture when the declaration is well formed", () => {
    const all = tokens("shape Order {\n}");
    expect(scopeOf(all, "shape")).toBe("storage.type.shape.trulic");
    expect(scopeOf(all, "Order")).toBe("entity.name.struct.trulic");
  });
});

// The `forallBlock` rule comment in `syntaxes/trulic.tmLanguage.json` owns the
// header contract. One group below per clause of it, plus one group pinning the
// layouts it declines, so a decline cannot go stale in silence.
describe("P13 — the `verify … forall` header contract", () => {
  const PROOF = [
    'verify "addition commutes" forall (a, b) {',
    "  it(a, b) == it(b, a)",
    "}",
  ].join("\n");

  it("scopes the `verify` keyword as the verify declaration keyword", () => {
    expect(scopeOf(tokens(PROOF), "verify")).toBe("keyword.declaration.verify.trulic");
  });

  it("scopes the label as a title", () => {
    expect(scopeOf(tokens(PROOF), '"addition commutes"')).toBe(
      "string.quoted.double.title.trulic",
    );
  });

  it("keeps the reason and the rejection claim inside the verification", () => {
    const all = tokens('verify "valid" fulfills("A") because "positive" forall (n) {\n  (n) never rejects\n}');
    expect(scopeOf(all, "because")).toBe("keyword.control.trulic");
    expect(scopeOf(all, '"positive"')).toBe("string.quoted.double.trulic");
    expect(scopeOf(all, "n")).toBe("variable.parameter.trulic");
    expect(allScopesOn(all, "rejects")).toContain("meta.forall.trulic");
  });

  it("scopes `forall` as a control keyword", () => {
    expect(scopeOf(tokens(PROOF), "forall")).toBe("keyword.control.trulic");
  });

  it("scopes each binding as a parameter", () => {
    const all = tokens(PROOF);
    expect(scopeOf(all, "a")).toBe("variable.parameter.trulic");
    expect(scopeOf(all, "b")).toBe("variable.parameter.trulic");
  });

  it("scopes both braces as block punctuation", () => {
    const all = tokens(PROOF);
    expect(scopeOf(all, "{")).toBe("punctuation.section.block.begin.trulic");
    expect(scopeOf(all, "}")).toBe("punctuation.section.block.end.trulic");
  });

  it("puts the block in a forall context, not an example-block one", () => {
    expect(allScopesOn(tokens(PROOF), "==")).toContain("meta.forall.trulic");
    expect(allScopesOn(tokens(PROOF), "==")).not.toContain("meta.verify.trulic");
  });

  it("keeps a row's subject and comparison", () => {
    const all = tokens(PROOF);
    expect(scopesOf(all, "it")).toEqual([
      "variable.language.subject.trulic",
      "variable.language.subject.trulic",
    ]);
    expect(scopeOf(all, "==")).toBe("keyword.operator.comparison.trulic");
  });

  it("scopes a typed binding and its type", () => {
    const all = tokens('verify "p" forall (n: Integer) {\n  (n) == n\n}');
    expect(scopesOf(all, "n")[0]).toBe("variable.parameter.trulic");
    expect(scopeOf(all, "Integer")).toBe("support.type.primitive.trulic");
  });

  it("scopes a custom binding type", () => {
    const all = tokens('verify "p" forall (o: Order) {\n  (o) == o\n}');
    expect(scopeOf(all, "Order")).toBe("entity.name.type.custom.trulic");
  });

  it("scopes a `where` clause and keeps its operands", () => {
    const all = tokens('verify "p" forall (n: Integer) where n >= 0 {\n  (n) == n\n}');
    expect(scopeOf(all, "where")).toBe("keyword.control.trulic");
    expect(scopeOf(all, ">=")).toBe("keyword.operator.comparison.trulic");
    expect(scopeOf(all, "0")).toBe("constant.numeric.decimal.trulic");
  });

  it("hands `fulfills` the requirement scopes", () => {
    const all = tokens('verify "p" fulfills("REQ-1", "REQ-2") forall (a) {\n  (a) == a\n}');
    expect(scopeOf(all, "fulfills")).toBe("keyword.other.trulic");
    expect(scopeOf(all, "REQ-1")).toBe("string.quoted.double.requirement.trulic");
    expect(scopeOf(all, "REQ-2")).toBe("string.quoted.double.requirement.trulic");
  });

  it("opens no generic for a comparison in a `where` clause", () => {
    const all = tokens('verify "p" forall (o) where o.Total < Limit {\n  (o) == o\n}');
    const generic = all.filter((t) => t.scopes.some((s) => s.startsWith("meta.type.generic")));
    expect(generic.map((t) => t.text)).toEqual([]);
    expect(scopeOf(all, "<")).toBe("keyword.operator.comparison.trulic");
  });

  it("scopes a typed `Decimal` header with a `where` clause", () => {
    const all = tokens(
      'verify "c" forall (rate: Decimal) where rate >= 0.0 {\n  (rate) == rate\n}',
    );
    expect(scopeOf(all, "verify")).toBe("keyword.declaration.verify.trulic");
    expect(scopeOf(all, '"c"')).toBe("string.quoted.double.title.trulic");
    expect(scopeOf(all, "forall")).toBe("keyword.control.trulic");
    expect(scopeOf(all, "where")).toBe("keyword.control.trulic");
    expect(scopeOf(all, "Decimal")).toBe("support.type.primitive.trulic");
    expect(scopesOf(all, "rate")[0]).toBe("variable.parameter.trulic");
  });

  it("scopes a forall claim last in a function body", () => {
    const all = tokens(
      [
        "pure Add(a: Decimal, b: Decimal): Decimal {",
        "  return a + b;",
        "",
        '  verify "example" {',
        "    (1.50, 2.50) == 4.00",
        "  }",
        '  verify "commutes" forall (x, y) {',
        "    (x, y) == it(y, x)",
        "  }",
        "}",
      ].join("\n"),
    );
    expect(scopesOf(all, "verify")).toEqual([
      "keyword.declaration.verify.trulic",
      "keyword.declaration.verify.trulic",
    ]);
    expect(scopeOf(all, "x")).toBe("variable.parameter.trulic");
    // The example block keeps its own context; the claim gets the forall one.
    expect(allScopesOn(all, "4.00")).toContain("meta.verify.attached.trulic");
    expect(find(all, "==").map((t) => t.scopes.includes("meta.forall.trulic"))).toEqual([false, true]);
  });

  // The removed keywords are plain identifiers now. The parser reports them
  // with a fix hint, so the grammar must not dress them as declarations.
  it.each(["proof", "conjecture"])("gives the removed `%s` keyword no keyword scope", (word) => {
    const all = tokens(`  ${word} "commutes" forall (x, y) {\n    (x, y) == it(y, x)\n  }`);
    expect(scopeOf(all, word).startsWith("keyword.")).toBe(false);
    expect(all.flatMap((t) => t.scopes).filter((s) => s.startsWith("meta.forall"))).toEqual([]);
  });

  // The contract's last clause. Every layout below sits outside it, so the
  // keyword reaches `#keywords` and no structural scope appears.
  describe("contract: every other layout falls to #keywords", () => {
    function declines(source: string): void {
      const all = tokens(source);
      expect(scopeOf(all, "verify")).toBe("keyword.declaration.trulic");
      expect(all.flatMap((t) => t.scopes).filter((s) => s.startsWith("meta.forall"))).toEqual([]);
    }

    it("declines a header with no label", () => {
      // The formatter always writes a label, and the parser reports a header
      // without one (`NegativeParserTests.VerifyForall_MissingLabel_Fails`).
      declines("pure Identity(n: Integer): Integer {\n  return n;\n\n  verify forall (n) {\n    (n) == n\n  }\n}");
    });

    it("declines a `fulfills` argument that is not a string", () => {
      // The formatter writes a list of strings, and nothing else.
      declines('verify "p" fulfills(Policy.Monotone) forall (a) {\n  (a) == a\n}');
    });

    it("declines a break between the keyword and the label", () => {
      // The contract names three breaks, and this is not one of them. The
      // formatter never writes it either.
      declines('verify\n  "label" forall (a) {\n  (a) == a\n}');
    });
  });

  // The first two of the contract's three extra shapes: a break after the
  // bindings' `)`, and a break after the `where` expression.
  describe("contract: a break after the bindings or after the `where`", () => {
    // The header scopes, the body opens on the right brace, and the block ends
    // on the right one. The declaration after it recovers, which is what a rule
    // that ran past the end would break.
    function scopesTheSplitHeader(lines: string[]): void {
      const all = tokens([...lines, "pure After(): Integer", "{ return 1; }"].join("\n"));
      expect(scopeOf(all, "verify")).toBe("keyword.declaration.verify.trulic");
      expect(scopeOf(all, '"p"')).toBe("string.quoted.double.title.trulic");
      expect(scopeOf(all, "forall")).toBe("keyword.control.trulic");
      expect(scopeOf(all, "where")).toBe("keyword.control.trulic");
      expect(scopeOf(all, ">=")).toBe("keyword.operator.comparison.trulic");
      // The first brace of each kind is the block's own; the trailing ones
      // belong to the function that follows.
      expect(scopesOf(all, "{")[0]).toBe("punctuation.section.block.begin.trulic");
      expect(scopesOf(all, "}")[0]).toBe("punctuation.section.block.end.trulic");
      expect(scopeOf(all, "==")).toBe("keyword.operator.comparison.trulic");
      expect(scopeOf(all, "After")).toBe("entity.name.function.trulic");
    }

    it("scopes a header that breaks before `where`", () => {
      scopesTheSplitHeader(['verify "p" forall (n)', "  where n >= 0 {", "  (n) == n", "}"]);
    });

    it("scopes a header that breaks before `{`", () => {
      scopesTheSplitHeader(['verify "p" forall (n) where n >= 0', "{", "  (n) == n", "}"]);
    });

    it("scopes a header that breaks at both points", () => {
      scopesTheSplitHeader(['verify "p" forall (n)', "  where n >= 0", "{", "  (n) == n", "}"]);
    });

    // `src/Trulic.Compiler.Tests.E2E/probes/839-pattern-edge-in-the-value-site-walk/
    // PatternEdge.trulic`, line 58. CI asserts this module is clean.
    const PATTERN_EDGE = [
      "pure ClassifyUnderAWhere(s: Signal): Integer {",
      "  return 0;",
      "",
      '  verify "classify is non-negative" forall (s: Signal)',
      "    where (match s { Ready(4 / 2) => 0",
      "      _ => 0 }) == 0 {",
      "    (s) >= 0",
      "  }",
      "}",
    ].join("\n");

    it("scopes the header of the PatternEdge probe", () => {
      const all = tokens(PATTERN_EDGE);
      expect(scopeOf(all, "verify")).toBe("keyword.declaration.verify.trulic");
      expect(scopeOf(all, '"classify is non-negative"')).toBe(
        "string.quoted.double.title.trulic",
      );
      expect(scopeOf(all, "forall")).toBe("keyword.control.trulic");
      expect(scopeOf(all, "where")).toBe("keyword.control.trulic");
      // Index 1 is the `forall` binding's type; index 0 is the parameter's.
      expect(scopesOf(all, "Signal")[1]).toBe("entity.name.type.custom.trulic");
    });

    it("stops the PatternEdge body at the `match` brace, and recovers after it", () => {
      // The body opens on the first `{` after the bindings, and a `where`
      // expression may hold one, which no TextMate pattern can count past.
      const all = tokens(PATTERN_EDGE);
      const row = find(all, "(s)").at(-1);
      expect(row?.scopes ?? []).not.toContain("meta.forall.trulic");
      expect(scopeOf(all, ">=")).toBe("keyword.operator.comparison.trulic");
      expect(scopeOf(all, "return")).toBe("keyword.control.trulic");
    });
  });

  // A header under the keys of someone who types it is incomplete on almost
  // every keystroke. The rule commits at the bindings' `)`, so it must give the
  // rest of the file back when the `{` never arrives.
  describe("contract: an incomplete header while typing", () => {
    const INCOMPLETE = [
      'verify "incomplete" forall (a)',
      "",
      "pure Other(x: Integer): Integer",
      "{ return x; }",
    ].join("\n");

    it("hands the next declaration back to the root", () => {
      const all = tokens(INCOMPLETE);
      expect(scopeOf(all, "pure")).toBe("storage.type.function.trulic");
      expect(scopeOf(all, "Other")).toBe("entity.name.function.trulic");
      expect(scopesOf(all, "x")[0]).toBe("variable.parameter.trulic");
      expect(scopesOf(all, "Integer")).toEqual([
        "support.type.primitive.trulic",
        "support.type.primitive.trulic",
      ]);
    });

    it("puts no forall context on the next declaration", () => {
      const proofScoped = tokens(INCOMPLETE)
        .filter((t) => t.scopes.includes("meta.forall.trulic"))
        .map((t) => t.text);
      expect(proofScoped.join("")).not.toContain("Other");
      expect(proofScoped.join("")).not.toContain("return");
    });

    // A binding list is unfinished on every keystroke between `(` and `)`, so
    // it needs the same exits the header has.
    it.each([
      ["an open binding list", 'verify "p" forall ('],
      ["a trailing comma", 'verify "p" forall (a,'],
    ])("hands the next declaration back from %s", (_name, header) => {
      const all = tokens([header, "", "pure Other(x: Integer): Integer", "{ return x; }"].join("\n"));
      expect(scopeOf(all, "pure")).toBe("storage.type.function.trulic");
      expect(scopeOf(all, "Other")).toBe("entity.name.function.trulic");
      const claimed = all.filter((t) => t.scopes.includes("meta.forall.trulic")).map((t) => t.text);
      expect(claimed.join("")).not.toContain("Other");
    });

    it("stops at a declaration keyword with no blank line between", () => {
      const all = tokens(
        ['verify "incomplete" forall (a)', "pure Other(x: Integer): Integer", "{ return x; }"].join(
          "\n",
        ),
      );
      expect(scopeOf(all, "Other")).toBe("entity.name.function.trulic");
      expect(scopesOf(all, "x")[0]).toBe("variable.parameter.trulic");
    });
  });

  describe("contract: the binding list, and what the header may hold", () => {
    it("scopes a binding list that breaks after a comma", () => {
      // The third extra shape the contract names.
      const all = tokens(['verify "p" forall (a,', "  b: Integer) {", "  (a, b) == a", "}"].join("\n"));
      expect(scopeOf(all, "verify")).toBe("keyword.declaration.verify.trulic");
      expect(scopesOf(all, "a")[0]).toBe("variable.parameter.trulic");
      expect(scopeOf(all, "b")).toBe("variable.parameter.trulic");
      expect(scopeOf(all, "Integer")).toBe("support.type.primitive.trulic");
      expect(scopeOf(all, "{")).toBe("punctuation.section.block.begin.trulic");
    });

    it("scopes an escaped quote in the label", () => {
      // The lexer accepts `\"` inside a string, so a label may hold one.
      const all = tokens('verify "the \\"strict\\" bound" forall (a) {\n  (a) == a\n}');
      expect(scopeOf(all, "verify")).toBe("keyword.declaration.verify.trulic");
      expect(scopeOf(all, "strict")).toBe("string.quoted.double.title.trulic");
      // The title reports a bad escape exactly as an ordinary string does.
      expect(scopesOf(all, '\\"')).toEqual([
        "constant.character.escape.trulic",
        "constant.character.escape.trulic",
      ]);
    });

    it("scopes an escaped quote in a `fulfills` reference", () => {
      const all = tokens('verify "p" fulfills("REQ-\\"1\\"") forall (a) {\n  (a) == a\n}');
      expect(scopeOf(all, "verify")).toBe("keyword.declaration.verify.trulic");
      expect(scopeOf(all, "fulfills")).toBe("keyword.other.trulic");
    });

    it("keeps a `{` inside a header comment out of the block", () => {
      // The parser discards the comment, so the body opens on the later brace.
      const all = tokens(
        ['verify "p" forall (x) // {', "{", "  (x) == x", "}", "pure After(): Integer", "{ return 1; }"].join("\n"),
      );
      expect(scopeOf(all, "// {")).toBe("comment.line.double-slash.trulic");
      expect(scopesOf(all, "{")[0]).toBe("punctuation.section.block.begin.trulic");
      expect(scopeOf(all, "After")).toBe("entity.name.function.trulic");
    });

    it("scopes an upper-case binding name as a parameter", () => {
      // A binding may be upper case. It is still a binding, not a type.
      const all = tokens('verify "p" forall (X: Integer, Y) {\n  (X, Y) == X\n}');
      expect(scopesOf(all, "X")[0]).toBe("variable.parameter.trulic");
      expect(scopesOf(all, "Y")[0]).toBe("variable.parameter.trulic");
      expect(scopeOf(all, "Integer")).toBe("support.type.primitive.trulic");
    });

    it("declines a block after a statement on its line, exactly as the `verify` rule does", () => {
      // The formatter writes each block on its own line, so the contract does
      // not claim this layout. Both structural rules anchor to the line start,
      // so both decline. The case pins the parity with `verify`.
      const proofAll = tokens('pure F(x: Integer): Integer { return x; verify "p" forall (x) { (x) == x } }');
      const verifyAll = tokens('pure F(x: Integer): Integer { return x; verify "v" { (1) == 1 } }');
      expect(scopeOf(proofAll, "verify")).toBe("keyword.declaration.trulic");
      expect(scopeOf(verifyAll, "verify")).toBe("keyword.declaration.trulic");
    });
  });

  // Layouts outside the contract. Each case asserts what the rule does there,
  // not a rosier version, so a later widening turns the case red and gets read.
  describe("contract: a layout outside it, pinned", () => {
    it("ends the header at a blank line before the `{`", () => {
      const all = tokens(
        ['verify "p" forall (x)', "", "{", "  (x) == x", "}", "pure After(): Integer", "{ return 1; }"].join("\n"),
      );
      // The header scopes. The body does not open, and nothing below is claimed.
      expect(scopeOf(all, "verify")).toBe("keyword.declaration.verify.trulic");
      expect(scopesOf(all, "{")[0]).not.toBe("punctuation.section.block.begin.trulic");
      expect(scopeOf(all, "After")).toBe("entity.name.function.trulic");
    });

    it("ends the header at a blank line before the `where`", () => {
      const all = tokens(
        ['verify "p" forall (x)', "", "  where x >= 0 {", "  (x) == x", "}", "pure After(): Integer", "{ return 1; }"].join("\n"),
      );
      expect(scopeOf(all, "verify")).toBe("keyword.declaration.verify.trulic");
      expect(scopesOf(all, "{")[0]).not.toBe("punctuation.section.block.begin.trulic");
      expect(scopeOf(all, "After")).toBe("entity.name.function.trulic");
    });

    it("declines a block comment before the binding list", () => {
      const all = tokens('verify "p" /* note */ forall (a) {\n  (a) == a\n}');
      expect(scopeOf(all, "verify")).toBe("keyword.declaration.trulic");
      expect(all.flatMap((t) => t.scopes).filter((s) => s.startsWith("meta.forall"))).toEqual([]);
    });

    it("recovers an unfinished brace under a verify body and under a forall body alike", () => {
      // The shared `#block` takes the column-0 exit, so a brace left open under
      // a `verify` row hands the declaration below back exactly as one left
      // open under a quantified row does.
      const rows = ["    (a) is { Total: 1", "", "pure After(): Integer", "{ return 1; }"];
      const shared = tokens(['  verify "v" {', ...rows].join("\n"));
      expect(scopeOf(shared, "After")).toBe("entity.name.function.trulic");
      const quantified = tokens(['  verify "p" forall (a) {', ...rows].join("\n"));
      expect(scopeOf(quantified, "After")).toBe("entity.name.function.trulic");
    });

    it("gives a binding type that breaks over lines no type scope", () => {
      // The colon owns the type up to the line end, so a generic argument on
      // the next line reads as another binding.
      const all = tokens('verify "p" forall (m: Map<String,\n  Integer>) {\n  (m) == m\n}');
      expect(scopeOf(all, "Map")).toBe("support.type.generic.trulic");
      expect(scopeOf(all, "Integer")).toBe("variable.parameter.trulic");
    });
  });

  it("keeps a `{` inside a header comment or a binding list comment out of the scopes", () => {
    const all = tokens('verify "p" forall (a, // use this\n  b: Integer) {\n  (a, b) == a\n}');
    expect(scopeOf(all, "// use this")).toBe("comment.line.double-slash.trulic");
    expect(scopeOf(all, "b")).toBe("variable.parameter.trulic");
    expect(scopeOf(all, "Integer")).toBe("support.type.primitive.trulic");
  });

  it("keeps a `public extern` declaration out of an incomplete header", () => {
    const all = tokens('verify "p" forall (a)\npublic extern After(x: Integer): Integer');
    expect(scopeOf(all, "After")).toBe("entity.name.function.trulic");
    expect(scopeOf(all, "public")).toBe("storage.modifier.trulic");
  });

  it("keeps an escaped quote inside one requirement string", () => {
    const all = tokens('verify "p" fulfills("REQ-\\"1\\"") forall (a) {\n  (a) == a\n}');
    expect(scopeOf(all, 'fulfills')).toBe("keyword.other.trulic");
    expect(scopeOf(all, "REQ-")).toBe("string.quoted.double.requirement.trulic");
    expect(scopesOf(all, '\\"')).toEqual([
      "constant.character.escape.trulic",
      "constant.character.escape.trulic",
    ]);
  });

  it("ends an unterminated string at the line, as the lexer does", () => {
    // `Lexer.cs` stops a string literal at `\n` and reports
    // `UnterminatedString`; its help says "a newline ends it". Without the same
    // bound here, an unterminated string swallowed every line below it.
    const all = tokens('verify "p" forall (a) where a == "open\npure Other(x: Integer): Integer\n{ return x; }');
    expect(scopeOf(all, "pure")).toBe("storage.type.function.trulic");
    expect(scopeOf(all, "Other")).toBe("entity.name.function.trulic");
    const leaked = all.filter((t) => t.scopes.some((s) => s.startsWith("string.")));
    expect(leaked.map((t) => t.text.trim()).join("")).not.toContain("Other");
  });

  it("keeps a blank line inside a body from closing the block", () => {
    // The body takes the declaration exits but not the blank-line exit, because
    // a blank line between two rows is legal.
    const all = tokens('verify "p" forall (a) {\n  (a) == a\n\n  (a) != a\n}');
    expect(allScopesOn(all, "!=")).toContain("meta.forall.trulic");
    expect(scopeOf(all, "}")).toBe("punctuation.section.block.end.trulic");
  });

  it("reports a bad escape inside a title", () => {
    // Before the structural rule the title reached `#strings` and kept this
    // feedback. It keeps it now.
    const all = tokens('verify "bad \\q here" forall (a) {\n  (a) == a\n}');
    expect(scopeOf(all, "\\q")).toBe("invalid.illegal.escape.trulic");
    expect(scopeOf(all, '"bad')).toBe("string.quoted.double.title.trulic");
  });

  it("scopes an annotation in a `where` clause", () => {
    // A `where` clause is an expression, and the body already scopes one.
    const all = tokens('verify "p" forall (a) where a tagged @Audited {\n  (a) == a\n}');
    expect(scopeOf(all, "Audited")).toBe("entity.name.tag.trulic");
    expect(scopeOf(all, "{")).toBe("punctuation.section.block.begin.trulic");
  });

  it("keeps a `}` in a header comment from closing the block", () => {
    const all = tokens(
      ['verify "p" forall (x) // }', "{", "  (x) == x", "}", "pure After(): Integer", "{ return 1; }"].join("\n"),
    );
    expect(scopeOf(all, "// }")).toBe("comment.line.double-slash.trulic");
    expect(scopesOf(all, "{")[0]).toBe("punctuation.section.block.begin.trulic");
    expect(allScopesOn(all, "==")).toContain("meta.forall.trulic");
    expect(scopeOf(all, "After")).toBe("entity.name.function.trulic");
  });

  it.each([
    ["a signature clause", "check x > 0"],
    ["an annotated declaration", "@Audited shape After {"],
  ])("ends an incomplete header at %s", (_name, line) => {
    const all = tokens(['verify "p" forall (a)', line, "  Total: Money", "}"].join("\n"));
    const claimed = all.filter((t) => t.scopes.includes("meta.forall.trulic")).map((t) => t.text);
    expect(claimed.join("")).not.toContain("After");
    expect(claimed.join("")).not.toContain("check");
  });

  it("keeps every word of the recovery boundary a lexer keyword", () => {
    // The boundary list is hand-written in the grammar. `Token.Keywords` is the
    // other side of the comparison, so a word that leaves the lexer fails here.
    // A scan finds every rule that carries the boundary, so a new one cannot
    // arrive unnamed, and all of them must carry the same list.
    const keywords = lexerKeywords();
    const ends = Object.entries(grammarJson().repository)
      .map(([name, rule]) => [name, String(rule.end ?? "")] as const)
      .filter(([, end]) => end.includes("(?=^[ \\t]*@)"));
    expect(ends.map(([name]) => name).sort()).toEqual([
      "forallBindingList",
      "forallBlock",
      "fulfillsCall",
      "quantifiedBlockBody",
      "quantifiedNestedBlock",
    ]);
    const lists = ends.map(([, end]) => /\(\?:([a-z|]+)\)/.exec(end)?.[1] ?? "");
    expect(new Set(lists).size).toBe(1);
    const words = lists[0].split("|");
    expect(words.length).toBeGreaterThan(15);
    expect(words.filter((w) => !keywords.has(w))).toEqual([]);
  });

  it("keeps a `{` inside a `where` string out of the block", () => {
    // A string is a legal operand, and it may hold a brace. The brace inside it
    // does not open the body.
    const all = tokens(
      'verify "p" forall (s) where s == "a{b" {\n  (s) != s\n}\npure After(): Integer\n{ return 1; }',
    );
    expect(scopeOf(all, "verify")).toBe("keyword.declaration.verify.trulic");
    expect(scopeOf(all, "a{b")).toBe("string.quoted.double.trulic");
    expect(scopesOf(all, "{")[0]).toBe("punctuation.section.block.begin.trulic");
    expect(scopeOf(all, "!=")).toBe("keyword.operator.comparison.trulic");
    expect(scopesOf(all, "}")[0]).toBe("punctuation.section.block.end.trulic");
    expect(scopeOf(all, "After")).toBe("entity.name.function.trulic");
  });

  it("keeps a `fulfills` list of two strings", () => {
    const all = tokens('verify "p" fulfills("REQ-1", "REQ-2") forall (a) {\n  (a) == a\n}');
    expect(scopeOf(all, "verify")).toBe("keyword.declaration.verify.trulic");
    expect(scopeOf(all, ",")).toBe("punctuation.separator.comma.trulic");
  });

  it("holds a generic the `where` heuristic opens inside the header", () => {
    // The generic rule needs an upper-case name after `<` and a `>` later on
    // the same line. A `where` clause can hold both, and then the header reads
    // `Total <` as an argument list. The body rule owns the `{`, so the damage
    // cannot leave the header line: the rows and the closing brace still scope.
    const source = ['verify "p" forall (o) where Total < Limit and Count > 3 {', "  (o) == o", "}"];
    const all = tokens(source.join("\n"));
    const belowTheHeader = tokenizeWith(grammar, source.join("\n")).slice(1).flat();
    expect(
      belowTheHeader.flatMap((t) => t.scopes).filter((s) => s.startsWith("meta.type.generic")),
    ).toEqual([]);
    expect(scopeOf(all, "==")).toBe("keyword.operator.comparison.trulic");
    expect(scopeOf(all, "}")).toBe("punctuation.section.block.end.trulic");
    expect(scopeOf(all, "{")).toBe("punctuation.section.block.begin.trulic");
  });
});

describe("P14 — the verify header contract", () => {
  // `DocBuilder.BuildVerifyBlock` writes `verify "<label>" [fulfills(...)] {` on
  // one line, and the label is not optional: `Parser.ParseVerifyHeader` calls
  // `Expect(TokenKind.StringLiteral)`. Both verify rules scope that shape.
  const STANDALONE = ['verify "counts the rows" {', "  (1) == 1", "}"].join("\n");
  const ATTACHED = [
    "pure Add(a: Integer): Integer {",
    "  return a + 1;",
    "",
    '  verify "counts the rows" {',
    "    (1) == 1",
    "  }",
    "}",
  ].join("\n");

  it.each([
    ["an example", ["shape S {", "  /// A fixture.", "  example One { Value: 1 }", "}"].join("\n")],
    ["a named transition", ["transitions on Status {", "  /// Advances.", "  Go() { A => B }", "}"].join("\n")],
    ["a nested verify", ["pure F(): Integer {", "  return 1;", "", "  /// Checks F.", '  verify "one" { (1) == 1 }', "}"].join("\n")],
    ["a forall claim", ["pure F(n: Integer): Integer {", "  return n;", "", "  /// Holds for every n.", '  verify "same" forall (n) { (n) == n }', "}"].join("\n")],
    ["a tag declaration", ["/// Personal data.", "tag PII propagates"].join("\n")],
    ["a transitions block", ["shape S {", "  Status: Status", "  /// The lifecycle.", "  transitions on Status {", "    Go: A => B", "  }", "}"].join("\n")],
  ])("scopes a doc comment on %s", (_name, source) => {
    const doc = tokens(source).find((token) => token.text.includes("///"));
    expect(doc).toBeDefined();
    expect(paintedScope(doc!)).toBe("comment.line.documentation.trulic");
  });

  it.each([
    ["a standalone header", STANDALONE, "meta.verify.trulic"],
    ["a header in a function body", ATTACHED, "meta.verify.attached.trulic"],
  ])("scopes %s", (_name, source, context) => {
    const all = tokens(source);
    expect(scopeOf(all, "verify")).toBe("keyword.declaration.verify.trulic");
    expect(scopeOf(all, '"counts the rows"')).toBe("string.quoted.double.title.trulic");
    // The header's brace is the last `{`; a function body's brace takes no scope.
    expect(scopesOf(all, "{").at(-1)).toBe("punctuation.section.block.begin.trulic");
    expect(scopesOf(all, "}")[0]).toBe("punctuation.section.block.end.trulic");
    expect(allScopesOn(all, "==")).toContain(context);
  });

  it("puts both rules under one `meta.verify` context", () => {
    // A theme selects on the dotted prefix, so the attached rule's longer name
    // answers `meta.verify` as well. The two names keep the contexts apart.
    for (const source of [STANDALONE, ATTACHED]) {
      const carried = allScopesOn(tokens(source), "==").filter((s) => s.startsWith("meta.verify"));
      expect(carried.length).toBe(1);
    }
  });

  it("scopes an escaped quote in the label", () => {
    const all = tokens(['verify "a \\"quoted\\" case" {', "  (1) == 1", "}"].join("\n"));
    expect(scopeOf(all, "verify")).toBe("keyword.declaration.verify.trulic");
    expect(scopesOf(all, '\\"')).toEqual([
      "constant.character.escape.trulic",
      "constant.character.escape.trulic",
    ]);
    // The escape does not end the label, so the row below still scopes.
    expect(scopeOf(all, "==")).toBe("keyword.operator.comparison.trulic");
    expect(scopesOf(all, "}")[0]).toBe("punctuation.section.block.end.trulic");
  });

  it("scopes a `fulfills` list of two references", () => {
    // `docs/language-reference.md` attaches the clause to a verify header:
    // `verify "Heavy Surcharge" fulfills("SPEC-104-B", "GH-123") {`.
    const all = tokens(
      ['verify "counts" fulfills("SPEC-104-B", "GH-123") {', "  (1) == 1", "}"].join("\n"),
    );
    expect(scopeOf(all, "verify")).toBe("keyword.declaration.verify.trulic");
    expect(scopeOf(all, '"counts"')).toBe("string.quoted.double.title.trulic");
    expect(scopeOf(all, "fulfills")).toBe("keyword.other.trulic");
    expect(scopesOf(all, "SPEC-104-B")).toEqual(["string.quoted.double.requirement.trulic"]);
    expect(scopesOf(all, "GH-123")).toEqual(["string.quoted.double.requirement.trulic"]);
    expect(scopeOf(all, ",")).toBe("punctuation.separator.comma.trulic");
    expect(scopesOf(all, "{")[0]).toBe("punctuation.section.block.begin.trulic");
    expect(allScopesOn(all, "==")).toContain("meta.verify.trulic");
  });

  it("scopes an escaped quote inside one requirement", () => {
    const all = tokens(
      ['verify "counts" fulfills("REQ-\\"1\\"") {', "  (1) == 1", "}"].join("\n"),
    );
    expect(scopeOf(all, "fulfills")).toBe("keyword.other.trulic");
    expect(scopeOf(all, "REQ-")).toBe("string.quoted.double.requirement.trulic");
    expect(scopesOf(all, '\\"')).toEqual([
      "constant.character.escape.trulic",
      "constant.character.escape.trulic",
    ]);
    expect(scopesOf(all, "}")[0]).toBe("punctuation.section.block.end.trulic");
  });

  it("scopes a `fulfills` list on a header in a function body", () => {
    const all = tokens(
      [
        "pure Add(a: Integer): Integer {",
        "  return a + 1;",
        "",
        '  verify "counts" fulfills("REQ-1") {',
        "    (1) == 2",
        "  }",
        "}",
      ].join("\n"),
    );
    expect(scopeOf(all, "fulfills")).toBe("keyword.other.trulic");
    expect(scopeOf(all, "REQ-1")).toBe("string.quoted.double.requirement.trulic");
    expect(allScopesOn(all, "==")).toContain("meta.verify.attached.trulic");
  });

  it("scopes the one-line block the formatter writes for a block with no row", () => {
    const all = tokens('verify "nothing to say" { }');
    expect(scopeOf(all, "{")).toBe("punctuation.section.block.begin.trulic");
    expect(scopeOf(all, "}")).toBe("punctuation.section.block.end.trulic");
  });

  // The contract's last clause. Every layout below sits outside it, so the
  // keyword reaches `#keywords` and no verify context appears.
  describe("contract: every other layout falls to #keywords", () => {
    function declines(source: string): void {
      const all = tokens(source);
      expect(scopeOf(all, "verify")).toBe("keyword.declaration.trulic");
      expect(all.flatMap((t) => t.scopes).filter((s) => s.startsWith("meta.verify"))).toEqual([]);
    }

    it("declines a header with no label", () => {
      // `samples/bad/verify-transition-missing-name.trulic` is this program,
      // and the parser refuses it.
      declines(["verify {", "  (1) == 1", "}"].join("\n"));
    });

    it("declines a `fulfills` argument that is not a string", () => {
      declines(['verify "labelled" fulfills(REQ) {', "  (1) == 1", "}"].join("\n"));
    });

    it("declines a header broken between the keyword and the label", () => {
      declines(["verify", '  "labelled" {', "  (1) == 1", "}"].join("\n"));
    });

    it("declines a header broken between the label and the brace", () => {
      declines(['verify "labelled"', "{", "  (1) == 1", "}"].join("\n"));
    });
  });
});

describe("P15 — the recovery exit every declaration body takes", () => {
  // The exit is one lookahead: a line that opens a top-level construct in
  // column 0. The formatter indents every member of every body, so a body can
  // never hold one, and a stack of unclosed bodies unwinds on that one line.
  const TAIL = ["pure After(x: Integer): Integer", "{ return x; }"];

  /** The declaration below an unfinished body scopes as it does at the top. */
  function recovers(body: string[], separator: string[]): void {
    const all = tokens([...body, ...separator, ...TAIL].join("\n"));
    expect(scopeOf(all, "After")).toBe("entity.name.function.trulic");
    expect(scopesOf(all, "x")[0]).toBe("variable.parameter.trulic");
    const leaked = find(all, "After")[0].scopes.filter(
      (s) => s.startsWith("meta.") && s !== "meta.function.trulic",
    );
    expect(leaked).toEqual([]);
  }

  const UNFINISHED: ReadonlyArray<readonly [string, string[]]> = [
    ["a shape", ["shape Order {", "  Total: Money"]],
    ["an entity", ["entity Account(Id) {", "  Id: Uuid"]],
    ["a union", ["union OrderStatus {", "  Draft"]],
    ["an error", ["error OrderError {", "  InvalidMoney"]],
    ["a trait", ["trait Billable {", "  Total: Money"]],
    ["an example", ["shape Order {", "  example Draft {", "    Total: 20.00"]],
    ["an implement block", ["entity Order {", "  implement Billable {", "    Total = Total"]],
    [
      "a transitions body",
      ["entity Order {", "  transitions on Status {", "    Pay(a: Money) {", "      Draft => Paid"],
    ],
    ["a verify body", ['  verify "v" {', "    (a) is { Total: 1"]],
    ["a nested block", ["shape Order {", "  check Total > 0 rejects Bad { Field: 1"]],
    ["a parameter list", ["pure Add(a: Integer"]],
    // `#using` is reachable from a transitions body alone, so the case opens one.
    ["a using list", ["entity Order {", "  transitions on Status {", "    using [Moment"]],
  ];

  it.each(UNFINISHED)("hands the next declaration back from %s", (_name, body) => {
    recovers(body, [""]);
    recovers(body, []);
  });

  // The other half of the contract. Each word below opens a line INSIDE a body,
  // so the boundary must not hold it.
  it("keeps a transitions body open over its own clause words", () => {
    const all = tokens(
      [
        "entity Order {",
        "  Status: OrderStatus",
        "  transitions on Status {",
        "    Pay(amount: Money) {",
        "      Draft => Paid",
        "        check amount == Total",
        "          rejects OrderError.Bad",
        "    }",
        '    verify "lifecycle" {',
        "      Pay(Order.Draft, 20.00) is { Status: OrderStatus.Paid }",
        "    }",
        "  }",
        "}",
      ].join("\n"),
    );
    for (const word of ["check", "rejects", "verify"]) {
      expect(allScopesOn(all, word), word).toContain("meta.transitions.trulic");
    }
  });

  it("keeps a shape body open over its member blocks", () => {
    const all = tokens(
      [
        "shape Order {",
        "  Total: Money",
        "  example Draft {",
        "    Total: 20.00",
        "  }",
        "  implement Billable {",
        "    Total = Total",
        "  }",
        "}",
      ].join("\n"),
    );
    for (const word of ["example", "implement"]) {
      expect(allScopesOn(all, word), word).toContain("meta.shape.trulic");
    }
  });

  it("scopes an example's written type and keeps its body open", () => {
    const all = tokens(
      [
        "shape Box<T> {",
        "  Payload: T",
        "  example One: Box<Integer> {",
        "    Payload: 1",
        "  }",
        "}",
      ].join("\n"),
    );
    expect(scopeOf(all, "One")).toBe("entity.name.struct.trulic");
    expect(scopeOf(all, "Integer")).toBe("support.type.primitive.trulic");
    expect(allScopesOn(all, "Payload")).toContain("meta.example.trulic");
  });

  it("carries one boundary, spelled the same on every rule that recovers", () => {
    // The population is every begin/end rule in the grammar, nested ones
    // included, so a rule that recovers from under a `patterns` list cannot
    // carry a different boundary unseen. The word list is the parser's own
    // dispatch rather than a second hand-written copy of it.
    const ends = everyBeginEndRule().filter(([, end]) => end.includes("(?=^(?:@|///|"));
    expect(ends.map(([name]) => name).sort()).toEqual([
      "block",
      "contextualFns",
      "entityDefs",
      "enumDefs",
      "errors",
      "examples",
      "externFns",
      "implementBlock",
      "memberBlock",
      "pureFns",
      "shapeDefs",
      "tagDefs[0]",
      "traitDefs",
      "transitionEntryBody",
      "transitionFunctions",
      "transitions",
      "typeDefs",
      "unionDefs",
      "using",
      "verify",
      "verifyAttached",
    ]);
    const lists = ends.map(([, end]) => /\(\?:@\|\/\/\/\|\(\?:([a-z|]+)\)/.exec(end)?.[1] ?? "");
    expect(new Set(lists).size).toBe(1);
    expect(lists[0].split("|").sort()).toEqual([...liveTopLevelDeclarationKeywords()].sort());
  });

  it.each([
    ["an end that reaches the line end", "\"|$", true],
    ["an end that matches an empty string", "\\)?", true],
    ["an end that takes the newline itself", "(?:\\}|(?<=\\])|\\n)", true],
    ["an end that holds `\\n` inside a negated class", "[^\\n]*\\}", false],
    ["an end that needs its own text", "\\*/", false],
  ])("answers the line-end question for %s", async (_name, pattern, answer) => {
    // The fourth pattern is why the question is put to the pattern rather than
    // to its source text: it HOLDS `\n`, so a textual test reads it as
    // line-bounded, and it still leaves a rule open across every line.
    expect(await endsOnItsOwnLine(pattern)).toBe(answer);
  });

  it("leaves no rule able to run past the end of the file", async () => {
    // The axis is derived, not listed: every begin/end rule in the grammar
    // either recovers, or ends on its own line, or is named below with its
    // reason. A new body rule that forgets the exit fails here.
    const rules = everyBeginEndRule();
    expect(rules.length).toBeGreaterThan(25);

    const unbounded: string[] = [];
    for (const [path, end] of rules) {
      if (recoveryBoundary(end)) continue;
      // The question is put to the pattern, not to its source text: a pattern
      // that holds `$` or `\n` without reaching the line end fails this.
      if (await endsOnItsOwnLine(end)) continue;
      unbounded.push(path);
    }
    // Both hold free text, where a line may legitimately open with any word.
    expect(unbounded.sort()).toEqual(["comments[1]", "rationale"]);
  });

  it("ends a body at a doc comment or a tag that opens the next declaration", () => {
    for (const opener of ["/// The next one.", "@Audited"]) {
      const all = tokens(["shape Order {", "  Total: Money", "", opener, ...TAIL].join("\n"));
      expect(scopeOf(all, "After"), opener).toBe("entity.name.function.trulic");
    }
  });

  // Layouts outside the contract. Each case asserts what the rule does there,
  // not a rosier version, so a later widening turns the case red and gets read.
  describe("contract: a layout outside it, pinned", () => {
    it("recovers in column 0 alone, so an indented file keeps no exit", () => {
      const all = tokens(
        ["  shape Order {", "    Total: Money", "", "  pure After(x: Integer): Integer"].join("\n"),
      );
      expect(allScopesOn(all, "After")).toContain("meta.shape.trulic");
    });

    it("leaves a rationale body no exit, because prose may open any line", () => {
      const lines = tokenizeWith(
        grammar,
        ["rationale {", "  The prose runs on.", "", "shape After {", "  Total: Money"].join("\n"),
      );
      expect(lines.at(-1)!.flatMap((t) => t.scopes)).toContain("meta.rationale.trulic");
    });
  });
});

describe("an extern's `because` clause (#1046)", () => {
  it("paints the clause on the signature line and on its own line", () => {
    const all = tokens(
      'public extern Hash(data: Bytes): Bytes because "on the line"\n' +
        'public extern Sum(data: Bytes): Integer\n  because "below it"\n  verify "v" {\n    (Bytes.Empty) == 0\n  }',
    );
    expect(scopesOf(all, "because")).toEqual(["keyword.control.trulic", "keyword.control.trulic"]);
    expect(scopeOf(all, "on the line")).toBe("string.quoted.double.trulic");
    expect(scopeOf(all, "below it")).toBe("string.quoted.double.trulic");
    expect(scopeOf(all, "Sum")).toBe("entity.name.function.trulic");
  });
});

it("scopes the recipient key and the two lists in a flow history", () => {
  const all = tokens([
    "entity Order {",
    "transitions on Status {",
    "  PaymentEvent by OrderId, ShopId {",
    "    Paid: init => Pending",
    "  }",
    '  verify "sale" {',
    "    Start(order) == Paid",
    "      given [first]",
    "      expect [second]",
    "  }",
    "}",
    "}",
  ].join("\n"));
  expect(scopeOf(all, "by")).toBe("keyword.other.by.trulic");
  expect(scopeOf(all, "given")).toBe("keyword.control.history.trulic");
  expect(scopeOf(all, "expect")).toBe("keyword.control.history.trulic");
});
