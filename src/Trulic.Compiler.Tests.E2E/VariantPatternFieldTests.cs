using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Diagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A pattern over a variant names each payload field (§3.5.1), so a by-name
/// pattern that leaves one out is <c>TRULIC2070</c>. A pattern builds nothing,
/// so its message names the pattern and the <c>Field: _</c> spelling, not a
/// construction (#1367). Each cell is refused at every position a by-name
/// pattern stands; the spelling the message names compiles and its rows pass;
/// a construction keeps its own wording.
/// </summary>
public sealed class VariantPatternFieldTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-pattern-field-" + Guid.NewGuid().ToString("N"));

    public VariantPatternFieldTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    [AxisWithNoOwner(
        "the positions a by-name variant pattern stands in, from §4.7.6 and §4.2: the top of an "
        + "arm of match in the expression and the statement form, a table cell, the payload of "
        + "Some, and the payload of another variant")]
    public enum PatternPosition { MatchExpression, MatchStatement, TableCell, OptionPayload, VariantPayload }

    [AxisWithNoOwner(
        "the head spellings of a by-name pattern, from §4.7.6's grammar: bare, qualified by its "
        + "union, and a case followed by a name")]
    public enum PatternHead { Bare, Qualified, Named }

    private const string Message = "Pattern 'Shape.Rect' does not name field 'H'. Write `H: _` to ignore it.";

    public static TheoryData<PatternPosition, PatternHead> Cells()
    {
        var data = new TheoryData<PatternPosition, PatternHead>();
        foreach (var position in Enum.GetValues<PatternPosition>())
            foreach (var head in Enum.GetValues<PatternHead>())
                data.Add(position, head);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void APatternThatLeavesAFieldOut_NamesTheFieldAndTheUnderscoreSpelling(PatternPosition position, PatternHead head)
    {
        var pattern = Pattern(head, "W: w");
        var source = Module(position, pattern);

        var diagnostics = Analyze(source);

        var (line, column) = Find(source, pattern);
        Assert.Equal(
            [$"TRULIC2070 {line}:{column} {Message}"],
            diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(Render));
        Assert.DoesNotContain(diagnostics, d => d.Message.Contains("construction", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void TheSpellingTheMessageNames_CompilesAndItsRowsPass(PatternPosition position, PatternHead head)
    {
        File.WriteAllText(Path.Combine(_root, "P.trulic"), Module(position, Pattern(head, "W: w, H: _")));

        var run = VerifyRunner.Run(_root);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.NotEmpty(run.Results);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    [AxisWithNoOwner(
        "the other places a by-name variant pattern stands, from §4.7.6, §4.2 and §4.11: an arm "
        + "of the handling form that names a kind, the source of a transition arrow, the head of "
        + "a fact handler, and a pattern that names no field at all")]
    public enum FieldPatternSite { KindArm, ArrowSource, FactHead, NoField }

    public static TheoryData<FieldPatternSite> Sites() => new(Enum.GetValues<FieldPatternSite>());

    [Theory]
    [MemberData(nameof(Sites))]
    public void APatternThatLeavesAFieldOut_NamesTheField_AtEachSite(FieldPatternSite site)
    {
        var (source, pattern, expected) = Broken(site);

        var (line, column) = Find(source, pattern);
        Assert.Equal(
            expected.Select(message => $"TRULIC2070 {line}:{column} {message}"),
            Analyze(source).Where(d => d.Severity == DiagnosticSeverity.Error).Select(Render));
    }

    [Theory]
    [MemberData(nameof(Sites))]
    public void TheSpellingTheMessageNames_CompilesAndItsRowsPass_AtEachSite(FieldPatternSite site)
    {
        File.WriteAllText(Path.Combine(_root, "S.trulic"), Repaired(site));

        var run = VerifyRunner.Run(_root);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.NotEmpty(run.Results);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    private static (string Source, string Pattern, string[] Expected) Broken(FieldPatternSite site) => site switch
    {
        FieldPatternSite.KindArm => (KindModule("Count: c"), "TooBig { Count: c }",
            ["Pattern 'Big.TooBig' does not name field 'Max'. Write `Max: _` to ignore it."]),
        FieldPatternSite.ArrowSource => (ArrowModule("Level: l"), "Dim { Level: l }",
            ["Pattern 'Light.Dim' does not name field 'Warm'. Write `Warm: _` to ignore it."]),
        FieldPatternSite.FactHead => (FactModule("Id: i"), "Locked { Id: i }",
            ["Pattern 'Ev.Locked' does not name field 'By'. Write `By: _` to ignore it."]),
        FieldPatternSite.NoField => (Module(PatternPosition.MatchExpression, "Rect { }").Replace("=> w", "=> 1", StringComparison.Ordinal),
            "Rect { }",
            [
                "Pattern 'Shape.Rect' does not name field 'W'. Write `W: _` to ignore it.",
                Message,
            ]),
        _ => throw new ArgumentOutOfRangeException(nameof(site)),
    };

    private static string Repaired(FieldPatternSite site) => site switch
    {
        FieldPatternSite.KindArm => KindModule("Count: c, Max: _"),
        FieldPatternSite.ArrowSource => ArrowModule("Level: l, Warm: _"),
        FieldPatternSite.FactHead => FactModule("Id: i, By: _"),
        FieldPatternSite.NoField => Module(PatternPosition.MatchExpression, "Rect { W: _, H: _ }").Replace("=> w", "=> 1", StringComparison.Ordinal),
        _ => throw new ArgumentOutOfRangeException(nameof(site)),
    };

    private static string KindModule(string fields) => $$"""
        module P.K

        error Big {
          TooBig(Count: Integer, Max: Integer)
        }

        pure Check(n: Integer): Integer
          rejects Big
          verify "check" {
            (1) == 1
            (9) == 9
            (10) rejects Big.TooBig { Count: 10, Max: 9 }
          }
        {
          if (n > 9) {
            reject Big.TooBig { Count: n, Max: 9 };
          }
          return n;
        }

        pure F(n: Integer): Integer
          verify "f" {
            (1) == 1
            (10) == 10
          }
        {
          return match Check(n) {
            TooBig { {{fields}} } => c
            v => v
          };
        }
        """;

    private static string ArrowModule(string fields) => $$"""
        module P.A

        union Light {
          Off
          Dim(Level: Integer, Warm: Integer)

          transitions {
            init Off

            Raise: Off => Dim { Level: 1, Warm: 0 }
            Soften: Dim { {{fields}} } => Off
            verify "soften" {
              Soften(Dim { Level: 2, Warm: 1 }) == Off
              Raise(Off) == Dim { Level: 1, Warm: 0 }
            }
          }
        }
        """;

    private static string FactModule(string fields) => $$"""
        module P.F

        union Ev {
          Locked(Id: Integer, By: Integer)
          Failed
        }

        union Booking {
          Waiting
          Holding(LockId: Integer)

          transitions {
            init Waiting

            Ev {
              Locked { {{fields}} }: _ => Holding(i)
              Failed: _ => unchanged
            }
            verify "locks" {
              [Ev.Locked { Id: 7, By: 1 }] == Holding(7)
              [Ev.Failed] == Waiting
            }
          }
        }
        """;

    /// <summary>An arm after a wildcard is a pattern too, though it never
    /// runs.</summary>
    [Fact]
    public void AnUnreachableArm_NamesTheField()
    {
        var source = $$"""
            module P.T

            {{Shape}}

            pure F(s: Shape): Integer
              verify "f" {
                (Circle(1)) == 0
              }
            {
              return match s {
                _ => 0
                Rect { W: w } => w
              };
            }
            """;

        var (line, column) = Find(source, "Rect { W: w }");
        Assert.Equal(
            [$"TRULIC2070 {line}:{column} {Message}"],
            Analyze(source).Where(d => d.Severity == DiagnosticSeverity.Error).Select(Render));
    }

    [AxisWithNoOwner(
        "the places a by-name variant construction stands: a return, an annotated let, a call "
        + "argument, and the target of a transition arrow")]
    public enum ConstructionPlace { Return, AnnotatedLet, Argument, ArrowTarget }

    public static TheoryData<ConstructionPlace> Builds() => new(Enum.GetValues<ConstructionPlace>());

    /// <summary>A construction builds the value, so its wording stays at
    /// every place it stands.</summary>
    [Theory]
    [MemberData(nameof(Builds))]
    public void AConstructionThatLeavesAFieldOut_KeepsItsWording(ConstructionPlace build)
    {
        var (body, construction, owner, field) = build switch
        {
            ConstructionPlace.Return => ("pure Make(n: Integer): Shape {\n  return Rect { W: n };\n}", "Rect { W: n }", "Shape.Rect", "H"),
            ConstructionPlace.AnnotatedLet => ("pure Make(n: Integer): Shape {\n  let s: Shape = Rect { W: n };\n  return s;\n}", "Rect { W: n }", "Shape.Rect", "H"),
            ConstructionPlace.Argument => ("pure Take(s: Shape): Integer {\n  return 1;\n}\n\npure Make(n: Integer): Integer {\n  return Take(Rect { W: n });\n}", "Rect { W: n }", "Shape.Rect", "H"),
            ConstructionPlace.ArrowTarget => ("union Light {\n  Off\n  Dim(Level: Integer, Warm: Integer)\n\n  transitions {\n    init Off\n\n    Raise: Off => Dim { Level: 1 }\n  }\n}", "Dim { Level: 1 }", "Light.Dim", "Warm"),
            _ => throw new ArgumentOutOfRangeException(nameof(build)),
        };
        var source = $"module P.C\n\n{Shape}\n\n{body}\n";

        var (line, column) = Find(source, construction);
        Assert.Equal(
            [$"TRULIC2070 {line}:{column} Variant '{owner}' construction is missing field '{field}'."],
            Analyze(source).Where(d => d.Code == DiagnosticCodes.InvalidVariantConstructionField).Select(Render));
    }

    /// <summary>A field the variant does not declare reads the same in a
    /// pattern and in a construction.</summary>
    [Theory]
    [InlineData("return match s {\n    Rect { W: w, H: _, D: _ } => w\n    _ => 0\n  };", "Rect { W: w, H: _, D: _ }")]
    [InlineData("let r: Shape = Rect { W: 1, H: 1, D: 1 };\n  return 1;", "Rect { W: 1, H: 1, D: 1 }")]
    public void AFieldTheVariantDoesNotDeclare_ReadsTheSameInAPatternAndAConstruction(string statement, string site)
    {
        var source = $"module P.U\n\n{Shape}\n\npure F(s: Shape): Integer {{\n  {statement}\n}}\n";

        var (line, column) = Find(source, site);
        Assert.Equal(
            [$"TRULIC2070 {line}:{column + site.IndexOf("D:", StringComparison.Ordinal)} Variant 'Shape.Rect' has no field 'D'. Declared fields: W, H."],
            Analyze(source).Where(d => d.Code == DiagnosticCodes.InvalidVariantConstructionField).Select(Render));
    }

    private static string Pattern(PatternHead head, string fields) => head switch
    {
        PatternHead.Bare => $"Rect {{ {fields} }}",
        PatternHead.Qualified => $"Shape.Rect {{ {fields} }}",
        PatternHead.Named => $"Rect r {{ {fields} }}",
        _ => throw new ArgumentOutOfRangeException(nameof(head)),
    };

    private const string Shape = """
        union Shape {
          Circle(R: Integer)
          Rect(W: Integer, H: Integer)
        }
        """;

    private static string Module(PatternPosition position, string pattern) => position switch
    {
        PatternPosition.MatchExpression => $$"""
            module P.M

            {{Shape}}

            pure F(s: Shape): Integer
              verify "f" {
                (Rect { W: 1, H: 2 }) == 1
                (Circle(1)) == 0
              }
            {
              return match s {
                {{pattern}} => w
                _ => 0
              };
            }
            """,
        PatternPosition.MatchStatement => $$"""
            module P.M

            {{Shape}}

            pure F(s: Shape): Integer
              verify "f" {
                (Rect { W: 1, H: 2 }) == 1
                (Circle(1)) == 0
              }
            {
              match s {
                {{pattern}} => {
                  return w;
                }
                _ => {
                  return 0;
                }
              };
            }
            """,
        PatternPosition.TableCell => $$"""
            module P.M

            {{Shape}}

            pure F(s: Shape): Integer
              verify "f" {
                (Rect { W: 1, H: 2 }) == 1
                (Circle(1)) == 0
              }
            {
              return table (s) {
                ({{pattern}}) => w
                (_) => 0
              };
            }
            """,
        PatternPosition.OptionPayload => $$"""
            module P.M

            {{Shape}}

            pure F(o: Option<Shape>): Integer
              verify "f" {
                (Some(Rect { W: 1, H: 2 })) == 1
                (None) == 0
              }
            {
              return match o {
                Some({{pattern}}) => w
                _ => 0
              };
            }
            """,
        PatternPosition.VariantPayload => $$"""
            module P.M

            {{Shape}}

            union Wrap {
              Holds(S: Shape)
              Empty
            }

            pure F(x: Wrap): Integer
              verify "f" {
                (Wrap.Holds(Rect { W: 1, H: 2 })) == 1
                (Wrap.Empty) == 0
              }
            {
              return match x {
                Holds({{pattern}}) => w
                _ => 0
              };
            }
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(position)),
    };

    private static (int Line, int Column) Find(string source, string text)
    {
        var lines = source.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var at = lines[i].IndexOf(text, StringComparison.Ordinal);
            if (at >= 0)
                return (i + 1, at + 1);
        }
        throw new InvalidOperationException($"'{text}' is not in the module");
    }

    private static string Render(Diagnostic d) => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}";

    private static List<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.ToList();
}
