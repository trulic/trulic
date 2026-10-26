using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A fact's binding (#744, D2 A): <c>Variant(name)</c> binds the whole
/// variant, as a projection handler bound its event, so its payload is read
/// as <c>name.Field</c> in the arrow's guard, target, checks and
/// <c>with</c>. The binding is the member's own: another member, or a
/// command, does not see it.
/// </summary>
public class TransitionFactBindingTests
{
    private static IReadOnlyList<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    private static string Dashboard(string facts) => $$"""
        module Test.Dashboard

        union OrderEvent {
          Submitted
          PaymentCaptured(Amount: Integer, Note: String)
        }

        shape Dashboard {
          OrdersSubmitted: Integer
          TotalPaid: Integer

          transitions {
            init { OrdersSubmitted: 0, TotalPaid: 0 }
            handles OrderEvent {
        {{facts}}
            }

            verify "dashboard" {
              [OrderEvent.Submitted, OrderEvent.PaymentCaptured { Amount: 5, Note: "" }] is { OrdersSubmitted: 1, TotalPaid: 5 }
            }
          }
        }
        """;

    [Fact]
    public void ABinding_IsTheWholeVariant_ReadByItsPayloadFields()
    {
        var source = Dashboard("""
                  Submitted: _ => with { OrdersSubmitted: OrdersSubmitted + 1 }
                  PaymentCaptured(evt): _ => with { TotalPaid: TotalPaid + evt.Amount }
            """);

        Assert.Empty(Errors(source));
        var fact = TrulicParser.Parse(source).Declarations.OfType<ShapeDecl>().Single()
            .Transitions!.Handles.Single().Facts[1];
        Assert.Equal("PaymentCaptured", fact.Name);
        Assert.Equal("evt", fact.Binding);
        Assert.Empty(fact.Params);
    }

    [Fact]
    public void ABindingsGuard_AndCheck_ReadItsPayload()
    {
        Assert.Empty(Errors(Dashboard("""
                  Submitted: _ => with { OrdersSubmitted: OrdersSubmitted + 1 }
                  PaymentCaptured(evt) {
                    _ => with { TotalPaid: TotalPaid + evt.Amount } when evt.Amount > 0
                    _ => unchanged
                  }
            """)));
    }

    [Fact]
    public void AFieldTheVariantDoesNotCarry_IsAnError()
    {
        var errors = Errors(Dashboard("""
                  Submitted: _ => with { OrdersSubmitted: OrdersSubmitted + 1 }
                  PaymentCaptured(evt): _ => with { TotalPaid: TotalPaid + evt.Refund }
            """));

        Assert.Contains(errors, d => d.Message.Contains("Refund", StringComparison.Ordinal));
    }

    [Fact]
    public void ABinding_IsNotSeenByAnotherMember()
    {
        var errors = Errors(Dashboard("""
                  Submitted: _ => with { OrdersSubmitted: evt }
                  PaymentCaptured(evt): _ => with { TotalPaid: TotalPaid + evt.Amount }
            """));

        // Refused as an undefined name, as a command's parameter read from
        // another command is: the undefined-reference walk scopes each fact
        // to its own binding.
        Assert.Contains(errors, d => d.Code == DiagnosticCodes.UndefinedSymbol
            && d.Message == "Value 'evt' is not defined");
    }

    [Fact]
    public void ABindingsPayload_IsTyped()
    {
        var errors = Errors(Dashboard("""
                  Submitted: _ => with { OrdersSubmitted: OrdersSubmitted + 1 }
                  PaymentCaptured(evt): _ => with { TotalPaid: evt.Note }
            """));

        Assert.Contains(errors, d => d.Code == DiagnosticCodes.ScalarSlotTypeMismatch);
    }
}
