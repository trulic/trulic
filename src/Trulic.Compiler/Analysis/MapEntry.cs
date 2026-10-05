using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The element a <c>Map</c> walks as (#1103): <c>Entry&lt;K, V&gt;</c>, with
/// the field <c>Key</c> of type <c>K</c> and the field <c>Value</c> of type
/// <c>V</c>. A callback over a map receives one, and a walk that gives
/// elements back gives entries. It lowers to the host's
/// <c>KeyValuePair&lt;K, V&gt;</c>, whose members have the same two names.
/// <para>
/// The binder gives the type, and no declaration can write it: the name is not
/// in <see cref="SymbolTable"/>. A module that declares or imports its own
/// <c>Entry</c> keeps that declaration, and its walks keep this type, because
/// a name-keyed scope records no name for an entry
/// (<see cref="Binding.ExpressionTypes.ScopeName(BoundType)"/>). §3.12 states
/// the surface.
/// </para>
/// </summary>
internal static class MapEntry
{
    /// <summary>The name the type has in a diagnostic.</summary>
    public const string TypeName = "Entry";

    /// <summary>The fields of an entry, in order: the member metadata the
    /// binder and the language server both read.</summary>
    public static IReadOnlyList<string> FieldNames { get; } = ["Key", "Value"];

    /// <summary>The entry of a map with these key and value types.</summary>
    public static BoundType Of(BoundType key, BoundType value, SourceLocation location, ModuleAnalysis analysis) =>
        analysis.BuiltInType(TypeName, [key, value], location);

    /// <summary>The type of the field <paramref name="member"/> on an entry,
    /// or null when <paramref name="type"/> is no entry or has no such
    /// field.</summary>
    public static BoundType? FieldOf(BoundType type, string member) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: TypeName }, TypeArguments: [var key, var value] }
            ? member switch
            {
                "Key" => key,
                "Value" => value,
                _ => null,
            }
            : null;
}
