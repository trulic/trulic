using System;
using System.Collections.Generic;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Testing.Tests.Fixtures;

/// <summary>
/// The rows this test assembly presents as a domain assembly. The framework
/// probes a directory and reads whatever manifest it finds there, so the test
/// bin is the fixture: it holds this assembly beside
/// <c>Trulic.Verification.Execution</c>, which carries the toolchain's own
/// dogfooded rows.
/// </summary>
internal static class ManifestFixture
{
    public const string Alpha = "Fixture.Alpha.Compute";
    public const string Beta = "Fixture.Beta.Compute";
    public const string SharedName = "Compute_Adds_up";
    public const string SourceFile = "Fixture/Alpha.trulic";

    public const string VerifiedName = SharedName;
    public const string FailedName = "Compute_Holds_the_bound_Case2";
    public const string PassedCaseName = "Compute_Holds_the_bound_Case1";
    public const string UnverifiedName = "Compute_Reads_a_defect";
    public const string RefusedName = "Compute_Rounds_a_decimal";
    public const string FirstClaimName = "forall_Compute_Never_overflows";
    public const string SecondClaimName = "forall_Compute_Stays_monotonic";

    public const string FailedActual = "41";
    public const string FailedExpected = "42";
    public const string TracedBinding = "candidate";
    public const string TracedValue = "41";
    public const string DefectMessage = "Fixture.Alpha.Compute read past the end.";

    public static IReadOnlyList<VerifyEntry> Entries { get; } = new[]
    {
        Entry(VerifiedName, "Adds up", 11, 3, Alpha, context => context.Pass()),
        Entry(PassedCaseName, "Holds the bound", 17, 3, Alpha, context => context.Pass()),
        Entry(FailedName, "Holds the bound", 18, 3, Alpha, context =>
        {
            // Only the executor's on-failure re-run turns capture on, so a
            // trace in the rendered failure proves the row went through
            // VerificationExecutor.Run and not RunSingle (#344).
            if (context.CapturesBindings)
                context.RecordBinding(0, TracedBinding, TracedValue, pii: false);
            context.RecordBranch(1, 0);
            context.Fail(FailedActual, FailedExpected);
        }),
        Entry(UnverifiedName, "Reads a defect", 24, 3, Alpha,
            _ => throw new InvalidOperationException(DefectMessage)),
        Entry(RefusedName, "Rounds a decimal", 30, 3, Alpha,
            context => context.Refused("Decimal rounding is not an exact operation.")),
        Entry(SharedName, "Adds up", 9, 3, Beta, context => context.Pass()),
    };

    public static IReadOnlyList<ClaimDescriptor> Descriptors { get; } = new[]
    {
        new ClaimDescriptor(
            FirstClaimName, SourceFile, 36, 3, "Never overflows", ClaimKind.Forall, Alpha),
        new ClaimDescriptor(
            SecondClaimName, SourceFile, 42, 3, "Stays monotonic", ClaimKind.Forall, Alpha),
    };

    private static VerifyEntry Entry(
        string name, string block, int line, int column,
        string target, Action<IVerificationRunContext> run) =>
        new(name, SourceFile, line, column, block, LogicHash: 0xC0FFEE, run, target);
}
