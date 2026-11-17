using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>Executes hand-kept form cases and a positional/literal/unhidden owner core.</summary>
/// <remarks>
/// Forms and OwnerCells are not derived from language declarations; an omitted form, host or route receives no execution coverage here.
/// The population tests pin these selected sets; the rest of the 792-cell analysis/model cross is not emitted here.
/// </remarks>
public class RejectionExpectationExecutionTests
{
    public static IEnumerable<object[]> Forms() => RowRootDisclosureFixture.RejectionCases();

    [Fact]
    public void Population_CrossesFormsAndPayloadContext() => Assert.Equal(132, Forms().Count());

    [Theory]
    [MemberData(nameof(Forms))]
    public void EveryForm_EmitsAndExecutesItsActualRows(string route, bool qualified, string form, bool distinctSlot, string payload, bool hidden)
    {
        var sources = RowRootDisclosureFixture.RejectionSources(route, qualified, form, distinctSlot, payload, hidden);
        Assert.Empty(SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).Diagnostics);
        var directory = Directory.CreateTempSubdirectory("trulic-rejection-owner-").FullName;
        try
        {
            for (var i = 0; i < sources.Length; i++) File.WriteAllText(Path.Combine(directory, $"M{i}.trulic"), sources[i]);
            var run = VerifyRunner.Run(directory);
            Assert.Empty(run.Diagnostics);
            var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
            Assert.Equal((route == "absent" ? 2 : 3) + (payload == "direct" ? 0 : 1), rows.Count);
            Assert.Equal(rows.Count, rows.Select(r => (r.TargetFunction, r.EntryName)).Distinct().Count());
            Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
    public static IEnumerable<object[]> OwnerCells()
    {
        foreach (var cell in RowRootDisclosureFixture.OwnerCases().Where(c => (string)c[4] == "positional" && (string)c[5] == "literal" && !(bool)c[6]))
        {
            yield return cell;
            if ((string)cell[0] == "function") yield return ["fact", .. cell.Skip(1)];
        }
    }

    [Fact]
    public void OwnerExecutionPopulation_IsTheCompleteIndependentCore() => Assert.Equal(90, OwnerCells().Count());

    [Theory]
    [MemberData(nameof(OwnerCells))]
    public void EachOwner_ExecutesSuccessAndRejection(string host, string route, bool qualified, string discriminator, string form, string payload, bool hidden)
    {
        var sources = RowRootDisclosureFixture.OwnerSources(host, route, qualified, discriminator, form, payload, hidden);
        Assert.Empty(SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).Diagnostics);
        var directory = Directory.CreateTempSubdirectory("trulic-form-owner-").FullName;
        try
        {
            for (var i = 0; i < sources.Length; i++) File.WriteAllText(Path.Combine(directory, $"M{i}.trulic"), sources[i]);
            var run = VerifyRunner.Run(directory);
            Assert.Empty(run.Diagnostics);
            var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
            Assert.Equal(route == "absent" ? 2 : 3, rows.Count);
            Assert.Equal(rows.Count, rows.Select(r => (r.TargetFunction, r.EntryName)).Distinct().Count());
            Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
