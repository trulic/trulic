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
        Assert.Equal(Expected(app, owner, spelling, path), Outcome(app, owner == "enum" ? EnumLibrary : Library));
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
            Outcome(app, null));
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
        Assert.Equal(expected, Outcome(app, null));
    }

    /// <summary>
    /// <c>run</c> and the number of rows where analysis is clean, the project
    /// compiles and every row passes; else each error with its position,
    /// message and help, the host's error ids, or the rows that did not pass.
    /// </summary>
    private static string Outcome(string app, string? library)
    {
        var sources = library is null ? [app] : new[] { library, app };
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
