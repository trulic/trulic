using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A module qualifier reaches every type its module declares (language
/// reference, "Qualified names"), so <c>L.Status.Full(s)</c> builds the
/// <c>Status</c> that <c>L</c>'s module declares, whatever this module declares
/// under that name. The grid crosses the QUALIFIER spelling (the alias, the
/// module path's last segment, the full path), a LOCAL NAMESAKE of the union
/// (none, a union, a shape, an alias, an enum, a union without the case, and
/// a field named <c>Status</c> of an unrelated record), the
/// POSITION that spells the case, and
/// the IMPORT shape (the whole module, a list that names <c>Status</c>, a list
/// that leaves it out, a list that names only the library's alias
/// <c>LStatus</c>, and no import of the library at all: <c>Gq.Mid</c> passes
/// its functions on as <c>Via</c> and <c>Read</c>).
/// <para>
/// The positions build the case (a call and a record literal), match it (a
/// positional and a record pattern), spell it through the alias as owner
/// (qualified and bare, built and matched, and built through a <c>Variants</c>
/// holder, called and payload-free), compare with it in a
/// <c>check</c>, and build it in a row's expectation. Six positions spell no
/// qualifier: bare arms over the library's union, a table column of it with
/// bare row patterns, and a bare <c>Status.Full</c> at the library's slot,
/// called, as a record literal, and through a <c>Variants</c> holder (called
/// and payload-free).
/// The positions that read no qualifier repeat over the qualifier axis.
/// </para>
/// <para>
/// The transitive import crosses only the six bare positions: under it no
/// qualifier names the library, so every qualified position would be one
/// refusal of an unknown head. That is the one omitted sub-cube.
/// </para>
/// <para>
/// The library's payload is a <c>String</c> and the local union's an
/// <c>Integer</c>, so a cell that reads the local namesake cannot pass: it is
/// refused, fails in the host, or fails a row. Every legal cell analyses
/// clean, compiles under Roslyn, and passes every verify row of both modules.
/// </para>
/// <para>
/// The axes are hand-kept. Nothing enumerates the spellings a qualifier takes
/// (<c>ImportBindings.QualifiersOf</c> lists them, and this grid writes the
/// same three) or the positions that spell a case, so a position missing here
/// is one no test runs.
/// </para>
/// </summary>
public class QualifiedCaseNamesakeGridTests
{
    private const string Library = """
        module Gq.Lib

        /// A status.
        union Status {
          Full(N: String)
          Empty
        }

        /// The status under another name.
        type LStatus: Status

        /// Makes a status.
        pure Make(s: String): Status
          verify "makes" {
            ("a") == Status.Full("a")
            ("") == Status.Empty
          }
        {
          if (s == "") {
            return Status.Empty;
          }
          return Status.Full(s);
        }

        /// Reads a status.
        pure Get(st: Status): String
          verify "gets" {
            (Status.Full("a")) == "a"
            (Status.Empty) == "-"
          }
        {
          return match st {
            Full(n) => n
            Empty => "-"
          };
        }
        """;

    private const string Middle = """
        module Gq.Mid

        import Gq.Lib { Status, Make, Get }

        /// Makes a status of the library.
        pure Via(s: String): Status
          verify "passes on" {
            ("a") == Status.Full("a")
            ("") == Status.Empty
          }
        {
          return Make(s);
        }

        /// Reads a status of the library.
        pure Read(st: Status): String
          verify "reads" {
            (Status.Full("a")) == "a"
            (Status.Empty) == "-"
          }
        {
          return Get(st);
        }
        """;

    internal static readonly string[] Qualifiers = ["L", "Lib", "Gq.Lib"];
    internal static readonly string[] Namesakes = ["none", "union", "shape", "alias", "enum", "unionLacking", "field"];
    internal static readonly string[] Positions =
        ["call", "record", "pattern", "recordPattern", "aliasOwner", "aliasOwnerCall", "aliasPattern",
         "bareAliasCall", "bareAliasRecord", "bareAliasPattern", "row", "check", "bareArms", "bareTable", "bareCase",
         "variantsCall", "variantsNullary", "bareCaseRecord",
         "aliasVariantsCall", "aliasVariantsNullary", "bareAliasVariantsCall", "bareAliasVariantsNullary"];
    internal static readonly string[] Imports = ["whole", "listed", "hidden", "alias", "transitive"];

    /// <summary>The positions that spell no qualifier, the only ones the
    /// transitive import crosses.</summary>
    private static readonly string[] BarePositions = ["bareArms", "bareTable", "bareCase", "variantsCall", "variantsNullary", "bareCaseRecord"];

    /// <summary>The position and the import are the core: the refusals are a
    /// function of them and the namesake, which meets every core pair.</summary>
    internal static readonly GridSample.Axes Axes = new([2, 3], 0, 1);

    public static IEnumerable<object[]> Cells() =>
        from qualifier in Qualifiers
        from namesake in Namesakes
        from position in Positions
        from import in Imports
        where import != "transitive" || BarePositions.Contains(position)
        select new object[] { qualifier, namesake, position, import };

    public static IEnumerable<object[]> SampledCells() => GridSample.Of(Cells(), Axes);

    [Fact]
    public void TheGrid_HasEveryCellLessTheTransitiveQualifiedOnes() =>
        Assert.Equal(
            Qualifiers.Length * Namesakes.Length * Positions.Length * Imports.Length
            - Qualifiers.Length * Namesakes.Length * (Positions.Length - BarePositions.Length),
            Cells().Count());

    internal static void EveryCell_HasItsOutcome(string qualifier, string namesake, string position, string import)
    {
        var app = App(qualifier, namesake, position, import);
        Assert.Equal(Expected(app, namesake, position, import), Outcome(app));
    }

    [GridPart]
    public sealed class EveryCell_HasItsOutcome_Part0
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(QualifiedCaseNamesakeGridTests.SampledCells(), 0);
        [Theory, MemberData(nameof(Cells))]
        public void EveryCell_HasItsOutcome(string qualifier, string namesake, string position, string import) =>
            QualifiedCaseNamesakeGridTests.EveryCell_HasItsOutcome(qualifier, namesake, position, import);
    }

    [GridPart]
    public sealed class EveryCell_HasItsOutcome_Part1
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(QualifiedCaseNamesakeGridTests.SampledCells(), 1);
        [Theory, MemberData(nameof(Cells))]
        public void EveryCell_HasItsOutcome(string qualifier, string namesake, string position, string import) =>
            QualifiedCaseNamesakeGridTests.EveryCell_HasItsOutcome(qualifier, namesake, position, import);
    }

    [GridPart]
    public sealed class EveryCell_HasItsOutcome_Part2
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(QualifiedCaseNamesakeGridTests.SampledCells(), 2);
        [Theory, MemberData(nameof(Cells))]
        public void EveryCell_HasItsOutcome(string qualifier, string namesake, string position, string import) =>
            QualifiedCaseNamesakeGridTests.EveryCell_HasItsOutcome(qualifier, namesake, position, import);
    }

    [GridPart]
    public sealed class EveryCell_HasItsOutcome_Part3
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(QualifiedCaseNamesakeGridTests.SampledCells(), 3);
        [Theory, MemberData(nameof(Cells))]
        public void EveryCell_HasItsOutcome(string qualifier, string namesake, string position, string import) =>
            QualifiedCaseNamesakeGridTests.EveryCell_HasItsOutcome(qualifier, namesake, position, import);
    }

    /// <summary>
    /// No refusal is at a qualified spelling. A local type named <c>Status</c>
    /// beside an import that makes the library's <c>Status</c> visible bare is
    /// TRULIC2003 at the import; a field named <c>Status</c> of another record
    /// is no type and conflicts with nothing. A bare <c>LStatus</c> under a list
    /// that leaves it out names nothing: TRULIC2002 at a call and a record
    /// literal, TRULIC2157 at each part of a pattern. A bare case at the
    /// library's slot (<c>Status.Full(s)</c>, its record literal, and either
    /// with a <c>Variants</c> holder) names the <c>Status</c> visible here: a
    /// local declaration where there is one, and none declares a case the
    /// slot's union takes, so TRULIC2099, with the local union's payload
    /// TRULIC2115 beside it. With no local type it names nothing where no
    /// import makes <c>Status</c> itself visible, also where only the alias
    /// <c>LStatus</c> over it is, and also beside an unrelated field named
    /// <c>Status</c>: TRULIC2002. Every other cell runs the ten rows of
    /// the three modules.
    /// </summary>
    private static string Expected(string app, string namesake, string position, string import)
    {
        var body = app.Split('\n').ToList().FindIndex(line => line.TrimStart().StartsWith("return ", StringComparison.Ordinal)) + 1;
        var localType = namesake is not ("none" or "field");
        var bareCase = position is "bareCase" or "bareCaseRecord" or "variantsCall" or "variantsNullary";
        if (localType && import is "whole" or "listed")
            return !bareCase ? "refused TRULIC2003@3"
                : namesake != "union" ? $"refused TRULIC2003@3 TRULIC2157@{body}"
                : position == "variantsNullary" ? $"refused TRULIC2003@3 TRULIC2147@{body}"
                : $"refused TRULIC2003@3 TRULIC2115@{body}";
        if (bareCase)
            return namesake switch
            {
                "none" or "field" => import is "whole" or "listed" ? "run 10" : $"refused TRULIC2002@{body}",
                "union" when position != "variantsNullary" => $"refused TRULIC2099@{body} TRULIC2115@{body}",
                _ => $"refused TRULIC2099@{body}",
            };
        return (import, position) switch
        {
            ("hidden", "bareAliasCall" or "bareAliasRecord" or "bareAliasVariantsCall" or "bareAliasVariantsNullary")
                => $"refused TRULIC2002@{body}",
            ("hidden", "bareAliasPattern") => $"refused TRULIC2157@{body + 1} TRULIC2157@{body + 1} TRULIC2157@{body + 2}",
            _ => "run 10",
        };
    }

    private static string App(string qualifier, string namesake, string position, string import)
    {
        var importLine = import switch
        {
            "whole" => "import Gq.Lib as L",
            "listed" => "import Gq.Lib as L { Status, LStatus, Make, Get }",
            "alias" => "import Gq.Lib as L { LStatus, Make, Get }",
            "transitive" => "import Gq.Mid { Via, Read }",
            _ => "import Gq.Lib as L { Make, Get }",
        };
        var local = namesake switch
        {
            "union" => "/// A local status.\nunion Status {\n  Full(N: Integer)\n  Empty\n}\n",
            "shape" => "/// A local status.\nshape Status {\n  N: Integer\n}\n",
            "alias" => "/// A local status.\ntype Status: Integer\n",
            "enum" => "/// A local status.\nenum Status {\n  A\n  B\n}\n",
            "unionLacking" => "/// A local status.\nunion Status {\n  A\n  B\n}\n",
            "field" => "/// An unrelated record.\nshape Wrapper {\n  Status: Integer\n}\n",
            _ => "",
        };
        var q = qualifier;
        var host = position switch
        {
            "call" => Host($"return Get({q}.Status.Full(s));", "\"\""),
            "record" => Host($"return Get({q}.Status.Full {{ N: s }});", "\"\""),
            "pattern" => Host($"return match Make(s) {{\n    {q}.Status.Full(v) => v\n    {q}.Status.Empty => \"-\"\n  }};"),
            "recordPattern" => Host($"return match Make(s) {{\n    {q}.Status.Full {{ N: v }} => v\n    {q}.Status.Empty => \"-\"\n  }};"),
            "aliasOwner" => Host($"return Get({q}.LStatus.Full {{ N: s }});", "\"\""),
            "aliasOwnerCall" => Host($"return Get({q}.LStatus.Full(s));", "\"\""),
            "aliasPattern" => Host($"return match Make(s) {{\n    {q}.LStatus.Full {{ N: v }} => v\n    {q}.LStatus.Empty => \"-\"\n  }};"),
            "bareAliasCall" => Host("return Get(LStatus.Full(s));", "\"\""),
            "bareAliasRecord" => Host("return Get(LStatus.Full { N: s });", "\"\""),
            "bareAliasPattern" => Host("return match Make(s) {\n    LStatus.Full(v) => v\n    LStatus.Empty => \"-\"\n  };"),
            "bareArms" => Host("return match Make(s) {\n    Full(v) => v\n    Empty => \"-\"\n  };"),
            "bareTable" => Host("let st = Make(s);\n  return table (st) {\n    (Full(v)) => v\n    (Empty) => \"-\"\n  };"),
            "bareCase" => Host("return Get(Status.Full(s));", "\"\""),
            "variantsCall" => Host("return Get(Status.Variants.Full(s));", "\"\""),
            "variantsNullary" => Host("if (s == \"\") {\n    return Get(Status.Variants.Empty);\n  }\n  return s;"),
            "bareCaseRecord" => Host("return Get(Status.Full { N: s });", "\"\""),
            "aliasVariantsCall" => Host($"return Get({q}.LStatus.Variants.Full(s));", "\"\""),
            "aliasVariantsNullary" => Host($"if (s == \"\") {{\n    return Get({q}.LStatus.Variants.Empty);\n  }}\n  return s;"),
            "bareAliasVariantsCall" => Host("return Get(LStatus.Variants.Full(s));", "\"\""),
            "bareAliasVariantsNullary" => Host("if (s == \"\") {\n    return Get(LStatus.Variants.Empty);\n  }\n  return s;"),
            "row" => $$"""
                /// The host.
                pure Host(s: String): String
                  verify "answers" {
                    ("a") == Get({{q}}.Status.Full("a"))
                    ("") == Get({{q}}.Status.Empty)
                  }
                {
                  return Get(Make(s));
                }
                """,
            _ => $$"""
                /// A refusal.
                error Bad {
                  Blank
                }

                /// The host.
                pure Host(s: String): String
                  rejects Bad
                  check Make(s) != {{q}}.Status.Empty rejects Bad.Blank
                  verify "answers" {
                    ("a") == "a"
                    ("") rejects Bad.Blank
                  }
                {
                  return Get(Make(s));
                }
                """,
        };
        // Through Gq.Mid the library's functions are Via and Read.
        if (import == "transitive")
            host = host.Replace("Make(", "Via(", StringComparison.Ordinal).Replace("Get(", "Read(", StringComparison.Ordinal);
        return $"module Gq.App\n\n{importLine}\n\n{local}\n{host}\n";
    }

    private static string Host(string body, string empty = "\"-\"") => $$"""
        /// The host.
        pure Host(s: String): String
          verify "answers" {
            ("a") == "a"
            ("") == {{empty}}
          }
        {
          {{body}}
        }
        """;

    /// <summary>A namesake imported from another module is refused as a local
    /// one is, and the remedy names its import rather than a rename.</summary>
    [Fact]
    public void AnImportedNamesake_IsRefused_AndTheRemedyNamesItsImport()
    {
        const string other = "module Gq.Other\n\n/// Another status.\nshape Status {\n  N: Integer\n}\n";
        var app = "module Gq.App\n\nimport Gq.Other { Status }\nimport Gq.Lib as L { Get }\n\n"
            + Host("return Get(Status.Full(s));", "\"\"") + "\n";
        Assert.Equal(
            ["TRULIC2099@13: Value 'Status.Full' names 'Status', which here is the shape 'Gq.Other.Status', not "
             + "'Gq.Lib.Status' — the declared union of parameter 'st' of function 'Get'. Write the case through an "
             + "import of 'Gq.Lib' that reaches 'Status', or leave 'Status' out of the import of 'Gq.Other'."],
            Errors(Library, other, app));
    }

    /// <summary>A match over the library's union beside a local union of its
    /// name, which lacks the case, names the matched union by module.</summary>
    [Fact]
    public void AnUncoveredCase_NamesTheMatchedUnionByModule_BesideANamesake()
    {
        var app = "module Gq.App\n\nimport Gq.Mid { Via }\n\n/// A local status.\nunion Status {\n  Full(N: Integer)\n}\n\n"
            + Host("return match Via(s) {\n    Full(v) => v\n  };") + "\n";
        Assert.Equal(
            ["TRULIC2077@17: Match on 'Gq.Lib.Status' does not cover variant 'Empty'"],
            Errors(Library, Middle, app));
    }

    /// <summary>An unrelated alias whose union shares the case's owner name
    /// admits nothing: the case is refused with and without that import, and
    /// the remedy names no alias, since the alias renames another union.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnUnrelatedAliasImport_AdmitsNoCaseOwner(bool withAlias)
    {
        const string other = """
            module Gq.Other

            /// Another status.
            union Status {
              Full(N: String)
              Gone
            }

            /// Reads another status.
            pure Read(st: Status): String
              verify "reads" {
                (Status.Full("a")) == "a"
                (Status.Gone) == "-"
              }
            {
              return match st {
                Full(n) => n
                Gone => "-"
              };
            }
            """;
        var app = "module Gq.App\n\n" + (withAlias ? "import Gq.Lib as L { LStatus }\n" : "")
            + "import Gq.Other as O { Read }\n\n" + Host("return Read(Status.Full(s));", "\"\"") + "\n";
        Assert.Equal(
            [$"TRULIC2002@{(withAlias ? 13 : 12)}: Qualified name 'Status.Full' is not defined: 'Status' names no "
             + "binding, field, type, function, variant, or import visible here"],
            Errors(Library, other, app));
    }

    /// <summary>A local alias over a union that lacks the case is named as the
    /// alias, over its union.</summary>
    [Fact]
    public void ALocalAliasOverAUnionWithoutTheCase_IsNamedAsTheAlias()
    {
        var app = "module Gq.App\n\nimport Gq.Lib as L { Get }\n\n/// Another union.\nunion Other {\n  A\n  B\n}\n\n"
            + "/// A local status.\ntype Status: Other\n\n" + Host("return Get(Status.Full(s));", "\"\"") + "\n";
        Assert.Equal(
            ["TRULIC2099@21: Value 'Status.Full' names 'Status', which here is the alias 'Gq.App.Status' over the union "
             + "'Gq.App.Other', which declares no 'Full', not 'Gq.Lib.Status' — the declared union of parameter 'st' of "
             + "function 'Get'. Write the case through an import of 'Gq.Lib' that reaches 'Status', or rename the local alias."],
            Errors(Library, app));
    }

    /// <summary>
    /// A type the library names <c>Variants</c> is read as written: the
    /// <c>Variants</c> holder is dropped only where the path as written names
    /// no case. Each program compiles and runs its rows.
    /// </summary>
    [Theory]
    [InlineData("alias", "return L.Get(L.Variants.Full(s));", "(\"a\") == \"a\"", 1)]
    [InlineData("alias", "if (s == \"\") {\n    return L.Get(L.Variants.Empty);\n  }\n  return s;", "(\"a\") == \"a\"\n    (\"\") == \"-\"", 2)]
    [InlineData("alias listed", "return Get(Variants.Full(s));", "(\"a\") == \"a\"", 1)]
    [InlineData("alias", "let v = L.Variants.Full(s);\n  return L.Get(v);", "(\"a\") == \"a\"", 1)]
    [InlineData("alias", "if (L.Make(s) == L.Variants.Empty) {\n    return \"-\";\n  }\n  return s;", "(\"a\") == \"a\"\n    (\"\") == \"-\"", 2)]
    [InlineData("alias", "return L.Get(L.Variants.Full { N: s });", "(\"a\") == \"a\"", 1)]
    [InlineData("enum", "return L.Name(L.Variants.Full);", "(\"a\") == \"f\"", 1)]
    public void ATypeNamedVariants_KeepsItsOwnReading(string library, string body, string rows, int rowCount)
    {
        var extra = library == "enum"
            ? "\n/// A level.\nenum Variants {\n  Full\n  Low\n}\n\n/// Names a level.\npure Name(v: Variants): String\n"
              + "  verify \"names\" {\n    (Variants.Full) == \"f\"\n    (Variants.Low) == \"l\"\n  }\n{\n  return match v {\n"
              + "    Full => \"f\"\n    Low => \"l\"\n  };\n}\n"
            : "\n/// The status under a third name.\ntype Variants: Status\n";
        var import = library == "alias listed" ? "import Gq.Lib as L { Variants, Get }" : "import Gq.Lib as L";
        var app = $"module Gq.App\n\n{import}\n\n/// The host.\npure Host(s: String): String\n  verify \"answers\" {{\n    {rows}\n  }}\n{{\n  {body}\n}}\n";
        var libraryRows = library == "enum" ? 2 : 0;
        Assert.Equal($"run {8 + libraryRows + rowCount}", Outcome(app, Library + extra));
    }

    /// <summary>A generic union's alias named <c>Variants</c> is a pattern's
    /// two-part owner, not a holder: the match emits. The host still refuses
    /// an arm over a type named <c>Variants</c> (CS0426, as on the base; plan
    /// item BT), which this cell pins until that is fixed.</summary>
    [Fact]
    public void AnAliasNamedVariants_OwnsATwoPartPattern()
    {
        const string app = """
            module Gq.App

            /// A box.
            union Box<T> {
              Empty
              Full(N: T)
            }

            /// The box of text.
            type Variants: Box<String>

            /// Picks.
            pure Pick(v: Box<String>): String
              verify "picks" {
                (Box.Empty) == ""
                (Box.Full("a")) == "full"
              }
            {
              return match v {
                Variants.Empty => ""
                _ => "full"
              };
            }
            """;
        Assert.Equal("host CS0426", Outcome(app));
    }

    /// <summary>A record literal whose two-part owner is an undeclared
    /// <c>Variants</c>, and a call whose owner repeats the head, keep the
    /// refusals they had before the owner split was shared.</summary>
    [Theory]
    [InlineData("import Gq.Lib as L { Get }", "let x = Variants.Full { N: s };\n  return s;",
        "TRULIC2001@12: Type 'Variants.Full' is not defined",
        "TRULIC2002@12: Qualified name 'Variants.Full' is not defined: 'Variants' names no binding, field, type, "
        + "function, variant, or import visible here")]
    [InlineData("import Gq.Lib as L { LStatus, Get }", "return Get(Status.Status.Full(s));",
        "TRULIC2157@12: `Status.Status.Full` names nothing callable here")]
    public void AnOwnerTheSharedSplitWouldMisread_KeepsItsRefusal(string import, string body, params string[] errors)
    {
        var app = $"module Gq.App\n\n{import}\n\n" + Host(body, "\"\"") + "\n";
        Assert.Equal(errors, Errors(Library, app));
    }

    private const string GenericBox = """

        /// A box.
        union Box<T> {
          Held(V: T)
          Nothing
        }

        /// Boxes a text.
        pure MakeBox(s: String): Box<String>
          verify "boxes" {
            ("a") == Box.Held("a")
            ("") == Box.Nothing
          }
        {
          if (s == "") {
            return Box.Nothing;
          }
          return Box.Held(s);
        }
        """;

    /// <summary>A module-qualified arm over an instance of a generic library
    /// union reads its payload at the subject's type arguments, beside a local
    /// namesake and without one: each program compiles and runs.</summary>
    [Theory]
    [InlineData("L.Box.Held(v) => v", true)]
    [InlineData("L.Box.Held(v) => v", false)]
    [InlineData("L.Box.Held { V: v } => v", true)]
    [InlineData("L.Box.Held { V: v } => v", false)]
    public void AQualifiedArmOverAGenericUnion_ReadsThePayloadAtTheSubjectsArguments(string arm, bool namesake)
    {
        var local = namesake ? "/// A local box.\nunion Box {\n  Held(V: Integer)\n  Nothing\n}\n\n" : "";
        var app = $"module Gq.App\n\nimport Gq.Lib as L {{ MakeBox }}\n\n{local}"
            + Host($"return match MakeBox(s) {{\n    {arm}\n    L.Box.Nothing => \"-\"\n  }};") + "\n";
        Assert.Equal("run 12", Outcome(app, Library + GenericBox));
    }

    /// <summary>The hidden-base remedy names the alias only where the union it
    /// renames declares the case; else the case is refused with the generic
    /// text, since the alias names no such case either.</summary>
    [Fact]
    public void AHiddenBaseRemedy_NamesNoCaseTheUnionLacks()
    {
        var app = "module Gq.App\n\nimport Gq.Lib as L { LStatus, Get }\n\n"
            + Host("let x = Status.Count;\n  return s;", "\"\"") + "\n";
        Assert.Equal(
            ["TRULIC2002@12: Qualified name 'Status.Count' is not defined: 'Status' names no binding, field, type, "
             + "function, variant, or import visible here"],
            Errors(Library, app));
    }

    /// <summary>A case value whose module qualifier resolves to nothing names
    /// no owner, so a local namesake of its owner segment never answers: only
    /// the undefined qualifier is reported.</summary>
    [Fact]
    public void AnUnresolvedQualifier_LeavesALocalNamesakeOut()
    {
        var app = "module Gq.App\n\nimport Gq.Lib as L { Get }\n\n/// A local status.\nunion Status {\n  Full(N: Integer)\n  Empty\n}\n\n"
            + Host("return Get(Q.Status.Full(1));", "\"\"") + "\n";
        Assert.Equal(
            ["TRULIC2002@18: Qualified name 'Q.Status.Full' is not defined: 'Q' names no binding, field, type, "
             + "function, variant, or import; did you mean 's'?"],
            Errors(Library, app));
    }

    private static List<string> Errors(params string[] sources) =>
        [.. SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line}: {d.Message}")];

    /// <summary>
    /// <c>run</c> and the number of rows where analysis is clean, the project
    /// compiles and every row passes; else each error with its line, the
    /// host's error ids, or the rows that did not pass.
    /// </summary>
    private static string Outcome(string app, string library = Library)
    {
        var modules = new[] { library, Middle, app }.Select(TrulicParser.Parse).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line}")
            .OrderBy(error => error, StringComparer.Ordinal)
            .ToList();
        if (errors.Count > 0)
            return "refused " + string.Join(" ", errors);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Lib.trulic", "Mid.trulic", "App.trulic"], config: null).ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));
        var host = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct()
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        if (host.Count > 0)
            return "host " + string.Join(" ", host);
        using var pe = new MemoryStream();
        Assert.True(compilation.Emit(pe).Success);
        var rows = EmittedManifest.EntriesIn(Assembly.Load(pe.ToArray()))
            .Select(entry =>
            {
                var context = new RecordingRunContext();
                entry.Run(context);
                return (entry.Name, context.Outcome);
            })
            .ToList();
        var failed = rows.Where(row => row.Outcome != VerifyOutcome.Pass).Select(row => $"{row.Name}:{row.Outcome}").ToList();
        return failed.Count == 0 ? $"run {rows.Count}" : "rows " + string.Join(" ", failed);
    }
}
