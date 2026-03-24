using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class UnionEmitterTests
{
    private static string EmitUnion(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<UnionDecl>().Single();
        return UnionEmitter.EmitUnion(decl);
    }

    private static string EmitError(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<ErrorDecl>().Single();
        return UnionEmitter.EmitError(decl);
    }

    [Fact]
    public void UnitVariants_GenerateSealedRecordsAndStaticInstances()
    {
        var code = EmitUnion("""
            module Test.U
            union OrderStatus {
              Draft
              Confirmed
              Paid
            }
            """);

        Assert.Contains("abstract record OrderStatus", code);
        Assert.Contains("sealed record Draft_() : OrderStatus", code);
        Assert.Contains("sealed record Confirmed_() : OrderStatus", code);
        Assert.Contains("sealed record Paid_() : OrderStatus", code);
        Assert.Contains("public static readonly OrderStatus Draft = new Draft_()", code);
        Assert.Contains("public static readonly OrderStatus Confirmed = new Confirmed_()", code);
    }

    [Fact]
    public void DataVariant_GeneratesRecordWithFieldsAndFactory()
    {
        var code = EmitUnion("""
            module Test.U
            union OrderStatus {
              Draft
              Cancelled(Reason: String)
            }
            """);

        Assert.Contains("sealed record Cancelled_(string Reason) : OrderStatus", code);
        Assert.Contains("public static OrderStatus Cancelled(string reason)", code);
        Assert.DoesNotContain("public static readonly OrderStatus Cancelled", code);
    }

    [Fact]
    public void MixedUnitAndDataVariants_BothPatternsPresent()
    {
        var code = EmitUnion("""
            module Test.U
            union Status {
              Active
              Suspended(Reason: String)
            }
            """);

        Assert.Contains("sealed record Active_() : Status", code);
        Assert.Contains("public static readonly Status Active = new Active_()", code);
        Assert.Contains("sealed record Suspended_(string Reason) : Status", code);
        Assert.Contains("public static Status Suspended(string reason)", code);
    }

    [Fact]
    public void ErrorType_GeneratesSameAbstractRecordPattern()
    {
        var code = EmitError("""
            module Test.U
            error PaymentError {
              InsufficientFunds(Available: Decimal)
              CardDeclined(Reason: String)
            }
            """);

        Assert.Contains("abstract record PaymentError", code);
        Assert.Contains("sealed record InsufficientFunds_(decimal Available) : PaymentError", code);
        Assert.Contains("sealed record CardDeclined_(string Reason) : PaymentError", code);
        Assert.Contains("public static PaymentError InsufficientFunds(decimal available)", code);
    }

    [Fact]
    public void Union_PrivateConstructor()
    {
        var code = EmitUnion("""
            module Test.U
            union Status {
              Active
            }
            """);

        Assert.Contains("private Status() { }", code);
    }

    [Fact]
    public void DataVariant_MultipleFields_AllMapped()
    {
        var code = EmitUnion("""
            module Test.U
            union OrderEvent {
              OrderSubmitted(OrderId: Uuid, CustomerId: Uuid, At: DateTime)
            }
            """);

        Assert.Contains("Guid OrderId", code);
        Assert.Contains("Guid CustomerId", code);
        Assert.Contains("DateTimeOffset At", code);
    }
}
