using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Fails when a job runs <c>dotnet test</c> under an enabled crash-dump setting
/// but cannot write or keep the dump. <c>DOTNET_DbgEnableMiniDump</c> has
/// workflow scope, so a job that misses the mitigation crashes with no stack
/// (#524, #806). The gate derives the job set from the workflow file.
/// A new <c>dotnet test</c> job crosses it with no edit here.
/// </summary>
public class WorkflowCrashDumpTests
{
    private static readonly string CompleteJob = WorkflowYaml.Fixture("""
        env:
          DOTNET_DbgEnableMiniDump: '1'
          DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

        jobs:
          suites:
            runs-on: ubuntu-latest
            steps:
              - name: Create crash-dump directory
                run: mkdir -p dumps

              - name: Unit Tests
                run: dotnet test src/A/A.csproj --no-build -c Release

              - name: Upload crash dumps
                if: failure()
                uses: actions/upload-artifact@v4
                with:
                  name: crash-dumps
                  path: |
                    dumps/**
                    **/*.dmp
        """);

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void FixtureEdits_RemoveTheCreateStep_WithEitherLineEnding(string newline)
    {
        var fixture = WorkflowYaml.Fixture(CompleteJob.ReplaceLineEndings(newline));
        Assert.Equal("", Report(fixture));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(fixture)));
    }

    private const string NoCreate =
        "ci.yml job 'suites' runs `dotnet test`, but no step before the first test step "
        + "runs exactly `mkdir -p dumps`";

    private const string NoUpload =
        "ci.yml job 'suites' runs `dotnet test`, but it does not upload dumps/ "
        + "after the last test step, on failure";

    private const string MovedByWorkingDirectory =
        "ci.yml job 'suites' runs `dotnet test`, but a default working directory is set, "
        + "so the create cannot be read";

    private const string WritesGithubEnv =
        "ci.yml job 'suites' runs `dotnet test`, but a step writes to GITHUB_ENV before "
        + "the tests, so the crash-dump setting cannot be read";

    private const string EnvBlockUnreadable =
        "ci.yml job 'suites' runs `dotnet test`, but an env block cannot be read, so the "
        + "crash-dump setting cannot be resolved";

    /// <summary>Puts a step just before the one that runs the tests.</summary>
    private static string BeforeTheTests(string step) =>
        CompleteJob.Replace(
            "      - name: Unit Tests\n",
            step + "\n      - name: Unit Tests\n",
            StringComparison.Ordinal);

    private const string DumpsDisabled =
        "ci.yml job 'suites' runs `dotnet test`, but crash dumps are disabled at the job "
        + "or the step, so a crash there writes no dump";

    private const string ContinuesOnError =
        "ci.yml job 'suites' runs `dotnet test`, but the test step continues on error, so "
        + "the upload must run under `always()` or `!cancelled()`";

    /// <summary>Puts an env block on the job, under <c>runs-on</c>.</summary>
    private static string WithJobEnv(string line) =>
        CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n    env:\n      " + line + "\n",
            StringComparison.Ordinal);

    /// <summary>Puts an env block on the one step that runs the tests.</summary>
    private static string WithTestStepEnv(string line) =>
        CompleteJob.Replace(
            "      - name: Unit Tests\n        run: dotnet test",
            "      - name: Unit Tests\n        env:\n          " + line + "\n        run: dotnet test",
            StringComparison.Ordinal);

    /// <summary>Puts a block on the job, under <c>runs-on</c>.</summary>
    private static string WithJobBlock(string block) =>
        CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n" + block,
            StringComparison.Ordinal);

    /// <summary>Puts a line on the one step that runs the tests.</summary>
    private static string WithTestStepLine(string line) =>
        CompleteJob.Replace(
            "      - name: Unit Tests\n",
            "      - name: Unit Tests\n        " + line + "\n",
            StringComparison.Ordinal);

    private static string Unclassified(string keys) =>
        "ci.yml job 'suites' runs `dotnet test`, but it declares " + keys
        + ", which the gate has never classified, so the job cannot be credited. "
        + "Read each one in WorkflowCrashDumps.RecognizedKeys, or say there why it "
        + "cannot move the dump";

    private static string Report(string yaml) =>
        WorkflowCrashDumps.UncoveredJobReport([("ci.yml", yaml)]);

    private static string CommittedWorkflow() =>
        File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), ".github", "workflows", "dotnet-tests.yml"));

    /// <summary>
    /// Each member of the reader that matches text or reads a node. Each row
    /// names the tests that pin what it understands and what it refuses.
    /// </summary>
    /// <remarks>
    /// The left side is checked against the reader's source. This table can
    /// therefore neither omit a member nor keep a stale one.
    /// </remarks>
    private static readonly Dictionary<string, string[]> PinnedRows = new(StringComparer.Ordinal)
    {
        ["Job.ContainerKeys"] =
            ["AContainerKeyOnAGatedJob_IsSeenByTheKeyReader", "AContainerVolumeThatCanMoveTheCreate_IsReported"],
        ["Job.Env"] =
            ["AJobThatDisablesCrashDumps_IsReported", "AJobEnvThatAgreesWithTheWorkflow_IsAccepted"],
        ["Job.Keys"] =
            ["EveryKeyOnAGatedJob_IsReadOrDismissed", "CommittedWorkflows_GiveTheGateAtLeastOneJobToCheck"],
        ["Job.Name"] =
            ["CompleteJob_IsNotReported", "AQuotedJobKeyIsStillAJob"],
        ["Job.Steps"] =
            ["ABareDashListItemIsStillAStep", "AJobWhoseStepsAreNotASequence_IsNotGated"],
        ["Job.WorkingDirectory"] =
            ["AWorkingDirectoryOnTheJob_IsReported", "CompleteJob_IsNotReported"],
        ["Step.ContinueOnError"] =
            ["AContinueOnErrorTestStep_WithAFailureUpload_IsReported", "AContinueOnErrorThatIsFalse_ChangesNothing"],
        ["Step.Env"] =
            ["ATestStepThatDisablesCrashDumps_IsReported", "AnEnvBlockThatNamesNeitherKey_ChangesNothing"],
        ["Step.If"] =
            ["AnUploadWithNoCondition_IsReported", "ConditionalCreate_IsReported"],
        ["Step.Keys"] =
            ["EveryKeyOnAGatedJob_IsReadOrDismissed", "CommittedWorkflow_ParsesEveryJobItDeclares"],
        ["Step.Path"] =
            ["AnUploadThatNamesTheDumpDirectory_IsAccepted", "AnUploadPathThatIsNotTheExactDirectory_IsReported"],
        ["Step.Run"] =
            ["ACreateThatIsNotTheExactCommand_IsReported", "ProseThatNamesTheCommandDoesNotEnterTheJobSet"],
        ["Step.Uses"] =
            ["TheUploadActionAtAnyVersion_IsAccepted", "AnotherActionThatIsNotTheUpload_IsReported"],
        ["Step.Site"] =
            ["AnActionBeforeTheTestsWithNoAccount_IsReported", "AStepTheReaderSkipsDoesNotRenumberTheOnesAfterIt"],
        ["ReadStep"] =
            ["ABareDashListItemIsStillAStep", "AStepTheReaderSkipsDoesNotRenumberTheOnesAfterIt"],
        ["Step.WorkingDirectory"] =
            ["AWorkingDirectoryOnTheCreateStep_IsReported", "CompleteJob_IsNotReported"],
        ["Workflow.CrashDumpsEnabled"] =
            ["TheSwitchSetInTheEnvMapping_Counts", "EveryWorkflowThatNamesTheSwitch_ContributesAGatedJob"],
        ["Workflow.DumpDirectory"] =
            ["DumpDirectory_ComesFromTheConfiguredDumpName", "ADumpNameTheGateCannotRead_IsReported"],
        ["Workflow.Env"] =
            ["AJobEnvBlockTheGateCannotRead_IsReported", "AnEnvBlockThatNamesNeitherKey_ChangesNothing"],
        ["Workflow.Jobs"] =
            ["CommittedWorkflow_ParsesEveryJobItDeclares", "AQuotedJobKeyIsStillAJob"],
        ["Workflow.NamesTheSwitch"] =
            ["TheSwitchSetInTheEnvMapping_Counts", "TheSwitchNamedOnlyInAComment_DoesNotCount"],
        ["Workflow.Unreadable"] =
            ["AWorkflowThatIsNotValidYaml_IsReportedByName", "CompleteJob_IsNotReported"],
        ["Workflow.WorkingDirectory"] =
            ["AWorkingDirectoryOnTheWorkflow_IsReported", "CompleteJob_IsNotReported"],
        ["AtScope"] =
            ["AJobEnvThatAgreesWithTheWorkflow_IsAccepted", "AnEnvBlockThatNamesNeitherKey_ChangesNothing"],
        ["ConditionsThatRunWithoutAFailure"] =
            ["AContinueOnErrorTestStep_WithAnUnconditionalUpload_IsAccepted", "AContinueOnErrorTestStep_WithAFailureUpload_IsReported"],
        ["ConditionsThatSurviveAFailure"] =
            ["AnUploadThatRunsAfterAFailedStep_IsAccepted", "AnUploadThatSkipsFailedRuns_IsReported"],
        ["ContainerKeysOf"] =
            ["AContainerKeyOnAGatedJob_IsSeenByTheKeyReader", "AContainerWithNoOptions_StaysInsideTheGate"],
        ["DefaultWorkingDirectory"] =
            ["AWorkingDirectoryOnTheWorkflow_IsReported", "AWorkingDirectoryOnTheJob_IsReported"],
        ["ContinuesOnError"] =
            ["AContinueOnErrorThatIsFalse_ChangesNothing", "AContinueOnErrorTheGateCannotRead_IsTreatedAsContinuing"],
        ["Creates"] =
            ["ACreateThatIsNotTheExactCommand_IsReported", "ConditionalCreate_IsReported"],
        ["DirectoryOf"] =
            ["DumpDirectory_ComesFromTheConfiguredDumpName", "ADumpNameTheGateCannotRead_IsReported"],
        ["DumpDirectory"] =
            ["DumpDirectory_ComesFromTheConfiguredDumpName", "ADumpNameTheGateCannotRead_IsReported"],
        ["DumpNameKey"] =
            ["DumpDirectory_ComesFromTheConfiguredDumpName", "ADumpNameTheGateCannotRead_IsReported"],
        ["DumpNameShape"] =
            ["DumpDirectory_ComesFromTheConfiguredDumpName", "ADumpNameTheGateCannotRead_IsReported"],
        ["Effective"] =
            ["ATestStepDumpNameOverride_MovesTheDumpOffTheCreatedDirectory", "AJobEnvThatAgreesWithTheWorkflow_IsAccepted"],
        ["EnableKey"] =
            ["TheSwitchSetInTheEnvMapping_Counts", "TheSwitchNamedOnlyInAComment_DoesNotCount"],
        ["EnvMap"] =
            ["AnEnvBlockThatNamesNeitherKey_ChangesNothing", "AJobEnvBlockTheGateCannotRead_IsReported"],
        ["Entries"] =
            ["AQuotedJobKeyIsStillAJob", "ATrailingCommentDoesNotHideAJobOrItsSteps"],
        ["Faults"] =
            ["CompleteJob_IsNotReported", "BothFaults_AreNamedOnOneLine"],
        ["FirstTestStep"] =
            ["CreateAfterTheTestStep_IsReported", "CompleteJob_IsNotReported"],
        ["GatedJobs"] =
            ["CommittedWorkflows_GiveTheGateAtLeastOneJobToCheck", "EveryWorkflowThatNamesTheSwitch_ContributesAGatedJob"],
        ["IsEnabled"] =
            ["AJobThatDisablesCrashDumps_IsReported", "AnEnableValueInAnUnreadableShape_CountsAsEnabled"],
        ["JobNames"] =
            ["CommittedWorkflow_ParsesEveryJobItDeclares", "AQuotedJobKeyIsStillAJob"],
        ["JoinContinuations"] =
            ["ABackslashContinuationDoesNotHideTheCommand"],
        ["KeysOf"] =
            ["EveryKeyOnAGatedJob_IsReadOrDismissed", "CommittedWorkflow_ParsesEveryJobItDeclares"],
        ["KeysByGatedJob"] =
            ["EveryGatedJob_GivesTheReaderAtLeastOneKey", "EveryKeyOnAGatedJob_IsReadOrDismissed"],
        ["SurfaceKeys"] =
            ["AContainerKeyOnAGatedJob_IsSeenByTheKeyReader", "EveryKeyTheGateHasNeverClassified_IsNamed"],
        ["Disposition.ReadByTheGate"] =
            ["EveryDismissalIsKeptByACommittedGatedJob", "TheProvenSet_IsExactly"],
        ["Disposition.Reason"] =
            ["EveryEntryInTheProvenSet_NamesASurfaceAndAnswers", "EveryKeyOnAGatedJob_IsReadOrDismissed"],
        ["Read"] =
            ["EveryDismissalIsKeptByACommittedGatedJob", "EveryEntryInTheProvenSet_NamesASurfaceAndAnswers"],
        ["Dismissed"] =
            ["EveryDismissalIsKeptByACommittedGatedJob", "EveryEntryInTheProvenSet_NamesASurfaceAndAnswers"],
        ["KeysOnGatedJobs"] =
            ["EveryKeyOnAGatedJob_IsReadOrDismissed", "AJobThatEnablesCrashDumpsItself_StillContributesItsKeys"],
        ["RecognizedKeys"] =
            ["AJobKeyTheGateHasNeverClassified_IsRefused", "TheProvenSet_IsExactly"],
        ["Unclassified"] =
            ["AStepKeyTheGateHasNeverClassified_IsRefused", "EveryKeyTheGateHasNeverClassified_IsNamed"],
        ["LastTestStep"] =
            ["UploadBeforeTheTestStep_IsReported", "CompleteJob_IsNotReported"],
        ["Lines"] =
            ["AnUploadPathWrittenAsASequence_IsRead", "AnUploadPathInAnUnreadableShape_IsReported"],
        ["Map"] =
            ["AnUploadPathInAnUnreadableShape_IsReported"],
        ["NamesTheCrashDumpSwitch"] =
            ["TheSwitchSetInTheEnvMapping_Counts", "TheSwitchNamedOnlyInAComment_DoesNotCount"],
        ["OneLine"] =
            ["AWorkflowThatIsNotValidYaml_IsReportedByName"],
        ["Parse"] =
            ["CommittedWorkflow_ParsesEveryJobItDeclares", "AWorkflowThatIsNotValidYaml_IsReportedByName"],
        ["ReadSteps"] =
            ["ABareDashListItemIsStillAStep", "AJobWhoseStepsAreNotASequence_IsNotGated"],
        ["ReadWorkflows"] =
            ["CommittedWorkflows_EveryDotnetTestJobCanProduceACrashDump", "CommittedWorkflows_GiveTheGateAtLeastOneJobToCheck"],
        ["RunsAfterAFailedStep"] =
            ["AnUploadWithNoCondition_IsReported", "AnUploadThatSkipsFailedRuns_IsReported"],
        ["RunsWithoutAFailure"] =
            ["AContinueOnErrorTestStep_WithAnUnconditionalUpload_IsAccepted", "AContinueOnErrorTestStep_WithAFailureUpload_IsReported"],
        ["RunsDotnetTest"] =
            ["ProseThatNamesTheCommandDoesNotEnterTheJobSet", "AScriptFileHidesTheCommand_AndTheJobIsNotGated"],
        ["Scalar"] =
            ["AnUploadPathWrittenAsASequence_IsRead", "AnUploadPathInAnUnreadableShape_IsReported"],
        ["IsTheUploadAction"] =
            ["TheUploadActionAtAnyVersion_IsAccepted", "AnotherActionThatIsNotTheUpload_IsReported"],
        ["UncoveredJobReport"] =
            ["CompleteJob_IsNotReported", "BothFaults_AreNamedOnOneLine"],
        ["UnknownMarker"] =
            ["AnEnableValueInAnUnreadableShape_CountsAsEnabled", "AnEmptyEnableValue_IsReportedAsDisabled"],
        ["UploadAction"] =
            ["TheUploadActionAtAnyVersion_IsAccepted", "AnotherActionThatIsNotTheUpload_IsReported"],
        ["WritesToGithubEnv"] =
            ["AStepThatWritesToGithubEnvAfterTheTests_IsAccepted", "AStepThatWritesToGithubEnvBeforeTheTests_IsReported"],
        ["Uploads"] =
            ["AnUploadThatNamesTheDumpDirectory_IsAccepted", "AnUploadPathThatIsNotTheExactDirectory_IsReported"],
        ["Job.CommandSites"] =
            ["ADotnetTestNestedInAParallelGroup_IsGated", "ProseThatNamesTheCommandDoesNotEnterTheJobSet"],
        ["RunsTests"] =
            ["ADotnetTestNestedInAParallelGroup_IsGated", "AScriptFileHidesTheCommand_AndTheJobIsNotGated"],
        ["CommandSitesIn"] =
            ["ADotnetTestNestedTwoGroupsDeep_IsGated", "ADotnetTestHandedToAnActionAsAnInput_IsGated"],
        ["CommandSite.Path"] =
            ["ADotnetTestNestedInAParallelGroup_IsGated", "AShellNameNothingSpells_IsRefused"],
        ["CommandSite.Unreadable"] =
            ["AShellNameNothingSpells_IsRefused", "CompleteJob_IsNotReported"],
        ["ReadCommand"] =
            ["ARunValueWrittenAsASequence_StillGatesTheJob", "ARunValueInAShapeTheGateCannotRead_IsRefused"],
        ["Extend"] =
            ["ADotnetTestFromAStepEnvValue_IsGated", "ADotnetTestFromAJobEnvValue_IsGated"],
        ["Expand"] =
            ["AnEnvValueThatCarriesAMatrixCell_IsResolved", "ADotnetTestFromAMatrixCell_IsGated"],
        ["ExpansionPasses"] =
            ["AnEnvValueThatCarriesAMatrixCell_IsResolved"],
        ["Substitute"] =
            ["ADotnetTestFromAJobEnvValue_IsGated", "AShellNameNothingSpells_IsRefused"],
        ["Reference"] =
            ["ADotnetTestFromAMatrixCell_IsGated", "ANameTheScriptIntroduces_IsNotRefused"],
        ["SpelledExpression"] =
            ["AnExpressionThisFileDoesNotSpell_IsDeclined", "AMatrixKeyTheJobDoesNotDeclare_IsRefused"],
        ["RunnerVariables"] =
            ["TheRunnerVariables_AreExactly", "AShellNameNothingSpells_IsRefused"],
        ["SupplierNames"] =
            ["TheSuppliersTheReaderCanReach_AreExactly", "EveryCarrierFormNamesAnArmAndAnswers"],
        ["CarrierArms"] =
            ["EveryArmTheReaderMatches_HasADisposition", "TheCarrierForms_AreExactly"],
        ["CandidateSeparator"] =
            ["AMatrixKeyWithSeveralValues_IsStillRead", "AnEnvValueInAShapeTheGateCannotRead_RefusesTheCommand"],
        ["LiteralValue"] =
            ["ALiteralAssignmentEarlierInTheScript_IsTheValue", "ANameTheScriptIntroduces_IsNotRefused"],
        ["Scope.Values"] =
            ["ADotnetTestFromAJobEnvValue_IsGated", "ADotnetTestFromAStepEnvValue_IsGated"],
        ["Scope.Unreadable"] =
            ["AnUnreadableScopeBetweenTheCommandAndItsValue_IsRefused", "CompleteJob_IsNotReported"],
        ["AnyBracedExpansion"] =
            ["AnArraySubscript_IsRefusedRatherThanRead", "AnIndirectExpansion_IsRefused"],
        ["ContradictionMarker"] =
            ["EveryCarrierFormActsAsTheTableSays", "TheCarrierForms_AreExactly"],
        ["Splicing"] =
            ["EveryOperatorAnArmAdmits_FollowsThatArmsRule", "AReplacementExpansion_IsRefused"],
        ["Stripping"] =
            ["EveryOperatorAnArmAdmits_FollowsThatArmsRule", "AStrippedExpansionOverARunnerName_IsDeclined"],
        ["Sequencing"] =
            ["ABindingAfterEverySequencingSeparator_IsRead", "NoOperatorBelongsToTwoSets"],
        ["Guarding"] =
            ["ABindingBehindEveryGuardingSeparator_IsRefused", "NoOperatorBelongsToTwoSets"],
        ["Alternation"] =
            ["EveryOperatorAnArmAdmits_FollowsThatArmsRule", "ABindingAfterEverySequencingSeparator_IsRead"],
        ["ShellName"] =
            ["AShellNameNothingSpells_IsRefused", "ANameTheScriptIntroduces_IsNotRefused"],
        ["GuardedBinding"] =
            ["ABindingBehindEveryGuardingSeparator_IsRefused", "ABindingAfterEverySequencingSeparator_IsRead"],
        ["ScriptConditional"] =
            ["ABindingBehindEveryGuardingSeparator_IsRefused", "TheSuppliersTheReaderCanReach_AreExactly"],
        ["ArmOperators"] =
            ["EveryOperatorAnArmAdmits_FollowsThatArmsRule", "AReplacementExpansion_IsRefused"],
        ["Piping"] =
            ["AMatrixKeyWithSeveralValues_IsStillReadWithAnotherCommandInTheScript", "NoOperatorBelongsToTwoSets"],
        ["CommandBreak"] =
            ["AMatrixKeyWithSeveralValues_IsStillReadWithAnotherCommandInTheScript", "ANameWithSeveralValuesSplicedIntoACommand_IsDeclined"],
        ["CommandAround"] =
            ["AMatrixKeyWithSeveralValues_IsStillReadWithAnotherCommandInTheScript", "ANameWithSeveralValuesSplicedIntoACommand_IsDeclined"],
        ["WorkflowDirectory"] =
            ["AJobThatCallsAWorkflowInThisDirectory_IsNotRefused", "AJobThatCallsAWorkflowElsewhere_IsRefused"],
        ["WorkflowExtensions"] =
            ["AJobThatCallsAWorkflowInThisDirectory_IsNotRefused", "AJobThatCallsAFileThatIsNotAWorkflow_IsRefused"],
        ["NamesAWorkflowTheGateReads"] =
            ["AJobThatCallsAWorkflowInThisDirectory_IsNotRefused", "AJobThatCallsAWorkflowElsewhere_IsRefused"],
        ["CommandsInAnotherFile"] =
            ["AStepThatRunsAnActionInThisRepository_IsRefused", "NoCommittedJobRunsACommandInAFileTheGateDoesNotRead"],
        ["Job.Uses"] =
            ["AJobThatCallsAWorkflowElsewhere_IsRefused", "AJobThatCallsAWorkflowInThisDirectory_IsNotRefused"],
        ["CarrierDisposition.Reason"] =
            ["EveryRefusingCarrierForm_PutsItsReasonInTheReport", "TheReasonsHeldByAnIndependentEncoding_AreCountedNotDescribed"],
        ["Names"] =
            ["AnAssignmentTheShellRewrites_IsNotReadAsItsText", "EveryRefusingCarrierForm_PutsItsReasonInTheReport"],
        ["ComputedByTheShell"] =
            ["ANameTheScriptIntroduces_IsNotRefused", "AnAssignmentTheShellRewrites_IsNotReadAsItsText"],
        ["ScriptUnreadable"] =
            ["TheSuppliersTheReaderCanReach_AreExactly", "AnAssignmentTheShellRewrites_IsNotReadAsItsText"],
        ["SpelledExactly"] =
            ["AnAssignmentTheShellRewrites_IsNotReadAsItsText", "ALiteralAssignmentEarlierInTheScript_IsTheValue"],
        ["CarrierDisposition.Action"] =
            ["TheCarrierForms_AreExactly", "EveryCarrierFormNamesAnArmAndAnswers"],
        ["Reads"] =
            ["TheCarrierForms_AreExactly", "ADotnetTestFromAMatrixCell_IsGated"],
        ["Declines"] =
            ["TheCarrierForms_AreExactly", "ANameTheScriptIntroduces_IsNotRefused"],
        ["Refuses"] =
            ["TheCarrierForms_AreExactly", "AShellNameNothingSpells_IsRefused"],
        ["Binding"] =
            ["ALiteralAssignmentEarlierInTheScript_IsTheValue", "ANameTheScriptIntroduces_IsNotRefused"],
        ["WordList"] =
            ["AForLoopOverAWordListTheFileSpells_IsRead", "AForLoopOverAListTheShellBuilds_IsDeclined"],
        ["ManyValuesInPart"] =
            ["TheSuppliersTheReaderCanReach_AreExactly", "ANameWithSeveralValuesSplicedIntoACommand_IsDeclined"],
        ["Matrix"] =
            ["TheSuppliersTheReaderCanReach_AreExactly", "ADotnetTestFromAMatrixCell_IsGated"],
        ["MatrixUnreadable"] =
            ["TheSuppliersTheReaderCanReach_AreExactly", "AMatrixValueInAShapeTheGateCannotRead_IsRefused"],
        ["Env"] =
            ["TheSuppliersTheReaderCanReach_AreExactly", "ADotnetTestFromAJobEnvValue_IsGated"],
        ["EnvUnreadable"] =
            ["TheSuppliersTheReaderCanReach_AreExactly", "AnEnvValueInAShapeTheGateCannotRead_RefusesTheCommand"],
        ["ScopeUnreadable"] =
            ["TheSuppliersTheReaderCanReach_AreExactly", "AnUnreadableScopeBetweenTheCommandAndItsValue_IsRefused"],
        ["Runner"] =
            ["TheSuppliersTheReaderCanReach_AreExactly", "TheRunnerVariables_AreExactly"],
        ["ScriptLiteral"] =
            ["TheSuppliersTheReaderCanReach_AreExactly", "ALiteralAssignmentEarlierInTheScript_IsTheValue"],
        ["ScriptProduced"] =
            ["TheSuppliersTheReaderCanReach_AreExactly", "ANameTheScriptIntroduces_IsNotRefused"],
        ["Runtime"] =
            ["TheSuppliersTheReaderCanReach_AreExactly", "AnExpressionThisFileDoesNotSpell_IsDeclined"],
        ["Unanswered"] =
            ["TheSuppliersTheReaderCanReach_AreExactly", "AShellNameNothingSpells_IsRefused"],
        ["RecognizedCarriers"] =
            ["TheCarrierForms_AreExactly", "EveryCarrierFormNamesAnArmAndAnswers"],
        ["Carrier"] =
            ["AShellNameNothingSpells_IsRefused", "ABracedExpansionWithNoValueBehindIt_IsRefused"],
        ["Expression"] =
            ["AMatrixKeyTheJobDoesNotDeclare_IsRefused", "AnEnvNameNoBlockDeclares_IsRefused"],
        ["BindersIn"] =
            ["ALiteralAssignmentEarlierInTheScript_IsTheValue", "AnExportedAssignment_IsRead"],
        ["BinderAt"] =
            ["ABinderAfterTheUse_DoesNotDeclineIt", "TheLastBindingBeforeTheUse_IsTheOneRead"],
        ["ScriptBinder"] =
            ["ANameTheScriptIntroduces_IsNotRefused", "AForLoopVariable_IsNotRefused"],
        ["MatrixValues"] =
            ["ADotnetTestFromAMatrixCell_IsGated", "ADotnetTestFromAMatrixIncludeRow_IsGated"],
        ["Collect"] =
            ["ADotnetTestFromAMatrixIncludeRow_IsGated", "AMatrixKeyTheJobDoesNotDeclare_IsRefused"],
        ["Add"] =
            ["ADotnetTestFromAMatrixCell_IsGated", "ADotnetTestFromAMatrixIncludeRow_IsGated"],
        ["UnreadableCommands"] =
            ["AShellNameNothingSpells_IsRefused", "CompleteJob_IsNotReported"],
        ["TestSteps"] =
            ["ADotnetTestFromAMatrixCell_IsGated", "CreateAfterTheTestStep_IsReported"],
        ["Placed"] =
            ["ADotnetTestFromAJobEnvValue_IsGated", "ADotnetTestNestedInAParallelGroup_IsGated"],
        ["TestSites"] =
            ["ADotnetTestNestedInAParallelGroup_IsGated", "AShellNameNothingSpells_IsRefused"],
        ["Unplaced"] =
            ["ADotnetTestNestedInAParallelGroup_IsGated", "AParallelGroupThatRunsNoTest_IsRefusedOnItsKey"],
        ["UnplacedTestCommands"] =
            ["ADotnetTestNestedInAParallelGroup_IsGated", "CompleteJob_IsNotReported"],
        ["AccountedActions"] =
            ["TheAccountedActions_AreExactly", "AnActionBeforeTheTestsWithNoAccount_IsReported"],
        ["UnaccountedActions"] =
            ["AnActionBeforeTheTestsWithNoAccount_IsReported", "AnActionAfterTheLastTestStep_NeedsNoAccount"],
        ["ActionsInGatedJobs"] =
            ["EveryActionACommittedGatedJobRunsBeforeItsTests_IsAccounted", "EveryAccountIsKeptByACommittedGatedJob"],
    };

    /// <summary>
    /// A member that decides nothing carries an excuse rather than a row.
    /// The excuse names its reason, and pins the member's own text.
    /// </summary>
    /// <remarks>
    /// The pin is the whole member, with whitespace collapsed. Any edit to
    /// an excused member fails, which asks whoever made it to justify the
    /// excuse again. That is wider than "it began reading nodes", and it is
    /// exact. A doc comment is leading trivia, so rewording one is free.
    /// </remarks>
    private static readonly Dictionary<string, (string Reason, string Body)> ExcusedMembers =
        new(StringComparer.Ordinal)
        {
            ["Name"] = (
                "formatting only, decides nothing",
                """private static string Name(string workflow, Job job) => workflow + " job '" + job.Name + "'";"""),
        };


    /// <summary>
    /// Each member of the schema reader, and the tests that pin it. The reader
    /// that answers what the schema says is under the same discipline as the
    /// reader that answers what a workflow says.
    /// </summary>
    private static readonly Dictionary<string, string[]> PinnedSchemaRows = new(StringComparer.Ordinal)
    {
        ["SourceUrl"] =
            ["TheVendoredSchema_HasNotGoneStale"],
        ["FetchedOn"] =
            ["TheVendoredSchema_HasNotGoneStale"],
        ["Digest"] =
            ["TheVendoredSchema_IsTheCopyThatWasReviewed"],
        ["StaleAfterDays"] =
            ["TheVendoredSchema_HasNotGoneStale"],
        ["Surfaces"] =
            ["TheVendoredSchema_DefinesTheseKeys", "EverySurfaceTheSchemaIsReadAt_ClosesItsKeyList"],
        ["CopyOnDisk"] =
            ["TheVendoredSchema_IsTheCopyThatWasReviewed", "TheVendoredSchema_DefinesTheseKeys"],
        ["DigestOnDisk"] =
            ["TheVendoredSchema_IsTheCopyThatWasReviewed"],
        ["AgeInDays"] =
            ["TheVendoredSchema_HasNotGoneStale"],
        ["DeclaredKeys"] =
            ["TheVendoredSchema_DefinesTheseKeys", "TheSchemaAxis_ReachesBothAnswers"],
        ["SurfacesThatAcceptAnyOtherKey"] =
            ["EverySurfaceTheSchemaIsReadAt_ClosesItsKeyList"],
        ["JobForms"] =
            ["TheSchemaAllowsTheseJobForms"],
        ["UnnamedForm"] =
            ["TheSchemaAllowsTheseJobForms"],
        ["Alternatives"] =
            ["TheSchemaAllowsTheseJobForms"],
        ["DefinitionName"] =
            ["TheSchemaAllowsTheseJobForms"],
        ["Properties"] =
            ["TheVendoredSchema_DefinesTheseKeys"],
        ["Node"] =
            ["TheVendoredSchema_DefinesTheseKeys", "EverySurfaceTheSchemaIsReadAt_ClosesItsKeyList"],
        ["StepKeysThatNestSteps"] =
            ["TheSchemaNestsStepsUnderTheseKeysOnly"],
        ["PointsAtAStep"] =
            ["TheSchemaNestsStepsUnderTheseKeysOnly"],
    };

    private static string TestsSource() =>
        File.ReadAllText(Path.Combine(
            GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests.E2E",
            "WorkflowCrashDumpTests.cs"));

    /// <summary>
    /// The reader's own text, found from the type rather than from a path.
    /// </summary>
    /// <remarks>
    /// A written path is a second hand-kept side: it goes on resolving to a
    /// file after the type has moved out of it, and the pin then crosses the
    /// members of whatever is left there.
    /// <see cref="WorkflowReaderSurface.SourceOf"/> asks the compiled sources
    /// which file declares the type, and refuses when the answer is not one.
    /// </remarks>
    private static string ReaderSource() =>
        File.ReadAllText(WorkflowReaderSurface.SourceOf(typeof(WorkflowCrashDumps)));

    private static string SchemaReaderSource() =>
        File.ReadAllText(WorkflowReaderSurface.SourceOf(typeof(WorkflowSchema)));

    // ---- The committed workflows ---------------------------------------------

    /// <summary>
    /// The membership pin. This class holds a claim about a workflow file, so
    /// it belongs in the one job a draft pull request runs — and it says so
    /// against the committed filter rather than trusting its own name, because
    /// a rename would otherwise drop it out of that job in silence.
    /// </summary>
    [Fact]
    public void ThisGate_IsSelectedByTheJobThatRunsOnADraft() =>
        DraftProofJob.AssertSelects(typeof(WorkflowCrashDumpTests));

    [Fact]
    public void CommittedWorkflows_EveryDotnetTestJobCanProduceACrashDump()
    {
        var workflows = WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot());

        var report = WorkflowCrashDumps.UncoveredJobReport(workflows);

        Assert.True(
            report.Length == 0,
            "A job runs `dotnet test` under an enabled crash-dump setting, or may run one, "
                + "and the gate cannot say it would keep the dump. Each line below names "
                + "what to do: add the create or the on-failure upload step, un-nest a "
                + "command, spell a value this file leaves to the runner, or answer an "
                + "action in WorkflowCrashDumps.AccountedActions.\n" + report);
    }

    [Fact]
    public void CommittedWorkflows_GiveTheGateAtLeastOneJobToCheck()
    {
        var gated = WorkflowCrashDumps.GatedJobs(WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot()));

        Assert.True(
            gated.Count > 0,
            "No workflow enables crash dumps over a `dotnet test` job, so the gate above "
                + "asserts nothing. Restore the crash-dump env block, or delete both tests.");
    }

    /// <summary>
    /// The gated set is exactly these jobs. A job leaving it is the failure
    /// this whole gate is about, and it is silent at every coarser altitude.
    /// </summary>
    /// <remarks>
    /// A count over the corpus stays green while one job goes dark, and so does
    /// a count per file: <c>dotnet-tests.yml</c> holds four gated jobs, so
    /// three of them keep the file non-empty on their own. That is the aggregate
    /// shape the reader itself refuses one altitude down, at
    /// <c>KeysByGatedJob</c> — <i>a union over several is non-empty while one of
    /// them is dark</i> — and it is why every escape this gate has had was
    /// silent rather than loud. The set is named here, so a job that stops being
    /// judged has to be restored or removed on purpose.
    /// </remarks>
    [Fact]
    public void TheGatedJobs_AreExactly()
    {
        string[] expected =
        [
            "analyzer.yml job 'analyzer'",
            "dotnet-tests.yml job 'suites'",
            "dotnet-tests.yml job 'e2e'",
            "dotnet-tests.yml job 'windows-collation'",
            "dotnet-tests.yml job 'timezone'",
            "dotnet-tests.yml job 'verification'",
            "dotnet-tests.yml job 'workflow-gates'",
            "release.yml job 'release'",
        ];

        var actual = WorkflowCrashDumps.GatedJobs(
            WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot()));

        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "The gate no longer judges exactly the jobs this test pins. A job that left the "
                + "set is running `dotnet test` where the gate cannot see it — check what "
                + "carries the command into its `run:`. A job that joined is new and needs "
                + "naming here.\n"
                + "pinned: " + string.Join(", ", expected) + "\n"
                + "judged: " + string.Join(", ", actual));
    }

    /// <summary>
    /// A whole-corpus guard goes coarse as workflows are added: one file alone
    /// keeps it green. This one asks the question of each file.
    /// </summary>
    [Fact]
    public void EveryWorkflowThatNamesTheSwitch_ContributesAGatedJob()
    {
        var workflows = WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot());
        var naming = workflows.Where(entry => WorkflowCrashDumps.NamesTheCrashDumpSwitch(entry.Yaml)).ToList();

        Assert.NotEmpty(naming);

        foreach (var entry in naming)
        {
            Assert.True(
                WorkflowCrashDumps.GatedJobs([entry]).Count > 0,
                entry.Workflow + " names the crash-dump switch, but the gate reads no `dotnet test` "
                    + "job in it. The gate stopped checking that file.");
        }
    }

    /// <summary>
    /// Pins the parse, not the rule. A job the reader silently drops leaves the
    /// rule green, so the reader must name every job the file declares.
    /// </summary>
    [Fact]
    public void CommittedWorkflow_ParsesEveryJobItDeclares()
    {
        string[] expected =
        [
            "suites", "e2e", "trulic", "windows-collation", "timezone", "verification", "test", "benchmark-smoke",
            "no-solver-probe", "workflow-gates",
        ];

        var actual = WorkflowCrashDumps.JobNames(CommittedWorkflow());

        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "dotnet-tests.yml no longer declares the job list this test pins. Add or remove the "
                + "job name here when you add or remove a job.\n"
                + "pinned: " + string.Join(", ", expected) + "\n"
                + "parsed: " + string.Join(", ", actual));
    }

    // ---- The enumeration is derived from the reader --------------------------

    /// <summary>
    /// Every member the reader declares carries a row or an excuse.
    /// </summary>
    /// <remarks>
    /// The left side comes from the reader's syntax tree, and it is every
    /// method, property, field and record parameter. A new member is therefore
    /// in the table on the day it is written. It cannot wait to be listed.
    /// </remarks>
    [Fact]
    [PinsTheMembersOf(typeof(WorkflowCrashDumps))]
    public void EveryMemberOfTheReaderIsPinnedOrExcused()
    {
        var declared = WorkflowReaderSurface.DeclaredMembers(ReaderSource());
        var covered = PinnedRows.Keys.Concat(ExcusedMembers.Keys).ToHashSet(StringComparer.Ordinal);

        var loose = declared.Where(name => !covered.Contains(name)).ToList();
        Assert.True(
            loose.Count == 0,
            "The reader declares these members, and nothing pins them: "
                + string.Join(", ", loose)
                + ". Add a row to PinnedRows naming the tests that pin what each one "
                + "understands and what it refuses. Add it to ExcusedMembers only if it "
                + "decides nothing, and say why.");

        var stale = covered.Where(name => !declared.Contains(name)).OrderBy(
            name => name, StringComparer.Ordinal).ToList();
        Assert.True(
            stale.Count == 0,
            "These rows or excuses name a member the reader no longer has: "
                + string.Join(", ", stale) + ". Remove it, or restore the member.");
    }

    /// <summary>
    /// An excused member must still be the member that was excused.
    /// </summary>
    /// <remarks>
    /// The excuse says the member decides nothing. That claim ages the moment
    /// somebody edits it, so the text is pinned and any edit fails here.
    /// </remarks>
    [Fact]
    public void EveryExcusedMemberIsStillTheMemberThatWasExcused()
    {
        foreach (var (name, excuse) in ExcusedMembers)
        {
            Assert.Equal(excuse.Body, WorkflowReaderSurface.BodyOf(ReaderSource(), name));
        }
    }

    /// <summary>
    /// Every member the schema reader declares carries a row.
    /// </summary>
    /// <remarks>
    /// Same default as the reader beside it: a member is in the table on the
    /// day it is written, and it leaves only by being deleted. A reader with no
    /// such gate can grow a member that decides something and is pinned by
    /// nothing.
    /// </remarks>
    [Fact]
    public void EveryMemberOfTheSchemaReaderIsPinned()
    {
        var declared = WorkflowReaderSurface.DeclaredMembers(SchemaReaderSource());

        var loose = declared.Where(name => !PinnedSchemaRows.ContainsKey(name)).ToList();
        Assert.True(
            loose.Count == 0,
            "The schema reader declares these members, and nothing pins them: "
                + string.Join(", ", loose)
                + ". Add a row to PinnedSchemaRows naming the tests that pin each one.");

        var stale = PinnedSchemaRows.Keys.Where(name => !declared.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal).ToList();
        Assert.True(
            stale.Count == 0,
            "These rows name a member the schema reader no longer has: "
                + string.Join(", ", stale) + ". Remove it, or restore the member.");
    }

    /// <summary>
    /// A row that names a test which does not exist pins nothing.
    /// </summary>
    [Fact]
    public void EveryPinnedRowNamesTestsThatExist()
    {
        var declared = typeof(WorkflowCrashDumpTests)
            .GetMethods()
            .Select(method => method.Name)
            .ToHashSet(StringComparer.Ordinal);

        var missing = PinnedRows.Concat(PinnedSchemaRows)
            .SelectMany(row => row.Value.Select(test => (row.Key, test)))
            .Where(entry => !declared.Contains(entry.test))
            .Select(entry => entry.Key + " -> " + entry.test)
            .ToList();

        Assert.True(
            missing.Count == 0,
            "These rows name a test this class does not declare: " + string.Join(", ", missing));
    }

    /// <summary>
    /// Every key the committed gated jobs declare is in the proven set.
    /// </summary>
    /// <remarks>
    /// This fails when a gated job grows a key nobody has classified. The
    /// answer is one line, and it forces the question that matters. Can this
    /// key move the dump, or stop it being written? The left side is read from
    /// the workflow files, and the right side is the reader's own set, so a
    /// key nobody has read about still has to be answered.
    /// </remarks>
    [Fact]
    public void EveryKeyOnAGatedJob_IsReadOrDismissed()
    {
        var declared = WorkflowCrashDumps.KeysOnGatedJobs(
            WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot()));

        Assert.NotEmpty(declared);

        var unanswered = declared.Where(key => !WorkflowCrashDumps.RecognizedKeys.ContainsKey(key)).ToList();
        Assert.True(
            unanswered.Count == 0,
            "A gated job or step declares these keys, and the proven set does not answer "
                + "them: " + string.Join(", ", unanswered)
                + ". Say what the gate does about each in WorkflowCrashDumps.RecognizedKeys: "
                + "read it, or say why it cannot move the dump.");
    }

    /// <summary>
    /// Every gated job gives the key reader at least one key.
    /// </summary>
    /// <remarks>
    /// The thing this guards is one job: a job is where the reader can stop
    /// reading. A count over a file, or over the corpus, stays non-empty while
    /// one of its jobs is dark.
    /// <para>
    /// The two selections must also agree. A job the report judges and the key
    /// reader skips is a job whose keys nobody classifies.
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryGatedJob_GivesTheReaderAtLeastOneKey()
    {
        var workflows = WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot());
        var byJob = WorkflowCrashDumps.KeysByGatedJob(workflows);

        Assert.NotEmpty(byJob);

        foreach (var (job, keys) in byJob)
        {
            Assert.True(
                keys.Count > 0,
                job + " is gated, and the key reader takes no key off it. The key reader "
                    + "stopped reading that job.");
        }

        Assert.True(
            WorkflowCrashDumps.GatedJobs(workflows)
                .SequenceEqual(byJob.Select(entry => entry.Job), StringComparer.Ordinal),
            "The gate judges one set of jobs and the key reader reads another.\n"
                + "judged: " + string.Join(", ", WorkflowCrashDumps.GatedJobs(workflows)) + "\n"
                + "read: " + string.Join(", ", byJob.Select(entry => entry.Job)));
    }

    /// <summary>
    /// A dismissal is kept by a committed workflow that needs it. One that no
    /// gated job declares any more is stale, and stale is how the set grows
    /// into the hand-kept list this gate exists not to be.
    /// </summary>
    /// <remarks>
    /// The keys the reader reads are exempt: they are answered by the reader
    /// rather than by a file. So is the container surface, because no committed
    /// gated job declares a container, so no file can keep it.
    /// </remarks>
    [Fact]
    public void EveryDismissalIsKeptByACommittedGatedJob()
    {
        var declared = WorkflowCrashDumps.KeysOnGatedJobs(
            WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot()));

        var stale = WorkflowCrashDumps.RecognizedKeys
            .Where(entry => !entry.Value.ReadByTheGate)
            .Where(entry => !entry.Key.StartsWith("container:", StringComparison.Ordinal))
            .Select(entry => entry.Key)
            .Where(key => !declared.Contains(key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            stale.Count == 0,
            "The proven set dismisses these keys, and no gated job declares them any "
                + "more: " + string.Join(", ", stale) + ". Remove the entry.");
    }

    /// <summary>
    /// The proven set is exactly this, and it is not empty. A set that grew
    /// silently would refuse less each time it grew, and a refusal that refuses
    /// nothing passes whatever it is handed.
    /// </summary>
    /// <remarks>
    /// Adding a key here is the deliberate act the gate is asking for. The
    /// reason lives beside the key in the reader, where it is reviewed.
    /// <para>
    /// Both halves are pinned. A key marked read is exempt from the guard that
    /// keeps a dismissal honest, so which keys carry that mark is as much the
    /// contract as which keys are in the set at all.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheProvenSet_IsExactly()
    {
        string[] expected =
        [
            "container:credentials", "container:env", "container:image",
            "job:container", "job:defaults", "job:env", "job:if", "job:needs", "job:permissions",
            "job:runs-on", "job:steps", "job:strategy",
            "step:continue-on-error", "step:env", "step:id", "step:if", "step:name",
            "step:run", "step:timeout-minutes", "step:uses", "step:with",
            "step:working-directory",
        ];

        string[] expectedRead =
        [
            "job:container", "job:defaults", "job:env", "job:steps",
            "step:continue-on-error", "step:env", "step:if", "step:run", "step:uses",
            "step:with", "step:working-directory",
        ];

        var actual = WorkflowCrashDumps.RecognizedKeys.Keys
            .OrderBy(key => key, StringComparer.Ordinal).ToList();

        Assert.NotEmpty(actual);
        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "The proven set no longer holds exactly the keys this test pins. A key enters "
                + "it by being read, or by reaching a committed gated job and being "
                + "dismissed with a reason. Name it here when it does.\n"
                + "pinned: " + string.Join(", ", expected) + "\n"
                + "actual: " + string.Join(", ", actual));

        var read = WorkflowCrashDumps.RecognizedKeys
            .Where(entry => entry.Value.ReadByTheGate)
            .Select(entry => entry.Key)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(read);
        Assert.True(
            expectedRead.SequenceEqual(read, StringComparer.Ordinal),
            "The gate reads a different set of keys than this test pins. Marking a key read "
                + "exempts it from EveryDismissalIsKeptByACommittedGatedJob, so say here "
                + "which keys carry that mark.\n"
                + "pinned: " + string.Join(", ", expectedRead) + "\n"
                + "actual: " + string.Join(", ", read));
    }

    /// <summary>
    /// Every entry names a surface the gate reads and says what it does. An
    /// entry with no reason answers nothing.
    /// </summary>
    [Fact]
    public void EveryEntryInTheProvenSet_NamesASurfaceAndAnswers()
    {
        foreach (var (key, answer) in WorkflowCrashDumps.RecognizedKeys)
        {
            Assert.True(
                key.StartsWith("job:", StringComparison.Ordinal)
                || key.StartsWith("step:", StringComparison.Ordinal)
                || key.StartsWith("container:", StringComparison.Ordinal),
                key + " names no surface the gate reads.");

            Assert.False(
                string.IsNullOrWhiteSpace(answer.Reason), key + " carries no reason.");
        }
    }

    // ---- Rule 1: the workflow must enable crash dumps ------------------------

    [Fact]
    public void AWorkflowThatRunsTestsWithoutCrashDumps_IsReported()
    {
        var absent = """
            jobs:
              suites:
                steps:
                  - run: dotnet test src/A/A.csproj
            """;

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but the workflow does not enable crash dumps",
            Report(absent));

        var disabled = CompleteJob.Replace(
            "DOTNET_DbgEnableMiniDump: '1'", "DOTNET_DbgEnableMiniDump: '0'", StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but the workflow does not enable crash dumps",
            Report(disabled));
    }

    /// <summary>
    /// A mention of the switch is not a setting. The guard reads the parsed env
    /// mapping, so a comment naming the key does not count.
    /// </summary>
    [Fact]
    public void TheSwitchNamedOnlyInAComment_DoesNotCount()
    {
        var yaml = """
            # This workflow does not set DOTNET_DbgEnableMiniDump anywhere.
            jobs:
              suites:
                steps:
                  - run: dotnet build src/A/A.csproj
            """;

        Assert.False(WorkflowCrashDumps.NamesTheCrashDumpSwitch(yaml));
    }

    [Fact]
    public void TheSwitchSetInTheEnvMapping_Counts()
    {
        Assert.True(WorkflowCrashDumps.NamesTheCrashDumpSwitch(CompleteJob));
    }

    /// <summary>
    /// A mapping is a shape the reader has no value for. The switch counts as
    /// on, and the job is still checked. That refuses more, rather than less.
    /// </summary>
    /// <remarks>
    /// The fixture must be a mapping. A sequence carries scalars, so the
    /// reader has a value for it and the shape would be readable.
    /// </remarks>
    [Fact]
    public void AnEnableValueInAnUnreadableShape_CountsAsEnabled()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump:
                nested: value
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - run: dotnet test src/A/A.csproj
            """;

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but no step before the first test step "
                + "runs exactly `mkdir -p dumps` and it does not upload dumps/ after the last "
                + "test step, on failure",
            Report(yaml));
    }

    // ---- The dump name is read in one shape, or refused ----------------------

    [Fact]
    public void DumpDirectory_ComesFromTheConfiguredDumpName()
    {
        Assert.Equal("dumps", WorkflowCrashDumps.DumpDirectory(CompleteJob));

        var renamed = CompleteJob.Replace("/dumps/", "/crash/", StringComparison.Ordinal);

        Assert.Equal("crash", WorkflowCrashDumps.DumpDirectory(renamed));
    }

    /// <summary>
    /// The gate reads one dump-name shape. Every other spelling is refused, not
    /// resolved, because resolving a path is what this gate does not do.
    /// </summary>
    [Theory]
    [InlineData("coredump.%p.dmp")]
    [InlineData("/dumps/coredump.%p.dmp")]
    [InlineData("${{ github.workspace }}/nested/dumps/coredump.%p.dmp")]
    [InlineData("${{ env.ROOT }}/dumps/coredump.%p.dmp")]
    [InlineData("${{ github.workspace }}/../dumps/coredump.%p.dmp")]
    public void ADumpNameTheGateCannotRead_IsReported(string dumpName)
    {
        var yaml = CompleteJob.Replace(
            "'${{ github.workspace }}/dumps/coredump.%p.dmp'",
            "\"" + dumpName + "\"",
            StringComparison.Ordinal);

        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but DOTNET_DbgMiniDumpName "
                + "does not name a directory the gate can read",
            Report(yaml));
    }

    // ---- Rules 2 and 3: order, and an exact literal --------------------------

    [Fact]
    public void CompleteJob_IsNotReported()
    {
        Assert.Equal("", Report(CompleteJob));
    }

    /// <summary>
    /// The create must be the whole script. Containment would count a mention
    /// inside a quoted string, and reading through quoting is resolution.
    /// </summary>
    [Theory]
    [InlineData("install -d dumps")]
    [InlineData("mkdir -p /dumps")]
    [InlineData("mkdir -p ../dumps")]
    [InlineData("mkdir -p ${{ github.workspace }}/dumps")]
    [InlineData("echo \"mkdir -p dumps\"")]
    [InlineData("mkdir -p dumps && echo done")]
    public void ACreateThatIsNotTheExactCommand_IsReported(string script)
    {
        var yaml = CompleteJob.Replace(
            "        run: mkdir -p dumps",
            "        run: " + script,
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    [Fact]
    public void CreateAfterTheTestStep_IsReported()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Unit Tests
                    run: dotnet test src/A/A.csproj

                  - name: Create crash-dump directory
                    run: mkdir -p dumps

                  - name: Upload crash dumps
                    if: failure()
                    uses: actions/upload-artifact@v4
                    with:
                      path: dumps/**
            """;

        Assert.Equal(NoCreate, Report(yaml));
    }

    [Fact]
    public void ConditionalCreate_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "      - name: Create crash-dump directory\n        run: mkdir -p dumps",
            "      - name: Create crash-dump directory\n        if: runner.os == 'Windows'\n"
                + "        run: mkdir -p dumps",
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    [Fact]
    public void UploadBeforeTheTestStep_IsReported()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Create crash-dump directory
                    run: mkdir -p dumps

                  - name: Upload crash dumps
                    if: failure()
                    uses: actions/upload-artifact@v4
                    with:
                      path: dumps/**

                  - name: Unit Tests
                    run: dotnet test src/A/A.csproj
            """;

        Assert.Equal(NoUpload, Report(yaml));
    }

    [Fact]
    public void BothFaults_AreNamedOnOneLine()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: E2E Tests
                    run: dotnet test src/A/A.csproj --no-build -c Release
            """;

        Assert.Equal(NoCreate + " and it does not upload dumps/ after the last test step, on failure",
            Report(yaml));
    }

    /// <summary>
    /// An upload path must name the dump directory as a whole literal line. A
    /// path that ascends, or that sits elsewhere, names another place.
    /// </summary>
    [Theory]
    [InlineData("/dumps/**")]
    [InlineData("../dumps/**")]
    [InlineData("sub/dumps/**")]
    [InlineData("**/dumps/**")]
    [InlineData("coverage/**")]
    public void AnUploadPathThatIsNotTheExactDirectory_IsReported(string path)
    {
        var yaml = CompleteJob.Replace(
            "          path: |\n            dumps/**\n            **/*.dmp",
            "          path: \"" + path + "\"",
            StringComparison.Ordinal);

        Assert.Equal(NoUpload, Report(yaml));
    }

    [Theory]
    [InlineData("dumps")]
    [InlineData("dumps/**")]
    public void AnUploadThatNamesTheDumpDirectory_IsAccepted(string path)
    {
        var yaml = CompleteJob.Replace(
            "          path: |\n            dumps/**\n            **/*.dmp",
            "          path: \"" + path + "\"",
            StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A longer action name is a different action, so a prefix does not count.
    /// </summary>
    [Theory]
    [InlineData("actions/upload-artifact-extra@v1")]
    [InlineData("myorg/upload-artifact@v4")]
    [InlineData("actions/cache@v4")]
    public void AnotherActionThatIsNotTheUpload_IsReported(string uses)
    {
        var yaml = CompleteJob.Replace(
            "uses: actions/upload-artifact@v4", "uses: " + uses, StringComparison.Ordinal);

        Assert.Equal(NoUpload, Report(yaml));
    }

    [Theory]
    [InlineData("actions/upload-artifact@v4")]
    [InlineData("actions/upload-artifact")]
    public void TheUploadActionAtAnyVersion_IsAccepted(string uses)
    {
        var yaml = CompleteJob.Replace(
            "uses: actions/upload-artifact@v4", "uses: " + uses, StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
    }

    [Fact]
    public void APathOnAnotherStepDoesNotCountAsTheDumpUpload()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Create crash-dump directory
                    run: mkdir -p dumps

                  - name: Unit Tests
                    run: dotnet test src/A/A.csproj

                  - name: Upload coverage
                    uses: actions/upload-artifact@v4
                    with:
                      name: coverage
                      path: coverage/*.xml

                  - name: Note the dumps
                    if: failure()
                    run: ls dumps
            """;

        Assert.Equal(NoUpload, Report(yaml));
    }

    [Fact]
    public void OneJobDoesNotInheritAnotherJobsMitigation()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Create crash-dump directory
                    run: mkdir -p dumps

                  - name: Unit Tests
                    run: dotnet test src/A/A.csproj

                  - name: Upload crash dumps
                    if: failure()
                    uses: actions/upload-artifact@v4
                    with:
                      path: |
                        dumps/**

              timezone:
                steps:
                  - name: E2E Tests
                    run: dotnet test src/B/B.csproj
            """;

        Assert.Equal(
            ["ci.yml job 'suites'", "ci.yml job 'timezone'"],
            WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));

        Assert.Equal(
            "ci.yml job 'timezone' runs `dotnet test`, but no step before the first test step "
                + "runs exactly `mkdir -p dumps` and it does not upload dumps/ after the last "
                + "test step, on failure",
            Report(yaml));
    }

    // ---- A working directory is refused, not resolved ------------------------

    /// <summary>
    /// A default working directory moves the create somewhere the gate cannot
    /// follow. It is reported, because a gate that cannot check must say so.
    /// </summary>
    [Fact]
    public void AWorkingDirectoryOnTheWorkflow_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "jobs:\n", "defaults:\n  run:\n    working-directory: src\n\njobs:\n", StringComparison.Ordinal);

        Assert.Equal(MovedByWorkingDirectory, Report(yaml));
    }

    [Fact]
    public void AWorkingDirectoryOnTheJob_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n    defaults:\n      run:\n        working-directory: src\n",
            StringComparison.Ordinal);

        Assert.Equal(MovedByWorkingDirectory, Report(yaml));
    }

    [Fact]
    public void AWorkingDirectoryOnTheCreateStep_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "        run: mkdir -p dumps",
            "        working-directory: src\n        run: mkdir -p dumps",
            StringComparison.Ordinal);

        Assert.Equal(NoCreate, Report(yaml));
    }

    /// <summary>
    /// A container carries no options, so GitHub mounts the workspace and the
    /// create lands where the dump name says. The job stays inside the gate.
    /// </summary>
    [Fact]
    public void AContainerWithNoOptions_StaysInsideTheGate()
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n    container: mcr.microsoft.com/dotnet/sdk:9.0\n",
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A container option can carry <c>--workdir</c>, which moves the create
    /// the same way a default working directory does. The gate does not read
    /// docker options, so it refuses rather than guesses.
    /// </summary>
    /// <remarks>
    /// Presence of the option is the whole test. An option that moves nothing
    /// is refused too, which is a false report rather than a false pass.
    /// </remarks>
    [Fact]
    public void AContainerOptionThatCanMoveTheCreate_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n"
            + "    container:\n"
            + "      image: mcr.microsoft.com/dotnet/sdk:9.0\n"
            + "      options: --workdir /work\n",
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(Unclassified("container:options"), Report(yaml));
    }

    // ---- A scope the gate cannot read is refused -----------------------------

    /// <summary>
    /// A step can write an env value with <c>GITHUB_ENV</c>. It then wins over
    /// the workflow, the job and the step block, for every later step. The
    /// gate reads YAML, not a running shell, so it refuses.
    /// </summary>
    [Theory]
    [InlineData("DOTNET_DbgEnableMiniDump=0")]
    [InlineData("DOTNET_DbgMiniDumpName=/elsewhere/core.dmp")]
    [InlineData("SOMETHING_ELSE=1")]
    public void AStepThatWritesToGithubEnvBeforeTheTests_IsReported(string assignment)
    {
        var yaml = BeforeTheTests(
            "      - name: Set something\n"
            + "        run: echo \"" + assignment + "\" >> \"$GITHUB_ENV\"\n");

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(WritesGithubEnv, Report(yaml));
    }

    /// <summary>
    /// A write after the last test step cannot reach the test host, so it is
    /// left alone. The refusal is bounded by order, like the other rules.
    /// </summary>
    [Fact]
    public void AStepThatWritesToGithubEnvAfterTheTests_IsAccepted()
    {
        var yaml = CompleteJob.Replace(
            "      - name: Upload crash dumps\n",
            "      - name: Set something\n"
            + "        run: echo \"LATER=1\" >> \"$GITHUB_ENV\"\n\n"
            + "      - name: Upload crash dumps\n",
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// An env block that is not a mapping is present and unreadable. Reading it
    /// as absent would fall through to the outer scope and credit the job.
    /// </summary>
    [Theory]
    [InlineData("    env:\n")]
    [InlineData("    env: ${{ fromJSON(inputs.blob) }}\n")]
    public void AJobEnvBlockTheGateCannotRead_IsReported(string block)
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n" + block,
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(EnvBlockUnreadable, Report(yaml));
    }

    [Fact]
    public void ATestStepEnvBlockTheGateCannotRead_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "      - name: Unit Tests\n        run: dotnet test",
            "      - name: Unit Tests\n        env: ${{ fromJSON(inputs.blob) }}\n"
                + "        run: dotnet test",
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(EnvBlockUnreadable, Report(yaml));
    }

    /// <summary>
    /// A value the gate cannot read must not fall through to the outer scope.
    /// The workflow names a directory here, and the job hides it behind a
    /// mapping. Falling back would credit a job whose dump goes elsewhere.
    /// </summary>
    [Fact]
    public void AJobValueTheGateCannotRead_DoesNotFallBackToTheWorkflow()
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n    env:\n"
                + "      DOTNET_DbgMiniDumpName:\n        nested: value\n",
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but DOTNET_DbgMiniDumpName "
                + "does not name a directory the gate can read",
            Report(yaml));
    }

    /// <summary>
    /// A sequence is not an env value. Reading one would be resolution, and
    /// this gate does not resolve, so it counts as unreadable.
    /// </summary>
    [Fact]
    public void ASequenceEnableValue_IsNotReadAsDisabled()
    {
        var yaml = WithJobEnv("DOTNET_DbgEnableMiniDump: [0]");

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A container volume can shadow the workspace, which moves the create the
    /// same way an option does. No <c>options</c> key is needed.
    /// </summary>
    [Fact]
    public void AContainerVolumeThatCanMoveTheCreate_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n"
            + "    container:\n"
            + "      image: mcr.microsoft.com/dotnet/sdk:9.0\n"
            + "      volumes:\n"
            + "        - /tmp/elsewhere:/__w/trulic/trulic\n",
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(Unclassified("container:volumes"), Report(yaml));
    }

    /// <summary>
    /// An empty value is not an unreadable one. The runtime reads an empty
    /// variable as unset, so a crash writes no dump and the job is reported.
    /// </summary>
    /// <remarks>
    /// This test and <c>AnEnableValueInAnUnreadableShape_CountsAsEnabled</c>
    /// pin the unknown marker between them. If the marker became the empty
    /// string, the unreadable shape would answer disabled and that test fails.
    /// </remarks>
    [Fact]
    public void AnEmptyEnableValue_IsReportedAsDisabled()
    {
        var yaml = WithJobEnv("DOTNET_DbgEnableMiniDump: ''");

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(DumpsDisabled, Report(yaml));
    }

    // ---- The switch is resolved before the job is judged ---------------------

    /// <summary>
    /// A job can turn the switch on when the workflow does not. The gate must
    /// judge that job on its create and its upload, not report the workflow.
    /// </summary>
    [Fact]
    public void AJobThatEnablesCrashDumpsItself_IsJudgedOnItsOwnSteps()
    {
        var yaml = CompleteJob
            .Replace("  DOTNET_DbgEnableMiniDump: '1'\n", "", StringComparison.Ordinal)
            .Replace(
                "    runs-on: ubuntu-latest\n",
                "    runs-on: ubuntu-latest\n    env:\n"
                    + "      DOTNET_DbgEnableMiniDump: '1'\n",
                StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// The same job without its create is reported for the create. That is the
    /// real cause, and the workflow is not.
    /// </summary>
    [Fact]
    public void AJobThatEnablesCrashDumpsItself_IsReportedForTheRealCause()
    {
        var yaml = CompleteJob
            .Replace("  DOTNET_DbgEnableMiniDump: '1'\n", "", StringComparison.Ordinal)
            .Replace(
                "    runs-on: ubuntu-latest\n",
                "    runs-on: ubuntu-latest\n    env:\n"
                    + "      DOTNET_DbgEnableMiniDump: '1'\n",
                StringComparison.Ordinal)
            .Replace(
                "      - name: Create crash-dump directory\n        run: mkdir -p dumps\n\n",
                "",
                StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(NoCreate, Report(yaml));
    }

    // ---- Env is read at the scope that declares it ---------------------------

    /// <summary>
    /// A job env block can disable the switch the workflow turned on. A crash
    /// in that job then writes no dump, which is the failure #524 records.
    /// </summary>
    [Fact]
    public void AJobThatDisablesCrashDumps_IsReported()
    {
        var yaml = WithJobEnv("DOTNET_DbgEnableMiniDump: '0'");

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(DumpsDisabled, Report(yaml));
    }

    /// <summary>
    /// A step env block wins over the job and the workflow, so the same switch
    /// at the closest scope decides.
    /// </summary>
    [Fact]
    public void ATestStepThatDisablesCrashDumps_IsReported()
    {
        var yaml = WithTestStepEnv("DOTNET_DbgEnableMiniDump: 'false'");

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(DumpsDisabled, Report(yaml));
    }

    /// <summary>
    /// An env block that names neither crash-dump key changes nothing. The
    /// committed `timezone` job carries exactly this, to set the zone.
    /// </summary>
    [Fact]
    public void AnEnvBlockThatNamesNeitherKey_ChangesNothing()
    {
        var job = WithJobEnv("TZ: Pacific/Midway");
        var step = WithTestStepEnv("TZ: Pacific/Midway");

        Assert.NotEqual(CompleteJob, job);
        Assert.NotEqual(CompleteJob, step);
        Assert.Equal("", Report(job));
        Assert.Equal("", Report(step));
    }

    /// <summary>
    /// A job env block that repeats the workflow value is not an override.
    /// </summary>
    [Fact]
    public void AJobEnvThatAgreesWithTheWorkflow_IsAccepted()
    {
        var yaml = WithJobEnv(
            "DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'");

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A step env block moves the dump the same way a job one does. The gate
    /// then asks for that directory rather than the workflow's.
    /// </summary>
    [Fact]
    public void ATestStepDumpNameOverride_MovesTheDumpOffTheCreatedDirectory()
    {
        var yaml = WithTestStepEnv(
            "DOTNET_DbgMiniDumpName: '${{ github.workspace }}/other/coredump.%p.dmp'");

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but no step before the first test "
                + "step runs exactly `mkdir -p other` and it does not upload other/ "
                + "after the last test step, on failure",
            Report(yaml));
    }

    /// <summary>
    /// An override the gate cannot read is refused at the scope that wins,
    /// exactly as the workflow value is.
    /// </summary>
    [Fact]
    public void AJobDumpNameOverrideTheGateCannotRead_IsReported()
    {
        var yaml = WithJobEnv("DOTNET_DbgMiniDumpName: /var/dumps/core.dmp");

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but DOTNET_DbgMiniDumpName "
                + "does not name a directory the gate can read",
            Report(yaml));
    }

    // ---- A test step that continues on error ---------------------------------

    /// <summary>
    /// <c>continue-on-error</c> keeps the job green when the step fails, so
    /// <c>failure()</c> is false and the upload never runs. The dump is written
    /// and then thrown away.
    /// </summary>
    [Fact]
    public void AContinueOnErrorTestStep_WithAFailureUpload_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "      - name: Unit Tests\n        run: dotnet test",
            "      - name: Unit Tests\n        continue-on-error: true\n        run: dotnet test",
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(ContinuesOnError, Report(yaml));
    }

    [Theory]
    [InlineData("always()")]
    [InlineData("${{ always() }}")]
    [InlineData("'!cancelled()'")]
    public void AContinueOnErrorTestStep_WithAnUnconditionalUpload_IsAccepted(string condition)
    {
        var yaml = CompleteJob
            .Replace(
                "      - name: Unit Tests\n        run: dotnet test",
                "      - name: Unit Tests\n        continue-on-error: true\n        run: dotnet test",
                StringComparison.Ordinal)
            .Replace("if: failure()", "if: " + condition, StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A value the gate cannot read is treated as continuing, which refuses
    /// more rather than less.
    /// </summary>
    [Fact]
    public void AContinueOnErrorTheGateCannotRead_IsTreatedAsContinuing()
    {
        var yaml = CompleteJob.Replace(
            "      - name: Unit Tests\n        run: dotnet test",
            "      - name: Unit Tests\n        continue-on-error: ${{ matrix.soft }}\n"
                + "        run: dotnet test",
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(ContinuesOnError, Report(yaml));
    }

    [Fact]
    public void AContinueOnErrorThatIsFalse_ChangesNothing()
    {
        var yaml = CompleteJob.Replace(
            "      - name: Unit Tests\n        run: dotnet test",
            "      - name: Unit Tests\n        continue-on-error: false\n        run: dotnet test",
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A job env block moves the dump off the created directory. The gate now
    /// reads the name at the job, so it asks for that directory instead.
    /// </summary>
    /// <remarks>
    /// #833 keeps the path cases, which all stay refused. This one is a scope,
    /// so it is resolved here rather than deferred.
    /// </remarks>
    [Fact]
    public void AJobLevelDumpNameOverride_MovesTheDumpOffTheCreatedDirectory()
    {
        var yaml = WithJobEnv(
            "DOTNET_DbgMiniDumpName: '${{ github.workspace }}/other/coredump.%p.dmp'");

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(
            "ci.yml job 'suites' runs `dotnet test`, but no step before the first test "
                + "step runs exactly `mkdir -p other` and it does not upload other/ "
                + "after the last test step, on failure",
            Report(yaml));
    }

    // ---- Conditions that survive a failure -----------------------------------

    [Theory]
    [InlineData("if: failure()")]
    [InlineData("if: always()")]
    [InlineData("if: '!cancelled()'")]
    [InlineData("if: ${{ failure() }}")]
    [InlineData("if: ${{ always() }}")]
    [InlineData("if: ${{ !cancelled() }}")]
    public void AnUploadThatRunsAfterAFailedStep_IsAccepted(string condition)
    {
        var yaml = CompleteJob.Replace("if: failure()", condition, StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
    }

    [Theory]
    [InlineData("if: success()")]
    [InlineData("if: ${{ github.event_name == 'push' }}")]
    [InlineData("if: ${{ !failure() }}")]
    [InlineData("if: ${{ !always() }}")]
    [InlineData("if: ${{ failure() == false }}")]
    [InlineData("if: ${{ cancelled() }}")]
    [InlineData("if: ${{ ! failure() }}")]
    [InlineData("if: ${{ !(failure()) }}")]
    [InlineData("if: ${{ success() || failure() }}")]
    public void AnUploadThatSkipsFailedRuns_IsReported(string condition)
    {
        var yaml = CompleteJob.Replace("if: failure()", condition, StringComparison.Ordinal);

        Assert.Equal(NoUpload, Report(yaml));
    }

    [Fact]
    public void AnUploadWithNoCondition_IsReported()
    {
        var yaml = CompleteJob.Replace("        if: failure()\n", "", StringComparison.Ordinal);

        Assert.Equal(NoUpload, Report(yaml));
    }

    // ---- Spellings the reader must not lose ----------------------------------

    [Fact]
    public void ATrailingCommentDoesNotHideAJobOrItsSteps()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              timezone:  # the zone matrix
                steps:  # sharded over three zones
                  - name: E2E Tests
                    run: dotnet test src/A/A.csproj
            """;

        Assert.Equal(["ci.yml job 'timezone'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
    }

    [Fact]
    public void AQuotedJobKeyIsStillAJob()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Build
                    run: dotnet build src/A/A.csproj

              "timezone":
                steps:
                  - name: E2E Tests
                    run: dotnet test src/A/A.csproj
            """;

        Assert.Equal(["suites", "timezone"], WorkflowCrashDumps.JobNames(yaml));
        Assert.Equal(["ci.yml job 'timezone'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
    }

    [Fact]
    public void ABackslashContinuationDoesNotHideTheCommand()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Unit Tests
                    run: |
                      dotnet \
                        test src/A/A.csproj --no-build -c Release
            """;

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
    }

    [Fact]
    public void ABareDashListItemIsStillAStep()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  -
                    name: Unit Tests
                    run: dotnet test src/A/A.csproj
            """;

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
    }

    [Fact]
    public void AFlowMappingIsStillAStep()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - { name: Unit Tests, run: dotnet test src/A/A.csproj }
            """;

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
    }

    [Fact]
    public void ProseThatNamesTheCommandDoesNotEnterTheJobSet()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              lint:
                steps:
                  # This job holds no dotnet test step, so it needs no dump.
                  - name: Format
                    run: dotnet format --verify-no-changes
            """;

        Assert.Empty(WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal("", Report(yaml));
    }

    [Fact]
    public void CommandInsideABlockScalarEntersTheJobSet()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - name: Unit Tests
                    run: |
                      dotnet-coverage collect -f cobertura -o coverage/unit.xml \
                        "dotnet test src/A/A.csproj --no-build -c Release"
            """;

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
    }

    /// <summary>
    /// The command boundary, pinned. A script file hides the command, so the
    /// job is not gated. This is the gate's declared limit.
    /// </summary>
    [Fact]
    public void AScriptFileHidesTheCommand_AndTheJobIsNotGated()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps:
                  - run: ./scripts/test.sh
            """;

        Assert.Empty(WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal("", Report(yaml));
    }

    // ---- Node shapes ---------------------------------------------------------

    /// <summary>
    /// A sequence is an ordinary spelling for an upload path. The gate reads
    /// it rather than reporting an upload that is really there.
    /// </summary>
    [Fact]
    public void AnUploadPathWrittenAsASequence_IsRead()
    {
        var yaml = CompleteJob.Replace(
            "          path: |\n            dumps/**\n            **/*.dmp",
            "          path: [dumps/**, '**/*.dmp']",
            StringComparison.Ordinal);

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A value in a shape the reader does not parse is refused. It is not read
    /// as absent, and it is not guessed at.
    /// </summary>
    [Fact]
    public void AnUploadPathInAnUnreadableShape_IsReported()
    {
        var yaml = CompleteJob.Replace(
            "          path: |\n            dumps/**\n            **/*.dmp",
            "          path:\n            dir: dumps",
            StringComparison.Ordinal);

        Assert.Equal(NoUpload, Report(yaml));
    }

    /// <summary>
    /// A job shape the reader does not parse leaves the job ungated. GitHub
    /// refuses such a file, so it never runs and loses no dump.
    /// </summary>
    [Fact]
    public void AJobWhoseStepsAreNotASequence_IsNotGated()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              suites:
                steps: nonsense
            """;

        Assert.Empty(WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A file the parser cannot read gets a report line naming it. A stack
    /// trace is not a refusal.
    /// </summary>
    [Fact]
    public void AWorkflowThatIsNotValidYaml_IsReportedByName()
    {
        var yaml = """
            jobs:
              suites:
                steps: [unclosed
            """;

        Assert.StartsWith("ci.yml cannot be read as YAML:", Report(yaml), StringComparison.Ordinal);
    }

    // ---- A key outside the proven set is refused -----------------------------

    /// <summary>
    /// A job key the gate has never classified refuses the job. The gate reads
    /// a small set of keys; everything else could move the dump for all it
    /// knows, so it cannot credit a job that declares one.
    /// </summary>
    /// <remarks>
    /// These are real workflow keys this repo does not use. The refusal needs
    /// no copy of the workflow schema, because it does not need to know what
    /// they mean. It needs to know it has never classified them.
    /// </remarks>
    [Theory]
    [InlineData("    timeout-minutes: 5\n", "job:timeout-minutes")]
    [InlineData("    outputs:\n      dump: dumps\n", "job:outputs")]
    [InlineData("    concurrency: dumps\n", "job:concurrency")]
    [InlineData("    environment: production\n", "job:environment")]
    [InlineData("    services:\n      db:\n        image: postgres\n", "job:services")]
    [InlineData("    snapshot:\n      name: dumps\n", "job:snapshot")]
    [InlineData("    a-key-the-schema-does-not-define: 1\n", "job:a-key-the-schema-does-not-define")]
    public void AJobKeyTheGateHasNeverClassified_IsRefused(string block, string key)
    {
        var yaml = WithJobBlock(block);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(Unclassified(key), Report(yaml));
    }

    /// <summary>
    /// A step key the gate has never classified refuses the job the same way.
    /// </summary>
    [Theory]
    [InlineData("shell: bash", "step:shell")]
    [InlineData("parallel: []", "step:parallel")]
    [InlineData("a-key-the-schema-does-not-define: 1", "step:a-key-the-schema-does-not-define")]
    public void AStepKeyTheGateHasNeverClassified_IsRefused(string line, string key)
    {
        var yaml = WithTestStepLine(line);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(Unclassified(key), Report(yaml));
    }

    /// <summary>
    /// Every unclassified key is named, not just the first. A report that
    /// stopped at one would send whoever reads it back for another round.
    /// </summary>
    [Fact]
    public void EveryKeyTheGateHasNeverClassified_IsNamed()
    {
        var yaml = WithTestStepLine("shell: bash").Replace(
            "    runs-on: ubuntu-latest\n",
            "    runs-on: ubuntu-latest\n    timeout-minutes: 5\n",
            StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(Unclassified("job:timeout-minutes, step:shell"), Report(yaml));
    }

    /// <summary>
    /// A container key is reported by the key reader too, so the external side
    /// sees the container surface rather than only the job and its steps.
    /// </summary>
    [Fact]
    public void AContainerKeyOnAGatedJob_IsSeenByTheKeyReader()
    {
        var yaml = WithJobBlock(
            "    container:\n"
            + "      image: mcr.microsoft.com/dotnet/sdk:9.0\n"
            + "      volumes:\n"
            + "        - /tmp/elsewhere:/__w/trulic/trulic\n");

        var keys = WorkflowCrashDumps.KeysOnGatedJobs([("ci.yml", yaml)]);

        Assert.Contains("container:image", keys);
        Assert.Contains("container:volumes", keys);
    }

    /// <summary>
    /// A job that enables crash dumps itself still contributes its keys. It is
    /// judged by the same rules, so reading keys at workflow scope alone would
    /// hide every key it declares.
    /// </summary>
    [Fact]
    public void AJobThatEnablesCrashDumpsItself_StillContributesItsKeys()
    {
        var yaml = CompleteJob
            .Replace("  DOTNET_DbgEnableMiniDump: '1'\n", "", StringComparison.Ordinal)
            .Replace(
                "    runs-on: ubuntu-latest\n",
                "    runs-on: ubuntu-latest\n    env:\n"
                    + "      DOTNET_DbgEnableMiniDump: '1'\n    snapshot:\n      name: dumps\n",
                StringComparison.Ordinal);

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Contains("job:snapshot", WorkflowCrashDumps.KeysOnGatedJobs([("ci.yml", yaml)]));
    }

    // ---- The vendored schema: a key the schema grows is noticed --------------

    /// <summary>
    /// The copy on disk is the one that was reviewed. A hand edit to it fails
    /// here, which is what keeps it from becoming a kept list.
    /// </summary>
    /// <remarks>
    /// A refresh changes this digest deliberately, and the arrival pin below is
    /// then what names each key the refresh brought in.
    /// </remarks>
    [Fact]
    public void TheVendoredSchema_IsTheCopyThatWasReviewed()
    {
        Assert.Equal(WorkflowSchema.Digest, WorkflowSchema.DigestOnDisk());
    }

    /// <summary>
    /// Every key the vendored schema defines, at the five surfaces it is read
    /// at. A refresh that brings a key in fails here and names it, which is the
    /// whole point of holding a copy.
    /// </summary>
    /// <remarks>
    /// The left side is a pin and the right side is read out of the copy, so
    /// this cannot pass by both sides moving together. It says nothing about a
    /// key the schema added after the copy was taken; the age bound below is
    /// what bounds that. It says nothing at all about a key GitHub ships that
    /// SchemaStore has not transcribed.
    /// </remarks>
    [Fact]
    public void TheVendoredSchema_DefinesTheseKeys()
    {
        string[] expected =
        [
            "container:credentials", "container:env", "container:image",
            "container:options", "container:ports", "container:volumes",
            "job:concurrency", "job:container", "job:continue-on-error",
            "job:defaults", "job:env", "job:environment", "job:if", "job:name",
            "job:needs", "job:outputs", "job:permissions", "job:runs-on",
            "job:services", "job:snapshot", "job:steps", "job:strategy",
            "job:timeout-minutes", "reusable-job:concurrency", "reusable-job:if",
            "reusable-job:name", "reusable-job:needs", "reusable-job:permissions",
            "reusable-job:secrets", "reusable-job:strategy", "reusable-job:uses",
            "reusable-job:with", "step:background", "step:cancel",
            "step:continue-on-error", "step:env", "step:id", "step:if", "step:name",
            "step:parallel", "step:run", "step:shell", "step:timeout-minutes",
            "step:uses", "step:wait", "step:wait-all", "step:with",
            "step:working-directory", "workflow:concurrency", "workflow:defaults",
            "workflow:env", "workflow:jobs", "workflow:name", "workflow:on",
            "workflow:permissions", "workflow:run-name",
        ];

        var actual = WorkflowSchema.DeclaredKeys();

        Assert.NotEmpty(actual);
        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "The vendored schema defines a different key set than this test pins. Each "
                + "difference is a key the schema added, removed or renamed, which is not "
                + "always a key GitHub moved. Say what the gate does about each new one, "
                + "then name it here.\n"
                + "added: " + string.Join(", ", actual.Except(expected, StringComparer.Ordinal)) + "\n"
                + "gone: " + string.Join(", ", expected.Except(actual, StringComparer.Ordinal)));
    }

    /// <summary>
    /// The job forms the schema allows, and the two the key reader visits.
    /// </summary>
    /// <remarks>
    /// A third form carries keys nobody here has classified, and it would reach
    /// none of the checks above: its definition is not one of the paths the
    /// reader walks, so every key pin stays green while the form is unvisited.
    /// </remarks>
    [Fact]
    public void TheSchemaAllowsTheseJobForms()
    {
        string[] expected = ["normalJob", "reusableWorkflowCallJob"];

        var actual = WorkflowSchema.JobForms();

        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "The schema allows a different set of job forms than this test pins. A new form "
                + "is a surface nothing here reads. Add it to WorkflowSchema.Surfaces and "
                + "name it here.\n"
                + "pinned: " + string.Join(", ", expected) + "\n"
                + "allowed: " + string.Join(", ", actual));
    }

    /// <summary>
    /// Each surface closes its key list, so the pin above is the whole set at
    /// that surface rather than a sample of it.
    /// </summary>
    /// <remarks>
    /// A surface that starts accepting any other key makes the arrival check
    /// weaker without changing a key. That change is silent, so it is asserted.
    /// Closing means both halves: <c>additionalProperties: false</c>, and no
    /// family of keys matched by pattern, which names nothing to read.
    /// </remarks>
    [Fact]
    public void EverySurfaceTheSchemaIsReadAt_ClosesItsKeyList()
    {
        var open = WorkflowSchema.SurfacesThatAcceptAnyOtherKey();

        Assert.True(
            open.Count == 0,
            "These surfaces no longer close their key list: " + string.Join(", ", open)
                + ". Either additionalProperties stopped being false, or the surface now "
                + "matches a family of keys by pattern, and a pattern names no key to read. "
                + "The key pin is a sample there, not the whole set, and the arrival check "
                + "promises less than it reads. Say so, or read the surface another way.");
    }

    /// <summary>
    /// The copy has an age, and it must be able to fail. Nothing here fetches
    /// the live schema, so this is the only thing that can notice the copy has
    /// stopped being current.
    /// </summary>
    /// <remarks>
    /// It fires on the clock rather than on a change, which is the honest bound
    /// on an offline copy: it cannot say the copy is right, only that it is not
    /// old. The remedy is in the message, and it is two commands.
    /// </remarks>
    [Fact]
    public void TheVendoredSchema_HasNotGoneStale()
    {
        var age = WorkflowSchema.AgeInDays();

        // A future date makes the copy young forever, so the one offline check
        // on staleness would answer nothing until that date arrived.
        Assert.True(
            age >= 0,
            "The vendored workflow schema records a fetch date " + -age + " days in the "
                + "future. Set WorkflowSchema.FetchedOn to the day it was fetched.");

        Assert.True(
            age <= WorkflowSchema.StaleAfterDays,
            "The vendored workflow schema was fetched " + age + " days ago, and it may "
                + "no longer be what SchemaStore publishes. Refresh it:\n"
                + "  curl -sSL " + WorkflowSchema.SourceUrl
                + " -o src/Trulic.Compiler.Tests.E2E/WorkflowSchema/github-workflow.json\n"
                + "  sha256sum src/Trulic.Compiler.Tests.E2E/WorkflowSchema/github-workflow.json\n"
                + "Then set WorkflowSchema.FetchedOn and WorkflowSchema.Digest, and answer "
                + "whatever TheVendoredSchema_DefinesTheseKeys names.");
    }

    /// <summary>
    /// The keys the schema defines at the three surfaces the gate refuses on.
    /// The axis comes from the schema, not from the reader, so it carries keys
    /// the reader has never mentioned.
    /// </summary>
    /// <remarks>
    /// The workflow and reusable-job surfaces are left out because the gate
    /// refuses on neither: it reads no workflow key by name, and a job calling
    /// a reusable workflow carries no steps, so it is never gated.
    /// </remarks>
    public static TheoryData<string> SchemaKeysOnARefusingSurface()
    {
        var data = new TheoryData<string>();
        foreach (var key in WorkflowSchema.DeclaredKeys().Where(RefusingSurface))
        {
            data.Add(key);
        }

        return data;
    }

    private static bool RefusingSurface(string key) =>
        key.StartsWith("job:", StringComparison.Ordinal)
        || key.StartsWith("step:", StringComparison.Ordinal)
        || key.StartsWith("container:", StringComparison.Ordinal);

    /// <summary>
    /// Every key the schema defines at a refusing surface is classified, or the
    /// gate refuses a job that declares it. Neither answer requires knowing
    /// what the key means.
    /// </summary>
    /// <remarks>
    /// This is #846's acceptance read literally: the cases come from a
    /// specification outside this repo rather than from the code under test, so
    /// a key the reader has never mentioned still gets asked about.
    /// <para>
    /// Each case plants the key on the gated job and asks what the gate does
    /// with that key. It does not build the step form the schema would require
    /// for the key: <c>parallel</c>, <c>wait</c> and <c>cancel</c> are step
    /// kinds of their own, and what the gate does when the tests run inside one
    /// is <see cref="ADotnetTestNestedInAParallelGroup_IsGated"/>.
    /// </para>
    /// </remarks>
    [Theory]
    [MemberData(nameof(SchemaKeysOnARefusingSurface))]
    public void EveryKeyTheSchemaDefinesOnARefusingSurface_IsClassifiedOrRefusedOnSight(string key)
    {
        if (WorkflowCrashDumps.RecognizedKeys.TryGetValue(key, out var answer))
        {
            Assert.False(
                string.IsNullOrWhiteSpace(answer.Reason),
                key + " is in the proven set and says nothing about what the gate does.");
            return;
        }

        var surface = key.Split(':', 2);
        var yaml = surface[0] switch
        {
            "job" => WithJobBlock("    " + surface[1] + ": 'x'\n"),
            "step" => WithTestStepLine(surface[1] + ": 'x'"),
            _ => WithJobBlock("    container:\n      image: sdk\n      "
                + surface[1] + ": 'x'\n"),
        };

        Assert.NotEqual(CompleteJob, yaml);
        Assert.Equal(Unclassified(key), Report(yaml));
    }

    /// <summary>
    /// The axis above reaches the refusal. A schema whose every key happened to
    /// be classified would run the theory and assert nothing about refusing.
    /// </summary>
    [Fact]
    public void TheSchemaAxis_ReachesBothAnswers()
    {
        var keys = WorkflowSchema.DeclaredKeys().Where(RefusingSurface).ToList();

        Assert.Contains(keys, WorkflowCrashDumps.RecognizedKeys.ContainsKey);
        Assert.Contains(keys, key => !WorkflowCrashDumps.RecognizedKeys.ContainsKey(key));
    }

    // ---- A step nested inside another step (#847) ----------------------------

    /// <summary>Puts a block in place of the one step that runs the tests.</summary>
    private static string InsteadOfTheTestStep(string block) =>
        CompleteJob.Replace(
            "      - name: Unit Tests\n"
                + "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            block,
            StringComparison.Ordinal);

    private static string Nested(string sites) =>
        "ci.yml job 'suites' runs `dotnet test`, but it runs the command at " + sites
        + ", which is not one of the job's own steps, so the gate cannot place it before a "
        + "create or after an upload";

    /// <summary>
    /// #847 read literally. A job whose only <c>dotnet test</c> sits inside a
    /// <c>parallel:</c> group is judged, and it is refused by name.
    /// </summary>
    /// <remarks>
    /// The fixture carries the create and the upload, so the old reader had
    /// nothing to report about it — the job left the gated set instead, which
    /// is the fail-open. Which jobs are judged now comes from a walk of the
    /// job's node graph, so the nesting key moves the command out of the
    /// ordering rules' reach without moving it out of the gate's sight.
    /// </remarks>
    [Fact]
    public void ADotnetTestNestedInAParallelGroup_IsGated()
    {
        var yaml = InsteadOfTheTestStep("""
                  - parallel:
                      - run: dotnet test src/A/A.csproj --no-build -c Release
                      - run: dotnet test src/B/B.csproj --no-build -c Release

            """);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(
            Nested("steps[1].parallel[0].run, steps[1].parallel[1].run"),
            Report(yaml));
    }

    /// <summary>
    /// Depth is not a case the reader enumerates. One level is the shape the
    /// schema ships today, and a walk that stopped there would be the same
    /// defect one nesting deeper.
    /// </summary>
    [Fact]
    public void ADotnetTestNestedTwoGroupsDeep_IsGated()
    {
        var yaml = InsteadOfTheTestStep("""
                  - parallel:
                      - parallel:
                          - run: dotnet test src/A/A.csproj --no-build -c Release

            """);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(Nested("steps[1].parallel[0].parallel[0].run"), Report(yaml));
    }

    /// <summary>
    /// Both sides of the placement question are numbered by the file, not by
    /// the list this reader keeps.
    /// </summary>
    /// <remarks>
    /// GitHub refuses a step that is not a mapping, so this shape never runs.
    /// It is here because it is the one that separates the two numberings: a
    /// step the reader skips would shift every later step's index and make a
    /// placed command look nested, which is a refusal on a job the gate can
    /// read perfectly well.
    /// </remarks>
    [Fact]
    public void AStepTheReaderSkipsDoesNotRenumberTheOnesAfterIt()
    {
        var yaml = CompleteJob.Replace(
            "    steps:\n",
            "    steps:\n      - nonsense\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// The walk is not about <c>parallel:</c>. A command handed to an action as
    /// an input is a <c>run:</c> the job's step list does not hold either, and
    /// it reaches the same refusal without the reader knowing that action.
    /// </summary>
    [Fact]
    public void ADotnetTestHandedToAnActionAsAnInput_IsGated()
    {
        var yaml = InsteadOfTheTestStep("""
                  - uses: someorg/shell@v1
                    with:
                      run: dotnet test src/A/A.csproj --no-build -c Release

            """);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(Nested("steps[1].with.run"), Report(yaml));
    }

    /// <summary>
    /// A nested group that runs no test leaves every command placed, so the
    /// refusal comes from the key instead. The two answers are separate, and a
    /// reader that reported the nesting fault here would be reporting a
    /// position it can perfectly well read.
    /// </summary>
    [Fact]
    public void AParallelGroupThatRunsNoTest_IsRefusedOnItsKey()
    {
        var yaml = BeforeTheTests("""
                  - parallel:
                      - run: dotnet build src/A/A.csproj
            """);

        Assert.Equal(Unclassified("step:parallel"), Report(yaml));
    }

    /// <summary>
    /// The walk reads a value under a key named <c>run</c>, so a display name
    /// spelling the command does not put its job in the gated set. That is a
    /// statement about which VALUES are read, not a claim that <c>run:</c> is
    /// the only way a job runs a command — a `run:` handed to an action as an
    /// input is read too, and refused
    /// (<see cref="ADotnetTestHandedToAnActionAsAnInput_IsGated"/>).
    /// </summary>
    [Fact]
    public void ANameThatSpellsTheCommandDoesNotEnterTheJobSet()
    {
        var yaml = """
            env:
              DOTNET_DbgEnableMiniDump: '1'
              DOTNET_DbgMiniDumpName: '${{ github.workspace }}/dumps/coredump.%p.dmp'

            jobs:
              lint:
                steps:
                  - name: dotnet test is what this used to run
                    run: dotnet format --verify-no-changes
            """;

        Assert.Empty(WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// Which step keys nest steps is the schema's question, not this gate's.
    /// A second one arriving fails here rather than moving another command out
    /// of the ordering rules' reach unnoticed.
    /// </summary>
    [Fact]
    public void TheSchemaNestsStepsUnderTheseKeysOnly()
    {
        string[] expected = ["parallel"];

        var actual = WorkflowSchema.StepKeysThatNestSteps();

        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "The schema nests steps under a different set of keys than this test pins. Each "
                + "one takes a command out of the flat step list, where the create and the "
                + "upload rules read position. Leave the new key unclassified so a job using "
                + "it is refused, and name it here.\n"
                + "pinned: " + string.Join(", ", expected) + "\n"
                + "actual: " + string.Join(", ", actual));
    }

    /// <summary>
    /// The step keys that decide when a step runs are refused rather than read,
    /// and that decision is asserted rather than left as an absence.
    /// </summary>
    /// <remarks>
    /// Each one breaks the assumption both ordering rules stand on, that step
    /// order is execution order. Whether the write landed before the upload
    /// collected the directory is not answerable from the file, so the gate
    /// refuses. Leaving a key out of the proven set is what makes that happen,
    /// and an absence nothing asserts is an absence somebody fills in.
    /// </remarks>
    [Fact]
    public void TheStepKeysThatDecideWhenAStepRuns_AreLeftUnclassified()
    {
        string[] ordering = ["background", "cancel", "parallel", "wait", "wait-all"];

        foreach (var key in ordering)
        {
            Assert.Contains("step:" + key, WorkflowSchema.DeclaredKeys());
            Assert.False(
                WorkflowCrashDumps.RecognizedKeys.ContainsKey("step:" + key),
                "step:" + key + " decides when a step runs, and the gate reads step order as "
                    + "execution order. Classifying it would credit a job whose ordering the "
                    + "gate cannot follow.");
        }

        Assert.Equal(
            Unclassified("step:background"),
            Report(WithTestStepLine("background: true")));
    }

    // ---- An action step the gate cannot account for --------------------------

    private static string Unaccounted(string uses, string site) =>
        "ci.yml job 'suites' runs `dotnet test`, but it runs " + uses + " at " + site
        + " before its last test step, and the gate has no account of what that writes to "
        + "GITHUB_ENV, "
        + "so the crash-dump setting cannot be read. Account for it in "
        + "WorkflowCrashDumps.AccountedActions, or move the step after the last test step";

    /// <summary>
    /// An action runs code this repository does not hold, and that code can
    /// write <c>GITHUB_ENV</c> with the workflow file saying nothing. The step
    /// is refused by name unless the gate can account for it.
    /// </summary>
    [Fact]
    public void AnActionBeforeTheTestsWithNoAccount_IsReported()
    {
        var yaml = BeforeTheTests("      - uses: someorg/export-env@v1");

        Assert.Equal(Unaccounted("someorg/export-env@v1", "steps[1]"), Report(yaml));
    }

    /// <summary>
    /// The account is scoped to where a write could matter. A step after the
    /// last test step cannot change the environment the tests already ran
    /// under, and refusing there would refuse every upload this gate asks for.
    /// </summary>
    [Fact]
    public void AnActionAfterTheLastTestStep_NeedsNoAccount()
    {
        var yaml = CompleteJob + "\n\n      - uses: someorg/export-env@v1\n";

        Assert.Equal("", Report(yaml));
    }

    // ---- A command in a file this gate does not read ------------------------

    /// <summary>Names the refusal a job gets for hiding a command elsewhere.</summary>
    private static string Elsewhere(string what) =>
        "ci.yml job 'suites' may run `dotnet test` where the gate cannot see it: " + what
        + ". Spell the command in a `run:` in this file, or call a workflow in "
        + ".github/workflows, which the gate judges as its own file";

    /// <summary>Replaces the whole job with one that only calls something.</summary>
    private static string CallingJob(string uses) =>
        CompleteJob[..CompleteJob.IndexOf("    runs-on:", StringComparison.Ordinal)]
        + "    uses: " + uses + "\n";

    /// <summary>
    /// A step running an action in this repository is refused by name. Its own
    /// steps are in another file, so a <c>dotnet test</c> among them never
    /// reaches the walk that decides which jobs the gate judges.
    /// </summary>
    /// <remarks>
    /// The shape is exactly detectable and costs nothing here:
    /// <see cref="NoCommittedJobRunsACommandInAFileTheGateDoesNotRead"/> holds
    /// that no committed workflow has one, and re-takes it every run rather
    /// than recording a count that ages.
    /// </remarks>
    [Fact]
    public void AStepThatRunsAnActionInThisRepository_IsRefused()
    {
        var yaml = BeforeTheTests("      - uses: ./.github/actions/test");

        // Two refusals, and they are two questions. This one says the command
        // could be in the other file; the account below says the other file
        // could write GITHUB_ENV before the tests. Neither implies the other:
        // the same step after the last test step keeps only the first.
        Assert.Equal(
            Elsewhere("it runs the action at `./.github/actions/test` (steps[1]), "
                + "whose own steps are in another file")
                + "\n" + Unaccounted("./.github/actions/test", "steps[1]"),
            Report(yaml));
    }

    /// <summary>
    /// Position does not excuse it. The account of what an action writes to
    /// <c>GITHUB_ENV</c> is scoped to steps before the tests, because a later
    /// write cannot change the environment they already ran under; a command
    /// in another file is a different question, and a later step's file can
    /// run the tests as easily as an earlier one's.
    /// </summary>
    [Fact]
    public void AnActionInThisRepositoryAfterTheTests_IsStillRefused()
    {
        var yaml = CompleteJob + "\n\n      - uses: ./.github/actions/publish\n";

        Assert.Equal(
            Elsewhere("it runs the action at `./.github/actions/publish` (steps[3]), "
                + "whose own steps are in another file"),
            Report(yaml));
    }

    /// <summary>
    /// A published action is not refused by this rule. Refusing every action
    /// step refuses all seven committed gated jobs, which is why
    /// <see cref="WorkflowCrashDumps.AccountedActions"/> exists; this rule is
    /// about a file in THIS repository, which no account can stand in for.
    /// </summary>
    [Fact]
    public void AnActionFromOutsideThisRepository_IsNotRefusedByThisRule()
    {
        var yaml = CompleteJob + "\n\n      - uses: someorg/publish@v1\n";

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// A job that calls a workflow outside this directory is refused. The
    /// called file is not one the gate reads, so its jobs are judged by nothing.
    /// </summary>
    [Fact]
    public void AJobThatCallsAWorkflowElsewhere_IsRefused()
    {
        var yaml = CallingJob("octo/repo/.github/workflows/tests.yml@v1");

        Assert.Equal(
            Elsewhere("it calls the workflow `octo/repo/.github/workflows/tests.yml@v1`, "
                + "which is not a file in .github/workflows here"),
            Report(yaml));
    }

    /// <summary>
    /// A job that calls a workflow in this directory is not refused: that file
    /// is read as its own workflow and its jobs are judged there.
    /// </summary>
    [Fact]
    public void AJobThatCallsAWorkflowInThisDirectory_IsNotRefused()
    {
        Assert.Equal("", Report(CallingJob("./.github/workflows/tests.yml")));
        Assert.Equal("", Report(CallingJob("./.github/workflows/tests.yaml")));
    }

    /// <summary>
    /// A local call that does not name a workflow file is refused. The gate
    /// reads the two extensions <c>ReadWorkflows</c> picks up and no others, so
    /// a path it would never open cannot pass as one it does.
    /// </summary>
    [Fact]
    public void AJobThatCallsAFileThatIsNotAWorkflow_IsRefused()
    {
        var yaml = CallingJob("./.github/workflows/tests.txt");

        Assert.Equal(
            Elsewhere("it calls the workflow `./.github/workflows/tests.txt`, "
                + "which is not a file in .github/workflows here"),
            Report(yaml));
    }

    /// <summary>
    /// The committed cost of both refusals, re-taken rather than recorded: no
    /// job in any committed workflow runs a command in a file the gate does not
    /// read, so closing these two shapes costs zero jobs.
    /// </summary>
    /// <remarks>
    /// The third member of the family stays open and is stated on the reader: a
    /// <c>run:</c> that invokes a script file is not detectable at all. This
    /// test is the reason the count is not prose — a composite action arriving
    /// in this repository moves it the day it arrives.
    /// </remarks>
    [Fact]
    public void NoCommittedJobRunsACommandInAFileTheGateDoesNotRead()
    {
        var workflows = WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot());

        var elsewhere = WorkflowCrashDumps.UncoveredJobReport(workflows)
            .Split('\n')
            .Where(line => line.Contains("where the gate cannot see it", StringComparison.Ordinal))
            .ToList();

        Assert.True(
            elsewhere.Count == 0,
            "A committed job now runs a command in a file this gate does not read, so the "
                + "cost of refusing that shape is no longer zero. Inline the command, or "
                + "say here what the new cost is.\n" + string.Join("\n", elsewhere));
    }

    /// <summary>
    /// The account is exactly this, and every entry says what the action
    /// writes. A set that grew silently would credit more each time it grew.
    /// </summary>
    /// <remarks>
    /// Refusing every action step instead is not available: it refuses all
    /// seven committed gated jobs, every one of which runs a checkout and an
    /// SDK setup before its tests. The upload action is an entry like any
    /// other, at the one reference the files use — the prefix match that reads
    /// an upload at any version belongs to the upload rule, not to this
    /// account, and a pre-test upload at another reference is refused.
    /// <see cref="EveryActionACommittedGatedJobRunsBeforeItsTests_IsAccounted"/>
    /// and <see cref="EveryAccountIsKeptByACommittedGatedJob"/> hold the two
    /// directions between this set and the files.
    /// </remarks>
    [Fact]
    public void TheAccountedActions_AreExactly()
    {
        string[] expected =
        [
            "actions/checkout@v4", "actions/setup-dotnet@v4", "actions/setup-node@v4",
            "actions/upload-artifact@v4",
        ];

        var actual = WorkflowCrashDumps.AccountedActions.Keys
            .OrderBy(uses => uses, StringComparer.Ordinal).ToList();

        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "The account no longer holds exactly the references this test pins. An action "
                + "enters it by being run before a committed gated job's tests and being "
                + "accounted for with what it writes. Name it here when it does.\n"
                + "pinned: " + string.Join(", ", expected) + "\n"
                + "actual: " + string.Join(", ", actual));

        foreach (var (uses, account) in WorkflowCrashDumps.AccountedActions)
        {
            Assert.False(
                string.IsNullOrWhiteSpace(account),
                uses + " is accounted for and says nothing about what it writes.");
        }
    }

    /// <summary>
    /// Every action a committed gated job runs before its tests is accounted
    /// for. The left side comes from the workflow files and the right side from
    /// the reader, so an action nobody has read about still has to be answered.
    /// </summary>
    [Fact]
    public void EveryActionACommittedGatedJobRunsBeforeItsTests_IsAccounted()
    {
        var running = WorkflowCrashDumps.ActionsInGatedJobs(
            WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot()))
            .Where(entry => entry.BeforeTheTests)
            .ToList();

        Assert.NotEmpty(running);

        var unaccounted = running
            .Where(entry => !WorkflowCrashDumps.AccountedActions.ContainsKey(entry.Uses))
            .Select(entry => entry.Uses + " in " + entry.Job)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.True(
            unaccounted.Count == 0,
            "These actions run before a gated job's tests, and the gate has no account of "
                + "what they write to GITHUB_ENV: " + string.Join(", ", unaccounted)
                + ". Say what each writes in WorkflowCrashDumps.AccountedActions, or move "
                + "the step after the last test step.");
    }

    /// <summary>
    /// An account no committed gated job needs is stale, and stale is how the
    /// set grows into the hand-kept list this gate exists not to be.
    /// </summary>
    [Fact]
    public void EveryAccountIsKeptByACommittedGatedJob()
    {
        var running = WorkflowCrashDumps.ActionsInGatedJobs(
            WorkflowCrashDumps.ReadWorkflows(GoldenFile.RepoRoot()))
            .Select(entry => entry.Uses)
            .ToHashSet(StringComparer.Ordinal);

        var stale = WorkflowCrashDumps.AccountedActions.Keys
            .Where(uses => !running.Contains(uses))
            .OrderBy(uses => uses, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            stale.Count == 0,
            "The account answers for these actions, and no committed gated job runs them "
                + "any more: " + string.Join(", ", stale) + ". Remove the entry.");
    }

    // ---- A command carried into `run:` by something the file spells ----------

    /// <summary>
    /// Puts a block on the job under <c>runs-on</c>, and rewrites the test step
    /// to run whatever it is handed.
    /// </summary>
    private static string TestCommandFrom(string block, string runLine) =>
        CompleteJob
            .Replace(
                "    runs-on: ubuntu-latest\n",
                "    runs-on: ubuntu-latest\n" + block,
                StringComparison.Ordinal)
            .Replace(
                "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
                runLine,
                StringComparison.Ordinal);

    /// <summary>Drops the create step, so a job that is gated must report.</summary>
    private static string WithoutTheCreateStep(string yaml) =>
        yaml.Replace(
            "      - name: Create crash-dump directory\n        run: mkdir -p dumps\n\n",
            "",
            StringComparison.Ordinal);

    /// <summary>
    /// What a carrier entry adds to the refusal it causes: its form, and the
    /// reason the table gives for refusing it.
    /// </summary>
    /// <remarks>
    /// Both are spelled here rather than read from the table. Reading the
    /// reason from the table put the same text on both sides of the assertion,
    /// and a table whose every reason was rewritten to the letter <c>x</c>
    /// stayed green — the shape the action half had two heads ago.
    /// <see cref="EveryRefusingCarrierForm_PutsItsReasonInTheReport"/> crosses
    /// EVERY refusing entry against a report the reader produced, deriving
    /// both sides; these fixtures are the independent encoding for the entries
    /// they reach.
    /// </remarks>
    private static string Because(string form, string reason) =>
        " (" + form + ": " + reason + ")";

    /// <summary>One guarding separator, taken from the reader's own set.</summary>
    private static string Guard =>
        WorkflowCrashDumps.Operators.Guarding.OrderBy(spelling => spelling, StringComparer.Ordinal)
            .First();

    private static string CannotTell(string reason, string site) =>
        "ci.yml job 'suites' may run `dotnet test`, and the gate cannot tell: " + reason
        + ", at " + site + ". Spell the value in an `env:` block or a matrix this file "
        + "declares, or read the name in WorkflowCrashDumps.RunnerVariables";

    /// <summary>
    /// A matrix cell carries the command, and the job is judged on it. The step
    /// is placed, so the create and upload rules read it like any other.
    /// </summary>
    /// <remarks>
    /// <c>WorkflowMutationThresholdTests</c> expands a matrix reference for the
    /// same reason: a reader that never expands one reports on an empty command
    /// line. The value is literal in the file, so this is substitution rather
    /// than the shell resolution #833 tracks.
    /// </remarks>
    [Fact]
    public void ADotnetTestFromAMatrixCell_IsGated()
    {
        var yaml = TestCommandFrom(
            "    strategy:\n      matrix:\n        cmd:\n"
                + "          - dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: ${{ matrix.cmd }}\n");

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal("", Report(yaml));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// A cell under <c>include</c> is a matrix value too, and it is the shape
    /// this repository's own verification job uses.
    /// </summary>
    [Fact]
    public void ADotnetTestFromAMatrixIncludeRow_IsGated()
    {
        var yaml = TestCommandFrom(
            "    strategy:\n      matrix:\n        include:\n          - name: unit\n"
                + "            cmd: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: ${{ matrix.cmd }}\n");

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// A job's own <c>env:</c> carries the command. <c>job:env</c> is a key the
    /// proven set already reads, so before this the gate handled the key and
    /// still lost the job.
    /// </summary>
    [Fact]
    public void ADotnetTestFromAJobEnvValue_IsGated()
    {
        var yaml = WithJobEnv("TEST_CMD: dotnet test src/A/A.csproj --no-build -c Release")
            .Replace(
                "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
                "        run: $TEST_CMD\n",
                StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// The step's own block wins, and it is read at the step it sits on rather
    /// than for the whole job.
    /// </summary>
    [Fact]
    public void ADotnetTestFromAStepEnvValue_IsGated()
    {
        var yaml = WithTestStepEnv("SUITE: dotnet test src/A/A.csproj --no-build -c Release")
            .Replace(
                "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
                "        run: ${SUITE}\n",
                StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// A substituted value can carry a reference of its own, so one pass is not
    /// enough. This is the committed shape — a job value written from a matrix
    /// cell — with the command in it.
    /// </summary>
    [Fact]
    public void AnEnvValueThatCarriesAMatrixCell_IsResolved()
    {
        var yaml = TestCommandFrom(
            "    strategy:\n      matrix:\n        cmd:\n"
                + "          - dotnet test src/A/A.csproj --no-build -c Release\n"
                + "    env:\n      SUITE: ${{ matrix.cmd }}\n",
            "        run: $SUITE\n");

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// A matrix reference the job's matrix does not answer is refused. The file
    /// undertook to spell this one and did not.
    /// </summary>
    [Fact]
    public void AMatrixKeyTheJobDoesNotDeclare_IsRefused()
    {
        var yaml = TestCommandFrom(
            "    strategy:\n      matrix:\n        tz:\n          - UTC\n",
            "        run: ${{ matrix.cmd }}\n");

        Assert.Equal(
            CannotTell(
                "the command reads `matrix.cmd`, which this job's matrix does not declare"
                    + Because(
                        "expression:unanswered",
                        "the form is one this file spells, and nothing here answers it"),
                "steps[1].run"),
            Report(yaml));
    }

    /// <summary>An <c>env.</c> reference no block answers is refused the same way.</summary>
    [Fact]
    public void AnEnvNameNoBlockDeclares_IsRefused()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: ${{ env.SUITE }}\n",
            StringComparison.Ordinal);

        Assert.Equal(
            CannotTell(
                "the command reads `env.SUITE`, which no `env:` block here declares"
                    + Because(
                        "expression:unanswered",
                        "the form is one this file spells, and nothing here answers it"),
                "steps[1].run"),
            Report(yaml));
    }

    /// <summary>
    /// A shell name nothing here spells is refused, which is what closes the
    /// route a <c>GITHUB_ENV</c> write would otherwise carry a command in by.
    /// </summary>
    /// <remarks>
    /// The gate already refuses a job whose step writes <c>GITHUB_ENV</c> before
    /// the tests — but only a job it has gated, so a job whose only command
    /// arrived that way was never reached. This is the same refusal one step
    /// earlier, at the reference rather than at the write.
    /// </remarks>
    [Fact]
    public void AShellNameNothingSpells_IsRefused()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: $TEST_CMD\n",
            StringComparison.Ordinal);

        Assert.Equal(
            CannotTell(
                "the command at $TEST_CMD names no value this file spells"
                    + Because(
                        "bare:unanswered",
                        "no scope, runner name or earlier binding supplies it"),
                "steps[1].run"),
            Report(yaml));
    }

    /// <summary>
    /// A name the script assigns itself is not refused. Its value is produced
    /// while the script runs, which is the limit a script file is accepted
    /// under, and a value spelled in the script is already in the text matched.
    /// </summary>
    [Fact]
    public void ANameTheScriptIntroduces_IsNotRefused()
    {
        var yaml = BeforeTheTests(
            "      - name: Package contents\n        run: |\n"
                + "          package=$(ls artifacts/*.nupkg | head -1)\n"
                + "          unzip -l \"$package\"");

        Assert.Equal("", Report(yaml));
    }

    /// <summary>A <c>for</c> loop binds a name the same way an assignment does.</summary>
    [Fact]
    public void AForLoopVariable_IsNotRefused()
    {
        var yaml = BeforeTheTests(
            "      - name: Pack\n        run: |\n          for proj in A B; do\n"
                + "            dotnet pack \"src/$proj/$proj.csproj\"\n          done");

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// An expression outside the two forms this file undertakes to spell is
    /// declined, not refused: the runner computes it while the job runs, so no
    /// key here could have answered it.
    /// </summary>
    [Fact]
    public void AnExpressionThisFileDoesNotSpell_IsDeclined()
    {
        var yaml = BeforeTheTests(
            "      - run: echo ${{ steps.version.outputs.version }}");

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// The runner's own variables are declined by name, and the set is pinned
    /// so it cannot grow in silence. GitHub owns it, so no committed file keeps
    /// it and nothing here can derive it.
    /// </summary>
    [Fact]
    public void TheRunnerVariables_AreExactly()
    {
        string[] expected =
        [
            "GITHUB_ENV", "GITHUB_OUTPUT", "GITHUB_PATH", "GITHUB_REF_NAME",
            "GITHUB_REPOSITORY", "GITHUB_STEP_SUMMARY", "HOME",
        ];

        var actual = WorkflowCrashDumps.RunnerVariables
            .OrderBy(name => name, StringComparer.Ordinal).ToList();

        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "The declined runner variables are no longer exactly the ones this test pins. "
                + "Each one is a name no `env:` block here spells and no key here can "
                + "change, so adding one widens what the gate reads as harmless.\n"
                + "pinned: " + string.Join(", ", expected) + "\n"
                + "actual: " + string.Join(", ", actual));
    }

    /// <summary>
    /// A <c>run:</c> written as a sequence still gates its job. The reader read
    /// that shape through <c>Scalar</c> before the walk existed, and a walk that
    /// only accepted a scalar would withdraw a refusal already being made.
    /// </summary>
    [Fact]
    public void ARunValueWrittenAsASequence_StillGatesTheJob()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run:\n          - dotnet test src/A/A.csproj --no-build -c Release\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// A <c>run:</c> in any other shape is refused rather than read as a script
    /// that runs nothing. A present key the reader cannot parse must not look
    /// like an absent one.
    /// </summary>
    [Fact]
    public void ARunValueInAShapeTheGateCannotRead_IsRefused()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run:\n          script: dotnet test src/A/A.csproj\n",
            StringComparison.Ordinal);

        Assert.Equal(
            CannotTell("its `run:` is in a shape the gate does not read", "steps[1].run"),
            Report(yaml));
    }

    /// <summary>
    /// <c>defaults.run</c> configures how scripts are run and is not one, so it
    /// is not read as a command in a shape the gate cannot read.
    /// </summary>
    [Fact]
    public void ADefaultsRunBlockIsNotACommand()
    {
        var yaml = WithJobBlock("    defaults:\n      run:\n        shell: bash\n");

        Assert.Equal("", Report(yaml));
    }

    // ---- Substitution may only add a command, never remove one --------------

    /// <summary>
    /// A braced expansion carrying a shell operator runs the command bash
    /// builds from the operand. Replacing the construct with the variable's
    /// value deletes it, so the construct is declined and the raw script is
    /// matched beside the expanded one.
    /// </summary>
    /// <remarks>
    /// This is the shape that showed substitution could NARROW: gated at base
    /// and at the two earlier heads, not gated once the braced arm swallowed
    /// the operator. Two things answer it now and both are needed — the union,
    /// which keeps the operand visible in the raw script, and the operated
    /// arm's own refusal, since the value behind the name answers a different
    /// question than the construct runs.
    /// </remarks>
    [Fact]
    public void ABracedExpansionCarryingTheCommand_IsRefused()
    {
        var yaml = WithTestStepEnv("FLAG: '1'").Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: ${FLAG:+dotnet test src/A/A.csproj --no-build -c Release}\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(
            CannotTell(
                "the command at ${FLAG:+dotnet test src/A/A.csproj --no-build -c Release} "
                    + "carries a value"
                    + Because(
                        "spliced:env",
                        "the operand can emit text the gate has not read"),
                "steps[1].run"),
            Report(yaml));
    }

    /// <summary>
    /// The same shape with nothing behind the name. The operated arm takes the
    /// same supplier as the plain one, so a name no scope, runner or binding
    /// supplies is refused here too rather than declined for carrying an
    /// operator.
    /// </summary>
    /// <remarks>
    /// Refusing the arm outright is not available: <c>release.yml</c> runs
    /// <c>${GITHUB_REF_NAME#v}</c>, whose name the runner supplies, and that is
    /// declined. Which supplier answers decides, not which arm matched.
    /// </remarks>
    [Fact]
    public void ABracedExpansionWithNoValueBehindIt_IsRefused()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: ${FLAG:-dotnet test src/A/A.csproj --no-build -c Release}\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(
            CannotTell(
                "the command at ${FLAG:-dotnet test src/A/A.csproj --no-build -c Release} "
                    + "names no value this file spells"
                    + Because(
                        "spliced:unanswered",
                        "no scope, runner name or earlier binding supplies it"),
                "steps[1].run"),
            Report(yaml));
    }

    /// <summary>
    /// Running out of passes is not settling. Text the reader did not finish
    /// substituting is refused rather than handed back as an answer.
    /// </summary>
    [Fact]
    public void ASubstitutionThatDoesNotSettle_IsRefused()
    {
        var yaml = TestCommandFrom(
            "    env:\n      A: $B\n      B: $C\n      C: $D\n"
                + "      D: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: $A\n");

        Assert.Equal(
            CannotTell(
                "the command is still being substituted after 3 substitutions, so the gate "
                    + "stopped before reading it",
                "steps[1].run"),
            Report(yaml));
    }

    /// <summary>
    /// An <c>env:</c> value the reader could not parse carries the unknown
    /// marker. Splicing it in would turn a value the gate cannot read into a
    /// script that runs nothing, so the reference is refused where the reader
    /// still knows which case it is in.
    /// </summary>
    [Fact]
    public void AnEnvValueInAShapeTheGateCannotRead_RefusesTheCommand()
    {
        var yaml = CompleteJob
            .Replace(
                "      - name: Unit Tests\n",
                "      - name: Unit Tests\n        env:\n          SUITE:\n"
                    + "            - dotnet test src/A/A.csproj\n",
                StringComparison.Ordinal)
            .Replace(
                "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
                "        run: $SUITE\n",
                StringComparison.Ordinal);

        Assert.Equal(
            CannotTell(
                "the command reads `SUITE`, whose `env:` value is in a shape the gate does "
                    + "not read"
                    + Because(
                        "bare:env-unreadable",
                        "the `env:` value is in a shape the gate does not read"),
                "steps[1].run"),
            Report(yaml));
    }

    /// <summary>
    /// The several-values question is about the command the carrier sits in,
    /// not about the script. A second line in the script does not stop the
    /// reference being the whole of its own command.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The reader asked <c>match.Length != script.Trim().Length</c>, so
    /// <c>echo starting</c> on a line above turned a read into a decline and
    /// the job left the gated set with nothing said. One unrelated line, and a
    /// two-line script is the ordinary case rather than an exotic one.
    /// </para>
    /// <para>
    /// Both halves are here because the discriminator has to keep working:
    /// spliced into a longer command the same matrix key still declines,
    /// whether or not another line precedes it.
    /// </para>
    /// </remarks>
    [Fact]
    public void AMatrixKeyWithSeveralValues_IsStillReadWithAnotherCommandInTheScript()
    {
        var yaml = TestCommandFrom(
            "    strategy:\n      matrix:\n        cmd:\n"
                + "          - dotnet build src/A/A.csproj\n"
                + "          - dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          echo starting\n          ${{ matrix.cmd }}\n");

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));

        var spliced = TestCommandFrom(
            "    strategy:\n      matrix:\n        verb:\n"
                + "          - build\n          - test\n",
            "        run: |\n          echo starting\n"
                + "          dotnet ${{ matrix.verb }} src/A/A.csproj\n");

        Assert.Empty(WorkflowCrashDumps.GatedJobs([("ci.yml", spliced)]));
    }

    /// <summary>
    /// The same question asked of a command that shares its line with another.
    /// A separator ends a command, so the carrier after one is the whole of
    /// what follows it.
    /// </summary>
    [Fact]
    public void AMatrixKeyWithSeveralValues_IsStillReadAfterASeparator()
    {
        var yaml = TestCommandFrom(
            "    strategy:\n      matrix:\n        cmd:\n"
                + "          - dotnet build src/A/A.csproj\n"
                + "          - dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: echo starting; ${{ matrix.cmd }}\n");

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// The marker check must not reach a matrix-carried command: the values one
    /// matrix key can take are joined by a separator of their own, so a marker
    /// in expanded text still means one thing.
    /// </summary>
    [Fact]
    public void AMatrixKeyWithSeveralValues_IsStillRead()
    {
        var yaml = TestCommandFrom(
            "    strategy:\n      matrix:\n        cmd:\n"
                + "          - dotnet build src/A/A.csproj\n"
                + "          - dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: ${{ matrix.cmd }}\n");

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// A binder that comes after the use does not supply it. Reading binders
    /// from the whole script would let one line at the bottom decline a read at
    /// the top — the route a <c>GITHUB_ENV</c> write carries a command in by.
    /// </summary>
    [Fact]
    public void ABinderAfterTheUse_DoesNotDeclineIt()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          $TEST_CMD\n          TEST_CMD=done\n",
            StringComparison.Ordinal);

        Assert.Equal(
            CannotTell(
                "the command at $TEST_CMD names no value this file spells"
                    + Because(
                        "bare:unanswered",
                        "no scope, runner name or earlier binding supplies it"),
                "steps[1].run"),
            Report(yaml));
    }

    /// <summary>
    /// An assignment whose text the file spells IS the value, so the command it
    /// carries is read. The shell is not run to find that out; the text is
    /// already in the script.
    /// </summary>
    [Fact]
    public void ALiteralAssignmentEarlierInTheScript_IsTheValue()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          VERB=test\n          dotnet $VERB src/A/A.csproj\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// A <c>defaults</c> key inside a step is somebody's data, not the block
    /// GitHub defines. Skipping by key name at any depth carved one spelling
    /// out of the refusal every other one gets.
    /// </summary>
    [Fact]
    public void ADefaultsKeyInsideAStep_IsStillReadAsACommand()
    {
        var yaml = InsteadOfTheTestStep(
            "      - uses: someorg/shell@v1\n        with:\n          defaults:\n"
                + "            run: dotnet test src/A/A.csproj --no-build -c Release\n\n");

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(Nested("steps[1].with.defaults.run"), Report(yaml));
    }

    // ---- The carrier forms, derived and pinned -------------------------------

    /// <summary>
    /// Every arm the reader can match is a named group of one of its three
    /// carrier regexes, and every arm has at least one disposition.
    /// </summary>
    /// <remarks>
    /// The left side is read from the regexes, so an arm added without an entry
    /// fails here on the day it is written rather than on the day a reviewer
    /// plants its shape.
    /// </remarks>
    [Fact]
    public void EveryArmTheReaderMatches_HasADisposition()
    {
        var arms = WorkflowCrashDumps.CarrierArms();

        Assert.NotEmpty(arms);

        var loose = arms
            .Where(arm => !WorkflowCrashDumps.RecognizedCarriers.Keys.Any(
                form => form.StartsWith(arm + ":", StringComparison.Ordinal)))
            .ToList();

        Assert.True(
            loose.Count == 0,
            "These arms of the carrier regexes have no entry in "
                + "WorkflowCrashDumps.RecognizedCarriers: " + string.Join(", ", loose)
                + ". Say what the gate does with each supplier that can answer it. An arm "
                + "with no entry refuses every value it carries.");

        var stale = WorkflowCrashDumps.RecognizedCarriers.Keys
            .Select(form => form.Split(':', 2)[0])
            .Distinct(StringComparer.Ordinal)
            .Where(arm => !arms.Contains(arm))
            .OrderBy(arm => arm, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            stale.Count == 0,
            "These entries name an arm no carrier regex declares any more: "
                + string.Join(", ", stale) + ". Remove them, or restore the group.");
    }

    /// <summary>
    /// The carrier table is exactly this, form and action. A pairing that
    /// arrived without being named here would decide something no review saw,
    /// and a label that changed would change an outcome.
    /// </summary>
    /// <remarks>
    /// This pins membership only. Pinning the action here too would be a mirror
    /// — a copy of the table compared against the table, with no other consumer
    /// — and half the labels could change with the mirror updated and nothing
    /// noticed. <see cref="EveryCarrierFormActsAsTheTableSays"/> is the action
    /// half, and it reads the outcome off the running reader.
    /// </remarks>
    [Fact]
    public void TheCarrierForms_AreExactly()
    {
        string[] expected =
        [
            "assigned:script-conditional", "assigned:script-literal", "assigned:script-produced",
            "assigned:script-unreadable",
            "bare:env", "bare:env-unreadable", "bare:many-values-in-part", "bare:runner",
            "bare:scope-unreadable", "bare:script-conditional", "bare:script-literal",
            "bare:script-produced", "bare:script-unreadable",
            "bare:unanswered", "bound:script-conditional", "bound:script-literal",
            "bound:script-produced", "bound:script-unreadable",
            "braced:env", "braced:env-unreadable", "braced:many-values-in-part", "braced:runner",
            "braced:scope-unreadable", "braced:script-conditional", "braced:script-literal",
            "braced:script-produced",
            "braced:script-unreadable", "braced:unanswered", "context:env", "context:matrix",
            "expression:env", "expression:env-unreadable", "expression:many-values-in-part",
            "expression:matrix", "expression:matrix-unreadable", "expression:runtime", "expression:scope-unreadable",
            "expression:unanswered", "spliced:env", "spliced:env-unreadable", "spliced:many-values-in-part",
            "spliced:runner", "spliced:scope-unreadable", "spliced:script-conditional",
            "spliced:script-literal", "spliced:script-produced",
            "spliced:script-unreadable", "spliced:unanswered", "stripped:env", "stripped:env-unreadable",
            "stripped:many-values-in-part", "stripped:runner", "stripped:scope-unreadable",
            "stripped:script-conditional",
            "stripped:script-literal", "stripped:script-produced", "stripped:script-unreadable",
            "stripped:unanswered",
        ];

        var actual = WorkflowCrashDumps.RecognizedCarriers.Keys
            .OrderBy(form => form, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "The carrier table no longer holds exactly the forms this test pins. A form "
                + "enters it by an arm meeting a supplier, and what it does about that "
                + "pairing is held by EveryCarrierFormActsAsTheTableSays.\n"
                + "pinned: " + string.Join(", ", expected) + "\n"
                + "actual: " + string.Join(", ", actual));
    }

    /// <summary>
    /// Every entry names an arm and a supplier the reader declares, carries one
    /// of the three actions, and says something.
    /// </summary>
    [Fact]
    public void EveryCarrierFormNamesAnArmAndAnswers()
    {
        var arms = WorkflowCrashDumps.CarrierArms();
        var suppliers = WorkflowCrashDumps.SupplierNames();

        foreach (var (form, disposition) in WorkflowCrashDumps.RecognizedCarriers)
        {
            var parts = form.Split(':', 2);

            Assert.True(parts.Length == 2, form + " does not name an arm and a supplier.");
            Assert.Contains(parts[0], arms);
            Assert.Contains(parts[1], suppliers);
            Assert.True(
                Enum.IsDefined(disposition.Action),
                form + " carries no action the reader acts on.");
            Assert.False(
                string.IsNullOrWhiteSpace(disposition.Reason), form + " carries no reason.");
        }
    }

    /// <summary>
    /// The suppliers are exactly the ones the reader declares, read from the
    /// type that declares them rather than from the table that consumes them.
    /// </summary>
    /// <remarks>
    /// A hand-written left side — an array here against a projection of the
    /// table — lets a supplier added in the reader leave it green while the
    /// runtime quietly refuses every carrier that reaches it. The left side
    /// comes from the reader's own <c>Suppliers</c>, and
    /// <see cref="TheReaderNamesNoSupplierOutsideThatType"/> holds that nothing
    /// reaches a carrier any other way.
    /// </remarks>
    [Fact]
    public void TheSuppliersTheReaderCanReach_AreExactly()
    {
        var declared = WorkflowCrashDumps.SupplierNames();

        var answered = WorkflowCrashDumps.RecognizedCarriers.Keys
            .Select(form => form.Split(':', 2)[1])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(supplier => supplier, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(declared);
        Assert.True(
            declared.SequenceEqual(answered, StringComparer.Ordinal),
            "The suppliers the reader declares and the ones the table answers have "
                + "diverged. A supplier the reader can reach and the table does not name "
                + "refuses every carrier that reaches it.\n"
                + "declared: " + string.Join(", ", declared) + "\n"
                + "answered: " + string.Join(", ", answered));
    }

    /// <summary>
    /// No supplier reaches a carrier except through the type that declares
    /// them, so the derivation above has the whole population.
    /// </summary>
    /// <remarks>
    /// Read from the reader's own source, as the member pin is: a supplier
    /// written as a bare literal at a return site would be invisible to
    /// reflection over the constants, and the derived half of the pin would be
    /// hand-written again somewhere else.
    /// </remarks>
    [Fact]
    public void TheReaderNamesNoSupplierOutsideThatType()
    {
        var shape = new Regex("\"(?<word>[a-z][a-z-]*)\"");
        var arms = WorkflowCrashDumps.CarrierArms();

        foreach (var member in (string[])["Carrier", "Expression", "Binding"])
        {
            var body = WorkflowReaderSurface.BodyOf(ReaderSource(), member);

            Assert.NotNull(body);

            var loose = shape.Matches(body!)
                .Select(match => match.Groups["word"].Value)
                .Where(word => !arms.Contains(word))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            Assert.True(
                loose.Count == 0,
                member + " names these as bare string literals, so the supplier population "
                    + "has two hand-written sides again. Use WorkflowCrashDumps.Suppliers: "
                    + string.Join(", ", loose));
        }
    }

    // ---- The scope between a command and its value --------------------------

    /// <summary>
    /// An <c>env:</c> block the reader cannot parse does not read as a block
    /// that sets nothing. It could have set the name the command reads.
    /// </summary>
    /// <remarks>
    /// The fixture has to hold three things at once or it cannot express the
    /// state. The value is spelled at the JOB, so a reader treating the
    /// unreadable block as absent answers from there and credits the
    /// resolution. The unreadable block is on a step that is NOT a test step,
    /// because the existing "an env block cannot be read" rule reads test steps
    /// only and would refuse first. And the value is not a test command, so the
    /// step does not become one — with any of the three moved, this fixture is
    /// red for a reason that is not the one it is about.
    /// </remarks>
    [Fact]
    public void AnUnreadableScopeBetweenTheCommandAndItsValue_IsRefused()
    {
        var yaml = WithJobEnv("PROBE: echo probing")
            .Replace(
                "      - name: Unit Tests\n",
                "      - name: Probe\n        env:\n          - nonsense\n"
                    + "        run: $PROBE\n\n      - name: Unit Tests\n",
                StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(
            CannotTell(
                "a scope between the command and `PROBE` is in a shape the gate does not read"
                    + Because(
                        "bare:scope-unreadable",
                        "a scope between the command and the value is unreadable"),
                "steps[1].run"),
            Report(yaml));
    }

    // ---- The binding in force at the use ------------------------------------

    /// <summary>
    /// Bash resolves a name to the last binding before the use. A reader that
    /// took the first answered a value the shell would have replaced.
    /// </summary>
    [Fact]
    public void TheLastBindingBeforeTheUse_IsTheOneRead()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          VERB=build\n          VERB=test\n"
                + "          dotnet $VERB src/A/A.csproj\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// The same script the other way round: the binding in force at the use is
    /// the one that does not carry the command, so the job is not gated on it.
    /// </summary>
    [Fact]
    public void ABindingReplacedBeforeTheUse_IsNotTheOneRead()
    {
        var yaml = InsteadOfTheTestStep(
            "      - name: Unit Tests\n        run: |\n          VERB=test\n"
                + "          VERB=build\n          dotnet $VERB src/A/A.csproj\n\n");

        Assert.Empty(WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
    }

    // ---- The declaring and quoting forms a script uses ----------------------

    [Theory]
    [InlineData("TEST_CMD=dotnet")]
    [InlineData("TEST_CMD=\"dotnet\"")]
    [InlineData("TEST_CMD='dotnet'")]
    [InlineData("export TEST_CMD=dotnet")]
    [InlineData("local TEST_CMD=dotnet")]
    [InlineData("declare TEST_CMD=dotnet")]
    [InlineData("readonly TEST_CMD=dotnet")]
    public void AnExportedAssignment_IsRead(string binding)
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          " + binding + "\n          $TEST_CMD test src/A/A.csproj\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>Puts one binding in front of the command that reads it.</summary>
    private static string ScriptThatBinds(string binding) =>
        CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          " + binding + "\n          $TEST_CMD test src/A/A.csproj\n",
            StringComparison.Ordinal);

    /// <summary>
    /// A binding after a separator that always runs is read, for every
    /// separator the reader admits rather than for the one a fixture picked.
    /// </summary>
    /// <remarks>
    /// The spellings come from <c>WorkflowCrashDumps.Operators.Sequencing</c>,
    /// so a separator added there is witnessed the day it is added. Three
    /// hand-written rows stood here and all three asserted the same outcome,
    /// which is how a separator the reader admitted went unwitnessed and how
    /// the two halves of this distinction were never told apart.
    /// </remarks>
    [Fact]
    public void ABindingAfterEverySequencingSeparator_IsRead()
    {
        Assert.NotEmpty(WorkflowCrashDumps.Operators.Sequencing);

        foreach (var separator in WorkflowCrashDumps.Operators.Sequencing)
        {
            var yaml = ScriptThatBinds("true " + separator + " TEST_CMD=dotnet");

            Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
            Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
        }
    }

    /// <summary>
    /// A binding behind a separator that may not run is refused, because
    /// whether it replaced the earlier value is the exit status of another
    /// command and that is not in this file.
    /// </summary>
    /// <remarks>
    /// A guarded binding never runs when its guard says so, and reading it as
    /// the last binding answers the command from a value the shell does not
    /// have. That is executable: a job whose command comes from a guarded
    /// assignment left the gated set on text nothing assigned.
    /// </remarks>
    [Fact]
    public void ABindingBehindEveryGuardingSeparator_IsRefused()
    {
        Assert.NotEmpty(WorkflowCrashDumps.Operators.Guarding);

        foreach (var separator in WorkflowCrashDumps.Operators.Guarding)
        {
            var yaml = ScriptThatBinds("true " + separator + " TEST_CMD=dotnet");

            Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
            Assert.Equal(
                CannotTell(
                    "the command reads `TEST_CMD`, whose binding the gate cannot read"
                        + Because(
                        "assigned:script-conditional",
                        "a binding behind a condition may not have run")
                        + Because(
                        "bare:script-conditional",
                        "the nearest binding may not have run, so the value is not in the file"),
                    "steps[1].run"),
                Report(yaml));
        }
    }

    /// <summary>
    /// A heredoc is text the union already reads: the command is in the script
    /// as written, whether or not the reader would expand what the shell does.
    /// </summary>
    [Fact]
    public void ACommandInsideAHeredoc_IsRead()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          bash <<'EOF'\n"
                + "          dotnet test src/A/A.csproj --no-build -c Release\n          EOF\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// An array subscript is a spelling no carrier arm claims, so the grammar
    /// backstop names it rather than the arms. A form outside the patterns used
    /// to get no arm, no entry, no disposition and no refusal.
    /// </summary>
    [Fact]
    public void AnArraySubscript_IsRefusedRatherThanRead()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          CMDS=(build test)\n          dotnet ${CMDS[1]} src/A/A.csproj\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(
            CannotTell(
                "the command carries `${CMDS[1]}`, a shell expansion no carrier arm matches",
                "steps[1].run"),
            Report(yaml));
    }

    /// <summary>
    /// A command substitution is not a carrier this reader reads, and the name
    /// it binds is declined rather than refused: the shell produces the value
    /// while the script runs.
    /// </summary>
    [Fact]
    public void ANestedCommandSubstitution_IsDeclined()
    {
        var yaml = BeforeTheTests(
            "      - name: Probe\n        run: |\n"
                + "          found=$(ls $(dirname src)/*.csproj | head -1)\n"
                + "          echo \"$found\"");

        Assert.Equal("", Report(yaml));
    }

    /// <summary>
    /// The reader does not decide command position from argument position, and
    /// says so rather than leaving the question to be discovered.
    /// </summary>
    /// <remarks>
    /// Every reference a committed workflow carries is in argument position —
    /// <c>--api-key "$NUGET_API_KEY"</c>, <c>for proj in $PACKAGES</c> — so a
    /// contract that refused only command-position references would be free on
    /// this corpus and would say nothing. Deciding the position needs quoting,
    /// operators, subshells and heredocs read together, which is the resolution
    /// this gate declines everywhere; both positions are therefore carriers,
    /// which refuses more rather than less.
    /// </remarks>
    [Fact]
    public void AReferenceInArgumentPosition_IsACarrierToo()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: dotnet test src/A/A.csproj --no-build -c $CONFIGURATION\n",
            StringComparison.Ordinal);

        Assert.Equal(
            CannotTell(
                "the command at $CONFIGURATION names no value this file spells"
                    + Because(
                        "bare:unanswered",
                        "no scope, runner name or earlier binding supplies it"),
                "steps[1].run"),
            Report(yaml));
    }

    /// <summary>
    /// A script that already runs the tests is still expanded. Returning on the
    /// raw match dropped every refusal the rest of the script would raise.
    /// </summary>
    [Fact]
    public void ARawMatchDoesNotSkipTheRestOfTheScript()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          dotnet test src/A/A.csproj --no-build -c Release\n"
                + "          $EXTRA_SUITE\n",
            StringComparison.Ordinal);

        Assert.Equal(
            CannotTell(
                "the command at $EXTRA_SUITE names no value this file spells"
                    + Because(
                        "bare:unanswered",
                        "no scope, runner name or earlier binding supplies it"),
                "steps[1].run"),
            Report(yaml));
    }

    /// <summary>
    /// A chain that resolves within the bound is read. The loop spends one
    /// iteration observing that the text has settled, and spending a
    /// substitution on that observation refused chains it had resolved.
    /// </summary>
    [Fact]
    public void AChainThatResolvesWithinTheBound_IsRead()
    {
        var yaml = TestCommandFrom(
            "    strategy:\n      matrix:\n        cmd:\n"
                + "          - dotnet test src/A/A.csproj --no-build -c Release\n"
                + "    env:\n      INNER: ${{ matrix.cmd }}\n      OUTER: ${{ env.INNER }}\n",
            "        run: ${{ env.OUTER }}\n");

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// A matrix value in a shape the reader cannot parse is refused, not
    /// dropped from the cells the key answers with.
    /// </summary>
    [Fact]
    public void AMatrixValueInAShapeTheGateCannotRead_IsRefused()
    {
        var yaml = TestCommandFrom(
            "    strategy:\n      matrix:\n        cmd:\n          - [nested, sequence]\n",
            "        run: ${{ matrix.cmd }}\n");

        Assert.Equal(
            CannotTell(
                "the command reads `matrix.cmd`, whose value is in a shape the gate does not read"
                    + Because(
                        "expression:matrix-unreadable",
                        "the matrix cell is in a shape the gate does not read"),
                "steps[1].run"),
            Report(yaml));
    }

    // ---- The grammar's own coverage -----------------------------------------

    /// <summary>
    /// A <c>${…}</c> spelling no carrier arm claims is refused. The arms are
    /// derived from the patterns, but the patterns are not derived from bash,
    /// so a form outside them had no arm, no entry and no refusal.
    /// </summary>
    /// <remarks>
    /// Bash indirect expansion, and it is executable:
    /// <c>VERB=test; VERBREF=VERB; echo dotnet ${!VERBREF}</c> prints
    /// <c>dotnet test</c>. This is the grammar axis, which the arm and supplier
    /// pins cannot reach — they answer for what the patterns declare, and this
    /// answers for what they match.
    /// </remarks>
    [Fact]
    public void AnIndirectExpansion_IsRefused()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          VERB=test\n          VERBREF=VERB\n"
                + "          dotnet ${!VERBREF} src/A/A.csproj\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(
            CannotTell(
                "the command carries `${!VERBREF}`, a shell expansion no carrier arm matches",
                "steps[1].run"),
            Report(yaml));
    }

    /// <summary>A length expansion fails the same way, and for the same reason.</summary>
    [Fact]
    public void ALengthExpansion_IsRefused()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          VERB=test\n          echo ${#VERB}\n"
                + "          dotnet $VERB src/A/A.csproj\n",
            StringComparison.Ordinal);

        Assert.Equal(
            CannotTell(
                "the command carries `${#VERB}`, a shell expansion no carrier arm matches",
                "steps[1].run"),
            Report(yaml));
    }

    // ---- What a binding's text is worth -------------------------------------

    /// <summary>
    /// A spelling whose shell value is not its own text is not read as its own
    /// text. <c>VERB=te\st</c> assigns <c>test</c>, so answering <c>te\st</c>
    /// is a positive claim and a wrong one.
    /// </summary>
    /// <remarks>
    /// Refused rather than read, and refused rather than declined. The reader
    /// cannot say what the shell will produce, and it is a value the file DOES
    /// spell — so the supplier that answers is a separate one from a value the
    /// shell computes, which stays declined because refusing it refuses
    /// `release.yml`.
    /// </remarks>
    [Theory]
    [InlineData("VERB=te\\st")]
    [InlineData("VERB=te\"s\"t")]
    [InlineData("VERB=te's't")]
    public void AnAssignmentTheShellRewrites_IsNotReadAsItsText(string binding)
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          " + binding + "\n"
                + "          dotnet $VERB src/A/A.csproj\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(
            CannotTell(
                "the command reads `VERB`, whose binding the gate cannot read"
                    + Because(
                        "assigned:script-unreadable",
                        "the shell rewrites the text, so the text is not the value")
                    + Because(
                        "bare:script-unreadable",
                        "the binding's text is not the value the shell will produce"),
                "steps[1].run"),
            Report(yaml));
    }

    /// <summary>
    /// A binding and its use on one line. A value that ran to the end of the
    /// line would swallow the command that follows it, carry a <c>$</c>, and
    /// be declined — with the command unread.
    /// </summary>
    [Theory]
    [InlineData("VERB=test; dotnet $VERB src/A/A.csproj")]
    [InlineData("VERB=test && dotnet $VERB src/A/A.csproj")]
    [InlineData("export TEST_CMD=dotnet OTHER=x; $TEST_CMD test src/A/A.csproj")]
    public void ABindingAndItsUseOnOneLine_AreBothRead(string script)
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: " + script + "\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// A binding inside a pipeline runs in a subshell and does not reach the
    /// parent, so it is not a binding this reader records.
    /// </summary>
    /// <remarks>
    /// Recording it let a subshell's value answer a use the parent shell
    /// resolves from its own binding. With no parent binding the name reaches
    /// the refusal instead, which is the conservative direction.
    /// </remarks>
    [Fact]
    public void ABindingInsideAPipeline_DoesNotBindTheParent()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          TEST_CMD=test\n          printf x | TEST_CMD=build\n"
                + "          dotnet $TEST_CMD src/A/A.csproj\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    // ---- A `for` list is a word list, not something the shell supplies -------

    /// <summary>
    /// A <c>for</c> list of words the file spells is read, every word of it.
    /// A list and a matrix key are the same shape — every value the name can
    /// take — so they are joined the same way.
    /// </summary>
    /// <remarks>
    /// Declining this was the false half of a discriminator: the shell supplies
    /// <c>test</c> in <c>for v in test</c> no more than it supplies it in
    /// <c>VERB=test</c>, and the reader had already decided to read the second.
    /// <para>
    /// The list is one word and the command is not spelled adjacently in the
    /// script, so the raw half of the union cannot answer for this fixture and
    /// the <c>bound</c> arm is what it measures.
    /// </para>
    /// </remarks>
    [Fact]
    public void AForLoopOverAWordListTheFileSpells_IsRead()
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: |\n          for v in test; do\n"
                + "            dotnet $v src/A/A.csproj\n          done\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Equal(NoCreate, Report(WithoutTheCreateStep(yaml)));
    }

    /// <summary>
    /// A name with several candidate values is read only when it IS the
    /// command. Spliced into a longer one, matching the joined candidates would
    /// ask whether the command runs with all of them at once.
    /// </summary>
    /// <remarks>
    /// Declined rather than refused, and the number is why: a committed job
    /// interpolates a multi-valued <c>${{ matrix.filter }}</c> into its
    /// <c>dotnet test</c> line, so refusing here refuses `dotnet-tests.yml` job
    /// `verification`. The raw script carries the command in that case and the
    /// union sees it; what is declined is the case where only a candidate
    /// completes it.
    /// </remarks>
    [Fact]
    public void ANameWithSeveralValuesSplicedIntoACommand_IsDeclined()
    {
        var yaml = InsteadOfTheTestStep(
            "      - name: Unit Tests\n        run: |\n          for v in build test; do\n"
                + "            dotnet $v src/A/A.csproj\n          done\n\n");

        Assert.Empty(WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
    }

    /// <summary>
    /// A list the shell builds is declined, and that reason is true of this
    /// case where it was not true of the one above.
    /// </summary>
    [Fact]
    public void AForLoopOverAListTheShellBuilds_IsDeclined()
    {
        var yaml = BeforeTheTests(
            "      - name: Pack\n        run: |\n          for proj in $PACKAGES; do\n"
                + "            dotnet pack \"src/$proj/$proj.csproj\"\n          done");

        Assert.Equal(
            CannotTell(
                "the command at $PACKAGES names no value this file spells"
                    + Because(
                        "bare:unanswered",
                        "no scope, runner name or earlier binding supplies it"),
                "steps[1].run"),
            Report(yaml));
    }

    // ---- What a spliced operand can carry -----------------------------------

    /// <summary>
    /// A spliced expansion can emit its operand, which is text the reader has
    /// not read — so it refuses on every supplier, the runner's names included.
    /// </summary>
    /// <remarks>
    /// The exception for the runner belongs to the stripped arm, where the
    /// operator can only shorten what the runner set. Here the operand is
    /// arbitrary: <c>${GITHUB_REF_NAME:+dotnet} test</c> runs the tests, and no
    /// value behind the name contains that command.
    /// </remarks>
    [Theory]
    [InlineData("${GITHUB_REF_NAME:+dotnet} test src/A/A.csproj")]
    [InlineData("${HOME:+dotnet $VERB} src/A/A.csproj")]
    public void ASplicedExpansionOverARunnerName_IsRefused(string script)
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: " + script + "\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Contains("spliced:runner: ", Report(yaml));
    }

    /// <summary>
    /// A pattern replacement is a splicing operator: the replacement text is
    /// the operand, and it reaches the command line.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>/</c> sat in the stripping set for four rounds, under a rule that
    /// said stripping <i>can only shorten or recase</i>. It cannot:
    /// <c>${GITHUB_REF_NAME/*/dotnet} test src/A/A.csproj</c> runs the tests
    /// with a command no value behind the name contains, and the job left the
    /// gated set silently. Both the probe and the rule that were supposed to
    /// catch it spelled the arm <c>${NAME#x}</c>, so both witnessed <c>#</c>,
    /// agreed with each other, and neither could see the hole.
    /// </para>
    /// <para>
    /// <see cref="EveryOperatorAnArmAdmits_FollowsThatArmsRule"/> is the repair
    /// that generalises: it crosses every spelling in each set against that
    /// set's rule. This test is the instance, kept because the escape it names
    /// is executable and a reader meeting it should see what it was.
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("${GITHUB_REF_NAME/*/dotnet} test src/A/A.csproj")]
    [InlineData("${GITHUB_REF_NAME//v/dotnet} test src/A/A.csproj")]
    [InlineData("${GITHUB_REF_NAME/#v/dotnet} test src/A/A.csproj")]
    [InlineData("${GITHUB_REF_NAME/%v/dotnet} test src/A/A.csproj")]
    public void AReplacementExpansion_IsRefused(string script)
    {
        var yaml = CompleteJob.Replace(
            "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
            "        run: " + script + "\n",
            StringComparison.Ordinal);

        Assert.Equal(["ci.yml job 'suites'"], WorkflowCrashDumps.GatedJobs([("ci.yml", yaml)]));
        Assert.Contains("spliced:runner: ", Report(yaml));
    }

    /// <summary>
    /// A stripped expansion over a runner name stays declined. The operator can
    /// only shorten or recase what the runner set, so it emits no text the gate
    /// has not read — and this is the committed instance the arm exists for.
    /// </summary>
    [Fact]
    public void AStrippedExpansionOverARunnerName_IsDeclined()
    {
        var yaml = BeforeTheTests(
            "      - name: Derive version\n        run: echo \"v=${GITHUB_REF_NAME#v}\"");

        Assert.Equal("", Report(yaml));
    }

    // ---- Every entry's action, observed rather than mirrored ----------------

    /// <summary>
    /// A job with no create step, so a carrier the reader READS shows up as the
    /// missing-create report and one it declines shows up as silence.
    /// </summary>
    private static string ProbeJob(string jobBlock, string script) =>
        WithoutTheCreateStep(CompleteJob)
            .Replace(
                "    runs-on: ubuntu-latest\n",
                "    runs-on: ubuntu-latest\n" + jobBlock,
                StringComparison.Ordinal)
            .Replace(
                "        run: dotnet test src/A/A.csproj --no-build -c Release\n",
                "        run: |\n" + script,
                StringComparison.Ordinal);

    /// <summary>
    /// How one arm spells a carrier over a name, with the operator named rather
    /// than assumed.
    /// </summary>
    /// <remarks>
    /// Spelling an operated arm one way is a hole: with the probe and the rule
    /// both witnessing <c>#</c>, both agree while the arm admits an operator
    /// (<c>/</c> in the stripping set) that breaks the rule. The
    /// spellings come from the reader's own sets, and
    /// <see cref="EveryOperatorAnArmAdmits_FollowsThatArmsRule"/> crosses every
    /// one of them.
    /// </remarks>
    private static string CarrierText(string arm, string name, string spelling = "") => arm switch
    {
        "braced" => "${" + name + "}",
        "bare" => "$" + name,
        "spliced" => "${" + name + (spelling.Length == 0 ? ":-" : spelling) + "x}",
        "stripped" => "${" + name + (spelling.Length == 0 ? "#" : spelling) + "x}",
        _ => "${{ env." + name + " }}",
    };

    /// <summary>
    /// The operator spellings one arm admits, read off the reader's own pairing
    /// rather than from a switch here that could pair them differently.
    /// </summary>
    private static string[] OperatorsFor(string arm) =>
        WorkflowCrashDumps.ArmOperators.TryGetValue(arm, out var operators)
            ? [.. operators]
            : [""];

    /// <summary>
    /// One fixture that reaches exactly one arm-and-supplier pairing. The arms
    /// that are consulted rather than matched — an assignment, a `for` list, an
    /// expression's context — are reached through the arm that carries their
    /// answer, which is the only way their disposition is observable at all.
    /// </summary>
    private static string CarrierProbe(string arm, string supplier, string operatorText = "")
    {
        const string Command = "dotnet test src/A/A.csproj --no-build -c Release";
        var spelling = arm is "assigned" or "bound" or "context" ? "bare" : arm;
        var carrier = CarrierText(spelling, "SUITE", operatorText);
        var expression = arm is "expression" or "context";

        return (arm, supplier) switch
        {
            (_, "runner") =>
                ProbeJob("", "          " + CarrierText(spelling, "HOME", operatorText) + "\n"),
            (_, "runtime") => ProbeJob("", "          ${{ steps.v.outputs.cmd }}\n"),
            (_, "matrix") => ProbeJob(
                "    strategy:\n      matrix:\n        SUITE:\n          - " + Command + "\n",
                "          ${{ matrix.SUITE }}\n"),
            (_, "matrix-unreadable") => ProbeJob(
                "    strategy:\n      matrix:\n        SUITE:\n          - [a, b]\n",
                "          ${{ matrix.SUITE }}\n"),
            (_, "env") => ProbeJob(
                "    env:\n      SUITE: " + Command + "\n",
                "          " + (expression ? "${{ env.SUITE }}" : carrier) + "\n"),
            (_, "env-unreadable") => ProbeJob(
                "    env:\n      SUITE:\n        - " + Command + "\n",
                "          " + (expression ? "${{ env.SUITE }}" : carrier) + "\n"),
            (_, "scope-unreadable") => ProbeJob(
                "    env:\n      SUITE: " + Command + "\n",
                "          " + (expression ? "${{ env.SUITE }}" : carrier) + "\n").Replace(
                    "      - name: Unit Tests\n",
                    "      - name: Unit Tests\n        env:\n          - nonsense\n",
                    StringComparison.Ordinal),
            (_, "unanswered") => ProbeJob(
                "", "          " + (expression ? "${{ env.SUITE }}" : carrier) + "\n"),
            ("bound", "script-conditional") =>
                ProbeJob("", "          true " + Guard + " for SUITE in dotnet; do\n            "
                    + carrier + " test src/A/A.csproj\n          done\n"),
            (_, "script-conditional") =>
                ProbeJob("", "          true " + Guard + " SUITE=" + Command + "\n          "
                    + carrier + "\n"),
            ("bound", "script-literal") =>
                ProbeJob("", "          for SUITE in dotnet; do\n            "
                    + carrier + " test src/A/A.csproj\n          done\n"),
            ("bound", "script-produced") =>
                ProbeJob("", "          for SUITE in $(echo dotnet); do\n            "
                    + carrier + " test src/A/A.csproj\n          done\n"),
            ("bound", "script-unreadable") =>
                ProbeJob("", "          for SUITE in dot\\net; do\n            "
                    + carrier + " test src/A/A.csproj\n          done\n"),
            (_, "script-literal") =>
                ProbeJob("", "          SUITE=" + Command + "\n          " + carrier + "\n"),
            (_, "script-produced") =>
                ProbeJob("", "          SUITE=$(echo dotnet)\n          " + carrier + "\n"),
            (_, "script-unreadable") =>
                ProbeJob("", "          SUITE=dot\\net\n          " + carrier + "\n"),
            (_, "many-values-in-part") when expression => ProbeJob(
                "    strategy:\n      matrix:\n        SUITE:\n          - build\n"
                    + "          - test\n",
                "          dotnet ${{ matrix.SUITE }} src/A/A.csproj\n"),
            (_, "many-values-in-part") =>
                ProbeJob("", "          for SUITE in build test; do\n            dotnet "
                    + carrier + " src/A/A.csproj\n          done\n"),
            _ => throw new InvalidOperationException("no probe for " + arm + ":" + supplier),
        };
    }

    /// <summary>What the reader was seen to do with one probe.</summary>
    private static string Observed(string yaml)
    {
        var report = Report(yaml);

        if (report.Contains(WorkflowCrashDumps.ContradictionMarker, StringComparison.Ordinal))
        {
            return "Contradiction";
        }

        if (report.Contains("the gate cannot tell", StringComparison.Ordinal))
        {
            return "Refuse";
        }

        return report.Length > 0 ? "Read" : "Decline";
    }

    /// <summary>
    /// Every entry's action is what the reader is seen to do, on a fixture that
    /// reaches that pairing and no other.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The action half of the membership pin was a literal mirror: a copy of
    /// the table compared against the table, with no other consumer. Half the
    /// labels could be changed with the mirror updated and nothing noticed —
    /// measured at 26 of 52 entries enforced by the mirror alone. This is the
    /// other side, and it comes from running the reader rather than reading it.
    /// </para>
    /// <para>
    /// It also answers the coverage half: a pairing no fixture reaches has no
    /// probe, and a table entry with no probe fails here rather than sitting
    /// unexercised.
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryCarrierFormActsAsTheTableSays()
    {
        var wrong = new List<string>();

        foreach (var (form, disposition) in WorkflowCrashDumps.RecognizedCarriers
            .OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var parts = form.Split(':', 2);
            var observed = Observed(CarrierProbe(parts[0], parts[1]));

            if (!observed.Equals(disposition.Action.ToString(), StringComparison.Ordinal))
            {
                wrong.Add(form + " says " + disposition.Action + ", does " + observed);
            }
        }

        Assert.True(
            wrong.Count == 0,
            "These entries do not do what they say. The action is read from the table and "
                + "the outcome from running the reader on a fixture that reaches that "
                + "pairing, so a label that stopped matching its behaviour fails here:\n"
                + string.Join("\n", wrong));
    }

    // ---- The rules each arm follows, fixed here rather than in the table ----

    /// <summary>The suppliers the table pairs with one arm.</summary>
    private static IEnumerable<string> SuppliersFor(string arm) =>
        WorkflowCrashDumps.RecognizedCarriers.Keys
            .Where(form => form.StartsWith(arm + ":", StringComparison.Ordinal))
            .Select(form => form.Split(':', 2)[1])
            .OrderBy(supplier => supplier, StringComparer.Ordinal);

    /// <summary>
    /// <c>${NAME}</c> and <c>$NAME</c> are one spelling of one thing, so they
    /// answer the same way for every supplier.
    /// </summary>
    /// <remarks>
    /// The named cases in this class spell a plain name <c>$NAME</c>, so the
    /// braced arm had no consumer but the table's own probe — and a probe moves
    /// with the label it checks. This is the symmetry that carries every one of
    /// those named answers across to the other spelling.
    /// </remarks>
    [Fact]
    public void TheBracedAndBareSpellingsOfANameAgree()
    {
        foreach (var supplier in SuppliersFor("braced"))
        {
            Assert.Equal(
                Observed(CarrierProbe("bare", supplier)),
                Observed(CarrierProbe("braced", supplier)));
        }
    }

    /// <summary>
    /// A spliced expansion refuses whatever answers the name. What it runs is
    /// what the shell builds from the operand, so no supplier's value is the
    /// answer to the question being asked.
    /// </summary>
    /// <remarks>
    /// The rule is stated here rather than read from the table, so an entry
    /// that stopped following it fails even if the table were edited to agree
    /// with itself.
    /// </remarks>
    [Fact]
    public void TheSplicedArm_RefusesEverySupplier()
    {
        foreach (var supplier in SuppliersFor("spliced"))
        {
            Assert.Equal("Refuse", Observed(CarrierProbe("spliced", supplier)));
        }
    }

    /// <summary>
    /// Every operator an arm admits follows that arm's rule, not just the one
    /// spelling a fixture happened to use.
    /// </summary>
    /// <remarks>
    /// This is the cross that was missing. <c>/</c> sat in the stripping set
    /// and the stripping rule says the operator <i>can only shorten or
    /// recase</i> — false of a pattern replacement, which puts its replacement
    /// text on the command line. The probe witnessed <c>#</c>, the rule
    /// witnessed <c>#</c>, and they agreed with each other while the arm had a
    /// hole. Both sides read the reader's operator sets now, so an operator
    /// added to an arm is crossed with that arm's rule on the day it is added.
    /// </remarks>
    [Fact]
    public void EveryOperatorAnArmAdmits_FollowsThatArmsRule()
    {
        // The exception each operated arm has, stated here rather than computed
        // from the arm under test. `spliced` has none, because the operand is
        // arbitrary text. `stripped` declines the runner's own names, because
        // the operator can only shorten what the runner set. Writing this as
        // `arm == "stripped" ? …` made the expectation follow whichever arm the
        // loop reached, so the cross witnessed its own consistency.
        var exceptions = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["spliced"] = [],
            ["stripped"] = [WorkflowCrashDumps.Suppliers.Runner],
        };

        var unruled = WorkflowCrashDumps.ArmOperators.Keys
            .Where(arm => !exceptions.ContainsKey(arm))
            .OrderBy(arm => arm, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            unruled.Count == 0,
            "These operated arms admit operators and no rule here says what they do "
                + "with them: " + string.Join(", ", unruled)
                + ". An arm whose rule is unstated is an arm nothing crosses.");

        foreach (var (arm, declining) in exceptions)
        {
            Assert.Contains(arm, WorkflowCrashDumps.ArmOperators.Keys);
            Assert.NotEmpty(OperatorsFor(arm));

            foreach (var spelling in OperatorsFor(arm))
            {
                foreach (var supplier in SuppliersFor(arm))
                {
                    var expected = declining.Contains(supplier, StringComparer.Ordinal)
                        ? "Decline"
                        : "Refuse";

                    Assert.Equal(
                        expected, Observed(CarrierProbe(arm, supplier, spelling)));
                }
            }
        }
    }

    /// <summary>
    /// The operator sets hold exactly these spellings.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Both sides of this pin are hand-written, and that is the decision
    /// rather than an oversight.</b> The arms are built from these sets and the
    /// fixtures read the sets back, so
    /// <see cref="EveryOperatorAnArmAdmits_FollowsThatArmsRule"/> ranges over
    /// what the set DECLARES and the pattern admits exactly that — declared and
    /// admitted coincide by construction. That is what made <c>/</c>'s repair
    /// work, and it is exactly why membership became unwitnessed: the gap moved
    /// from pattern-versus-fixtures to sets-versus-bash.
    /// </para>
    /// <para>
    /// <b>ACCEPTED LIMIT: this does not hold that the sets are right about
    /// bash.</b> There is no bash grammar in this repository to derive from and
    /// none is invented here. What it holds is that membership cannot move
    /// without a reviewer editing a list that says what each set means.
    /// </para>
    /// <para>
    /// The measured instance: <c>${NAME@P}</c> is refused today, by the grammar
    /// backstop, because <c>@</c> is in no set. Adding <c>@</c> to the stripping
    /// set leaves every other test in this class green while
    /// <c>dotnet ${GITHUB_REF_NAME@P} …</c> stops being a named refusal — the
    /// set would be claiming that a transformation can only shorten or recase,
    /// which is false. After this pin, that edit fails here.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheOperatorSets_AreExactly()
    {
        var expected = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            // Can emit text from the operand, so the result can carry a command
            // the reader never read.
            ["Splicing"] = ["+", "-", "/", "//", "/#", "/%", ":+", ":-", ":=", ":?", "=", "?"],

            // Can only shorten the value or recase it, so nothing the reader
            // has not already read can appear.
            ["Stripping"] = [",", ",,", "#", "##", "%", "%%", "^", "^^"],

            // End a command, keep the same shell, and always run what follows.
            ["Sequencing"] = ["&", ";"],

            // End a command, keep the same shell, and run what follows only on
            // another command's exit status.
            ["Guarding"] = ["&&", "||"],

            // Ends a command and does not keep the same shell.
            ["Piping"] = ["|"],
        };

        var declared = OperatorSets();

        Assert.True(
            expected.Keys.OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(
                declared.Keys.OrderBy(name => name, StringComparer.Ordinal),
                StringComparer.Ordinal),
            "The reader declares a different set of operator sets than this pin names.\n"
                + "pinned: "
                + string.Join(", ", expected.Keys.OrderBy(n => n, StringComparer.Ordinal))
                + "\ndeclared: "
                + string.Join(", ", declared.Keys.OrderBy(n => n, StringComparer.Ordinal)));

        foreach (var (name, spellings) in expected)
        {
            var actual = declared[name].OrderBy(spelling => spelling, StringComparer.Ordinal);

            Assert.True(
                spellings.OrderBy(spelling => spelling, StringComparer.Ordinal)
                    .SequenceEqual(actual, StringComparer.Ordinal),
                "Operators." + name + " no longer holds what this pin says it holds. A "
                    + "spelling added here is a claim about what bash does with it, and "
                    + "nothing else in this class can contradict that claim.\n"
                    + "pinned: " + string.Join(" ", spellings) + "\n"
                    + "declared: " + string.Join(" ", declared[name]));
        }
    }

    /// <summary>The reader's operator sets, by the name each is declared under.</summary>
    private static Dictionary<string, IReadOnlyCollection<string>> OperatorSets() =>
        typeof(WorkflowCrashDumps.Operators)
            .GetFields(
                System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.Static)
            .ToDictionary(
                field => field.Name,
                field => (IReadOnlyCollection<string>)field.GetValue(null)!,
                StringComparer.Ordinal);

    /// <summary>
    /// Every form that can take a job out of the gated set with nothing said,
    /// pinned exactly and measured rather than believed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A decline leaves the carrier as it stands. If the value behind it was a
    /// test command, the job is not judged and no line is written — the report
    /// is empty and the job is gone. These are the cells the refusal
    /// differential calls <i>census only</i>, and this is where their cost is
    /// stated rather than left to a table in a pull request.
    /// </para>
    /// <para>
    /// The measurement is the point: a form whose probe leaves no gated job
    /// hides a command whether or not any label says so. With <c>/</c> in the
    /// stripping set, <c>stripped:runner</c> lands on this pin, and a reviewer
    /// has to answer why a declining runner name is allowed to swallow a
    /// command.
    /// </para>
    /// <para>
    /// A flag on <c>CarrierDisposition</c> would not hold this: the set is
    /// EXACTLY the declining forms, so the flag would be a copy of
    /// <c>Action</c> — an inert second encoding. The relation is asserted
    /// below instead, so it fails if it ever stops being true.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheFormsThatCanHideACommand_AreExactly()
    {
        string[] expected =
        [
            "assigned:script-produced", "bare:many-values-in-part", "bare:runner",
            "bare:script-produced", "bound:script-produced", "braced:many-values-in-part",
            "braced:runner", "braced:script-produced", "expression:many-values-in-part",
            "expression:runtime", "stripped:runner",
        ];

        var measured = WorkflowCrashDumps.RecognizedCarriers.Keys
            .Where(form =>
            {
                var parts = form.Split(':', 2);

                return WorkflowCrashDumps.GatedJobs(
                    [("ci.yml", CarrierProbe(parts[0], parts[1]))]).Count == 0;
            })
            .OrderBy(form => form, StringComparer.Ordinal)
            .ToList();

        var declining = WorkflowCrashDumps.RecognizedCarriers
            .Where(entry => entry.Value.Action == WorkflowCrashDumps.CarrierAction.Decline)
            .Select(entry => entry.Key)
            .OrderBy(form => form, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            expected.SequenceEqual(measured, StringComparer.Ordinal),
            "A different set of forms takes a job out of the gated set with nothing said "
                + "than this pin names. That set is the cost of declining, so it is named "
                + "here rather than counted in a pull request.\n"
                + "pinned: " + string.Join(", ", expected) + "\n"
                + "measured: " + string.Join(", ", measured));

        Assert.True(
            expected.SequenceEqual(declining, StringComparer.Ordinal),
            "A form now hides a command without declining, or declines without hiding "
                + "one. Both were true of every entry when this was written, which is why "
                + "no separate flag carries it: a read substitutes the command in and a "
                + "refusal names the job, so only a decline can be silent. Say here what "
                + "changed in Substitute.\n"
                + "hiding: " + string.Join(", ", expected) + "\n"
                + "declining: " + string.Join(", ", declining));
    }

    /// <summary>
    /// A spelling belongs to exactly one of the reader's operator sets, so it
    /// cannot be read as stripping in one place and splicing in another, or as
    /// a separator that always runs in one place and one that may not in
    /// another.
    /// </summary>
    /// <remarks>
    /// The sets are read off the reader by reflection rather than listed, so a
    /// set added there is crossed with the others without this test being
    /// touched — which is the property the arms already have and the reason
    /// <c>/</c> in two places went unnoticed for four rounds.
    /// </remarks>
    [Fact]
    public void NoOperatorBelongsToTwoSets()
    {
        var sets = OperatorSets();

        Assert.True(sets.Count >= 5, "The reader declares fewer operator sets than it did.");

        foreach (var (leftName, left) in sets)
        {
            foreach (var (rightName, right) in sets)
            {
                if (string.CompareOrdinal(leftName, rightName) >= 0)
                {
                    continue;
                }

                var both = left.Intersect(right, StringComparer.Ordinal).ToList();

                Assert.True(
                    both.Count == 0,
                    leftName + " and " + rightName + " both hold: " + string.Join(", ", both)
                        + ". One spelling cannot follow two rules.");
            }
        }
    }

    /// <summary>
    /// Every refusing entry's reason reaches the report the refusal produces,
    /// so the field decides what a reviewer reads rather than sitting in the
    /// table unread.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A reason reached only where the site has nothing more specific to say
    /// — a handful of the refusing entries — could be blanked in most of them,
    /// or left describing a rule the reader lacks, and no report would move.
    /// </para>
    /// <para>
    /// Both sides of THIS test come from the table, so it holds that each
    /// reason arrives and not that the arriving sentence is the right one. The
    /// independent encoding is the fixtures: <see cref="Because"/> spells the
    /// form and the reason at the call site, so for the entries a fixture
    /// reaches, the table and a hand-written expectation must agree.
    /// <see cref="TheReasonsHeldByAnIndependentEncoding_AreCountedNotDescribed"/>
    /// counts how many that is instead of describing it.
    /// </para>
    /// <para>
    /// ACCEPTED LIMIT: a refusing entry no fixture reaches is held by this
    /// test, by <see cref="EntriesSharingAReason_ShareAnArmOrASupplier"/>, and
    /// by review. Two mutations were measured against that: exchanging the
    /// reasons of <c>spliced:env</c> and <c>stripped:env</c>, and rewriting
    /// every reason in the table to the letter <c>x</c>. Both are red — the
    /// sharing rule names the colliding entries in each case — but neither is
    /// red HERE, and a reason that is merely false rather than duplicated
    /// would pass all three. Prose has no third encoding to compare against.
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryRefusingCarrierForm_PutsItsReasonInTheReport()
    {
        var refusing = WorkflowCrashDumps.RecognizedCarriers
            .Where(entry => entry.Value.Action == WorkflowCrashDumps.CarrierAction.Refuse)
            .ToList();

        Assert.NotEmpty(refusing);

        foreach (var (form, disposition) in refusing)
        {
            var parts = form.Split(':', 2);
            var report = Report(CarrierProbe(parts[0], parts[1]));

            Assert.True(
                report.Contains(disposition.Reason, StringComparison.Ordinal),
                form + " refuses without saying why it refuses. Its report was:\n" + report);
            Assert.True(
                report.Contains(form + ": ", StringComparison.Ordinal),
                form + " refuses without naming the entry that decided it. Its report was:\n"
                    + report);
        }
    }

    /// <summary>
    /// How many refusing entries have their reason written down somewhere that
    /// is not the table, counted against a floor rather than described.
    /// </summary>
    /// <remarks>
    /// A fixture that spells the reason is the second encoding: the table can
    /// then be edited and the fixture disagrees. This reads the fixtures out of
    /// this file's own source, so removing one lowers the count and fails here
    /// rather than quietly returning the field to prose. The floor moves up
    /// when a fixture is added, never down without saying so.
    /// </remarks>
    [Fact]
    public void TheReasonsHeldByAnIndependentEncoding_AreCountedNotDescribed()
    {
        const int Floor = 11;

        var spelled = new Regex("Because\\(\\s*\"(?<form>[a-z:-]+)\"")
            .Matches(TestsSource())
            .Select(match => match.Groups["form"].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(form => form, StringComparer.Ordinal)
            .ToList();

        var refusing = WorkflowCrashDumps.RecognizedCarriers
            .Where(entry => entry.Value.Action == WorkflowCrashDumps.CarrierAction.Refuse)
            .Select(entry => entry.Key)
            .ToHashSet(StringComparer.Ordinal);

        var stale = spelled.Where(form => !refusing.Contains(form)).ToList();

        Assert.True(
            stale.Count == 0,
            "These fixtures spell a reason for a form that no longer refuses: "
                + string.Join(", ", stale));

        Assert.True(
            spelled.Count >= Floor,
            "Fewer refusing entries have their reason written outside the table than "
                + "before. A reason held only by the table is held by review.\n"
                + "floor: " + Floor + "\nheld: " + spelled.Count + " ("
                + string.Join(", ", spelled) + ")\nrefusing entries: " + refusing.Count);
    }

    /// <summary>
    /// Entries that give the same reason share the arm or the supplier that
    /// reason is about, so a reason copied from an entry with neither in common
    /// fails here.
    /// </summary>
    /// <remarks>
    /// A reason is about one of the two halves of a form — the operator this
    /// arm applies, or the place this supplier answers from — so repeating it
    /// across the other half is right and repeating it across both is a copy.
    /// This is weaker than pinning each wording, and deliberately: see the
    /// accepted limit on
    /// <see cref="EveryRefusingCarrierForm_PutsItsReasonInTheReport"/>.
    /// </remarks>
    [Fact]
    public void EntriesSharingAReason_ShareAnArmOrASupplier()
    {
        var loose = WorkflowCrashDumps.RecognizedCarriers
            .GroupBy(entry => entry.Value.Reason, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Where(group =>
                group.Select(entry => entry.Key.Split(':', 2)[0]).Distinct(StringComparer.Ordinal)
                    .Count() > 1
                && group.Select(entry => entry.Key.Split(':', 2)[1])
                    .Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(group => string.Join(" / ", group.Select(entry => entry.Key)) + ": " + group.Key)
            .ToList();

        Assert.True(
            loose.Count == 0,
            "These entries give one reason for forms that share neither an arm nor a "
                + "supplier, so at least one of them is a copy:\n" + string.Join("\n", loose));
    }

    /// <summary>
    /// A stripped expansion refuses every supplier but the runner's own names,
    /// where the operator can only shorten what the runner set and the
    /// committed <c>${GITHUB_REF_NAME#v}</c> depends on it.
    /// </summary>
    [Fact]
    public void TheStrippedArm_RefusesEverySupplierButTheRunnersOwn()
    {
        foreach (var supplier in SuppliersFor("stripped"))
        {
            Assert.Equal(
                supplier.Equals(WorkflowCrashDumps.Suppliers.Runner, StringComparison.Ordinal)
                    ? "Decline"
                    : "Refuse",
                Observed(CarrierProbe("stripped", supplier)));
        }
    }

    /// <summary>
    /// A supplier the reader cannot read refuses however the name is spelled.
    /// Nothing about the spelling makes an unreadable value readable.
    /// </summary>
    [Theory]
    [InlineData("env-unreadable")]
    [InlineData("scope-unreadable")]
    [InlineData("script-unreadable")]
    [InlineData("unanswered")]
    public void AnUnreadableSupplier_IsRefusedHoweverTheNameIsSpelled(string supplier)
    {
        foreach (var arm in (string[])["bare", "braced", "spliced", "stripped", "expression"])
        {
            if (!WorkflowCrashDumps.RecognizedCarriers.ContainsKey(arm + ":" + supplier))
            {
                continue;
            }

            Assert.Equal("Refuse", Observed(CarrierProbe(arm, supplier)));
        }
    }

    /// <summary>
    /// The plain arms read what a scope or an earlier binding spells, and
    /// decline what the runner sets. These are the three answers the rest of
    /// this class relies on, fixed independently of the table that records
    /// them.
    /// </summary>
    [Theory]
    [InlineData("env", "Read")]
    [InlineData("script-literal", "Read")]
    [InlineData("script-produced", "Decline")]
    [InlineData("runner", "Decline")]
    [InlineData("many-values-in-part", "Decline")]
    public void ThePlainArmsAnswerASupplierThisWay(string supplier, string expected)
    {
        Assert.Equal(expected, Observed(CarrierProbe("bare", supplier)));
        Assert.Equal(expected, Observed(CarrierProbe("braced", supplier)));
    }
}
