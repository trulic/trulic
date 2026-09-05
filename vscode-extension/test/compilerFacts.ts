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

/** The words the parser reads before `ParseDeclaration`: the module header, the
 * import section, and the module rationale. Each has its own parse site, so no
 * switch holds them. */
const FILE_HEADER_KEYWORDS = ["module", "import", "rationale"];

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
 * open a declaration at the top of a file. The switch's `default:` arm throws,
 * so the cases above it are the whole set.
 */
export function parseDeclarationKinds(source: string): Set<string> {
  const method = source.indexOf("AstNode? ParseDeclaration()");
  if (method < 0) throw new Error("no ParseDeclaration in the parser source");
  const open = source.indexOf("switch (Kind)", method);
  const close = source.indexOf("default:", open);
  if (open < 0 || close < 0) throw new Error("no dispatch switch in ParseDeclaration");
  const kinds = [...source.slice(open, close).matchAll(/case TokenKind\.(\w+):/g)].map((m) => m[1]);
  return nonEmpty("declaration token kinds", kinds);
}

/** Every lexeme in `Token.Keywords`. */
export function lexerKeywords(): Set<string> {
  return atLeast("lexer keywords", parseLexerKeywords(readFileSync(TOKEN_CS, "utf-8")), 70);
}

/**
 * Every word that opens a top-level construct: `ParseDeclaration`'s own token
 * kinds, spelled through `Token.Keywords`, plus the three file-header words.
 * The grammar's recovery boundary is compared against this set.
 */
export function topLevelDeclarationKeywords(): Set<string> {
  const lexemes = parseKeywordLexemes(readFileSync(TOKEN_CS, "utf-8"));
  const words = [...parseDeclarationKinds(readFileSync(PARSER_CS, "utf-8"))].map((kind) => {
    const word = lexemes.get(kind);
    if (!word) throw new Error(`no keyword lexeme for TokenKind.${kind}`);
    return word;
  });
  const all = new Set([...words, ...FILE_HEADER_KEYWORDS]);
  return atLeast("top-level declaration keywords", all, 15);
}

/** `SymbolTable.BuiltInTypeNames`. */
export function builtInTypeNames(): Set<string> {
  const source = readFileSync(SYMBOL_TABLE_CS, "utf-8");
  return atLeast("built-in type names", parseBuiltInTypeNames(source), 20);
}

/** The keys of `SymbolTable.BuiltInGenericArities`. */
export function builtInGenericNames(): Set<string> {
  const source = readFileSync(SYMBOL_TABLE_CS, "utf-8");
  return atLeast("built-in generic names", parseBuiltInGenericNames(source), 4);
}
