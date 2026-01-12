# Trulic Accumulating Parsers - Proof of Concept

This directory contains a proof-of-concept implementation of the **"Parse, don't validate"** pattern for Trulic boundary code.

## Overview

Trulic's correct-by-construction domain model is ideal for the domain core, where invalid states should not exist. However, **UX forms, public APIs, batch imports, and configuration workflows** need accumulated error reporting (multiple issues per request).

This implementation demonstrates generating boundary parsers that:
- Convert raw/partial DTOs into valid Trulic domain types
- **Accumulate ALL validation errors** across the entire object graph
- Return structured, stable error contracts
- Support both strict and draft modes
- Keep the domain core fail-fast and invariant-safe

## Key Design Principles

### 1. Parse, Don't Validate

Instead of validating primitives inside the domain, we **parse** raw input at the boundary:

```csharp
// ❌ Old way: validate inside domain (fail-fast, one error at a time)
public Order CreateOrder(string email, ...) {
    if (!IsValidEmail(email)) throw new ValidationException("Invalid email");
    // User fixes email, tries again, finds next error...
}

// ✅ New way: parse at boundary (accumulate all errors)
var result = ParseOrder(dto);
if (!result.IsSuccess) {
    return BadRequest(result.Errors); // All errors at once!
}
var order = result.Value; // Guaranteed valid
```

### 2. Separation of Concerns

- **Domain Core**: Remains fail-fast, correct-by-construction, with invariant-safe types
- **Boundary Layer**: Accumulates errors for UX/API consumers
- **No Compromise**: Domain semantics unchanged, boundaries become usable

### 3. Stable Error Contracts

Every parse error includes:
- **Path**: JSONPath-style location (e.g., `customer.address.zip`, `items[2].price`)
- **Code**: Stable error code (e.g., `InvalidEmail`, `OutOfRange`, `MissingRequired`)
- **Message**: Optional human-readable message (for localization)
- **Meta**: Optional metadata (e.g., min/max values, expected format)

## File Structure

### Core Types
- **`ParseError.cs`**: Single validation error with path, code, message, and metadata
- **`ParseResult.cs`**: Result type containing either a validated value or accumulated errors

### Example Domain & DTOs
- **`ExampleTypes.cs`**: Domain types (Email, Money, Order, etc.) and raw DTOs

### Generated Parsers
- **`GeneratedParsers.cs`**: Accumulating parsers for all domain types
  - Simple aliases (Email, Money, Quantity, etc.)
  - Nested shapes (Address, Customer, Product)
  - Lists with indexed errors (LineItems)
  - Unions/discriminated types (PaymentMethod, OrderStatus)
  - Full object graphs (Order)

### Draft Mode Support
- **`DraftParsers.cs`**: Progressive validation for stepped workflows
  - Optional fields (validates only what's present)
  - Distinguishes "missing" vs "invalid"
  - Supports save-draft functionality

### Usage Examples
- **`UsageExamples.cs`**: Real-world integration patterns
  - API endpoints with error responses
  - UX form validation with field-level feedback
  - Batch imports with per-record error reporting
  - Configuration validation
  - Draft workflows

### Tests
- **`AccumulatingParserTests.cs`**: Comprehensive test suite
  - Simple alias parsing
  - Nested shape parsing with accumulated errors
  - List parsing with indexed error paths
  - Union parsing with variant handling
  - Full object graph validation

## Usage Examples

### Example 1: API Endpoint

```csharp
public IActionResult CreateOrder([FromBody] OrderDto dto)
{
    var parsed = GeneratedParsers.ParseOrder(dto);

    if (!parsed.IsSuccess)
        return BadRequest(new { errors = parsed.Errors });

    // Domain function receives guaranteed-valid order
    var result = OrderDomain.PlaceOrder(parsed.Value!);
    return Ok(result);
}
```

**Error Response:**
```json
{
  "errors": [
    { "path": "order.customerEmail", "code": "InvalidEmail" },
    { "path": "order.items[0].quantity", "code": "OutOfRange", "meta": { "min": 1 } },
    { "path": "order.items[1].product.price", "code": "OutOfRange", "meta": { "min": 0 } }
  ]
}
```

### Example 2: UX Form with Draft Mode

```csharp
// Step 1: Save partial draft (validates only present fields)
public IActionResult SaveDraft([FromBody] OrderDraftDto dto)
{
    var parsed = DraftParsers.ParseOrderDraft(dto);
    
    if (!parsed.IsSuccess)
        return BadRequest(parsed.Errors); // Only errors for invalid data
    
    await SaveDraftAsync(parsed.Value);
    return Ok(new { message = "Draft saved" });
}

// Step 2: Submit completed order (requires all fields)
public IActionResult SubmitOrder([FromBody] OrderDraftDto dto)
{
    var draftParsed = DraftParsers.ParseOrderDraft(dto);
    if (!draftParsed.IsSuccess)
        return BadRequest(draftParsed.Errors);
    
    var submitParsed = DraftParsers.ValidateOrderDraftForSubmission(draftParsed.Value!);
    if (!submitParsed.IsSuccess)
        return BadRequest(submitParsed.Errors); // Missing required fields
    
    var result = OrderDomain.PlaceOrder(submitParsed.Value!);
    return Ok(result);
}
```

### Example 3: Batch Import

```csharp
public IActionResult ImportOrders([FromBody] List<OrderDto> dtos)
{
    var results = dtos.Select((dto, index) => {
        var parsed = GeneratedParsers.ParseOrder(dto, $"orders[{index}]");
        return new {
            Index = index,
            Success = parsed.IsSuccess,
            Errors = parsed.Errors
        };
    });
    
    return Ok(new {
        Total = dtos.Count,
        Successful = results.Count(r => r.Success),
        Failed = results.Count(r => !r.Success),
        Results = results
    });
}
```

## Error Accumulation Examples

### Nested Objects
```csharp
var dto = new CustomerDto(
    Email: "bad-email",           // Error 1
    Age: 15,                       // Error 2 (min: 18)
    Address: new AddressDto(
        Street: null,              // Error 3
        Zip: "invalid"             // Error 4
    )
);

var result = ParseCustomer(dto);
// result.Errors contains all 4 errors:
// - customer.email: InvalidEmail
// - customer.age: OutOfRange
// - customer.address.street: MissingRequired
// - customer.address.zip: InvalidZip
```

### Lists with Indices
```csharp
var dto = new OrderDto(
    Items: new List<LineItemDto> {
        new(Product: validProduct, Quantity: 5),      // OK
        new(Product: null, Quantity: -1),             // Errors at items[1]
        new(Product: invalidProduct, Quantity: null)  // Errors at items[2]
    }
);

var result = ParseOrder(dto);
// result.Errors includes:
// - order.items[1].product: MissingRequired
// - order.items[1].quantity: OutOfRange
// - order.items[2].product.sku: InvalidSku
// - order.items[2].quantity: MissingRequired
```

### Union Variants
```csharp
var dto = new PaymentMethodDto(Type: "bitcoin", Last4: null);

var result = ParsePaymentMethod(dto);
// result.Errors:
// - paymentMethod.type: UnknownUnionTag (meta: { tag: "bitcoin" })
```

## Design Notes

### Path Format

Paths use JSONPath-ish notation for consistency:
- Simple fields: `customer.email`
- Nested objects: `customer.address.zip`
- List elements: `items[2].product.price`
- Union variants: `paymentMethod.type`, `paymentMethod.last4`

### Error Codes

Standard error codes across all parsers:
- **`MissingRequired`**: Required field not provided
- **`InvalidFormat`**: Value doesn't match expected format
- **`OutOfRange`**: Value outside allowed range (includes min/max in meta)
- **`InvalidEmail`**: Email-specific validation
- **`InvalidZip`**: ZIP code-specific validation
- **`UnknownUnionTag`**: Unknown discriminator/variant in union type
- **`EmptyList`**: List is empty when at least one item required

### Metadata Examples

```csharp
// Out of range with bounds
ParseError.OutOfRange("age", min: 18, max: 120)
// Meta: { "min": 18, "max": 120 }

// Unknown union tag
ParseError.UnknownUnionTag("paymentMethod.type", "bitcoin")
// Meta: { "tag": "bitcoin" }
```

## Integration with Trulic Compiler

When the Trulic compiler is implemented, it would generate:

1. **Domain Types**: Fail-fast, correct-by-construction types (existing behavior)
2. **Parse Functions**: For every exported type:
   ```csharp
   public static ParseResult<Email> ParseEmail(string? value, string path = "email")
   public static ParseResult<Order> ParseOrder(OrderDto dto, string path = "order")
   ```
3. **Draft Parsers**: Optional draft mode functions:
   ```csharp
   public static ParseResult<OrderDraft> ParseOrderDraft(OrderDraftDto dto, string path = "order")
   public static ParseResult<Order> ValidateDraftForSubmission(OrderDraft draft)
   ```

### Generated Code Location

```
Generated/
  Domain/
    Email.cs              // Fail-fast domain type
    Order.cs              // Fail-fast domain type
  Parsing/
    ParseError.cs         // Shared error type
    ParseResult.cs        // Shared result type
    EmailParser.cs        // ParseEmail(...)
    OrderParser.cs        // ParseOrder(...)
    OrderDraftParser.cs   // ParseOrderDraft(...), ValidateDraft(...)
```

## Benefits

### For Product Teams
- **Better UX**: Users see all errors at once, not one at a time
- **Faster Iterations**: Fix all issues in a single round trip
- **Progressive Disclosure**: Draft mode supports multi-step workflows

### For API Consumers
- **Stable Contracts**: Error codes/paths don't change across versions
- **Comprehensive Feedback**: All validation issues in one response
- **Clear Localization**: Message field separates code from display text

### For Operators
- **Batch Import**: Full error reports for every record
- **Config Validation**: See all configuration issues upfront
- **Audit Trails**: Structured errors easy to log/analyze

### For Domain Logic
- **No Compromise**: Domain stays fail-fast and invariant-safe
- **Type Safety**: Parsers return validated domain types
- **Clear Boundaries**: Parsing at edge, invariants in core

## Acceptance Criteria Status

✅ Generated C# includes `ParseError` and `ParseResult<T>`  
✅ Generated `ParseX(dto)` exists for all exported types  
✅ Parsing accumulates errors across full graphs, including lists/unions  
✅ Errors include stable `Path` + `Code`  
✅ Domain semantics unchanged (still correct-by-construction internally)  
✅ Unit tests cover:
  - ✅ Nested shape parsing
  - ✅ List element errors with indices
  - ✅ Union parsing errors (unknown tag / variant mismatch)
  - ✅ Success path

## Next Steps

1. **Integrate into Compiler**: Add code generation for parsers
2. **Extend Standard Library**: Add parsers for built-in types (Email, Url, etc.)
3. **Localization Support**: Message generation infrastructure
4. **Performance**: Optimize for large object graphs
5. **Documentation Generation**: Include parser usage in generated docs

## Notes

- This is a **proof-of-concept** showing the design pattern
- The actual Trulic compiler would generate this code automatically
- The pattern works for any host language (C#, TypeScript, Go, etc.)
- Draft mode is optional but highly useful for real-world UX
