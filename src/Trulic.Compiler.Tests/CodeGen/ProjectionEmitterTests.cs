using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class ProjectionEmitterTests
{
    private const string LifecycleProjection = """
        module Test.P

        union OrderEvent {
          OrderSubmitted(OrderId: Uuid)
        }

        shape Dashboard {
          OrderCount: Integer
        }

        projection Dashboard handles OrderEvent {
          init {
            OrderCount: 0,
          }

          when OrderSubmitted(evt) {
            return state with { OrderCount: state.OrderCount + 1 };
          }
        }
        """;

    private const string LifecycleSeed = """
        module Seed

        union OrderEvent { Started }

        pure Holds(): Boolean
          verify "holds" { () == true }
        {
          return true;
        }
        """;

    private static string EmitProjection(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<ProjectionDecl>().Single();
        return ProjectionEmitter.Emit(decl);
    }

    [Theory]
    [InlineData("domain")]
    [InlineData("manifest")]
    public void StandaloneProjection_IsIndependentOfPriorTopLevelEmission(string priorEmitter)
    {
        var seed = TrulicParser.Parse(LifecycleSeed);
        AssertStandaloneProjectionUnaffected(() =>
        {
            _ = priorEmitter == "domain"
                ? CSharpEmitter.Emit(seed).ToList()
                : ManifestEmitter.Emit(seed).ToList();
        });
    }

    [Theory]
    [InlineData("domain")]
    [InlineData("manifest")]
    public void DisposingTopLevelEmissionEarly_ReleasesItsContext(string priorEmitter)
    {
        var seed = TrulicParser.Parse(LifecycleSeed);
        AssertStandaloneProjectionUnaffected(() =>
        {
            var pending = priorEmitter == "domain"
                ? CSharpEmitter.Emit(seed)
                : ManifestEmitter.Emit(seed);
            Assert.True(ExpressionEmitter.RegistriesCleared);
            Assert.True(CommonEmitter.EmissionContextCleared);
            using var iterator = pending.GetEnumerator();
            Assert.True(iterator.MoveNext());
        });
    }

    [Fact]
    public void ExceptionalTopLevelEmission_ReleasesItsContext()
    {
        var seed = TrulicParser.Parse(LifecycleSeed);
        AssertStandaloneProjectionUnaffected(() =>
        {
            using var iterator = CommonEmitter
                .EnumerateWithOwnedContext(FailingEmission(seed))
                .GetEnumerator();
            Assert.True(iterator.MoveNext());
            Assert.Throws<InvalidOperationException>(() => iterator.MoveNext());
        });
    }

    private static IEnumerable<int> FailingEmission(ModuleDecl seed)
    {
        CommonEmitter.SetTypeAnalysis(
            Trulic.Compiler.Analysis.ModuleAnalysis.Build(seed, [seed]),
            new Dictionary<string, string>(StringComparer.Ordinal) { [seed.Name] = seed.Name },
            qualifyCurrentModuleTypes: true);
        ExpressionEmitter.SetConstructFieldTypes(
            new Dictionary<string, IReadOnlyList<FieldDecl>>(StringComparer.Ordinal));
        yield return 0;
        throw new InvalidOperationException("test emission failure");
    }

    private static void AssertStandaloneProjectionUnaffected(Action priorEmission)
    {
        ExpressionEmitter.ClearRegistries();
        CommonEmitter.ClearEmissionContext();
        try
        {
            var expected = EmitProjection(LifecycleProjection);
            priorEmission();
            var actual = EmitProjection(LifecycleProjection);

            Assert.Equal(expected, actual);
            Assert.True(ExpressionEmitter.RegistriesCleared);
            Assert.True(CommonEmitter.EmissionContextCleared);
        }
        finally
        {
            ExpressionEmitter.ClearRegistries();
            CommonEmitter.ClearEmissionContext();
        }
    }

    [Fact]
    public void Projection_GeneratesApplyMethod()
    {
        var code = EmitProjection("""
            module Test.P

            union MyEvent {
              Created(At: Instant)
              Updated(At: Instant)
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

        // The reducer folds (state, event) -> state. The state type is the
        // shape that shares the projection's name.
        Assert.Contains("Apply", code);
        Assert.Contains("Counter state", code);
        Assert.Contains("MyEvent @event", code);
    }

    [Fact]
    public void Projection_GeneratesInitialProperty()
    {
        var code = EmitProjection("""
            module Test.P

            union MyEvent {
              Created(At: Instant)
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

        // Initial constructs the state record directly — no `_Init` marker,
        // no statement block wrapped in a constructor call.
        Assert.Contains("public static Counter Initial => new Counter(Count: 0);", code);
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

        // Apply is a switch *statement*: each handler body is a statement
        // block ending in `return`, which is not a valid switch-expression arm.
        Assert.Contains("switch (@event)", code);
        Assert.Contains("case OrderEvent.Variants.OrderSubmitted evt:", code);
        Assert.Contains("case OrderEvent.Variants.PaymentCaptured evt:", code);
    }

    [Fact]
    public void Projection_DefaultCase_ReturnsState()
    {
        var code = EmitProjection("""
            module Test.P

            union MyEvent {
              Created(At: Instant)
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

        Assert.Contains("default:", code);
        Assert.Contains("return state;", code);
    }

    [Fact]
    public void Projection_ReducerClassName_DoesNotCollideWithStateShape()
    {
        var code = EmitProjection("""
            module Test.P

            union MyEvent {
              Created(At: Instant)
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

        // The state shape is `Dashboard`; the reducer must use a distinct
        // name so the two types do not collide in the same namespace.
        Assert.Contains("public static class DashboardProjection", code);
        Assert.DoesNotContain("public static class Dashboard\n", code);
    }
}
