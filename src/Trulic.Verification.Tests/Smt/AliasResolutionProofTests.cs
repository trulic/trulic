using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A claim's proof assumes the checks of the aliases its inputs and their
/// fields are, each read as the declaration it binds where it is written
/// (nominal typing, #1241): an alias the claim's module declares under the
/// same name is never assumed in its place (#1276, the proof-side finding of
/// the review's pass 4). Each case runs the whole pipeline. The failing
/// claims hold only over the values the wrong alias admits, so assuming it
/// reads Verified; the holding claims need the right alias's check, so
/// dropping it reads Failed.
/// </summary>
public sealed class AliasResolutionProofTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-alias-scope-").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private VerifyRun Run(params string[] sources)
    {
        var paths = sources.Select((source, i) =>
        {
            var path = Path.Combine(_dir, $"M{i}.trulic");
            File.WriteAllText(path, source);
            return path;
        }).ToArray();
        return VerifyRunner.RunFiles(paths);
    }

    /// <summary>The claim's row and every error of the run, whole.</summary>
    private static string Answer(VerifyRun run, string claim) => string.Join("\n",
        run.Results.Where(r => r.EntryName == claim).Select(r => $"{r.EntryName} {r.State} {r.Message}")
            .Concat(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} {d.Location.Line}: {d.Message}")));

    private const string Library = """
        module Test.Lib

        error E {
          Bad
        }

        type Qty: Integer
          check value >= 0 rejects E.Bad
          verify "q" {
            (-1) rejects E.Bad
            (0) == 0
          }

        type Stock: Qty

        shape Bag {
          Quantity: Qty
        }
        """;

    private const string LocalQty = """
        error F {
          Small
        }

        type Qty: Integer
          check value >= 100 rejects F.Small
          verify "q" {
            (1) rejects F.Small
            (100) == 100
          }
        """;

    private string StockClaim(string claim, string row, string body) => Answer(Run(Library, $$"""
        module Test.App

        import Test.Lib { Stock }

        {{LocalQty}}

        pure Level(s: Stock): Integer
          verify "row" {
            {{row}}
          }
          verify "{{claim}}" forall (s: Stock) {
            {{body}}
          }
        {
          if (s >= 100) {
            return 1;
          }
          return s;
        }
        """), "forall_Level_" + claim.Replace(' ', '_'));

    private string BagClaim(string claim, string row, string body) => Answer(Run(Library, $$"""
        module Test.App

        import Test.Lib { Bag }

        {{LocalQty}}

        pure Level(b: Bag): Integer
          verify "row" {
            {{row}}
          }
          verify "{{claim}}" forall (b: Bag) {
            {{body}}
          }
        {
          if (b.Quantity >= 100) {
            return 1;
          }
          return b.Quantity;
        }
        """), "forall_Level_" + claim.Replace(' ', '_'));

    [Fact]
    public void ClaimOverAnAliasWhoseBaseALocalAliasIsNamedLike_AssumesTheLibrarysCheck_AndFails()
    {
        Assert.Equal(
            "forall_Level_every_stock_is_a_hundred_or_more Failed assertion row 1 (line 21) is falsifiable — counter-example: s = 0",
            StockClaim("every stock is a hundred or more", "(100) == 1", "(s) == 1"));
    }

    [Fact]
    public void ClaimOverAnAliasWhoseBaseALocalAliasIsNamedLike_HoldsWhereTheLibrarysCheckSuffices()
    {
        Assert.Equal(
            "forall_Level_every_stock_levels_at_zero_or_more Verified ",
            StockClaim("every stock levels at zero or more", "(100) == 1", "(s) >= 0"));
    }

    [Fact]
    public void ClaimOverAFieldWhoseAliasALocalAliasIsNamedLike_AssumesTheLibrarysCheck_AndFails()
    {
        Assert.Equal(
            "forall_Level_every_bag_holds_a_hundred_or_more Failed assertion row 1 (line 21) is falsifiable — counter-example: b = Bag { Quantity: 0 }",
            BagClaim("every bag holds a hundred or more", "(Bag { Quantity: 100 }) == 1", "(b) == 1"));
    }

    [Fact]
    public void ClaimOverAFieldWhoseAliasALocalAliasIsNamedLike_HoldsWhereTheLibrarysCheckSuffices()
    {
        Assert.Equal(
            "forall_Level_every_bag_levels_at_zero_or_more Verified ",
            BagClaim("every bag levels at zero or more", "(Bag { Quantity: 100 }) == 1", "(b) >= 0"));
    }

    [Theory]
    [InlineData("s", "Stock", "s", "100", "Stock")]
    [InlineData("b", "Bag", "b.Quantity", "Bag { Quantity: 100 }", "Bag.Quantity")]
    public void ClaimOverAnAliasWhoseCheckCallsTheLibrarysFunction_DoesNotReadThisModulesFunction(
        string name, string type, string read, string hundred, string subject)
    {
        // Read here, the library's `Least` would be this module's `Least`.
        var answer = Answer(Run("""
            module Test.Lib

            error E {
              Bad
            }

            pure Least(n: Integer): Integer
              verify "zero" {
                (1) == 0
              }
            {
              return 0;
            }

            type Qty: Integer
              check value >= Least(0) rejects E.Bad
              verify "q" {
                (-1) rejects E.Bad
                (0) == 0
              }

            type Stock: Qty

            shape Bag {
              Quantity: Qty
            }
            """, $$"""
            module Test.App

            import Test.Lib { {{type}} }

            pure Least(n: Integer): Integer
              verify "hundred" {
                (1) == 100
              }
            {
              return 100;
            }

            pure Level({{name}}: {{type}}): Integer
              verify "hundred" {
                ({{hundred}}) == 1
              }
              verify "every input is a hundred or more" forall ({{name}}: {{type}}) {
                ({{name}}) == 1
              }
            {
              if ({{read}} >= 100) {
                return 1;
              }
              return 0;
            }
            """), "forall_Level_every_input_is_a_hundred_or_more");
        var reason = $"encoder could not translate construct: the alias checks of `{subject}` do not read in this module";
        Assert.Equal(
            $"forall_Level_every_input_is_a_hundred_or_more Unverified {reason}\n"
            + $"TRULIC3007 17: Forall claim 'every input is a hundred or more' on `Test.App.Level` undischarged: {reason}",
            answer);
    }

    /// <summary>A claim over the library's <c>Box</c>, whose <c>Inner</c> is
    /// the library's <c>Bag</c>. With <paramref name="localBag"/> this module
    /// declares a <c>Bag</c> of its own, whose <c>Quantity</c> is a hundred or
    /// more; without, it imports the library's.</summary>
    private string BoxClaim(bool localBag, string claim, string body) => Answer(Run(Library + """


        shape Box {
          Inner: Bag
        }
        """, $$"""
        module Test.App

        import Test.Lib { {{(localBag ? "Box" : "Box, Bag")}} }

        {{LocalQty}}

        {{(localBag ? "shape Bag {\n  Quantity: Qty\n}" : "")}}

        pure Level(x: Box): Integer
          verify "hundred" {
            (Box { Inner: Test.Lib.Bag { Quantity: 100 } }) == 1
          }
          verify "{{claim}}" forall (x: Box) {
            {{body}}
          }
        {
          if (x.Inner.Quantity >= 100) {
            return 1;
          }
          return x.Inner.Quantity;
        }
        """), "forall_Level_" + claim.Replace(' ', '_'));

    [Fact]
    public void ClaimOverARecordWhoseFieldsRecordALocalRecordIsNamedLike_RefusesTheRead()
    {
        // Read by name, `x.Inner.Quantity` would be this module's `Bag`'s.
        Assert.Equal(
            "forall_Level_every_box_holds_a_hundred_or_more Refused `Inner` is refused: "
            + "`Box.Inner` is `Test.Lib`'s `Bag`, and `Bag` here names `Test.App`'s; "
            + "the sampler did not answer either: binding `x` is of type `Box` for which no generator exists yet",
            BoxClaim(localBag: true, "every box holds a hundred or more", "(x) == 1"));
    }

    [Fact]
    public void ClaimOverARecordWhoseFieldsRecordThisModuleImports_AssumesTheLibrarysCheck()
    {
        Assert.Equal(
            "forall_Level_every_box_levels_at_zero_or_more Verified ",
            BoxClaim(localBag: false, "every box levels at zero or more", "(x) >= 0"));
        Assert.Equal(
            "forall_Level_every_box_holds_a_hundred_or_more Failed assertion row 1 (line 23) is falsifiable — counter-example: x = Box { Inner: Bag { Quantity: 0 } }",
            BoxClaim(localBag: false, "every box holds a hundred or more", "(x) == 1"));
    }

    /// <summary>Review Q2b's system as a claim: the library's <c>Bag</c>
    /// checks its <c>Quantity</c> is zero or more, this module's own
    /// <c>Bag</c>, alike field for field, that it is a hundred or more.</summary>
    private string CheckedBoxClaim(string claim, string body) => Answer(Run("""
        module Test.Lib

        error E {
          Bad
        }

        shape Bag {
          Quantity: Integer

          check Quantity >= 0 rejects E.Bad
        }

        shape Box {
          Inner: Bag
        }
        """, $$"""
        module Test.App

        import Test.Lib { Box }

        error F {
          Small
        }

        shape Bag {
          Quantity: Integer

          check Quantity >= 100 rejects F.Small
        }

        pure Level(x: Box): Integer
          verify "hundred" {
            (Box { Inner: Test.Lib.Bag { Quantity: 100 } }) == 1
          }
          verify "{{claim}}" forall (x: Box) {
            {{body}}
          }
        {
          if (x.Inner.Quantity >= 100) {
            return 1;
          }
          return x.Inner.Quantity;
        }
        """), "forall_Level_" + claim.Replace(' ', '_'));

    [Fact]
    public void ClaimOverARecordWhoseFieldsRecordALocalRecordAlikeIsNamedLike_DoesNotAssumeTheLocalRecordsCheck()
    {
        // The fields read alike, so the read is not refused; this module's
        // `Bag` check, assumed by name, would read Verified.
        Assert.Equal(
            "forall_Level_every_box_holds_a_hundred_or_more Failed assertion row 1 (line 20) is falsifiable — counter-example: x = Box { Inner: Bag { Quantity: 0 } }",
            CheckedBoxClaim("every box holds a hundred or more", "(x) == 1"));
    }
}
