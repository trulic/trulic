using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class ProjectionEmitterTests
{
    private static string EmitProjection(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<ProjectionDecl>().Single();
        return ProjectionEmitter.Emit(decl);
    }

    [Fact]
    public void Projection_GeneratesApplyMethod()
    {
        var code = EmitProjection("""
            module Test.P

            union MyEvent {
              Created(At: DateTime)
              Updated(At: DateTime)
            }

            shape Counter {
              Count: Integer
            }

            projection Counter handles MyEvent {
              init {
                Count: 0,
              }

              when Created(evt) {
                return state with { Count: state.Count + 1 };
              }

              when Updated(evt) {
                return state;
              }
            }
            """);

        Assert.Contains("Apply", code);
        Assert.Contains("CounterState state", code);
        Assert.Contains("MyEvent @event", code);
    }

    [Fact]
    public void Projection_GeneratesInitialProperty()
    {
        var code = EmitProjection("""
            module Test.P

            union MyEvent {
              Created(At: DateTime)
            }

            shape Counter {
              Count: Integer
            }

            projection Counter handles MyEvent {
              init {
                Count: 0,
              }

              when Created(evt) {
                return state with { Count: state.Count + 1 };
              }
            }
            """);

        Assert.Contains("public static CounterState Initial", code);
    }

    [Fact]
    public void Projection_WhenHandlers_GenerateSwitchCases()
    {
        var code = EmitProjection("""
            module Test.P

            union OrderEvent {
              OrderSubmitted(OrderId: Uuid)
              PaymentCaptured(OrderId: Uuid, Amount: Decimal)
            }

            shape Dashboard {
              OrderCount: Integer
              TotalPaid: Decimal
            }

            projection Dashboard handles OrderEvent {
              init {
                OrderCount: 0,
                TotalPaid: 0.00,
              }

              when OrderSubmitted(evt) {
                return state with { OrderCount: state.OrderCount + 1 };
              }

              when PaymentCaptured(evt) {
                return state with { TotalPaid: state.TotalPaid + evt.Amount };
              }
            }
            """);

        Assert.Contains("OrderEvent.OrderSubmitted_ evt", code);
        Assert.Contains("OrderEvent.PaymentCaptured_ evt", code);
        Assert.Contains("@event switch", code);
    }

    [Fact]
    public void Projection_DefaultCase_ReturnsState()
    {
        var code = EmitProjection("""
            module Test.P

            union MyEvent {
              Created(At: DateTime)
            }

            shape Counter {
              Count: Integer
            }

            projection Counter handles MyEvent {
              init {
                Count: 0,
              }

              when Created(evt) {
                return state with { Count: state.Count + 1 };
              }
            }
            """);

        Assert.Contains("_ => state", code);
    }

    [Fact]
    public void Projection_StaticClassName()
    {
        var code = EmitProjection("""
            module Test.P

            union MyEvent {
              Created(At: DateTime)
            }

            shape Dashboard {
              Count: Integer
            }

            projection Dashboard handles MyEvent {
              init {
                Count: 0,
              }

              when Created(evt) {
                return state;
              }
            }
            """);

        Assert.Contains("public static class Dashboard", code);
    }
}
