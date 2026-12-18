namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// A name that binds a value whole, in a transitions block (#744 with
/// #1241, D16), keeps the type its case narrows to, so a read of a payload
/// field through it is that field to rename, references and go to
/// definition (Codex 4403268730): a fact's head over an inline variant
/// (<c>Captured c</c> reads <c>c.Amount</c>), over a type case
/// (<c>Card d</c> reads <c>d.Number</c>) and over an inline case of a union
/// with type cases (<c>Cash s</c>), on a union block, a field machine and a
/// whole record; and a source's whole binding (<c>Parked p</c>,
/// <c>Card k</c>). Each is read in a guard, a target's call and record
/// payloads, a <c>with</c> value, a check and its rejection, and inside
/// arithmetic, a call and a lambda. A same-named field of another case
/// (<c>Held</c>'s <c>Amount</c>) is not it.
/// </summary>
public class TransitionWholeBindingLspTests
{
    private const string Uri = "file:///wholes.trulic";

    private const string Module = """
        module Lsp.Wholes
        
        error WErr {
          Low(Count: Integer)
        }
        
        shape Card {
          Number: Integer
        }
        
        pure Twice(k: Integer): Integer
        {
          return k * 2

          verify "t" {
            (2) == 4
          }
        }
        
        union Ev {
          Captured(Amount: Integer)
          Tick
        }
        
        union Pay(Card) {
          Cash(Sum: Integer)
        }
        
        union Lot {
          Empty
          Parked(Until: Integer)
        
          transitions {
            init Empty
            Park(n: Integer): Empty => Parked(n)
            Bump: Parked p => Parked(p.Until + 1)
            Ev {
              Captured a {
                Parked { Until: u } => Parked(u + Twice(a.Amount)) when a.Amount > 0
                _ => unchanged
              }
              Tick: _ => unchanged
            }
        
            verify "lots" {
              Park(Empty, 3) == Parked(3)
              Bump(Parked(3)) == Parked(4)
              [Ev.Captured(2)] from Parked(1) == Parked(5)
              [Ev.Captured(0)] from Parked(1) == Parked(1)
            }
          }
        }
        
        union Slot(Card) {
          Empty
          Held(Amount: Integer)
        }
        
        shape Desk {
          Spot: Slot
          Seen: Integer
          Marks: List<Integer>
        
          transitions on Spot {
            init { Spot: Slot.Empty, Seen: 0, Marks: [] }
            Deal(n: Integer): Empty => Card { Number: n }
            Pin: Card k => Held { Amount: k.Number + Seen }
            Ev {
              Captured c {
                Empty => Held { Amount: c.Amount + Seen } when c.Amount > Twice(Seen)
                  check Marks.all(m => m < c.Amount) && c.Amount < 100 rejects WErr.Low(c.Amount)
                _ => with { Seen: Seen + c.Amount, Marks: Marks.map(p => p + c.Amount) }
              }
              Tick: _ => unchanged
            }
        
            verify "desk" {
              Deal(Desk { Spot: Slot.Empty, Seen: 0, Marks: [] }, 2) is { Spot: Card { Number: 2 } }
              Pin(Desk { Spot: Card { Number: 2 }, Seen: 1, Marks: [] }) is { Spot: Slot.Held(3) }
              [Ev.Captured(9)] is { Spot: Slot.Held(9), Seen: 0 }
              [Ev.Captured(0)] is { Spot: Slot.Empty, Seen: 0 }
              [Ev.Captured(200)] rejects WErr.Low(200)
              [Ev.Captured(9), Ev.Captured(4)] is { Spot: Slot.Held(9), Seen: 4 }
            }
          }
        }
        
        shape Tally {
          Count: Integer
        
          transitions {
            init { Count: 0 }
            Ev {
              Captured e {
                _ => with { Count: Count + e.Amount } when e.Amount >= 0
                  check e.Amount < 100 rejects WErr.Low(e.Amount)
                _ => unchanged
              }
              Tick: _ => unchanged
            }
            Pay {
              Card d: _ => with { Count: Count + d.Number }
              Cash s: _ => with { Count: Twice(s.Sum) }
            }
        
            verify "tally" {
              [Ev.Captured(2)] is { Count: 2 }
              [Ev.Captured(-1)] is { Count: 0 }
              [Ev.Captured(200)] rejects WErr.Low(200)
              [Card { Number: 2 }] is { Count: 2 }
              [Pay.Cash(3)] is { Count: 6 }
            }
          }
        }
        """;

    private static readonly TransitionLspFixture Fixture = new(Uri, Module);

    private static IEnumerable<(int Line, int Column)> Lines(string pattern, string from, string to) =>
        Fixture.Matching(pattern, Fixture.L(from), Fixture.L(to));

    private static IEnumerable<(int Line, int Column)> On(string word, string marker) => Fixture.On(word, marker);

    private static IEnumerable<(int Line, int Column)> Everywhere(string word) =>
        Fixture.Occurrences(word, 1, Fixture.LineCount);

    /// <summary>Each name, the positions that are it (its declaration
    /// first), and the name a rename gives it.</summary>
    private static readonly Dictionary<string, ((int Line, int Column)[] Positions, string NewName)> Names = new()
    {
        // An inline variant's payload field, read through a fact head's
        // whole binding on a union block (`a`), a field machine (`c`) and a
        // whole record (`e`); `Held`'s field of the same name is not it.
        ["Ev.Captured.Amount"] = ([.. On("Amount", "Captured(Amount: Integer)"),
            .. Lines(@"\b[ace]\.(?<at>Amount)\b", "Captured a {", "check e.Amount < 100")], "Paid"),
        ["Slot.Held.Amount"] = ([.. On("Amount", "Held(Amount: Integer)"),
            .. Lines(@"Held \{ (?<at>Amount)", "Pin: Card k", "Empty => Held")], "Sum"),
        // A type case's field, through a fact head (`d`) and a source (`k`),
        // and in records the rows write.
        ["Card.Number"] = ([.. Everywhere("Number")], "Digits"),
        // An inline case of a union with type cases, through a fact head.
        ["Pay.Cash.Sum"] = ([.. Everywhere("Sum")], "Total"),
        // A union block's case field, through a source's whole binding.
        ["Lot.Parked.Until"] = ([.. Everywhere("Until")], "Till"),
        // The whole bindings themselves.
        ["Lot.p"] = ([.. On("p", "Bump: Parked p")], "parked"),
        ["Lot.a"] = ([.. Lines(@"\ba\b", "Captured a {", "Parked { Until: u }")], "got"),
        ["Desk.k"] = ([.. On("k", "Pin: Card k")], "card"),
        ["Desk.c"] = ([.. Lines(@"\bc\b", "Captured c {", "Marks.map(p => p + c.Amount)")], "got"),
        ["Tally.e"] = ([.. Lines(@"\be\b", "Captured e {", "check e.Amount < 100")], "got"),
        ["Tally.d"] = ([.. On("d", "Card d:")], "card"),
        ["Tally.s"] = ([.. On("s", "Cash s:")], "cash"),
    };

    public static TheoryData<string> AllNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Names.Keys) data.Add(name);
        return data;
    }

    /// <summary>The names that are fields: go to definition lands on a
    /// field's name (a binding has none to go to).</summary>
    public static TheoryData<string> FieldNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Names.Keys.Where(name => char.IsUpper(name[name.LastIndexOf('.') + 1])))
            data.Add(name);
        return data;
    }

    [Fact]
    public void TheFixture_AnalysesClean() => Fixture.AssertAnalysesClean();

    [Theory]
    [MemberData(nameof(AllNames))]
    public void Rename_FromTheDeclaration_RewritesEveryPosition(string name) =>
        Fixture.AssertRenameFromTheDeclaration(name, Names[name].Positions, Names[name].NewName);

    [Theory]
    [MemberData(nameof(AllNames))]
    public void Rename_FromEveryRead_RewritesEveryPosition(string name) =>
        Fixture.AssertRenameFromEveryRead(name, Names[name].Positions, Names[name].NewName);

    [Theory]
    [MemberData(nameof(AllNames))]
    public void References_FindEveryPosition(string name) =>
        Fixture.AssertReferences(Names[name].Positions);

    [Theory]
    [MemberData(nameof(FieldNames))]
    public void Definition_FromEveryRead_IsTheDeclaration(string name) =>
        Fixture.AssertDefinition(name, Names[name].Positions);
}
