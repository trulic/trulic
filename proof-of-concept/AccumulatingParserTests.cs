namespace Trulic.Parsing.Tests;

using Trulic.Parsing;
using Trulic.Parsing.Examples;
using static Trulic.Parsing.Examples.Dtos;
using static Trulic.Parsing.Examples.DomainTypes;

/// <summary>
/// Unit tests demonstrating the accumulating parser feature.
/// These tests validate that parsers correctly:
/// - Parse valid input into domain types
/// - Accumulate multiple errors across object graphs
/// - Handle nested objects, lists with indices, and unions
/// </summary>
public class AccumulatingParserTests
{
    #region Simple Alias Parsing Tests

    public void TestParseEmail_Success()
    {
        var result = GeneratedParsers.ParseEmail("user@example.com");
        
        Assert(result.IsSuccess, "Should succeed for valid email");
        Assert(result.Value!.Value == "user@example.com", "Should preserve email value");
        Assert(result.Errors.Count == 0, "Should have no errors");
    }

    public void TestParseEmail_MissingValue()
    {
        var result = GeneratedParsers.ParseEmail(null);
        
        Assert(!result.IsSuccess, "Should fail for null email");
        Assert(result.Errors.Count == 1, "Should have one error");
        Assert(result.Errors[0].Code == "MissingRequired", "Should indicate missing field");
        Assert(result.Errors[0].Path == "email", "Should include correct path");
    }

    public void TestParseEmail_InvalidFormat()
    {
        var result = GeneratedParsers.ParseEmail("not-an-email");
        
        Assert(!result.IsSuccess, "Should fail for invalid email");
        Assert(result.Errors.Count == 1, "Should have one error");
        Assert(result.Errors[0].Code == "InvalidEmail", "Should indicate invalid email");
    }

    public void TestParseMoney_OutOfRange()
    {
        var result = GeneratedParsers.ParseMoney(-10.00m);
        
        Assert(!result.IsSuccess, "Should fail for negative money");
        Assert(result.Errors.Count == 1, "Should have one error");
        Assert(result.Errors[0].Code == "OutOfRange", "Should indicate out of range");
    }

    #endregion

    #region Nested Shape Parsing Tests

    public void TestParseAddress_Success()
    {
        var dto = new AddressDto("123 Main St", "12345");
        var result = GeneratedParsers.ParseAddress(dto);
        
        Assert(result.IsSuccess, "Should succeed for valid address");
        Assert(result.Value!.Street == "123 Main St", "Should preserve street");
        Assert(result.Value.Zip.Value == "12345", "Should preserve zip");
    }

    public void TestParseAddress_MultipleErrors()
    {
        var dto = new AddressDto(null, "invalid");
        var result = GeneratedParsers.ParseAddress(dto);
        
        Assert(!result.IsSuccess, "Should fail for invalid address");
        Assert(result.Errors.Count == 2, "Should accumulate both errors");
        
        var streetError = result.Errors.FirstOrDefault(e => e.Path == "address.street");
        Assert(streetError is not null, "Should have street error");
        Assert(streetError!.Code == "MissingRequired", "Street should be missing");
        
        var zipError = result.Errors.FirstOrDefault(e => e.Path == "address.zip");
        Assert(zipError is not null, "Should have zip error");
        Assert(zipError!.Code == "InvalidZip", "Zip should be invalid");
    }

    public void TestParseCustomer_NestedErrors()
    {
        var dto = new CustomerDto(
            Email: "invalid-email",
            Age: 15,
            Address: new AddressDto(null, "bad-zip")
        );
        
        var result = GeneratedParsers.ParseCustomer(dto);
        
        Assert(!result.IsSuccess, "Should fail for invalid customer");
        Assert(result.Errors.Count >= 3, "Should accumulate errors across nested objects");
        
        // Verify specific error paths
        var emailError = result.Errors.FirstOrDefault(e => e.Path == "customer.email");
        Assert(emailError is not null, "Should have email error");
        
        var ageError = result.Errors.FirstOrDefault(e => e.Path == "customer.age");
        Assert(ageError is not null, "Should have age error");
        Assert(ageError!.Code == "OutOfRange", "Age should be out of range");
        
        var streetError = result.Errors.FirstOrDefault(e => e.Path == "customer.address.street");
        Assert(streetError is not null, "Should have nested street error");
        
        var zipError = result.Errors.FirstOrDefault(e => e.Path == "customer.address.zip");
        Assert(zipError is not null, "Should have nested zip error");
    }

    #endregion

    #region List Parsing with Indexed Errors

    public void TestParseLineItems_Success()
    {
        var dtos = new List<LineItemDto>
        {
            new LineItemDto(
                Product: new ProductDto("SKU1", "Product 1", 10.00m, new List<string>()),
                Quantity: 5
            ),
            new LineItemDto(
                Product: new ProductDto("SKU2", "Product 2", 20.00m, new List<string>()),
                Quantity: 3
            )
        };
        
        var result = GeneratedParsers.ParseLineItems(dtos);
        
        Assert(result.IsSuccess, "Should succeed for valid items");
        Assert(result.Value!.Count == 2, "Should have two items");
    }

    public void TestParseLineItems_IndexedErrors()
    {
        var dtos = new List<LineItemDto>
        {
            new LineItemDto(
                Product: new ProductDto("SKU1", "Product 1", 10.00m, null),
                Quantity: 5
            ),
            new LineItemDto(
                Product: new ProductDto(null, null, -5.00m, null),
                Quantity: null
            ),
            new LineItemDto(
                Product: new ProductDto("SKU3", "Product 3", 30.00m, null),
                Quantity: 0
            )
        };
        
        var result = GeneratedParsers.ParseLineItems(dtos);
        
        Assert(!result.IsSuccess, "Should fail for invalid items");
        Assert(result.Errors.Count > 0, "Should have multiple errors");
        
        // Verify indexed paths
        var item1Errors = result.Errors.Where(e => e.Path.StartsWith("items[1]")).ToList();
        Assert(item1Errors.Count >= 3, "Should have errors for item at index 1");
        
        var item2Error = result.Errors.FirstOrDefault(e => e.Path == "items[2].quantity");
        Assert(item2Error != null, "Should have quantity error for item at index 2");
    }

    #endregion

    #region Union Parsing Tests

    public void TestParsePaymentMethod_CreditCard_Success()
    {
        var dto = new PaymentMethodDto("creditcard", "1234");
        var result = GeneratedParsers.ParsePaymentMethod(dto);
        
        Assert(result.IsSuccess, "Should succeed for valid credit card");
        Assert(result.Value is PaymentMethod.CreditCard, "Should be credit card variant");
        var cc = result.Value as PaymentMethod.CreditCard;
        Assert(cc!.Last4 == "1234", "Should preserve last 4 digits");
    }

    public void TestParsePaymentMethod_StoreCredit_Success()
    {
        var dto = new PaymentMethodDto("storecredit", null);
        var result = GeneratedParsers.ParsePaymentMethod(dto);
        
        Assert(result.IsSuccess, "Should succeed for store credit");
        Assert(result.Value is PaymentMethod.StoreCredit, "Should be store credit variant");
    }

    public void TestParsePaymentMethod_UnknownTag()
    {
        var dto = new PaymentMethodDto("bitcoin", null);
        var result = GeneratedParsers.ParsePaymentMethod(dto);
        
        Assert(!result.IsSuccess, "Should fail for unknown payment type");
        Assert(result.Errors.Count == 1, "Should have one error");
        Assert(result.Errors[0].Code == "UnknownUnionTag", "Should indicate unknown tag");
        Assert(result.Errors[0].Path == "paymentMethod.type", "Should have correct path");
    }

    public void TestParsePaymentMethod_MissingVariantData()
    {
        var dto = new PaymentMethodDto("creditcard", null);
        var result = GeneratedParsers.ParsePaymentMethod(dto);
        
        Assert(!result.IsSuccess, "Should fail for missing last4");
        Assert(result.Errors.Count == 1, "Should have one error");
        Assert(result.Errors[0].Path == "paymentMethod.last4", "Should indicate missing variant data");
    }

    #endregion

    #region Full Object Graph Parsing

    public void TestParseOrder_Success()
    {
        var dto = new OrderDto(
            Id: "11111111-1111-1111-1111-111111111111",
            CustomerEmail: "customer@example.com",
            Items: new List<LineItemDto>
            {
                new LineItemDto(
                    Product: new ProductDto("SKU1", "Widget", 10.00m, new List<string> { "tag1" }),
                    Quantity: 2
                )
            },
            Status: "draft",
            PaymentMethod: null
        );
        
        var result = GeneratedParsers.ParseOrder(dto);
        
        Assert(result.IsSuccess, "Should succeed for valid order");
        Assert(result.Value!.CustomerEmail.Value == "customer@example.com", "Should preserve email");
        Assert(result.Value.Items.Count == 1, "Should have one item");
        Assert(result.Value.Status is OrderStatus.Draft, "Should have draft status");
    }

    public void TestParseOrder_CompleteObjectGraphErrors()
    {
        var dto = new OrderDto(
            Id: "not-a-guid",
            CustomerEmail: "bad-email",
            Items: new List<LineItemDto>
            {
                new LineItemDto(
                    Product: new ProductDto(null, null, -10.00m, null),
                    Quantity: -5
                ),
                new LineItemDto(
                    Product: new ProductDto("", "Product 2", null, null),
                    Quantity: null
                )
            },
            Status: "invalid-status",
            PaymentMethod: new PaymentMethodDto("unknown-type", null)
        );
        
        var result = GeneratedParsers.ParseOrder(dto);
        
        Assert(!result.IsSuccess, "Should fail for completely invalid order");
        Assert(result.Errors.Count >= 8, "Should accumulate many errors");
        
        // Verify we have errors at multiple levels
        var idError = result.Errors.FirstOrDefault(e => e.Path == "order.id");
        Assert(idError != null, "Should have ID error");
        
        var emailError = result.Errors.FirstOrDefault(e => e.Path == "order.customerEmail");
        Assert(emailError != null, "Should have email error");
        
        var item0Errors = result.Errors.Where(e => e.Path.StartsWith("order.items[0]")).ToList();
        Assert(item0Errors.Count >= 3, "Should have multiple errors in first item");
        
        var item1Errors = result.Errors.Where(e => e.Path.StartsWith("order.items[1]")).ToList();
        Assert(item1Errors.Count >= 2, "Should have multiple errors in second item");
        
        var statusError = result.Errors.FirstOrDefault(e => e.Path == "order.status");
        Assert(statusError != null, "Should have status error");
        
        var paymentError = result.Errors.FirstOrDefault(e => e.Path.StartsWith("order.paymentMethod"));
        Assert(paymentError != null, "Should have payment method error");
    }

    #endregion

    #region Helper Methods

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception($"Assertion failed: {message}");
    }

    #endregion
}
