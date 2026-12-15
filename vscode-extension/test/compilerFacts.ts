// The compiler's own tables, read from the compiler's source. A test that
// asserts the grammar against a hand-copied list can only re-state what
// somebody typed twice; reading the table means one side of every comparison
// comes from the subject and the other from the authority.
//
// Each reader comes in two halves. The `parse*` half takes a source string and
// is exercised directly in `compilerFacts.test.ts`, where the table is one this
// repository controls. The reading half adds a floor on the real table, so a
// regex that stops matching after a refactor fails loudly instead of returning
// an empty set that every sweep below it passes over.
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { REPO_ROOT } from "./tokenizer";

const TOKEN_CS = join(REPO_ROOT, "src", "Trulic.Compiler", "Syntax", "Token.cs");
const SYMBOL_TABLE_CS = join(REPO_ROOT, "src", "Trulic.Compiler", "Analysis", "SymbolTable.cs");
const PARSER_CS = join(
  REPO_ROOT,
  "src",
  "Trulic.Compiler",
  "Syntax",
  "Parsing",
  "Parser.Declarations.cs",
);
const RETIRED_SPELLINGS_CS = join(
  REPO_ROOT,
  "src",
  "Trulic.Compiler",
  "Syntax",
  "RetiredTransitionSpellings.cs",
);

/** `impl` binds a host file on the module line, so it opens no line of its own.
 * Every other keyword the file-header scan finds opens a top-level line. */
const NOT_A_LINE_OPENER = new Set(["impl"]);

/** The text of the collection initializer that follows `field`. */
function initializerAfter(source: string, field: string): string {
  const start = source.indexOf(field);
  if (start < 0) throw new Error(`no ${field} in the compiler source`);
  const open = source.indexOf("{", start);
  const close = source.indexOf("};", open);
  if (open < 0 || close < 0) throw new Error(`no initializer for ${field}`);
  return source.slice(open, close);
}

function nonEmpty(what: string, values: string[]): Set<string> {
  if (values.length === 0) throw new Error(`read no ${what} from the source`);
  return new Set(values);
}

function atLeast(what: string, names: Set<string>, floor: number): Set<string> {
  if (names.size < floor) {
    throw new Error(`read only ${names.size} ${what} from the compiler source, expected ${floor}+`);
  }
  return names;
}

export function parseLexerKeywords(source: string): Set<string> {
  const matches = [...source.matchAll(/\["([^"]+)"\]\s*=\s*TokenKind\./g)].map((m) => m[1]);
  return nonEmpty("lexer keywords", matches);
}

/** The hard reserved keywords in `Token.Keywords` (excluding `Token.ContextualKeywords`). */
export function parseHardLexerKeywords(source: string): Set<string> {
  const block = initializerAfter(source, "Keywords = new()");
  const matches = [...block.matchAll(/\["([^"]+)"\]\s*=\s*TokenKind\./g)].map((m) => m[1]);
  return nonEmpty("hard lexer keywords", matches);
}

export function parseBuiltInTypeNames(source: string): Set<string> {
  const block = initializerAfter(source, "BuiltInTypeNames");
  return nonEmpty("built-in type names", [...block.matchAll(/"([^"]+)"/g)].map((m) => m[1]));
}

export function parseBuiltInGenericNames(source: string): Set<string> {
  const block = initializerAfter(source, "BuiltInGenericArities");
  const names = [...block.matchAll(/\["([^"]+)"\]\s*=\s*\d+/g)].map((m) => m[1]);
  return nonEmpty("built-in generic names", names);
}

/** Every lexeme in `Token.Keywords`, by the `TokenKind` it produces. */
export function parseKeywordLexemes(source: string): Map<string, string> {
  const pairs = [...source.matchAll(/\["([^"]+)"\]\s*=\s*TokenKind\.(\w+)/g)];
  if (pairs.length === 0) throw new Error("read no lexer keywords from the source");
  return new Map(pairs.map((m) => [m[2], m[1]]));
}

/**
 * The token kinds `Parser.ParseDeclaration` dispatches on: every word that can
 * open a declaration at the top of a file, including prefixes consumed before
 * the dispatch switch. Its `default:` arm throws.
 */
export function parseDeclarationKinds(source: string): Set<string> {
  const method = source.indexOf("private void ParseDeclaration()");
  if (method < 0) throw new Error("no ParseDeclaration in the parser source");
  const open = source.indexOf("switch (Kind)", method);
  const close = source.indexOf("default:", open);
  if (open < 0 || close < 0) throw new Error("no dispatch switch in ParseDeclaration");
  // A label runs from `case` to its own colon, and nothing about the rest of
  // the line is assumed: an arm and a comment both sit after that colon. Every
  // label is then read, and a form this reader cannot spell — a combined
  // `case TokenKind.A or TokenKind.B:` — is an error rather than a silent drop
  // that ships the boundary an opener short.
  const kinds = [...source.slice(open, close).matchAll(/\bcase\b([^:]*):/g)].map((match) => {
    const label = match[1].trim();
    const kind = /^TokenKind\.(\w+)$/.exec(label);
    if (!kind) throw new Error(`ParseDeclaration holds a case label this reader cannot read: ${label}`);
    return kind[1];
  });
  const prefixes = [...source.slice(method, open).matchAll(/TokenKind\.(\w+)/g)].map(match => match[1]);
  return nonEmpty("declaration token kinds", [...prefixes, ...kinds]);
}

/**
 * Contextual declaration openers dispatched via `IsContextual("word")` before
 * the `switch (Kind)` in `ParseDeclaration` / `ParseDeclarationAfterModifiers`.
 */
export function parseContextualDeclarationWords(source: string): Set<string> {
  const method = source.indexOf("private void ParseDeclaration()");
  if (method < 0) throw new Error("no ParseDeclaration in the parser source");
  const open = source.indexOf("switch (Kind)", method);
  if (open < 0) throw new Error("no dispatch switch in ParseDeclaration");
  const words = [...source.slice(method, open).matchAll(/IsContextual\("([^"]+)"\)/g)].map((m) => m[1]);
  return new Set(words);
}

/**
 * Every token kind the parser names before it reaches `ParseDeclarations`:
 * `ParseModuleRoot`, the removed-namespace probe between them, and
 * `ParseModuleHeader`. The region is scanned rather than listed, so a new
 * pre-declaration section arrives here on its own.
 */
export function parseFileHeaderKinds(source: string): Set<string> {
  // The end anchor is the next method's SIGNATURE. Its call site sits inside
  // the region, so an anchor on the bare name would cut the region short.
  const start = source.indexOf("ParseModuleRoot()");
  const end = source.indexOf("private void ParseImportDecl()", start);
  if (start < 0 || end < 0) throw new Error("no file-header region in the parser source");
  const kinds = [...source.slice(start, end).matchAll(/TokenKind\.(\w+)/g)].map((m) => m[1]);
  return nonEmpty("file header token kinds", kinds);
}

/** Every lexeme in `Token.Keywords` and `Token.ContextualKeywords`. */
export function lexerKeywords(): Set<string> {
  return atLeast("lexer keywords", parseLexerKeywords(readFileSync(TOKEN_CS, "utf-8")), 65);
}

/** Every hard reserved lexeme in `Token.Keywords`. */
export function hardLexerKeywords(): Set<string> {
  return atLeast("hard lexer keywords", parseHardLexerKeywords(readFileSync(TOKEN_CS, "utf-8")), 25);
}

/** The keyword lexemes the file-header scan finds, in the parser's own source. */
export function fileHeaderKeywords(): Set<string> {
  const lexemes = parseKeywordLexemes(readFileSync(TOKEN_CS, "utf-8"));
  const kinds = parseFileHeaderKinds(readFileSync(PARSER_CS, "utf-8"));
  // The region names punctuation and identifier kinds too. `Token.Keywords`
  // is the allowlist: a kind with no keyword lexeme spells no word.
  const words = [...kinds].map((kind) => lexemes.get(kind)).filter((word) => word !== undefined);
  return atLeast("file header keywords", new Set(words), 4);
}

/**
 * Every word that opens a top-level construct: `ParseDeclaration`'s own token
 * kinds, plus the words the parser reads before it, both spelled through
 * `Token.Keywords`. The grammar's recovery boundary is compared against this
 * set, so a new declaration kind or a new file-header section fails there.
 */
export function topLevelDeclarationKeywords(): Set<string> {
  const lexemes = parseKeywordLexemes(readFileSync(TOKEN_CS, "utf-8"));
  const parserSource = readFileSync(PARSER_CS, "utf-8");
  const words = [...parseDeclarationKinds(parserSource)].flatMap((kind) => {
    if (kind === "At") return [];
    const word = lexemes.get(kind);
    if (!word) throw new Error(`no keyword lexeme for TokenKind.${kind}`);
    return [word];
  });
  const contextual = [...parseContextualDeclarationWords(parserSource)];
  const headers = [...fileHeaderKeywords()].filter((word) => !NOT_A_LINE_OPENER.has(word));
  return atLeast("top-level declaration keywords", new Set([...words, ...contextual, ...headers]), 15);
}

/** The `const string Name = "word";` values of a C# source, in order. */
export function parseStringConstants(source: string): Set<string> {
  const words = [...source.matchAll(/\bconst\s+string\s+\w+\s*=\s*"([^"]*)"\s*;/g)].map((m) => m[1]);
  return new Set(words);
}

/**
 * The retired `transitions` vocabulary (#744), read from the `compile fix`
 * rename table `RetiredTransitionSpellings`. The parser still reads each word
 * so the fix can rewrite it; the grammar gives none of them a scope.
 */
export function retiredSpellings(): Set<string> {
  return atLeast("retired spellings", parseStringConstants(readFileSync(RETIRED_SPELLINGS_CS, "utf-8")), 4);
}

/**
 * The words that open a live top-level declaration: `topLevelDeclarationKeywords`
 * less a retired one (`projection`, which the parser still dispatches so that
 * analysis can refuse it and `compile fix` can merge it). The grammar's
 * recovery boundary is compared against this set.
 */
export function liveTopLevelDeclarationKeywords(): Set<string> {
  const retired = retiredSpellings();
  return new Set([...topLevelDeclarationKeywords()].filter((word) => !retired.has(word)));
}

/** `SymbolTable.BuiltInTypeNames`. */
export function builtInTypeNames(): Set<string> {
  const source = readFileSync(SYMBOL_TABLE_CS, "utf-8");
  return atLeast("built-in type names", parseBuiltInTypeNames(source), 15);
}

/** The keys of `SymbolTable.BuiltInGenericArities`. */
export function builtInGenericNames(): Set<string> {
  const source = readFileSync(SYMBOL_TABLE_CS, "utf-8");
  return atLeast("built-in generic names", parseBuiltInGenericNames(source), 4);
}
