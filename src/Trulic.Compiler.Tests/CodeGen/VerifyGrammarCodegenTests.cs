using System.Reflection;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Codegen behaviour for the verify-surface grammar (ADR-0013): named-record
/// variant construction lowering, its disambiguation from a same-named shape,
/// and the ThreadStatic registry lifecycle.
/// </summary>
public class VerifyGrammarCodegenTests
{
    private static readonly Dictionary<string, string> ExpressionEmitterThreadStaticReferenceExceptions =
        new(StringComparer.Ordinal);

    private const string Collision = """
        module M
        shape Rect {
          W: Integer
          H: Integer
        }
        union Shape {
          Rect(W: Integer, H: Integer)
          Dot
        }
        pure MakeRect(a: Integer, b: Integer): Rect {
          return Rect { W: a, H: b };
        }
        """;

    [Fact]
    public void BareConstruction_PrefersShape_OverSameNamedVariant()
    {
        var module = TrulicParser.Parse(Collision);
        var emitted = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        // The bare `Rect { … }` builds the shape record, not the union factory.
        Assert.Contains("new Rect(W: a, H: b)", emitted);
        Assert.DoesNotContain("Shape.Rect(a, b)", emitted);
    }

    [Fact]
    public void QualifiedConstruction_StillUsesVariantFactory()
    {
        var module = TrulicParser.Parse("""
            module M
            union Shape {
              Rect(W: Integer, H: Integer)
              Dot
            }
            pure MakeRect(a: Integer, b: Integer): Shape {
              return Shape.Rect { W: a, H: b };
            }
            """);
        var emitted = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        // Qualified `Shape.Rect { … }` lowers to the factory call.
        Assert.Contains("Shape.Rect(a, b)", emitted);
    }

    [Fact]
    public void EmitProject_ClearsConstructAndVariantRegistries_AfterEmit()
    {
        var module = TrulicParser.Parse("""
            module M
            error E {
              Big(A: Integer, B: Integer)
            }
            shape Order {
              Total: Decimal
            }
            pure F(o: Order): Order {
              return o;
            }
            """);

        _ = CodeGenPipeline.EmitProject(new[] { module }, new[] { "M.trulic" }, config: null);

        // The pipeline owns the ThreadStatic construct/variant registries and
        // releases the module AST they hold once emission finishes.
        Assert.True(ExpressionEmitter.RegistriesCleared);
        Assert.True(CommonEmitter.EmissionContextCleared);
    }

    [Fact]
    public void CSharpEmitter_ReleasesEveryExpressionEmitterThreadStaticReference_AfterCompletionAndEarlyDisposal()
    {
        var module = TrulicParser.Parse("""
            module M
            error OrderError { Bad }
            union State {
              Open
              Closed
            }
            shape Ticket {
              Status: State
              transitions on Status {
                Close(amount: Integer) {
                  Open => Closed
                    check amount > 0 rejects OrderError.Bad
                }
              }
            }
            pure Shadow(n: Integer): Integer {
              let n = match n { _ => n + 1 };
              return n;
            }
            """);

        _ = CSharpEmitter.Emit(module).ToList();
        AssertExpressionEmitterThreadStaticReferencesReleased();

        using (var emitted = CSharpEmitter.Emit(module).GetEnumerator())
        {
            Assert.True(emitted.MoveNext());
            var populated = ExpressionEmitterThreadStaticReferenceFields()
                .Where(field => field.GetValue(null) is not null)
                .Select(field => field.Name)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("_sourceBindingNames", populated);
            Assert.Contains("_constructFieldTypes", populated);
            Assert.Contains("_expressionTypes", populated);
            Assert.Contains("_typeAnalysis", populated);
        }
        AssertExpressionEmitterThreadStaticReferencesReleased();
    }

    private static void AssertExpressionEmitterThreadStaticReferencesReleased()
    {
        var fields = ExpressionEmitterThreadStaticReferenceFields();
        Assert.All(ExpressionEmitterThreadStaticReferenceExceptions, exception =>
        {
            Assert.Contains(fields, field => field.Name == exception.Key);
            Assert.False(string.IsNullOrWhiteSpace(exception.Value));
        });
        Assert.All(fields.Where(field => !ExpressionEmitterThreadStaticReferenceExceptions.ContainsKey(field.Name)),
            field => Assert.Null(field.GetValue(null)));
    }

    private static List<FieldInfo> ExpressionEmitterThreadStaticReferenceFields() =>
        typeof(ExpressionEmitter)
            .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(field => field.IsDefined(typeof(ThreadStaticAttribute), inherit: false)
                            && !field.FieldType.IsValueType)
            .OrderBy(field => field.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// A stale built-in head registry makes a later context-free emit on the
    /// same thread miss its site and write the constructor verbatim.
    /// </summary>
    [Fact]
    public void CSharpEmitter_ClearsTheBuiltInHeadRegistry_AfterEmit()
    {
        var module = TrulicParser.Parse("""
            module M
            pure F(): Bytes {
              return Bytes.FromHex("00");
            }
            """);

        _ = CSharpEmitter.Emit(module, [module]).ToList();
        ExpressionEmitter.ClearRegistries();

        Assert.True(ExpressionEmitter.RegistriesCleared);
        Assert.Equal(
            "global::Trulic.Runtime.TrulicBytes.FromUtf8(\"ff\")",
            ExpressionEmitter.Emit(TrulicParser.ParseExpression("Bytes.FromString(\"ff\")")));
    }
}
