// The four properties the grammar must hold on every token, as predicates.
//
// `sweep.test.ts` applies them to every tracked `.trulic` file, which says
// whether the corpus violates one. It cannot say whether a predicate would
// notice a violation the corpus does not contain, and a predicate that notices
// nothing passes over any population. `grammarInvariants.test.ts` puts a
// violating token to each one directly, so both questions have an answer.
import { Token, paintedScope } from "./tokenizer";

/** A token is code when no comment or string rule claimed it. */
export function isCode(token: Token): boolean {
  return !token.scopes.some((s) => s.startsWith("comment.") || s.startsWith("string."));
}

function has(token: Token, ...prefixes: string[]): boolean {
  return token.scopes.some((s) => prefixes.some((p) => s.startsWith(p)));
}

/**
 * A lexer keyword that no rule coloured. The member and parameter rules claim
 * a keyword lexeme in a position where it is a name (`at.in(zone)`, `it`), so a
 * `variable.` scope counts as coloured.
 */
export function unhighlightedKeyword(token: Token, keywords: ReadonlySet<string>): boolean {
  if (!isCode(token)) return false;
  if (has(token, "variable.")) return false;
  if (has(token, "keyword.", "storage.", "constant.language", "support.type", "entity.name")) {
    return false;
  }
  return token.text.split(/[^A-Za-z]+/).some((word) => keywords.has(word));
}

/**
 * A keyword colour on a word the lexer does not define. A word list in the
 * grammar drifts silently; `Token.Keywords` is what says it drifted.
 *
 * The word class is every identifier the lexer accepts, in any case. Two of the
 * five words this pull request removed are PascalCase, so a lower-case filter
 * would decline the class it most needed to report.
 */
export function spuriousKeywordScope(token: Token, keywords: ReadonlySet<string>): boolean {
  const text = token.text.trim();
  return (
    isCode(token) &&
    /^\p{L}[\p{L}\p{Nd}\p{Mn}\p{Mc}_]*$/u.test(text) &&
    !keywords.has(text) &&
    has(token, "keyword.", "storage.type")
  );
}

/** A generic type that ran over an operator or a literal covers no type. */
export function genericOverValue(token: Token): boolean {
  return (
    paintedScope(token) === "meta.type.generic.trulic" && /[0-9=!&|+\-*/"]/.test(token.text)
  );
}

/** A built-in type use that the union-variant rule claimed. */
export function builtInAsVariant(token: Token, builtIns: ReadonlySet<string>): boolean {
  return (
    paintedScope(token) === "variable.other.variant.trulic" && builtIns.has(token.text.trim())
    && !token.scopes.includes("meta.declaration.variant.trulic")
  );
}
