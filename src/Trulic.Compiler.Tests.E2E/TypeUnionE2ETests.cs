using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A union that lists existing types as its cases, run on the host (#1241,
/// D8, D8a, D8b): a value of a case type fills the union's slot as it is, the
/// case whose type is the value's own winning; a <c>match</c> binds,
/// matches and destructures a type case; a union mixes type cases and inline
/// cases; a container is a case, matched by its spelling; two branches of
/// two cases join at the union that lists both; and the value round-trips
/// through the tagged wire form <c>{ "case": …, "value": … }</c>. The cells
/// that build the host's code run on C# 14, where the union is the wrapper
/// struct, and on C# 15, where it is a C# <c>union</c> declaration (D7): the
/// matches read the same cases and the wire form is the same text.
/// </summary>
public class TypeUnionE2ETests
{
    private const string Pay = """
        shape Card {
          Number: Integer
        }

        shape Invoice {
          Total: Integer
        }

        union Pay(Card, Invoice) {
          Cash(Amount: Integer)
        }
        """;

    [Fact]
    public void ALiteralFillsItsOwnTypesCase_AndAnAliasValueItsAliasCase()
    {
        var rows = ListSlotElementGridTests.RunRows(["""
            module Test.Mail

            type Email: String

            union Mail(Email, String)

            pure Kind(m: Mail): Integer
              verify "a literal" { ("a@b") == 2 }
            {
              return match m {
                Email e => 1
                String s => 2
              };
            }

            pure FromEmail(e: Email): Integer
              verify "an email" { ("a@b") == 1 }
            {
              return Kind(e);
            }
            """], withActual: true);

        Assert.Equal(["literal: Pass", "email: Pass"], rows);
    }

    [Fact]
    public void AMatchBindsMatchesAndDestructuresTypeCases_BesideAnInlineCase()
    {
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Test.Pay

            {{Pay}}

            pure Amount(p: Pay): Integer
              verify "a card" { (Card { Number: 3 }) == 3 }
              verify "an invoice" { (Invoice { Total: 40 }) == 40 }
              verify "cash" { (Cash(5)) == 5 }
            {
              return match p {
                Card c when c.Number > 100 => 0
                Card c => c.Number
                Invoice { Total: t } => t
                Cash(amount) => amount
              };
            }

            pure Spelled(card: Card): Integer
              verify "the explicit spelling" { (Card { Number: 7 }) == 7 }
            {
              return Amount(Pay.Card(card));
            }
            """], withActual: true);

        Assert.Equal(["card: Pass", "invoice: Pass", "cash: Pass", "spelling: Pass"], rows);
    }

    /// <summary>
    /// A branching value at a slot of a union with type cases lands each
    /// result at its own case (#1241, D8): an <c>if</c> and a <c>match</c>
    /// whose results are a card and an invoice, a number that converts to a
    /// case, and a list of such results built by a literal, by
    /// <c>List.Repeat</c> and by <c>add</c> at a <c>List</c> slot of the
    /// union. Results that are the union already land as they are.
    /// </summary>
    [Fact]
    public void ABranchingValue_LandsEachResultAtItsCase()
    {
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Test.Branch

            {{Pay}}

            union Amount(Decimal, String)

            pure Pick(n: Integer): Pay
              verify "if" { (1) == Pay.Card(Card { Number: 1 }) }
              verify "else" { (0) == Pay.Invoice(Invoice { Total: 0 }) }
            {
              let c = Card { Number: n };
              let i = Invoice { Total: n };
              return if (n > 0) { c } else { i };
            }

            pure Matched(n: Integer): Pay
              verify "match" { (0) == Pay.Card(Card { Number: 0 }) }
              verify "nested" { (5) == Pay.Invoice(Invoice { Total: 5 }) }
              verify "cash" { (-1) == Pay.Cash(-1) }
            {
              return match n {
                0 => Card { Number: 0 }
                _ => if (n > 0) { Invoice { Total: n } } else { Pay.Cash(n) }
              };
            }

            pure Same(p: Pay, q: Pay, b: Boolean): Pay
              verify "already the union" { (Pay.Cash(1), Card { Number: 2 }, false) == Pay.Card(Card { Number: 2 }) }
            {
              return if (b) { p } else { q };
            }

            pure Widened(n: Integer, b: Boolean): Amount
              verify "a number" { (4, true) == Amount.Decimal(4.0) }
              verify "a text" { (4, false) == Amount.String("ab") }
            {
              return if (b) { n } else { "ab" };
            }

            pure Listed(n: Integer, b: Boolean): List<Pay>
              verify "a literal" { (1, true) == [Pay.Card(Card { Number: 1 }), Pay.Invoice(Invoice { Total: 1 })] }
              verify "repeated" { (2, false) == [Pay.Card(Card { Number: 2 }), Pay.Card(Card { Number: 2 })] }
            {
              let c = Card { Number: n };
              let i = Invoice { Total: n };
              return if (b) { [c, i] } else { List.Repeat(c, n) };
            }

            pure Added(n: Integer, b: Boolean): List<Pay>
              verify "added" { (1, true) == [Pay.Invoice(Invoice { Total: 1 }), Pay.Card(Card { Number: 1 })] }
              verify "kept" { (1, false) == [Pay.Invoice(Invoice { Total: 1 })] }
            {
              let c = Card { Number: n };
              let ps: List<Pay> = [Invoice { Total: n }];
              return if (b) { ps.add(c) } else { ps };
            }
            """], withActual: true);

        Assert.Equal(
            ["if: Pass", "else: Pass", "match: Pass", "nested: Pass", "cash: Pass", "union: Pass",
             "number: Pass", "text: Pass", "literal: Pass", "repeated: Pass", "added: Pass", "kept: Pass"],
            rows);
    }

    /// <summary>
    /// A case is destructured through the fields its type declares (#1241,
    /// D8): a shape case and an entity case by a property pattern, a constant
    /// in a field narrowing the arm, and an inline case by its payload's
    /// names beside its positional form.
    /// </summary>
    [Fact]
    public void ACaseIsDestructuredThroughItsFields()
    {
        var rows = ListSlotElementGridTests.RunRows(["""
            module Test.Fields

            shape Card {
              Number: Integer
            }

            entity Account {
              Id: Uuid
              Code: String
            }

            union Held(Card, Account) {
              Cash(Amount: Integer)
            }

            pure Read(h: Held): Integer
              verify "a constant field" { (Card { Number: 5 }) == 50 }
              verify "a bound field" { (Card { Number: 2 }) == 2 }
              verify "a named payload" { (Cash(0)) == -1 }
              verify "a positional payload" { (Cash(4)) == 4 }
            {
              return match h {
                Card { Number: 5 } => 50
                Card { Number: n } => n
                Account { Code: "a" } => 1
                Account a => 0
                Cash { Amount: 0 } => -1
                Cash(amount) => amount
              };
            }
            """], withActual: true);

        Assert.Equal(["field: Pass", "field: Pass", "payload: Pass", "payload: Pass"], rows);
    }

    /// <summary>
    /// A name bound to an inline case reads that case's payload, and fills
    /// the union where the union is the slot (#1241, D16), in a union of
    /// inline cases, in a generic one at its instantiation, and beside a
    /// type case, where the case is no type case the value converts to.
    /// </summary>
    [Fact]
    public void ANarrowedCase_ReadsItsPayloadAndFillsItsUnion()
    {
        var rows = ListSlotElementGridTests.RunRows(["""
            module Test.Narrow

            union Shape {
              Circle(Radius: Integer)
              Square(Side: Integer)
            }

            union Box<T> {
              Full(Item: T)
              Empty
            }

            pure Doubled(s: Shape): Integer
              verify "a square" { (Shape.Square(3)) == 6 }
            {
              return match s {
                Square(side) => side * 2
                _ => 0
              };
            }

            pure Size(s: Shape): Integer
              verify "a circle" { (Shape.Circle(2)) == 2 }
              verify "a square passed on" { (Shape.Square(4)) == 8 }
            {
              return match s {
                Circle c => c.Radius
                Square q => Doubled(q)
              };
            }

            pure Held(b: Box<Integer>): Integer
              verify "a full box" { (Box.Full(7)) == 7 }
              verify "an empty box" { (Box.Empty) == 0 }
            {
              return match b {
                Full f => f.Item
                Empty => 0
              };
            }

            shape Card {
              Number: Integer
            }

            union Purse(Card) {
              Cash(Amount: Integer)
            }

            pure Worth(p: Purse): Integer
              verify "a card is worth its number" { (Card { Number: 3 }) == 3 }
            {
              return match p {
                Card c => c.Number
                Cash(amount) => amount
              };
            }

            pure Kept(p: Purse): Integer
              verify "cash passed on" { (Purse.Cash(6)) == 6 }
            {
              return match p {
                Cash c => Worth(c)
                Card k => 0
              };
            }
            """], withActual: true);

        Assert.Equal(["square: Pass", "circle: Pass", "on: Pass", "box: Pass", "box: Pass", "number: Pass", "on: Pass"], rows);
    }

    [Fact]
    public void AContainerCase_IsMatchedByItsSpelling()
    {
        var rows = RunClean("""
            module Test.Amount

            union Amount(Integer, List<Integer>)

            pure Size(a: Amount): Integer
              verify "one" { (7) == 7 }
              verify "many" { ([1, 2, 3]) == 3 }
            {
              return match a {
                Integer n => n
                List<Integer> xs => xs.length
              };
            }
            """);

        Assert.Equal(["one: Pass", "many: Pass"], rows);
    }

    /// <summary>
    /// A case is read by the type of the value it holds (#1241, D8b): a
    /// <c>Totalled</c> case holds a card or a bill, and the arm
    /// <c>Totalled t</c> matches either, beside an <c>Invoice</c> that
    /// declares no trait; two trait cases no shape declares both of are told
    /// apart the same way, in either arm order. The emitted patterns read
    /// <c>Value</c> and no tag. A union where one case is a subtype of
    /// another is refused at the declaration, below.
    /// </summary>
    [Fact]
    public void ATraitCase_IsReadByTheValueItHolds()
    {
        const string source = """
            module Test.Held

            trait Totalled {
              Number: Integer
            }

            trait Named {
              Label: String
            }

            shape Card : Totalled {
              Number: Integer
            }

            shape Bill : Totalled {
              Number: Integer
            }

            shape Badge : Named {
              Label: String
            }

            shape Invoice {
              Total: Integer
            }

            union Pay(Totalled, Invoice)

            union Either(Totalled, Named)

            pure Amount(p: Pay): Integer {
              return match p {
                Invoice i => i.Total
                Totalled t => t.Number
              };
            }

            pure NamedFirst(e: Either): Integer {
              return match e {
                Named n => 0
                Totalled t => t.Number
              };
            }

            pure TotalledFirst(e: Either): Integer {
              return match e {
                Totalled t => t.Number
                Named n => 0
              };
            }

            pure OfACard(card: Card): Integer
              verify "card" { (Card { Number: 3 }) == 3 }
            {
              return Amount(card);
            }

            pure OfABill(bill: Bill): Integer
              verify "bill" { (Bill { Number: 4 }) == 4 }
            {
              return Amount(bill);
            }

            pure OfAnInvoice(invoice: Invoice): Integer
              verify "invoice" { (Invoice { Total: 40 }) == 40 }
            {
              return Amount(invoice);
            }

            pure HeldAsATotal(t: Totalled): Integer
              verify "total" { (Card { Number: 5 }) == 10 }
            {
              return NamedFirst(t) + TotalledFirst(t);
            }

            pure HeldAsANamed(badge: Badge): Integer
              verify "named" { (Badge { Label: "x" }) == 0 }
            {
              return NamedFirst(badge) + TotalledFirst(badge);
            }
            """;

        Assert.Equal(["card: Pass", "bill: Pass", "invoice: Pass", "total: Pass", "named: Pass"], RunClean(source));
        var emitted = string.Concat(EmittedSources(source));
        Assert.DoesNotContain("{ Case: ", emitted, StringComparison.Ordinal);
        Assert.Contains("{ Value: ", emitted, StringComparison.Ordinal);
    }

    /// <summary>
    /// The program the tag used to tell apart (#1241, Codex P1) is refused
    /// at the declaration now (D8b): a card is also a <c>Totalled</c>, so
    /// <c>union Pay(Card, Totalled)</c> could not tell from the value which
    /// case holds it, and TRULIC2166 names the relation at the second case.
    /// </summary>
    [Fact]
    public void ACaseThatIsASubtypeOfAnother_IsRefusedAtTheDeclaration()
    {
        var error = Assert.Single(Errors("""
            module Test.Tagged

            trait Totalled {
              Number: Integer
            }

            shape Card : Totalled {
              Number: Integer
            }

            union Pay(Card, Totalled)

            pure CardFirst(p: Pay): Integer {
              return match p {
                Card c => 1
                Totalled t => 2
              };
            }

            pure HeldAsATotal(t: Totalled): Integer
              verify "cardfirst" { (Card { Number: 3 }) == 2 }
            {
              return CardFirst(t);
            }
            """), d => d.Code != DiagnosticCodes.MissingHappyPathVerification);

        Assert.Equal(DiagnosticCodes.UnionCaseOverlap, error.Code);
        Assert.Equal((11, 17), (error.Location.Line, error.Location.Column));
        Assert.Contains("`Card` declares the trait `Totalled`", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A list of a shape beside a list of its trait (#1241, review S3, D8b):
    /// a container is invariant on the host (<c>TrulicList&lt;T&gt;</c> is a
    /// struct), so neither list is the other, the union is legal, and the
    /// held value's type tells the two cases apart.
    /// </summary>
    [Fact]
    public void ListsOfAShapeAndOfItsTrait_AreToldApartByTheHeldValue()
    {
        var rows = RunClean("""
            module Test.Hand

            trait Totalled {
              Number: Integer
            }

            shape Card : Totalled {
              Number: Integer
            }

            union Hand(List<Card>, List<Totalled>)

            pure Kind(h: Hand): Integer {
              return match h {
                List<Totalled> ts => 2
                List<Card> cs => 1
              };
            }

            pure OfCards(cards: List<Card>): Integer
              verify "cards" { ([Card { Number: 3 }]) == 1 }
            {
              return Kind(cards);
            }
            """);

        Assert.Equal(["cards: Pass"], rows);
    }

    /// <summary>
    /// A union with type cases declares a <c>transitions</c> block like any
    /// union (#744, #1241 D8; review S1): its entries and its rows run on the
    /// host, on the union's own block and on a shape field it types, through
    /// a guarded arrow (#1253) and a fallthrough, and a value held by a type
    /// case is a state no arrow leaves, so it is <c>NotAllowed</c>. A type
    /// case is a state like any (#744 D8), so an arrow enters it with a value
    /// of its type (<c>Park</c>, <c>Hold</c>); one nothing entered would be
    /// unreachable (TRULIC2021).
    /// </summary>
    [Fact]
    public void AUnionWithTypeCases_RunsItsTransitions()
    {
        var rows = RunClean("""
            module Test.Posts

            shape Card {
              Number: Integer
            }

            union Post(Card) {
              Draft
              Published

              transitions {
                Write: init => Draft
                Publish(n: Integer) {
                  Draft => Published when n > 0
                  Draft => Draft
                }
                Park(c: Card): Draft => c

                verify "publish" {
                  Publish(Draft, 1) == Published
                  Publish(Draft, 0) == Draft
                  Publish(Published, 1) rejects NotAllowed
                  Publish(Card { Number: 3 }, 1) rejects NotAllowed
                  Park(Draft, Card { Number: 3 }) == Card { Number: 3 }
                }
              }
            }

            union Stage(Card) {
              Draft
              Published
            }

            shape Page {
              Title: String
              State: Stage

              transitions on State {
                Release: Draft => Published
                Hold(c: Card): Draft => c

                verify "release" {
                  Release(Page { Title: "a", State: Draft }) == Page { Title: "a", State: Published }
                }
                verify "hold" {
                  Hold(Page { Title: "a", State: Draft }, Card { Number: 3 }) == Page { Title: "a", State: Card { Number: 3 } }
                }
              }
            }
            """);

        Assert.Equal(["Case1: Pass", "Case2: Pass", "Case3: Pass", "Case4: Pass", "Case5: Pass", "release: Pass", "hold: Pass"], rows);
    }

    private static readonly JsonSerializerOptions Unescaped =
        new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The generic unions of the cells below: a list, a map and an
    /// option over <c>T</c> beside a shape, and a nested list over <c>T</c>.</summary>
    private const string Generic = """
        shape Card {
          Number: Integer
        }

        union Loaded<T>(List<T>, Map<String, T>, Option<T>, Card)

        union Nested<T>(List<List<T>>, Card)
        """;

    /// <summary>
    /// A generic union's container case at an instantiation (#1241, D8):
    /// <c>[n, n]</c> fills the <c>List&lt;T&gt;</c> case of a
    /// <c>Loaded&lt;Integer&gt;</c>, and the arm <c>List&lt;Integer&gt; xs</c>
    /// matches it; the same for a map, an option and a nested list. The
    /// matches name every case and need no <c>_</c>, and nothing is reported.
    /// </summary>
    [Fact]
    public void AGenericUnionsContainerCases_AreFilledAndMatched_AtTheirInstantiation()
    {
        var rows = RunClean($$"""
            module Test.Generic

            {{Generic}}

            pure Size(l: Loaded<Integer>): Integer {
              return match l {
                List<Integer> xs => xs.length
                Map<String, Integer> m => 10
                Option<Integer> o => 20
                Card c => c.Number
              };
            }

            pure OfList(n: Integer): Integer
              verify "list" { (3) == 2 }
            {
              return Size([n, n]);
            }

            pure OfMap(n: Integer): Integer
              verify "map" { (3) == 10 }
            {
              return Size(Map { "a": n });
            }

            pure OfOption(n: Integer): Integer
              verify "option" { (3) == 20 }
            {
              return Size(Some(n));
            }

            pure OfCard(n: Integer): Integer
              verify "card" { (7) == 7 }
            {
              return Size(Card { Number: n });
            }

            pure Depth(x: Nested<Integer>): Integer {
              return match x {
                List<List<Integer>> xss => xss.length
                Card c => 0
              };
            }

            pure OfNested(n: Integer): Integer
              verify "nested" { (3) == 2 }
            {
              return Depth([[n], [n, n]]);
            }
            """);

        Assert.Equal(["list: Pass", "map: Pass", "option: Pass", "card: Pass", "nested: Pass"], rows);
    }

    /// <summary>
    /// A generic union's value in the wire form (#1241, D8): a
    /// <c>Loaded&lt;Integer&gt;</c> and a <c>Nested&lt;Integer&gt;</c> held by a
    /// union that is no generic, so <c>JsonSerializer</c> reads and writes
    /// them. A generic case is tagged as the union declares it,
    /// <c>List&lt;T&gt;</c>, at every instantiation.
    /// </summary>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void AGenericUnionsValue_RoundTripsThroughTheTaggedWireForm(string host)
    {
        var holder = CompileOn($$"""
            module Test.Generic

            {{Generic}}

            union Holder(Loaded<Integer>, Nested<Integer>)
            """, CSharpHostAxis.Named(host)).Assembly.GetType("Test.Generic.Holder")
            ?? throw new InvalidOperationException("Holder not emitted");

        foreach (var json in new[]
        {
            """{"case":"Loaded<Integer>","value":{"case":"List<T>","value":[1,2]}}""",
            """{"case":"Loaded<Integer>","value":{"case":"Map<String, T>","value":{"a":3}}}""",
            """{"case":"Loaded<Integer>","value":{"case":"Option<T>","value":4}}""",
            """{"case":"Loaded<Integer>","value":{"case":"Option<T>","value":null}}""",
            """{"case":"Loaded<Integer>","value":{"case":"Card","value":{"Number":5}}}""",
            """{"case":"Nested<Integer>","value":{"case":"List<List<T>>","value":[[1],[2,3]]}}""",
        })
        {
            // The default encoder escapes `<` and `>` (`\u003C`); the text
            // is compared unescaped, and the escaped text reads back the same.
            var read = JsonSerializer.Deserialize(json, holder);
            Assert.Equal(json, JsonSerializer.Serialize(read, holder, Unescaped));
            Assert.Equal(read, JsonSerializer.Deserialize(JsonSerializer.Serialize(read, holder), holder));
        }
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"case":"Loaded<Integer>","value":{"case":"List<Integer>","value":[1]}}""", holder));
    }

    [Fact]
    public void BranchesOfTwoCases_JoinAtTheUnion_AndRunThere()
    {
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Test.Pay

            {{Pay}}

            pure Pick(flag: Boolean, n: Integer): Integer
              verify "a card" { (true, 3) == 3 }
              verify "an invoice" { (false, 3) == 4 }
            {
              let p = if (flag) { Card { Number: n } } else { Invoice { Total: n + 1 } };
              return match p {
                Card c => c.Number
                Invoice i => i.Total
                Cash(amount) => amount
              };
            }
            """], withActual: true);

        Assert.Equal(["card: Pass", "invoice: Pass"], rows);
    }

    /// <summary>The hosts a cell that builds the code runs on: C# 14, and
    /// C# 15 on <c>net10.0</c>, which this process can load.</summary>
    public static TheoryData<string> Hosts() =>
        new(CSharpHostAxis.Net10CSharp14.Name, CSharpHostAxis.Net10CSharp15.Name);

    /// <summary>
    /// The cases on each host (#1241, D7, D8): a literal and an alias value
    /// fill their own cases, a case is matched, guarded and destructured, an
    /// inline case is built by its factory, a container case is matched by
    /// its spelling, branches join at the union, and a generic union's case
    /// is matched through its instantiation.
    /// </summary>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void TheCases_RunTheSame_OnEachHost(string host)
    {
        var cell = CSharpHostAxis.Named(host);
        var (assembly, emitted) = CompileOn($$"""
            module Test.Cases

            type Email: String

            union Mail(Email, String)

            {{Pay}}

            union Amount(Integer, List<Integer>)

            union Loaded<T>(List<T>, Card)

            pure Kind(m: Mail): Integer {
              return match m {
                Email e => 1
                String s => 2
              };
            }

            pure FromEmail(e: Email): Integer {
              return Kind(e);
            }

            pure FromText(s: String): Integer {
              return Kind(s);
            }

            pure Paid(p: Pay): Integer {
              return match p {
                Card c when c.Number > 100 => 0
                Card c => c.Number
                Invoice { Total: t } => t
                Cash(amount) => amount
              };
            }

            pure OfCard(n: Integer): Integer {
              return Paid(Pay.Card(Card { Number: n }));
            }

            pure OfInvoice(n: Integer): Integer {
              let p: Pay = Invoice { Total: n };
              return Paid(p);
            }

            pure OfCash(n: Integer): Integer {
              return Paid(Cash(n));
            }

            pure Size(a: Amount): Integer {
              return match a {
                Integer n => n
                List<Integer> xs => xs.length
              };
            }

            pure OfOne(n: Integer): Integer {
              return Size(n);
            }

            pure OfMany(n: Integer): Integer {
              return Size([n, n, n]);
            }

            pure Pick(flag: Boolean, n: Integer): Integer {
              let p = if (flag) { Card { Number: n } } else { Invoice { Total: n + 1 } };
              return match p {
                Card c => c.Number
                Invoice i => i.Total
                Cash(amount) => amount
              };
            }

            pure Loads(l: Loaded<Integer>): Integer {
              return match l {
                Card c => c.Number
                List<Integer> xs => xs.length
              };
            }

            pure OfLoaded(n: Integer): Integer {
              return Loads(Card { Number: n }) + Loads([n, n]);
            }
            """, cell);

        var declared = emitted.Single(file => file.HintName == "Pay.g.cs").SourceText;
        Assert.Contains(cell.Expected.UnionTypes
            ? "public union Pay(Card, Invoice, Pay.Variants.Cash)"
            : "public readonly struct Pay", declared, StringComparison.Ordinal);
        var functions = assembly.GetType("Test.Cases.CasesFunctions") ?? throw new InvalidOperationException("no functions");
        long Call(string name, params object[] args) => (long)functions.GetMethod(name)!.Invoke(null, args)!;

        Assert.Equal(1L, Call("FromEmail", Activator.CreateInstance(assembly.GetType("Test.Cases.Email")!, "a@b")!));
        Assert.Equal(2L, Call("FromText", "a@b"));
        Assert.Equal(3L, Call("OfCard", 3L));
        Assert.Equal(0L, Call("OfCard", 300L));
        Assert.Equal(40L, Call("OfInvoice", 40L));
        Assert.Equal(5L, Call("OfCash", 5L));
        Assert.Equal(7L, Call("OfOne", 7L));
        Assert.Equal(3L, Call("OfMany", 9L));
        Assert.Equal(3L, Call("Pick", true, 3L));
        Assert.Equal(4L, Call("Pick", false, 3L));
        Assert.Equal(6L, Call("OfLoaded", 4L));
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void TheValue_RoundTripsThroughTheTaggedWireForm(string host)
    {
        var cell = CSharpHostAxis.Named(host);
        var assembly = CompileOn($$"""
            module Test.Wire

            {{Pay}}
            """, cell).Assembly;
        var pay = assembly.GetType("Test.Wire.Pay")!;

        foreach (var (input, json) in new (Dictionary<string, object?> Input, string Json)[]
        {
            (new() { ["case"] = "Card", ["value"] = new Dictionary<string, object?> { ["Number"] = 5L } },
                """{"case":"Card","value":{"Number":5}}"""),
            (new() { ["case"] = "Invoice", ["value"] = new Dictionary<string, object?> { ["Total"] = 9L } },
                """{"case":"Invoice","value":{"Total":9}}"""),
            (new() { ["case"] = "Cash", ["value"] = new Dictionary<string, object?> { ["Amount"] = 3L } },
                """{"case":"Cash","value":{"Amount":3}}"""),
        })
        {
            var parsed = Parse(pay, input);
            Assert.Equal(json, JsonSerializer.Serialize(parsed, pay));
            var read = JsonSerializer.Deserialize(json, pay);
            Assert.Equal(parsed, read);
        }

        // A case's value is written in the form its parser reads (review S1):
        // an alias as its base, an inline union tagged with `$type`, a nested
        // union with type cases tagged with `case`, a shape through its
        // fields, each recursively.
        var mail = CompileOn($$"""
            module Test.Mail

            type Email: String

            shape Stamp {
              At: Instant
              Took: Duration
              Tags: List<Email>
              Note: Option<String>
            }

            union Shade {
              Light
              Dark(Level: Integer)
            }

            {{Pay}}

            union Mail(Email, String, Shade, Pay, Stamp) {
              Bounced(Reason: Email, Was: Option<Shade>)
            }
            """, cell).Assembly.GetType("Test.Mail.Mail") ?? throw new InvalidOperationException("Mail not emitted");

        foreach (var json in new[]
        {
            """{"case":"Email","value":"a@b"}""",
            """{"case":"String","value":"a@b"}""",
            """{"case":"Shade","value":{"$type":"Dark","Level":2}}""",
            """{"case":"Shade","value":{"$type":"Light"}}""",
            """{"case":"Pay","value":{"case":"Card","value":{"Number":5}}}""",
            """{"case":"Pay","value":{"case":"Cash","value":{"Amount":3}}}""",
            """{"case":"Stamp","value":{"At":"2024-05-01T10:00:00Z","Took":"00:00:05","Tags":["a@b"],"Note":null}}""",
            """{"case":"Bounced","value":{"Reason":"a@b","Was":{"$type":"Light"}}}""",
            """{"case":"Bounced","value":{"Reason":"a@b","Was":null}}""",
        })
        {
            var read = JsonSerializer.Deserialize(json, mail);
            Assert.Equal(json, JsonSerializer.Serialize(read, mail));
        }

        // The scalars the writer spells by hand (review recheck, nit 1): a
        // Uuid, a Date, a Time with and without a fraction, and Bytes as
        // base64, each back to the same text.
        var raw = CompileOn("""
            module Test.Raw

            union Raw(Uuid, Date, Time, Bytes)
            """, cell).Assembly.GetType("Test.Raw.Raw") ?? throw new InvalidOperationException("Raw not emitted");

        foreach (var json in new[]
        {
            """{"case":"Uuid","value":"0f8fad5b-d9cb-469f-a165-70867728950e"}""",
            """{"case":"Date","value":"2024-05-01"}""",
            """{"case":"Time","value":"10:30:00"}""",
            """{"case":"Time","value":"10:30:00.25"}""",
            """{"case":"Bytes","value":"AQID"}""",
        })
        {
            var read = JsonSerializer.Deserialize(json, raw);
            Assert.Equal(json, JsonSerializer.Serialize(read, raw));
        }
    }

    /// <summary>
    /// Every kind of value a case can hold is written in the form its parser
    /// reads, and reads back to the same text (#1241, D8): each scalar, an
    /// enum by its wire string, an alias by its base, a shape and an entity
    /// through their fields, a list of options, and a map keyed by each kind
    /// of key (a number, a Boolean, a scalar string, an alias). A
    /// text the parser refuses is a parse error, not a value.
    /// </summary>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void EveryKindOfValue_RoundTripsThroughTheTaggedWireForm(string host)
    {
        var value = CompileOn("""
            module Test.Kinds

            type Code: String
            type Count: Integer

            enum Tier {
              Gold
              Silver as "silver_tier"
            }

            shape Box {
              Id: Uuid
              At: LocalDateTime
              When: Instant
              Price: Decimal
              Ok: Boolean
              Tier: Tier
              Took: Duration
              Count: Count
              Tiers: List<Option<Tier>>
            }

            entity Account {
              Id: Uuid
              Code: Code
            }

            shape Keys {
              ByInteger: Map<Integer, String>
              ByDecimal: Map<Decimal, String>
              ByBoolean: Map<Boolean, String>
              ByUuid: Map<Uuid, String>
              ByDate: Map<Date, String>
              ByTime: Map<Time, String>
              ByCode: Map<Code, String>
              ByCount: Map<Count, Integer>
            }

            union Held(Integer, Decimal, Boolean, LocalDateTime, Instant, Duration, Tier, Count, Box, Account, Keys)
            """, CSharpHostAxis.Named(host)).Assembly.GetType("Test.Kinds.Held", throwOnError: true)!;

        foreach (var json in new[]
        {
            """{"case":"Integer","value":7}""",
            """{"case":"Decimal","value":2.5}""",
            """{"case":"Boolean","value":true}""",
            """{"case":"LocalDateTime","value":"2024-05-01T10:30:00"}""",
            """{"case":"Instant","value":"2024-05-01T10:30:00Z"}""",
            """{"case":"Duration","value":"1.02:03:04"}""",
            """{"case":"Tier","value":"silver_tier"}""",
            """{"case":"Count","value":3}""",
            """{"case":"Box","value":{"Id":"0f8fad5b-d9cb-469f-a165-70867728950e","At":"2024-05-01T10:30:00","When":"2024-05-01T10:30:00.5Z","Price":9.75,"Ok":false,"Tier":"Gold","Took":"00:00:05","Count":2,"Tiers":["Gold",null,"silver_tier"]}}""",
            """{"case":"Account","value":{"Id":"0f8fad5b-d9cb-469f-a165-70867728950e","Code":"a-1"}}""",
            """{"case":"Keys","value":{"ByInteger":{"1":"a","20":"b"},"ByDecimal":{"1.5":"c"},"ByBoolean":{"false":"n","true":"y"},"ByUuid":{"0f8fad5b-d9cb-469f-a165-70867728950e":"d"},"ByDate":{"2024-05-01":"e"},"ByTime":{"10:30:00":"f"},"ByCode":{"k":"h"},"ByCount":{"4":5}}}""",
        })
        {
            var read = JsonSerializer.Deserialize(json, value);
            Assert.Equal(json, JsonSerializer.Serialize(read, value));
        }

        var refused = ParseErrors(value, new Dictionary<string, object?> { ["case"] = "Tier", ["value"] = "Bronze" });
        Assert.Equal("UnknownEnumValue at \"value\"", Assert.Single(refused));
    }

    /// <summary>
    /// A map keyed by a shape or a union (each orders, so each is a key)
    /// writes each key as the JSON text of the key's own form, and its parser
    /// reads that text back (#1241): a shape through its fields, an inline
    /// union tagged with <c>$type</c>, a union with type cases tagged with
    /// <c>case</c>, an alias over a shape as its base. The shape's own
    /// <c>Parse</c> reads the same keys, and a key whose text is no such
    /// value is <c>InvalidFormat</c> at that key.
    /// </summary>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void AShapeOrUnionMapKey_RoundTripsAsTheJsonTextOfItsForm(string host)
    {
        var assembly = CompileOn("""
            module Test.Keyed

            shape Point {
              X: Integer
              Y: Integer
            }

            type Spot: Point

            union Dir {
              North
              Ahead(Steps: Integer)
            }

            union Place(Point, String)

            shape Keys {
              ByPoint: Map<Point, String>
              ByDir: Map<Dir, String>
              ByPlace: Map<Place, Integer>
              BySpot: Map<Spot, Boolean>
            }

            union Held(Keys, Integer)
            """, CSharpHostAxis.Named(host)).Assembly;
        var held = assembly.GetType("Test.Keyed.Held", throwOnError: true)!;
        const string json = """{"case":"Keys","value":{"ByPoint":{"{\u0022X\u0022:1,\u0022Y\u0022:2}":"a"},"ByDir":{"{\u0022$type\u0022:\u0022North\u0022}":"n","{\u0022$type\u0022:\u0022Ahead\u0022,\u0022Steps\u0022:3}":"s"},"ByPlace":{"{\u0022case\u0022:\u0022Point\u0022,\u0022value\u0022:{\u0022X\u0022:0,\u0022Y\u0022:5}}":7,"{\u0022case\u0022:\u0022String\u0022,\u0022value\u0022:\u0022k\u0022}":8},"BySpot":{"{\u0022X\u0022:4,\u0022Y\u0022:4}":true}}}""";

        var read = JsonSerializer.Deserialize(json, held);
        Assert.Equal(json, JsonSerializer.Serialize(read, held));

        var keys = assembly.GetType("Test.Keyed.Keys", throwOnError: true)!;
        var parse = keys.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!;
        var parsed = parse.Invoke(null, [new Dictionary<string, object?>
        {
            ["ByPoint"] = new Dictionary<string, object?> { ["{\"X\":1,\"Y\":2}"] = "a" },
            ["ByDir"] = new Dictionary<string, object?> { ["{\"$type\":\"North\"}"] = "n" },
            ["ByPlace"] = new Dictionary<string, object?>(),
            ["BySpot"] = new Dictionary<string, object?>(),
        }])!;
        Assert.True((bool)parsed.GetType().GetProperty("IsSuccess")!.GetValue(parsed)!);
        var value = Held(parsed);
        foreach (var map in new[] { "ByPoint", "ByDir" })
            Assert.Single(((IEnumerable)keys.GetProperty(map)!.GetValue(value)!).Cast<object>());

        var refused = ParseErrors(keys, new Dictionary<string, object?>
        {
            ["ByPoint"] = new Dictionary<string, object?> { ["Point { X = 1, Y = 2 }"] = "a" },
            ["ByDir"] = new Dictionary<string, object?>(),
            ["ByPlace"] = new Dictionary<string, object?>(),
            ["BySpot"] = new Dictionary<string, object?>(),
        });
        Assert.Equal("InvalidFormat at \"ByPoint[\"Point { X = 1, Y = 2 }\"]\"", Assert.Single(refused));
    }

    /// <summary>
    /// An optional value reads absent or null as <c>None</c> (null, absent and
    /// <c>None</c> are one, #379), whether it is an inline case's field (#1241,
    /// Codex P2) or a type case whose type is an <c>Option</c> (review S3), as
    /// the inline union's parser reads its fields; a required field stays
    /// <c>MissingRequired</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void AnOptionalFieldOrCase_ReadsAbsentOrNullAsNone(string host)
    {
        var assembly = CompileOn("""
            module Test.Wire

            union Tip(Option<Integer>, String) {
              Cash(Amount: Integer, Note: Option<String>)
            }
            """, CSharpHostAxis.Named(host)).Assembly;
        var tip = assembly.GetType("Test.Wire.Tip")!;

        foreach (var input in new Dictionary<string, object?>[]
        {
            new() { ["case"] = "Cash", ["value"] = new Dictionary<string, object?> { ["Amount"] = 3L } },
            new() { ["case"] = "Cash", ["value"] = new Dictionary<string, object?> { ["Amount"] = 3L, ["Note"] = null } },
        })
        {
            var cash = Held(Parse(tip, input));
            Assert.True(IsNone(cash.GetType().GetProperty("Note")!.GetValue(cash)!));
        }
        foreach (var input in new Dictionary<string, object?>[]
        {
            new() { ["case"] = "Option<Integer>", ["value"] = null },
            new() { ["case"] = "Option<Integer>" },
        })
            Assert.True(IsNone(Held(Parse(tip, input))));
        Assert.False(IsNone(Held(Parse(tip, new Dictionary<string, object?> { ["case"] = "Option<Integer>", ["value"] = 4L }))));

        var missing = ParseErrors(tip, new Dictionary<string, object?> { ["case"] = "Cash", ["value"] = new Dictionary<string, object?> { ["Note"] = "x" } });
        var error = Assert.Single(missing);
        Assert.Contains("MissingRequired", error, StringComparison.Ordinal);
        Assert.Contains("Amount", error, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void AnUnknownTag_IsAParseErrorThatNamesTheCases(string host)
    {
        var assembly = CompileOn($$"""
            module Test.Wire

            {{Pay}}
            """, CSharpHostAxis.Named(host)).Assembly;
        var pay = assembly.GetType("Test.Wire.Pay")!;
        var result = pay.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [new Dictionary<string, object?> { ["case"] = "Coupon", ["value"] = null }])!;

        Assert.False((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!);
        var error = Assert.Single(((IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!).Cast<object>());
        Assert.Contains("UnknownUnionTag", error.ToString(), StringComparison.Ordinal);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"case":"Coupon","value":1}""", pay));
    }

    [Theory]
    [InlineData("union Twice(Card, Card)", DiagnosticCodes.UnionCaseOverlap)]
    [InlineData("union Loaded<T>(T, Card)", DiagnosticCodes.TypeParameterUnionCase)]
    public void ADeclarationThatCannotTellItsCasesApart_IsRefused(string union, string code)
    {
        var error = Assert.Single(Errors($$"""
            module Test.Bad

            shape Card {
              Number: Integer
            }

            {{union}}
            """));
        Assert.Equal(code, error.Code);
        Assert.Equal(7, error.Location.Line);
    }

    [Fact]
    public void AValueThatConvertsToTwoCases_IsRefusedAtTheUse()
    {
        var error = Assert.Single(Errors("""
            module Test.Bad

            type Count: Integer

            type Age: Integer

            union Tally(Count, Age)

            pure F(): Integer
              verify "one" { () == 1 }
            {
              let t: Tally = 5;
              return 1;
            }
            """));
        Assert.Equal(DiagnosticCodes.AmbiguousUnionCase, error.Code);
        Assert.Equal(12, error.Location.Line);
    }

    /// <summary>
    /// Runs the rows of a program whose analysis reports nothing at all, not
    /// even a warning: a match over every case must not read as missing one
    /// (TRULIC2077), which <see cref="ListSlotElementGridTests.RunRows"/>
    /// alone would let through.
    /// </summary>
    private static List<string> RunClean(string source)
    {
        var reported = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity != DiagnosticSeverity.Info
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Severity} {d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}")
            .ToList();
        Assert.True(reported.Count == 0, "The program is not clean:\n" + string.Join("\n", reported));
        return ListSlotElementGridTests.RunRows([source], withActual: true);
    }

    private static List<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    private static IEnumerable<string> EmittedSources(string source)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        return CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config: null)
            .Select(e => e.SourceText);
    }

    private static object Parse(Type type, IReadOnlyDictionary<string, object?> input)
    {
        var result = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [input])!;
        var errors = ((IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!).Cast<object>().ToList();
        Assert.True((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!, string.Join("; ", errors));
        return result.GetType().GetProperty("Value")!.GetValue(result)!;
    }

    private static object Held(object union) =>
        union.GetType().GetProperty("Value")!.GetValue(union)!;

    private static bool IsNone(object option) =>
        (bool)option.GetType().GetProperty("IsNone")!.GetValue(option)!;

    private static List<string> ParseErrors(Type type, IReadOnlyDictionary<string, object?> input)
    {
        var result = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [input])!;
        Assert.False((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!);
        return [.. ((IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!).Cast<object>().Select(e => e.ToString()!)];
    }

    /// <summary>Builds the program's code for a host and loads it.</summary>
    private static (Assembly Assembly, List<(string HintName, string SourceText)> Emitted) CompileOn(string source, HostCell host)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis rejected the fixture:\n" + string.Join("\n", errors));
        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config: null, host: host.Host)
            .ToList();
        var compilation = CSharpCompilation.Create(
            "TypeUnion_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, host.ParseOptions, path: e.HintName)),
            host.References,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, $"The fixture did not compile on {host}");
        return (Assembly.Load(peStream.ToArray()), emitted);
    }
}
