// TextMate grammar snapshot tests: tokenize representative .trulic snippets
// and assert that tag applications get the tag scope in every position the
// language allows them — shape fields, parameter lists, return types, and
// union/error variant fields. A grammar context that forgets to include
// #annotations regresses here instead of shipping silently (#117).
import { beforeAll, describe, expect, it } from "vitest";
import * as textmate from "vscode-textmate";
import { Token, loadTrulicGrammar, tokenizeWith } from "./tokenizer";

const TAG_SCOPE = "entity.name.tag.trulic";

let grammar: textmate.IGrammar;

beforeAll(async () => {
  grammar = await loadTrulicGrammar();
});

/** Tokenize lines, threading the rule stack so multi-line contexts work. */
function tokenize(source: string): Token[][] {
  return tokenizeWith(grammar, source);
}

/** The texts of all tokens (across all lines) carrying the tag-name scope. */
function tagNames(lines: Token[][]): string[] {
  return lines
    .flat()
    .filter((t) => t.scopes.includes(TAG_SCOPE))
    .map((t) => t.text.trim())
    .filter((text) => text.length > 0);
}

it("colours parameter labels in a qualified call", () => {
  const tokens = tokenize(
    "pure Net(): Integer {\n    return P.Margin(cost: 2,\n        revenue: 7)\n}",
  );
  expect(tokens.flat().filter(t => t.scopes.includes("variable.parameter.trulic")).map(t => t.text))
    .toEqual(["cost", "revenue"]);
});

describe("tag application highlighting", () => {
  it("highlights tags on shape fields", () => {
    const lines = tokenize(
      ["shape User {", "  @PII", "  Email: String", "}"].join("\n"),
    );
    expect(tagNames(lines)).toContain("PII");
  });

  it("highlights tags inside pure function parameter lists", () => {
    const lines = tokenize("pure Anonymize(input: @PII String): String");
    expect(tagNames(lines)).toContain("PII");
  });

  it("highlights tags inside contextual function parameter lists", () => {
    const lines = tokenize("contextual Track(data: @Secret String): String");
    expect(tagNames(lines)).toContain("Secret");
  });

  it("highlights tags inside extern function parameter lists", () => {
    const lines = tokenize("public extern Redact(input: @PII String): String");
    expect(tagNames(lines)).toContain("PII");
  });

  it("highlights tags in the return-type position", () => {
    const lines = tokenize("pure Anonymize(input: @PII String): @Public String");
    const tags = tagNames(lines);
    expect(tags).toContain("PII");
    expect(tags).toContain("Public");
  });

  it("highlights tags on union variant fields", () => {
    const lines = tokenize(
      ["union AuditEvent {", "  UserSeen(OrderId: String, @PII Email: String)", "}"].join("\n"),
    );
    expect(tagNames(lines)).toContain("PII");
  });

  it("highlights tags on error variant fields", () => {
    const lines = tokenize(
      ["error ValidationError {", "  BadEmail(@PII Address: String)", "}"].join("\n"),
    );
    expect(tagNames(lines)).toContain("PII");
  });

  it("highlights tags in verify tagged lists", () => {
    const lines = tokenize(
      [
        "pure ExtractDomain(email: @PII String): String",
        '  verify "PII propagates" {',
        '    ("alice@example.com") is "example.com" tagged [@PII]',
        "  }",
        "{",
        "  return email;",
        "}",
      ].join("\n"),
    );
    // The param application and the assertion application both highlight.
    const tags = tagNames(lines);
    expect(tags.filter((t) => t === "PII").length).toBeGreaterThanOrEqual(2);
  });
});

describe("keyword highlighting", () => {
  it("treats 'not' and 'tagged' as keywords in negated tag expectations", () => {
    const lines = tokenize('    ("x") is "REDACTED" not tagged [@PII]');
    const keywordTexts = lines
      .flat()
      .filter((t) => t.scopes.some((s) => s.startsWith("keyword.")))
      .map((t) => t.text.trim());
    expect(keywordTexts).toContain("not");
    expect(keywordTexts).toContain("tagged");
  });

  it("highlights 'is not' as keywords in a negated equality expectation", () => {
    const lines = tokenize("    (Order.Draft) is not Submitted");
    const keywordTexts = lines
      .flat()
      .filter((t) => t.scopes.some((s) => s.startsWith("keyword.")))
      .map((t) => t.text.trim());
    expect(keywordTexts).toContain("is");
    expect(keywordTexts).toContain("not");
  });

  it("highlights comparison operators in implicit-LHS and predicate expectations", () => {
    const lines = tokenize(
      ["    (20) > 18", "    () is {", "      Total > 50.00,", "    }"].join("\n"),
    );
    const operatorTexts = lines
      .flat()
      .filter((t) => t.scopes.some((s) => s.startsWith("keyword.operator.comparison")))
      .map((t) => t.text.trim());
    expect(operatorTexts.filter((t) => t === ">").length).toBeGreaterThanOrEqual(2);
  });

  it("highlights the decorated-division rounding mode for every keyword", () => {
    const modes = ["HalfUp", "HalfEven", "HalfDown", "Truncate", "Floor", "Ceiling", "Away"];
    for (const mode of modes) {
      const lines = tokenize(`  return totalItems / perPage rounded ${mode} to 2;`);
      const flat = lines.flat();
      // `rounded` and the trailing `to` are operator keywords...
      const roundingKeywords = flat
        .filter((t) => t.scopes.some((s) => s.startsWith("keyword.operator.rounding")))
        .map((t) => t.text.trim());
      expect(roundingKeywords).toContain("rounded");
      expect(roundingKeywords).toContain("to");
      // ...and the mode itself carries the rounding-mode constant scope.
      const modeTexts = flat
        .filter((t) => t.scopes.includes("support.constant.rounding-mode.trulic"))
        .map((t) => t.text.trim());
      expect(modeTexts).toContain(mode);
    }
  });

  it("highlights the increment ('by') rounding target", () => {
    const lines = tokenize("  return rawPrice rounded HalfUp by 0.05;");
    const flat = lines.flat();
    const roundingKeywords = flat
      .filter((t) => t.scopes.some((s) => s.startsWith("keyword.operator.rounding")))
      .map((t) => t.text.trim());
    expect(roundingKeywords).toContain("rounded");
    expect(roundingKeywords).toContain("by");
    const modeTexts = flat
      .filter((t) => t.scopes.includes("support.constant.rounding-mode.trulic"))
      .map((t) => t.text.trim());
    expect(modeTexts).toContain("HalfUp");
  });

  it("highlights 'table' as a control keyword", () => {
    const lines = tokenize("  return table (zip, subtotal) {");
    const keywordTexts = lines
      .flat()
      .filter((t) => t.scopes.some((s) => s.startsWith("keyword.control")))
      .map((t) => t.text.trim());
    expect(keywordTexts).toContain("table");
  });

  it("highlights the 'it' subject keyword inside a verify block (ADR-0012)", () => {
    const lines = tokenize('verify "commutes" forall (a, b) {\n  assert it(a, b) == it(b, a)\n}');
    const subjectTexts = lines
      .flat()
      .filter((t) => t.scopes.some((s) => s.startsWith("variable.language")))
      .map((t) => t.text.trim());
    expect(subjectTexts.filter((t) => t === "it").length).toBe(2);
  });

  it("highlights 'assert' only where it opens a law row", () => {
    const lines = tokenize(
      'verify "doubles" forall (n) {\n  assert it(n) == assert + n\n}\nverify "one" forall (n) { assert it(n) > 0 }',
    );
    const keywordAsserts = lines
      .flat()
      .filter((t) => t.text.trim() === "assert")
      .map((t) => t.scopes.includes("keyword.control.trulic"));
    expect(keywordAsserts).toEqual([true, false, true]);
  });
});

describe("grammar coverage (drift regression)", () => {
  it("highlights the 'Bytes' primitive type", () => {
    const lines = tokenize("x: Bytes");
    const typeTexts = lines
      .flat()
      .filter((t) => t.scopes.includes("support.type.primitive.trulic"))
      .map((t) => t.text.trim());
    expect(typeTexts).toContain("Bytes");
  });

  // ADR-0029: `Instant` names the timeline point, and `LocalDateTime`
  // (ADR-0038) names a zoneless `Date` and `Time`. `Zone` names the rules a projection is taken
  // under, `DayOfWeek` the day a `Date` falls on, and `CalendarDuration` a
  // span of years, months and days. All are primitives, so all highlight.
  it.each([
    "Instant",
    "LocalDateTime",
    "Date",
    "Time",
    "Duration",
    "CalendarDuration",
    "Zone",
    "DayOfWeek",
  ])(
    "highlights the '%s' primitive type",
    (name) => {
      const lines = tokenize(`x: ${name}`);
      const typeTexts = lines
        .flat()
        .filter((t) => t.scopes.includes("support.type.primitive.trulic"))
        .map((t) => t.text.trim());
      expect(typeTexts).toContain(name);
    },
  );

  // ADR-0038: each built-in has one spelling. A retired or foreign
  // spelling is no primitive, so it does not highlight as one.
  it.each(["Int64", "Int32", "Byte", "DateTime", "Guid"])(
    "does not highlight the foreign spelling '%s' as a primitive type",
    (name) => {
      const lines = tokenize(`x: ${name}`);
      const typeTexts = lines
        .flat()
        .filter((t) => t.scopes.includes("support.type.primitive.trulic"))
        .map((t) => t.text.trim());
      expect(typeTexts).not.toContain(name);
    },
  );

  // ADR-0029: `.in(zone)` is a member call, and the civil components are
  // member names that read like types. The extension is the SECOND
  // highlighter — the language server has its own rule — so a fix that landed
  // in one left the other colouring `in` as control flow and `Date` as a type.
  it.each(["in", "map", "exists", "forall"])(
    "colours the '%s' member as a member, not a keyword",
    (name) => {
      const tokens = tokenize(`let x = at.${name}(y)`).flat();
      const member = tokens.find((t) => t.text.trim() === name);
      expect(member).toBeDefined();
      expect(member!.scopes).toContain("variable.other.member.trulic");
      expect(member!.scopes).not.toContain("keyword.control.trulic");
    },
  );

  it.each(["Date", "Time", "DayOfWeek", "Year", "startOfMonth"])(
    "colours the '%s' component as a member, not a type",
    (name) => {
      const tokens = tokenize(`let x = local.${name}`).flat();
      const member = tokens.find((t) => t.text.trim() === name);
      expect(member).toBeDefined();
      expect(member!.scopes).toContain("variable.other.member.trulic");
      expect(member!.scopes).not.toContain("support.type.primitive.trulic");
    },
  );

  // The same lexemes OUTSIDE a member position keep their own colour, so the
  // rule above narrows nothing it should not.
  it("keeps 'forall' a keyword outside a member position", () => {
    const tokens = tokenize('verify "p" forall (x) { (x) == x }').flat();
    const keyword = tokens.find((t) => t.text.trim() === "forall");
    expect(keyword!.scopes).toContain("keyword.control.trulic");
  });

  it("highlights a capability label inside a subject call", () => {
    const tokens = tokenize('verify "clock" { (1) != it(1, Moment: "2026-02-01T10:00:00Z") }').flat();
    expect(tokens.find((t) => t.text.trim() === "Moment")?.scopes).toContain("variable.language.capability.trulic");
  });

  it.each(["Zone", "DayOfWeek", "Instant"])(
    "keeps '%s' a primitive type in a type position",
    (name) => {
      const tokens = tokenize(`x: ${name}`).flat();
      const type = tokens.find((t) => t.text.trim() === name);
      expect(type!.scopes).toContain("support.type.primitive.trulic");
    },
  );

  it("highlights hex literals", () => {
    const lines = tokenize("let b = 0xDEADBEEF");
    const hexTexts = lines
      .flat()
      .filter((t) => t.scopes.includes("constant.numeric.hex.trulic"))
      .map((t) => t.text.trim());
    expect(hexTexts).toContain("0xDEADBEEF");
  });

  it.each(["foreach", "in", "and", "or", "exists"])(
    "does not highlight released word '%s' as a keyword (#917)",
    (word) => {
      const lines = tokenize(`let ${word} = ${word}`);
      const scopes = lines
        .flat()
        .filter((t) => t.text.trim() === word)
        .flatMap((t) => t.scopes);
      expect(scopes.some((s) => s.startsWith("keyword."))).toBe(false);
    },
  );

  it.each([
    "shape Broken {\n Value: Integer\n",
    "entity Broken {\n Id: Uuid\n",
    "trait Broken {\n Value: Integer\n",
    "union Broken {\n First\n",
    "error Broken {\n Bad\n",
    "enum Broken {\n First\n",
    "pure Broken(n: Integer,\n",
    "pure Broken(n: Integer): Integer {\n return n;\n verify \"row\" {\n (1) == 1\n",
    "pure Broken(n: Integer): Integer {\n return n;\n",
    "pure Broken(n: Integer): Integer {\n let values = [\n",
  ])("recovers at a private declaration after %s", prefix => {
    const declaration = "private pure Hidden(n: Integer): Integer { return n; }";
    expect(tokenize(prefix + declaration).at(-1)).toEqual(tokenize(declaration)[0]);
  });

  it("highlights the 'private' modifier", () => {
    const lines = tokenize("private pure Hash(x: Bytes): Bytes { return x; }");
    const mods = lines
      .flat()
      .filter((t) => t.scopes.some((s) => s.startsWith("storage.modifier")))
      .map((t) => t.text.trim());
    expect(mods).toEqual(["private"]);
  });
});

describe("removed namespace clause (ADR-0014)", () => {
  it("does not highlight 'namespace' as a keyword", () => {
    // The `namespace` clause was removed from the language; the grammar must
    // not carry a namespace-keyword rule, so the word tokenizes as ordinary
    // source rather than a declaration keyword.
    const lines = tokenize(["module Refunds", "namespace Acme.Billing"].join("\n"));
    const namespaceScopes = lines
      .flat()
      .filter((t) => t.text.trim() === "namespace")
      .flatMap((t) => t.scopes);
    expect(namespaceScopes).not.toContain("keyword.declaration.namespace.trulic");
    expect(namespaceScopes.some((s) => s.startsWith("keyword"))).toBe(false);
  });
});

describe("unicode identifiers (#579)", () => {
  // The lexer accepts any Unicode letter plus combining marks in continue
  // position, and normalizes identifier values to NFC. The grammar's character
  // classes must match, or the shipped highlighter breaks an accented name
  // mid-word and colours the tail as if it were separate source.
  const NFD_CAFE = "Café"; // "Café" as e + combining acute

  it("highlights a decomposed type name as one declaration name", () => {
    const lines = tokenize(`type ${NFD_CAFE}: Decimal`);
    const names = lines
      .flat()
      .filter((t) => t.scopes.some((s) => s.startsWith("entity.name.type")))
      .map((t) => t.text.trim())
      .filter((text) => text.length > 0);
    expect(names).toContain(NFD_CAFE);
  });

  it("highlights a precomposed type name identically", () => {
    const lines = tokenize("type Café: Decimal");
    const names = lines
      .flat()
      .filter((t) => t.scopes.some((s) => s.startsWith("entity.name.type")))
      .map((t) => t.text.trim())
      .filter((text) => text.length > 0);
    expect(names).toContain("Café");
  });

  it("keeps a decomposed module path in one token", () => {
    const lines = tokenize(`module Acme.${NFD_CAFE}`);
    const paths = lines
      .flat()
      .filter((t) => t.scopes.some((s) => s.startsWith("entity.name")))
      .map((t) => t.text.trim())
      .filter((text) => text.length > 0);
    expect(paths).toContain(`Acme.${NFD_CAFE}`);
  });

  it("highlights a Hangul name, which has no case, as a declaration name", () => {
    // Hangul is category Lo — no uppercase — so it must still match the
    // any-identifier classes even though it can never be a PascalCase type.
    const lines = tokenize("pure Twice(한: Integer): Integer");
    const fn = lines
      .flat()
      .filter((t) => t.scopes.some((s) => s.startsWith("entity.name.function")))
      .map((t) => t.text.trim());
    expect(fn).toContain("Twice");
  });
});
