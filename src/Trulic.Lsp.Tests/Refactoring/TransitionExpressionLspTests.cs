using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// Every expression position of a transitions block, for rename, references
/// and go to definition (#744 with #1241): a guard, a target (a state's
/// payload as a record literal or a call, a value that enters a type case,
/// an <c>if</c>), a <c>with</c> value, a <c>check</c> and its rejection, a
/// decorating block's clauses, a whole record's arrows, a record seed and a
/// row, with arithmetic, a member access, a call and a lambda inside them.
/// A bare name that reads a field of the record the block runs on is that
/// field, as the typed table resolves it (a parameter or a binder of the
/// same name is not; Codex on 0087076d), and a payload value is an
/// evaluated expression, not a pattern (Codex 4402609713). A rename is
/// applied and the result analysed, so an occurrence it misses is an error.
/// </summary>
public class TransitionExpressionLspTests
{
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void FixtureBlock_StopsAtItsOwnBrace_WithEitherNewline(string newline)
    {
        var fixture = new TransitionLspFixture(Uri, Module.ReplaceLineEndings(newline));
        Assert.Equal((53, 79), fixture.Block("shape Desk {"));
        Assert.Equal(22, fixture.In("Seen", "shape Desk {").Count());
        Assert.Equal(12, fixture.In("Marks", "shape Desk {").Count());
    }

    private const string Uri = "file:///positions.trulic";

    private const string Module = """
        module Lsp.Positions

        error DeskErr {
          Low(Count: Integer)
        }

        shape Card {
          Number: Integer
        }

        pure Twice(k: Integer): Integer
          verify "t" {
            (2) == 4
          }
        {
          return k * 2;
        }

        union Ev {
          Captured(Amount: Integer)
          Tick
        }

        union Lot {
          Empty
          Parked(Until: Integer)
          Done

          transitions {
            init Empty
            Park(n: Integer): Empty => Parked(Twice(n) + 1)
            Leave: Parked => Done
            Ev {
              Captured(amount): Parked { Until: u } => Parked(u + Twice(amount)) when amount > 0
              Captured: _ => unchanged
              Tick: _ => unchanged
            }

            verify "lots" {
              Park(Empty, 3) == Parked(7)
              Leave(Parked(3)) == Done
              [Ev.Captured(2)] from Parked(1) == Parked(5)
            }
          }
        }

        union Slot(Card) {
          Empty
          Held(Amount: Integer)
          Closed
        }

        shape Desk {
          Spot: Slot
          Seen: Integer
          Marks: List<Integer>

          transitions on Spot {
            init { Spot: Slot.Empty, Seen: 0, Marks: [] }
            Fill: Empty => if (Seen > Twice(1)) { Card { Number: Seen + 1 } } else { Card { Number: 0 } }
            Hold(n: Integer): Empty => Held { Amount: Seen + n }
              check Marks.all(m => m < Seen + n) rejects DeskErr.Low(Seen)
            Note: Held h => with { Seen: Seen + h.Amount, Marks: Marks.map(p => p + Seen) }
            Close: [Card, Held] => Slot.Closed
            Ev {
              Captured(amount): Empty => Held { Amount: amount + Seen } when amount > Twice(Seen)
              Captured(more): _ => with { Seen: Seen + more, Marks: Marks.map(q => q + more) }
              Tick: _ => unchanged
            }

            verify "desk" {
              Fill(Desk { Spot: Slot.Empty, Seen: 3, Marks: [] }) is { Spot: Card { Number: 4 }, Seen: 3 }
              [Ev.Captured(9)] is { Spot: Slot.Held(9), Seen: 0 }
              Hold(Desk { Spot: Slot.Empty, Seen: 1, Marks: [] }, 2) is { Spot: Slot.Held(3), Seen: 1 }
              Hold(Desk { Spot: Slot.Empty, Seen: 1, Marks: [5] }, 2) rejects DeskErr.Low(1)
              Note(Desk { Spot: Slot.Held(2), Seen: 1, Marks: [1] }) is { Seen: 3, Marks: [2] }
            }
          }
        }

        union Gate {
          Shut
          Ajar

          transitions {
            init Shut
            Open(n: Integer): Shut => Ajar
            Close: Ajar => Shut

            verify "gate" {
              Open(Shut, 1) == Ajar
            }
          }
        }

        shape Door {
          Status: Gate
          Seen: Integer

          transitions on Status {
            init { Status: Gate.Shut, Seen: 0 }
            Open
              check Seen + n >= Twice(0) rejects DeskErr.Low(Seen)
              with { Seen: Seen + n }

            verify "door" {
              Open(Door { Status: Gate.Shut, Seen: 0 }, 2) is { Status: Gate.Ajar, Seen: 2 }
              Open(Door { Status: Gate.Shut, Seen: 0 }, -5) rejects DeskErr.Low(0)
            }
          }
        }

        shape Tally {
          Count: Integer
          Marks: List<Integer>

          transitions {
            init { Count: 0, Marks: [] }
            Add(n: Integer) {
              _ => with { Count: Count + Twice(n), Marks: Marks.map(m => m + Count) } when Count >= 0
              _ => unchanged
            }

            verify "tally" {
              Add(Tally { Count: 1, Marks: [] }, 2) is { Count: 5 }
              Add(Tally { Count: -1, Marks: [] }, 2) is { Count: -1 }
            }
          }
        }
        """;

    private static readonly TransitionLspFixture Fixture = new(Uri, Module);

    private static int L(string marker) => Fixture.L(marker);

    private static IEnumerable<(int Line, int Column)> Occurrences(string word, int from, int to) =>
        Fixture.Occurrences(word, from, to);

    private static IEnumerable<(int Line, int Column)> In(string word, string header) => Fixture.In(word, header);

    private static IEnumerable<(int Line, int Column)> On(string word, string marker) => Fixture.On(word, marker);

    /// <summary>Each name, the positions that are it (its declaration
    /// first), and the name a rename gives it.</summary>
    private static readonly Dictionary<string, ((int Line, int Column)[] Positions, string NewName)> Names = new()
    {
        // A field of a field machine, a decorating block's shape and a whole
        // record: a guard, a target, `if`, a `with` value, a check and its
        // rejection, a lambda's body, a seed's path and a row's record and
        // pattern. A same-named field of another record is not it.
        ["Desk.Seen"] = ([.. In("Seen", "shape Desk {")], "Count"),
        ["Desk.Marks"] = ([.. In("Marks", "shape Desk {")], "Notes"),
        ["Door.Seen"] = ([.. In("Seen", "shape Door {")], "Visits"),
        ["Tally.Count"] = ([.. In("Count", "shape Tally {")], "Total"),
        ["Tally.Marks"] = ([.. In("Marks", "shape Tally {")], "Notes"),
        // A case's payload field, in a target's record literal, a member
        // access and a source; and a function called in each position.
        ["Slot.Held.Amount"] = ([.. On("Amount", "Held(Amount: Integer)"), .. In("Amount", "shape Desk {")], "Sum"),
        ["Lot.Parked.Until"] = ([.. On("Until", "Parked(Until: Integer)"), .. On("Until", "Captured(amount): Parked")], "Till"),
        ["Twice"] = ([.. Occurrences("Twice", 1, Fixture.LineCount)], "Doubled"),
        // A fact's head binder, in a target's call and record payloads, with
        // arithmetic and a call around it, a guard and a `with` value with a
        // lambda; each member its own scope.
        ["Lot.amount"] = ([.. On("amount", "Captured(amount): Parked")], "taken"),
        ["Desk.amount 1"] = ([.. On("amount", "Captured(amount): Empty")], "taken"),
        ["Desk.more"] = ([.. On("more", "Captured(more): _")], "taken"),
        // A source's binder, read through a member access in a `with` value
        // and a payload of a command's target.
        ["Lot.u"] = ([.. On("u", "Captured(amount): Parked")], "until"),
        ["Desk.h"] = ([.. On("h", "Note: Held h")], "held"),
        // A lambda's parameter, in a check, a command's `with` and a fact's.
        // (Names of locals are unique per record here: two binders of one
        // name in one record share a key, and a rename refuses them.)
        ["Desk.m"] = ([.. On("m", "Marks.all(m => m < Seen + n)")], "mark"),
        ["Desk.p"] = ([.. On("p", "Note: Held h")], "mark"),
        ["Desk.q"] = ([.. On("q", "Captured(more): _")], "mark"),
    };

    public static TheoryData<string, string> AllNames()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in Names.Keys)
            foreach (var newline in new[] { "\n", "\r\n" }) data.Add(name, newline);
        return data;
    }

    /// <summary>The names that are fields: go to definition lands on a
    /// field's name (a local and a binder have none to go to).</summary>
    public static TheoryData<string, string> FieldNames()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in Names.Keys.Where(name => name.Contains('.') && char.IsUpper(name[name.LastIndexOf('.') + 1])))
            foreach (var newline in new[] { "\n", "\r\n" }) data.Add(name, newline);
        return data;
    }

    [Fact]
    public void TheFixture_AnalysesClean() => Fixture.AssertAnalysesClean();

    [Theory]
    [MemberData(nameof(AllNames))]
    public void Rename_FromTheDeclaration_RewritesEveryPosition(string name, string newline) =>
        new TransitionLspFixture(Uri, Module.ReplaceLineEndings(newline)).AssertRenameFromTheDeclaration(name, Names[name].Positions, Names[name].NewName);

    [Theory]
    [MemberData(nameof(AllNames))]
    public void Rename_FromEveryRead_RewritesEveryPosition(string name, string newline) =>
        new TransitionLspFixture(Uri, Module.ReplaceLineEndings(newline)).AssertRenameFromEveryRead(name, Names[name].Positions, Names[name].NewName);

    [Theory]
    [MemberData(nameof(AllNames))]
    public void References_FindEveryPosition(string name, string newline) =>
        new TransitionLspFixture(Uri, Module.ReplaceLineEndings(newline)).AssertReferences(Names[name].Positions);

    [Theory]
    [MemberData(nameof(FieldNames))]
    public void Definition_FromEveryRead_IsTheDeclaration(string name, string newline) =>
        new TransitionLspFixture(Uri, Module.ReplaceLineEndings(newline)).AssertDefinition(name, Names[name].Positions);

    /// <summary>A parameter named like a field (TRULIC2165 asks to rename
    /// it) is the parameter where the arrow reads it: the typed table says
    /// so, and a rename of the field leaves it.</summary>
    [Fact]
    public void Rename_OfAField_LeavesAParameterOfItsName()
    {
        const string source = """
            module Lsp.Shadow

            shape Tally {
              Seen: Integer

              transitions {
                init { Seen: 0 }
                Bump(Seen: Integer): _ => with { Seen: Seen + 1 }
                Grow: _ => with { Seen: Seen + 1 }
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///shadow.trulic", source);

        var outcome = RenameEngine.Rename(workspace, "file:///shadow.trulic", 4, 3, "Count");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal([(4, 3), (7, 12), (8, 38), (9, 23), (9, 29)], outcome.Edits.Select(e => (e.Line, e.Column)).Order());
    }
}

/// <summary>A fixture module for the editor's rename, references and go to
/// definition over a transitions block (#744 with #1241): the lines it
/// finds names on and the assertions each position test makes. A rename is
/// applied and the result analysed, so an occurrence it misses is an
/// error.</summary>
internal sealed class TransitionLspFixture(string uri, string module)
{
    private readonly string[] _lines = module.ReplaceLineEndings("\n").Split('\n');

    public int LineCount => _lines.Length;

    /// <summary>The 1-based number of the one line that contains
    /// <paramref name="marker"/>.</summary>
    public int L(string marker)
    {
        var found = Enumerable.Range(0, _lines.Length).Where(i => _lines[i].Contains(marker, StringComparison.Ordinal)).ToList();
        Assert.True(found.Count == 1, $"`{marker}` is on {found.Count} lines");
        return found[0] + 1;
    }

    /// <summary>The lines of the declaration that <paramref name="header"/>
    /// opens, through its closing brace.</summary>
    public (int From, int To) Block(string header)
    {
        var from = L(header);
        var to = from;
        while (_lines[to - 1] != "}") to++;
        return (from, to);
    }

    /// <summary>Every match of <paramref name="pattern"/> on lines
    /// <paramref name="from"/> to <paramref name="to"/>, 1-based, at its
    /// group <c>at</c> where it has one.</summary>
    public IEnumerable<(int Line, int Column)> Matching(string pattern, int from, int to)
    {
        for (var line = from; line <= to; line++)
            foreach (Match match in Regex.Matches(_lines[line - 1], pattern))
                yield return (line, (match.Groups["at"].Success ? match.Groups["at"].Index : match.Index) + 1);
    }

    /// <summary>Every whole-word <paramref name="word"/> on lines
    /// <paramref name="from"/> to <paramref name="to"/>, 1-based.</summary>
    public IEnumerable<(int Line, int Column)> Occurrences(string word, int from, int to) =>
        Matching($@"\b{word}\b", from, to);

    public IEnumerable<(int Line, int Column)> In(string word, string header)
    {
        var (from, to) = Block(header);
        return Occurrences(word, from, to);
    }

    public IEnumerable<(int Line, int Column)> On(string word, string marker) =>
        Occurrences(word, L(marker), L(marker));

    public TrulicWorkspace Open()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, module);
        return workspace;
    }

    private string Apply(IReadOnlyList<RenameEdit> edits)
    {
        var lines = module.Split('\n');
        foreach (var edit in edits.Where(e => e.Uri == uri).OrderByDescending(e => e.Line).ThenByDescending(e => e.Column))
        {
            var line = lines[edit.Line - 1];
            lines[edit.Line - 1] = line[..(edit.Column - 1)] + edit.NewText + line[(edit.Column - 1 + edit.Length)..];
        }
        return string.Join('\n', lines);
    }

    private static IEnumerable<string> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location?.Line}:{d.Location?.Column} {d.Message}");

    public void AssertAnalysesClean() => Assert.Equal([], Errors(module));

    public void AssertRenameFromTheDeclaration(string name, (int Line, int Column)[] positions, string newName)
    {
        var (line, column) = positions[0];

        var outcome = RenameEngine.Rename(Open(), uri, line, column, newName);

        Assert.True(outcome.Edits is not null, $"{name}: {outcome.Refusal?.Message}");
        Assert.Equal(positions.Order(), outcome.Edits.Select(e => (e.Line, e.Column)).Order());
        Assert.Equal([], Errors(Apply(outcome.Edits)));
    }

    public void AssertRenameFromEveryRead(string name, (int Line, int Column)[] positions, string newName)
    {
        var wrong = new List<string>();
        foreach (var (line, column) in positions.Skip(1))
        {
            var outcome = RenameEngine.Rename(Open(), uri, line, column, newName);
            var edited = outcome.Edits?.Select(e => (e.Line, e.Column)).Order().ToList();
            if (edited is null || !edited.SequenceEqual(positions.Order()))
                wrong.Add($"{line}:{column} -> {(edited is null ? outcome.Refusal?.Message ?? "no symbol" : string.Join(" ", edited))}");
        }
        Assert.True(wrong.Count == 0, $"{name}:\n" + string.Join("\n", wrong));
    }

    public void AssertReferences((int Line, int Column)[] positions)
    {
        var (line, column) = positions[0];

        var found = ReferencesResolver.Resolve(Open(), uri, line, column, includeDeclaration: true)
            .Select(r => (r.Line, r.Column)).Order();

        Assert.Equal(positions.Order(), found);
    }

    public void AssertDefinition(string name, (int Line, int Column)[] positions)
    {
        var wrong = new List<string>();
        foreach (var (line, column) in positions.Skip(1))
        {
            var definition = DefinitionResolver.Resolve(Open(), uri, line, column);
            if (definition is null || (definition.Line, definition.Column) != positions[0])
                wrong.Add($"{line}:{column} -> {(definition is null ? "none" : $"{definition.Line}:{definition.Column}")}");
        }
        Assert.True(wrong.Count == 0, $"{name}: the declaration is {positions[0]}\n" + string.Join("\n", wrong));
    }
}
