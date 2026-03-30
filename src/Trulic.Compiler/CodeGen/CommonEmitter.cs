using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Shared helpers for C# code generation: type mapping, using directives, etc.
/// </summary>
public static class CommonEmitter
{
    /// <summary>Escapes a string for safe embedding in a C# string literal.</summary>
    public static string EscapeStringLiteral(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");

    /// <summary>Maps a Trulic type name to its C# equivalent.</summary>
    public static string MapType(string trulicType) => trulicType switch
    {
        "Integer" => "int",
        "Decimal" => "decimal",
        "String" => "string",
        "Boolean" => "bool",
        "Uuid" => "Guid",
        "DateTime" => "DateTimeOffset",
        "Date" => "DateOnly",
        "Time" => "TimeOnly",
        "Void" => "void",
        "Bytes" => "byte[]",
        _ => trulicType
    };

    /// <summary>Resolves a TypeRef to its C# string representation.</summary>
    public static string ResolveType(TypeRef typeRef)
    {
        var baseName = MapType(typeRef.Name);

        if (typeRef.Name == "Option" && typeRef.TypeArgs.Count == 1)
            return $"Option<{ResolveType(typeRef.TypeArgs[0])}>";

        if (typeRef.Name == "Result" && typeRef.TypeArgs.Count == 2)
            return $"Result<{ResolveType(typeRef.TypeArgs[0])}, {ResolveType(typeRef.TypeArgs[1])}>";

        if (typeRef.Name == "List" && typeRef.TypeArgs.Count == 1)
            return $"TrulicList<{ResolveType(typeRef.TypeArgs[0])}>";

        if (typeRef.Name == "Map" && typeRef.TypeArgs.Count == 2)
            return $"TrulicMap<{ResolveType(typeRef.TypeArgs[0])}, {ResolveType(typeRef.TypeArgs[1])}>";

        if (typeRef.TypeArgs.Count > 0)
        {
            var args = string.Join(", ", typeRef.TypeArgs.Select(ResolveType));
            return $"{baseName}<{args}>";
        }

        return baseName;
    }

    /// <summary>Standard using directives for generated files.</summary>
    public static string EmitUsings() =>
        """
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Linq;
        using Trulic.Runtime;
        """;

    /// <summary>Wraps source in a file-scoped namespace.</summary>
    public static string WrapInNamespace(string ns, string body) =>
        $"""
        {EmitUsings()}

        namespace {ns};

        {body}
        """;

    /// <summary>Emits an XML doc comment if doc is present.</summary>
    public static string EmitDocComment(DocComment? doc, string indent = "")
    {
        if (doc is null) return "";
        var lines = doc.Text.Split('\n');
        var result = $"{indent}/// <summary>\n";
        foreach (var line in lines)
            result += $"{indent}/// {line.Trim()}\n";
        result += $"{indent}/// </summary>\n";
        return result;
    }

    /// <summary>Converts a Trulic operator to C#.</summary>
    public static string MapOperator(string op) => op switch
    {
        "and" or "&&" => "&&",
        "or" or "||" => "||",
        "not" or "!" => "!",
        "==" => "==",
        "!=" => "!=",
        ">=" => ">=",
        "<=" => "<=",
        ">" => ">",
        "<" => "<",
        "+" => "+",
        "-" => "-",
        "*" => "*",
        "/" => "/",
        "%" => "%",
        _ => op
    };

    /// <summary>Converts first character to lowercase for parameter names.</summary>
    public static string ToCamelCase(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>Converts first character to uppercase for type/property names.</summary>
    public static string ToPascalCase(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToUpperInvariant(name[0]) + name[1..];
}
