using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Type names that cross a module boundary inside a consumer that tracks a
/// local's type as a string: taint analysis and the editor's symbol graph. A
/// call's result, a handling form's success value, and a field or payload of
/// either are written in the module that declares the callee or the type. Read
/// as a bare name in the consuming module, a selective import that hides the
/// type leaves it unresolved, or a same-named type of the consuming module
/// answers for it.
/// <para>
/// <see cref="Qualify"/> names such a type with its declaring module and a
/// separator no source spelling contains, so it can collide with no import
/// qualifier, and <see cref="Resolve"/> reads it back in that module. A name of
/// the consuming module stays as it is written.
/// </para>
/// </summary>
public static class ForeignTypeNames
{
    private const char Separator = '\u001F';

    /// <summary>
    /// The name, as <paramref name="here"/> reads it, of a type written as
    /// <paramref name="typeName"/> in <paramref name="writtenIn"/>.
    /// </summary>
    public static string Qualify(
        string typeName, string writtenIn, string here, IReadOnlyDictionary<string, SymbolTable>? tables)
    {
        if (string.IsNullOrEmpty(typeName)
            || IsQualified(typeName)
            || string.Equals(writtenIn, here, StringComparison.Ordinal)
            || tables is null
            || !tables.TryGetValue(writtenIn, out var table)
            || table.ResolveType(typeName, includeErrorTypes: true) is not { } entry
            || entry.Declaration is BuiltInMarker
            || string.Equals(entry.ModuleName, here, StringComparison.Ordinal))
            return typeName;
        return entry.ModuleName + Separator + SimpleName(entry.Name);
    }

    /// <summary>
    /// The declaration a type name denotes: in its declaring module for a name
    /// <see cref="Qualify"/> wrote, else through <paramref name="local"/>.
    /// </summary>
    public static SymbolEntry? Resolve(
        string typeName, SymbolTable local, IReadOnlyDictionary<string, SymbolTable>? tables,
        bool includeErrorTypes = false)
    {
        var separator = typeName.IndexOf(Separator);
        if (separator < 0)
            return local.ResolveType(typeName, includeErrorTypes);
        return tables is not null && tables.TryGetValue(typeName[..separator], out var declaring)
            ? declaring.ResolveType(typeName[(separator + 1)..], includeErrorTypes)
            : null;
    }

    /// <summary>The declaring module of a name <see cref="Qualify"/> wrote, or null.</summary>
    public static string? ModuleOf(string typeName)
    {
        var separator = typeName.IndexOf(Separator);
        return separator < 0 ? null : typeName[..separator];
    }

    /// <summary>The type's own name: the last segment of a dotted spelling, or
    /// the name after the module of a qualified one.</summary>
    public static string SimpleName(string typeName)
    {
        var cut = Math.Max(typeName.LastIndexOf('.'), typeName.LastIndexOf(Separator));
        return typeName[(cut + 1)..];
    }

    private static bool IsQualified(string typeName) => typeName.IndexOf(Separator) >= 0;
}
