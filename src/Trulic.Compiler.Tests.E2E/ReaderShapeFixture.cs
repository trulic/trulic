namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A disposition table spelled the way the shapes that escaped this derivation
/// were spelled, so that asking a type's interfaces rather than its declared
/// shape is held by something committed.
/// </summary>
/// <remarks>
/// <b>A fixture, and it is the assertion's population rather than an
/// example.</b> Every reader this project has is spelled as a plain generic
/// dictionary held in a field, which the narrower reading found too — so with
/// nothing here the widening reverts with every test green, and the derivation
/// would be a measurement rather than a gate. The two spellings are the two
/// that escaped: <see cref="Table"/> is a mapping that is not itself a generic
/// type, and <see cref="Dispositions"/> is computed per call, so no field holds
/// it.
/// </remarks>
internal static class ReaderShapeFixture
{
    /// <summary>What this fixture says about one key.</summary>
    internal sealed record Disposition(bool ReadByTheGate, string Reason);

    /// <summary>A mapping whose own type declares no generic arguments.</summary>
    internal sealed class Table : Dictionary<string, Disposition>;

    /// <summary>The table, built per call rather than held.</summary>
    internal static Table Dispositions =>
        new() { ["shape"] = new Disposition(true, "the shape is what makes a type a reader") };
}
