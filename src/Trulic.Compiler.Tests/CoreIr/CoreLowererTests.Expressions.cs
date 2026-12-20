using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CoreIr;

/// <summary>The facts a C# writer of the core IR reads from each value: what a built-in member is, the alias layers a
/// value leaves, the type a literal takes from what it is compared with, what a temporal call can reject, what a
/// called function takes and answers, and the subject a verify row reads.</summary>
public sealed partial class CoreLowererTests
{
    private const string Expressions = """
        module Core.Expressions

        error Bad {
          NonPositive
        }

        union Seen {
          Noted(Text: String)
        }

        type Email: String
        type Code: String
        type Level: Rational
        type Ladder: Level

        type Amount: Decimal
          check value > 0 rejects Bad.NonPositive

        shape Order {
          Items: List<Integer>
          Mail: Email

          check Items.Length > 0 rejects Bad.NonPositive
        }

        pure Sizes(s: String, xs: List<Integer>, d: Date, e: Email, m: Map<String, Integer>, o: Order): Integer
        {
          return s.Length + xs.Length + d.Year + e.Length + m.Keys.Length + o.Items.Length + o.Mail.Length - 3

          verify "v" {
            ("ab", [1], Date("2024-01-02"), "x", Map<String, Integer> { "a": 1 }, Order { Items: [1], Mail: "m" }) == 2028
          }
        }

        pure Size(s: String): String
        {
          return match s {
            String { Length: 0 } => "empty"
            _ => "more"
          }

          verify "v" {
            ("") == "empty"
            ("ab") == "more"
          }
        }

        pure Receivers(e: Email, l: Ladder, codes: List<Code>): Boolean
        {
          return e.startsWith("a") && l.toIntegerExact() == 1 && codes.join(",") == "x"

          verify "v" { ("ab", 1, ["x"]) == true }
        }

        pure Compared(n: Decimal, d: Date): Boolean
        {
          return n > 2 && n != -1 && d == "2024-01-02"

          verify "v" { (3, Date("2024-01-02")) == true }
        }

        pure StartOfDay(local: LocalDateTime, zone: Zone): Instant
          rejects DaylightSavingFault
        {
          return local.at(zone)

          verify "once" {
            (LocalDateTime("2026-06-11T02:30"), Zone.Of("Europe/Stockholm")) == Instant("2026-06-11T00:30:00Z")
          }
          verify "skipped" {
            (LocalDateTime("2026-03-29T02:30"), Zone.Of("Europe/Stockholm"))
              rejects DaylightSavingFault.SkippedByDaylightSaving
          }
          verify "ambiguous" {
            (LocalDateTime("2026-10-25T02:30"), Zone.Of("Europe/Stockholm"))
              rejects DaylightSavingFault.AmbiguousByDaylightSaving
          }
        }

        pure AtUtc(local: LocalDateTime): Instant
        {
          return local.at(Zone.Utc)

          verify "v" { (LocalDateTime("2026-06-11T02:30")) == Instant("2026-06-11T02:30:00Z") }
        }

        contextual Sorted(names: List<String>): List<String>
          using [Collation]
        {
          return names.sort(name => name, Collation)

          verify "v" { (["b", "a"], Collation: "en") == ["a", "b"] }
        }

        contextual SortedTwice(names: List<String>): List<String>
          using [Collation]
        {
          return Sorted(Sorted(names))

          verify "v" { (["b", "a"], Collation: "en") == ["a", "b"] }
        }

        pure Positive(n: Integer): Integer
          rejects Bad
        {
          if (n <= 0) {
            reject Bad.NonPositive
          }
          return n

          verify "v" { (1) == 1 }
          verify "bad" { (0) rejects Bad.NonPositive }
        }

        pure Note(text: String): String
        {
          emit Seen.Noted(text)
          return text

          verify "v" { ("a") == "a" emits [Seen.Noted("a")] }
        }

        pure Calls(n: Integer, text: String): Integer
          rejects Bad
        {
          let noted = Note(text)
          return Positive(n)

          verify "v" { (1, "a") == 1 }
          verify "bad" { (0, "a") rejects Bad.NonPositive }
        }

        pure Widened(n: Integer): Integer
        {
          let xs = [1, 2]
          return Total(xs)

          verify "v" { (1) == 2 }
        }

        pure Total(xs: List<Decimal>): Integer
        {
          return xs.Length

          verify "v" { ([1.5]) == 1 }
        }

        pure Present(o: Option<Integer>): Integer
        {
          if (o != None) {
            return o + 1
          }
          return 0

          verify "some" { (Some(2)) == 3 }
          verify "none" { (None) == 0 }
        }

        pure Make(mail: Email): Order
        {
          return Order { Items: [1], Mail: mail }

          verify "v" { ("m") is { Items.Length == 1 && Mail.Length == 1 } }
        }
        """;

    private static CoreFunction Expression(string name) => Function(Expressions, name);

    /// <summary>A read of a member of a built-in type, such as <c>s.Length</c> or <c>d.Year</c>, is a built-in operation
    /// of the receiver, not a field read; a receiver whose type is an alias leaves its alias layers first.</summary>
    [Fact]
    public void BuiltInMemberReads_AreIntrinsicReads_OfTheReceiversBase()
    {
        var sizes = Returned(Expression("Sizes"));

        Assert.Equal(
            "(((((((s#0.!Length + xs#1.!Length) + d#2.!Year) + convert(e#3 -> String).!Length) + m#4.!Keys.!Length)"
            + " + o#5.Items.!Length) + convert(o#5.Mail -> String).!Length) - 3)",
            CoreText.Of(sizes));
        var reads = CoreWalk.DescendantsAndSelf(sizes).OfType<CoreIntrinsicCall>().ToList();
        Assert.All(reads, read => Assert.Equal(CoreCallForm.Property, read.Form));
        Assert.Equal(
            ["Length:String", "Length:List<Integer>", "Year:Date", "Length:String", "Length:List<String>", "Keys:Map<String, Integer>",
             "Length:List<Integer>", "Length:String"],
            reads.OrderBy(read => read.Origin.Location.Column).ThenByDescending(read => read.Name.Length)
                .Select(read => $"{read.Name}:{read.Owner?.Name.Format()}"));
        Assert.Equal(new BoundConversionKind.ToBase(1), CoreWalk.DescendantsAndSelf(sizes).OfType<CoreConversion>().First().Conversion);
        Assert.True(reads.Single(read => read.Name == "Year").IsTemporal);

        var size = Assert.IsType<CoreDecision>(Returned(Expression("Size")));
        Assert.Equal("match#1.!Length == 0", CoreText.Of(size.Branches[0].Test));
    }

    /// <summary>A check of a record reads a field through the value being checked, typed as the field.</summary>
    [Fact]
    public void RecordCheck_ReadsATypedField_BeforeItsBuiltInMember()
    {
        var check = Assert.Single(Declaration<CoreShape>(Lower(Expressions), "Order").Checks);

        Assert.Equal("check (self.Items.!Length > 0) else Bad.NonPositive", CoreText.Of(check));
        var field = Assert.Single(CoreWalk.DescendantsAndSelf(check).OfType<CoreMember>());
        Assert.Equal("List<Integer>", field.Type?.Name.Format());
    }

    /// <summary>The receiver of a built-in call leaves the alias layers its type adds, and a list of aliased text leaves
    /// the alias of each element.</summary>
    [Fact]
    public void IntrinsicCallReceivers_LeaveTheirAliasLayers()
    {
        var receivers = Returned(Expression("Receivers"));

        Assert.Equal(
            "((!startsWith(convert(e#0 -> String), a) && (!toIntegerExact(convert(l#1 -> Rational)) == 1)) "
            + "&& (!join(convert(codes#2 -> List<String>), ,) == x))",
            CoreText.Of(receivers));
        Assert.Equal(
            [new BoundConversionKind.ToBase(1), new BoundConversionKind.ToBase(2), (BoundConversionKind)new BoundConversionKind.Contents()],
            CoreWalk.DescendantsAndSelf(receivers).OfType<CoreConversion>().Select(conversion => conversion.Conversion));
    }

    /// <summary>A literal compared with a value of another built-in type takes that type, as a number widens or a
    /// date is spelled as text.</summary>
    [Fact]
    public void ComparedLiterals_TakeTheTypeOfTheOtherOperand()
    {
        var compared = Returned(Expression("Compared"));

        Assert.Equal(
            ["2:Decimal", "1:Decimal", "2024-01-02:Date"],
            CoreWalk.DescendantsAndSelf(compared).OfType<CoreLiteral>().Select(literal => $"{literal.Value}:{literal.Type?.Name.Format()}"));
        Assert.Equal("Decimal", CoreWalk.DescendantsAndSelf(compared).OfType<CoreUnary>().Single().Type?.Name.Format());

        var aliasCheck = Assert.IsType<CoreBinary>(Assert.Single(Declaration<CoreTypeAlias>(Lower(Expressions), "Amount").Checks).Condition);
        Assert.Equal("Decimal", Assert.IsType<CoreLiteral>(aliasCheck.Right).Type?.Name.Format());
    }

    /// <summary>A temporal call that can reject says so: it rejects through the caller's channel, a <c>match</c> over
    /// it takes the rejection, and an argument that rules the rejection out leaves the call total.</summary>
    [Fact]
    public void TemporalCalls_SayWhatTheyReject_AndWhoTakesIt()
    {
        var propagated = Assert.IsType<CoreIntrinsicCall>(Returned(Expression("StartOfDay")));
        Assert.Equal("!at(local#0, zone#1) rejects DaylightSavingFault/RejectsToCaller", CoreText.Of(propagated));

        var total = Assert.IsType<CoreIntrinsicCall>(Returned(Expression("AtUtc")));
        Assert.Equal("!at(local#0, Intrinsic:Utc) rejects DaylightSavingFault/None", CoreText.Of(total));

        var handled = Assert.Single(CoreWalk.DescendantsAndSelf(Lower("""
            module Core.Civil

            pure Seen(at: LocalDateTime): Instant
            {
              return match at.at(Zone.Of("Europe/Stockholm")) {
                SkippedByDaylightSaving => Instant("1999-01-01T00:00:00Z")
                AmbiguousByDaylightSaving => Instant("1999-01-01T00:00:00Z")
                v => v
              }

              verify "answers" {
                (LocalDateTime("2026-01-15T10:00:00")) == Instant("2026-01-15T09:00:00Z")
              }
            }
            """)).OfType<CoreIntrinsicCall>().Where(call => call.Name == "at"));
        Assert.Equal(new CoreIntrinsicRejection("DaylightSavingFault", CoreCheckFailure.Handled), handled.Rejection);

        Assert.Null(Assert.IsType<CoreIntrinsicCall>(Returned(Function(Decisions, "Prefixed"))).Rejection);
    }

    /// <summary>A call of a declared function carries what the function takes and answers: the capabilities passed on,
    /// the error it rejects with, and whether it emits.</summary>
    [Fact]
    public void Calls_CarryTheCalleesCapabilities_Rejection_AndEmission()
    {
        var twice = Assert.IsType<CoreCall>(Returned(Expression("SortedTwice")));
        Assert.Equal(new CoreCallee(FunctionKind.Contextual, ["Collation"], [], [], Emits: false), twice.Callee);
        Assert.Equal(twice.Callee, Assert.IsType<CoreCall>(twice.Arguments[0]).Callee);

        var calls = Expression("Calls").Body!.Block;
        var noted = Assert.IsType<CoreCall>(Assert.IsType<CoreLet>(calls.Statements[0]).Value);
        Assert.Equal(new CoreCallee(FunctionKind.Pure, [], [], [], Emits: true), noted.Callee);
        var positive = Assert.IsType<CoreCall>(Assert.IsType<CoreReturn>(calls.Statements[1]).Value);
        Assert.Equal(["Bad"], positive.Callee!.Rejects.Select(type => type.Name.Format()));
        Assert.Equal(["Bad.NonPositive"], positive.Callee.Kinds.ToArray());
        Assert.False(positive.Callee!.Emits);
    }

    /// <summary>A container that fills a slot whose element type is wider holds its values at the slot's types.</summary>
    [Fact]
    public void ContainerInAWiderSlot_ConvertsItsContents()
    {
        var call = Assert.IsType<CoreCall>(Returned(Expression("Widened")));

        Assert.Equal("Total(convert(xs#1 -> List<Decimal>))", CoreText.Of(call));
        var held = Assert.IsType<CoreConversion>(Assert.Single(call.Arguments));
        Assert.Equal(new BoundConversionKind.Contents(), held.Conversion);
        Assert.Equal("List<Integer>", held.Operand.Type?.Name.Format());
    }

    /// <summary>A stored container that lands in a checked alias over a wider container holds its values at the
    /// alias's element type before it lands: the conversion converts the contents, then the landing checks the
    /// alias.</summary>
    [Theory]
    [InlineData("ListIntoAlias", "List<Integer>", "List<Decimal>")]
    [InlineData("OptionIntoAlias", "Option<Integer>", "Option<Decimal>")]
    [InlineData("ArgumentIntoAlias", "List<Integer>", "List<Decimal>")]
    public void StoredContainerIntoAWiderCheckedAlias_ConvertsItsContents_BeforeItLands(string function, string from, string to)
    {
        var returned = Returned(Function(WiderAlias, function));

        var contents = Assert.Single(CoreWalk.DescendantsAndSelf(returned).OfType<CoreConversion>(), each => each.Conversion is BoundConversionKind.Contents);
        Assert.Equal(from, contents.Operand.Type?.Name.Format());
        Assert.Equal(to, contents.Type?.Name.Format());
        Assert.Contains(CoreWalk.DescendantsAndSelf(returned).OfType<CoreLanding>(), landing => landing.Aliases.Any(alias => alias.Alias.EndsWith("Decimals", StringComparison.Ordinal)));
    }

    private const string WiderAlias = """
        module Probe.WiderAlias

        shape Holder {
          Items: List<Integer>
          Maybe: Option<Integer>
          example One { Items: [1], Maybe: Some(1) }
        }

        type Decimals: List<Decimal>
          check value.contains(1.0) rejects MissingOne("must contain one")

        type MaybeDecimals: Option<Decimal>
          check value == Some(1.0) rejects Missing("must hold one")

        pure ListIntoAlias(holder: Holder): Decimals
        {
          return holder.Items

          verify "lands" { (Holder.One) == [1.0] }
        }

        pure OptionIntoAlias(holder: Holder): MaybeDecimals
        {
          return holder.Maybe

          verify "lands" { (Holder.One) == Some(1.0) }
        }

        pure Count(items: Decimals): Integer
        {
          return items.Length

          verify "counts" { ([1.0]) == 1 }
        }

        pure ArgumentIntoAlias(holder: Holder): Integer
        {
          return Count(holder.Items)

          verify "counts" { (Holder.One) == 1 }
        }
        """;

    /// <summary>An option a presence test narrows is read through the value it holds.</summary>
    [Fact]
    public void NarrowedOption_IsReadThroughTheValueItHolds()
    {
        var present = Expression("Present").Body!.Block;
        var then = Assert.IsType<CoreIf>(present.Statements[0]).Then;

        Assert.Equal("return (o#0.value + 1);", CoreText.Of(Assert.Single(then.Statements)));
        var read = Assert.Single(CoreWalk.DescendantsAndSelf(then).OfType<CoreOptionValue>());
        Assert.Equal(("Integer", "Option<Integer>"), (read.Type?.Name.Format(), read.Option.Type?.Name.Format()));
    }

    /// <summary>A row's subject is typed as what the function answers, and the row lists every slot it fills in
    /// declaration order, a capability slot included.</summary>
    [Fact]
    public void VerifyRows_TypeTheirSubject_AndListTheirSlotsInDeclarationOrder()
    {
        var row = Expression("Make").Verify.Single().Rows.Single();
        var subjects = CoreWalk.DescendantsAndSelf(row).OfType<CoreIt>().ToList();
        Assert.NotEmpty(subjects);
        Assert.All(subjects, subject => Assert.Equal("Order", subject.Type?.Name.Format()));
        Assert.DoesNotContain(CoreWalk.DescendantsAndSelf(row).OfType<CoreMember>(), member => member.Type is null);

        var sorted = Expression("Sorted").Verify.Single().Rows.Single();
        Assert.Equal(
            ["names:Parameter", "Collation:Capability"],
            sorted.Slots.Select(slot => $"{slot.Name}:{slot.Kind}"));
    }
}
