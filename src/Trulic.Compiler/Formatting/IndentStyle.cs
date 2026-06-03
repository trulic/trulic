namespace Trulic.Compiler.Formatting;

/// <summary>
/// The one indentation knob the formatter exposes. Everything else about
/// layout is hardcoded. Default is <see cref="Spaces4"/>.
/// </summary>
public enum IndentStyle
{
    /// <summary>A single tab character per indent level.</summary>
    Tab,

    /// <summary>Two spaces per indent level.</summary>
    Spaces2,

    /// <summary>Four spaces per indent level.</summary>
    Spaces4,
}
