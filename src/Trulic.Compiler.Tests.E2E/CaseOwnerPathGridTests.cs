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
          rejects Fault.Empty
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

    private const string NonCaseDeclarations = """
        /// A point.
        shape Point {
          X: Integer
        }

        /// A holder.
        entity Holder {
          Id: Integer
          Count: Integer
        }

        /// A point under another name.
        type LPoint: Point

        /// A code.
        type Code: Integer
          check value > 0 rejects Low
          verify "codes" {
            (1) == 1
            (0) rejects Low
          }

        /// A status.
        union Status {
          Full(N: String)
          Empty
        }

        /// A color.
        enum Color {
          Red
          Blue
        }

        /// Wraps a number.
        pure Wrap(n: Integer): Point
          verify "wraps" {
            (1) == Point { X: 1 }
          }
        {
          return Point { X: n };
        }

        /// Echoes a number.
        pure Echo(n: Integer): Integer
          verify "echoes" {
            (1) == 1
          }
        {
          return n;
        }
        """;

    /// <summary>The owners with no cases: a shape, an entity, an alias of a
    /// shape, an alias of a scalar whose check declares a rejection, and a
    /// shape under a module qualifier.</summary>
    internal static readonly string[] NonCaseOwners = ["shape", "entity", "shapeAlias", "scalarAlias", "moduleShape"];

    internal static readonly string[] NonCaseShapes = ["nopeText", "text", "nopeCount", "rejectionText", "rejectionNopeText"];
    internal static readonly string[] NonCasePositions = ["let", "return", "arm", "tableRow"];

    public static IEnumerable<object[]> NonCaseCells() =>
        from owner in NonCaseOwners
        from shape in NonCaseShapes
        from position in NonCasePositions
        where owner == "scalarAlias" || !shape.StartsWith("rejection", StringComparison.Ordinal)
        select new object[] { owner, shape, position };

    /// <summary>5 owners, 3 shapes and 4 positions, plus the 2 rejection
    /// shapes the scalar alias alone declares in the 4 positions.</summary>
    [Fact]
    public void TheNonCaseGrid_HasEveryCell() => Assert.Equal(5 * 3 * 4 + 2 * 4, NonCaseCells().Count());

    /// <summary>
    /// After a type with no cases, a segment names something only where it is
    /// a nested type, a function, an example, or a rejection the type's alias
    /// or record checks declare ("Qualified names"). Any other segment names
    /// nothing, TRULIC2157, whatever follows it: <c>Point.Nope.Text</c> and
    /// <c>Point.Text</c> as a value, and <c>Holder.Nope.Count =&gt;</c> over a
    /// union subject. Each failed in the host at 55c40e1ea (and at base).
    /// <c>Code.Low.Text</c> runs as a value and is a value, TRULIC2131, as a
    /// pattern; a member read after the rejection that its value lacks is
    /// TRULIC2123 there, as after a case.
    /// </summary>
    [Theory, MemberData(nameof(NonCaseCells))]
    public void ANonCaseOwnerPath_HasItsOutcome(string owner, string shape, string position)
    {
        var o = owner switch
        {
            "shape" => "Point",
            "entity" => "Holder",
            "shapeAlias" => "LPoint",
            "scalarAlias" => "Code",
            _ => "L.Point",
        };
        var path = shape switch
        {
            "nopeText" => $"{o}.Nope.Text",
            "text" => $"{o}.Text",
            "nopeCount" => $"{o}.Nope.Count",
            "rejectionText" => $"{o}.Low.Text",
            _ => $"{o}.Low.Nope.Text",
        };
        var host = position switch
        {
            "let" => $"pure Host(s: String): String\n  verify \"answers\" {{\n    (\"a\") == \"a\"\n  }}\n{{\n  let v = {path};\n  return s;\n}}",
            "return" => $"pure Host(s: String): String\n  verify \"answers\" {{\n    (\"a\") == \"Low\"\n  }}\n{{\n  return {path};\n}}",
            "arm" => $"pure Host(c: Status): String\n  verify \"answers\" {{\n    (Status.Empty) == \"a\"\n  }}\n{{\n  return match c {{\n    {path} => \"-\"\n    _ => \"a\"\n  }};\n}}",
            _ => $"pure Host(c: Status): String\n  verify \"answers\" {{\n    (Status.Empty) == \"a\"\n  }}\n{{\n  return table (c) {{\n    ({path}) => \"-\"\n    (_) => \"a\"\n  }};\n}}",
        };
        string[] sources = owner == "moduleShape"
            ? [$"module Gq.Lib\n\n{NonCaseDeclarations}\n", $"module Gq.App\n\nimport Gq.Lib as L {{ Status, Wrap, Echo }}\n\n/// The host.\n{host}\n"]
            : [$"module Gq.App\n\n{NonCaseDeclarations}\n\n/// The host.\n{host}\n"];
        var lines = sources[^1].Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(path, StringComparison.Ordinal)) + 1;
        var column = lines[line - 1].IndexOf(path, StringComparison.Ordinal) + 1;
        var pattern = position is "arm" or "tableRow";
        var can = position == "arm" ? "arm" : "row";
        var expected = shape switch
        {
            "rejectionText" when !pattern => "run 5",
            "rejectionText" => $"refused TRULIC2131@{line}:{column}: Pattern '{path}' is a value, not a variant of the "
                + (position == "arm" ? "match subject 'c'" : "table input 'c'")
                + ", whose type 'Status' has variants. A pattern over a value of type 'Status' is a variant of 'Status' or `_`; "
                + "compare with a value in an `if` instead. ()",
            "rejectionNopeText" => $"refused TRULIC2123@{line}:{column + o.Length + 5}: Member 'Nope' is not declared for this value ()",
            "text" when pattern && owner == "scalarAlias" => $"refused TRULIC2100@{line}:{column}: Pattern 'Text' is not a variant of "
                + $"'Code', the type the pattern names. The {can} can never match; check the spelling or name a variant of 'Code'. ()",
            "text" when pattern => $"refused TRULIC2100@{line}:{column}: Pattern '{path}' is not a variant of 'Status': qualifier "
                + $"'{o.Split('.')[^1]}' names a type with no variants. The {can} can never match; name a variant of 'Status'. ()",
            _ => $"refused TRULIC2157@{line}:{column}: `{path}` names nothing here ()",
        };
        Assert.Equal(expected, Outcome(sources));
    }

    /// <summary>
    /// A refused case member in a receiver or an argument is its own mistake:
    /// the member read off the result, or the call on the receiver, keeps its
    /// own refusal beside it. At 55c40e1ea the second was dropped.
    /// </summary>
    [Theory]
    [InlineData("pure Host(s: String): Integer\n  verify \"answers\" {\n    (\"a\") == 1\n  }\n{\n  return Wrap(Color.Red.Nope).Bad;\n}",
        "refused TRULIC2123@61:25: Member 'Nope' is not declared for this value () | "
        + "TRULIC2123@61:31: Member 'Bad' is not declared for this value ()")]
    [InlineData("pure Host(s: String): Integer\n  verify \"answers\" {\n    (\"a\") == 1\n  }\n{\n  return s.Echo(Color.Red.Nope);\n}",
        "refused TRULIC2123@61:12: Member 'Echo' is not declared for this value () | "
        + "TRULIC2123@61:27: Member 'Nope' is not declared for this value () | "
        + "TRULIC2128@61:10: 'Echo' takes 1 argument, and this call passes 2. A receiver written before the name is the first argument. ()")]
    public void ARefusedCaseMember_InAReceiverOrAnArgument_KeepsTheOtherRefusal(string host, string expected) =>
        Assert.Equal(expected, Outcome($"module Gq.App\n\n{NonCaseDeclarations}\n\n/// The host.\n{host}\n"));

    private const string RejectionLibrary = """
        module Gq.Lib

        /// An account.
        shape Account {
          Balance: Integer
          check Balance >= 0 rejects Negative
        }

        /// A box.
        shape Box<T> {
          V: T
          N: Integer
          check N >= 0 rejects Neg
        }

        /// A holder.
        entity Holder {
          Id: Integer
          Count: Integer
          check Count >= 0 rejects Under
        }

        /// A point, whose rejection states no message.
        shape Point {
          X: Integer
          check X > 0 rejects Low
        }

        /// A code, whose rejection states a message.
        type Code: Integer
          check value > 0 rejects Low("low")
          verify "codes" {
            (1) == 1
            (0) rejects Low
          }

        /// A code under another name.
        type Alias: Code

        /// A stricter code.
        type Strict: Code
          check value < 100 rejects High
          verify "stricter" {
            (1) == 1
            (100) rejects High
          }

        /// An account under another name.
        type Acct: Account

        /// A box of numbers.
        type IntBox: Box<Integer>

        /// A holder under another name.
        type LHolder: Holder

        /// Risks a code.
        pure Risky(n: Integer): Integer
          rejects Code.Low
          verify "risks" {
            (1) == 1
            (0) rejects Code.Low
          }
        {
          return Code(n);
        }
        """;

    /// <summary>The verify rows of <see cref="RejectionLibrary"/> and the host.</summary>
    private const int RejectionRows = 7;

    public static IEnumerable<object[]> RejectionThroughAnAliasCells() =>
        from owner in new[] { "shapeAlias", "genericShapeAlias", "entityAlias", "checkedAlias", "localAliasOfImported", "moduleAlias", "selectiveAlias" }
        from position in new[] { "let", "return" }
        select new object[] { owner, position };

    /// <summary>
    /// A rejection reached through an alias, or through an owner an import
    /// list hides, is a value of the owner that declares it: <c>Acct.Negative.Text</c>
    /// over <c>type Acct: Account</c>, <c>IntBox.Neg.Text</c>, <c>LHolder.Under.Text</c>,
    /// <c>Strict.Low.Text</c> over <c>type Strict: Code</c>, a local <c>MyCode.Low.Text</c>
    /// over an imported <c>Code</c>, and <c>L.Alias.Low.Text</c>. Each failed in the host
    /// ("'Acct' does not contain a definition for 'Negative'") at 86434613a and at base.
    /// </summary>
    [Theory, MemberData(nameof(RejectionThroughAnAliasCells))]
    public void ARejectionReadThroughAnAlias_RunsAsAValue(string owner, string position)
    {
        var (import, path, rejection) = owner switch
        {
            "shapeAlias" => ("import Gq.Lib { Acct }", "Acct.Negative.Text", "Negative"),
            "genericShapeAlias" => ("import Gq.Lib { IntBox }", "IntBox.Neg.Text", "Neg"),
            "entityAlias" => ("import Gq.Lib { LHolder }", "LHolder.Under.Text", "Under"),
            "checkedAlias" => ("import Gq.Lib { Strict }", "Strict.Low.Text", "Low"),
            "localAliasOfImported" => ("import Gq.Lib { Code }\n\n/// A code of this module.\ntype MyCode: Code", "MyCode.Low.Text", "Low"),
            "moduleAlias" => ("import Gq.Lib as L { Risky }", "L.Alias.Low.Text", "Low"),
            _ => ("import Gq.Lib as L { Risky }", "L.Acct.Negative.Text", "Negative"),
        };
        var body = position == "let" ? $"let t = {path};\n  return t;" : $"return {path};";
        var app = $"module Gq.App\n\n{import}\n\n/// The host.\npure Host(s: String): String\n  verify \"answers\" {{\n"
            + $"    (\"a\") == \"{rejection}\"\n  }}\n{{\n  {body}\n}}\n";
        Assert.Equal($"run {RejectionRows}", Outcome(RejectionLibrary, app));
    }

    /// <summary>
    /// A member read after an inline rejection is one its value carries: the
    /// <c>Message</c> its check states, a <c>String</c>, and the intrinsics.
    /// <c>Code.Low.Message.Text</c> runs, as at base, where 86434613a read the
    /// owner's value and refused it. A rejection whose check states no message
    /// carries none, and a field of the owner is not one of its members:
    /// <c>Point.Low.Message.Text</c> and <c>Point.Low.X.Text</c> are TRULIC2123
    /// at the member, where the second failed in the host.
    /// </summary>
    [Theory]
    [InlineData("Code.Low.Message.Text", "low", "run 7")]
    [InlineData("Point.Low.Message.Text", "x", "refused TRULIC2123@11:20: Member 'Message' is not declared for this value ()")]
    [InlineData("Point.Low.X.Text", "x", "refused TRULIC2123@11:20: Member 'X' is not declared for this value ()")]
    public void AMemberAfterAnInlineRejection_IsOneItsValueCarries(string path, string text, string expected)
    {
        var app = $"module Gq.App\n\nimport Gq.Lib {{ Code, Point }}\n\n/// The host.\npure Host(s: String): String\n"
            + $"  verify \"answers\" {{\n    (\"a\") == \"{text}\"\n  }}\n{{\n  return {path};\n}}\n";
        Assert.Equal(expected, Outcome(RejectionLibrary, app));
    }

    /// <summary>
    /// An alias's rejection written through a <c>Variants</c> holder is no
    /// value: TRULIC2002, as an enum's member is, where it failed in the host
    /// at 86434613a and at base. In an arm of the handling form the holder
    /// names the rejection, as the host holds it there: the author's
    /// <c>Code.Variants.Low =&gt;</c> runs, as at base, and so does
    /// <c>Code.Low =&gt;</c>, which the rewrite writes in that form.
    /// </summary>
    [Theory]
    [InlineData("return Code.Variants.Low.Text;", "refused TRULIC2002@11:10: Qualified name 'Code.Variants.Low.Text' is not defined: "
        + "the alias 'Gq.Lib.Code' holds no 'Variants' (Write 'Code.Low.Text'.)")]
    [InlineData("let c = Code.Variants.Low;\n  return s;", "refused TRULIC2002@11:11: Qualified name 'Code.Variants.Low' is not defined: "
        + "the alias 'Gq.Lib.Code' holds no 'Variants' (Write 'Code.Low'.)")]
    [InlineData("return match Risky(1) {\n    Code.Variants.Low => \"low\"\n    n => s\n  };", "run 7")]
    [InlineData("return match Risky(1) {\n    Code.Low => \"low\"\n    n => s\n  };", "run 7")]
    public void ARejectionThroughAHolder_IsNoValue_ButAHandlingArmRuns(string body, string expected)
    {
        var app = $"module Gq.App\n\nimport Gq.Lib {{ Code, Risky }}\n\n/// The host.\npure Host(s: String): String\n"
            + $"  verify \"answers\" {{\n    (\"a\") == \"a\"\n  }}\n{{\n  {body}\n}}\n";
        Assert.Equal(expected, Outcome(RejectionLibrary, app));
    }

    /// <summary>
    /// The members after a rejection's <c>Message</c> read off the value
    /// reached so far, as the binder reads them: <c>Code.Low.Message.Length.Text</c>,
    /// where <c>Low</c> states "low", is "3", for an owner declared here,
    /// imported, aliased here, and hidden behind a module qualifier. It built at
    /// base and was TRULIC2157 at 8fe7c66c8.
    /// </summary>
    [Theory]
    [InlineData("local")]
    [InlineData("imported")]
    [InlineData("localAlias")]
    [InlineData("moduleAlias")]
    public void AMemberAfterARejectionsMessage_ReadsOffTheMessage(string owner)
    {
        var (import, path, rows) = owner switch
        {
            "local" => ("/// A code of this module.\ntype Mine: Integer\n  check value > 0 rejects Low(\"low\")\n  verify \"mine\" {\n"
                + "    (1) == 1\n    (0) rejects Low\n  }", "Mine.Low.Message.Length.Text", RejectionRows + 2),
            "imported" => ("import Gq.Lib { Code }", "Code.Low.Message.Length.Text", RejectionRows),
            "localAlias" => ("import Gq.Lib { Code }\n\n/// A code of this module.\ntype MyCode: Code", "MyCode.Low.Message.Length.Text", RejectionRows),
            _ => ("import Gq.Lib as L { Risky }", "L.Alias.Low.Message.Length.Text", RejectionRows),
        };
        var app = $"module Gq.App\n\n{import}\n\n/// The host.\npure Host(s: String): String\n  verify \"answers\" {{\n"
            + $"    (\"a\") == \"3\"\n  }}\n{{\n  return {path};\n}}\n";
        Assert.Equal($"run {rows}", Outcome(RejectionLibrary, app));
    }

    /// <summary>
    /// A record's field named like an alias of a rejection's owner is the
    /// field in the record's own check: under <c>import Gq.Lib { Acct }</c>,
    /// <c>Acct.Negative.Text.Length</c> over a field <c>Acct: Inner</c> reads
    /// the field's <c>Negative</c>, in a shape and in an entity. At 8fe7c66c8
    /// the emitter wrote the rejection <c>Account.Negative</c> there, so a valid
    /// record failed its check (TRULIC2173); it built at base.
    /// </summary>
    [Theory]
    [InlineData("shape")]
    [InlineData("entity")]
    public void AFieldNamedLikeARejectionsAlias_IsTheField(string kind)
    {
        var entity = kind == "entity";
        var app = $$"""
            module Gq.App

            import Gq.Lib { Acct }

            /// An inner value.
            shape Inner {
              Negative: Integer
            }

            /// An order.
            {{kind}} Order {
            {{(entity ? "  Id: Integer\n" : "")}}  Acct: Inner
              check Acct.Negative.Text.Length < 3 rejects Long
            }

            /// Reads an order.
            pure Get(o: Order): Integer
              verify "gets" {
                (Order { {{(entity ? "Id: 1, " : "")}}Acct: Inner { Negative: 5 } }) == 5
              }
            {
              return o.Acct.Negative;
            }
            """;
        Assert.Equal($"run {RejectionRows}", Outcome(RejectionLibrary, app));
    }

    public static IEnumerable<object[]> ComparisonOperandCells() =>
        from path in new[] { "Color.Red.Nope", "Color.Red.Nope.Text", "Color.Red.Text.Nope" }
        from position in new[] { "arm", "tableRow", "nestedArm" }
        select new object[] { path, position };

    /// <summary>
    /// A comparison's operand is a value, so a member its case lacks is
    /// TRULIC2123 at that member there too: <c>&gt; Color.Red.Nope.Text</c> in an
    /// arm, a <c>table</c> row and an arm nested in <c>Some(…)</c>. At 9026c75ae
    /// each passed analysis and failed in the host; base refused them.
    /// </summary>
    [Theory, MemberData(nameof(ComparisonOperandCells))]
    public void AComparisonOperand_ReadsACasesMembersAsAValueDoes(string path, string position)
    {
        var body = position switch
        {
            "arm" => $"return match s {{\n    > {path} => \"b\"\n    _ => s\n  }};",
            "tableRow" => $"return table (s) {{\n    (> {path}) => \"b\"\n    (_) => s\n  }};",
            _ => $"return match Some(s) {{\n    Some(> {path}) => \"b\"\n    _ => s\n  }};",
        };
        var app = $"module Gq.App\n\n/// A color.\nenum Color {{\n  Red\n  Blue\n}}\n\n/// The host.\npure Host(s: String): String\n"
            + $"  verify \"answers\" {{\n    (\"a\") == \"a\"\n  }}\n{{\n  {body}\n}}\n";
        var lines = app.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(path, StringComparison.Ordinal)) + 1;
        var column = lines[line - 1].IndexOf(path, StringComparison.Ordinal) + 1 + path.IndexOf(".Nope", StringComparison.Ordinal) + 1;
        Assert.Equal($"refused TRULIC2123@{line}:{column}: Member 'Nope' is not declared for this value ()", Outcome(app));
    }

    /// <summary>
    /// A record's field named like a rejection's owner, or an alias of it,
    /// whose type lacks the member, reads the rejection in the record's own
    /// check, as the binder reads it: <c>Acct.Negative.Text</c> over a field
    /// <c>Acct: Acct</c>, <c>Acct: Account</c> or <c>Account: Account</c>, in a
    /// shape and in an entity. The host spells it by the declaring owner, type
    /// qualified, so the field cannot take it. At 9026c75ae each failed in the
    /// host ("cannot be accessed with an instance reference").
    /// </summary>
    [Theory]
    [InlineData("shape", "Acct", "Acct")]
    [InlineData("shape", "Acct", "Account")]
    [InlineData("shape", "Account", "Account")]
    [InlineData("entity", "Acct", "Acct")]
    [InlineData("entity", "Acct", "Account")]
    [InlineData("entity", "Account", "Account")]
    public void AFieldWhoseTypeLacksTheRejection_ReadsTheRejection(string kind, string field, string type)
    {
        var entity = kind == "entity";
        var app = $$"""
            module Gq.App

            import Gq.Lib { Acct, Account }

            /// An order.
            {{kind}} Order {
            {{(entity ? "  Id: Integer\n" : "")}}  {{field}}: {{type}}
              check {{field}}.Negative.Text.Length > 3 rejects Short
            }

            /// Reads an order.
            pure Get(o: Order): Integer
              verify "gets" {
                (Order { {{(entity ? "Id: 1, " : "")}}{{field}}: Account { Balance: 5 } }) == 5
              }
            {
              return o.{{field}}.Balance;
            }
            """;
        Assert.Equal($"run {RejectionRows}", Outcome(RejectionLibrary, app));
    }

    /// <summary>
    /// A rejection a verify row or a <c>reject</c> names through a holder is
    /// the rejection rules' one refusal (TRULIC2001), as at base; the alias
    /// holder's TRULIC2002 adds none beside it. A <c>reject</c> of a value that
    /// spells no rejection, a sum or an index read, keeps the holder's
    /// TRULIC2002 on the path inside it; a chained application is read as the
    /// contract validator reads it, so it is TRULIC2001 alone.
    /// </summary>
    [Theory]
    [InlineData("  verify \"risks\" {\n    (1) == 1\n    (0) rejects Code.Variants.Low\n  }\n{\n  return Code(n);\n}",
        "refused TRULIC2001@16:17: Verify row rejects 'Code.Variants.Low', but 'Code.Variants' is not a declared error type; function "
        + "'Risky' rejects 'Code.Low'. ('Code' does not bring 'Variants' into scope. A qualifier reaches only the names its import "
        + "brings in.) | TRULIC3002@12:1: Rejection 'Code.Low' is used in function 'Risky' but has no verification ()")]
    [InlineData("  verify \"risks\" {\n    (1) == 1\n    (0) rejects Code.Low\n  }\n{\n  if (n < 1) {\n    reject Code.Variants.Low;\n  }\n  return n;\n}",
        "refused TRULIC2001@20:5: Rejection 'Code.Variants.Low' in function 'Risky' names 'Code.Variants', which is not a declared "
        + "error type. ('Code' does not bring 'Variants' into scope. A qualifier reaches only the names its import brings in.)")]
    [InlineData("  verify \"risks\" {\n    (1) == 1\n    (0) rejects Code.Low\n  }\n{\n  if (n < 1) {\n    reject Code.Variants.Low.Text + \"x\";\n  }\n  return n;\n}",
        "refused TRULIC2002@20:12: Qualified name 'Code.Variants.Low.Text' is not defined: the alias 'Gq.App.Code' holds no 'Variants' "
        + "(Write 'Code.Low.Text'.)")]
    [InlineData("  verify \"risks\" {\n    (1) == 1\n    (0) rejects Code.Low\n  }\n{\n  if (n < 1) {\n    reject Code.Variants.Low.Text[0];\n  }\n  return n;\n}",
        "refused TRULIC2002@20:12: Qualified name 'Code.Variants.Low.Text' is not defined: the alias 'Gq.App.Code' holds no 'Variants' "
        + "(Write 'Code.Low.Text'.)")]
    [InlineData("  verify \"risks\" {\n    (1) == 1\n    (0) rejects Code.Low\n  }\n{\n  if (n < 1) {\n    reject Code.Variants.Low(\"x\")(\"y\");\n  }\n  return n;\n}",
        "refused TRULIC2001@20:5: Rejection 'Code.Variants.Low' in function 'Risky' names 'Code.Variants', which is not a declared "
        + "error type. ('Code' does not bring 'Variants' into scope. A qualifier reaches only the names its import brings in.)")]
    public void ARejectionHeadThroughAHolder_IsTheRejectionRulesRefusalAlone(string body, string expected)
    {
        var app = "module Gq.App\n\n/// A code.\ntype Code: Integer\n  check value > 0 rejects Low(\"low\")\n  verify \"codes\" {\n"
            + "    (1) == 1\n    (0) rejects Low\n  }\n\n/// Risks a code.\npure Risky(n: Integer): Integer\n  rejects Code.Low\n" + body + "\n";
        if (body.Contains("reject Code.Variants.", StringComparison.Ordinal))
            expected += " | TRULIC3003@12:1: Rejection 'Code.Low' is declared in `rejects Code.Low` but never used in function 'Risky' ()";
        Assert.Equal(expected, Outcome(app));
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
