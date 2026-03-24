namespace Trulic.Compiler.Ast;

/// <summary>
/// Reference to a type, possibly with generic arguments.
/// Examples: Integer, List&lt;Order&gt;, Result&lt;T, E&gt;, Option&lt;DateTime&gt;.
/// </summary>
public record TypeRef(
    string Name,
    IReadOnlyList<TypeRef> TypeArgs,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>Creates a non-generic type reference with a default location.</summary>
    public static TypeRef Simple(string name) =>
        new(name, Array.Empty<TypeRef>(), new SourceLocation(0, 0));

    /// <summary>Creates a non-generic type reference at the given location.</summary>
    public static TypeRef Simple(string name, SourceLocation location) =>
        new(name, Array.Empty<TypeRef>(), location);
}
