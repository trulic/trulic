using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A case written through its owner names a declaration in every position, or
/// is refused in analysis with the code and message the value takes (language
/// reference, "Qualified names" and §3.15.2). A segment after an owner that is
/// no case of it names nothing: <c>Color.Nope.Red</c> is TRULIC2157 as a value
/// and as a pattern alike. A segment after a case reads a member of the case's
/// value: <c>Color.Red.Nope</c> is TRULIC2123 at <c>Nope</c>, also as a pattern.
/// <para>
/// The grid crosses the OWNER (a union, an enum, an error and a generic union,
/// and an alias of each), the SUPPLY of the owner (declared here, under a module
/// alias whose import list names the type, under a module alias whose import
/// list leaves it out, and bare through a selective import), the SHAPE of the
/// path (the legal case, a middle segment that names nothing, a segment after
/// the case, two middle segments, and a positional payload under a middle
/// segment), and the POSITION (a <c>return</c>, an argument, an annotated
/// <c>let</c>, a <c>verify</c> row's input, a <c>match</c> arm, an arm nested
/// in <c>Some(…)</c>, a <c>table</c> row, a <c>verify</c> row's <c>is</c>
/// side, and an arm of the handling form).
/// </para>
/// <para>
/// Three sub-cubes are omitted. An enum member carries no payload, so the
/// enum owners omit the payload shape. Only an error owner is a rejection,
/// so only it takes the handling arm. A position that writes the owner's type
/// (<c>return</c>, <c>let</c>, a row's input and an <c>is</c> side) needs the
/// type visible bare, so the supply that leaves it out omits them.
/// </para>
/// <para>
/// The axes are hand-kept. Nothing enumerates the positions that spell a case
/// or the owners a case may be written through.
/// </para>
/// </summary>
public class CaseOwnerPathGridTests
{
    private const string Declarations = """
        /// A status.
        union Status {
          Full(N: String)
          Empty
        }

        /// A color.
        enum Color {
          Full
          Empty
        }

        /// A fault.
        error Fault {
          Full(N: String)
          Empty
        }

        /// A box.
        union Box<T> {
          Full(N: T)
          Empty
        }

        /// A status under another name.
        type LStatus: Status

        /// A color under another name.
        type LColor: Color

        /// A fault under another name.
        type LFault: Fault

        /// A box under another name.
        type LBox: Box<String>

        /// Makes a status.
        pure MakeStatus(s: String): Status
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

        /// Makes a color.
        pure MakeColor(s: String): Color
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

        /// Makes a box.
        pure MakeBox(s: String): Box<String>
          verify "makes" {
            ("a") == Box.Full("a")
            ("") == Box.Empty
          }
        {
          if (s == "") {
            return Box.Empty;
          }
          return Box.Full(s);
        }

        /// Makes a fault.
        pure MakeFault(s: String): Fault
          verify "makes" {
            ("a") == Fault.Full("a")
            ("") == Fault.Empty
          }
        {
          if (s == "") {
            return Fault.Empty;
          }
          return Fault.Full(s);
        }

        /// Rejects the empty text.
        pure Risky(s: String): String
          rejects Fault
          verify "risks" {
            ("a") == "a"
            ("") rejects Fault.Empty
          }
        {
          if (s == "") {
            reject Fault.Empty;
          }
          return s;
        }

        /// Reads a status.
        pure GetStatus(x: Status): String
          verify "gets" {
            (Status.Empty) == "-"
          }
        {
          return match x {
            Full(n) => n
            Empty => "-"
          };
        }

        /// Reads a color.
        pure GetColor(x: Color): String
          verify "gets" {
            (Color.Empty) == "-"
          }
        {
          return match x {
            Full => "a"
            Empty => "-"
          };
        }

        /// Reads a box.
        pure GetBox(x: Box<String>): String
          verify "gets" {
            (Box.Empty) == "-"
          }
        {
          return match x {
            Full(n) => n
            Empty => "-"
          };
        }

        /// Reads a fault.
        pure GetFault(x: Fault): String
          verify "gets" {
            (Fault.Empty) == "-"
          }
        {
          return match x {
            Full(n) => n
            Empty => "-"
          };
        }
        """;

    /// <summary>The verify rows of <see cref="Declarations"/> and the host,
    /// which every legal cell runs.</summary>
    private const int Rows = 15;

    internal static readonly string[] Owners =
        ["union", "enum", "error", "generic", "unionAlias", "enumAlias", "errorAlias", "genericAlias"];

    internal static readonly string[] Supplies = ["local", "module", "moduleHidden", "selective"];
    internal static readonly string[] Shapes = ["legal", "middle", "after", "extra", "middlePayload"];
    internal static readonly string[] ValuePositions = ["return", "argument", "let", "row"];
    internal static readonly string[] PatternPositions = ["arm", "nestedArm", "tableRow", "verifyRow", "handlingArm"];

    /// <summary>The positions that write the owner's type.</summary>
    private static readonly string[] TypedPositions = ["return", "let", "row", "verifyRow"];

    public static IEnumerable<object[]> Cells() =>
        from owner in Owners
        from supply in Supplies
        from shape in Shapes
        from position in ValuePositions.Concat(PatternPositions)
        where !(shape == "middlePayload" && IsEnum(owner))
              && (position != "handlingArm" || IsError(owner))
              && !(supply == "moduleHidden" && TypedPositions.Contains(position))
        select new object[] { owner, supply, shape, position };

    /// <summary>
    /// 8 owners, 4 supplies, 5 shapes and 9 positions make 1,440 cells. The
    /// omitted sub-cubes remove 120 handling arms off the six owners that are
    /// no error, then 64 payload cells off the two enums, then 152 typed
    /// positions under the hidden supply, which leaves 1,104.
    /// </summary>
    [Fact]
    public void TheGrid_HasEveryCellLessTheOmittedSubCubes() =>
        Assert.Equal(1104, Cells().Count());

    /// <summary>
    /// The legal case runs every row; a middle segment that names nothing is
    /// TRULIC2157 at the path, a segment after the case is TRULIC2123 at that
    /// segment, and a payload under a middle segment is TRULIC2157 at its head.
    /// Rules, not a list: a cell the rules do not refuse runs.
    /// </summary>
    [Theory, MemberData(nameof(Cells))]
    public void EveryCell_HasItsOutcome(string owner, string supply, string shape, string position)
    {
        var (sources, path) = Program(owner, supply, shape, position);
        Assert.Equal(Expected(sources[^1], shape, position, path), Outcome(sources));
    }

    private static string Expected(string app, string shape, string position, string path)
    {
        if (shape == "legal")
            return $"run {Rows}";
        var lines = app.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(path, StringComparison.Ordinal));
        var column = lines[line].IndexOf(path, StringComparison.Ordinal) + 1;
        switch (shape)
        {
            case "after":
                var member = path.LastIndexOf(".Nope", StringComparison.Ordinal) + 1;
                return $"refused TRULIC2123@{line + 1}:{column + member}: Member 'Nope' is not declared for this value ()";
            case "middlePayload":
                // A called head is the call rule's; a pattern head is no call.
                var head = path[..path.IndexOf('(', StringComparison.Ordinal)];
                var called = ValuePositions.Contains(position) || position == "verifyRow";
                return $"refused TRULIC2157@{line + 1}:{column}: `{head}` names nothing{(called ? " callable" : "")} here ()";
            default:
                return $"refused TRULIC2157@{line + 1}:{column}: `{path}` names nothing here ()";
        }
    }

    /// <summary>The program of a cell, the host module last, and the path it writes.</summary>
    private static (string[] Sources, string Path) Program(string owner, string supply, string shape, string position)
    {
        var baseOwner = owner.Replace("Alias", "", StringComparison.Ordinal);
        var name = baseOwner switch { "union" => "Status", "enum" => "Color", "error" => "Fault", _ => "Box" };
        var typeName = owner.EndsWith("Alias", StringComparison.Ordinal) ? "L" + name : name;
        var o = (supply is "module" or "moduleHidden" ? "L." : "") + typeName;
        var type = typeName == "Box" ? "Box<String>" : typeName;
        var pattern = position is "arm" or "nestedArm" or "tableRow" or "handlingArm";
        var path = shape switch
        {
            "legal" => $"{o}.Empty",
            "middle" => $"{o}.Nope.Empty",
            "after" => $"{o}.Empty.Nope",
            "extra" => $"{o}.Nope.Nope.Empty",
            _ => pattern ? $"{o}.Nope.Full(v)" : $"{o}.Nope.Full(\"x\")",
        };
        var make = position == "handlingArm" ? "Risky" : "Make" + name;
        var get = "Get" + name;
        var host = position switch
        {
            "return" => $$"""
                /// The host.
                pure Host(s: String): {{type}}
                  verify "answers" {
                    ("a") == {{make}}("a")
                  }
                {
                  if (s == "") {
                    return {{path}};
                  }
                  return {{make}}(s);
                }
                """,
            "argument" => Host($"if (s == \"\") {{\n    return {get}({path});\n  }}\n  return s;"),
            "let" => Host($"if (s == \"\") {{\n    let v: {type} = {path};\n    return {get}(v);\n  }}\n  return s;"),
            "row" => $$"""
                /// The host.
                pure Host(v: {{type}}): String
                  verify "answers" {
                    ({{path}}) == "-"
                  }
                {
                  return {{get}}(v);
                }
                """,
            "arm" or "handlingArm" => Host($"return match {make}(s) {{\n    {path} => \"-\"\n    _ => s\n  }};"),
            "nestedArm" => Host($"return match Some({make}(s)) {{\n    Some({path}) => \"-\"\n    _ => s\n  }};"),
            "tableRow" => Host($"let st = {make}(s);\n  return table (st) {{\n    ({path}) => \"-\"\n    (_) => s\n  }};"),
            _ => $$"""
                /// The host.
                pure Host(s: String): {{type}}
                  verify "answers" {
                    ("") is {{path}}
                  }
                {
                  return {{make}}(s);
                }
                """,
        };
        const string functions = "MakeStatus, MakeColor, MakeBox, MakeFault, Risky, GetStatus, GetColor, GetBox, GetFault";
        const string types = "Status, Color, Fault, Box, LStatus, LColor, LFault, LBox";
        if (supply == "local")
            return ([$"module Gq.App\n\n{Declarations}\n\n{host}\n"], path);
        var import = supply switch
        {
            "moduleHidden" => $"import Gq.Lib as L {{ {functions} }}",
            "module" => $"import Gq.Lib as L {{ {types}, {functions} }}",
            _ => $"import Gq.Lib {{ {types}, {functions} }}",
        };
        return ([$"module Gq.Lib\n\n{Declarations}\n", $"module Gq.App\n\n{import}\n\n{host}\n"], path);
    }

    private static bool IsEnum(string owner) => owner.StartsWith("enum", StringComparison.Ordinal);

    private static bool IsError(string owner) => owner.StartsWith("error", StringComparison.Ordinal);

    private static string Host(string body) => $$"""
        /// The host.
        pure Host(s: String): String
          verify "answers" {
            ("a") == "a"
          }
        {
          {{body}}
        }
        """;

    private const string EnumAliasLibrary = """
        module Gq.Hue

        /// A color.
        enum Color {
          Full
          Empty
        }

        /// The color under another name.
        type LColor: Color

        /// The color under the name of a holder.
        type Variants: Color

        /// Reads a color.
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

    /// <summary>
    /// An enum's case through an alias under a module qualifier builds, as a
    /// union's does ("Qualified names"): each import spelling of the alias,
    /// and an alias named <c>Variants</c>, which a path reads as written
    /// first. Each ran into the host as CS0117 or CS0103 before (plan item CF).
    /// </summary>
    [Theory]
    [InlineData("L.LColor.Empty")]
    [InlineData("Hue.LColor.Empty")]
    [InlineData("Gq.Hue.LColor.Empty")]
    [InlineData("L.Variants.Empty")]
    [InlineData("Hue.Variants.Empty")]
    public void AnEnumAliasCase_UnderAModuleQualifier_Runs(string path)
    {
        var app = $$"""
            module Gq.App

            import Gq.Hue as L { Get }

            /// The host.
            pure Host(s: String): String
              verify "answers" {
                ("a") == "a"
                ("") == "-"
              }
            {
              if (s == "") {
                return Get({{path}});
              }
              return s;
            }
            """;
        Assert.Equal("run 4", Outcome(EnumAliasLibrary, app));
    }

    internal static string Outcome(params string[] sources)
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
