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
/// really carries — declared variants and the extern-injected
/// <c>Unexpected</c> — and nothing more, so both the "missing injected
/// variant" and the "falsely injected variant" failure modes are pinned. A
/// transitions block injects nothing: its refusal lives in its own channel
/// (#744).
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
            Go {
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
    public void SymbolKeyed_TransitionRejectionError_KeepsItsDeclaredVariants()
    {
        var (_, symbols) = Load(RejectionModule);
        var domain = VariantDomains.DomainOf(
            symbols.ResolveType("Rej", includeErrorTypes: true), symbols);

        Assert.NotNull(domain);
        Assert.True(domain!.IsError);
        Assert.Equal(["Nope", "Deep"], Names(domain));
        Assert.Equal(["Code"], domain.PayloadOf("Deep")!.Select(f => f.Name));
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

    // An extern's Result error gives Unexpected to the ONE error it resolves
    // to from the extern's module, not to every error that shares its name
    // (#1014). App declares its own Oops and imports neither Ext nor Lib.
    private const string SharedNameLib = """
        module Test.SharedLib

        error Oops {
          Gone
        }
        """;

    private const string SharedNameExt = """
        extern module Test.SharedExt

        import Test.SharedLib

        public extern Fetch(key: String): Result<String, Oops>
          because "a test double"
        """;

    private const string SharedNameApp = """
        module Test.SharedApp

        error Oops {
          Bad
        }
        """;

    [Fact]
    public void AnExternsResultError_InjectsUnexpected_IntoTheErrorItResolvesTo_Only()
    {
        List<ModuleDecl> modules =
            [TrulicParser.Parse(SharedNameLib), TrulicParser.Parse(SharedNameExt), TrulicParser.Parse(SharedNameApp)];

        var injected = ExternContracts.InjectedErrors(modules);

        Assert.Equal([("Test.SharedLib", "Oops")], injected);
        Assert.Equal(["Gone", "Unexpected"], Names(VariantDomains.BuildIndex(modules[0], modules).Domains
            .Single(d => d.Name == "Oops")));
        Assert.Equal(["Bad"], Names(VariantDomains.BuildIndex(modules[2], modules).Domains
            .Single(d => d.Name == "Oops")));
    }

    // Client imports Errors and Middle; only Middle imports Ext, whose extern
    // gives Errors.E its Unexpected case. Every module sees that one effective
    // E, whatever order the build lists the modules in.
    private static readonly string[] InjectionOrderModules =
    [
        """
        module Test.OrderClient

        import Test.OrderErrors
        import Test.OrderMiddle

        """,
        """
        module Test.OrderErrors

        error E {
          Bad
        }
        """,
        """
        module Test.OrderMiddle

        import Test.OrderExt
        """,
        """
        extern module Test.OrderExt

        import Test.OrderErrors

        public extern Get(n: Integer): Result<Integer, E>
          because "a test double"
        """,
    ];

    [Theory]
    [InlineData(new[] { 0, 1, 2, 3 })]
    [InlineData(new[] { 0, 3, 2, 1 })]
    [InlineData(new[] { 0, 2, 3, 1 })]
    public void ASymbolTable_SeesTheUnexpectedAnExternInjects_InEveryModuleOrder(int[] order)
    {
        // Client comes first, so the result's table is Client's.
        var modules = order.Select(i => TrulicParser.Parse(InjectionOrderModules[i])).ToList();

        var symbols = SemanticAnalyzer.Analyze(modules).SymbolTable;
        var domain = VariantDomains.DomainOf(symbols.ResolveType("E", includeErrorTypes: true), symbols);

        Assert.Equal(["Bad", "Unexpected"], Names(domain!));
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
        Assert.Equal(["Nope", "Deep"], Names(index.DomainOf("Rej")!));
        Assert.Equal(["Off"], Names(index.DomainOf("Quiet")!));
        Assert.Equal(["Unexpected"], Names(index.DomainOf("ExternFault")!));
        Assert.Null(index.DomainOf("Doc"));
        Assert.Null(index.DomainOf("Nowhere"));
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
    // ResolveThroughAliases — ONE termination rule, and it is cycle detection.
    // There is no depth cap: every iteration either returns or adds a new
    // (name, scope) pair drawn from finitely many declarations, so the walk
    // halts on every input, and an acyclic chain resolves at any length.
    //
    // A cap did sit here once, and removing it (#592 rounds 19-20) is what
    // these tests exist to hold. Stopping one hop short returned "no domain"
    // for a chain whose length the emitter's own walk still reported, so the
    // subject got unwrapped while its patterns went unqualified — analysis
    // clean, emitted C# failing with CS0103.
    // -----------------------------------------------------------------------

    private static VariantDomain? WalkChain(
        string start, Dictionary<string, string> aliases, string unionName, out int hops)
    {
        var domain = new VariantDomain(unionName, IsError: false, []);
        // This fixture is single-scope on purpose: the chain lives in one
        // module, so no hop ever leaves home and the walk's termination rules
        // are exercised without the scope hand-off. Passing a null foreign step
        // is the point — a single-scope consumer says so, and the walk would
        // decline rather than re-resolve here if a hop did leave. The
        // declaring-scope behaviour has its own tests.
        return VariantDomains.ResolveThroughAliases<VariantDomain>(
            start,
            consumingModule: null,
            stepAtHome: name => (
                string.Equals(name, unionName, StringComparison.Ordinal) ? domain : null,
                aliases.TryGetValue(name, out var next) ? TypeRef.Simple(next) : null,
                null),
            stepInDeclaringModule: null,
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
    /// There is no cap, so there is no boundary to derive lengths
    /// from - the walk terminates by CYCLE DETECTION and resolves an acyclic
    /// chain of any length. These lengths therefore sample rather than bracket:
    /// two small ones for readability, and two large ones.
    /// <para>
    /// A capped walk truncates an acyclic chain past the cap silently -
    /// analysis clean, emitted C# failing with CS0103. Boundary
    /// tests that derive their lengths from the constant follow it out of
    /// relevance rather than catching that; these assert the property
    /// that actually matters, which is that length does not change the answer.
    /// </para>
    /// </summary>
    public static TheoryData<int> ResolvableChainLengths() => new() { 1, 2, 33, 64 };

    [Theory]
    [MemberData(nameof(ResolvableChainLengths))]
    public void ResolveThroughAliases_ReachesTheDestination_AtAnyChainLength(int length)
    {
        var domain = WalkChain("A0", Chain(length), "Union", out var hops);

        Assert.NotNull(domain);
        Assert.Equal("Union", domain!.Name);
        // The hop count is what the emitter unwraps with, so it must equal the
        // chain length exactly - one `.Value` per alias. A truncating walk
        // reports fewer and the emitted subject keeps an alias wrapper.
        Assert.Equal(length, hops);
    }

    [Fact]
    public void ResolveThroughAliases_TerminatesOnACycle_WithoutADepthBound()
    {
        // Termination is cycle detection, and this is the whole of it: every
        // iteration either returns or adds a new (name, scope) pair to a set
        // drawn from finitely many declarations. Removing the cap therefore
        // cannot hang - if this test ever does, the claim in the walk's doc
        // comment is false and the cap has to come back as a REFUSAL rather
        // than a silent truncation.
        var cyclic = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["A"] = "B",
            ["B"] = "C",
            ["C"] = "A",
        };

        Assert.Null(WalkChain("A", cyclic, "Union", out _));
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

    /// <summary>
    /// #638 rounds 29-31 (added twice, dropped twice). A malformed declaration can carry a base whose name
    /// is null or empty — the parser recovers rather than dropping it, and this
    /// walk runs over every module the analyzer reaches, including ones already
    /// holding errors. It names nothing to continue into, so the walk ends,
    /// AND IT NEVER ASKS. The second half is the one that matters: every
    /// consumer keys its scope by name, and a <c>Dictionary</c> THROWS on a
    /// null key rather than missing, so a null handed on is an
    /// <c>ArgumentNullException</c> out of whichever consumer the walk was
    /// serving. The rule sat in <c>UfcsRewriter</c>'s step for one round and
    /// was dropped from that same method in the next; here it is unconditional,
    /// because this loop is the one place that decides what the next hop is
    /// CALLED.
    /// <para>
    /// The hop still counts. It was written, and the emitted <c>.Value</c>
    /// unwrap depth is a fact about the source, not about whether the base
    /// resolved.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ResolveThroughAliases_AMalformedBaseName_EndsTheWalk_WithoutAskingAnyLookup(string? malformed)
    {
        var asked = new List<string?>();

        var resolved = VariantDomains.ResolveThroughAliases<VariantDomain>(
            "A",
            consumingModule: null,
            stepAtHome: name =>
            {
                asked.Add(name);
                return (null,
                    string.Equals(name, "A", StringComparison.Ordinal)
                        ? TypeRef.Simple(malformed!)
                        : null,
                    null);
            },
            stepInDeclaringModule: null,
            out var hops);

        Assert.Null(resolved);
        Assert.Equal(1, hops);
        // The whole point: the malformed name never reaches a lookup. A guard
        // that merely made ONE consumer tolerate it would pass every assertion
        // above and fail this one.
        Assert.Equal(["A"], asked);
    }

    /// <summary>
    /// …and the same malformed declaration through the WHOLE analysis pipeline.
    /// The unit test above pins one walk; this asks the question of every
    /// analyzer at once, and asking it found three crashes that have nothing to
    /// do with aliases — <c>BoundaryParserTypeAnalyzer.FindUnsupported</c>,
    /// <c>SymbolTable.ResolveType</c> and <c>IntegerRangeAnalyzer.ShortName</c>
    /// each keyed a lookup by a name it never checked. They are the same defect
    /// as the alias one and are reached BEFORE it, which is why a fixture
    /// aimed only at the walk would report the walk clean and the
    /// pipeline still crashing.
    /// <para>
    /// The order matters to what this can prove: <c>UfcsRewriter</c>'s alias
    /// index runs first, so removing the owner-side guard fails here with a
    /// stack through that consumer. It does not demonstrate anything about the
    /// walk's other four.
    /// </para>
    /// <para>
    /// Built by <c>with</c> on a parsed alias, so the fixture never depends on
    /// an AST record's constructor shape.
    /// </para>
    /// </summary>
    [Fact]
    public void Analysis_OfAMalformedAliasBaseName_DoesNotThrow()
    {
        var parsed = TrulicParser.Parse("""
            module T

            union Status {
              Draft
              Active
            }

            type Alias: Status

            shape S {
                F: Alias
            }

            pure Classify(s: S): Integer {
                return match s.F {
                    Draft => 1
                    Active => 2
                };
            }
            """);
        var alias = parsed.Declarations.OfType<TypeAliasDecl>().Single();
        var malformed = alias with { BaseType = alias.BaseType with { Name = null! } };
        var module = parsed with
        {
            Declarations = parsed.Declarations.Select(d => ReferenceEquals(d, alias) ? malformed : d).ToList(),
        };

        // The claim is only "does not throw": a module in this state is already
        // broken and the diagnostics it produces are not a contract.
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.NotNull(result);
    }

    /// <summary>
    /// The scope is not a parameter a consumer may
    /// discard: a hop that has LEFT the consuming module is routed to the
    /// foreign lookup, and a consumer that has none stops there. Asserted by
    /// giving the home lookup an answer the walk must NOT use — if the owner
    /// ever falls back to it, the destination resolves and this fails.
    /// </summary>
    [Fact]
    public void ResolveThroughAliases_WithNoForeignLookup_DeclinesAtTheModuleBoundary()
    {
        var domain = new VariantDomain("Union", IsError: false, []);
        var homeCalls = new List<string>();

        var resolved = VariantDomains.ResolveThroughAliases<VariantDomain>(
            "A",
            consumingModule: "Consumer",
            stepAtHome: name =>
            {
                homeCalls.Add(name);
                // Home would happily answer BOTH names. Only the first may be asked.
                return name switch
                {
                    "A" => (null, TypeRef.Simple("B"), "Dependency"),
                    _ => (domain, null, null),
                };
            },
            stepInDeclaringModule: null,
            out var hops);

        Assert.Null(resolved);
        Assert.Equal(["A"], homeCalls);
        Assert.Equal(1, hops);
    }

    /// <summary>The other direction, so the test above is not satisfied by a
    /// walk that declines on everything: with a foreign lookup supplied, the
    /// same chain resolves — and the foreign name is asked of the DECLARING
    /// module, not of home.</summary>
    [Fact]
    public void ResolveThroughAliases_WithAForeignLookup_ContinuesInTheDeclaringModule()
    {
        var domain = new VariantDomain("Union", IsError: false, []);
        var foreignCalls = new List<(string Name, string Module)>();

        var resolved = VariantDomains.ResolveThroughAliases<VariantDomain>(
            "A",
            consumingModule: "Consumer",
            stepAtHome: name => name == "A"
                ? (null, TypeRef.Simple("B"), "Dependency")
                : (null, null, null),
            stepInDeclaringModule: (name, module) =>
            {
                foreignCalls.Add((name, module));
                return (domain, null, null);
            },
            out var hops);

        Assert.Same(domain, resolved);
        Assert.Equal([("B", "Dependency")], foreignCalls);
        Assert.Equal(1, hops);
    }

    /// <summary>An alias declared in the CONSUMING module is not foreign: the
    /// walk canonicalises it back to home, so a single-scope consumer keeps
    /// working with no foreign lookup at all.</summary>
    [Fact]
    public void ResolveThroughAliases_AHopThatStaysHome_UsesTheHomeLookup()
    {
        var domain = new VariantDomain("Union", IsError: false, []);
        var homeCalls = new List<string>();

        var resolved = VariantDomains.ResolveThroughAliases<VariantDomain>(
            "A",
            consumingModule: "Consumer",
            stepAtHome: name =>
            {
                homeCalls.Add(name);
                return name == "A" ? (null, TypeRef.Simple("B"), "Consumer") : (domain, null, null);
            },
            stepInDeclaringModule: null,
            out var hops);

        Assert.Same(domain, resolved);
        Assert.Equal(["A", "B"], homeCalls);
        Assert.Equal(1, hops);
    }

    /// <summary>
    /// The built-in error unions are part of every domain index, in both
    /// overloads, after the declared ones: a reader of the index sees the
    /// population the language has. A declaration of the same type name keeps
    /// the name, so the built-in is not added beside it.
    /// </summary>
    [Fact]
    public void EveryIndex_HoldsTheBuiltInErrors_UnlessADeclarationTakesTheName()
    {
        var plain = TrulicParser.Parse("module Test.Plain\n\nerror E {\n  Zero\n}\n");
        foreach (var index in new[] { VariantDomains.BuildIndex(plain, [plain]), VariantDomains.BuildIndex([plain], plain) })
            foreach (var builtIn in VariantDomains.BuiltInErrorDomains)
                Assert.Same(builtIn, Assert.Single(index.Domains, d => d.Name == builtIn.Name));

        var shadowing = TrulicParser.Parse("module Test.Shadow\n\nerror DaylightSavingFault {\n  Mine\n}\n");
        foreach (var index in new[] { VariantDomains.BuildIndex(shadowing, [shadowing]), VariantDomains.BuildIndex([shadowing], shadowing) })
        {
            var only = Assert.Single(index.Domains, d => d.Name == "DaylightSavingFault");
            Assert.Equal("Test.Shadow", only.DeclaringModule);
        }
    }

    /// <summary>
    /// A bare rejection head reaches the binder whatever names the visible
    /// domains hold: the bare-variant gate admits a module whose only bare
    /// spelling is a rejection head, of a built-in error or of a name no
    /// domain declares, at a check and at a <c>reject</c>. Before, a module
    /// whose only candidate was a built-in error's member skipped the binder,
    /// and the host met the bare name (D-R17).
    /// </summary>
    [Theory]
    [InlineData("rejects DaylightSavingFault\n  check a >= 0 rejects SkippedByDaylightSaving", "{ return a; }")]
    [InlineData("rejects DaylightSavingFault", "{\n  if (a < 0) {\n    reject SkippedByDaylightSaving;\n  }\n  return a;\n}")]
    [InlineData("rejects E\n  check a >= 0 rejects Nowhere", "{ return a; }")]
    public void TheBareVariantGate_AdmitsEveryBareRejectionHead(string clause, string body)
    {
        var module = TrulicParser.Parse(
            $"module Test.Gate\n\nerror E {{\n  Zero\n}}\n\npure F(a: Integer): Integer\n  {clause}\n{body}\n");
        Assert.True(TypeChecker.HasBareVariantCandidate(module, [module], null));
    }
}
