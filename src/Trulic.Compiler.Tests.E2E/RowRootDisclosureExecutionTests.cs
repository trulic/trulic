using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>Executes the hand-kept context, route and payload core.</summary>
/// <remarks>
/// CoreCases is not derived from language declarations; an omitted context, route or payload receives no execution coverage here.
/// </remarks>
public sealed class RowRootDisclosureExecutionTests
{
    public static IEnumerable<object[]> CoreCases() => RowRootDisclosureFixture.Cases();

    [Theory]
    [MemberData(nameof(CoreCases))]
    public void EveryLegalCoreCell_CompilesAndExecutesItsRows(string context, string route, string payload, bool hidden)
    {
        var sources = RowRootDisclosureFixture.Sources(context, route, payload, hidden);
        Assert.Empty(SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).Diagnostics);
        var directory = Directory.CreateTempSubdirectory("trulic-root-owner-").FullName;
        try
        {
            for (var i = 0; i < sources.Length; i++) File.WriteAllText(Path.Combine(directory, $"M{i}.trulic"), sources[i]);
            var run = VerifyRunner.Run(directory);
            Assert.Empty(run.Diagnostics);
            var rows = run.Results.Where(r => r.Claim == ModuleVcClaim.None).ToList();
            Assert.Equal((route == "none" ? 2 : 3) + (context == "rejection" ? 1 : 0), rows.Count);
            Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
