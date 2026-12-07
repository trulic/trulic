using System;
using System.Globalization;
using System.Linq;
using Trulic.Runtime;

namespace Trulic.Compiler.Analysis;

/// <summary>Classifies instant text through the reader shared with the host boundary.</summary>
public static class HostInstantFormats
{
    /// <summary>The styles that read an instant from a zoned text.</summary>
    public static DateTimeStyles ParseStyles => TrulicJson.InstantStyles;

    /// <summary>The result of classifying a text as an instant.</summary>
    public enum Verdict
    {
        /// <summary>The text names an instant with its own offset.</summary>
        Zoned,

        /// <summary>The text names a local date-time without an offset.</summary>
        ZoneMissing,

        /// <summary>The text matches neither form.</summary>
        NotAnInstant,
    }

    /// <summary>Identify the boundary rule's result for a text.</summary>
    public static Verdict Classify(string? text) =>
        TrulicJson.TryInstant(text, out _, out var code) ? Verdict.Zoned
        : code == "MissingTimeZone" ? Verdict.ZoneMissing : Verdict.NotAnInstant;

    /// <summary>The instant styles as an emitted C# expression.</summary>
    public static string RenderCSharpStyles(string typeName) =>
        string.Join(" | ", ParseStyles.ToString()
            .Split(FlagSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(flag => typeName + "." + flag));

    private static readonly string[] FlagSeparator = { ", " };
}
