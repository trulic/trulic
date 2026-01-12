# Implementation Guide: Accumulating Parsers for Trulic

This document outlines how to integrate accumulating parsers into the Trulic compiler when it is built.

## Overview

The accumulating parsers feature generates boundary-layer parsing code that:
1. Accepts raw, unvalidated DTOs from external sources (APIs, UX forms, config files)
2. Validates the entire object graph
3. Accumulates ALL errors before returning
4. Returns either a valid domain type OR a structured list of errors

This keeps the domain core fail-fast while making boundaries user-friendly.

## Architecture

```
┌─────────────────────────────────────────────────────┐
│                 Host Application                     │
│  (API Controllers, Form Handlers, Batch Processors)  │
└────────────────────┬────────────────────────────────┘
                     │
                     │ Raw DTOs (unvalidated)
                     ↓
┌─────────────────────────────────────────────────────┐
│            Generated Parsers (Boundary)              │
│  - ParseOrder(dto) → ParseResult<Order>             │
│  - ParseCustomer(dto) → ParseResult<Customer>       │
│  - Accumulates errors across object graph            │
└────────────────────┬────────────────────────────────┘
                     │
                     │ Valid Domain Types
                     ↓
┌─────────────────────────────────────────────────────┐
│              Domain Core (Trulic)                    │
│  - Fail-fast validation                              │
│  - Correct-by-construction types                     │
│  - Invariant-safe operations                         │
└─────────────────────────────────────────────────────┘
```

## Code Generation Strategy

### Phase 1: Core Types (Always Generated)

Generate these types once per project:

**ParseError.cs**
```csharp
public sealed record ParseError(
    string Path,      // JSONPath-style: "customer.address.zip", "items[2].price"
    string Code,      // Stable identifier: "InvalidEmail", "OutOfRange"
    string? Message,  // Optional human-readable message
    object? Meta      // Optional metadata (min/max, expected format)
);
```

**ParseResult.cs**
```csharp
public sealed record ParseResult<T>(
    T? Value,
    IReadOnlyList<ParseError> Errors
)
{
    public bool IsSuccess => Errors.Count == 0;
}
```

### Phase 2: Parser Generation Per Type

For each exported Trulic type, generate a corresponding parser function.

#### Example: Constrained Alias

**Trulic:**
```trulic
type Email: String
  check value.contains("@")
  rejects InvalidEmail
```

**Generated Parser:**
```csharp
public static ParseResult<Email> ParseEmail(string? value, string path = "email")
{
    if (string.IsNullOrWhiteSpace(value))
        return ParseResult<Email>.Failure(ParseError.MissingRequired(path));

    if (!value.Contains("@"))
        return ParseResult<Email>.Failure(
            new ParseError(path, "InvalidEmail", "Email must contain @ symbol"));

    return ParseResult<Email>.Success(new Email(value));
}
```

#### Example: Shape with Nested Objects

**Trulic:**
```trulic
shape Customer {
  Email: Email
  Age: Integer
  Address: Address
  
  rules {
    check Age >= 18 rejects TooYoung
  }
}
```

**Generated Parser:**
```csharp
public static ParseResult<Customer> ParseCustomer(CustomerDto dto, string path = "customer")
{
    var errors = new List<ParseError>();

    // Parse email
    Email? email = null;
    var emailResult = ParseEmail(dto.Email, $"{path}.email");
    if (!emailResult.IsSuccess)
    {
        errors.AddRange(emailResult.Errors);
    }
    else
    {
        email = emailResult.Value;
    }

    // Parse age
    int? age = null;
    if (dto.Age is null)
    {
        errors.Add(ParseError.MissingRequired($"{path}.age"));
    }
    else if (dto.Age.Value < 18)
    {
        errors.Add(ParseError.OutOfRange($"{path}.age", min: 18));
    }
    else
    {
        age = dto.Age.Value;
    }

    // Parse address (nested)
    Address? address = null;
    var addressResult = ParseAddress(dto.Address, $"{path}.address");
    if (!addressResult.IsSuccess)
    {
        errors.AddRange(addressResult.Errors);
    }
    else
    {
        address = addressResult.Value;
    }

    if (errors.Count > 0)
        return ParseResult<Customer>.Failure(errors);

    return ParseResult<Customer>.Success(new Customer(email!.Value, age!.Value, address!));
}
```

#### Example: Lists with Indexed Paths

**Trulic:**
```trulic
shape Order {
  Items: List<LineItem>
  
  rules {
    check Items.length > 0 rejects EmptyOrder
  }
}
```

**Generated Parser:**
```csharp
public static ParseResult<IReadOnlyList<LineItem>> ParseLineItems(
    List<LineItemDto>? dtos, 
    string path = "items")
{
    if (dtos is null || dtos.Count == 0)
        return ParseResult<IReadOnlyList<LineItem>>.Failure(
            new ParseError(path, "EmptyList", "At least one item is required"));

    var errors = new List<ParseError>();
    var items = new List<LineItem>();

    for (int i = 0; i < dtos.Count; i++)
    {
        var itemResult = ParseLineItem(dtos[i], $"{path}[{i}]");
        if (!itemResult.IsSuccess)
        {
            errors.AddRange(itemResult.Errors);
        }
        else
        {
            items.Add(itemResult.Value!);
        }
    }

    if (errors.Count > 0)
        return ParseResult<IReadOnlyList<LineItem>>.Failure(errors);

    return ParseResult<IReadOnlyList<LineItem>>.Success(items);
}
```

#### Example: Union/Discriminated Types

**Trulic:**
```trulic
union PaymentMethod {
  CreditCard(Last4: String)
  StoreCredit
}
```

**Generated Parser:**
```csharp
public static ParseResult<PaymentMethod> ParsePaymentMethod(
    PaymentMethodDto? dto, 
    string path = "paymentMethod")
{
    if (dto is null)
        return ParseResult<PaymentMethod>.Failure(ParseError.MissingRequired(path));

    if (string.IsNullOrWhiteSpace(dto.Type))
        return ParseResult<PaymentMethod>.Failure(
            new ParseError($"{path}.type", "MissingRequired", "Payment method type is required"));

    return dto.Type.ToLowerInvariant() switch
    {
        "creditcard" => ParseCreditCardPayment(dto, path),
        "storecredit" => ParseResult<PaymentMethod>.Success(new PaymentMethod.StoreCredit()),
        _ => ParseResult<PaymentMethod>.Failure(
            ParseError.UnknownUnionTag($"{path}.type", dto.Type))
    };
}

private static ParseResult<PaymentMethod> ParseCreditCardPayment(
    PaymentMethodDto dto, 
    string path)
{
    if (string.IsNullOrWhiteSpace(dto.Last4))
        return ParseResult<PaymentMethod>.Failure(
            new ParseError($"{path}.last4", "MissingRequired", 
                "Last 4 digits are required for credit card payment"));

    return ParseResult<PaymentMethod>.Success(
        new PaymentMethod.CreditCard(dto.Last4));
}
```

### Phase 3: Draft Mode Parsers (Optional)

Generate draft parsers for progressive workflows:

```csharp
// Draft type with optional fields
public sealed record CustomerDraft(
    Email? Email,
    int? Age,
    Address? Address
);

// Parser that validates present fields only
public static ParseResult<CustomerDraft> ParseCustomerDraft(
    CustomerDraftDto dto, 
    string path = "customer")
{
    var errors = new List<ParseError>();

    // Email - optional, but if provided must be valid
    Email? email = null;
    if (!string.IsNullOrWhiteSpace(dto.Email))
    {
        var emailResult = ParseEmail(dto.Email, $"{path}.email");
        if (!emailResult.IsSuccess)
        {
            errors.AddRange(emailResult.Errors);
        }
        else
        {
            email = emailResult.Value;
        }
    }
    // No error if email is missing - it's a draft!

    // ... similar for other fields ...

    if (errors.Count > 0)
        return ParseResult<CustomerDraft>.Failure(errors);

    return ParseResult<CustomerDraft>.Success(new CustomerDraft(email, age, address));
}

// Validator for promoting draft to full type
public static ParseResult<Customer> ValidateCustomerDraftForSubmission(
    CustomerDraft draft, 
    string path = "customer")
{
    var errors = new List<ParseError>();

    if (draft.Email is null)
        errors.Add(ParseError.MissingRequired($"{path}.email"));

    if (draft.Age is null)
        errors.Add(ParseError.MissingRequired($"{path}.age"));

    if (draft.Address is null)
        errors.Add(ParseError.MissingRequired($"{path}.address"));

    if (errors.Count > 0)
        return ParseResult<Customer>.Failure(errors);

    return ParseResult<Customer>.Success(
        new Customer(draft.Email.Value, draft.Age.Value, draft.Address));
}
```

## Error Code Standards

Define standard error codes used across all parsers:

| Code | Description | Metadata |
|------|-------------|----------|
| `MissingRequired` | Required field not provided | None |
| `InvalidFormat` | Value doesn't match expected format | `{ format: string }` (optional) |
| `OutOfRange` | Value outside allowed range | `{ min?: number, max?: number }` |
| `InvalidEmail` | Email-specific validation | None |
| `InvalidZip` | ZIP code-specific validation | None |
| `InvalidGuid` | GUID-specific validation | None |
| `UnknownUnionTag` | Unknown discriminator in union | `{ tag: string }` |
| `EmptyList` | List is empty when items required | None |

## Path Format Standards

Use JSONPath-style notation:
- Simple fields: `customer.email`
- Nested objects: `customer.address.zip`
- List elements: `items[2].product.price`
- Union variants: `paymentMethod.type`, `paymentMethod.last4`

## Integration Points

### 1. Compiler AST Analysis

When processing Trulic types, identify:
- Exported/public types (those that need parsers)
- Type structure (fields, constraints, nesting)
- Validation rules (`check` blocks)
- Union variants and discriminators

### 2. DTO Generation

Generate corresponding DTO types with:
- Nullable fields for all properties
- Simple primitive types (no domain types)
- Discriminator fields for unions (`Type` property)

Example:
```csharp
// From: shape Order { Id: Uuid, Email: Email, Items: List<LineItem> }
// Generate:
public sealed record OrderDto(
    string? Id,
    string? Email,
    List<LineItemDto>? Items
);
```

### 3. Parser Function Generation

For each exported type `T`:
1. Generate `ParseT(TDto dto, string path = "t")`
2. Generate `ParseTDraft(TDraftDto dto, string path = "t")` (optional)
3. Generate `ValidateTDraftForSubmission(TDraft draft, string path = "t")` (optional)

### 4. Output Organization

```
Generated/
  Domain/
    Email.cs                    // Domain type (fail-fast)
    Customer.cs                 // Domain type (fail-fast)
    Order.cs                    // Domain type (fail-fast)
  Parsing/
    ParseError.cs               // Shared error type
    ParseResult.cs              // Shared result type
    Dtos.cs                     // All DTO types
    EmailParser.cs              // ParseEmail(...)
    CustomerParser.cs           // ParseCustomer(...), ParseCustomerDraft(...)
    OrderParser.cs              // ParseOrder(...), ParseOrderDraft(...)
    TrulicParsers.cs            // Static facade class with all parsers
```

## Testing Strategy

Generate tests alongside parsers:

```csharp
[TestFixture]
public class OrderParserTests
{
    [Test]
    public void ParseOrder_ValidInput_ReturnsSuccess()
    {
        var dto = new OrderDto(...);
        var result = TrulicParsers.ParseOrder(dto);
        
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.Not.Null);
    }

    [Test]
    public void ParseOrder_InvalidEmail_ReturnsError()
    {
        var dto = new OrderDto(Email: "bad-email", ...);
        var result = TrulicParsers.ParseOrder(dto);
        
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Errors, Has.Some.Matches<ParseError>(
            e => e.Path == "order.email" && e.Code == "InvalidEmail"));
    }

    [Test]
    public void ParseOrder_MultipleErrors_AccumulatesAll()
    {
        var dto = new OrderDto(
            Email: "bad-email",
            Items: new List<LineItemDto> {
                new(Quantity: -5, ...)
            }
        );
        var result = TrulicParsers.ParseOrder(dto);
        
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Errors.Count, Is.GreaterThanOrEqualTo(2));
    }
}
```

## Performance Considerations

1. **Early Exit for Type Safety**: If a required nested object is null, don't attempt to parse it
2. **Lazy Allocation**: Create error list only when first error encountered
3. **Efficient Path Building**: Use `$"{basePath}.{fieldName}"` for clarity, consider string builder for very deep nesting
4. **Minimal Allocations**: Reuse validation logic from domain types where possible

## Future Enhancements

1. **Localization**: Message templates with parameter substitution
2. **Async Parsing**: Support for async validation (external API calls)
3. **Partial Parsing**: Return partial results with errors
4. **Custom Validators**: Allow user-defined parsers for complex scenarios
5. **Performance Metrics**: Track parsing time and error counts
6. **Error Grouping**: Helper methods to group errors by field/category

## Summary

The accumulating parsers feature:
- ✅ Maintains domain integrity (fail-fast core)
- ✅ Improves UX (all errors at once)
- ✅ Provides stable contracts (consistent error structure)
- ✅ Supports real workflows (draft mode)
- ✅ Integrates seamlessly (generated alongside domain code)
- ✅ Remains testable (generated tests validate parsers)

This makes Trulic suitable for real-world applications while preserving its core correctness guarantees.
