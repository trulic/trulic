// Does each sweep invariant notice a violation? `sweep.test.ts` runs them over
// a corpus that holds none, so a predicate that reports nothing passes there
// exactly like a predicate that works. Each case below hands one predicate a
// token that violates it, and one that does not.
import { describe, expect, it } from "vitest";
import {
  builtInAsVariant,
  genericOverValue,
  isCode,
  spuriousKeywordScope,
  unhighlightedKeyword,
} from "./grammarInvariants";
import { Token } from "./tokenizer";

const KEYWORDS = new Set(["table", "and", "from", "moment", "match"]);
const BUILT_INS = new Set(["String", "Integer", "List"]);

function token(text: string, ...scopes: string[]): Token {
  return { text, scopes: ["source.trulic", ...scopes] };
}

describe("the unhighlighted-keyword invariant", () => {
  it("reports a keyword no rule coloured", () => {
    expect(unhighlightedKeyword(token(" table "), KEYWORDS)).toBe(true);
  });

  it("reports a keyword a generic argument list swallowed", () => {
    // The P3 heuristic still admits `Total < Limit and Count > 3`, where the
    // generic runs over the keyword `and`. The generic-over-value invariant
    // cannot see it, because `and` holds no digit and no operator character.
    const swallowed = token(" Limit and Count ", "meta.type.generic.trulic");
    expect(genericOverValue(swallowed)).toBe(false);
    expect(unhighlightedKeyword(swallowed, KEYWORDS)).toBe(true);
  });

  it("passes a keyword that carries a keyword scope", () => {
    expect(unhighlightedKeyword(token("table", "keyword.control.trulic"), KEYWORDS)).toBe(false);
  });

  it("passes a keyword lexeme in a member or subject position", () => {
    // `at.in(zone)` and `it` are names the parser accepts, and the grammar
    // colours them as such. Dropping this exclusion reddens the sweep.
    expect(unhighlightedKeyword(token("match", "variable.other.member.trulic"), KEYWORDS)).toBe(
      false,
    );
  });

  it("passes a keyword inside a comment or a string", () => {
    expect(unhighlightedKeyword(token("table", "comment.line.double-slash.trulic"), KEYWORDS)).toBe(
      false,
    );
    expect(unhighlightedKeyword(token("table", "string.quoted.double.trulic"), KEYWORDS)).toBe(
      false,
    );
  });
});

describe("the spurious-keyword-scope invariant", () => {
  it("reports a lower-case word the lexer does not define", () => {
    expect(spuriousKeywordScope(token("moment", "keyword.other.time.trulic"), new Set(["table"]))).toBe(
      true,
    );
  });

  it("reports a PascalCase word the lexer does not define", () => {
    // `Logging` is an ordinary tag and carried a language scope. A filter that
    // reads only lower-case words can never report that class, which leaves
    // the invariant a second axis it never declares.
    expect(spuriousKeywordScope(token("Logging", "keyword.other.trulic"), KEYWORDS)).toBe(true);
    expect(spuriousKeywordScope(token("Order", "keyword.other.bogus.trulic"), KEYWORDS)).toBe(true);
  });

  it("passes a word the lexer defines", () => {
    expect(spuriousKeywordScope(token("table", "keyword.control.trulic"), KEYWORDS)).toBe(false);
  });

  it("passes a word with no keyword scope", () => {
    expect(spuriousKeywordScope(token("Order", "entity.name.type.custom.trulic"), KEYWORDS)).toBe(
      false,
    );
    expect(spuriousKeywordScope(token("Moment", "variable.language.capability.trulic"), KEYWORDS)).toBe(
      false,
    );
  });

  it("passes a word inside a comment", () => {
    expect(
      spuriousKeywordScope(token("moment", "comment.line.double-slash.trulic"), KEYWORDS),
    ).toBe(false);
  });
});

describe("the generic-over-value invariant", () => {
  it("reports a literal inside a generic argument list", () => {
    expect(genericOverValue(token(" 50.00 }", "meta.type.generic.trulic"))).toBe(true);
  });

  it("passes a type inside a generic argument list", () => {
    expect(genericOverValue(token("<", "meta.type.generic.trulic"))).toBe(false);
  });
});

describe("the built-in-as-variant invariant", () => {
  it.each(["Integer", "String", "List"])("passes %s as a declared variant name", (name) => {
    expect(builtInAsVariant(token(name, "meta.declaration.variant.trulic", "variable.other.variant.trulic"), BUILT_INS)).toBe(false);
  });

  it("reports a built-in type the variant rule claimed", () => {
    expect(builtInAsVariant(token("String", "variable.other.variant.trulic"), BUILT_INS)).toBe(true);
  });

  it("passes a real variant name", () => {
    expect(builtInAsVariant(token("Cancelled", "variable.other.variant.trulic"), BUILT_INS)).toBe(
      false,
    );
  });

  it("passes a built-in type the type rules claimed", () => {
    expect(builtInAsVariant(token("String", "support.type.primitive.trulic"), BUILT_INS)).toBe(
      false,
    );
  });
});

describe("isCode", () => {
  it("separates code from comments and strings", () => {
    expect(isCode(token("x"))).toBe(true);
    expect(isCode(token("x", "comment.block.trulic"))).toBe(false);
    expect(isCode(token("x", "string.quoted.double.trulic"))).toBe(false);
  });
});
