using System.Reflection;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>A module constant in the generated C#: the rows that read it run, and the host reads one read-only value
/// that the constant's visibility exposes.</summary>
public class ModuleConstantE2ETests
{
    private const string Limits = """
        module Demo.Limits

        shape Band {
          Low: Integer
          High: Integer
        }

        const BaseLimit: Integer = 10

        const ApprovalLimit: Integer = Doubled(BaseLimit)

        const Standard: Band = Band { Low: BaseLimit, High: ApprovalLimit }

        const Channel: String = "media"

        private const Margin: Integer = 2

        pure Doubled(n: Integer): Integer
        {
          return n * 2 + Margin - Margin

          verify "doubles" {
            (3) == 6
          }
        }
        """;

    private const string Policy = """
        module Demo.Policy

        import Demo.Limits as L { ApprovalLimit, Standard, Channel }

        pure NeedsApproval(total: Integer): Boolean
        {
          return total > ApprovalLimit && total > L.ApprovalLimit

          verify "needs approval above the limit" {
            (20) == false
            (21) == true
          }
        }

        pure Width(): Integer
        {
          return Standard.High - L.Standard.Low

          verify "width of the standard band" {
            () == 10
          }
        }

        error Refusal {
          Zero
        }

        pure Risky(n: Integer): Integer
          rejects Refusal
          check n != 0 rejects Refusal.Zero
        {
          return n

          verify "risky" {
            (1) == 1
            (0) rejects Refusal.Zero
          }
        }

        pure Offset(n: Integer): Integer
          rejects Refusal
        {
          return ApprovalLimit + Risky(n)

          verify "a constant beside a call that rejects" {
            (1) == 21
            (0) rejects Refusal.Zero
          }
        }

        pure Labelled(): Boolean
        {
          return Channel.Length == 5 && Demo.Limits.Channel.startsWith("me")

          verify "channel label" {
            () == true
          }
        }
        """;

    [Fact]
    public void Rows_that_read_constants_run_and_the_host_reads_one_read_only_value()
    {
        PropertyInfo? approval = null, standard = null, margin = null;
        object? first = null, second = null;
        var rows = ListSlotElementGridTests.RunRows([Limits, Policy], fullNames: true, host: assembly =>
        {
            var functions = assembly.GetType("Demo.Limits.LimitsFunctions")!;
            approval = functions.GetProperty("ApprovalLimit", BindingFlags.Public | BindingFlags.Static);
            standard = functions.GetProperty("Standard", BindingFlags.Public | BindingFlags.Static);
            margin = functions.GetProperty("Margin", BindingFlags.Public | BindingFlags.Static);
            Assert.Equal(20L, Convert.ToInt64(approval!.GetValue(null), System.Globalization.CultureInfo.InvariantCulture));
            first = standard!.GetValue(null);
            second = standard.GetValue(null);
        });

        Assert.Equal(9, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
        Assert.Null(approval!.SetMethod);
        Assert.Same(first, second);
        Assert.Null(margin);
    }

    /// <summary>A fresh assembly whose first row reads the constant beside a call that rejects: the constant still
    /// has its one value for the row after it.</summary>
    [Fact]
    public void A_first_read_beside_a_rejecting_call_leaves_the_value_for_the_next_row()
    {
        var rows = ListSlotElementGridTests.RunRows(["""
            module Demo.FirstRead

            error Refusal {
              Zero
            }

            const Limit: Integer = Scaled(10)

            pure Scaled(n: Integer): Integer
            {
              if (n > 5) {
                return n * 2
              }
              return n + n

              verify "scaled" {
                (2) == 4
                (10) == 20
              }
            }

            pure Risky(n: Integer): Integer
              rejects Refusal
              check n != 0 rejects Refusal.Zero
            {
              return n

              verify "risky" {
                (1) == 1
                (0) rejects Refusal.Zero
              }
            }

            pure Offset(n: Integer): Integer
              rejects Refusal
            {
              return Limit + Risky(n)

              verify "a constant beside a call that rejects" {
                (0) rejects Refusal.Zero
                (1) == 21
              }
            }
            """], fullNames: true);

        Assert.Equal(
            [
                "Offset_a_constant_beside_a_call_that_rejects_Case1: Pass",
                "Offset_a_constant_beside_a_call_that_rejects_Case2: Pass",
            ],
            rows.Where(row => row.StartsWith("Offset", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Equal(6, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }
}
