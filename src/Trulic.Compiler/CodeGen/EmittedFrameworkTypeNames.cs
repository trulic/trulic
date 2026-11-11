namespace Trulic.Compiler.CodeGen;

/// <summary>Framework types and members that generated C# names directly.</summary>
internal static class EmittedFrameworkTypeNames
{
    internal const string Activator = "global::System.Activator";
    internal const string Attribute = "global::System.Attribute";
    internal const string AttributeTargets = "global::System.AttributeTargets";
    internal const string AttributeUsageAttribute = "global::System.AttributeUsageAttribute";
    internal const string ArgumentException = "global::System.ArgumentException";
    internal const string ArgumentNullException = "global::System.ArgumentNullException";
    internal const string Array = "global::System.Array";
    internal const string BigInteger = "global::System.Numerics.BigInteger";
    internal const string TypeCode = "global::System.TypeCode";
    internal const string Half = "global::System.Half";
    internal const string NFloat = "global::System.Runtime.InteropServices.NFloat";
    internal const string Complex = "global::System.Numerics.Complex";
    internal const string Int128 = "global::System.Int128";
    internal const string UInt128 = "global::System.UInt128";
    internal const string NumberBase = "global::System.Numerics.INumberBase";
    internal const string Convert = "global::System.Convert";
    internal const string DateOnly = "global::System.DateOnly";
    internal const string DateTime = "global::System.DateTime";
    internal const string DateTimeOffset = "global::System.DateTimeOffset";
    internal const string DateTimeStyles = "global::System.Globalization.DateTimeStyles";
    internal const string Dictionary = "global::System.Collections.Generic.Dictionary";
    internal const string DictionaryEntry = "global::System.Collections.DictionaryEntry";
    internal const string Action = "global::System.Action";
    internal const string Encoding = "global::System.Text.Encoding";
    internal const string ExcludeFromCodeCoverageAttribute =
        "global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage";
    internal const string Exception = "global::System.Exception";
    internal const string Guid = "global::System.Guid";
    internal const string FormatException = "global::System.FormatException";
    internal const string Func = "global::System.Func";
    internal const string IComparable = "global::System.IComparable";
    internal const string IReadOnlyDictionary = "global::System.Collections.Generic.IReadOnlyDictionary";
    internal const string IReadOnlyList = "global::System.Collections.Generic.IReadOnlyList";
    internal const string IEnumerable = "global::System.Collections.Generic.IEnumerable";
    internal const string IDictionary = "global::System.Collections.Generic.IDictionary";
    internal const string NonGenericIDictionary = "global::System.Collections.IDictionary";
    internal const string NonGenericIEnumerable = "global::System.Collections.IEnumerable";
    internal const string ImmutableDictionary = "global::System.Collections.Immutable.ImmutableDictionary";
    internal const string InvariantCulture = "global::System.Globalization.CultureInfo.InvariantCulture";
    internal const string InvalidOperationException = "global::System.InvalidOperationException";
    internal const string LinqEnumerable = "global::System.Linq.Enumerable";
    internal const string NumberStyles = "global::System.Globalization.NumberStyles";
    internal const string StrongBox = "global::System.Runtime.CompilerServices.StrongBox";
    internal const string NotSupportedException = "global::System.NotSupportedException";
    internal const string KeyValuePair = "global::System.Collections.Generic.KeyValuePair";
    internal const string List = "global::System.Collections.Generic.List";
    internal const string StringBuilder = "global::System.Text.StringBuilder";
    internal const string ReadOnlySpan = "global::System.ReadOnlySpan";
    internal const string MemoryStream = "global::System.IO.MemoryStream";
    internal const string JsonElement = "global::System.Text.Json.JsonElement";
    internal const string JsonProperty = "global::System.Text.Json.JsonProperty";
    internal const string JsonValueKind = "global::System.Text.Json.JsonValueKind";
    internal const string JsonConverterAttribute = "global::System.Text.Json.Serialization.JsonConverterAttribute";
    internal const string JsonConverterOf = "global::System.Text.Json.Serialization.JsonConverter";
    internal const string JsonConverterFactory = "global::System.Text.Json.Serialization.JsonConverterFactory";
    internal const string JsonDocument = "global::System.Text.Json.JsonDocument";
    internal const string JsonException = "global::System.Text.Json.JsonException";
    internal const string JsonSerializer = "global::System.Text.Json.JsonSerializer";
    internal const string JsonSerializerOptions = "global::System.Text.Json.JsonSerializerOptions";
    internal const string Utf8JsonReader = "global::System.Text.Json.Utf8JsonReader";
    internal const string Utf8JsonWriter = "global::System.Text.Json.Utf8JsonWriter";
    internal const string IEquatable = "global::System.IEquatable";
    internal const string Type = "global::System.Type";
    internal const string TimeOnly = "global::System.TimeOnly";
    internal const string TimeSpan = "global::System.TimeSpan";

    internal static IReadOnlyCollection<string> Owned =>
    [
        Action,
        Activator,
        Attribute,
        AttributeTargets,
        AttributeUsageAttribute,
        ArgumentException,
        ArgumentNullException,
        Array,
        Convert,
        BigInteger,
        TypeCode,
        Half,
        NFloat,
        Complex,
        Int128,
        UInt128,
        NumberBase,
        DateOnly,
        DateTime,
        DateTimeOffset,
        DateTimeStyles,
        Dictionary,
        DictionaryEntry,
        Encoding,
        ExcludeFromCodeCoverageAttribute,
        Exception,
        FormatException,
        Func,
        Guid,
        IComparable,
        IReadOnlyDictionary,
        IReadOnlyList,
        IEnumerable,
        IDictionary,
        NonGenericIDictionary,
        NonGenericIEnumerable,
        ImmutableDictionary,
        InvariantCulture,
        InvalidOperationException,
        KeyValuePair,
        List,
        LinqEnumerable,
        NumberStyles,
        NotSupportedException,
        StrongBox,
        StringBuilder,
        MemoryStream,
        ReadOnlySpan,
        JsonElement,
        JsonProperty,
        JsonValueKind,
        JsonConverterAttribute,
        JsonConverterOf,
        JsonConverterFactory,
        JsonDocument,
        JsonException,
        JsonSerializer,
        JsonSerializerOptions,
        Utf8JsonReader,
        Utf8JsonWriter,
        IEquatable,
        Type,
        TimeOnly,
        TimeSpan,
    ];
}
