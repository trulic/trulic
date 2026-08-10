using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// <c>UfcsRewriter.BuildSubstitutedScope</c> is the second spelling of
/// <c>BuildModuleLookup</c>'s first-wins rule — it exists so a caller that must
/// substitute a lowered or synthetic module into its own closure makes ONE pass
/// over the module set instead of two — and the two must answer identically.
/// <para>
/// Enforced by construction rather than by comment: every case below computes
/// the substituted scope, then runs the ORIGINAL builder over that same scope,
/// and demands the two lookups agree key-for-key and, on each key, by REFERENCE.
/// One side is the subject and the other is the owner, so neither derives its
/// expectation from the other's answer.
/// </para>
/// <para>
/// This matters beyond tidiness: the substituted scope is what proof and
/// conjecture claim keys are computed over (<c>ProofClaimKeys.Normalize</c>), so
/// a tie-break that drifted would re-key every cached claim — a whole corpus
/// reading as stale, with nothing failing to say why.
/// </para>
/// </summary>
public class ModuleLookupAgreementTests
{
    private static readonly SourceLocation Loc = new(1, 1);

    private static ModuleDecl Module(string name) => new(name, [], [], null, Loc, false);

    /// <summary>
    /// The scopes worth crossing: no duplicates, a duplicate BEFORE the
    /// substituted index, a duplicate AFTER it, the substituted module's own
    /// name duplicated on either side (the case where the stand-in either wins
    /// the key or is shadowed by an earlier twin), and a single-module set.
    /// </summary>
    public static TheoryData<string, string[], int> Scopes() => new()
    {
        { "no duplicates", ["A", "B", "C"], 1 },
        { "substituting the first", ["A", "B", "C"], 0 },
        { "substituting the last", ["A", "B", "C"], 2 },
        { "duplicate before the substituted index", ["A", "A", "B"], 2 },
        { "duplicate after the substituted index", ["A", "B", "B"], 0 },
        { "the substituted module's name repeated later", ["A", "B", "A"], 0 },
        { "the substituted module's name repeated earlier", ["A", "B", "A"], 2 },
        { "every module shares one name", ["A", "A", "A"], 1 },
        { "single module", ["A"], 0 },
    };

    [Theory]
    [MemberData(nameof(Scopes))]
    public void TheSubstitutedScopesLookup_IsTheOneBuildModuleLookupWouldBuild(
        string shape, string[] names, int index)
    {
        var modules = names.Select(Module).ToList();
        // A DISTINCT instance carrying the substituted module's name — the
        // stand-in a lowered or synthetic module is. Reference identity is what
        // separates it from the original at that index.
        var replacement = Module(names[index]);

        var (scope, lookup) = UfcsRewriter.BuildSubstitutedScope(modules, index, replacement);
        var expected = UfcsRewriter.BuildModuleLookup(scope);

        Assert.Equal(
            expected.Keys.OrderBy(k => k, StringComparer.Ordinal),
            lookup.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var key in expected.Keys)
        {
            Assert.True(ReferenceEquals(expected[key], lookup[key]),
                $"'{shape}': the one-pass lookup bound '{key}' to a different declaration than "
                + "BuildModuleLookup does over the same scope. The two spellings of first-wins "
                + "have drifted, and proof claim keys are computed over the result.");
        }
    }

    [Theory]
    [MemberData(nameof(Scopes))]
    public void TheScope_IsTheOriginalSetWithExactlyOneElementReplaced(
        string shape, string[] names, int index)
    {
        var modules = names.Select(Module).ToList();
        var replacement = Module(names[index]);

        var (scope, _) = UfcsRewriter.BuildSubstitutedScope(modules, index, replacement);

        Assert.Equal(modules.Count, scope.Count);
        for (var i = 0; i < scope.Count; i++)
        {
            var want = i == index ? replacement : modules[i];
            Assert.True(ReferenceEquals(want, scope[i]),
                $"'{shape}': position {i} of the substituted scope is not the declaration it must "
                + "be. Substitution is by INDEX — a record's structural equality would replace a "
                + "same-shaped module elsewhere, and a reference test would replace every "
                + "occurrence of an instance listed twice.");
        }
    }

    /// <summary>
    /// Anti-vacuity: the substitution is OBSERVABLE. Without this, both tests
    /// above would pass on a helper that ignored <c>replacement</c> entirely and
    /// returned the original set — the answer would still agree with
    /// <c>BuildModuleLookup</c> over the scope it returned.
    /// </summary>
    [Fact]
    public void TheReplacementIsUsed_NotTheModuleItStandsIn()
    {
        var modules = new List<ModuleDecl> { Module("A"), Module("B") };
        var replacement = Module("B");

        var (scope, lookup) = UfcsRewriter.BuildSubstitutedScope(modules, 1, replacement);

        Assert.True(ReferenceEquals(replacement, scope[1]));
        Assert.True(ReferenceEquals(replacement, lookup["B"]));
        Assert.False(ReferenceEquals(modules[1], scope[1]));
    }

    /// <summary>
    /// An earlier twin SHADOWS the stand-in, because first-wins is by position
    /// and the substitution does not move it. Stated as its own case so the rule
    /// is pinned in the direction that surprises: the module being rewritten is
    /// present in its own scope but is not necessarily what its name resolves
    /// to, exactly as it would not be under <c>BuildModuleLookup</c>.
    /// </summary>
    [Fact]
    public void AnEarlierTwinKeepsTheKey_TheStandInStillEntersTheScope()
    {
        var modules = new List<ModuleDecl> { Module("A"), Module("A") };
        var replacement = Module("A");

        var (scope, lookup) = UfcsRewriter.BuildSubstitutedScope(modules, 1, replacement);

        Assert.True(ReferenceEquals(modules[0], lookup["A"]));
        Assert.True(ReferenceEquals(replacement, scope[1]));
        Assert.True(ReferenceEquals(
            UfcsRewriter.BuildModuleLookup(scope)["A"], lookup["A"]));
    }
}
