using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

/// <summary>How a type is spelled: its name, qualified as written, and its type arguments. It holds no source
/// location, so two type names are equal when they spell the same type.</summary>
internal sealed record TypeName(string Head, IReadOnlyList<TypeName> Arguments)
{
    public static TypeName Simple(string head) => new(head, []);

    /// <summary>The spelling of a written type.</summary>
    public static TypeName Of(TypeReferenceSyntax written) =>
        new(written.Name ?? "", written.TypeArgs.Count == 0 ? [] : [.. written.TypeArgs.Select(Of)]);

    /// <summary>Writes the type in canonical Trulic form.</summary>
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

/// <summary>A type reference at a source location: either backed by a written <see cref="TypeReferenceSyntax"/> in a
/// <see cref="Syntax.Tree.SyntaxTree"/> (so <see cref="ModuleAnalysis"/> can read its declaring-module scope), or a
/// synthesized <see cref="TypeName"/> (such as a capability or transition receiver type).</summary>
internal sealed record WrittenType(TypeName Name, SourceLocation Location, TypeReferenceSyntax? Syntax = null)
{
    private IReadOnlyList<WrittenType>? _arguments;

    public string Head => Name.Head;

    public SourceLocation? End => Syntax?.End;

    public IReadOnlyList<WrittenType> Arguments => _arguments ??= Syntax is { TypeArgs.Count: > 0 } syntax
        ? [.. syntax.TypeArgs.Select(Of)]
        : Name.Arguments.Count == 0
            ? []
            : [.. Name.Arguments.Select(arg => new WrittenType(arg, Location))];

    public string Format() => Name.Format();

    public static WrittenType Of(TypeReferenceSyntax syntax) =>
        new(TypeName.Of(syntax), syntax.Location, syntax);

    public static WrittenType Of(TypeName name, SourceLocation? location = null) =>
        new(name, location ?? new SourceLocation(0, 0));

    public static WrittenType Simple(string head, SourceLocation? location = null) =>
        new(TypeName.Simple(head), location ?? new SourceLocation(0, 0));

    public static implicit operator WrittenType(TypeReferenceSyntax syntax) => Of(syntax);

    public bool Equals(WrittenType? other) =>
        ReferenceEquals(this, other)
        || (other is not null
            && (Syntax is not null || other.Syntax is not null
                ? ReferenceEquals(Syntax?.Node, other.Syntax?.Node)
                : Name.Equals(other.Name) && Location.Equals(other.Location)));

    public override int GetHashCode() =>
        Syntax is not null
            ? Syntax.Node.GetHashCode()
            : unchecked((Name.GetHashCode() * 397) ^ Location.GetHashCode());

    public override string ToString() => Format();
}
