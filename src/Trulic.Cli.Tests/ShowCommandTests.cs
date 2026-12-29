using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class ShowCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_root, true);
    private string In(string path) => Path.Combine(_root, path);

    public ShowCommandTests() =>
        File.WriteAllText(In("trulic.json"), """{"docs":{"formats":["markdown","json"]}}""");

    private JsonNode Show(params string[] args)
    {
        var (exit, output) = CliCommandHarness.RunIn<ShowCommand>(_root, "show", [.. args, "--json"]);
        Assert.True(exit == 0, output);
        return JsonNode.Parse(output)!;
    }

    private void Compile()
    {
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 0, output);
    }

    [Fact]
    public void The_current_contract_keeps_review_inputs_apart_from_observations()
    {
        File.WriteAllText(In("terms.txt"), "Exact payment");
        File.WriteAllText(In("Orders.trulic"), """
            module Commerce.Orders
            type Money: Rational
            union Status { Draft, Paid }
            error OrderError { InvalidPayment }
            entity Order {
              Id: Integer
              Total: Money
              State: Status
              transitions on State {
                init Draft
                Pay(amount: Money): Draft => Paid
                  check amount == Total rejects OrderError.InvalidPayment [#Exact]
                verify "payment" {
                  Pay(Order.Draft, 20.00) is { State: Status.Paid }
                  Pay(Order.Draft, 20.01) rejects OrderError.InvalidPayment [#Exact]
                }
              }
              example Draft { Id: 1, Total: 20.00, State: Status.Draft }
            }
            [#Exact]: "Should we accept an overpayment?" {
              decision "Require the exact total."
              date "2026-12-29"
              reference "terms.txt"
              because "The customer agrees to that total."
            }
            """);
        const string query = "Commerce.Orders.Order.Pay";
        var files = Directory.GetFileSystemEntries(_root).Order().ToArray();
        var report = Show(query, "--review");
        Assert.Equal(files, Directory.GetFileSystemEntries(_root).Order());
        Assert.Equal("absent", (string?)report["guide"]!["state"]);
        Assert.Equal("transition Commerce.Orders.Order.Pay(amount: Money)", (string?)report["contract"]!["signature"]);
        var route = Assert.Single(report["contract"]!["routes"]!.AsArray())!;
        Assert.Equal("Draft", (string?)route["from"]);
        Assert.Equal("Paid", (string?)route["to"]);
        Assert.Equal("""[{"condition":"amount == Total","rejects":"OrderError.InvalidPayment"}]""", route["checks"]!.ToJsonString());
        Assert.Equal("""["NotAllowed when no arrow applies"]""", report["contract"]!["otherwise"]!.ToJsonString());
        Assert.Null(report["decisions"]![0]!["review"]);
        Assert.Equal("rejects OrderError.InvalidPayment", (string?)report["examples"]![1]!["expected"]);
        Assert.Null(report["examples"]![1]!["result"]);
        Compile();
        var built = Show(query, "--review");
        Assert.Equal("current", (string?)built["guide"]!["state"]);
        Assert.Equal("docs/generated/Commerce.Orders.md#/entities/Order/command/Pay", (string?)built["guide"]!["link"]);
        Assert.Equal("verified", (string?)built["examples"]![1]!["result"]);
        Assert.Equal("notApproved", (string?)built["decisions"]![0]!["expectations"]![0]!["approval"]);
        Assert.Empty(built["obligations"]!["missing"]!.AsArray());
        File.AppendAllText(In("docs/generated/Commerce.Orders.md"), "edited");
        Assert.Null(Show(query)["guide"]!["link"]);
        void Stale()
        {
            var stale = Show(query, "--review");
            Assert.Equal("stale", (string?)stale["guide"]!["state"]);
            Assert.Null(stale["guide"]!["link"]);
            Assert.Null(stale["decisions"]![0]!["review"]);
            Assert.Null(stale["examples"]![1]!["result"]);
            Assert.Null(stale["mutation"]);
            Assert.Empty(stale["questions"]!.AsArray());
        }
        File.WriteAllText(In("terms.txt"), "Allow extra payment");
        Stale();
        File.WriteAllText(In("terms.txt"), "Exact payment");
        File.WriteAllText(In("trulic.json"), """{"docs":{"formats":["markdown","json"],"source":"embedded"}}""");
        Stale();
        File.WriteAllText(In("trulic.json"), """{"docs":{"formats":["markdown","json"]}}""");
        Assert.Equal("current", (string?)Show(query)["guide"]!["state"]);
        var list = CheckCommandTests.RunIn(_root, "decisions", "list", "--json");
        Assert.True(list.Exit == 0, list.Output);
        var selector = JsonNode.Parse(list.Output)!["decisions"]![0]!["targets"]![1]!["selector"]!.GetValue<string>();
        string[] command = ["decisions", "review", selector, "--reviewer", "River", "--json"];
        var preview = CheckCommandTests.RunIn(_root, command);
        Assert.True(preview.Exit == 0, preview.Output);
        var token = JsonNode.Parse(preview.Output)!["confirmation"]!.GetValue<string>();
        var confirm = CheckCommandTests.RunIn(_root, [.. command, "--confirm", token]);
        Assert.True(confirm.Exit == 0, confirm.Output);
        Stale();
        Compile();
        var approved = Show(query, "--review");
        Assert.Equal("approved", (string?)approved["decisions"]![0]!["expectations"]![0]!["approval"]);
        File.Delete(In("Orders.decisions.json"));
        Stale();
        Compile();
        File.AppendAllText(In("Orders.trulic"), "\n// An edit outside the logic.");
        Stale();
        File.WriteAllText(In("docs/generated/docs.json"), "{");
        Assert.Equal("unavailable", (string?)Show(query)["guide"]!["state"]);
    }

    [Fact]
    public void Only_executable_calls_count_across_imports()
    {
        File.WriteAllText(In("Prices.trulic"), """
            module Shop.Prices
            pure Price(x: Integer): Integer {
              return x
              verify "own" { (2) == 2 }
            }
            """);
        File.WriteAllText(In("Checkout.trulic"), """
            module Shop.Checkout
            import Shop.Prices { Price }
            pure Discount(x: Integer): Integer {
              return Price(x)
              verify "discount" { (2) == 2 }
            }
            const Total: Integer = Price(7)
            pure Constant(): Integer {
              return 2
              verify "comparison" { () == Price(2) }
            }
            """);
        var callers = Show("Price", "--callers")["callers"]!.AsArray();
        Assert.Equal(["const:Shop.Checkout.Total", "function:Shop.Checkout.Discount"], callers.Select(c => (string?)c!["selector"]));
    }

    [Fact]
    public void Protected_implementations_disclose_only_the_example_count()
    {
        File.WriteAllText(In("Code.trulic"), """
            module Shop
            tag Secret redacts
            @Secret
            pure Code(): Integer {
              return 134679
              verify "private" { () == 134679 }
            }
            """);
        foreach (var build in new[] { false, true })
        {
            if (build) Compile();
            var view = Show("Code", "--review");
            Assert.Empty(view["contract"]!["body"]!.AsArray());
            Assert.Empty(view["examples"]!.AsArray());
            Assert.Equal(1, (int?)view["protectedExamples"]);
            var text = CliCommandHarness.RunIn<ShowCommand>(_root, "show", "Code", "--review");
            Assert.True(text.ExitCode == 0, text.Output);
            Assert.DoesNotContain("134679", view.ToJsonString() + text.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("private", view.ToJsonString() + text.Output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Default_text_describes_only_the_selected_rule()
    {
        File.WriteAllText(In("Fees.trulic"), """
            module Shop
            pure Fee(): Integer {
              return 7
              verify "fee" { () == 7 }
            }
            pure Cost(): Integer {
              return Fee()
              verify "cost" { () == 7 }
            }
            """);
        var text = CliCommandHarness.RunIn<ShowCommand>(_root, "show", "Fee", "--callers");
        Assert.True(text.ExitCode == 0, text.Output);
        Assert.Equal("""
            pure Shop.Fee(): Integer
              7
            Guide — absent Add json to docs.formats in trulic.json and run 'trulic compile'.
            Trulic callers — function:Shop.Cost
            """, text.Output.Trim().ReplaceLineEndings("\n"));
        Assert.Equal(["pure Shop.Cost(): Integer", "pure Shop.Fee(): Integer"],
            Show("module:Shop")["contract"]!["members"]!.AsArray().Select(s => (string?)s));
        Compile();
        var report = Show("Fee", "--examples");
        Assert.Equal("current", (string?)report["guide"]!["state"]);
        Assert.Equal("7", (string?)report["examples"]![0]!["observed"]);
    }

    [Fact]
    public void The_declaration_kind_disambiguates_decisions()
    {
        File.WriteAllText(In("Owners.trulic"), """
            module Probe.Owners
            shape Code {
              N: Integer [#Digits]
            }
            pure Code(): Integer {
              return 7
              verify "value" { () == 7 }
            }
            [#Digits]: "How many digits?"
            """);
        Assert.Single(Show("shape:Probe.Owners.Code", "--review")["decisions"]!.AsArray());
        Assert.Empty(Show("function:Probe.Owners.Code", "--review")["decisions"]!.AsArray());
    }

    [Fact]
    public void A_command_shows_its_own_claim_and_updates()
    {
        File.WriteAllText(In("Lamp.trulic"), """
            module Orders
            union Light { Off, On }
            shape Lamp {
              State: Light
              Level: Integer
              transitions on State {
                init Off
                Go(x: Integer): Off => On with { Level: x }
                Go(x: String): On => Off
                verify "always" forall (l: Lamp, x: Integer) where l.State == Light.Off [#Window] {
                  Go(l, x) is { State: Light.On }
                }
              }
            }
            [#Window]: "Which level?"
            """);
        var selected = Show("Go(Integer)", "--review");
        Assert.Empty(Show("Go(String)", "--review")["decisions"]!.AsArray());
        Assert.Single(selected["decisions"]!.AsArray());
        Assert.Equal("On with { Level: x }", (string?)selected["contract"]!["routes"]![0]!["to"]);
    }

    [Fact]
    public void A_whole_record_command_states_the_guard_and_rejection_once()
    {
        File.WriteAllText(In("Box.trulic"), """
            module Shop
            error Fault { Bad }
            shape Box {
              N: Integer
              transitions {
                init { N: 0 }
                Go(n: Integer) [#Limit] {
                  _ => with { N: n } when n != 7
                  otherwise rejects Fault.Bad
                }
              }
            }
            [#Limit]: "What limit applies?"
            """);
        var view = Show("Go", "--review");
        Assert.Single(view["decisions"]!.AsArray());
        var contract = view["contract"]!;
        Assert.Equal("""[{"from":"_","to":"with { N: n }","when":"n != 7","checks":[],"emits":[]}]""",
            contract["routes"]!.ToJsonString());
        Assert.Equal("""["otherwise rejects Fault.Bad"]""", contract["otherwise"]!.ToJsonString());
    }

    [Fact]
    public void A_failed_claim_stays_visible_beside_a_verified_example()
    {
        File.WriteAllText(In("Fees.trulic"), """
            module Shop
            pure Off(price: Integer, off: Integer): Integer {
              return off > 5 ? price - off : price
              verify "discount" { (10, 6) == 4 }
              verify "never negative" forall (price, off) where price >= 0 {
                (price, off) >= 0
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 1, output);
        var report = Show("Off", "--review");
        Assert.Equal("verified", (string?)report["examples"]![0]!["result"]);
        Assert.Equal("failed", (string?)report["claims"]?[0]?["result"]);
    }

    [Fact]
    public void The_decorating_check_has_only_the_two_bound_overloads_as_callers()
    {
        File.WriteAllText(In("Lamp.trulic"), """
            module Shop
            error Fault { Bad }
            pure Ok(x: Integer): Boolean {
              return x > 0
              verify "ok" { (1) == true }
            }
            union Light {
              Off
              On
              transitions {
                Go(x: Integer): Off => On
                Go(x: String): On => Off
              }
            }
            shape Lamp {
              State: Light
              transitions on State {
                Go(n: Integer) check Ok(n) rejects Fault.Bad
              }
            }
            """);
        var callers = Show("Ok", "--callers")["callers"]!.AsArray();
        Assert.Equal(["transition:Shop.Lamp.Go(Integer, Integer)", "transition:Shop.Lamp.Go(String, Integer)"],
            callers.Select(c => (string?)c!["selector"]));
    }
}
