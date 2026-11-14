using System.Collections;
using System.Reflection;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The field-name grid for #1353: each position that writes a list of field
/// names, crossed with the mistake written there. With no mistake the module
/// analyses clean and its emitted C# compiles. A name written twice is
/// <c>TRULIC2036</c> at the second name, and a name the record does not
/// declare is the code the position's rule gives it, at the name. Before the
/// fix, nine of these cells reached the host compiler as a duplicate
/// initializer or a missing member, five were accepted with the first value
/// lost, and a tag written anywhere but on a field or a parameter had its
/// arguments read by no rule.
/// </summary>
public class FieldNameGridTests
{
    // LF on every checkout: a position's text and separator are written with `\n`.
    private static readonly string Clean = """
        module Test.Fields

        tag Level {
          N: Integer
        }

        @Level(N: 2)
        shape Inner {
          A: Integer
          B: Integer

          example One {
            A: 1
            B: 2
          }
        }

        shape Item {
          @Level(N: 1)
          Qty: Integer
          In: Inner
          Lines: List<Inner>
        }

        @Level(N: 3)
        entity Box {
          Id: Integer
        }

        union Fig {
          Dot
          Rect(@Level(N: 7) W: Integer, H: Integer)
        }

        union Held(Inner, Item)

        error E {
          Bad(Code: Integer, Why: String)
        }

        union Ev {
          Added(By: Integer)
        }

        shape Counter {
          Count: Integer

          transitions {
            init { Count: 0 }

            Ev {
              Added evt: _ => with { Count: evt.By }
            }

            verify "adds" {
              [
                Ev.Added(4),
              ] is { Count: 4 }
            }
          }
        }

        pure Build(n: @Level(N: 4) Integer): Item
          verify "v" {
            (1) is { Qty: 1 }
            (2) is { In.A: 1 }
            (3) is { Qty: > 0 }
          }
        {
          return Item { Qty: n, In: Inner { A: 1, B: 2 }, Lines: [] };
        }

        pure Shape(n: Integer): @Level(N: 5) Fig
          verify "v" { (1) == Rect { W: 1, H: 2 } }
        {
          return Rect { W: n, H: 2 };
        }

        pure Copy(n: Integer): Integer
          verify "v" { (1) is 1 tagged [@Level(N: 6)] }
        {
          let i = Build(0) with { Qty: n };
          return i.Qty;
        }

        pure CopyDeep(n: Integer): Integer
          verify "v" { (1) == 1 }
        {
          let i = Build(0) with { In.A: n };
          return i.In.A;
        }

        pure CopyWhole(n: Integer): Integer
          verify "v" { (1) == 1 }
        {
          let i = Build(0) with { In: Inner { A: n, B: 2 } };
          return i.In.A;
        }

        pure CopyLine(n: Integer): Integer
          verify "v" { (1) == 1 }
        {
          let i = Build(0) with { Lines[0].A: n };
          return i.Qty;
        }

        pure Width(f: Fig): Integer
          verify "v" {
            (Rect { W: 1, H: 2 }) == 1
            (Fig.Dot) == 0
          }
        {
          return match f {
            Rect { W: w, H: _ } => w
            Dot => 0
          };
        }

        pure Inside(h: Held): Integer
          verify "v" {
            (Inner { A: 1, B: 2 }) == 1
            (Item { Qty: 3, In: Inner { A: 1, B: 2 }, Lines: [] }) == 3
          }
        {
          return match h {
            Inner { A: a, B: _ } => a
            Item i => i.Qty
          };
        }

        pure Check(n: Integer): Integer
          rejects E
          verify "v" {
            (1) == 1
            (-1) rejects E.Bad { Code: 1 }
          }
        {
          if (n < 0) {
            reject E.Bad { Code: 1, Why: "neg" };
          }
          return n;
        }
        """.ReplaceLineEndings("\n");

    /// <summary>
    /// One position: the text it writes in <see cref="Clean"/>, the name
    /// after which a mistake is inserted, the AST node that holds the list,
    /// and the code each mistake gets. An inserted name follows a comma, or
    /// a new line in an <c>example</c>.
    /// </summary>
    private sealed record Position(
        string Name, string Text, string After, Type Holder,
        string Unknown, string UnknownCode, string Repeat, string Separator = ", ", string? Path = null);

    private static readonly Position[] Positions =
    [
        new("construction", "Item { Qty: n, In:", "Qty: n", typeof(ConstructExpr), "Qyt: n", DiagnosticCodes.InvalidFieldAccess, "Qty: n", Path: "In.A: 1"),
        new("variant", "return Rect { W: n, H: 2 };", "H: 2", typeof(ConstructExpr), "Hh: 2", DiagnosticCodes.InvalidVariantConstructionField, "W: n"),
        new("error", "reject E.Bad { Code: 1, Why: \"neg\" };", "Code: 1", typeof(ConstructExpr), "Cod: 1", DiagnosticCodes.InvalidVariantConstructionField, "Code: 2"),
        new("expectation", "(1) == Rect { W: 1, H: 2 }", "H: 2", typeof(ConstructExpr), "Hh: 2", DiagnosticCodes.InvalidVariantConstructionField, "H: 3"),
        new("rejects", "rejects E.Bad { Code: 1 }", "Code: 1", typeof(ConstructExpr), "Cod: 1", DiagnosticCodes.InvalidVariantConstructionField, "Code: 1"),
        new("variant-pattern", "Rect { W: w, H: _ } =>", "H: _", typeof(ConstructExpr), "Z: _", DiagnosticCodes.InvalidVariantConstructionField, "W: _"),
        new("record-pattern", "Inner { A: a, B: _ } =>", "B: _", typeof(ConstructExpr), "Z: _", DiagnosticCodes.UndeclaredMember, "B: _"),
        new("with", "with { Qty: n }", "Qty: n", typeof(WithExpr), "Qyt: n", DiagnosticCodes.InvalidFieldAccess, "Qty: n"),
        new("with-deep", "with { In.A: n }", "In.A: n", typeof(WithExpr), "In.Z: n", DiagnosticCodes.InvalidFieldAccess, "In.A: n"),
        new("with-whole", "with { In: Inner { A: n, B: 2 } }", "B: 2 }", typeof(WithExpr), "Ni: Inner { A: n, B: 2 }", DiagnosticCodes.InvalidFieldAccess, "In.A: n"),
        new("with-indexed", "with { Lines[0].A: n }", "Lines[0].A: n", typeof(WithExpr), "Lines[0].Z: n", DiagnosticCodes.InvalidFieldAccess, "Lines[0].A: n"),
        new("is", "(1) is { Qty: 1 }", "Qty: 1", typeof(VerifyPatternItem), "Qyt: 1", DiagnosticCodes.InvalidFieldAccess, "Qty: 1"),
        new("is-dotted", "(2) is { In.A: 1 }", "In.A: 1", typeof(VerifyPatternItem), "In.Z: 1", DiagnosticCodes.InvalidFieldAccess, "In.A: 1"),
        new("is-chain", "(3) is { Qty: > 0 }", "Qty: > 0", typeof(VerifyExpectation), "Qyt: > 0", DiagnosticCodes.UndefinedSymbol, "Qty: < 5"),
        new("is-transition", "] is { Count: 4 }", "Count: 4", typeof(VerifyPatternItem), "Cuont: 4", DiagnosticCodes.InvalidFieldAccess, "Count: 4"),
        new("example", "example One {\n    A: 1", "A: 1", typeof(ExampleBlock), "Z: 1", DiagnosticCodes.InvalidFieldAccess, "A: 1", "\n    ", Path: "A.X: 1"),
        new("init", "init { Count: 0 }", "Count: 0", typeof(TransitionsBlock), "Cuont: 0", DiagnosticCodes.InvalidFieldAccess, "Count: 0", Path: "Count.X: 0"),
        new("transition-with", "with { Count: evt.By }", "Count: evt.By", typeof(TransitionArrow), "Cuont: 1", DiagnosticCodes.InvalidFieldAccess, "Count: 1"),
        new("tag", "@Level(N: 1)", "N: 1", typeof(TagApplication), "M: 1", DiagnosticCodes.InvalidFieldAccess, "N: 9", Path: "N.X: 1"),
        new("tag-shape", "@Level(N: 2)", "N: 2", typeof(TagApplication), "M: 1", DiagnosticCodes.InvalidFieldAccess, "N: 9", Path: "N.X: 1"),
        new("tag-entity", "@Level(N: 3)", "N: 3", typeof(TagApplication), "M: 1", DiagnosticCodes.InvalidFieldAccess, "N: 9", Path: "N.X: 1"),
        new("tag-parameter", "@Level(N: 4)", "N: 4", typeof(TagApplication), "M: 1", DiagnosticCodes.InvalidFieldAccess, "N: 9", Path: "N.X: 1"),
        new("tag-return", "@Level(N: 5)", "N: 5", typeof(TagApplication), "M: 1", DiagnosticCodes.InvalidFieldAccess, "N: 9", Path: "N.X: 1"),
        new("tag-expectation", "@Level(N: 6)", "N: 6", typeof(TagApplication), "M: 1", DiagnosticCodes.InvalidFieldAccess, "N: 9", Path: "N.X: 1"),
        new("tag-payload", "@Level(N: 7)", "N: 7", typeof(TagApplication), "M: 1", DiagnosticCodes.InvalidFieldAccess, "N: 9", Path: "N.X: 1"),
    ];

    private static readonly string[] Mistakes = ["unknown", "repeat"];

    /// <summary>Each position crossed with each mistake, and a path with
    /// each position whose list builds its record from its names, which sets
    /// each field whole (§5.6). The other lists hold paths: a <c>with</c>
    /// updates through one and an <c>is { … }</c> reads one, and the clean
    /// module writes both.</summary>
    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var position in Positions)
        {
            foreach (var mistake in Mistakes)
                data.Add(position.Name, mistake);
            if (position.Path is not null)
                data.Add(position.Name, "path");
        }
        return data;
    }

    /// <summary>The lists that build a record are the construction, the
    /// example, the seed and the seven tag positions.</summary>
    [Fact]
    public void PathCells_AreTheListsThatBuild()
    {
        Assert.Equal(
            ["construction", "example", "init", "tag", "tag-shape", "tag-entity", "tag-parameter", "tag-return", "tag-expectation", "tag-payload"],
            Positions.Where(p => p.Path is not null).Select(p => p.Name));
        Assert.Equal(Positions.Length * Mistakes.Length + 10, Cells().Count);
    }

    /// <summary>The cell with no mistake, shared by every position.</summary>
    [Fact]
    public void NoMistake_IsClean()
    {
        var outcome = InvariantClassifier.ClassifySources([("Fields.trulic", Clean)]);
        Assert.True(outcome.Status == "clean", $"The grid's clean module is {outcome.Render()}.\n{outcome.Detail}");
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Cell_IsRefusedByItsRule_AtTheInsertedName(string position, string mistake)
    {
        var cell = Positions.Single(p => p.Name == position);
        var inserted = mistake switch { "unknown" => cell.Unknown, "path" => cell.Path!, _ => cell.Repeat };
        var code = mistake switch
        {
            "unknown" => cell.UnknownCode,
            "path" => DiagnosticCodes.InvalidFieldAccess,
            _ => DiagnosticCodes.DuplicateFieldName,
        };
        var (source, at) = Insert(cell, inserted);

        var outcome = InvariantClassifier.ClassifySources([("Fields.trulic", source)]);
        Assert.True(outcome.Render() == $"rejected [{code}]",
            $"Cell '{position}|{mistake}' is {outcome.Render()}.\n{outcome.Detail}");
        var diagnostic = Assert.Single(
            Analysis.SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics, d => d.Code == code);
        // The rule this change adds answers at the name it judges; a code
        // another rule owns keeps that rule's location.
        if (code is DiagnosticCodes.DuplicateFieldName or DiagnosticCodes.InvalidFieldAccess)
            Assert.Equal((at.Line, at.Column), (diagnostic.Location.Line, diagnostic.Location.Column));
        if (code == DiagnosticCodes.DuplicateFieldName)
            Assert.Contains("twice", diagnostic.Message, StringComparison.Ordinal);
        if (mistake == "path")
            Assert.EndsWith(
                $" sets '{inserted[..inserted.IndexOf(':', StringComparison.Ordinal)]}', a path; it builds the record, so it sets each field whole.",
                diagnostic.Message, StringComparison.Ordinal);
        else if (code == DiagnosticCodes.InvalidFieldAccess && position != "example" && position != "init")
            Assert.Contains("declares", diagnostic.Help ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// The position axis holds every AST node that holds a list of field
    /// names: each type with a property of type <see cref="FieldAssignment"/>,
    /// <see cref="IndexedFieldAssignment"/> or <see cref="VerifyPatternItem"/>,
    /// or a list of one, found by reflection, is some position's holder, so a
    /// new list fails here until it has a row. <see cref="WithExpr"/> types
    /// its list as <see cref="AstNode"/> because it holds both assignment
    /// kinds, and is named. Each holder occurs in <see cref="Clean"/>.
    /// </summary>
    [Fact]
    public void PositionAxis_HoldsEveryListOfFieldNames()
    {
        Type[] names = [typeof(FieldAssignment), typeof(IndexedFieldAssignment), typeof(VerifyPatternItem)];
        bool Names(Type type) =>
            names.Contains(type)
            || type.IsGenericType && type.GetGenericArguments() is [var element] && names.Contains(element);
        var holders = typeof(AstNode).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(AstNode)) && t.GetProperties().Any(p => Names(p.PropertyType)))
            .Append(typeof(WithExpr))
            .Select(t => t.Name)
            .Distinct()
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(holders, Positions.Select(p => p.Holder.Name).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList());
        var present = Nodes(TrulicParser.Parse(Clean)).Select(node => node.GetType().Name).ToHashSet(StringComparer.Ordinal);
        Assert.All(holders, holder => Assert.Contains(holder, present));
    }

    private static (string Source, (int Line, int Column) At) Insert(Position cell, string inserted)
    {
        var start = Clean.IndexOf(cell.Text, StringComparison.Ordinal);
        Assert.True(start >= 0 && Clean.IndexOf(cell.Text, start + 1, StringComparison.Ordinal) < 0,
            $"Position '{cell.Name}' text occurs once in the clean module.");
        var offset = start + cell.Text.IndexOf(cell.After, StringComparison.Ordinal) + cell.After.Length;
        var source = Clean[..offset] + cell.Separator + inserted + Clean[offset..];
        var at = offset + cell.Separator.Length;
        var before = source[..at];
        return (source, (before.Count(c => c == '\n') + 1, at - before.LastIndexOf('\n')));
    }

    /// <summary>Every node of the tree, read off each property that holds a
    /// node or a list of nodes.</summary>
    private static IEnumerable<AstNode> Nodes(AstNode node)
    {
        yield return node;
        foreach (var property in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0) continue;
            var value = property.GetValue(node);
            var children = value switch
            {
                AstNode child => [child],
                IEnumerable list and not string => list.OfType<AstNode>(),
                _ => [],
            };
            foreach (var child in children)
            foreach (var descendant in Nodes(child))
                yield return descendant;
        }
    }
}
