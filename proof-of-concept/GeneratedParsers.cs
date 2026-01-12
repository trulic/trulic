namespace Trulic.Parsing.Examples;

using static Trulic.Parsing.Examples.DomainTypes;
using static Trulic.Parsing.Examples.Dtos;

/// <summary>
/// Generated parsers that convert raw DTOs into validated domain types.
/// These parsers accumulate ALL validation errors before returning.
/// This is the "Parse, don't validate" pattern at the boundary.
/// </summary>
public static class GeneratedParsers
{
    /// <summary>
    /// Parses a raw email string into a validated Email.
    /// </summary>
    public static ParseResult<Email> ParseEmail(string? value, string path = "email")
    {
        if (string.IsNullOrWhiteSpace(value))
            return ParseResult<Email>.Failure(ParseError.MissingRequired(path));

        if (!Email.IsValid(value))
            return ParseResult<Email>.Failure(
                new ParseError(path, "InvalidEmail", "Email must contain @ symbol"));

        return ParseResult<Email>.Success(new Email(value));
    }

    /// <summary>
    /// Parses a raw ZIP code string into a validated ZipCode.
    /// </summary>
    public static ParseResult<ZipCode> ParseZipCode(string? value, string path = "zip")
    {
        if (string.IsNullOrWhiteSpace(value))
            return ParseResult<ZipCode>.Failure(ParseError.MissingRequired(path));

        if (!ZipCode.IsValid(value))
            return ParseResult<ZipCode>.Failure(
                new ParseError(path, "InvalidZip", "ZIP code must be 5 digits"));

        return ParseResult<ZipCode>.Success(new ZipCode(value));
    }

    /// <summary>
    /// Parses a raw money value into validated Money.
    /// </summary>
    public static ParseResult<Money> ParseMoney(decimal? value, string path = "price")
    {
        if (value is null)
            return ParseResult<Money>.Failure(ParseError.MissingRequired(path));

        if (!Money.IsValid(value.Value))
            return ParseResult<Money>.Failure(
                ParseError.OutOfRange(path, min: 0));

        return ParseResult<Money>.Success(new Money(value.Value));
    }

    /// <summary>
    /// Parses a raw quantity value into validated Quantity.
    /// </summary>
    public static ParseResult<Quantity> ParseQuantity(int? value, string path = "quantity")
    {
        if (value is null)
            return ParseResult<Quantity>.Failure(ParseError.MissingRequired(path));

        if (!Quantity.IsValid(value.Value))
            return ParseResult<Quantity>.Failure(
                ParseError.OutOfRange(path, min: 1));

        return ParseResult<Quantity>.Success(new Quantity(value.Value));
    }

    /// <summary>
    /// Parses a raw SKU string into validated Sku.
    /// </summary>
    public static ParseResult<Sku> ParseSku(string? value, string path = "sku")
    {
        if (string.IsNullOrWhiteSpace(value))
            return ParseResult<Sku>.Failure(ParseError.MissingRequired(path));

        if (!Sku.IsValid(value))
            return ParseResult<Sku>.Failure(
                new ParseError(path, "InvalidSku", "SKU cannot be empty"));

        return ParseResult<Sku>.Success(new Sku(value));
    }

    /// <summary>
    /// Parses a raw address DTO into a validated Address.
    /// Accumulates errors across all fields.
    /// </summary>
    public static ParseResult<Address> ParseAddress(AddressDto? dto, string path = "address")
    {
        if (dto is null)
            return ParseResult<Address>.Failure(ParseError.MissingRequired(path));

        var errors = new List<ParseError>();

        // Parse street (required, simple string)
        string? street = null;
        if (string.IsNullOrWhiteSpace(dto.Street))
        {
            errors.Add(ParseError.MissingRequired($"{path}.street"));
        }
        else
        {
            street = dto.Street;
        }

        // Parse ZIP code (validated)
        ZipCode? zip = null;
        var zipResult = ParseZipCode(dto.Zip, $"{path}.zip");
        if (!zipResult.IsSuccess)
        {
            errors.AddRange(zipResult.Errors);
        }
        else
        {
            zip = zipResult.Value;
        }

        // Return accumulated errors or success
        if (errors.Count > 0)
            return ParseResult<Address>.Failure(errors);

        return ParseResult<Address>.Success(new Address(street!, zip!.Value));
    }

    /// <summary>
    /// Parses a raw customer DTO into a validated Customer.
    /// Accumulates errors across all fields including nested objects.
    /// </summary>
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

        // Parse address (nested object)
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

        // Return accumulated errors or success
        if (errors.Count > 0)
            return ParseResult<Customer>.Failure(errors);

        return ParseResult<Customer>.Success(new Customer(email!.Value, age!.Value, address!));
    }

    /// <summary>
    /// Parses a raw product DTO into a validated Product.
    /// </summary>
    public static ParseResult<Product> ParseProduct(ProductDto? dto, string path = "product")
    {
        if (dto is null)
            return ParseResult<Product>.Failure(ParseError.MissingRequired(path));

        var errors = new List<ParseError>();

        // Parse SKU
        Sku? sku = null;
        var skuResult = ParseSku(dto.Sku, $"{path}.sku");
        if (!skuResult.IsSuccess)
        {
            errors.AddRange(skuResult.Errors);
        }
        else
        {
            sku = skuResult.Value;
        }

        // Parse name
        string? name = null;
        if (string.IsNullOrWhiteSpace(dto.Name))
        {
            errors.Add(ParseError.MissingRequired($"{path}.name"));
        }
        else
        {
            name = dto.Name;
        }

        // Parse price
        Money? price = null;
        var priceResult = ParseMoney(dto.Price, $"{path}.price");
        if (!priceResult.IsSuccess)
        {
            errors.AddRange(priceResult.Errors);
        }
        else
        {
            price = priceResult.Value;
        }

        // Parse tags (optional list)
        var tags = dto.Tags ?? new List<string>();

        if (errors.Count > 0)
            return ParseResult<Product>.Failure(errors);

        return ParseResult<Product>.Success(
            new Product(sku!.Value, name!, price!.Value, tags));
    }

    /// <summary>
    /// Parses a raw line item DTO into a validated LineItem.
    /// </summary>
    public static ParseResult<LineItem> ParseLineItem(LineItemDto? dto, string path = "item")
    {
        if (dto is null)
            return ParseResult<LineItem>.Failure(ParseError.MissingRequired(path));

        var errors = new List<ParseError>();

        // Parse product (nested)
        Product? product = null;
        var productResult = ParseProduct(dto.Product, $"{path}.product");
        if (!productResult.IsSuccess)
        {
            errors.AddRange(productResult.Errors);
        }
        else
        {
            product = productResult.Value;
        }

        // Parse quantity
        Quantity? quantity = null;
        var quantityResult = ParseQuantity(dto.Quantity, $"{path}.quantity");
        if (!quantityResult.IsSuccess)
        {
            errors.AddRange(quantityResult.Errors);
        }
        else
        {
            quantity = quantityResult.Value;
        }

        if (errors.Count > 0)
            return ParseResult<LineItem>.Failure(errors);

        return ParseResult<LineItem>.Success(new LineItem(product!, quantity!.Value));
    }

    /// <summary>
    /// Parses a list of line items with indexed error paths.
    /// Demonstrates list parsing with proper error accumulation.
    /// </summary>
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

    /// <summary>
    /// Parses a payment method union from a raw DTO.
    /// Demonstrates union/discriminated union parsing.
    /// </summary>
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
            "creditcard" or "card" => ParseCreditCardPayment(dto, path),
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

        if (dto.Last4.Length != 4)
            return ParseResult<PaymentMethod>.Failure(
                new ParseError($"{path}.last4", "InvalidFormat", 
                    "Last 4 must be exactly 4 characters"));

        return ParseResult<PaymentMethod>.Success(
            new PaymentMethod.CreditCard(dto.Last4));
    }

    /// <summary>
    /// Parses a complete order from a raw DTO.
    /// Demonstrates full object graph parsing with accumulated errors.
    /// </summary>
    public static ParseResult<Order> ParseOrder(OrderDto dto, string path = "order")
    {
        var errors = new List<ParseError>();

        // Parse ID
        Guid? id = null;
        if (string.IsNullOrWhiteSpace(dto.Id))
        {
            errors.Add(ParseError.MissingRequired($"{path}.id"));
        }
        else if (!Guid.TryParse(dto.Id, out var parsedId))
        {
            errors.Add(new ParseError($"{path}.id", "InvalidGuid", "Invalid GUID format"));
        }
        else
        {
            id = parsedId;
        }

        // Parse customer email
        Email? email = null;
        var emailResult = ParseEmail(dto.CustomerEmail, $"{path}.customerEmail");
        if (!emailResult.IsSuccess)
        {
            errors.AddRange(emailResult.Errors);
        }
        else
        {
            email = emailResult.Value;
        }

        // Parse items (list with indexed errors)
        IReadOnlyList<LineItem>? items = null;
        var itemsResult = ParseLineItems(dto.Items, $"{path}.items");
        if (!itemsResult.IsSuccess)
        {
            errors.AddRange(itemsResult.Errors);
        }
        else
        {
            items = itemsResult.Value;
        }

        // Parse status (simplified - just check for draft)
        OrderStatus? status = null;
        if (string.IsNullOrWhiteSpace(dto.Status))
        {
            errors.Add(ParseError.MissingRequired($"{path}.status"));
        }
        else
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

        // Parse payment method (optional)
        PaymentMethod? paymentMethod = null;
        if (dto.PaymentMethod is not null)
        {
            var pmResult = ParsePaymentMethod(dto.PaymentMethod, $"{path}.paymentMethod");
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
            return ParseResult<Order>.Failure(errors);

        return ParseResult<Order>.Success(
            new Order(id!.Value, email!.Value, items!, status!, paymentMethod));
    }
}
