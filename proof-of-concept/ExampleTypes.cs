namespace Trulic.Parsing.Examples;

using System.Text.RegularExpressions;

/// <summary>
/// Example DTOs representing raw/unvalidated input from external boundaries.
/// These would typically come from API requests, forms, or configuration files.
/// </summary>
public static class Dtos
{
    /// <summary>
    /// Raw customer DTO with potentially invalid data.
    /// </summary>
    public sealed record CustomerDto(
        string? Email,
        int? Age,
        AddressDto? Address
    );

    /// <summary>
    /// Raw address DTO.
    /// </summary>
    public sealed record AddressDto(
        string? Street,
        string? Zip
    );

    /// <summary>
    /// Raw order DTO.
    /// </summary>
    public sealed record OrderDto(
        string? Id,
        string? CustomerEmail,
        List<LineItemDto>? Items,
        string? Status,
        PaymentMethodDto? PaymentMethod
    );

    /// <summary>
    /// Raw line item DTO.
    /// </summary>
    public sealed record LineItemDto(
        ProductDto? Product,
        int? Quantity
    );

    /// <summary>
    /// Raw product DTO.
    /// </summary>
    public sealed record ProductDto(
        string? Sku,
        string? Name,
        decimal? Price,
        List<string>? Tags
    );

    /// <summary>
    /// Raw payment method DTO.
    /// </summary>
    public sealed record PaymentMethodDto(
        string? Type,
        string? Last4
    );
}

/// <summary>
/// Example validated domain types (simplified versions of what would be generated).
/// </summary>
public static class DomainTypes
{
    /// <summary>
    /// Validated email address.
    /// </summary>
    public readonly record struct Email(string Value)
    {
        public static bool IsValid(string value) => 
            !string.IsNullOrWhiteSpace(value) && value.Contains("@");
    }

    /// <summary>
    /// Validated ZIP code.
    /// </summary>
    public readonly record struct ZipCode(string Value)
    {
        public static bool IsValid(string value) => 
            !string.IsNullOrWhiteSpace(value) && 
            Regex.IsMatch(value, @"^\d{5}$");
    }

    /// <summary>
    /// Validated money amount.
    /// </summary>
    public readonly record struct Money(decimal Value)
    {
        public static bool IsValid(decimal value) => value >= 0;
    }

    /// <summary>
    /// Validated quantity.
    /// </summary>
    public readonly record struct Quantity(int Value)
    {
        public static bool IsValid(int value) => value > 0;
    }

    /// <summary>
    /// Validated SKU.
    /// </summary>
    public readonly record struct Sku(string Value)
    {
        public static bool IsValid(string value) => 
            !string.IsNullOrWhiteSpace(value);
    }

    /// <summary>
    /// Validated address.
    /// </summary>
    public sealed record Address(
        string Street,
        ZipCode Zip
    );

    /// <summary>
    /// Validated customer.
    /// </summary>
    public sealed record Customer(
        Email Email,
        int Age,
        Address Address
    );

    /// <summary>
    /// Validated product.
    /// </summary>
    public sealed record Product(
        Sku Sku,
        string Name,
        Money Price,
        IReadOnlyList<string> Tags
    );

    /// <summary>
    /// Validated line item.
    /// </summary>
    public sealed record LineItem(
        Product Product,
        Quantity Quantity
    );

    /// <summary>
    /// Payment method union.
    /// </summary>
    public abstract record PaymentMethod
    {
        public sealed record CreditCard(string Last4) : PaymentMethod;
        public sealed record StoreCredit : PaymentMethod;
    }

    /// <summary>
    /// Order status union.
    /// </summary>
    public abstract record OrderStatus
    {
        public sealed record Draft : OrderStatus;
        public sealed record Confirmed(DateTimeOffset At) : OrderStatus;
        public sealed record Shipped(string TrackingNumber, DateTimeOffset ShippedAt) : OrderStatus;
    }

    /// <summary>
    /// Validated order.
    /// </summary>
    public sealed record Order(
        Guid Id,
        Email CustomerEmail,
        IReadOnlyList<LineItem> Items,
        OrderStatus Status,
        PaymentMethod? PaymentMethod
    );
}
