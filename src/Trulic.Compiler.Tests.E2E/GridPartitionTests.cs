using System.Globalization;
using System.Reflection;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The <see cref="GridPartAttribute"/> classes of each split theory run every row of the
/// theory's provider exactly once.
/// </summary>
public class GridPartitionTests
{
    /// <summary>Each split theory, keyed as its declaring class and method, against the provider it splits,
    /// sampled as the run samples it.</summary>
    private static readonly Dictionary<string, Func<IEnumerable<object[]>>> Providers = new(StringComparer.Ordinal)
    {
        ["AliasElementMixingGridTests.ContainerComparisons_JudgeElementsAndOuterAliases"] = AliasElementMixingGridTests.Cells,
        ["CallbackElementGridTests.AMemberOnTheElement_IsJudgedAndRuns"] = CallbackElementGridTests.Cells,
        ["GeneratedMemberNameGridTests.EachMemberName_OfAGeneratedClass_NamesATypeOfTheModule"] = GeneratedMemberNameGridTests.HostUses,
        ["IntrinsicReceiverGridTests.AnAliasIntrinsic_RunsLikeItsBase"] = () =>
            GridSample.Of(IntrinsicReceiverGridTests.AliasLoweringCells(), IntrinsicReceiverGridTests.AliasLoweringAxes),
        ["IntrinsicReceiverGridTests.APathFromADeclaration_ReadsLikeAValue"] = IntrinsicReceiverGridTests.PathSpellingCells,
        ["ListSlotElementGridTests.ACell_PassesAndItsCounterpartFails"] = () =>
            GridSample.Of(ListSlotElementGridTests.Cells(), ListSlotElementGridTests.Axes),
        ["PatternPositionGridTests.ABareNameThePositionDoesNotDeclare_Binds"] = PatternPositionGridTests.BindingCells,
        ["PatternPositionGridTests.AForeignVariantOrAValueOverAVariantDomain_IsRefused"] = PatternPositionGridTests.RefusedVariantDomainCells,
        ["PatternPositionGridTests.APatternOfThePositionsOwnType_CompilesAndRuns"] = PatternPositionGridTests.CleanCells,
        ["PatternPositionGridTests.AQualifiedNameThatIsNoVariant_IsRefused"] = PatternPositionGridTests.RefusedCells,
        ["PayloadCaseGridTests.AValidCell_CompilesAndItsRowsRun"] = () =>
            GridSample.Of(PayloadCaseGridTests.RunCells(), PayloadCaseGridTests.RunAxes),
        ["QualifiedCaseNamesakeGridTests.EveryCell_HasItsOutcome"] = QualifiedCaseNamesakeGridTests.SampledCells,
        ["RecordMemberNameGridTests.ANameIsRefusedExactlyWhenTheHostFailsOnIt"] = RecordMemberNameGridTests.PositionIds,
        ["RejectionHeadFamilyGridTests.AHead_HasTheOutcomeItsSubjectsChannelsGiveIt"] = RejectionHeadFamilyGridTests.Cells,
        ["SameNamedTypeAndFunctionGridTests.Cell_BesideASameNamedMember_HasItsTrulicOutcome"] = SameNamedTypeAndFunctionGridTests.Cells,
        ["StoredContainerScalarGridTests.ACell_IsRefusedAtTheValueOrRuns"] = () =>
            GridSample.Of(StoredContainerScalarGridTests.Cells(), StoredContainerScalarGridTests.Axes),
        ["StoredInstanceGridTests.ACell_IsRefusedAtTheValueOrRuns"] = () =>
            GridSample.Of(StoredInstanceGridTests.Cells(), StoredInstanceGridTests.Axes),
        ["TransitionEntryNamedLikeAFunctionGridTests.Cell_RunsItsRowsAsTheModuleWithAnotherEntryName"] = TransitionEntryNamedLikeAFunctionGridTests.Cells,
        ["WorkflowMutationHonestyTests.ARun_PublishesOnlyWhenItLostNothing"] = WorkflowMutationHonestyTests.EveryRun,
    };

    public static TheoryData<string> SplitTheories() => [.. Providers.Keys];

    [Fact]
    public void TheSplitTheories_AreExactlyThese()
    {
        var declared = PartsByTheory().Keys.Order(StringComparer.Ordinal).ToList();

        Assert.Equal(Providers.Keys.Order(StringComparer.Ordinal), declared);
    }

    [Theory]
    [MemberData(nameof(SplitTheories))]
    public void TheParts_RunEachRowOfTheProviderOnce(string theory)
    {
        var expected = Providers[theory]().Select(Describe).Order(StringComparer.Ordinal).ToList();
        var actual = PartsByTheory()[theory].SelectMany(RowsOf).Select(Describe).Order(StringComparer.Ordinal).ToList();

        Assert.NotEmpty(expected);

        var missing = expected.Except(actual, StringComparer.Ordinal).Count();
        var repeated = actual.Count - actual.Distinct(StringComparer.Ordinal).Count();
        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            $"{theory}: the provider has {expected.Count} rows and its parts run {actual.Count}. "
                + $"{missing} distinct rows run in no part, and {repeated} runs repeat a row.");
    }

    /// <summary>Each part's theory method, keyed as the part's declaring class and the method name.</summary>
    private static Dictionary<string, List<MethodInfo>> PartsByTheory() =>
        GridPartition.Parts()
            .Select(part => part
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Single(method => method.IsDefined(typeof(TheoryAttribute), inherit: true)))
            .GroupBy(method => method.DeclaringType!.DeclaringType!.Name + "." + method.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

    private static IEnumerable<object[]> RowsOf(MethodInfo theory)
    {
        var data = theory.GetCustomAttribute<MemberDataAttribute>()
            ?? throw new InvalidOperationException($"{theory.DeclaringType!.FullName} takes no member data.");
        var source = data.MemberType ?? theory.DeclaringType!;
        var member = source.GetMethod(data.MemberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, Type.EmptyTypes)
            ?? throw new InvalidOperationException($"{source.FullName} has no static method {data.MemberName}.");
        return (IEnumerable<object[]>)member.Invoke(null, null)!;
    }

    private static string Describe(object[] row) =>
        string.Join("␟", row.Select(value => value?.GetType().Name + ":" + Convert.ToString(value, CultureInfo.InvariantCulture)));
}
