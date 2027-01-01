using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ReaderPage
{
    internal sealed record TypeMeaning(string Short, string Plural, string Description);

    internal static TypeMeaning? Meaning(DocTypeText? type)
    {
        if (type?.Parts is [{ Target: null } part]) return Scalar(part.Text);
        if (type?.Parts is not [{ Target: null } head, { Text: "<" }, { Target: null } item, { Text: ">" }]
            || Scalar(item.Text) is not { } element) return null;
        return head.Text switch
        {
            "Set" => new($"set of {element.Plural}", $"sets of {element.Plural}", $"A set of distinct {element.Plural}"),
            "List" => new($"list of {element.Plural}", $"lists of {element.Plural}", $"An ordered list of {element.Plural}"),
            "Option" => new($"optional {element.Short}", $"optional {element.Plural}", $"An optional value. {element.Description}"),
            _ => null,
        };
    }

    private static TypeMeaning? Scalar(string type) => type switch
    {
        "Integer" => new("whole number", "whole numbers", "A whole number with no fractional part"),
        "Rational" => new("exact number", "exact numbers", "An exact number that can include fractions such as 1/3"),
        "Decimal" => new("decimal number", "decimal numbers", "A number with up to 28 decimal places and a limited range"),
        "String" => new("text", "text values", "A sequence of characters"),
        "Boolean" => new("true or false", "true or false values", "Either true or false"),
        "Date" => new("calendar date", "calendar dates", "A calendar date without a time of day"),
        "Time" => new("time of day", "times of day", "A time of day without a date"),
        "Instant" => new("point in time", "points in time", "One point in time, independent of the time zone"),
        "LocalDateTime" => new("local date and time", "local dates and times", "A date and time without a time zone"),
        "Duration" => new("elapsed time", "durations", "A fixed amount of time"),
        "CalendarDuration" => new("calendar interval", "calendar intervals", "An interval measured in calendar units"),
        "DayOfWeek" => new("day of the week", "days of the week", "A day from Monday through Sunday"),
        "Uuid" => new("identifier", "identifiers", "A 128-bit identifier"),
        "Bytes" => new("binary data", "byte sequences", "A sequence of bytes"),
        "Zone" => new("time zone", "time zones", "A time zone for local dates and times"),
        "Locale" => new("locale", "locales", "A language and its regional conventions"),
        "Collation" => new("text sort order", "text sort orders", "The order for text comparisons"),
        _ => null,
    };
}
