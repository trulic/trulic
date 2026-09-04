// The compiler's own tables, read from the compiler's source. A test that
// asserts the grammar against a hand-copied list can only re-state what
// somebody typed twice; reading the table means one side of every comparison
// comes from the subject and the other from the authority.
//
// Each reader asserts a floor on what it parsed. A regex that stops matching
// after a refactor returns an empty set, and an empty set makes every sweep
// below it pass on nothing.
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { REPO_ROOT } from "./tokenizer";

const TOKEN_CS = join(REPO_ROOT, "src", "Trulic.Compiler", "Syntax", "Token.cs");
const SYMBOL_TABLE_CS = join(REPO_ROOT, "src", "Trulic.Compiler", "Analysis", "SymbolTable.cs");

function parsed(what: string, values: string[], floor: number): Set<string> {
  if (values.length < floor) {
    throw new Error(`read only ${values.length} ${what} from the compiler source, expected ${floor}+`);
  }
  return new Set(values);
}

/** Every lexeme in `Token.Keywords`. */
export function lexerKeywords(): Set<string> {
  const source = readFileSync(TOKEN_CS, "utf-8");
  const matches = [...source.matchAll(/\["([^"]+)"\]\s*=\s*TokenKind\./g)].map((m) => m[1]);
  return parsed("lexer keywords", matches, 70);
}

/** A C# collection initializer's string entries, by the field it initializes. */
function stringSetAfter(source: string, field: string): string[] {
  const start = source.indexOf(field);
  if (start < 0) throw new Error(`no field ${field} in the compiler source`);
  const open = source.indexOf("{", start);
  const close = source.indexOf("};", open);
  if (open < 0 || close < 0) throw new Error(`no initializer for ${field}`);
  return [...source.slice(open, close).matchAll(/"([^"]+)"/g)].map((m) => m[1]);
}

/** `SymbolTable.BuiltInTypeNames`. */
export function builtInTypeNames(): Set<string> {
  const source = readFileSync(SYMBOL_TABLE_CS, "utf-8");
  return parsed("built-in type names", stringSetAfter(source, "BuiltInTypeNames = new()"), 20);
}

/** The keys of `SymbolTable.BuiltInGenericArities`. */
export function builtInGenericNames(): Set<string> {
  const source = readFileSync(SYMBOL_TABLE_CS, "utf-8");
  const start = source.indexOf("BuiltInGenericArities");
  if (start < 0) throw new Error("no BuiltInGenericArities in the compiler source");
  const names = [...source.slice(start).matchAll(/\["([^"]+)"\]\s*=\s*\d+/g)].map((m) => m[1]);
  return parsed("built-in generic names", names.slice(0, 4), 4);
}
