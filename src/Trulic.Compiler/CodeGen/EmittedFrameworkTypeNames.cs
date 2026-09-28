namespace Trulic.Compiler.CodeGen;

/// <summary>Framework types and members that generated C# names directly.</summary>
internal static class EmittedFrameworkTypeNames
{
    internal const string ArgumentException = "global::System.ArgumentException";
    internal const string ArgumentNullException = "global::System.ArgumentNullException";
    internal const string DateOnly = "global::System.DateOnly";
    internal const string DateTime = "global::System.DateTime";
    internal const string DateTimeOffset = "global::System.DateTimeOffset";
    internal const string DateTimeStyles = "global::System.Globalization.DateTimeStyles";
    internal const string Dictionary = "global::System.Collections.Generic.Dictionary";
    internal const string Exception = "global::System.Exception";
    internal const string Guid = "global::System.Guid";
    internal const string IComparable = "global::System.IComparable";
    internal const string IReadOnlyDictionary = "global::System.Collections.Generic.IReadOnlyDictionary";
    internal const string IReadOnlyList = "global::System.Collections.Generic.IReadOnlyList";
    internal const string ImmutableDictionary = "global::System.Collections.Immutable.ImmutableDictionary";
    internal const string InvariantCulture = "global::System.Globalization.CultureInfo.InvariantCulture";
    internal const string KeyValuePair = "global::System.Collections.Generic.KeyValuePair";
    internal const string List = "global::System.Collections.Generic.List";
    internal const string OperationCanceledException = "global::System.OperationCanceledException";
    internal const string StringBuilder = "global::System.Text.StringBuilder";
    internal const string TimeOnly = "global::System.TimeOnly";
    internal const string TimeSpan = "global::System.TimeSpan";

    internal static IReadOnlyCollection<string> Owned =>
    [
        ArgumentException,
        ArgumentNullException,
        DateOnly,
        DateTime,
        DateTimeOffset,
        DateTimeStyles,
        Dictionary,
        Exception,
        Guid,
        IComparable,
        IReadOnlyDictionary,
        IReadOnlyList,
        ImmutableDictionary,
        InvariantCulture,
        KeyValuePair,
        List,
        OperationCanceledException,
        StringBuilder,
        TimeOnly,
        TimeSpan,
    ];
}
