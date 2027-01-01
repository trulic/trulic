// The readers that lift the compiler's tables into the sweep. Each one is fed a
// synthetic source here, so a reader that caps, truncates or over-reaches shows
// it on a table this file controls rather than on whatever the compiler holds
// today.
import { describe, expect, it } from "vitest";
import {
  builtInGenericNames,
  builtInTypeNames,
  hardLexerKeywords,
  lexerKeywords,
  parseBuiltInGenericNames,
  parseBuiltInTypeNames,
  parseContextualDeclarationWords,
  fileHeaderKeywords,
  parseDeclarationKinds,
  parseFileHeaderKinds,
  parseHardLexerKeywords,
  parseKeywordLexemes,
  parseLexerKeywords,
  parseStringConstants,
  liveTopLevelDeclarationKeywords,
  retiredSpellings,
  topLevelDeclarationKeywords,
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

const DECLARATION_SWITCH = `
    private void ParseDeclaration()
    {
        var doc = ParseDocComments();
        switch (Kind)
        {
            case TokenKind.Type:
                return ParseTypeAliasDecl(doc);
            case TokenKind.Shape:
                return ParseShapeDecl(doc, tags);
            default:
                throw ExpectedDeclarationError();
        }
    }

    private void Decoy()
    {
        switch (Kind)
        {
            case TokenKind.Verify:
                break;
        }
    }
`;

const COMBINED_CASE = DECLARATION_SWITCH.replace(
  "case TokenKind.Shape:",
  "case TokenKind.Shape or TokenKind.Entity:",
);

// The other two legal spellings of one case label. Each puts something after
// the colon, so a reader anchored to the end of the line sees no label at all.
const INLINE_CASE = DECLARATION_SWITCH.replace(
  "case TokenKind.Shape:\n                return ParseShapeDecl(doc, tags);",
  "case TokenKind.Shape: return ParseShapeDecl(doc, tags);",
);

const COMMENTED_CASE = DECLARATION_SWITCH.replace(
  "case TokenKind.Shape:",
  "case TokenKind.Shape: // the shape arm",
);

const FILE_HEADER = `
    private ParsedModule ParseModuleRoot()
    {
        var (name, isExtern, implPaths) = ParseModuleHeader();
        while (true)
        {
            if (Kind != TokenKind.Import) break;
        }
        if (Kind == TokenKind.Rationale) { }
        var declarations = ParseDeclarations();
    }

    private bool TryRejectNamespaceClause()
    {
        if (Kind != TokenKind.Identifier) return false;
        while (Kind == TokenKind.Dot) { }
    }

    private (string Name, bool IsExtern) ParseModuleHeader()
    {
        var isExtern = Match(TokenKind.Extern);
        if (Kind != TokenKind.Module) { }
        if (Kind == TokenKind.ImplKeyword)
        {
            while (Match(TokenKind.Comma)) { }
        }
    }

    private void ParseImportDecl()
    {
        if (Kind == TokenKind.Verify) { }
    }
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

  it("reads the compiler's built-in containers", () => {
    expect([...builtInGenericNames()].sort()).toEqual(["List", "Map", "Option", "Result", "Set"]);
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
    expect(names.has("Money")).toBe(false);
    expect(names.has("Duration")).toBe(true);
    expect(names.has("ExternFault")).toBe(true);
    expect(names.size).toBeGreaterThan(15);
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
    expect(keywords.has("then")).toBe(true);
    expect(keywords.has("and")).toBe(true);
    for (const released of ["foreach", "in", "or", "exists"]) {
      expect(keywords.has(released)).toBe(false);
    }
    expect(keywords.size).toBeGreaterThan(65);
  });

  it("spells each lexeme by the kind it produces", () => {
    expect(parseKeywordLexemes(KEYWORDS).get("Shape")).toBe("shape");
  });

  it("reads only Token.Keywords as hard lexer keywords", () => {
    const hard = hardLexerKeywords();
    expect(hard.has("module")).toBe(true);
    expect(hard.has("shape")).toBe(true);
    expect(hard.has("to")).toBe(false);
    expect(hard.has("Floor")).toBe(false);
    expect(parseHardLexerKeywords(KEYWORDS).has("module")).toBe(true);
  });

  it("reads contextual declaration words before the dispatch switch", () => {
    const source = DECLARATION_SWITCH.replace(
      "var doc = ParseDocComments();",
      'var doc = ParseDocComments(); if (IsContextual("tag")) return;',
    );
    expect([...parseContextualDeclarationWords(source)]).toEqual(["tag"]);
  });
});

describe("retired spellings", () => {
  it("reads every string constant, in order", () => {
    const source = [
      "public static class Old",
      "{",
      '    public const string A = "first";',
      "    public const int N = 3;",
      '    internal const string B = "second";',
      "}",
    ].join("\n");
    expect([...parseStringConstants(source)]).toEqual(["first", "second"]);
  });

  it("reads the compile-fix rename table", () => {
    expect(retiredSpellings().has("projection")).toBe(true);
  });

  it("leaves a retired word out of the live declaration openers", () => {
    expect(topLevelDeclarationKeywords().has("projection")).toBe(true);
    expect(liveTopLevelDeclarationKeywords().has("projection")).toBe(false);
    expect(liveTopLevelDeclarationKeywords().has("shape")).toBe(true);
  });
});

describe("top-level declaration keywords", () => {
  it("reads every case above the switch's default arm", () => {
    expect([...parseDeclarationKinds(DECLARATION_SWITCH)].sort()).toEqual(["Shape", "Type"]);
  });

  it("includes a modifier consumed before the declaration dispatch", () => {
    const source = DECLARATION_SWITCH.replace("var doc = ParseDocComments();",
      "var doc = ParseDocComments(); if (Kind == TokenKind.Private) Advance();");
    expect([...parseDeclarationKinds(source)].sort()).toEqual(["Private", "Shape", "Type"]);
  });

  it("reads no case from another method's switch", () => {
    expect(parseDeclarationKinds(DECLARATION_SWITCH).has("Verify")).toBe(false);
  });

  it("refuses a source it could not parse", () => {
    expect(() => parseDeclarationKinds("class Empty { }")).toThrow();
  });

  it.each([
    ["an arm on the label's own line", INLINE_CASE],
    ["a comment after the label", COMMENTED_CASE],
  ])("reads a label with %s", (_name, source) => {
    // The label ends at its colon, not at the end of the line. A reader that
    // required the line to end there dropped both of these in silence, and the
    // boundary then shipped one opener short with every gate green.
    expect([...parseDeclarationKinds(source)].sort()).toEqual(["Shape", "Type"]);
  });

  it("refuses a case label it cannot read, in place of dropping it", () => {
    // A combined label is legal C#. A reader that matches one kind per label
    // would drop both kinds here, and the boundary would lose two openers with
    // every gate still green.
    expect(() => parseDeclarationKinds(COMBINED_CASE)).toThrow(/Shape or TokenKind\.Entity/);
  });

  it("scans every keyword the parser reads before the declarations", () => {
    // The population is scanned, not listed, so a new pre-declaration section
    // arrives here on its own.
    expect([...parseFileHeaderKinds(FILE_HEADER)].sort()).toEqual([
      "Comma",
      "Dot",
      "Extern",
      "Identifier",
      "ImplKeyword",
      "Import",
      "Module",
      "Rationale",
    ]);
  });

  it("stops the file-header scan before the declarations", () => {
    expect(parseFileHeaderKinds(FILE_HEADER).has("Verify")).toBe(false);
  });

  it("refuses a source with no file-header region", () => {
    expect(() => parseFileHeaderKinds("class Empty { }")).toThrow();
  });

  it("reads the parser's own dispatch", () => {
    const words = topLevelDeclarationKeywords();
    expect([...words].sort()).toEqual([
      "const",
      "contextual",
      "entity",
      "enum",
      "error",
      "extern",
      "import",
      "module",
      "private",
      "projection",
      "public",
      "pure",
      "rationale",
      "shape",
      "tag",
      "trait",
      "type",
      "union",
    ]);
  });

  it("takes the file-header openers from the scan, not from a list", () => {
    // The scan finds five keywords before the declarations. `impl` is a clause
    // on the module line rather than a line opener, so it alone is dropped;
    // `extern` prefixes the module header and opens a declaration as well.
    const scanned = [...fileHeaderKeywords()].sort();
    expect(scanned).toEqual(["extern", "impl", "import", "module", "rationale"]);
    const boundary = topLevelDeclarationKeywords();
    expect(boundary.has("impl")).toBe(false);
    for (const opener of scanned.filter((word) => word !== "impl")) {
      expect(boundary.has(opener), opener).toBe(true);
    }
  });

  it("holds no word that opens a member of a body", () => {
    // The grammar's recovery boundary is this set. A member word in it would
    // end a body the member legally sits in.
    const words = topLevelDeclarationKeywords();
    for (const member of ["verify", "example", "implement", "check", "transitions", "using"]) {
      expect(words.has(member), member).toBe(false);
    }
  });
});
