namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A disposition table whose vocabulary is a tuple, which is house style here
/// for a reason column.
/// </summary>
/// <remarks>
/// <b>A fixture, and it is an assertion's population rather than an
/// example.</b> Three tables in this project spell a reason inside a tuple and
/// none of them carries a category, so a tuple DISPOSITION is a shape the tree
/// does not hold — and a derivation that stopped reading one would say nothing
/// while a table written this way went unseen. It is separate from
/// <see cref="ReaderShapeFixture"/> because the two claims fail independently,
/// and because a reader's declared members are read from its file.
/// </remarks>
internal static class TupleDispositionFixture
{
    /// <summary>A category beside a sentence, both named at the declaration.</summary>
    internal static readonly IReadOnlyDictionary<string, (bool ReadByTheGate, string Reason)> Dispositions =
        new Dictionary<string, (bool, string)>(StringComparer.Ordinal)
        {
            ["tuple"] = (true, "the element types are the ones this author wrote"),
        };
}
