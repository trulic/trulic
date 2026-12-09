using System;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>Identifies a generated alias validator, including in compiled domain assemblies.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class TrulicAliasValidatorAttribute : Attribute
{
}
