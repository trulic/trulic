namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Spike (#1201): xUnit v2 runs the rows of one class in sequence, so a grid
/// of thousands of rows finishes alone on one core. Each partition class is a
/// separate collection, so the partitions of one grid run in parallel. Every
/// row lands in exactly one partition: row <c>i</c> goes to <c>i % Count</c>.
/// </summary>
internal static class GridPartition
{
    public const int Count = 4;

    public static IEnumerable<object[]> Of(IEnumerable<object[]> rows, int partition) =>
        rows.Where((_, index) => index % Count == partition);
}

/// <summary>
/// Marks a class that runs one partition of a theory its declaring class owns.
/// The gate provenance audit judges the declaring class, so a part has no row
/// of its own.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class GridPartAttribute : Attribute;
