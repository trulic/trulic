using System;

namespace Trulic.Runtime;

/// <summary>
/// Applied to generated properties to carry Trulic tag metadata at runtime.
/// Enables reflection-based governance checks and compliance tooling.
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

    /// <summary>
    /// Channels or capabilities that this tag prevents tagged data from entering
    /// (e.g. <c>Logging</c> for a <c>blocks [Logging]</c> declaration).
    /// </summary>
    public string[]? Blocks { get; set; }
}
