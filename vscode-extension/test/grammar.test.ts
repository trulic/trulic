// TextMate grammar snapshot tests: tokenize representative .trulic snippets
// and assert that tag applications get the tag scope in every position the
// language allows them — shape fields, parameter lists, return types, and
// union/error variant fields. A grammar context that forgets to include
// #annotations regresses here instead of shipping silently (#117).
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { beforeAll, describe, expect, it } from "vitest";
import * as oniguruma from "vscode-oniguruma";
import * as textmate from "vscode-textmate";

// Resolved from the package root (vitest's cwd) rather than __dirname so the
// test works under both CJS and ESM execution models.
const GRAMMAR_PATH = join(process.cwd(), "syntaxes", "trulic.tmLanguage.json");
const WASM_PATH = join(
  process.cwd(),
  "node_modules",
  "vscode-oniguruma",
  "release",
  "onig.wasm",
);

const TAG_SCOPE = "entity.name.tag.trulic";

interface Token {
  text: string;
  scopes: string[];
}

let grammar: textmate.IGrammar;

beforeAll(async () => {
  const wasmBin = readFileSync(WASM_PATH);
  // Slice to the Buffer's exact byte range: a Node Buffer can be a view into a
  // larger pooled ArrayBuffer, and loadWASM needs only these bytes.
  const wasmBytes = wasmBin.buffer.slice(
    wasmBin.byteOffset,
    wasmBin.byteOffset + wasmBin.byteLength,
  ) as ArrayBuffer;
  const onigLib = oniguruma.loadWASM(wasmBytes).then(() => ({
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
  grammar = loaded;
});

/** Tokenize lines, threading the rule stack so multi-line contexts work. */
function tokenize(source: string): Token[][] {
  let ruleStack = textmate.INITIAL;
  return source.split("\n").map((line) => {
    const result = grammar.tokenizeLine(line, ruleStack);
    ruleStack = result.ruleStack;
    return result.tokens.map((t) => ({
      text: line.substring(t.startIndex, t.endIndex),
      scopes: t.scopes,
    }));
  });
}

/** The texts of all tokens (across all lines) carrying the tag-name scope. */
function tagNames(lines: Token[][]): string[] {
  return lines
    .flat()
    .filter((t) => t.scopes.includes(TAG_SCOPE))
    .map((t) => t.text.trim())
    .filter((text) => text.length > 0);
}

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
    const lines = tokenize("  return rawPrice / 1 rounded HalfUp by 0.05;");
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

  it("highlights the 'it' subject keyword (ADR-0012)", () => {
    const lines = tokenize("    it(a, b) == it(b, a)");
    const subjectTexts = lines
      .flat()
      .filter((t) => t.scopes.some((s) => s.startsWith("variable.language")))
      .map((t) => t.text.trim());
    expect(subjectTexts.filter((t) => t === "it").length).toBe(2);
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

  // ADR-0029: `Instant` names the timeline point, and `DateTime` names a
  // zoneless `Date` and `Time`. `Zone` names the rules a projection is taken
  // under, `DayOfWeek` the day a `Date` falls on, and `CalendarDuration` a
  // span of years, months and days. All are primitives, so all highlight.
  it.each([
    "Instant",
    "DateTime",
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
  it("keeps 'in' a keyword outside a member position", () => {
    const tokens = tokenize("forall x in xs { x > 0 }").flat();
    const keyword = tokens.find((t) => t.text.trim() === "in");
    expect(keyword!.scopes).toContain("keyword.control.trulic");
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

  it("highlights word logical operators 'and' / 'or'", () => {
    const lines = tokenize("let c = a and b or d");
    const ops = lines
      .flat()
      .filter((t) => t.scopes.some((s) => s.startsWith("keyword.operator.logical")))
      .map((t) => t.text.trim());
    expect(ops).toContain("and");
    expect(ops).toContain("or");
  });

  it("highlights the 'private' modifier", () => {
    const lines = tokenize("private extern Hash(x: String): Bytes");
    const mods = lines
      .flat()
      .filter((t) => t.scopes.some((s) => s.startsWith("storage.modifier")))
      .map((t) => t.text.trim());
    expect(mods).toContain("private");
  });
});

describe("projection rejection contract (#370)", () => {
  /** Texts of tokens scoped as a union name inside the projection header. */
  function unionNames(source: string): string[] {
    return tokenize(source)
      .flat()
      .filter((t) => t.scopes.includes("entity.name.union.trulic"))
      .map((t) => t.text.trim())
      .filter((text) => text.length > 0);
  }

  it("highlights both the event union and the declared error union", () => {
    const source = ["projection Ledger handles LedgerEvent rejects LedgerError {", "}"].join("\n");
    expect(unionNames(source)).toEqual(["LedgerEvent", "LedgerError"]);

    const rejects = tokenize(source)
      .flat()
      .filter((t) => t.text.trim() === "rejects")
      .flatMap((t) => t.scopes);
    expect(rejects).toContain("keyword.control.trulic");
  });

  it("still highlights a total projection header with no contract", () => {
    const source = ["projection Ledger handles LedgerEvent {", "}"].join("\n");
    expect(unionNames(source)).toEqual(["LedgerEvent"]);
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
