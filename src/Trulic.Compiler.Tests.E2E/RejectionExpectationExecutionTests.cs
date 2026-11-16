using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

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
}
