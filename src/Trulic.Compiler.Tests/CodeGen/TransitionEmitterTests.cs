using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class TransitionEmitterTests
{
    private static string EmitTransitions(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<ShapeDecl>()
            .First(s => s.Transitions is not null);
        return TransitionEmitter.Emit(decl);
    }

    [Fact]
    public void SimpleTransition_GeneratesMethod()
    {
        var code = EmitTransitions("""
            module Test.T

            union Status {
              Draft
              Active
            }

            shape Item {
              Id: String
              Status: Status

              transitions on Status {
                Activate() {
                  Draft => Active
                }
              }
            }
            """);

        Assert.Contains("Activate", code);
        Assert.Contains("Item self", code);
        Assert.Contains("Result<Item, object>", code);
    }

    [Fact]
    public void Transition_ChecksCurrentState_SwitchOnStatusField()
    {
        var code = EmitTransitions("""
            module Test.T

            union Status {
              Draft
              Active
            }

            shape Item {
              Id: String
              Status: Status

              transitions on Status {
                Activate() {
                  Draft => Active
                }
              }
            }
            """);

        Assert.Contains("self.Status switch", code);
        Assert.Contains("Status.Variants.Draft", code);
        Assert.DoesNotContain("Draft_", code);
    }

    [Fact]
    public void TransitionWithCheck_GeneratesGuardCondition()
    {
        var code = EmitTransitions("""
            module Test.T

            union OrderStatus {
              Confirmed
              Paid
            }

            error OrderError {
              InvalidPayment(Expected: Decimal, Received: Decimal)
            }

            shape Order {
              Total: Decimal
              Status: OrderStatus

              transitions on Status {
                Pay(amount: Decimal) {
                  Confirmed => Paid
                    check amount == Total rejects OrderError.InvalidPayment(Total, amount)
                }
              }
            }
            """);

        Assert.Contains("OrderStatus.Variants.Confirmed", code);
        Assert.DoesNotContain("Confirmed_", code);
        Assert.Contains("Result.Error<Order, object>", code);
        Assert.Contains("Result.Ok<Order, object>", code);
    }

    [Fact]
    public void TransitionWithWithUpdates_GeneratesWithExpression()
    {
        var code = EmitTransitions("""
            module Test.T

            union Status {
              Draft
              Active
            }

            shape Item {
              Id: String
              Status: Status

              transitions on Status {
                Activate() {
                  Draft => Active
                }
              }
            }
            """);

        Assert.Contains("self with {", code);
        Assert.Contains("Status =", code);
    }

    [Fact]
    public void Transition_InvalidState_ReturnsError()
    {
        var code = EmitTransitions("""
            module Test.T

            union Status {
              Draft
              Active
            }

            shape Item {
              Id: String
              Status: Status

              transitions on Status {
                Activate() {
                  Draft => Active
                }
              }
            }
            """);

        Assert.Contains("_ => Result.Error<Item, object>", code);
        Assert.Contains("Invalid state transition", code);
    }

    [Fact]
    public void TransitionWithCapabilities_AddsNullableParams()
    {
        var code = EmitTransitions("""
            module Test.T

            union Status {
              Draft
              Confirmed
            }

            shape Order {
              Id: String
              Status: Status

              transitions on Status {
                using [Moment]

                Confirm() {
                  Draft => Confirmed
                }
              }
            }
            """);

        // §4.1: nullable optional + injected runtime default (#414).
        Assert.Contains("DateTimeOffset? moment = null", code);
        Assert.Contains("var __cap_moment = moment ?? System.DateTimeOffset.UtcNow;", code);
    }
}
