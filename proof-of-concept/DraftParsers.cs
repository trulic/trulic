namespace Trulic.Parsing.Examples;

using static Trulic.Parsing.Examples.DomainTypes;
using static Trulic.Parsing.Examples.Dtos;

/// <summary>
/// Draft mode parsers support progressive validation for UX workflows.
/// Fields can be optional, and parsing distinguishes between "missing" and "invalid".
/// This is ideal for save-draft functionality, step-based wizards, and partial form submission.
/// </summary>
public static class DraftParsers
{
    /// <summary>
    /// Draft DTO for customer - all fields optional for progressive collection.
    /// </summary>
    public sealed record CustomerDraftDto(
        string? Email,
        int? Age,
        AddressDto? Address
    );

    /// <summary>
    /// Draft DTO for order - allows partial data.
    /// </summary>
    public sealed record OrderDraftDto(
        string? Id,
        string? CustomerEmail,
        List<LineItemDto>? Items,
        string? Status,
        PaymentMethodDto? PaymentMethod
    );

    /// <summary>
    /// Parses a draft customer, treating all fields as optional but validating present values.
    /// Returns errors for invalid values but NOT for missing values (unless marked required).
    /// </summary>
    public static ParseResult<CustomerDraft> ParseCustomerDraft(
        CustomerDraftDto dto, 
        string path = "customer")
    {
        var errors = new List<ParseError>();

        // Email - optional, but if provided must be valid
        Email? email = null;
        if (!string.IsNullOrWhiteSpace(dto.Email))
        {
            var emailResult = GeneratedParsers.ParseEmail(dto.Email, $"{path}.email");
            if (!emailResult.IsSuccess)
            {
                errors.AddRange(emailResult.Errors);
            }
            else
            {
                email = emailResult.Value;
            }
        }

        // Age - optional, but if provided must be valid
        int? age = null;
        if (dto.Age.HasValue)
        {
            if (dto.Age.Value < 18)
            {
                errors.Add(ParseError.OutOfRange($"{path}.age", min: 18));
            }
            else
            {
                age = dto.Age.Value;
            }
        }

        // Address - optional, but if provided must be valid
        Address? address = null;
        if (dto.Address is not null)
        {
            var addressResult = GeneratedParsers.ParseAddress(dto.Address, $"{path}.address");
            if (!addressResult.IsSuccess)
            {
                errors.AddRange(addressResult.Errors);
            }
            else
            {
                address = addressResult.Value;
            }
        }

        if (errors.Count > 0)
            return ParseResult<CustomerDraft>.Failure(errors);

        return ParseResult<CustomerDraft>.Success(new CustomerDraft(email, age, address));
    }

    /// <summary>
    /// Parses a draft order, allowing partial data.
    /// Validates only the fields that are present.
    /// </summary>
    public static ParseResult<OrderDraft> ParseOrderDraft(
        OrderDraftDto dto, 
        string path = "order")
    {
        var errors = new List<ParseError>();

        // ID - optional in draft
        Guid? id = null;
        if (!string.IsNullOrWhiteSpace(dto.Id))
        {
            if (!Guid.TryParse(dto.Id, out var parsedId))
            {
                errors.Add(new ParseError($"{path}.id", "InvalidGuid", "Invalid GUID format"));
            }
            else
            {
                id = parsedId;
            }
        }

        // Email - optional but must be valid if present
        Email? email = null;
        if (!string.IsNullOrWhiteSpace(dto.CustomerEmail))
        {
            var emailResult = GeneratedParsers.ParseEmail(dto.CustomerEmail, $"{path}.customerEmail");
            if (!emailResult.IsSuccess)
            {
                errors.AddRange(emailResult.Errors);
            }
            else
            {
                email = emailResult.Value;
            }
        }

        // Items - optional in draft, but if present must be valid
        IReadOnlyList<LineItem>? items = null;
        if (dto.Items is not null && dto.Items.Count > 0)
        {
            var itemsResult = GeneratedParsers.ParseLineItems(dto.Items, $"{path}.items");
            if (!itemsResult.IsSuccess)
            {
                errors.AddRange(itemsResult.Errors);
            }
            else
            {
                items = itemsResult.Value;
            }
        }

        // Status - optional in draft
        OrderStatus? status = null;
        if (!string.IsNullOrWhiteSpace(dto.Status))
        {
            status = dto.Status.ToLowerInvariant() switch
            {
                "draft" => new OrderStatus.Draft(),
                _ => null
            };

            if (status is null)
            {
                errors.Add(ParseError.UnknownUnionTag($"{path}.status", dto.Status));
            }
        }

        // Payment - optional in draft
        PaymentMethod? paymentMethod = null;
        if (dto.PaymentMethod is not null)
        {
            var pmResult = GeneratedParsers.ParsePaymentMethod(dto.PaymentMethod, $"{path}.paymentMethod");
            if (!pmResult.IsSuccess)
            {
                errors.AddRange(pmResult.Errors);
            }
            else
            {
                paymentMethod = pmResult.Value;
            }
        }

        if (errors.Count > 0)
            return ParseResult<OrderDraft>.Failure(errors);

        return ParseResult<OrderDraft>.Success(
            new OrderDraft(id, email, items, status, paymentMethod));
    }

    /// <summary>
    /// Validates that a draft can be promoted to a full order.
    /// Returns "MissingRequired" errors for fields that must be present.
    /// </summary>
    public static ParseResult<Order> ValidateOrderDraftForSubmission(
        OrderDraft draft, 
        string path = "order")
    {
        var errors = new List<ParseError>();

        if (draft.Id is null)
            errors.Add(ParseError.MissingRequired($"{path}.id"));

        if (draft.CustomerEmail is null)
            errors.Add(ParseError.MissingRequired($"{path}.customerEmail"));

        if (draft.Items is null || draft.Items.Count == 0)
            errors.Add(new ParseError($"{path}.items", "EmptyList", "At least one item is required"));

        if (draft.Status is null)
            errors.Add(ParseError.MissingRequired($"{path}.status"));

        if (errors.Count > 0)
            return ParseResult<Order>.Failure(errors);

        // All required fields present, create full order
        return ParseResult<Order>.Success(
            new Order(
                draft.Id!.Value,
                draft.CustomerEmail!.Value,
                draft.Items!,
                draft.Status!,
                draft.PaymentMethod
            ));
    }

    /// <summary>
    /// Draft customer with optional fields.
    /// </summary>
    public sealed record CustomerDraft(
        Email? Email,
        int? Age,
        Address? Address
    );

    /// <summary>
    /// Draft order with optional fields.
    /// </summary>
    public sealed record OrderDraft(
        Guid? Id,
        Email? CustomerEmail,
        IReadOnlyList<LineItem>? Items,
        OrderStatus? Status,
        PaymentMethod? PaymentMethod
    );
}
