using System.Collections;
using System.Reflection;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal static class AstClone
{
    public static T Deep<T>(T node) where T : AstNode => (T)Copy(node);

    private static AstNode Copy(AstNode node)
    {
        var type = node.GetType();
        var clone = (AstNode)type.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.Instance)!.Invoke(node, null)!;
        foreach (var property in Properties(type))
        {
            var value = property.GetValue(node);
            switch (value)
            {
                case AstNode child:
                    property.SetValue(clone, Copy(child));
                    break;
                case IList list when value is not string && ElementType(property.PropertyType) is { } element
                                     && typeof(AstNode).IsAssignableFrom(element):
                {
                    var copy = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
                    foreach (var item in list)
                        copy.Add(item is AstNode itemNode ? Copy(itemNode) : item);
                    property.SetValue(clone, copy);
                    break;
                }
            }
        }
        return clone;
    }

    public static IEnumerable<(AstNode Node, AstNode Copy)> Correspondence(AstNode node, AstNode copy)
    {
        yield return (node, copy);
        if (node.GetType() != copy.GetType())
            yield break;
        foreach (var property in Properties(node.GetType()))
        {
            switch (property.GetValue(node), property.GetValue(copy))
            {
                case (AstNode child, AstNode childCopy):
                    foreach (var pair in Correspondence(child, childCopy))
                        yield return pair;
                    break;
                case (IList list, IList listCopy) when list.Count == listCopy.Count:
                    for (var i = 0; i < list.Count; i++)
                        if (list[i] is AstNode item && listCopy[i] is AstNode itemCopy)
                            foreach (var pair in Correspondence(item, itemCopy))
                                yield return pair;
                    break;
            }
        }
    }

    private static IEnumerable<PropertyInfo> Properties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0
                && p.Name != "EqualityContract");

    private static Type? ElementType(Type type) =>
        type.IsGenericType && type.GetGenericArguments() is [var element] ? element : null;
}
