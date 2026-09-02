namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A disposition table spelled the way the shapes that escaped this derivation
/// were spelled, so that asking a type's interfaces rather than its declared
/// shape is held by something committed.
/// </summary>
/// <remarks>
/// <b>A fixture, and it is the assertion's population rather than an
/// example.</b> Every reader this project has is a plain two-argument generic
/// dictionary held in a field, which the narrower reading found too — so with
/// nothing here the widening reverts with every test green, and the derivation
/// would be a measurement rather than a gate. <see cref="Dispositions"/> is both
/// shapes at once: a mapping whose own type declares ONE generic argument, so
/// the reading has to ask its interfaces to find the pair; and computed per
/// call, so no field holds it.
/// <para>
/// It is a sequence of pairs rather than a type of this project's own, because
/// a type declared here that implements a collection interface makes every
/// <c>foreach</c> in the workflow reading an unfollowable dispatch —
/// <c>WorkflowDraftGateTests.EveryYamlRead_GoesThroughASurfaceAccessor</c>
/// refuses that, and it is right to.
/// </para>
/// </remarks>
internal static class ReaderShapeFixture
{
    /// <summary>What this fixture says about one key.</summary>
    internal sealed record Disposition(bool ReadByTheGate, string Reason);

    /// <summary>The table, built per call rather than held.</summary>
    internal static IReadOnlyList<KeyValuePair<string, Disposition>> Dispositions =>
    [
        new KeyValuePair<string, Disposition>(
            "shape", new Disposition(true, "the shape is what makes a type a reader")),
    ];
}
