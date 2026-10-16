namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Splits a grid's rows across <see cref="Count"/> classes, because xUnit v2 runs the rows
/// of one class in sequence and runs separate classes in parallel. Row <c>i</c> goes to part <c>i % Count</c>.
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
