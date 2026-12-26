using System;
using Shop.Refunds;

// One line for each argument: the number of days, a tab and the decision.
foreach (var argument in args)
{
    var days = ElapsedDays.Create(long.Parse(argument));
    var decision = days.Match(
        value => RefundsFunctions.Refund(new Request(value)).Match(approved => approved ? "approved" : "denied", error => error.GetType().Name),
        rejection => rejection.ToString()!);
    Console.WriteLine($"{argument}\t{decision}");
}
