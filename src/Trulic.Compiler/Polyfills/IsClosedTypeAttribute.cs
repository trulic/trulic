#if !NET11_0_OR_GREATER
namespace System.Runtime.CompilerServices;

/// <summary>Marks C# 15 <c>closed</c> hierarchies compiled inside the <c>netstandard2.0</c> compiler assembly.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class IsClosedTypeAttribute : Attribute
{
}
#endif
