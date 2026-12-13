using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Ast;

public record TypeRef(
    string Name,
    IReadOnlyList<TypeRef> TypeArgs,
    SourceLocation Location
) : AstNode(Location)
{
    public static TypeRef Simple(string name) =>
        new(name, Array.Empty<TypeRef>(), new SourceLocation(0, 0));

    public static TypeRef Simple(string name, SourceLocation location) =>
        new(name, Array.Empty<TypeRef>(), location);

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

    public string Format()
    {
        if (TypeArgs.Count == 0)
            return Name;

        var args = string.Join(", ", TypeArgs.Select(a => a.Format()));
        return $"{Name}<{args}>";
    }
}
