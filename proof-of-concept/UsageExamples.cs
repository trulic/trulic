namespace Trulic.Parsing.Examples;

using Trulic.Parsing;
using static Trulic.Parsing.Examples.Dtos;
using static Trulic.Parsing.Examples.DomainTypes;

/// <summary>
/// Demonstrates how the generated parsers would be used in real applications.
/// Shows integration with APIs, UX forms, and batch imports.
/// </summary>
public static class UsageExamples
{
    /// <summary>
    /// Example 1: API endpoint using accumulating parsers
    /// Returns all validation errors in a single response.
    /// </summary>
    public static object HandleCreateOrderRequest(OrderDto dto)
    {
        // Parse the DTO using generated parser - accumulates ALL errors
        var parseResult = GeneratedParsers.ParseOrder(dto);

        if (!parseResult.IsSuccess)
        {
            // Return stable error contract to API client
            return new
            {
                Success = false,
                Errors = parseResult.Errors.Select(e => new
                {
                    e.Path,
                    e.Code,
                    e.Message,
                    e.Meta
                })
            };
        }

        // Domain logic receives fully validated, type-safe order
        var order = parseResult.Value!;
        
        // Now call domain functions with guaranteed-valid data
        // Domain functions remain fail-fast and invariant-safe
        // var result = OrderDomain.PlaceOrder(order);

        return new
        {
            Success = true,
            Data = new { order.Id, order.CustomerEmail }
        };
    }

    /// <summary>
    /// Example 2: UX form validation with field-level feedback
    /// Returns errors grouped by field for UI display.
    /// </summary>
    public static Dictionary<string, List<string>> ValidateOrderForm(OrderDto dto)
    {
        var parseResult = GeneratedParsers.ParseOrder(dto);
        var fieldErrors = new Dictionary<string, List<string>>();

        foreach (var error in parseResult.Errors)
        {
            if (!fieldErrors.ContainsKey(error.Path))
            {
                fieldErrors[error.Path] = new List<string>();
            }
            
            var message = error.Message ?? error.Code;
            fieldErrors[error.Path].Add(message);
        }

        return fieldErrors;
    }

    /// <summary>
    /// Example 3: Draft mode for progressive forms
    /// Allows saving partial data, validates only what's present.
    /// </summary>
    public static object SaveOrderDraft(DraftParsers.OrderDraftDto dto)
    {
        // Parse draft - only validates fields that are present
        var parseResult = DraftParsers.ParseOrderDraft(dto);

        if (!parseResult.IsSuccess)
        {
            // Only return errors for invalid data, not missing data
            return new
            {
                Success = false,
                Errors = parseResult.Errors
            };
        }

        // Save draft to database
        var draft = parseResult.Value!;
        // await SaveDraftToDatabase(draft);

        return new
        {
            Success = true,
            Message = "Draft saved",
            Draft = draft
        };
    }

    /// <summary>
    /// Example 4: Submit draft with full validation
    /// Validates that draft has all required fields before submission.
    /// </summary>
    public static object SubmitOrderDraft(DraftParsers.OrderDraftDto dto)
    {
        // First parse the draft
        var draftResult = DraftParsers.ParseOrderDraft(dto);
        if (!draftResult.IsSuccess)
        {
            return new
            {
                Success = false,
                Stage = "validation",
                Errors = draftResult.Errors
            };
        }

        // Then validate it's complete for submission
        var submitResult = DraftParsers.ValidateOrderDraftForSubmission(
            draftResult.Value!, "order");

        if (!submitResult.IsSuccess)
        {
            return new
            {
                Success = false,
                Stage = "completeness",
                Errors = submitResult.Errors
            };
        }

        // Now we have a fully valid order
        var order = submitResult.Value!;
        // Process the order...

        return new
        {
            Success = true,
            OrderId = order.Id
        };
    }

    /// <summary>
    /// Example 5: Batch import with error reporting
    /// Processes multiple records, accumulates errors per record.
    /// </summary>
    public static object ImportOrders(List<OrderDto> dtos)
    {
        var results = new List<object>();
        var successCount = 0;
        var errorCount = 0;

        for (int i = 0; i < dtos.Count; i++)
        {
            var parseResult = GeneratedParsers.ParseOrder(dtos[i], $"orders[{i}]");
            
            if (parseResult.IsSuccess)
            {
                successCount++;
                results.Add(new
                {
                    Index = i,
                    Success = true,
                    OrderId = parseResult.Value!.Id
                });
            }
            else
            {
                errorCount++;
                results.Add(new
                {
                    Index = i,
                    Success = false,
                    Errors = parseResult.Errors
                });
            }
        }

        return new
        {
            Total = dtos.Count,
            Successful = successCount,
            Failed = errorCount,
            Results = results
        };
    }

    /// <summary>
    /// Example 6: Config file validation
    /// Validates configuration on load, reports all issues at once.
    /// </summary>
    public static object ValidateConfiguration(OrderDto config)
    {
        var parseResult = GeneratedParsers.ParseOrder(config, "config");

        if (!parseResult.IsSuccess)
        {
            // Pretty-print errors for operator
            var errorReport = string.Join("\n", parseResult.Errors.Select(e =>
                $"  [{e.Code}] {e.Path}: {e.Message ?? e.Code}"
            ));

            return new
            {
                Valid = false,
                Message = $"Configuration has {parseResult.Errors.Count} error(s):\n{errorReport}"
            };
        }

        return new
        {
            Valid = true,
            Message = "Configuration is valid"
        };
    }

    /// <summary>
    /// Example 7: Nested customer validation
    /// Shows accumulation across deeply nested structures.
    /// </summary>
    public static object ValidateCustomer(CustomerDto dto)
    {
        var parseResult = GeneratedParsers.ParseCustomer(dto);

        if (!parseResult.IsSuccess)
        {
            // Group errors by category for better UX
            var errorsByCategory = parseResult.Errors
                .GroupBy(e => e.Path.Split('.')[1]) // Group by first level (email, age, address)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(e => new { e.Path, e.Code, e.Message }).ToList()
                );

            return new
            {
                Success = false,
                ErrorsByField = errorsByCategory
            };
        }

        var customer = parseResult.Value!;
        return new
        {
            Success = true,
            Customer = new
            {
                Email = customer.Email.Value,
                Age = customer.Age,
                Address = new
                {
                    customer.Address.Street,
                    Zip = customer.Address.Zip.Value
                }
            }
        };
    }

    /// <summary>
    /// Example 8: API error response format
    /// Standard error contract for all API endpoints.
    /// </summary>
    public sealed record ApiErrorResponse(
        bool Success,
        string Message,
        List<ApiFieldError> Errors
    );

    public sealed record ApiFieldError(
        string Field,
        string Code,
        string Message,
        object? Details = null
    );

    public static ApiErrorResponse ToApiErrorResponse(ParseResult<Order> parseResult)
    {
        var apiErrors = parseResult.Errors.Select(e => new ApiFieldError(
            Field: e.Path,
            Code: e.Code,
            Message: e.Message ?? GetDefaultMessage(e.Code),
            Details: e.Meta
        )).ToList();

        return new ApiErrorResponse(
            Success: false,
            Message: $"Validation failed with {apiErrors.Count} error(s)",
            Errors: apiErrors
        );
    }

    private static string GetDefaultMessage(string code) => code switch
    {
        "MissingRequired" => "This field is required",
        "InvalidFormat" => "Invalid format",
        "OutOfRange" => "Value is out of range",
        "InvalidEmail" => "Invalid email address",
        "InvalidZip" => "Invalid ZIP code",
        "UnknownUnionTag" => "Unknown option selected",
        _ => "Validation error"
    };
}
