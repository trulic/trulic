using System;
using System.Globalization;
using System.Linq;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Analysis;

public static class HostInstantFormats
{
    public static DateTimeStyles ParseStyles => TrulicJson.InstantStyles;

    public enum Verdict
    {
        Zoned,

        ZoneMissing,

        NotAnInstant,
    }

    public static Verdict Classify(string? text) =>
        TrulicJson.TryInstant(text, out _, out var code) ? Verdict.Zoned
        : code == "MissingTimeZone" ? Verdict.ZoneMissing : Verdict.NotAnInstant;

    public static string RenderCSharpStyles(string typeName) =>
        string.Join(" | ", ParseStyles.ToString()
            .Split(FlagSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(flag => typeName + "." + flag));

    private static readonly string[] FlagSeparator = { ", " };
}
