using System;
using System.ComponentModel;

namespace Trulic.Runtime.Internal;

/// <summary>Classification of the default value of a generated Trulic constrained alias struct.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public enum TrulicAliasDefaultKind
{
    /// <summary>The default value satisfies every check of the alias chain.</summary>
    Valid = 0,

    /// <summary>The default value is null or fails a check of the alias chain.</summary>
    Invalid = 1,

    /// <summary>The compiler could not prove whether the default value satisfies the alias checks.</summary>
    Unknown = 2,
}

/// <summary>Publishes the default-value classification of a generated constrained alias across assemblies.</summary>
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class TrulicAliasDefaultAttribute : Attribute
{
    public TrulicAliasDefaultAttribute(TrulicAliasDefaultKind kind) => Kind = kind;

    /// <summary>The compile-time classification of <c>default(T)</c> for this alias.</summary>
    public TrulicAliasDefaultKind Kind { get; }
}
