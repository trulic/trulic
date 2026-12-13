using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>How a type is spelled: its name, qualified as written, and its type arguments. It holds no source
/// location, so two type names are equal when they spell the same type.</summary>
internal sealed record TypeName(string Head, IReadOnlyList<TypeName> Arguments)
{
    public static TypeName Simple(string head) => new(head, []);

    /// <summary>The spelling of a written type.</summary>
    public static TypeName Of(TypeRef written) =>
        new(written.Name, written.TypeArgs.Count == 0 ? [] : [.. written.TypeArgs.Select(Of)]);

    /// <summary>Writes the type as <see cref="TypeRef.Format"/> writes the type it was spelled from.</summary>
    public string Format() =>
        Arguments.Count == 0 ? Head : $"{Head}<{string.Join(", ", Arguments.Select(argument => argument.Format()))}>";

    public bool Equals(TypeName? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null
            || !string.Equals(Head, other.Head, StringComparison.Ordinal)
            || Arguments.Count != other.Arguments.Count)
            return false;
        for (var i = 0; i < Arguments.Count; i++)
            if (!Arguments[i].Equals(other.Arguments[i]))
                return false;
        return true;
    }

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = StringComparer.Ordinal.GetHashCode(Head);
            foreach (var argument in Arguments) hash = hash * 31 + argument.GetHashCode();
            return hash;
        }
    }

    public override string ToString() => Format();
}
