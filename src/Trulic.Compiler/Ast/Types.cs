namespace Trulic.Compiler.Ast;

/// <summary>
/// Reference to a type, possibly with generic arguments.
/// Examples: Integer, List&lt;Order&gt;, Result&lt;T, E&gt;, Option&lt;LocalDateTime&gt;.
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

    /// <summary>
    /// Structural equality on Name + TypeArgs that ignores SourceLocation.
    /// Two references to <c>List&lt;Integer&gt;</c> in different files compare
    /// equal; <c>List&lt;Integer&gt;</c> and <c>List&lt;String&gt;</c> do not.
    /// </summary>
    public static bool StructurallyEquals(TypeRef left, TypeRef right)
    {
        if (!string.Equals(left.Name, right.Name, StringComparison.Ordinal) ||
            left.TypeArgs.Count != right.TypeArgs.Count)
        {
            return false;
        }

        for (var i = 0; i < left.TypeArgs.Count; i++)
        {
            if (!StructurallyEquals(left.TypeArgs[i], right.TypeArgs[i]))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Renders this <see cref="TypeRef"/> in Trulic-native syntax, including any
    /// generic arguments. Examples: <c>Integer</c>, <c>Option&lt;LocalDateTime&gt;</c>,
    /// <c>Result&lt;Order, OrderError&gt;</c>, <c>List&lt;Map&lt;String, Integer&gt;&gt;</c>.
    /// Used by the documentation emitters so the artifact preserves the full
    /// parameterized type shape instead of truncating to the base name.
    /// </summary>
    public string Format()
    {
        if (TypeArgs.Count == 0)
            return Name;

        var args = string.Join(", ", TypeArgs.Select(a => a.Format()));
        return $"{Name}<{args}>";
    }
}
