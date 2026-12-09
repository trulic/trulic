namespace Trulic.Runtime;

/// <summary>
/// Grid quantization strategy for <c>value rounded &lt;Mode&gt; to &lt;n&gt;</c>.
/// Names match the rounding-mode keywords the parser accepts; the emitter maps
/// each one to the corresponding member here, so the language vocabulary and
/// the executable behavior cannot drift apart.
/// </summary>
public enum TrulicRounding
{
    /// <summary>Nearest; ties away from zero (standard "round half up").</summary>
    HalfUp,

    /// <summary>Nearest; ties to even (banker's rounding).</summary>
    HalfEven,

    /// <summary>Nearest; ties toward zero.</summary>
    HalfDown,

    /// <summary>Directed toward zero (truncation).</summary>
    Truncate,

    /// <summary>Directed toward negative infinity.</summary>
    Floor,

    /// <summary>Directed toward positive infinity.</summary>
    Ceiling,

    /// <summary>Directed away from zero (rounds the magnitude up).</summary>
    Away,
}
