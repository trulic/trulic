using System;

namespace Trulic.Runtime;

/// <summary>Identifies a generated alias validator, including in compiled domain assemblies.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class TrulicAliasValidatorAttribute : Attribute
{
}
