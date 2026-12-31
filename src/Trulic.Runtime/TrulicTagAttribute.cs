using System;

namespace Trulic.Runtime;

/// <summary>
/// Applied to generated properties and parameters to carry Trulic tag metadata
/// at runtime. Enables reflection-based governance checks and compliance
/// tooling — over shape/entity fields (properties) and over function/transition
/// parameters alike (#417), so parameter-level governance (e.g. <c>@PII</c>) is
/// as introspectable as field-level governance.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = true)]
public sealed class TrulicTagAttribute : Attribute
{
    /// <param name="name">The tag name as declared in the Trulic source.</param>
    public TrulicTagAttribute(string name)
    {
        Name = name;
    }

    /// <summary>The tag name as declared in the Trulic source.</summary>
    public string Name { get; }

    /// <summary>True when the tag is declared with <c>propagates</c>, meaning taint flows through computations.</summary>
    public bool Propagates { get; set; }

    /// <summary>True when the declaration specifies <c>redacts</c>.</summary>
    public bool Redacts { get; set; }

    /// <summary>The destination tags prohibited by this declaration.</summary>
    public string[]? Blocks { get; set; }
}
