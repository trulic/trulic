using System;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>Marks a type emitted by the Trulic compiler so host analyzers recognize it across assembly boundaries.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Enum | AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class TrulicGeneratedAttribute : Attribute
{
}
