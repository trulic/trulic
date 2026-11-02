using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Verification;

internal static class EvidenceLocationFingerprint
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> PropertyCache = new();

    public static ulong Compute(IReadOnlyList<ModuleDecl> modules)
    {
        var text = new StringBuilder();
        Append(modules, text);
        return LogicHasher.XxHash64(Encoding.UTF8.GetBytes(text.ToString()));
    }

    /// <summary>Every location in <paramref name="node"/>'s tree, hashed: it
    /// moves when any part of the node moves.</summary>
    public static ulong Of(AstNode node)
    {
        var text = new StringBuilder();
        Append(node, text);
        return LogicHasher.XxHash64(Encoding.UTF8.GetBytes(text.ToString()));
    }

    private static void Append(object? value, StringBuilder text)
    {
        switch (value)
        {
            case null:
                return;
            case SourceLocation location:
                text.Append(location.Line).Append(':').Append(location.Column).Append(';');
                return;
            case AstNode node:
                text.Append(node.GetType().Name).Append('{');
                foreach (var property in Properties(node.GetType()))
                    Append(property.GetValue(node), text);
                text.Append('}');
                return;
            case string:
                return;
            case IEnumerable sequence:
                foreach (var item in sequence)
                    Append(item, text);
                return;
        }
    }

    private static PropertyInfo[] Properties(Type type) =>
        PropertyCache.GetOrAdd(type, static candidate =>
            candidate.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.CanRead && property.GetIndexParameters().Length == 0)
                .OrderBy(property => property.Name, StringComparer.Ordinal)
                .ToArray());
}
