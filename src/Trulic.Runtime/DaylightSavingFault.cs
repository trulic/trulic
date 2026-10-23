namespace Trulic.Runtime;

/// <summary>
/// The two ways a civil label and a zone name no single instant (#797,
/// ADR-0029).
/// <para>
/// A built-in error union, available everywhere without an import, exactly as
/// <see cref="ExternFault"/> is. It is the declared channel of a rule that
/// converts a <c>LocalDateTime</c> upward to the timeline, and its variant set is
/// closed: the offset in force at a label either exists once, not at all, or
/// twice, and a zone offers no fourth answer.
/// </para>
/// <para>
/// Neither variant carries a payload. The kind IS the answer, and the label
/// and the zone are the caller's own arguments.
/// </para>
/// </summary>
public abstract record DaylightSavingFault : IBuiltInVariant
{
    private DaylightSavingFault() { }

    /// <summary>
    /// Backing records for each variant. Nested so the public surface — the
    /// members below and <c>match</c> patterns — uses the declared variant
    /// name, matching the generated union/error layout.
    /// </summary>
    public static class Variants
    {
        /// <summary>The label falls in a spring-forward gap.</summary>
        public sealed record SkippedByDaylightSaving() : DaylightSavingFault;

        /// <summary>The label falls in an autumn overlap.</summary>
        public sealed record AmbiguousByDaylightSaving() : DaylightSavingFault;
    }

    /// <summary>The label falls in a gap, so it never happened in this zone.
    /// No instant reads as it.</summary>
    public static DaylightSavingFault SkippedByDaylightSaving { get; } =
        new Variants.SkippedByDaylightSaving();

    /// <summary>The label falls in an overlap, so it happened twice in this
    /// zone. Two instants read as it, and the label does not say which.</summary>
    public static DaylightSavingFault AmbiguousByDaylightSaving { get; } =
        new Variants.AmbiguousByDaylightSaving();
}
