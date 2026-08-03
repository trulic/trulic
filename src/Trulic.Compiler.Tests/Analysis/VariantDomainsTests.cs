using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The variant-domain owner (#613): one answer to "does this variant name
/// exist / who owns it / what is its payload", keyed by symbol
/// (<see cref="VariantDomains.DomainOf(SymbolEntry?, SymbolTable)"/>) and by
/// name (<see cref="VariantDomains.BuildIndex(ModuleDecl, IReadOnlyList{ModuleDecl}?, System.Collections.Generic.IReadOnlyDictionary{string, ModuleDecl}?, bool)"/>).
/// The load-bearing property is EFFECTIVE variants: what the emitted C# type
/// really carries — declared variants, the extern-injected
/// <c>Unexpected</c>, and the <c>InvalidState</c> a transition rejection
/// injects — and nothing more, so both the "missing injected variant" and the
/// "falsely injected variant" failure modes are pinned.
/// </summary>
public class VariantDomainsTests
{
    private const string RejectionModule = """
        module Test.Domains

        error Rej {
          Nope
          Deep(Code: Integer)
        }

        error Quiet {
          Off
        }

        union Ev {
          Reset
          Bump
        }

        shape Doc {
          Level: Integer
          State: Ev

          transitions on State {
            Go() {
              Reset => Bump
                check Level > 0
                  rejects Rej.Nope
            }
          }
        }
        """;

    private static (ModuleDecl Module, SymbolTable Symbols) Load(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return (module, symbols);
    }

    private static List<string> Names(VariantDomain domain) =>
        domain.EffectiveVariants.Select(v => v.Name).ToList();

    // -----------------------------------------------------------------------
    // Symbol-keyed lookup
    // -----------------------------------------------------------------------

    [Fact]
    public void SymbolKeyed_Union_YieldsDeclaredVariantsOnly()
    {
        var (_, symbols) = Load(RejectionModule);
        var domain = VariantDomains.DomainOf(symbols.ResolveType("Ev"), symbols);

        Assert.NotNull(domain);
        Assert.False(domain!.IsError);
        Assert.Equal(["Reset", "Bump"], Names(domain));
    }

    [Fact]
    public void SymbolKeyed_TransitionRejectionError_GainsInvalidState()
    {
        var (_, symbols) = Load(RejectionModule);
        var domain = VariantDomains.DomainOf(
            symbols.ResolveType("Rej", includeErrorTypes: true), symbols);

        Assert.NotNull(domain);
        Assert.True(domain!.IsError);
        Assert.Equal(["Nope", "Deep", "InvalidState"], Names(domain));
        Assert.Empty(domain.PayloadOf("InvalidState")!);
        Assert.Equal(["Code"], domain.PayloadOf("Deep")!.Select(f => f.Name));
    }

    [Fact]
    public void SymbolKeyed_ErrorNotUsedAsRejection_DoesNotGainInvalidState()
    {
        // The differential guard: injection must be membership-driven, not
        // unconditional — an error no transition rejects keeps exactly its
        // declared variants, so a match naming InvalidState on it stays wrong.
        var (_, symbols) = Load(RejectionModule);
        var domain = VariantDomains.DomainOf(
            symbols.ResolveType("Quiet", includeErrorTypes: true), symbols);

        Assert.NotNull(domain);
        Assert.Equal(["Off"], Names(domain));
        Assert.False(domain!.Declares("InvalidState"));
        Assert.Null(domain.PayloadOf("InvalidState"));
    }

    [Fact]
    public void SymbolKeyed_ExternResultError_GainsUnexpectedWithPayload()
    {
        var (_, symbols) = Load("""
            module Test.Externs

            error IoError {
              Missing
            }

            extern Fetch(key: String): Result<String, IoError>
            """);
        var domain = VariantDomains.DomainOf(
            symbols.ResolveType("IoError", includeErrorTypes: true), symbols);

        Assert.NotNull(domain);
        Assert.Equal(["Missing", "Unexpected"], Names(domain));
        Assert.Equal(
            ["Extern", "ExceptionType", "Detail"],
            domain!.PayloadOf("Unexpected")!.Select(f => f.Name));
    }

    [Fact]
    public void SymbolKeyed_ExternFaultBuiltIn_YieldsUnexpected()
    {
        var (_, symbols) = Load("module Test.Fault\n\nextern Ping(x: Integer): Integer");
        var domain = VariantDomains.DomainOf(
            symbols.ResolveType("ExternFault", includeErrorTypes: true), symbols);

        Assert.NotNull(domain);
        Assert.True(domain!.IsError);
        Assert.Equal(["Unexpected"], Names(domain));
    }

    [Fact]
    public void SymbolKeyed_NonUnionEntryAndNull_YieldNull()
    {
        var (_, symbols) = Load(RejectionModule);
        Assert.Null(VariantDomains.DomainOf(symbols.ResolveType("Doc"), symbols));
        Assert.Null(VariantDomains.DomainOf(null, symbols));
    }

    // -----------------------------------------------------------------------
    // Name-keyed module index
    // -----------------------------------------------------------------------

    [Fact]
    public void Index_CoversUnionsAndErrors_WithEffectiveVariants()
    {
        var module = TrulicParser.Parse(RejectionModule);
        var index = VariantDomains.BuildIndex(module);

        Assert.Equal(["Reset", "Bump"], Names(index.DomainOf("Ev")!));
        Assert.Equal(["Nope", "Deep", "InvalidState"], Names(index.DomainOf("Rej")!));
        Assert.Equal(["Off"], Names(index.DomainOf("Quiet")!));
        Assert.Equal(["Unexpected"], Names(index.DomainOf("ExternFault")!));
        Assert.Null(index.DomainOf("Doc"));
        Assert.Null(index.DomainOf("Nowhere"));
    }

    [Fact]
    public void Index_InvalidStateInjection_IsQualifiedByDeclaringModule()
    {
        // Two modules declare an error named `Rej`; only Test.Domains' is a
        // transition rejection type. The unrelated module's own index must not
        // pick up the injection — a falsely injected variant is the inverse
        // bug of the missing one.
        var rejecting = TrulicParser.Parse(RejectionModule);
        var unrelated = TrulicParser.Parse("""
            module Test.Other

            error Rej {
              Nope
            }
            """);
        var all = new[] { rejecting, unrelated };

        var rejectingIndex = VariantDomains.BuildIndex(rejecting, all);
        var unrelatedIndex = VariantDomains.BuildIndex(unrelated, all);

        Assert.True(rejectingIndex.DomainOf("Rej")!.Declares("InvalidState"));
        Assert.False(unrelatedIndex.DomainOf("Rej")!.Declares("InvalidState"));
    }

    [Fact]
    public void Index_DirectImports_AreIncluded_AndSelectiveImportsFilter()
    {
        var shared = TrulicParser.Parse("""
            module Test.Shared

            union Picked {
              A
            }

            union Skipped {
              B
            }
            """);
        var selective = TrulicParser.Parse("""
            module Test.Selective

            import Test.Shared { Picked }
            """);
        var bare = TrulicParser.Parse("""
            module Test.Bare

            import Test.Shared
            """);
        var all = new[] { shared, selective, bare };

        var selectiveIndex = VariantDomains.BuildIndex(selective, all);
        Assert.NotNull(selectiveIndex.DomainOf("Picked"));
        Assert.Null(selectiveIndex.DomainOf("Skipped"));

        var bareIndex = VariantDomains.BuildIndex(bare, all);
        Assert.NotNull(bareIndex.DomainOf("Picked"));
        Assert.NotNull(bareIndex.DomainOf("Skipped"));
    }

    [Fact]
    public void Index_ImportsAreNotTransitive_AndOwnDeclarationShadowsImport()
    {
        var far = TrulicParser.Parse("""
            module Test.Far

            union FarUnion {
              F
            }
            """);
        var mid = TrulicParser.Parse("""
            module Test.Mid

            import Test.Far

            union Shared {
              FromMid
            }
            """);
        var near = TrulicParser.Parse("""
            module Test.Near

            import Test.Mid

            union Shared {
              FromNear
            }
            """);
        var all = new[] { far, mid, near };

        var index = VariantDomains.BuildIndex(near, all);
        // Not transitive: Far is visible to Mid, not to Near.
        Assert.Null(index.DomainOf("FarUnion"));
        // First-wins: the module's own declaration shadows the import's.
        Assert.Equal(["FromNear"], Names(index.DomainOf("Shared")!));
        // Both stay enumerable for consumers with their own collision policy.
        Assert.Equal(2, index.Domains.Count(d => d.Name == "Shared"));
    }

    // -----------------------------------------------------------------------
    // ResolveThroughAliases — one termination rule. Cycle detection is primary
    // and the destination reached by the last permitted hop IS inspected; the
    // depth cap is only a backstop. A cap that stopped one hop short returned
    // "no domain" for a chain whose length the emitter's own walk still
    // reported, so the subject got unwrapped while its patterns went
    // unqualified (#620 review).
    // -----------------------------------------------------------------------

    private static VariantDomain? WalkChain(
        string start, Dictionary<string, string> aliases, string unionName, out int hops)
    {
        var domain = new VariantDomain(unionName, IsError: false, []);
        // This fixture is single-scope on purpose: the chain lives in one
        // module, so every hop is handed back a null scope and the walk's
        // termination rules are exercised without the scope hand-off. The
        // declaring-scope behaviour has its own tests.
        return VariantDomains.ResolveThroughAliases<VariantDomain>(
            start,
            consumingModule: null,
            (name, _) => (
                string.Equals(name, unionName, StringComparison.Ordinal) ? domain : null,
                aliases.TryGetValue(name, out var next) ? TypeRef.Simple(next) : null,
                null),
            out hops);
    }

    /// <summary>A0 → A1 → … → A{length-1} → Union.</summary>
    private static Dictionary<string, string> Chain(int length)
    {
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < length; i++)
            aliases[$"A{i}"] = i == length - 1 ? "Union" : $"A{i + 1}";
        return aliases;
    }

    /// <summary>
    /// The lengths that matter, DERIVED from the cap rather than written out.
    /// Hardcoded boundary values are how this defect survived a round: the pins
    /// said 31/32/33 against a cap of 32, the cap moved to 1024, and every pin
    /// became a trivially-passing interior case while the boundary went
    /// uncovered. Deriving them means changing the constant can never again
    /// un-cover the boundary — only the two small fixed lengths are literals,
    /// and those are for readability.
    /// </summary>
    public static TheoryData<int> ResolvableChainLengths()
    {
        var data = new TheoryData<int>();
        data.Add(1);
        data.Add(2);
        data.Add(VariantDomains.AliasChainDepthCap - 1);
        data.Add(VariantDomains.AliasChainDepthCap);
        return data;
    }

    [Theory]
    [MemberData(nameof(ResolvableChainLengths))]
    public void ResolveThroughAliases_ReachesTheDestination_AtTheChainLengthBoundaries(int length)
    {
        var domain = WalkChain("A0", Chain(length), "Union", out var hops);

        Assert.NotNull(domain);
        Assert.Equal("Union", domain!.Name);
        // The hop count is what the emitter unwraps with, so it must equal the
        // chain length exactly — one `.Value` per alias.
        Assert.Equal(length, hops);
    }

    [Fact]
    public void ResolveThroughAliases_AtExactlyTheCap_StillInspectsTheDestination()
    {
        // The boundary, called out separately because it is the case that
        // regressed: bounding the VISITED SET counts the destination as a hop,
        // so a chain of exactly `cap` aliases exited one step early.
        var domain = WalkChain(
            "A0", Chain(VariantDomains.AliasChainDepthCap), "Union", out var hops);

        Assert.NotNull(domain);
        Assert.Equal(VariantDomains.AliasChainDepthCap, hops);
    }

    [Fact]
    public void ResolveThroughAliases_OneHopPastTheCap_Declines()
    {
        // The other side of the boundary: the cap must still bound something,
        // or the test above would pass for a walk with no bound at all.
        Assert.Null(WalkChain(
            "A0", Chain(VariantDomains.AliasChainDepthCap + 1), "Union", out _));
    }

    [Fact]
    public void ResolveThroughAliases_DirectHit_TakesNoHops()
    {
        Assert.NotNull(WalkChain("Union", new Dictionary<string, string>(), "Union", out var hops));
        Assert.Equal(0, hops);
    }

    [Fact]
    public void ResolveThroughAliases_CyclicChain_Terminates_AndResolvesNothing()
    {
        // A cyclic alias is a semantic error reported elsewhere; the walk must
        // end rather than hang, and must not claim a domain.
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["A"] = "B",
            ["B"] = "C",
            ["C"] = "A",
        };

        Assert.Null(WalkChain("A", aliases, "Union", out _));
    }

    [Fact]
    public void ResolveThroughAliases_ChainEndingInANonUnion_ResolvesNothing_ButReportsItsLength()
    {
        // The emitter's primitive-alias unwrap (#289) rides this same walk and
        // wants the length even though no domain resolves — which is exactly
        // why the two walks had to become one.
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["A"] = "B",
            ["B"] = "Integer",
        };

        Assert.Null(WalkChain("A", aliases, "Union", out var hops));
        Assert.Equal(2, hops);
    }
}
