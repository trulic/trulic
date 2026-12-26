using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>The changes that a claim does not state: they move the inputs that it is about, or what it says about them.</summary>
public sealed partial class CompareCommandTests
{
    private const string Weights = """
        module Test.Fees

        const Max: Integer = 100

        type Weight: Integer
          check value <= Max rejects TooMuch

          verify "a weight" {
            (Max) == Max
            (Max + 1) rejects TooMuch
          }

        pure Fee(kg: Weight): Integer {
          return kg + 1

          verify "one" {
            (1) == 2
          }

          verify "fee" forall (kg) {
            (kg) == kg + 1
          }
        }

        """;

    private const string CheckedWeights = """
        module Test.Fees

        pure IsAllowed(n: Integer): Boolean {
          return n <= 100

          verify "limit" {
            (100) == true
            (101) == false
          }
        }

        type Weight: Integer
          check IsAllowed(value) rejects TooMuch

          verify "a weight" {
            (0) == 0
            (101) rejects TooMuch
          }

        pure Fee(kg: Weight): Integer {
          return kg + 1

          verify "one" {
            (1) == 2
          }

          verify "fee" forall (kg) {
            (kg) == kg + 1
          }
        }

        """;

    private const string Rejections = """
        module Test.Fees

        error FeeError { TooMuch }

        pure Rate(kg: Integer): Integer rejects FeeError {
          if (kg > 100) {
            reject TooMuch
          }
          return 5

          verify "limit" {
            (100) == 5
            (101) rejects TooMuch
          }

          verify "flat" forall (kg) {
            (kg) == 5
          }
        }

        pure Fee(kg: Integer): Integer rejects FeeError {
          return Rate(kg) * 2

          verify "one" {
            (1) == 10
            (101) rejects TooMuch
          }

          verify "double" forall (kg) {
            (kg) == 10
          }
        }

        """;

    private const string Orders = """
        module Test.Orders

        error CancelError { TooLate }

        union Status {
          Open
          Cancelled
        }

        entity Order {
          Id: Integer
          Status: Status

          transitions on Status {
            init Open

            Cancel(age: Integer): Open => Cancelled
              check age <= 30 rejects CancelError.TooLate

            verify "cancel" {
              Cancel(Order.New, 30) is { Status: Status.Cancelled }
              Cancel(Order.New, 31) rejects TooLate
            }

            verify "cancels" forall (order: Order, age: Integer) {
              Cancel(order, age) is { Status: Status.Cancelled }
            }
          }

          example New {
            Id: 1
            Status: Status.Open
          }
        }

        """;

    private const string Inputs = """
        module Test.Orders

        const Limit: Integer = 100

        shape Order {
          Total: Integer

          example Big {
            Total: 100
          }
        }

        pure Fee(order: Order): Integer {
          return order.Total > 50 ? 10 : 5

          verify "fee" {
            (Order.Big) == 10
            (Order { Total: 50 }) == 5
          }
        }

        pure IsLarge(n: Integer): Boolean {
          return n > 50

          verify "large" {
            (Limit) == true
            (50) == false
          }
        }

        """;

    private const string Hidden = """
        module Test.Fees

        pure IsLight(kg: Integer): Boolean {
          if (kg < 0) {
            return false
          }
          if (kg > 20) {
            return false
          }
          return true

          verify "light" {
            (-1) == false
            (0) == true
            (20) == true
            (21) == false
          }
        }

        pure Fee(kg: Integer): Integer {
          return kg > 20 ? 12 : 5

          verify "fee" {
            (20) == 5
            (21) == 12
          }

          verify "light parcels" forall (kg) where IsLight(kg) {
            (kg) == 5
          }
        }

        """;

    private const string Prices = """
        module Test.Prices

        const Rate: Integer = 5

        pure Base(): Integer {
          return 5

          verify "base" {
            () == 5
          }
        }

        pure Price(kg: Integer): Integer {
          return kg * Rate

          verify "price" {
            (2) == 10
          }

          verify "rate" forall (kg) where kg > 0 && kg < 1000 {
            (kg) == kg * Rate
          }
        }

        """;

    public static TheoryData<string, string, string, int, string> Causes => new()
    {
        { "a constant in the check of a type", Weights, Edited(Weights, ("= 100", "= 30")), 1, """
            Unmatched claims (3)
              Test.Fees.Weight "a weight": Max == Max
                The example is verified in both builds.
                The input depends on Test.Fees.Max, which changed.
              Test.Fees.Weight "a weight": Max + 1 rejects TooMuch
                The example is verified in both builds.
                The input depends on Test.Fees.Max, which changed.
              Test.Fees.Weight can accept other values
                The check depends on Test.Fees.Max, which changed.
                These laws are about the values of the new build: Test.Fees.Fee "fee".
            Values that changed: Test.Fees.Max
            0 lost, 0 changed, 3 unmatched. 1 claim kept its evidence, and 0 are new.
            """ },
        { "a function in the check of a type", CheckedWeights, Edited(CheckedWeights, ("n <= 100", "n <= 30"), ("(100) == true", "(30) == true"), ("(101) == false", "(31) == false"), ("(101) rejects", "(31) rejects")), 1, """
            Unmatched claims (3)
              Test.Fees.IsAllowed
                2 examples of the old build are not in the new one:
                  "limit": (100) == true   (verified)
                  "limit": (101) == false   (verified)
                The new build has 2 other examples:
                  "limit": (30) == true   (verified)
                  "limit": (31) == false   (verified)
              Test.Fees.Weight
                1 example of the old build is not in the new one:
                  "a weight": 101 rejects TooMuch   (verified)
                The new build has 1 other example:
                  "a weight": 31 rejects TooMuch   (verified)
              Test.Fees.Weight can accept other values
                The check depends on Test.Fees.IsAllowed, which changed.
                These laws are about the values of the new build: Test.Fees.Fee "fee".
            Rules with another text: Test.Fees.IsAllowed
            0 lost, 0 changed, 3 unmatched. 2 claims kept their evidence, and 3 are new.
            """ },
        { "a new check beside a new result", Weights, Edited(Weights, ("check value <= Max rejects TooMuch", "check value <= Max rejects TooMuch\n  check value >= 0 rejects Negative"), ("    (Max + 1)", "    (0) == 0\n    (-1) rejects Negative\n    (Max + 1)"), ("kg + 1", "kg + 2"), ("(1) == 2", "(1) == 3")), 1, """
            Lost evidence (1)
              Test.Fees.Weight accepts fewer values
                New check: value >= 0
                These laws are about the remaining values only: Test.Fees.Fee "fee".
            Changed behavior (2)
              Test.Fees.Fee "one": (1) == 2
                Now: == 3
                The rule of Fee changed too.
              Test.Fees.Fee "fee" forall (kg: Weight): (kg) == (kg + 1)
                Now: == (kg + 2)
                The rule of Fee changed too.
            Rules with another text: Test.Fees.Fee
            1 lost, 2 changed, 0 unmatched. 2 claims kept their evidence, and 2 are new.
            """ },
        { "a reject in a body, and in a function that calls it", Rejections, Edited(Rejections, ("kg > 100", "kg > 30"), ("(101)", "(31)"), ("(100)", "(30)")), 1, """
            Unmatched claims (4)
              Test.Fees.Rate
                2 examples of the old build are not in the new one:
                  "limit": (100) == 5   (verified)
                  "limit": (101) rejects TooMuch   (verified)
                The new build has 2 other examples:
                  "limit": (30) == 5   (verified)
                  "limit": (31) rejects TooMuch   (verified)
              Test.Fees.Fee
                1 example of the old build is not in the new one:
                  "one": (101) rejects TooMuch   (verified)
                The new build has 1 other example:
                  "one": (31) rejects TooMuch   (verified)
              Test.Fees.Rate can accept other values
                The rule changed, and it can reject inputs.
                These laws are about the values of the new build: Test.Fees.Rate "flat".
              Test.Fees.Fee can accept other values
                The rule depends on Test.Fees.Rate, which changed.
                These laws are about the values of the new build: Test.Fees.Fee "double".
            Rules with another text: Test.Fees.Rate
            0 lost, 0 changed, 4 unmatched. 1 claim kept its evidence, and 3 are new.
            """ },
        { "a check of a transition", Orders, Edited(Orders, ("age <= 30", "age <= 3"), ("30)", "3)"), ("31)", "4)")), 1, """
            Unmatched claims (2)
              Test.Orders.Order
                2 examples of the old build are not in the new one:
                  "cancel": Cancel(Order.New, 30) is { Status: Status.Cancelled }   (verified)
                  "cancel": Cancel(Order.New, 31) rejects TooLate   (verified)
                The new build has 2 other examples:
                  "cancel": Cancel(Order.New, 3) is { Status: Status.Cancelled }   (verified)
                  "cancel": Cancel(Order.New, 4) rejects TooLate   (verified)
              Test.Orders.Order.Cancel accepts other values
                New check: age <= 3
                Gone: check age <= 30
                These laws are about the values of the new build: Test.Orders.Order "cancels".
            Rules with another text: Test.Orders.Order.Cancel
            0 lost, 0 changed, 2 unmatched. 0 claims kept their evidence, and 2 are new.
            """ },
        { "a named example that an example uses", Inputs, Edited(Inputs, ("Total: 100", "Total: 5000")), 1, """
            Unmatched claims (1)
              Test.Orders.Fee "fee": (Order.Big) == 10
                The example is verified in both builds.
                The input depends on Test.Orders.Order.Big, which changed.
            Values that changed: Test.Orders.Order.Big
            0 lost, 0 changed, 1 unmatched. 3 claims kept their evidence, and 0 are new.
            """ },
        { "a constant that an example uses", Inputs, Edited(Inputs, ("Limit: Integer = 100", "Limit: Integer = 60")), 1, """
            Unmatched claims (1)
              Test.Orders.IsLarge "large": (Limit) == true
                The example is verified in both builds.
                The input depends on Test.Orders.Limit, which changed.
            Values that changed: Test.Orders.Limit
            0 lost, 0 changed, 1 unmatched. 3 claims kept their evidence, and 0 are new.
            """ },
        { "a condition whose rule the page leaves out", Hidden, Edited(Hidden, ("if (kg > 20)", "if (kg > 3)"), ("(21) == false", "(4) == false"), ("(20) == true", "(3) == true")), 1, """
            Unmatched claims (2)
              Test.Fees.IsLight
                2 examples of the old build are not in the new one:
                  "light": (20) == true   (verified)
                  "light": (21) == false   (verified)
                The new build has 2 other examples:
                  "light": (3) == true   (verified)
                  "light": (4) == false   (verified)
              Test.Fees.Fee "light parcels" forall (kg: Integer) where IsLight(kg): (kg) == 5
                The law is proven in both builds.
                The condition depends on Test.Fees.IsLight, which changed.
            Rules with another text: Test.Fees.IsLight
            0 lost, 0 changed, 2 unmatched. 4 claims kept their evidence, and 2 are new.
            """ },
        { "a claim that says less, with the same rule", Hidden, Edited(Hidden, ("(21) == 12", "(21) > 0"), ("    (kg) == 5", "    (kg) > 0")), 1, """
            Unmatched claims (2)
              Test.Fees.Fee "fee": (21) == 12
                Now: > 0
                The rule of Fee is the same, so the new claim says something else about the same result.
              Test.Fees.Fee "light parcels" forall (kg: Integer) where IsLight(kg): (kg) == 5
                Now: > 0
                The rule of Fee is the same, so the new claim says something else about the same result.
            0 lost, 0 changed, 2 unmatched. 5 claims kept their evidence, and 0 are new.
            """ },
        { "a claim that fixes less of a new result", Hidden, Edited(Hidden, ("? 12 : 5", "? 14 : 5"), ("(21) == 12", "(21) > 0")), 1, """
            Unmatched claims (1)
              Test.Fees.Fee "fee": (21) == 12
                Now: > 0
                The new claim fixes less of the result.
                The rule of Fee changed too.
            Rules with another text: Test.Fees.Fee
            0 lost, 0 changed, 1 unmatched. 6 claims kept their evidence, and 0 are new.
            """ },
        { "the result of a function without inputs", Prices, Edited(Prices, ("return 5", "return 6"), ("() == 5", "() == 6")), 0, """
            Changed behavior (1)
              Test.Prices.Base "base": () == 5
                Now: == 6
                The rule of Base changed too.
            Rules with another text: Test.Prices.Base
            0 lost, 1 changed, 0 unmatched. 2 claims kept their evidence, and 0 are new.
            """ },
        { "a constant in the expected result", Prices, Edited(Prices, ("Rate: Integer = 5", "Rate: Integer = 6"), ("(2) == 10", "(2) == 12")), 0, """
            Changed behavior (2)
              Test.Prices.Price "price": (2) == 10
                Now: == 12
              Test.Prices.Price "rate" forall (kg: Integer) where kg > 0 && kg < 1000: (kg) == (kg * Rate)
                The result depends on Test.Prices.Rate, which changed.
            Values that changed: Test.Prices.Rate
            0 lost, 2 changed, 0 unmatched. 1 claim kept its evidence, and 0 are new.
            """ },
    };

    [Theory]
    [MemberData(nameof(Causes))]
    public void AChangeBelowAClaim_IsReported(string change, string source, string edited, int exit, string expected)
    {
        Assert.NotEmpty(change);
        Compile("old", 0, ("module.trulic", source));
        Compile("new", 0, ("module.trulic", edited));

        var (actual, output) = Findings();

        Assert.Equal(expected.ReplaceLineEndings("\n"), output);
        Assert.Equal(exit, actual);
    }

    /// <summary>A page can leave a rule out. The digest of the rule then tells whether it changed, for each source setting.</summary>
    [Fact]
    public void ARuleThatOnlyOneFileShows_IsNoChange()
    {
        Compile("old", 0, ("module.trulic", Hidden));
        Compile("new", 0, ("module.trulic", Hidden));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "new"), "compile", "--no-explore", "--docs-source", "embedded");
        Assert.True(exit == 0, output);

        Assert.Equal((0, "0 lost, 0 changed, 0 unmatched. 7 claims kept their evidence, and 0 are new."), Findings());
    }

    [Fact]
    public void ARuleThatAnEarlierFileLeavesOut_IsNotCalledUnchanged()
    {
        Compile("old", 0, ("module.trulic", Hidden));
        Compile("new", 0, ("module.trulic", Edited(Hidden, ("if (kg < 0)", "if (kg <= -1)"))));
        Edit("old", docs =>
        {
            docs["version"] = "0.64";
            foreach (var links in docs["modules"]!.AsArray().SelectMany(module => module!["declarationLinks"]!.AsArray()))
                links!.AsObject().Remove("codeDigest");
        });

        Assert.Equal((1, """
            Unmatched claims (1)
              Test.Fees.Fee "light parcels" forall (kg: Integer) where IsLight(kg): (kg) == 5
                The law is proven in both builds.
                The condition depends on Test.Fees.IsLight, and the files do not show whether that changed.
            Note: The old file does not state the settings of its build.
            Note: A change to these rules does not show here, because a file leaves them out: Test.Fees.IsLight.
            0 lost, 0 changed, 1 unmatched. 6 claims kept their evidence, and 0 are new.
            """.ReplaceLineEndings("\n")), Findings());
    }
}
