using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A case written through its owner names a declaration in every position, or
/// is refused in analysis with the code and message the value takes (language
/// reference, "Qualified names", §3.15.2 and §4.7.6). A segment after an owner
/// that is no case of it names nothing: <c>Color.Nope.Red</c> is TRULIC2157 as a
/// value and as a pattern alike. A segment after a case reads a member of the
/// case's value: <c>Color.Red.Nope</c> and <c>Color.Red.Text.Nope</c> are
/// TRULIC2123 at <c>Nope</c>, also as a pattern, and a pattern
/// <c>Color.Red.Text</c> is a value, TRULIC2131.
/// <para>
/// The grid crosses the OWNER (a union, an enum, an error and a generic union,
/// and an alias of each), the SUPPLY of the owner (declared here, under a module
/// alias whose import list names the type, under a module alias whose import
/// list leaves it out, the same beside a local union spelled like the
/// qualifier whose cases are spelled like the module's types, and bare through
/// a selective import), the SHAPE of the path (the legal case, a middle segment
/// that names nothing, a segment after the case, two middle segments, a
/// positional payload under a middle segment, an intrinsic that does not type
/// after the case, a member after an intrinsic, an intrinsic that types, a
/// positional payload after a member nothing declares, and a chain of two
/// members whose first is <c>Value</c>, a member nothing declares or an
/// intrinsic that does not type), and the POSITION (a <c>return</c>, an argument, an annotated
/// <c>let</c>, a <c>verify</c> row's input, a <c>match</c> arm, an arm nested
/// in <c>Some(…)</c>, a <c>table</c> row, a <c>verify</c> row's <c>is</c>
/// side, and an arm of the handling form).
/// </para>
/// <para>
/// Five sub-cubes are omitted. An enum member carries no payload, so the
/// enum owners omit the payload shape. Only an error owner is a rejection,
/// so only it takes the handling arm. A position that writes the owner's type
/// (<c>return</c>, <c>let</c>, a row's input and an <c>is</c> side) needs the
/// type visible bare, so the supplies that leave it out omit them. An
/// intrinsic read off a case is a value of another type than the owner's
/// slot, so the intrinsic shapes and the payload after a member take only the
/// four arm positions; <see cref="ACaseText_RunsAsAValue"/> runs <c>.Text</c>
/// as a value. A chain is a value the arm rules judge as the intrinsic shapes
/// show, so the chained shapes take only the value positions.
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

    internal static readonly string[] Supplies = ["local", "module", "moduleHidden", "moduleNamesake", "selective"];
    internal static readonly string[] Shapes =
    [
        "legal", "middle", "after", "extra", "middlePayload", "intrinsicAfter", "intrinsicThenNope", "intrinsicValue",
        "afterPayload", "chainedValue", "chainedNope", "chainedIntrinsic",
    ];
    internal static readonly string[] ValuePositions = ["return", "argument", "let", "row"];
    internal static readonly string[] PatternPositions = ["arm", "nestedArm", "tableRow", "verifyRow", "handlingArm"];

    /// <summary>The positions that write the owner's type.</summary>
    private static readonly string[] TypedPositions = ["return", "let", "row", "verifyRow"];

    /// <summary>The shapes that read an intrinsic member off the case, a
    /// value in any position, which only a pattern position judges as a
    /// case.</summary>
    private static readonly string[] IntrinsicShapes = ["intrinsicAfter", "intrinsicThenNope", "intrinsicValue"];

    /// <summary>The shapes that read a member off the case and then another,
    /// as a value: <c>Value</c> or a member nothing declares before
    /// <c>.Text</c>, and an intrinsic that does not type before it.</summary>
    private static readonly string[] ChainedShapes = ["chainedValue", "chainedNope", "chainedIntrinsic"];

    /// <summary>The supplies whose import list leaves the owner's type out.</summary>
    private static readonly string[] HiddenSupplies = ["moduleHidden", "moduleNamesake"];

    /// <summary>The positions that match a pattern against a subject.</summary>
    private static readonly string[] ArmPositions = ["arm", "nestedArm", "tableRow", "handlingArm"];

    public static IEnumerable<object[]> Cells() =>
        from owner in Owners
        from supply in Supplies
        from shape in Shapes
        from position in ValuePositions.Concat(PatternPositions)
        where !(shape == "middlePayload" && IsEnum(owner))
              && (position != "handlingArm" || IsError(owner))
              && !(HiddenSupplies.Contains(supply) && TypedPositions.Contains(position))
              && (!IntrinsicShapes.Contains(shape) && shape != "afterPayload" || ArmPositions.Contains(position))
              && (!ChainedShapes.Contains(shape) || !ArmPositions.Contains(position))
        select new object[] { owner, supply, shape, position };

    /// <summary>
    /// 8 owners, 5 supplies, 12 shapes and 9 positions make 4,320 cells. The
    /// omitted sub-cubes remove 360 handling arms off the six owners that are
    /// no error, then 80 payload cells off the two enums, then 752 typed
    /// positions under the two hidden supplies, then 544 arm shapes outside an
    /// arm, then 390 chained shapes in an arm, which leaves 2,194.
    /// </summary>
    [Fact]
    public void TheGrid_HasEveryCellLessTheOmittedSubCubes() =>
        Assert.Equal(2194, Cells().Count());

    /// <summary>
    /// The legal case runs every row. A middle segment that names nothing is
    /// TRULIC2157 at the path, and a payload under one is TRULIC2157 at its
    /// head. A member the case's value lacks is TRULIC2123 at that member,
    /// after an intrinsic too, and a pattern that reads an intrinsic off a case
    /// is a value, TRULIC2131. Under a local union spelled like the module
    /// qualifier, a value reads the qualifier as that union, so its next
    /// segment is a member its case lacks: a false TRULIC2123 on the legal
    /// value, which 47a1c1830 has too (plan item, not this change). A pattern
    /// whose middle segment names nothing reads it the same way. Rules, not a
    /// list: a cell the rules do not refuse runs.
    /// </summary>
    [Theory, MemberData(nameof(Cells))]
    public void EveryCell_HasItsOutcome(string owner, string supply, string shape, string position)
    {
        var (sources, path) = Program(owner, supply, shape, position);
        Assert.Equal(Expected(sources[^1], owner, supply, shape, position, path), Outcome(sources));
    }

    private static string Expected(string app, string owner, string supply, string shape, string position, string path)
    {
        var value = !ArmPositions.Contains(position);
        var namesakeReading = supply == "moduleNamesake"
            && (value || shape is "middle" or "extra" or "middlePayload");
        if (shape == "legal" && !(namesakeReading && value))
            return $"run {Rows}";
        var lines = app.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(path, StringComparison.Ordinal));
        var column = lines[line].IndexOf(path, StringComparison.Ordinal) + 1;
        string Lacks(int segment)
        {
            var parts = path.Split('(')[0].Split('.');
            var at = string.Join(".", parts.Take(segment)).Length + 1;
            return $"refused TRULIC2123@{line + 1}:{column + at}: Member '{parts[segment]}' is not declared for this value ()";
        }
        if (namesakeReading)
            return Lacks(2);
        var union = owner.Replace("Alias", "", StringComparison.Ordinal) switch
        {
            "union" => "Status", "enum" => "Color", "error" => "Fault", _ => "Box",
        };
        switch (shape)
        {
            case "after" or "intrinsicThenNope" or "afterPayload":
                return Lacks(path.Split('(')[0].Split('.').Length - 1);
            case "chainedValue" or "chainedNope":
                return Lacks(path.Split('.').Length - 2);
            case "chainedIntrinsic":
                return $"refused TRULIC2157@{line + 1}:{column}: the type of `{path[..path.LastIndexOf('.')]}` cannot be inferred here ()";
            case "middlePayload":
                // A called head is the call rule's; a pattern head is no call.
                var head = path[..path.IndexOf('(', StringComparison.Ordinal)];
                return $"refused TRULIC2157@{line + 1}:{column}: `{head}` names nothing{(value ? " callable" : "")} here ()";
            case "intrinsicAfter" or "intrinsicValue":
                var refused = $"refused TRULIC2131@{line + 1}:{column}: Pattern '{path}' is a value, ";
                return position switch
                {
                    "handlingArm" => refused + "not a kind or a case of the success value of the match subject 'Risky(s)'. "
                        + "An arm of the handling form is a kind, a case or literal of the success value, a name that binds it, "
                        + "or `_`; compare with a value in an `if` instead. ()",
                    "nestedArm" => refused + $"not a variant of the pattern position 'Some(…)', whose type '{union}' has variants. "
                        + $"A pattern over a value of type '{union}' is a name that binds it, a variant of '{union}' or `_`; "
                        + "compare with a value in an `if` instead. ()",
                    _ => refused + "not a variant of "
                        + (position == "tableRow" ? "the table input 'st'" : $"the match subject 'Make{union}(s)'")
                        + $", whose type '{union}' has variants. A pattern over a value of type '{union}' is a variant of "
                        + $"'{union}' or `_`; compare with a value in an `if` instead. ()",
                };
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
        var o = (supply is "module" or "moduleHidden" or "moduleNamesake" ? "L." : "") + typeName;
        var type = typeName == "Box" ? "Box<String>" : typeName;
        var pattern = position is "arm" or "nestedArm" or "tableRow" or "handlingArm";
        var path = shape switch
        {
            "legal" => $"{o}.Empty",
            "middle" => $"{o}.Nope.Empty",
            "after" => $"{o}.Empty.Nope",
            "extra" => $"{o}.Nope.Nope.Empty",
            "intrinsicAfter" => $"{o}.Empty.Length",
            "intrinsicThenNope" => $"{o}.Empty.Text.Nope",
            "intrinsicValue" => $"{o}.Empty.Text",
            "afterPayload" => $"{o}.Empty.Nope(v)",
            "chainedValue" => $"{o}.Empty.Value.Text",
            "chainedNope" => $"{o}.Empty.Nope.Text",
            "chainedIntrinsic" => $"{o}.Empty.Length.Text",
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
            // A local union spelled like the module qualifier, whose cases are
            // spelled like the module's types: the qualifier reads the module.
            "moduleNamesake" => $"import Gq.Lib as L {{ {functions} }}\n\n{Namesake}",
            "module" => $"import Gq.Lib as L {{ {types}, {functions} }}",
            _ => $"import Gq.Lib {{ {types}, {functions} }}",
        };
        return ([$"module Gq.Lib\n\n{Declarations}\n", $"module Gq.App\n\n{import}\n\n{host}\n"], path);
    }

    private const string Namesake = """
        /// A union spelled like the module qualifier.
        union L {
          Status
          Color
          Fault
          Box
          LStatus
          LColor
          LFault
          LBox
        }
        """;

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

    public static IEnumerable<object[]> TextCells() =>
        from owner in new[] { "enum", "enumAlias", "union", "unionAlias", "genericExplicit", "genericAlias", "genericOpen" }
        from supply in new[] { "local", "module", "moduleHidden", "selective" }
        from position in new[] { "return", "argument", "let" }
        // A module-qualified owner written with type arguments
        // (`L.Box<String>.Empty`) names nothing as a case value either.
        where !(owner == "genericExplicit" && supply is "module" or "moduleHidden")
        select new object[] { owner, supply, position };

    /// <summary>
    /// The text of a case reads the same through every spelling of its owner:
    /// <c>L.LColor.Empty.Text</c>, <c>LColor.Empty.Text</c> under a selective
    /// import, and a local alias's, as <c>Color.Empty.Text</c> does. Through an
    /// enum's alias, each failed in the host (CS0117) at 689b3285e. A generic
    /// union's case reads as its instance: <c>Box&lt;String&gt;.Empty.Text</c>
    /// and an alias of the instance run, and <c>Box.Empty.Text</c>, which
    /// names no instance and which nothing pins, is refused as the case alone
    /// is (§3.15); it failed in the host (CS0305) before.
    /// </summary>
    [Theory, MemberData(nameof(TextCells))]
    public void ACaseText_RunsAsAValue(string owner, string supply, string position)
    {
        var (sources, _) = Program(owner.StartsWith("generic", StringComparison.Ordinal) ? "generic" : owner, supply, "legal", "arm");
        var type = owner switch
        {
            "enum" => "Color",
            "enumAlias" => "LColor",
            "union" => "Status",
            "unionAlias" => "LStatus",
            "genericExplicit" => "Box<String>",
            "genericAlias" => "LBox",
            _ => "Box",
        };
        var qualifier = supply is "local" or "selective" ? "" : "L.";
        var path = qualifier + type + ".Empty.Text";
        var body = position switch
        {
            "return" => $"return {path};",
            "argument" => $"return Echo({path});",
            _ => $"let t: String = {path};\n  return t;",
        };
        var host = $$"""
            /// The host.
            pure Host(s: String): String
              verify "answers" {
                ("a") == "Empty"
              }
            {
              {{body}}
            }

            /// Answers its text.
            pure Echo(t: String): String
              verify "echoes" {
                ("a") == "a"
              }
            {
              return t;
            }
            """;
        var app = sources[^1];
        app = app[..app.IndexOf("/// The host.", StringComparison.Ordinal)] + host + "\n";
        var expected = $"run {Rows + 1}";
        if (owner == "genericOpen")
        {
            var lines = app.Split('\n');
            var line = Array.FindIndex(lines, l => l.Contains(path, StringComparison.Ordinal));
            var column = lines[line].IndexOf(path, StringComparison.Ordinal) + 1;
            expected = $"refused TRULIC2157@{line + 1}:{column}: cannot infer `T` of `Box` for `{qualifier}Box.Empty`: nothing here "
                + "pins it. Write `Box<…>.Empty`, or use the value where a slot states its type ()";
        }
        Assert.Equal(expected, Outcome([.. sources[..^1], app]));
    }

    /// <summary>
    /// Over a scalar subject a case's member path is judged as over the
    /// owner: a member the value lacks is TRULIC2123 at that member, also after
    /// an intrinsic, and a path that reads an intrinsic is a value, TRULIC2131,
    /// whose message names the subject's type. One refusal each.
    /// </summary>
    [Theory]
    [InlineData("String", "Color.Red.Nope", "TRULIC2123@16:15: Member 'Nope' is not declared for this value ()")]
    [InlineData("String", "Color.Red.Text.Nope", "TRULIC2123@16:20: Member 'Nope' is not declared for this value ()")]
    [InlineData("Integer", "Color.Red.Text.Nope", "TRULIC2123@16:20: Member 'Nope' is not declared for this value ()")]
    [InlineData("String", "Color.Red.Text", "TRULIC2131@16:5: Pattern 'Color.Red.Text' is not a variant of the match subject 's', "
        + "whose type 'String' has no variants. A pattern over a value of type 'String' is a literal or `_`; compare with a value "
        + "in an `if` instead. ()")]
    [InlineData("Integer", "Color.Red.Length", "TRULIC2131@16:5: Pattern 'Color.Red.Length' is not a variant of the match subject "
        + "'s', whose type 'Integer' has no variants. A pattern over a value of type 'Integer' is a literal, a comparison or `_`; "
        + "compare with a value in an `if` instead. ()")]
    public void ACaseMemberPath_OverAScalarSubject_IsRefusedOnce(string subject, string path, string expected)
    {
        var sample = subject == "String" ? "\"x\"" : "1";
        var app = $$"""
            module Gq.App

            /// A color.
            enum Color {
              Red
              Blue
            }

            /// The host.
            pure Host(s: {{subject}}): String
              verify "answers" {
                ({{sample}}) == "a"
              }
            {
              return match s {
                {{path}} => "-"
                _ => "a"
              };
            }
            """;
        Assert.Equal("refused " + expected, Outcome(app));
    }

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
