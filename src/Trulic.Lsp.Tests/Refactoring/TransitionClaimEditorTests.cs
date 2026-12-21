using Trulic.Compiler.Syntax;
using Trulic.Lsp.Refactoring;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Xunit;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// A <c>transitions</c> block's <c>verify … forall</c> claim (#744) in the
/// editor: a rename of a field the claim reads reaches its rows, and the claim
/// carries its own CodeLens above its block, read from the entry it reports
/// under. The function the proof tier builds for the claim never reaches the
/// editor.
/// </summary>
public class TransitionClaimEditorTests
{
    private const string Module = """
        module Edit.Claims

        union OrderStatus {
          Draft
          Paid
        }

        shape Order {
          Status: OrderStatus
          Total: Integer
          PaidAmount: Integer

          transitions on Status {
            Pay(amount: Integer) {
              Draft => Paid when amount >= Total
                with { PaidAmount: amount }
              Draft => Draft
            }

            verify "pay" {
              Pay(Order { Status: OrderStatus.Draft, Total: 5, PaidAmount: 0 }, 5) is { Status: OrderStatus.Paid }
              Pay(Order { Status: OrderStatus.Draft, Total: 5, PaidAmount: 0 }, 4) is { Status: OrderStatus.Draft }
            }
            verify "pay keeps the total" forall (state, amount) {
              Pay(state, amount) is { Total: state.Total }
            }
          }
        }
        """;

    private static string Apply(string text, IEnumerable<RenameEdit> edits)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        foreach (var edit in edits.OrderByDescending(e => e.Line).ThenByDescending(e => e.Column))
        {
            var line = lines[edit.Line - 1];
            lines[edit.Line - 1] = line[..(edit.Column - 1)] + edit.NewText + line[(edit.Column - 1 + edit.Length)..];
        }
        return string.Join("\n", lines);
    }

    [Fact]
    public void RenameReachesAHistoryQuery()
    {
        const string source = """
            module Edit
            union Door {
              Open
              Shut
              transitions {
                init Open
                Close: Open => Shut
                verify "closed" {
                  Close(Door.Open) == Door.Shut
                  and IsOpen() == false
                }
              }
            }
            pure IsOpen(d: Door): Boolean {
              return d == Door.Open
              verify "open" { (Door.Open) == true }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///history.trulic", source);
        var outcome = RenameEngine.Rename(workspace, "file:///history.trulic", 14, 6, "StillOpen");
        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.Equal(source.Replace("IsOpen", "StillOpen", StringComparison.Ordinal), Apply(source, outcome.Edits));
    }

    [Fact]
    public void RenamingAFieldTheClaimReads_RewritesTheClaimsRow()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///claims.trulic", Module);

        // `Total` in the shape: line 10, column 3.
        var outcome = RenameEngine.Rename(workspace, "file:///claims.trulic", 10, 3, "Amount");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        var renamed = Apply(Module, outcome.Edits);
        Assert.Contains("Pay(state, amount) is { Amount: state.Amount }", renamed, StringComparison.Ordinal);
        Assert.Contains("Order { Status: OrderStatus.Draft, Amount: 5, PaidAmount: 0 }", renamed, StringComparison.Ordinal);
    }

    [Fact]
    public void AClaim_HasItsOwnLens_AboveItsBlock_ReadFromItsEntry()
    {
        var module = TrulicParser.Parse(Module);
        var store = new VerificationStateStore();
        store.Update(new VerificationResult(
            "forall_Order_pay_keeps_the_total", "src.trulic", 24, 5, VerificationState.Verified));

        var lens = Assert.Single(
            VerifyCodeLensProvider.GetCodeLenses(module, "src.trulic", store),
            l => l.Line == 24);

        Assert.Equal("Order", lens.FunctionName);
        Assert.Equal(5, lens.Column);
        Assert.Equal("verified", lens.Title);
    }
}
