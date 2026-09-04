// The readers that lift the compiler's tables into the sweep. Each one is fed a
// synthetic source here, so a reader that caps, truncates or over-reaches shows
// it on a table this file controls rather than on whatever the compiler holds
// today.
import { describe, expect, it } from "vitest";
import {
  builtInGenericNames,
  builtInTypeNames,
  lexerKeywords,
  parseBuiltInGenericNames,
  parseBuiltInTypeNames,
  parseLexerKeywords,
} from "./compilerFacts";

const FIVE_GENERICS = `
    internal static readonly IReadOnlyDictionary<string, int> BuiltInGenericArities =
        new Dictionary<string, int>(System.StringComparer.Ordinal)
        {
            ["List"] = 1,
            ["Option"] = 1,
            ["Map"] = 2,
            ["Result"] = 2,
            ["Bag"] = 1,
        };

    private static readonly Dictionary<string, int> Decoy = new() { ["Nope"] = 3 };
`;

const TYPE_NAMES = `
    internal static readonly HashSet<string> BuiltInTypeNames = new()
    {
        "Integer", "String",
        // A comment inside the initializer, with no quoted word in it.
        "Money", "Zone", "ExternFault"
    };

    private static readonly HashSet<string> Decoy = new() { "Nope" };
`;

const KEYWORDS = `
    public static readonly Dictionary<string, TokenKind> Keywords = new()
    {
        ["module"] = TokenKind.Module,
        ["shape"] = TokenKind.Shape,
        ["rounded"] = TokenKind.Rounded,
    };
`;

describe("built-in generic names", () => {
  it("returns every entry, not a fixed count of them", () => {
    // The table holds four names today. A reader that stops at four drops the
    // fifth silently, and the sweep then never asks about it.
    expect([...parseBuiltInGenericNames(FIVE_GENERICS)].sort()).toEqual([
      "Bag",
      "List",
      "Map",
      "Option",
      "Result",
    ]);
  });

  it("reads only the table's own initializer", () => {
    expect(parseBuiltInGenericNames(FIVE_GENERICS).has("Nope")).toBe(false);
  });

  it("refuses a source it could not parse", () => {
    expect(() => parseBuiltInGenericNames("class Empty { }")).toThrow();
  });

  it("reads the compiler's four containers", () => {
    expect([...builtInGenericNames()].sort()).toEqual(["List", "Map", "Option", "Result"]);
  });
});

describe("built-in type names", () => {
  it("reads every name in the initializer and nothing after it", () => {
    const names = parseBuiltInTypeNames(TYPE_NAMES);
    expect([...names].sort()).toEqual(["ExternFault", "Integer", "Money", "String", "Zone"]);
  });

  it("refuses a source it could not parse", () => {
    expect(() => parseBuiltInTypeNames("class Empty { }")).toThrow();
  });

  it("reads the compiler's table", () => {
    const names = builtInTypeNames();
    expect(names.has("Money")).toBe(true);
    expect(names.has("ExternFault")).toBe(true);
    expect(names.size).toBeGreaterThan(20);
  });
});

describe("lexer keywords", () => {
  it("reads every keyword lexeme", () => {
    expect([...parseLexerKeywords(KEYWORDS)].sort()).toEqual(["module", "rounded", "shape"]);
  });

  it("refuses a source it could not parse", () => {
    expect(() => parseLexerKeywords("class Empty { }")).toThrow();
  });

  it("reads the compiler's table", () => {
    const keywords = lexerKeywords();
    expect(keywords.has("verify")).toBe(true);
    expect(keywords.has("from")).toBe(false);
    expect(keywords.size).toBeGreaterThan(70);
  });
});
