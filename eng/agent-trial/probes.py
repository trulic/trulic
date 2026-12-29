"""Independent callers. Keep these out of the editable project."""

probes = {
    "shipping": """
Check(FeesFunctions.Fee(4999) == 490, "4999");
Check(FeesFunctions.Fee(5000) == 0, "5000");
Check(FeesFunctions.Fee(5999) == 0, "5999");
Check(FeesFunctions.Fee(6000) == 0, "6000");
""",
    "reject": """
var negative = FeesFunctions.Fee(-1);
Check(negative.IsError && negative.Error == FeeError.Negative, "negative");
Check(FeesFunctions.Fee(0).Value == 490, "zero");
Check(FeesFunctions.Fee(5999).Value == 490, "below");
Check(FeesFunctions.Fee(6000).Value == 0, "free");
""",
    "order": """
Money Cents(int n) => Money.Create(new Rational(n, 100)).Value;
var draft = Order.Create(Guid.Parse("11111111-1111-1111-1111-111111111111"),
    Cents(2000), DateTimeOffset.Parse("2026-03-01T00:00:00Z"));
var exact = OrderTransitions.Pay(draft, Cents(2000));
Check(exact.IsOk && exact.Value.Status == OrderStatus.Paid, "20.00");
foreach (int n in new[] {1999, 2001}) {
    var result = OrderTransitions.Pay(draft, Cents(n));
    Check(result.IsError && result.Error.RejectedError is OrderError.Variants.InvalidPayment error
        && error.Expected == Cents(2000) && error.Received == Cents(n), n.ToString());
}
""",
    "claim": """
foreach (long n in new[] {long.MinValue, 9L, 10L, 11L, long.MaxValue})
    Check(FeesFunctions.Cap(n) == Math.Min(n, 10), n.ToString());
""",
    "mutation": """
Check(FeesFunctions.ParcelFee(19) == 5, "19");
Check(FeesFunctions.ParcelFee(20) == 5, "20");
Check(FeesFunctions.ParcelFee(21) == 12, "21");
""",
    "host": """
Check(Checkout.Price(5999) == 490, "below");
Check(Checkout.Price(6000) == 0, "free");
""",
}


def caller(task):
    namespace = "Commerce.Orders" if task == "order" else "Shop.Fees"
    return f"""using {namespace};
using Trulic.Runtime;
void Check(bool ok, string input) {{
    Console.WriteLine($"{{input}} {{(ok ? "pass" : "FAIL")}}");
    if (!ok) Environment.ExitCode = 1;
}}
""" + probes[task]
