using System.Collections.ObjectModel;
using System.Linq;

namespace Trulic.Compiler.Analysis;

public static class IntrinsicMemberCalls
{
    private static readonly string[] CollectionAndStringNames =
    [
        "union", "intersect", "except", "isSubsetOf",
        "indexOf", "concat", "zip", "groupBy",
        "add", "contains", "containsKey", "get", "set", "remove",
        "map", "filter", "sort", "Distinct", "Flatten", "split", "slice", "startsWith", "endsWith",
        "Trim", "replace", "join", "equalsIgnoringCase",
        "fold", "reduce", "any", "all",
        "sum", "count", "min", "max",
        "FirstOrNone", "LastOrNone", "Length", "Text",
        "take", "drop", "Reverse",
        "Keys", "Values", "Entries",
        "IsAsciiDigit", "IsAsciiLetter", "IsAsciiLetterOrDigit", "IsAsciiHexDigit",
        "toLower", "toUpper", "toDecimalExact", "toIntegerExact",
        "mod", "rem",
    ];

    private static readonly HashSet<string> Names =
        new(CollectionAndStringNames.Concat(TemporalMembers.CallNames), StringComparer.Ordinal);

    private static readonly HashSet<string> BooleanResults = new(StringComparer.Ordinal)
    {
        "IsAsciiDigit", "IsAsciiLetter", "IsAsciiLetterOrDigit", "IsAsciiHexDigit",
        "isSubsetOf", "contains", "containsKey", "startsWith", "endsWith", "equalsIgnoringCase",
        "any", "all",
    };

    private static readonly HashSet<string> ZeroArity = new(StringComparer.Ordinal)
    {
        "FirstOrNone", "LastOrNone", "Distinct", "Flatten", "Length", "Text", "Reverse", "Trim",
        "Keys", "Values", "Entries",
        "IsAsciiDigit", "IsAsciiLetter", "IsAsciiLetterOrDigit", "IsAsciiHexDigit",
    };

    private static readonly HashSet<string> Universal = new(StringComparer.Ordinal)
    {
        "Text",
    };

    private static readonly ReadOnlyCollection<string> NamesView =
        new(Names.ToList());

    private static readonly ReadOnlyCollection<string> BooleanResultsView =
        new(BooleanResults.ToList());

    private static readonly ReadOnlyCollection<string> ZeroArityView =
        new(ZeroArity.ToList());

    private static readonly ReadOnlyCollection<string> UniversalView =
        new(Universal.ToList());

    public static bool IsReserved(string name) => Names.Contains(name);

    public static bool BooleanResult(string? name) => name is not null && BooleanResults.Contains(name);

    public static IReadOnlyCollection<string> BooleanResultNames => BooleanResultsView;

    public static bool ZeroArgument(string? name) => name is not null && ZeroArity.Contains(name);

    public static IReadOnlyCollection<string> ZeroArgumentNames => ZeroArityView;

    public static bool UniversalProjection(string? name) =>
        name is not null && Universal.Contains(name);

    public static IReadOnlyCollection<string> UniversalProjectionNames => UniversalView;

    public static IReadOnlyCollection<string> All => NamesView;

}
