using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A case may be written through the <c>Variants</c> holder of its union, and a
/// type may be named <c>Variants</c>; the path is read as written first, and the
/// holder is dropped only where that names no case (language reference,
/// "Qualified names"). An enum holds no <c>Variants</c> (§3.5.2), so its member
/// written through one is TRULIC2002.
/// <para>
/// The grid crosses the OWNER of the case (a union, an alias over it, an alias
/// over it named <c>Variants</c>, and an enum), the SPELLING of the owner (the
/// owner alone, with a <c>Variants</c> holder, under the module qualifier, and
/// under the module qualifier with a holder), and the POSITION that spells the
/// case (an argument, a <c>return</c>, a payload-free arm, a positional and a
/// record arm, a <c>table</c> row, and a <c>verify</c> row's expected side).
/// An enum member carries no payload, so the enum omits the positional and the
/// record arm: that is the one omitted sub-cube.
/// </para>
/// <para>
/// Every legal cell analyses clean, compiles under Roslyn, and passes every
/// verify row of both modules. Each refused cell is the one TRULIC2002, with
/// its message, help and position.
/// </para>
/// <para>
/// The axes are hand-kept. Nothing enumerates the positions that spell a case
/// or the owners a case may be written through.
/// </para>
/// </summary>
public class VariantsHolderGridTests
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

        /// The status under a third name.
        type Variants: Status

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

    private const string EnumLibrary = """
        module Gq.Hue

        /// A level.
        enum Color {
          Full
          Empty
        }

        /// Makes a level.
        pure Make(s: String): Color
          verify "makes" {
            ("a") == Color.Full
            ("") == Color.Empty
          }
        {
          if (s == "") {
            return Color.Empty;
          }
          return Color.Full;
        }

        /// Reads a level.
        pure Get(c: Color): String
          verify "gets" {
            (Color.Full) == "a"
            (Color.Empty) == "-"
          }
        {
          return match c {
            Full => "a"
            Empty => "-"
          };
        }
        """;

    internal static readonly string[] Owners = ["union", "alias", "variantsAlias", "enum"];
    internal static readonly string[] Spellings = ["owner", "holder", "module", "moduleHolder"];
    internal static readonly string[] Positions = ["argument", "return", "arm", "armPositional", "armRecord", "table", "row"];

    /// <summary>The positions that read a payload, which an enum member has not.</summary>
    private static readonly string[] PayloadPositions = ["armPositional", "armRecord"];

    public static IEnumerable<object[]> Cells() =>
        from owner in Owners
        from spelling in Spellings
        from position in Positions
        where owner != "enum" || !PayloadPositions.Contains(position)
        select new object[] { owner, spelling, position };

    [Fact]
    public void TheGrid_HasEveryCellLessTheEnumPayloadOnes() =>
        Assert.Equal(
            Owners.Length * Spellings.Length * Positions.Length - Spellings.Length * PayloadPositions.Length,
            Cells().Count());

    /// <summary>
    /// An enum member written through a holder is refused; every other cell
    /// runs the six rows of the two modules. Rules, not a list: a refusal the
    /// owner does not give is a cell that runs.
    /// </summary>
    [Theory, MemberData(nameof(Cells))]
    public void EveryCell_HasItsOutcome(string owner, string spelling, string position)
    {
        var (app, path) = App(owner, spelling, position);
        Assert.Equal(Expected(app, owner, spelling, path), Outcome(owner == "enum" ? EnumLibrary : Library, app));
    }

    private static string Expected(string app, string owner, string spelling, string path)
    {
        if (owner != "enum" || spelling is not ("holder" or "moduleHolder"))
            return "run 6";
        var lines = app.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(path, StringComparison.Ordinal));
        var column = lines[line].IndexOf(path, StringComparison.Ordinal) + 1;
        var remedy = path.Replace(".Variants.", ".", StringComparison.Ordinal);
        return $"refused TRULIC2002@{line + 1}:{column}: Qualified name '{path}' is not defined: the enum "
               + $"'Gq.Hue.Color' holds no 'Variants' (Write '{remedy}'.)";
    }

    /// <summary>The program for a cell and the spelling of its payload-free case.</summary>
    private static (string App, string Path) App(string owner, string spelling, string position)
    {
        var type = owner switch
        {
            "alias" => "LStatus",
            "variantsAlias" => "Variants",
            "enum" => "Color",
            _ => "Status",
        };
        var o = spelling switch
        {
            "holder" => $"{type}.Variants",
            "module" => $"L.{type}",
            "moduleHolder" => $"L.{type}.Variants",
            _ => type,
        };
        var import = owner == "enum"
            ? "import Gq.Hue as L { Color, Make, Get }"
            : "import Gq.Lib as L { Status, LStatus, Variants, Make, Get }";
        var result = owner == "enum" ? "Color" : "Status";
        var empty = $"{o}.Empty";
        var host = position switch
        {
            "argument" => Host($"if (s == \"\") {{\n    return Get({empty});\n  }}\n  return s;"),
            "return" => $$"""
                /// The host.
                pure Host(s: String): {{result}}
                  verify "answers" {
                    ("a") == Make("a")
                    ("") == Make("")
                  }
                {
                  if (s == "") {
                    return {{empty}};
                  }
                  return Make(s);
                }
                """,
            "arm" => Host($"return match Make(s) {{\n    {empty} => \"-\"\n    _ => s\n  }};"),
            "armPositional" => Host($"return match Make(s) {{\n    {o}.Full(v) => v\n    {empty} => \"-\"\n  }};"),
            "armRecord" => Host($"return match Make(s) {{\n    {o}.Full {{ N: v }} => v\n    {empty} => \"-\"\n  }};"),
            "table" => Host($"let st = Make(s);\n  return table (st) {{\n    ({empty}) => \"-\"\n    (_) => s\n  }};"),
            _ => $$"""
                /// The host.
                pure Host(s: String): {{result}}
                  verify "answers" {
                    ("a") == Make("a")
                    ("") == {{empty}}
                  }
                {
                  return Make(s);
                }
                """,
        };
        return ($"module Gq.App\n\n{import}\n\n{host}\n", empty);
    }

    private static string Host(string body) => $$"""
        /// The host.
        pure Host(s: String): String
          verify "answers" {
            ("a") == "a"
            ("") == "-"
          }
        {
          {{body}}
        }
        """;

    /// <summary>A local enum's member written through a holder is refused at
    /// the path, the reproduction of plan item BT.</summary>
    [Fact]
    public void ALocalEnumMember_ThroughAHolder_IsRefused()
    {
        const string app = """
            module Gq.App

            /// A color.
            enum Color {
              Red
              Blue
            }

            /// The host.
            pure Host(s: String): Color
              verify "answers" {
                ("a") == Color.Red
              }
            {
              return Color.Variants.Red;
            }
            """;
        Assert.Equal(
            "refused TRULIC2002@15:10: Qualified name 'Color.Variants.Red' is not defined: the enum 'Gq.App.Color' "
            + "holds no 'Variants' (Write 'Color.Red'.)",
            Outcome(app));
    }

    /// <summary>An enum may name a member <c>Variants</c>; that member is a
    /// value, and a path on it reads a member of the value: <c>Mode.Variants</c>
    /// runs, and <c>Mode.Variants.Other</c> is TRULIC2123 as
    /// <c>Mode.Other.Variants</c> is, never <c>Mode.Other</c>.</summary>
    [Theory]
    [InlineData("Mode.Variants", "run 1")]
    [InlineData("Mode.Variants.Other", "refused TRULIC2123@15:24: Member 'Other' is not declared for this value ()")]
    [InlineData("Mode.Other.Variants", "refused TRULIC2123@15:21: Member 'Variants' is not declared for this value ()")]
    public void AnEnumMemberNamedVariants_IsAValue(string value, string expected)
    {
        var app = $$"""
            module Gq.App

            /// A mode.
            enum Mode {
              Variants
              Other
            }

            /// The host.
            pure Host(s: String): Mode
              verify "answers" {
                ("a") == Mode.Variants
              }
            {
              return {{value}};
            }
            """;
        Assert.Equal(expected, Outcome(app));
    }

    /// <summary>A member named <c>Variants</c> is a value in a pattern too:
    /// <c>Mode.Variants.Other</c> in an arm and in a <c>table</c> row is
    /// TRULIC2123 at <c>Other</c>, never the case <c>Mode.Other</c>, and
    /// <c>Mode.Other.Variants</c> is TRULIC2123 at <c>Variants</c>, as the
    /// value is.</summary>
    [Theory]
    [InlineData("match m {\n    Mode.Variants.Other => \"o\"\n    _ => \"v\"\n  }", "Other", 19)]
    [InlineData("table (m) {\n    (Mode.Variants.Other) => \"o\"\n    (_) => \"v\"\n  }", "Other", 20)]
    [InlineData("match m {\n    Mode.Other.Variants => \"o\"\n    _ => \"v\"\n  }", "Variants", 16)]
    [InlineData("table (m) {\n    (Mode.Other.Variants) => \"o\"\n    (_) => \"v\"\n  }", "Variants", 17)]
    public void AnEnumMemberNamedVariants_IsAValue_InAPattern(string matched, string member, int column)
    {
        var app = $$"""
            module Gq.App

            /// A mode.
            enum Mode {
              Variants
              Other
            }

            /// The host.
            pure Host(m: Mode): String
              verify "v" {
                (Mode.Other) == "o"
              }
            {
              return {{matched}};
            }
            """;
        Assert.Equal($"refused TRULIC2123@16:{column}: Member '{member}' is not declared for this value ()", Outcome(app));
    }

    /// <summary>
    /// A field named like the enum, or like the module qualifier, heads no
    /// pattern: an enum member through a holder is refused there as anywhere,
    /// and the spelling without the holder runs.
    /// </summary>
    [Theory]
    [InlineData("color", "Color.Variants.Red", "refused TRULIC2002@13:5: Qualified name 'Color.Variants.Red' is not defined: "
        + "the enum 'Gq.App.Color' holds no 'Variants' (Write 'Color.Red'.)")]
    [InlineData("color", "Color.Red", "run 4")]
    [InlineData("module", "L.Color.Variants.Empty", "refused TRULIC2002@9:5: Qualified name 'L.Color.Variants.Empty' is not "
        + "defined: the enum 'Gq.Hue.Color' holds no 'Variants' (Write 'L.Color.Empty'.)")]
    [InlineData("module", "L.Color.Empty", "run 4")]
    public void AnEnumHolderUnderAFieldOfItsName_IsRefused(string field, string pattern, string expected)
    {
        if (field == "color")
        {
            var local = $$"""
                module Gq.App

                /// A color.
                enum Color {
                  Red
                  Blue
                }

                /// An item.
                shape Item {
                  Color: Color
                  check match Color {
                    {{pattern}} => true
                    _ => false
                  } rejects NotRed
                }
                """;
            Assert.Equal(expected, Outcome(EnumLibrary, local));
            return;
        }
        var app = $$"""
            module Gq.App

            import Gq.Hue as L { Make }

            /// An item.
            shape Item {
              L: String
              check match Make(L) {
                {{pattern}} => false
                _ => true
              } rejects EmptyVal
            }
            """;
        Assert.Equal(expected, Outcome(EnumLibrary, app));
    }

    /// <summary>An enum member through a holder is refused where a member
    /// follows it.</summary>
    [Fact]
    public void AnEnumHolder_FollowedByAMember_IsRefused()
    {
        const string text = """
            module Gq.App

            /// A color.
            enum Color {
              Red
              Blue
            }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "Red"
              }
            {
              return Color.Variants.Red.Text;
            }
            """;
        Assert.Equal(
            "refused TRULIC2002@15:10: Qualified name 'Color.Variants.Red.Text' is not defined: the enum 'Gq.App.Color' "
            + "holds no 'Variants' (Write 'Color.Red.Text'.)",
            Outcome(text));
    }

    /// <summary>An enum member through a holder is refused in a pattern over
    /// the enum where an import list leaves the enum out.</summary>
    [Fact]
    public void AnEnumHolder_HiddenByTheImport_IsRefusedInAPattern()
    {
        const string hidden = """
            module Gq.App

            import Gq.Hue { Make }

            /// The host.
            pure Host(s: String): String
              verify "answers" {
                ("a") == "a"
                ("") == "-"
              }
            {
              return match Make(s) {
                Color.Variants.Empty => "-"
                _ => s
              };
            }
            """;
        Assert.Equal(
            "refused TRULIC2002@13:5: Qualified name 'Color.Variants.Empty' is not defined: the enum 'Gq.Hue.Color' "
            + "holds no 'Variants' (Write 'Color.Empty'.)",
            Outcome(EnumLibrary, hidden));
    }

    private const string Holders = """
        module Gq.Lib

        /// A status.
        union Status {
          Full(N: String)
          Empty
        }

        /// The status under a third name.
        type Variants: Status

        /// A box.
        union Box<T> {
          Full(V: T)
          Empty
        }

        /// A fault.
        error Fault {
          Bad
          Worse
        }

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

        /// Boxes a text.
        pure MakeBox(s: String): Box<String>
          verify "boxes" {
            ("a") == Box.Full("a")
            ("") == Box.Empty
          }
        {
          if (s == "") {
            return Box.Empty;
          }
          return Box.Full(s);
        }

        /// Parses a text.
        pure Parse(s: String): String
          rejects Fault
          check s != "b" rejects Fault.Bad
          check s != "w" rejects Fault.Worse
          verify "parses" {
            ("a") == "a"
            ("b") rejects Fault.Bad
            ("w") rejects Fault.Worse
          }
        {
          return s;
        }
        """;

    /// <summary>
    /// A holder over an owner an import list leaves out, over a generic
    /// union under its module, and over an error in a handling form, matches
    /// the case; a case with a payload builds through a holder. Each program
    /// compiles and runs its rows.
    /// </summary>
    [Theory]
    [InlineData("import Gq.Lib as L { Make }", "return match Make(s) {\n    Status.Variants.Full(v) => v\n    Status.Variants.Empty => \"-\"\n  };", "(\"a\") == \"a\"\n    (\"\") == \"-\"", 9)]
    [InlineData("import Gq.Lib as L { Make }", "return match Make(s) {\n    Status.Variants.Full { N: v } => v\n    Status.Variants.Empty => \"-\"\n  };", "(\"a\") == \"a\"\n    (\"\") == \"-\"", 9)]
    [InlineData("import Gq.Lib { Parse }", "return match Parse(s) {\n    v => v\n    Fault.Variants.Bad => \"bad\"\n    Fault.Variants.Worse => \"w\"\n  };", "(\"a\") == \"a\"\n    (\"b\") == \"bad\"\n    (\"w\") == \"w\"", 10)]
    [InlineData("import Gq.Lib as L { MakeBox }", "return match MakeBox(s) {\n    L.Box.Variants.Full(v) => v\n    L.Box.Variants.Empty => \"-\"\n  };", "(\"a\") == \"a\"\n    (\"\") == \"-\"", 9)]
    [InlineData("import Gq.Lib as L { Fault, Parse }", "return match Parse(s) {\n    v => v\n    L.Fault.Variants.Bad => \"b!\"\n    Fault.Variants.Worse => \"w!\"\n  };", "(\"a\") == \"a\"\n    (\"b\") == \"b!\"\n    (\"w\") == \"w!\"", 10)]
    [InlineData("import Gq.Lib as L { Status, Make }", "return Get(Status.Variants.Full(s)) + Get(L.Status.Variants.Full(s)) + Get(L.Status.Variants.Full { N: s });", "(\"a\") == \"aaa\"", 10)]
    public void AHolder_OverEachOwner_MatchesAndBuilds(string import, string body, string rows, int ran)
    {
        var get = body.Contains("Get(", StringComparison.Ordinal)
            ? "/// Reads.\npure Get(st: Status): String\n  verify \"g\" {\n    (Status.Full(\"a\")) == \"a\"\n    (Status.Empty) == \"-\"\n  }\n"
              + "{\n  return match st {\n    Full(n) => n\n    Empty => \"-\"\n  };\n}\n\n"
            : "";
        var app = $"module Gq.App\n\n{import}\n\n{get}/// The host.\npure Host(s: String): String\n  verify \"v\" {{\n    {rows}\n  }}\n{{\n  {body}\n}}\n";
        Assert.Equal($"run {ran}", Outcome(Holders, app));
    }

    private const string R5Namesake = "they are different declarations that share a name — the pattern must name a variant of ";
    private const string R5Nope = "Pattern 'Nope' is not a variant of 'Gq.App.Fault', the union the pattern names. The arm can "
                                  + "never match; check the spelling or name a variant of 'Gq.App.Fault'. ()";

    /// <summary>
    /// A handling arm is a case of the success value where its bound
    /// qualifier, or the type it renames, is the call's success type or shares
    /// its base, through any number of aliases (<c>i4</c>: <c>L.Alias2.Other</c>
    /// where the call returns <c>Alias2</c>, <c>type Alias2: Alias</c>). Any other
    /// arm that bears the error's name is a kind: a namesake of the error in
    /// another module is a kind of the wrong owner (<c>j1</c>, <c>j3</c>, TRULIC2098),
    /// and an unknown case through it or through a local alias of it is a kind
    /// the error lacks (<c>j2</c>, <c>j4</c>, TRULIC2100). A shared base counts
    /// only where it has cases: a local alias of <c>Integer</c> named like the
    /// error, over a call that returns another alias of <c>Integer</c>, is a kind of
    /// the wrong owner (<c>k1</c>, TRULIC2098). The success arm is
    /// analysis-clean; the host fails it as it fails any success case a
    /// handling arm names (<c>probes/1374-a-handling-arm-names-a-success-case</c>).
    /// </summary>
    [Theory]
    [InlineData("j1-namesake-kind", "refused TRULIC2098@17:5: Pattern 'Mine' is a variant of 'Gq.App.Fault', not of "
        + "'Gq.Lib.Fault' — the declared union of match subject 'Parse(s)'. The arm can never match; " + R5Namesake
        + "'Gq.Lib.Fault' or remove it. ()")]
    [InlineData("j2-namesake-nope", "refused TRULIC2100@17:5: " + R5Nope)]
    [InlineData("j3-reverse", "refused TRULIC2098@30:5: Pattern 'Other' is a variant of 'Gq.Lib.Fault', not of "
        + "'Gq.App.Fault' — the declared union of match subject 'Parse(s)'. The arm can never match; " + R5Namesake
        + "'Gq.App.Fault' or remove it. ()")]
    [InlineData("j4-local-alias-nope", "refused TRULIC2100@20:5: " + R5Nope)]
    [InlineData("k1-scalar-base", "refused TRULIC2098@20:5: Pattern 'Big' is a variant of 'Gq.App.Code', not of "
        + "'Gq.Lib.Code' — the declared union of match subject 'Make(i)'. The arm can never match; " + R5Namesake
        + "'Gq.Lib.Code' or remove it. ()")]
    [InlineData("i4-two-hop", "clean")]
    public void AHandlingArmThroughANamesakeOrAnAlias_HasItsReading(string name, string expected)
    {
        var (library, app) = RoundTwoPrograms[name];
        if (expected == "clean")
        {
            Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(library!), TrulicParser.Parse(app)]).Diagnostics
                .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                .Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}: {d.Message}"));
            return;
        }
        Assert.Equal(expected, Outcome(library!, app));
    }

    private const string R6ScalarCodeLibrary =
        """
        module Gq.Lib

        /// A code.
        type Code: Integer
          check value > 0 rejects Low
          verify "code" {
            (1) == 1
            (0) rejects Low
          }

        /// A count.
        type Count: Integer

        /// Makes a count.
        pure Make(i: Integer): Count
          rejects Code.Low
          check i > 0 rejects Code.Low
          verify "makes" {
            (1) == Count(1)
            (0) rejects Code.Low
          }
        {
          return Count(i);
        }
        """;

    private const string R5RemoteFaultLibrary =
        """
        module Gq.Lib

        /// A remote fault.
        error Fault {
          Bad
          Worse
        }

        /// Parses a text.
        pure Parse(s: String): String
          rejects Fault
          check s != "b" rejects Fault.Bad
          check s != "w" rejects Fault.Worse
          verify "parses" {
            ("a") == "a"
            ("b") rejects Fault.Bad
            ("w") rejects Fault.Worse
          }
        {
          return s;
        }
        """;

    private const string R5TagLibrary =
        """
        module Gq.Lib

        /// A remote fault.
        error Fault {
          Other
        }

        /// A tag.
        pure Tag(s: String): String
          verify "tags" {
            ("a") == "a"
          }
        {
          return s;
        }
        """;

    private const string R5TwoHopLibrary =
        """
        module Gq.Lib

        /// A remote fault.
        error Fault {
          Other
        }

        /// The remote fault under another name.
        type Alias: Fault

        /// The alias under another name.
        type Alias2: Alias
        """;

    /// <summary>
    /// A handling arm through an alias of another module's error that shares
    /// its name with the call's own error is a case of the success value: the
    /// qualifier names a declaration by module and name, so <c>Alias.Other</c>
    /// and <c>L.Alias.Other</c>, over a library's <c>type Alias: Fault</c>, are no
    /// kind of the local <c>Fault</c> (no TRULIC2098), as at base. Analysis is
    /// clean; the host still fails such an arm, as it fails any success case
    /// a handling arm names (<c>probes/1374-a-handling-arm-names-a-success-case</c>).
    /// </summary>
    [Theory]
    [InlineData("Alias.Other")]
    [InlineData("L.Alias.Other")]
    public void ASuccessArm_ThroughAnAliasOfANamesakeError_IsAValueArm(string arm)
    {
        const string library = """
            module Gq.Lib

            /// A remote fault.
            error Fault {
              Other
            }

            /// The remote fault under another name.
            type Alias: Fault
            """;
        var app = $$"""
            module Gq.App

            import Gq.Lib as L { Alias }

            /// A local fault.
            error Fault {
              Bad
            }

            /// Parses a text.
            pure Parse(s: String): Alias
              rejects Fault
              check s != "b" rejects Fault.Bad
              verify "parse" {
                ("a") == Alias.Other
                ("b") rejects Fault.Bad
              }
            {
              return Alias.Other;
            }

            /// The host.
            pure Host(s: String): String
              verify "host" {
                ("a") == "ok"
                ("b") == "fallback"
              }
            {
              return match Parse(s) {
                {{arm}} => "ok"
                _ => "fallback"
              };
            }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(library), TrulicParser.Parse(app)]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}: {d.Message}"));
    }

    /// <summary>
    /// A module qualifier named like a local error reads its own <c>Variants</c>
    /// type: <c>L.Variants.Empty</c> over a library's <c>type Variants: Status</c>,
    /// beside a local <c>error L</c>, is a case of the success value in a
    /// handling form, as <c>Status.Empty</c> is: both owe an arm that binds
    /// that value (TRULIC2077), and neither is a kind of <c>L</c> (TRULIC2098).
    /// The same arm with a binding arm fails in the host as <c>Status.Empty</c>
    /// does (`probes/1374-a-handling-arm-names-a-success-case`).
    /// </summary>
    [Fact]
    public void AHandlingArm_ThroughAModuleQualifierNamedLikeALocalError_IsASuccessCase()
    {
        static string Handling(string empty, string full) => $$"""
            module Gq.App

            import Gq.Lib as L { Status, Make }

            /// A local fault.
            error L {
              Bad
            }

            /// Risky.
            pure Risky(s: String): Status
              rejects L
              check s != "x" rejects L.Bad
              verify "r" {
                ("a") == Make("a")
                ("x") rejects L.Bad
              }
            {
              return Make(s);
            }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
                ("") == "-"
                ("x") == "bad"
              }
            {
              return match Risky(s) {
                {{empty}} => "-"
                {{full}} => v
                L.Bad => "bad"
              };
            }
            """;
        const string owed = "refused TRULIC2077@30:10: Match on 'Risky(s)' does not cover its success value: add an arm "
                            + "that binds it (`v => …`) or an unguarded wildcard (_) ()";
        Assert.Equal(owed, Outcome(Holders, Handling("Status.Empty", "Status.Full(v)")));
        Assert.Equal(owed, Outcome(Holders, Handling("L.Variants.Empty", "L.Variants.Full(v)")));
    }

    /// <summary>A transition target <c>L.Variants.Active</c> beside a local
    /// <c>union L</c> enters the library's state.</summary>
    [Fact]
    public void ATransitionTarget_ThroughAModuleQualifierNamedLikeALocalUnion_EntersTheLibrarysState()
    {

        const string states = """
            module Gq.TrLib

            /// A state.
            union Status {
              Draft
              Active
            }

            /// The state under another name.
            type Variants: Status
            """;
        const string transition = """
            module Gq.App

            import Gq.TrLib as L { Status, Variants }

            /// A local union.
            union L {
              Active
            }

            /// A doc.
            shape Doc {
              St: Status

              transitions on St {
                Go {
                  Draft => L.Variants.Active
                }

                verify "g" {
                  Go(Doc { St: Status.Draft }) is { St: Status.Active }
                }
              }
            }
            """;
        Assert.Equal("run 1", Outcome(states, transition));
    }

    /// <summary>A row of facts <c>[L.Variants.Tick]</c> beside a local <c>union L</c>
    /// folds through the group of the union the library's <c>Variants</c> renames.</summary>
    [Fact]
    public void AFactRow_ThroughAModuleQualifierNamedLikeALocalUnion_FoldsThroughTheLibrarysGroup()
    {

        const string events = """
            module Gq.FactLib

            /// An event.
            union Ev {
              Tick
            }

            /// The event under another name.
            type Variants: Ev
            """;
        const string facts = """
            module Gq.App

            import Gq.FactLib as L { Ev, Variants }

            /// A local union.
            union L {
              Tick
            }

            /// A counter.
            shape Counter {
              Ticks: Integer
              Locals: Integer

              transitions {
                init { Ticks: 0, Locals: 0 }
                Ev {
                  Tick: _ => with { Ticks: Ticks + 1 }
                }
                L {
                  Tick: _ => with { Locals: Locals + 1 }
                }

                verify "ticks" {
                  [L.Variants.Tick] is { Ticks: 1, Locals: 0 }
                }
              }
            }
            """;
        Assert.Equal("run 1", Outcome(events, facts));
    }

    /// <summary>
    /// A module alias named like a local union qualifies
    /// <c>Status.Variants.Full</c> in a pattern as in a value: it is the
    /// library's <c>Variants</c>, a case of another union than the subject's
    /// (TRULIC2098). The local union's own spellings run.
    /// </summary>
    [Theory]
    [InlineData("Status.Variants.Full(v)", "Status.Variants.Empty",
        "refused TRULIC2098@20:5: Pattern 'Full' is a variant of 'Gq.Lib.Status', not of 'Gq.App.Status' — the declared "
        + "union of match subject 'st'. The arm can never match. 'Status.Variants' names 'Gq.Lib.Variants' through the "
        + "module alias 'Status'; write 'Status.Full' or 'Full'. () | TRULIC2098@21:5: Pattern 'Empty' is a variant of "
        + "'Gq.Lib.Status', not of 'Gq.App.Status' — the declared union of match subject 'st'. The arm can never match. "
        + "'Status.Variants' names 'Gq.Lib.Variants' through the module alias 'Status'; write 'Status.Empty' or 'Empty'. ()")]
    [InlineData("Status.Full(v)", "Status.Empty", "run 9")]
    [InlineData("Full(v)", "Empty", "run 9")]
    public void AModuleAliasNamedLikeALocalUnion_QualifiesItsVariantsType(string full, string empty, string expected)
    {
        var app = $$"""
            module Gq.App

            import Gq.Lib as Status { Variants }

            /// A local status.
            union Status {
              Full(N: String)
              Empty
            }

            /// The host.
            pure Host(s: String): String
              verify "answers" {
                ("a") == "a"
                ("") == "-"
              }
            {
              let st = if (s == "") { Status.Empty } else { Status.Full(s) };
              return match st {
                {{full}} => v
                {{empty}} => "-"
              };
            }
            """;
        Assert.Equal(expected, Outcome(Holders, app));
    }

    private const string R2Holder = "the enum 'Gq.Hue.Color' holds no 'Variants' (Write 'Color.Empty'.)";
    private const string R2Nope = "Pattern 'Nope' is not a variant of 'Fault' — the declared union of match subject 'Parse(s)'. "
                                  + "The arm can never match; check the spelling or name a variant of 'Fault'. ()";

    private static string R2Alias(int line, int column, string code, string variant, string noun, string position) =>
        code == "TRULIC2098"
            ? $"TRULIC2098@{line}:{column}: Pattern '{variant}' is a variant of 'Status', not of 'L' — the declared union of "
              + $"{position}. The {noun} can never match. 'L.Variants' names 'Gq.Lib.Variants' through the module alias 'L'; "
              + $"write 'L.{variant}' or '{variant}'. ()"
            : $"TRULIC2099@{line}:{column}: Value '{variant}' is a variant of 'Status', not of 'L' — the declared union of "
              + $"{position}. The value can never be a 'L'. 'L.Variants' names 'Gq.Lib.Variants' through the module "
              + $"alias 'L'; write 'L.{variant}' or '{variant}'. ()";

    /// <summary>
    /// A holder the rewrite wrote is the holder, so a pattern the author never
    /// wrote with one keeps its reading beside a module qualifier <c>L</c> whose
    /// library declares <c>type Variants</c>, and a local union or error <c>L</c>:
    /// a positional arm under a list-free import (<c>a*</c>), a case of an event
    /// union in an arm and a row of facts (<c>b*</c>), and a kind of the handling
    /// form (<c>c*</c>). An enum member through a holder is refused in a
    /// sub-pattern at its own slot (<c>d*</c>), and once. A comparison's operand
    /// is a value (<c>e*</c>). A row of facts through a library's alias named
    /// like a local union folds through the alias's union (<c>f1</c>). An unknown
    /// kind through any alias of the error, local or imported, qualified or
    /// not, is a kind the error lacks (<c>g*</c>, <c>h*</c>).
    /// A module qualifier spelled like the subject's union names its module's
    /// <c>Variants</c>, and the message says so (<c>p*</c>), with or without an
    /// import list.
    /// </summary>
    [Theory]
    [InlineData("a1-L-full-nolist", "run 4")]
    [InlineData("a2-bare-full-nolist", "run 4")]
    [InlineData("b1-tick-bare", "run 1")]
    [InlineData("b2-tick-qualified", "run 1")]
    [InlineData("b3-tick-fact", "run 1")]
    [InlineData("c1-handling-bare", "run 4")]
    [InlineData("c2-handling-record", "run 4")]
    [InlineData("c3-handling-qualified", "run 4")]
    [InlineData("d1-some-match", "refused TRULIC2002@12:10: Qualified name 'Color.Variants.Empty' is not defined: " + R2Holder)]
    [InlineData("d2-some-table", "refused TRULIC2002@13:11: Qualified name 'Color.Variants.Empty' is not defined: " + R2Holder)]
    [InlineData("d3-record", "refused TRULIC2002@12:10: Qualified name 'Color.Variants.Empty' is not defined: " + R2Holder)]
    [InlineData("d4-held", "refused TRULIC2002@12:10: Qualified name 'Color.Variants.Empty' is not defined: " + R2Holder)]
    [InlineData("d5-some-mode", "refused TRULIC2123@12:24: Member 'Other' is not declared for this value ()")]
    [InlineData("d6-field-dup", "refused TRULIC2002@9:5: Qualified name 'Color.Variants.Empty' is not defined: " + R2Holder)]
    [InlineData("e1-comparison", "refused TRULIC2158@24:7: a pattern compares with a constant, and `Color.Variants.Red` is not one ()")]
    [InlineData("e2-comparison-control", "refused TRULIC2158@24:7: a pattern compares with a constant, and `Cfg.Variants.Red` is not one ()")]
    [InlineData("f1-fact-M-L", "run 1")]
    [InlineData("g1-nope-variants", "refused TRULIC2100@14:5: " + R2Nope)]
    [InlineData("g2-nope-alias", "refused TRULIC2100@14:5: " + R2Nope)]
    [InlineData("g3-nope-control", "refused TRULIC2100@14:5: " + R2Nope)]
    [InlineData("g4-nope-after-v", "refused TRULIC2100@15:5: " + R2Nope)]
    [InlineData("h1-local-alias-after-v", "refused TRULIC2100@18:5: " + R2Nope)]
    [InlineData("h2-local-variants", "refused TRULIC2100@17:5: " + R2Nope)]
    [InlineData("h3-imported-variants", "refused TRULIC2100@14:5: " + R2Nope)]
    [InlineData("p1-alias-holder-nolist", "refused p1")]
    [InlineData("p2-alias-holder-value", "refused p2")]
    [InlineData("p3-alias-holder-list", "refused p1")]
    public void AProgramBesideAModuleQualifier_HasItsOutcome(string name, string expected)
    {
        var (library, app) = RoundTwoPrograms[name];
        var arms = "refused " + R2Alias(20, 5, "TRULIC2098", "Full", "arm", "match subject 'st'")
                   + " | " + R2Alias(21, 5, "TRULIC2098", "Empty", "arm", "match subject 'st'");
        expected = expected switch
        {
            "refused p1" => arms,
            "refused p2" => "refused " + R2Alias(18, 15, "TRULIC2099", "Empty", "value", "the annotated binding 'st'"),
            _ => expected,
        };
        Assert.Equal(expected, library is null ? Outcome(app) : Outcome(library, app));
    }

    private const string R2StatusLibrary =
        """
        module Gq.Lib

        /// A status.
        union Status {
          Full(N: String)
          Empty
        }

        /// The status under a third name.
        type Variants: Status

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
        """;

    private const string R2EventLibrary =
        """
        module Gq.FactLib

        /// An event.
        union Ev {
          Tick(N: Integer)
        }

        /// The event under another name.
        type Variants: Ev
        """;

    private const string R2BadLibrary =
        """
        module Gq.Lib

        /// A status.
        union Status {
          Bad
          Good
        }

        /// The status under another name.
        type Variants: Status
        """;

    private const string R2HueLibrary =
        """
        module Gq.Hue

        /// A level.
        enum Color {
          Full
          Empty
        }

        /// A mode.
        enum Mode {
          Variants
          Other
        }

        /// A wrap.
        shape Wrap {
          C: Color
        }

        /// A box.
        union Box {
          Held(C: Color)
          Nothing
        }

        /// Makes a level.
        pure Make(s: String): Color
          verify "makes" {
            ("a") == Color.Full
            ("") == Color.Empty
          }
        {
          if (s == "") {
            return Color.Empty;
          }
          return Color.Full;
        }

        /// Maybe a level.
        pure MakeOpt(s: String): Option<Color>
          verify "maybe" {
            ("a") == Some(Color.Full)
          }
        {
          return Some(Make(s));
        }

        /// Maybe a mode.
        pure MakeMode(s: String): Option<Mode>
          verify "mode" {
            ("a") == Some(Mode.Other)
          }
        {
          return Some(Mode.Other);
        }

        /// Wraps a level.
        pure MakeWrap(s: String): Wrap
          verify "wraps" {
            ("a") == Wrap { C: Color.Full }
          }
        {
          return Wrap { C: Make(s) };
        }

        /// Boxes a level.
        pure MakeBox(s: String): Box
          verify "boxes" {
            ("a") == Box.Held(Color.Full)
          }
        {
          return Box.Held(Make(s));
        }
        """;

    private const string R2AliasEventLibrary =
        """
        module Gq.FactLib

        /// An event.
        union Ev {
          Tick
        }

        /// The event under another name.
        type L: Ev
        """;

    private const string R2FaultLibrary =
        """
        module Gq.Lib

        /// A fault.
        error Fault {
          Bad
          Worse
        }

        /// The fault under another name.
        type Variants: Fault

        /// The fault under a third name.
        type Alias: Fault

        /// Parses a text.
        pure Parse(s: String): String
          rejects Fault
          check s != "b" rejects Fault.Bad
          check s != "w" rejects Fault.Worse
          verify "parses" {
            ("a") == "a"
            ("b") rejects Fault.Bad
            ("w") rejects Fault.Worse
          }
        {
          return s;
        }
        """;

    private static readonly Dictionary<string, (string? Library, string App)> RoundTwoPrograms = new()
    {
        ["a1-L-full-nolist"] = (R2StatusLibrary,
            """
            module Gq.App

            import Gq.Lib as L

            /// A local status.
            union L {
              Full(N: String)
              Empty
            }

            /// The host.
            pure Host(s: String): String
              verify "answers" {
                ("a") == "a"
                ("") == "-"
              }
            {
              let st = if (s == "") { L.Empty } else { L.Full(s) };
              return match st {
                L.Full(v) => v
                L.Empty => "-"
              };
            }
            """),
        ["a2-bare-full-nolist"] = (R2StatusLibrary,
            """
            module Gq.App

            import Gq.Lib as L

            /// A local status.
            union L {
              Full(N: String)
              Empty
            }

            /// The host.
            pure Host(s: String): String
              verify "answers" {
                ("a") == "a"
                ("") == "-"
              }
            {
              let st = if (s == "") { L.Empty } else { L.Full(s) };
              return match st {
                Full(v) => v
                Empty => "-"
              };
            }
            """),
        ["b1-tick-bare"] = (R2EventLibrary,
            """
            module Gq.App

            import Gq.FactLib as L { Ev, Variants }

            /// A local union.
            union L {
              Tick(N: Integer)
            }

            /// The host.
            pure Host(n: Integer): Integer
              verify "v" {
                (2) == 2
              }
            {
              let t = L.Tick(n);
              return match t {
                Tick(m) => m
              };
            }
            """),
        ["b2-tick-qualified"] = (R2EventLibrary,
            """
            module Gq.App

            import Gq.FactLib as L { Ev, Variants }

            /// A local union.
            union L {
              Tick(N: Integer)
            }

            /// The host.
            pure Host(n: Integer): Integer
              verify "v" {
                (2) == 2
              }
            {
              let t = L.Tick(n);
              return match t {
                L.Tick(m) => m
              };
            }
            """),
        ["b3-tick-fact"] = (R2EventLibrary,
            """
            module Gq.App

            import Gq.FactLib as L { Ev, Variants }

            /// A local union.
            union L {
              Tick(N: Integer)
            }

            /// A counter.
            shape Counter {
              Ticks: Integer
              Locals: Integer

              transitions {
                init { Ticks: 0, Locals: 0 }
                Ev {
                  Tick(n): _ => with { Ticks: Ticks + n }
                }
                L {
                  Tick(n): _ => with { Locals: Locals + n }
                }

                verify "ticks" {
                  [L.Tick(2)] is { Ticks: 0, Locals: 2 }
                }
              }
            }
            """),
        ["c1-handling-bare"] = (R2BadLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Variants }

            /// A local fault.
            error L {
              Bad(Msg: String)
            }

            /// Risky.
            pure Risky(s: String): String
              rejects L
              check s != "x" rejects L.Bad("no")
              verify "r" {
                ("a") == "a"
                ("x") rejects L.Bad
              }
            {
              return s;
            }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
                ("x") == "bad"
              }
            {
              return match Risky(s) {
                v => v
                Bad => "bad"
              };
            }
            """),
        ["c2-handling-record"] = (R2BadLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Variants }

            /// A local fault.
            error L {
              Bad(Msg: String)
            }

            /// Risky.
            pure Risky(s: String): String
              rejects L
              check s != "x" rejects L.Bad("no")
              verify "r" {
                ("a") == "a"
                ("x") rejects L.Bad
              }
            {
              return s;
            }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
                ("x") == "no"
              }
            {
              return match Risky(s) {
                v => v
                Bad { Msg: m } => m
              };
            }
            """),
        ["c3-handling-qualified"] = (R2BadLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Variants }

            /// A local fault.
            error L {
              Bad(Msg: String)
            }

            /// Risky.
            pure Risky(s: String): String
              rejects L
              check s != "x" rejects L.Bad("no")
              verify "r" {
                ("a") == "a"
                ("x") rejects L.Bad
              }
            {
              return s;
            }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
                ("x") == "bad"
              }
            {
              return match Risky(s) {
                v => v
                L.Bad => "bad"
              };
            }
            """),
        ["d1-some-match"] = (R2HueLibrary,
            """
            module Gq.App

            import Gq.Hue { MakeOpt }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
              }
            {
              return match MakeOpt(s) {
                Some(Color.Variants.Empty) => "-"
                _ => s
              };
            }
            """),
        ["d2-some-table"] = (R2HueLibrary,
            """
            module Gq.App

            import Gq.Hue { MakeOpt }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
              }
            {
              let o = MakeOpt(s);
              return table (o) {
                (Some(Color.Variants.Empty)) => "-"
                (_) => s
              };
            }
            """),
        ["d3-record"] = (R2HueLibrary,
            """
            module Gq.App

            import Gq.Hue { MakeWrap }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
              }
            {
              return match MakeWrap(s) {
                { C: Color.Variants.Empty } => "-"
                _ => s
              };
            }
            """),
        ["d4-held"] = (R2HueLibrary,
            """
            module Gq.App

            import Gq.Hue { MakeBox }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
              }
            {
              return match MakeBox(s) {
                Held(Color.Variants.Empty) => "-"
                _ => s
              };
            }
            """),
        ["d5-some-mode"] = (R2HueLibrary,
            """
            module Gq.App

            import Gq.Hue { MakeMode }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
              }
            {
              return match MakeMode(s) {
                Some(Mode.Variants.Other) => "o"
                _ => s
              };
            }
            """),
        ["d6-field-dup"] = (R2HueLibrary,
            """
            module Gq.App

            import Gq.Hue { Make }

            /// An item.
            shape Item {
              Color: String
              check match Make(Color) {
                Color.Variants.Empty => false
                _ => true
              } rejects EmptyVal
            }
            """),
        ["e1-comparison"] = (null,
            """
            module Gq.App

            /// A color.
            enum Color {
              Red
              Blue
            }

            /// Inner.
            shape Inner {
              Red: Integer
            }

            /// Outer.
            shape Outer {
              Variants: Inner
            }

            /// A thing.
            shape S {
              Color: Outer
              N: Integer
              check match N {
                > Color.Variants.Red => true
                _ => false
              } rejects Bad
            }
            """),
        ["e2-comparison-control"] = (null,
            """
            module Gq.App

            /// A color.
            enum Color {
              Red
              Blue
            }

            /// Inner.
            shape Inner {
              Red: Integer
            }

            /// Outer.
            shape Outer {
              Variants: Inner
            }

            /// A thing.
            shape S {
              Cfg: Outer
              N: Integer
              check match N {
                > Cfg.Variants.Red => true
                _ => false
              } rejects Bad
            }
            """),
        ["f1-fact-M-L"] = (R2AliasEventLibrary,
            """
            module Gq.App

            import Gq.FactLib as M { Ev }

            /// A local union.
            union L {
              Tick
            }

            /// A counter.
            shape Counter {
              Ticks: Integer
              Locals: Integer

              transitions {
                init { Ticks: 0, Locals: 0 }
                Ev {
                  Tick: _ => with { Ticks: Ticks + 1 }
                }
                L {
                  Tick: _ => with { Locals: Locals + 1 }
                }

                verify "ticks" {
                  [M.L.Tick] is { Ticks: 1, Locals: 0 }
                }
              }
            }
            """),
        ["g1-nope-variants"] = (R2FaultLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Fault, Parse }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
                ("b") == "b"
                ("w") == "w"
              }
            {
              return match Parse(s) {
                L.Variants.Nope => "n"
                v => v
                Fault.Bad => "b"
                Fault.Worse => "w"
              };
            }
            """),
        ["g2-nope-alias"] = (R2FaultLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Fault, Parse }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
                ("b") == "b"
                ("w") == "w"
              }
            {
              return match Parse(s) {
                L.Alias.Nope => "n"
                v => v
                Fault.Bad => "b"
                Fault.Worse => "w"
              };
            }
            """),
        ["g3-nope-control"] = (R2FaultLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Fault, Parse }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
                ("b") == "b"
                ("w") == "w"
              }
            {
              return match Parse(s) {
                L.Fault.Nope => "n"
                v => v
                Fault.Bad => "b"
                Fault.Worse => "w"
              };
            }
            """),
        ["g4-nope-after-v"] = (R2FaultLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Fault, Parse }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
                ("b") == "b"
                ("w") == "w"
              }
            {
              return match Parse(s) {
                v => v
                L.Variants.Nope => "n"
                Fault.Bad => "b"
                Fault.Worse => "w"
              };
            }
            """),
        ["h1-local-alias-after-v"] = (R2FaultLibrary,
            """
            module Gq.App

            import Gq.Lib { Fault, Parse }

            /// The fault under a local name.
            type Alias: Fault

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
                ("b") == "b"
                ("w") == "w"
              }
            {
              return match Parse(s) {
                v => v
                Alias.Nope => "n"
                Fault.Bad => "b"
                Fault.Worse => "w"
              };
            }
            """),
        ["h2-local-variants"] = (R2FaultLibrary,
            """
            module Gq.App

            import Gq.Lib { Fault, Parse }

            /// The fault under a local name.
            type Variants: Fault

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
                ("b") == "b"
                ("w") == "w"
              }
            {
              return match Parse(s) {
                Variants.Nope => "n"
                v => v
                Fault.Bad => "b"
                Fault.Worse => "w"
              };
            }
            """),
        ["h3-imported-variants"] = (R2FaultLibrary,
            """
            module Gq.App

            import Gq.Lib { Fault, Variants, Parse }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
                ("b") == "b"
                ("w") == "w"
              }
            {
              return match Parse(s) {
                Variants.Nope => "n"
                v => v
                Fault.Bad => "b"
                Fault.Worse => "w"
              };
            }
            """),
        ["j1-namesake-kind"] = (R5RemoteFaultLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Parse }

            /// A local fault.
            error Fault {
              Mine
            }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
              }
            {
              return match Parse(s) {
                Fault.Mine => "m"
                v => v
                _ => "e"
              };
            }
            """),
        ["j2-namesake-nope"] = (R5RemoteFaultLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Parse }

            /// A local fault.
            error Fault {
              Mine
            }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
              }
            {
              return match Parse(s) {
                Fault.Nope => "m"
                v => v
                _ => "e"
              };
            }
            """),
        ["j3-reverse"] = (R5TagLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Tag }

            /// A local fault.
            error Fault {
              Bad
            }

            /// Parses a text.
            pure Parse(s: String): String
              rejects Fault
              check s != "b" rejects Fault.Bad
              verify "parse" {
                ("a") == "a"
                ("b") rejects Fault.Bad
              }
            {
              return s;
            }

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
              }
            {
              return match Parse(s) {
                v => v
                L.Fault.Other => "o"
                Fault.Bad => "b"
              };
            }
            """),
        ["j4-local-alias-nope"] = (R5RemoteFaultLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Parse }

            /// A local fault.
            error Fault {
              Mine
            }

            /// The local fault under another name.
            type Mine2: Fault

            /// The host.
            pure Host(s: String): String
              verify "v" {
                ("a") == "a"
              }
            {
              return match Parse(s) {
                Mine2.Nope => "m"
                v => v
                _ => "e"
              };
            }
            """),
        ["i4-two-hop"] = (R5TwoHopLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Alias2 }

            /// A local fault.
            error Fault {
              Bad
            }

            /// Parses a text.
            pure Parse(s: String): Alias2
              rejects Fault
              check s != "b" rejects Fault.Bad
              verify "parse" {
                ("a") == Alias2.Other
                ("b") rejects Fault.Bad
              }
            {
              return Alias2.Other;
            }

            /// The host.
            pure Host(s: String): String
              verify "host" {
                ("a") == "ok"
                ("b") == "fallback"
              }
            {
              return match Parse(s) {
                L.Alias2.Other => "ok"
                _ => "fallback"
              };
            }
            """),
        ["k1-scalar-base"] = (R6ScalarCodeLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Make }

            /// A local code.
            type Code: Integer
              check value < 5 rejects Big
              verify "code" {
                (1) == 1
                (5) rejects Big
              }

            /// The host.
            pure Host(i: Integer): Integer
              verify "v" {
                (1) == 1
              }
            {
              return match Make(i) {
                Code.Big => -2
                _ => 1
              };
            }
            """),
        ["p1-alias-holder-nolist"] = (R2StatusLibrary,
            """
            module Gq.App

            import Gq.Lib as L

            /// A local status.
            union L {
              Full(N: String)
              Empty
            }

            /// The host.
            pure Host(s: String): String
              verify "answers" {
                ("a") == "a"
                ("") == "-"
              }
            {
              let st = if (s == "") { L.Empty } else { L.Full(s) };
              return match st {
                L.Variants.Full(v) => v
                L.Variants.Empty => "-"
              };
            }
            """),
        ["p2-alias-holder-value"] = (R2StatusLibrary,
            """
            module Gq.App

            import Gq.Lib as L

            /// A local status.
            union L {
              Full(N: String)
              Empty
            }

            /// The host.
            pure Host(s: String): String
              verify "answers" {
                ("a") == "a"
                ("") == "-"
              }
            {
              let st: L = L.Variants.Empty;
              return match st {
                L.Full(v) => v
                L.Empty => "-"
              };
            }
            """),
        ["p3-alias-holder-list"] = (R2StatusLibrary,
            """
            module Gq.App

            import Gq.Lib as L { Make }

            /// A local status.
            union L {
              Full(N: String)
              Empty
            }

            /// The host.
            pure Host(s: String): String
              verify "answers" {
                ("a") == "a"
                ("") == "-"
              }
            {
              let st = if (s == "") { L.Empty } else { L.Full(s) };
              return match st {
                L.Variants.Full(v) => v
                L.Variants.Empty => "-"
              };
            }
            """),
    };

    /// <summary>
    /// <c>run</c> and the number of rows where analysis is clean, the project
    /// compiles and every row passes; else each error with its position,
    /// message and help, the host's error ids, or the rows that did not pass.
    /// </summary>
    private static string Outcome(params string[] sources)
    {
        var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}: {d.Message} ({d.Help})")
            .OrderBy(error => error, StringComparer.Ordinal)
            .ToList();
        if (errors.Count > 0)
            return "refused " + string.Join(" | ", errors);
        var emitted = CodeGenPipeline.EmitProject(
            analysis.Modules, [.. sources.Select((_, i) => $"M{i}.trulic")], config: null).ToList();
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
