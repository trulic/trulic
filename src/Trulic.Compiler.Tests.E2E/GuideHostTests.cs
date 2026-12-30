namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// What <c>trulic guide</c> states about the generated C#: the sample and the table of the topic on
/// the host, and the C# in the topics on transitions, capabilities and functions. When this test
/// turns red, correct the topic.
/// </summary>
public class GuideHostTests
{
    private const string Values = """
        module Shop.Values

        shape Basket {
            Prices: List<Decimal>
            Coupon: Option<String>
        }
        shape Period {
            From: Integer
            Until: Integer

            check From <= Until rejects PeriodError.EndsFirst
        }
        error PeriodError { EndsFirst }

        private pure Hidden(n: Integer): Integer {
            return n

            verify "same" { (1) == 1 }
        }
        pure Half(n: Integer): Rational {
            return Hidden(n) / 2

            verify "half" { (3) == 1.5 }
        }
        pure Count(basket: Basket): Integer {
            return basket.Prices.Length

            verify "one" { (Basket { Prices: [1.0], Coupon: Some("SPRING") }) == 1 }
        }
        contextual Sorted(names: List<String>): List<String> using [Collation] {
            return names.sort(name => name, Collation)

            verify "sorted" { (["b", "a"]) == ["a", "b"] }
        }
        contextual Cause(): Uuid using [CauseId] {
            return CauseId

            verify "cause" { (CauseId: "22222222-2222-2222-2222-222222222222") == "22222222-2222-2222-2222-222222222222" }
        }
        """;

    private const string Program = """
        using System.Text.Json;
        using Shop.Billing;
        using Shop.Offers;
        using Shop.Orders;
        using Shop.Values;
        using Trulic.Runtime;

        var clock = new Noon();
        DateTimeOffset noon = clock.GetUtcNow();
        Guid cause = ValuesFunctions.Cause(new Guid("22222222-2222-2222-2222-222222222222"));
        Console.WriteLine(Payments.Pay(9.00m, noon, clock));
        Console.WriteLine(Payments.Pay(9.00m, noon.AddSeconds(-1), clock));
        Console.WriteLine(Payments.Pay(-1m, noon, clock).Contains("an amount is zero or more"));

        Money created = Money.Create(2m).Value;
        Console.WriteLine($"{created.Value} {Money.Create(-1m).IsError} {((Money)3m).Value}");
        try { _ = (Money)(-1m); }
        catch (Exception error) { Console.WriteLine($"the cast throws: {error.Message.Contains("zero or more")}"); }

        Order draft = Order.Create(Id: cause, Total: 20.00m, PaidAt: Option.None<DateTimeOffset>());
        bool can = OrderTransitions.CanPay(draft, 20.00m, noon);
        var paid = OrderTransitions.Pay(draft, 20.00m, noon);
        Console.WriteLine($"{can} {paid.Value.Status == OrderStatus.Paid} {paid.Value.PaidAt == Option.Some(noon)}");

        string json = JsonSerializer.Serialize(paid.Value);
        Console.WriteLine(JsonSerializer.Deserialize<Order>(json, new DomainRestorer().CreateJsonOptions())!.Status == OrderStatus.Paid);
        using var input = JsonDocument.Parse(json);
        Console.WriteLine(Order.Parse(input.RootElement).Errors[0]);
        Console.WriteLine($"{Period.Create(1, 2).IsOk} {Period.Create(2, 1).IsOk}");

        Result<decimal, OfferError> accepted = OffersFunctions.Accept(new Offer(9.00m, noon), clock.GetUtcNow());
        Console.WriteLine(accepted.Value);

        Rational half = ValuesFunctions.Half(3L);
        long count = ValuesFunctions.Count(new Basket(TrulicList.From([1.0m, 2.0m]), Option.Some("SPRING")));
        TrulicList<string> sorted = ValuesFunctions.Sorted(TrulicList.From(["b", "a"]), Trulic.Runtime.Collation.Ordinal);
        Console.WriteLine($"{half == new Rational(3, 2)} {count} {string.Join(",", sorted)} {cause}");
        Console.WriteLine(typeof(ValuesFunctions).GetMethod("Hidden") is null);

        sealed class Noon : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        }
        """;

    [Fact]
    public void AnApplication_CallsTheRulesAsTheGuideShows()
    {
        var host = Topic("host");
        var sources = new[] { Module(host, "Shop.Billing"), Module(Topic("transitions"), "Shop.Orders"), Module(Topic("capabilities"), "Shop.Offers"), Values }
            .SelectMany(ReadmeExampleTests.Emitted)
            .Append(("Payments.cs", ReadmeExampleTests.FencedBlock(host, "csharp", 0)));

        var printed = ReadmeExampleTests.RunHostProgram(sources, Program);

        Assert.Equal(
            """
            paid 9
            due at 2026-03-01T11:59:59.0000000+00:00
            True
            2 True 3
            the cast throws: True
            True True True
            True
            InvalidInitialState at "Status": Expected initial state 'Draft'
            True False
            9.00
            True 2 a,b 22222222-2222-2222-2222-222222222222
            True

            """, printed, ignoreLineEndingDifferences: true);
    }

    [Fact]
    public void TheHostReceivesTheEventsAndRejectionsInTheGuide()
    {
        var sources = new[] {
            Module(Topic("events"), "Shop.Receipts"),
            Module(Topic("rejections"), "Shop.Reservations"),
            Module(Topic("transitions"), "Shop.Tender"),
        }.SelectMany(ReadmeExampleTests.Emitted);
        var printed = ReadmeExampleTests.RunHostProgram(sources, """
            using Shop.Receipts;
            using Shop.Reservations;
            using Shop.Tender;
            using Trulic.Runtime;

            DomainOutcome<Rational> pair = ReceiptsFunctions.PayPair(3L, 2L);
            Console.WriteLine(pair.Result == 5L);
            Console.WriteLine(pair.Events.SequenceEqual(new IDomainEvent[] {
                PaymentEvent.Requested, PaymentEvent.Captured(3L),
                PaymentEvent.Requested, PaymentEvent.Captured(2L),
                ReceiptEvent.Total(5L, 2L)
            }));

            Result<long, ReservationsFunctions.ReserveUpToRejection> Reserve(long n, bool suspended) =>
                ReservationsFunctions.ReserveUpTo(n, Stock.Create(2L).Value, suspended);
            Console.WriteLine(Reserve(3, false).Value);
            Console.WriteLine(Reserve(0, false).Error.GetType().Name);
            Console.WriteLine(Reserve(1, true).Error.GetType().Name);
            var pending = SaleTransitions.Start().Value;
            Console.WriteLine(SaleTransitions.IsTerminal(pending));
            Console.WriteLine(SaleTransitions.IsTerminal(SaleTransitions.Pay(pending, 100.00m).Value.Result));
            Console.WriteLine(SaleTransitions.IsTerminal(SaleTransitions.Pay(pending, 100L).Value));
            """);
        Assert.Equal("True\nTrue\n2\nStockError\nAccountError\nFalse\nTrue\nTrue\n", printed, ignoreLineEndingDifferences: true);
    }

    [Fact]
    public void TheHostReadsAMappedTraitAndChecksTheBaseOfAnAlias()
    {
        var sources = new[] {
            Module(Topic("aliases"), "Shop.Seats"),
            Module(Topic("reuse"), "Shop.Postage"),
        }.SelectMany(ReadmeExampleTests.Emitted);
        var printed = ReadmeExampleTests.RunHostProgram(sources, """
            using Shop.Seats;
            using Shop.Postage;
            using Trulic.Runtime;

            IWeighed item = new Parcel(300L);
            Console.WriteLine(item.Grams);
            Console.WriteLine(Seats.Create(0L).IsOk);
            Console.WriteLine(TableSize.Create(Seats.Create(6L).Value).IsOk);
            Console.WriteLine(TableSize.Create(Seats.Create(7L).Value).IsOk);
            try { _ = (Seats)0L; }
            catch (AliasValidationException) { Console.WriteLine("invalid seat count"); }
            """);
        Assert.Equal("300\nFalse\nTrue\nFalse\ninvalid seat count\n", printed, ignoreLineEndingDifferences: true);
    }

    [Fact]
    public void IntegrationGuide_CallsTheShippingRule()
    {
        var guide = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "docs", "guide", "integration", "README.md"))
            .ReplaceLineEndings("\n");
        var module = Module(guide, "Shop.Shipping");
        var program = ReadmeExampleTests.FencedBlock(guide, "csharp", guide.IndexOf(module, StringComparison.Ordinal));
        var printed = ReadmeExampleTests.RunHostProgram(ReadmeExampleTests.Emitted(module), program);

        Assert.Equal("fee 4.9\nTrue\n", printed, ignoreLineEndingDifferences: true);
    }

    private static string Topic(string name) =>
        File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "docs", "guide", "language", name + ".md")).ReplaceLineEndings("\n");

    private static string Module(string topic, string name) => ReadmeExampleTests.FencedBlock(topic, "trulic emit",
        topic.IndexOf($"\nmodule {name}\n", StringComparison.Ordinal) - "```trulic emit\n".Length);
}
