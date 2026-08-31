namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A disposition table whose vocabulary is a tuple, which is house style here
/// for a reason column and was invisible to this derivation.
/// </summary>
/// <remarks>
/// The second fixture, because the two claims fail independently. Three tables
/// in this project already spell a reason inside a tuple, and none of them
/// carries a category — so a tuple DISPOSITION is a shape the tree does not
/// hold, and without this the fix reverts with every assertion green while a
/// table written this way tomorrow goes unseen. Losing it is silent, which is
/// what a fixture is for.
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
