using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #612: a variant of one union used as a VALUE where another union's type is
/// required — a <c>with</c>-update field, a <c>return</c>, a construction
/// field, a call argument against a union-typed parameter, a variant payload
/// field. TRULIC2099 reports it as one located compile-time error naming the
/// variant, its owning union, and the required union, instead of a raw Roslyn
/// CS0029/CS1503 over generated C#.
/// </summary>
public class ForeignVariantValueTests
{
    /// <summary>Runs the checker directly over the PARSED (un-rewritten) AST.</summary>
    private static List<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return new TypeChecker(symbols).Check(module).ToList();
    }

    private static List<Diagnostic> Foreign(string source) =>
        Analyze(source).Where(d => d.Code == DiagnosticCodes.ForeignUnionVariantValue).ToList();

    /// <summary>
    /// Runs the full semantic pipeline, so the checker sees the REWRITTEN AST.
    /// Both forms must diagnose identically.
    /// </summary>
    private static List<Diagnostic> ForeignViaSemanticAnalyzer(string source)
    {
        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        return result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.ForeignUnionVariantValue)
            .ToList();
    }

    private const string Preamble = """
        module Test.ForeignValue
        union Other {
          Draft
          Active
          Nix
        }
        union Status {
          Draft
          Active
        }
        shape Doc {
          S: Status
        }
        """;

    // -----------------------------------------------------------------------
    // The issue repro: `with`-update and `return`
    // -----------------------------------------------------------------------

    [Fact]
    public void ReturnPosition_ForeignVariant_ProducesDiagnostic_NamingAllThreeSymbols()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              return Other.Draft;
            }
            """));

        Assert.Equal("TRULIC2099", diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        // The variant, the union it really belongs to, and the required union.
        Assert.Contains("'Draft'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Other'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Status'", diag.Message, StringComparison.Ordinal);
        // …plus the position, so the site is findable.
        Assert.Contains("'Make'", diag.Message, StringComparison.Ordinal);
        // Located at the offending value, not the statement head.
        Assert.Equal(15, diag.Location.Line);
        Assert.Equal(10, diag.Location.Column);
    }

    [Fact]
    public void ReturnMessage_IsPinnedWhole()
    {
        // The message is the check's whole output surface: pin every character.
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              return Other.Draft;
            }
            """));
        Assert.Equal(
            "Value 'Draft' is a variant of 'Other', not of 'Status' — the declared union of the return "
            + "type of function 'Make'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
    }

    [Fact]
    public void WithUpdateMessage_IsPinnedWhole()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            pure Bump(d: Doc): Doc {
              return d with { S: Other.Active };
            }
            """));
        Assert.Equal(
            "Value 'Active' is a variant of 'Other', not of 'Status' — the declared union of field 'S' "
            + "of 'Doc'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
        Assert.Equal(15, diag.Location.Line);
        Assert.True(diag.Location.Column > 0, "column must be populated");
    }

    [Fact]
    public void ConstructField_ForeignVariant_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(flag: Boolean): Doc {
              return Doc { S: Other.Active };
            }
            """));
        Assert.Equal(
            "Value 'Active' is a variant of 'Other', not of 'Status' — the declared union of field 'S' "
            + "of 'Doc'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
    }

    [Fact]
    public void CallArgument_AgainstUnionTypedParameter_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            pure Weight(s: Status): Integer {
              return 1;
            }
            pure Use(flag: Boolean): Integer {
              return Weight(Other.Nix);
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of parameter 's' "
            + "of function 'Weight'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(18, diag.Location.Line);
    }

    [Fact]
    public void PositionalPayloadField_ForeignVariant_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            union Wrap {
              Boxed(Inner: Status)
            }
            pure Make(flag: Boolean): Wrap {
              return Wrap.Boxed(Other.Nix);
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of payload field "
            + "'Inner' of variant 'Wrap.Boxed'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
    }

    [Fact]
    public void NamedRecordPayloadField_ForeignVariant_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            union Wrap {
              Boxed(Inner: Status)
            }
            pure Make(flag: Boolean): Wrap {
              return Wrap.Boxed { Inner: Other.Active };
            }
            """));
        Assert.Equal(
            "Value 'Active' is a variant of 'Other', not of 'Status' — the declared union of payload field "
            + "'Inner' of variant 'Wrap.Boxed'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
    }

    [Fact]
    public void ErrorUnionVariant_InPlainUnionPosition_IsTheSameRefusal()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            error Rej {
              Nope
            }
            pure Make(flag: Boolean): Status {
              return Rej.Nope;
            }
            """));
        Assert.Equal(
            "Value 'Nope' is a variant of 'Rej', not of 'Status' — the declared union of the return "
            + "type of function 'Make'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
    }

    [Fact]
    public void EveryOffendingSite_IsReported_NotJustTheFirst()
    {
        // The full #612 probe shape: a `with` update AND a `return`, plus a
        // construction field — one diagnostic per bad site, exact counts.
        var diags = Foreign(Preamble + """

            pure Bump(d: Doc): Doc {
              return d with { S: Other.Active };
            }
            pure Make(flag: Boolean): Status {
              return Other.Draft;
            }
            pure Build(flag: Boolean): Doc {
              return Doc { S: Other.Nix };
            }
            """);

        Assert.Equal(3, diags.Count);
        Assert.Equal([15, 18, 21], diags.Select(d => d.Location.Line).OrderBy(l => l).ToList());
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.ForeignUnionVariantValue, d.Code));
        Assert.All(diags, d => Assert.True(d.Location.Column > 0, "column must be populated"));
    }

    [Fact]
    public void SurfacedBySemanticAnalyzer_OverRewrittenAst()
    {
        var diags = ForeignViaSemanticAnalyzer(Preamble + """

            pure Bump(d: Doc): Doc {
              return d with { S: Other.Active };
            }
            pure Make(flag: Boolean): Status {
              return Other.Draft;
            }
            """);
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Equal([15, 18], diags.Select(d => d.Location.Line).OrderBy(l => l).ToList());
    }

    // -----------------------------------------------------------------------
    // Non-overridable severity (band 2 by numeric range)
    // -----------------------------------------------------------------------

    [Fact]
    public void ForeignUnionVariantValue_IsNonOverridable()
    {
        // Band membership is by numeric RANGE, not an explicit code list: only
        // the four deliberately-overridable band-2 codes are named in the
        // dogfooded ConfigSeverityPolicy, and everything else in band 2 falls
        // through its `(2, _) => false` row. Pinned through the policy function
        // itself because a renumber is exactly the edit that can silently move
        // a code out of its band — and a severity knob here would ship
        // uncompilable host code.
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(
                2, DiagnosticCodes.ForeignUnionVariantValue));

        // The band the code actually sits in, so the two cannot drift apart.
        Assert.StartsWith("TRULIC2", DiagnosticCodes.ForeignUnionVariantValue, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // Silence: same-union values in every position
    // -----------------------------------------------------------------------

    [Fact]
    public void SameUnionValues_InEveryPosition_StaySilent()
    {
        Assert.Empty(Foreign(Preamble + """

            union Wrap {
              Boxed(Inner: Status)
            }
            pure Weight(s: Status): Integer {
              return 1;
            }
            pure Bump(d: Doc): Doc {
              return d with { S: Status.Active };
            }
            pure Make(flag: Boolean): Status {
              return Status.Draft;
            }
            pure Build(flag: Boolean): Doc {
              return Doc { S: Status.Active };
            }
            pure Use(flag: Boolean): Integer {
              return Weight(Status.Draft);
            }
            pure Box(flag: Boolean): Wrap {
              return Wrap.Boxed(Status.Draft);
            }
            pure BoxNamed(flag: Boolean): Wrap {
              return Wrap.Boxed { Inner: Status.Active };
            }
            """));
    }

    [Fact]
    public void ErrorUnionVariant_InItsOwnErrorPosition_StaysSilent()
    {
        // A reject payload names the declared error union's own variant — the
        // payload-field walk over the reject's construction must stay silent.
        Assert.Empty(Foreign("""
            module Test.ForeignValue
            error Rej {
              Deep(Code: Integer)
            }
            pure Guarded(n: Integer): Integer
              rejects Rej
            {
              if (n == 0) {
                reject Rej.Deep(7);
              }
              return n;
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Indexed with-paths and constructed with-bases
    // -----------------------------------------------------------------------

    private const string IndexedPreamble = """
        module Test.ForeignValue
        union Other {
          Draft
          Active
          Nix
        }
        union Status {
          Draft
          Active
        }
        shape Inner {
          S: Status
        }
        shape Box {
          Items: List<Status>
          Inners: List<Inner>
          ByName: Map<String, Status>
        }
        """;

    [Fact]
    public void IndexedWithPath_ListElement_ForeignVariant_IsDiagnosed()
    {
        // `Items[0]: …` lowers to `.SetItem(0, …)`, so the value answers to
        // the LIST's element type.
        var diag = Assert.Single(Foreign(IndexedPreamble + """

            pure Set(b: Box): Box {
              return b with { Items[0]: Other.Nix };
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of the element "
            + "type of field 'Items' of 'Box'. The value can never be a 'Status'; "
            + "use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(20, diag.Location.Line);
        Assert.True(diag.Location.Column > 0, "column must be populated");
    }

    [Fact]
    public void IndexedWithPath_NestedFieldThroughAnIndex_IsDiagnosed()
    {
        // `Inners[0].S: …` steps into the element type and then into ITS
        // field — the emitter's UpdateItem-with-lambda lowering.
        var diag = Assert.Single(Foreign(IndexedPreamble + """

            pure Set(b: Box): Box {
              return b with { Inners[0].S: Other.Nix };
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of field 'S' "
            + "of 'Box'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(20, diag.Location.Line);
    }

    [Fact]
    public void IndexedWithPath_MapValue_ForeignVariant_IsDiagnosed()
    {
        // A map index yields the VALUE type. The legal write and its runtime
        // semantics are covered by
        // CodeGenExecutionTests.IndexedUpdates_PreserveAliasContainersKeysValuesAndIntermediateRecords.
        var diag = Assert.Single(Foreign(IndexedPreamble + """

            pure Set(b: Box): Box {
              return b with { ByName["k"]: Other.Nix };
            }
            """));
        Assert.Contains("the element type of field 'ByName' of 'Box'", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IndexedWithPath_SameUnion_StaysSilent()
    {
        Assert.Empty(Foreign(IndexedPreamble + """

            pure Set(b: Box): Box {
              return b with { Items[0]: Status.Draft };
            }
            pure SetNested(b: Box): Box {
              return b with { Inners[0].S: Status.Active };
            }
            """));
    }

    [Fact]
    public void ConstructedWithBase_ForeignVariant_IsDiagnosed()
    {
        // `Doc { … } with { … }` — the base is a CONSTRUCTION. The binder now
        // types it (a construction denotes the type the author wrote), so the
        // update's fields are checked instead of the whole update declining.
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(flag: Boolean): Doc {
              return Doc { S: Status.Draft } with { S: Other.Active };
            }
            """));
        Assert.Equal(
            "Value 'Active' is a variant of 'Other', not of 'Status' — the declared union of field 'S' "
            + "of 'Doc'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
        Assert.Equal(15, diag.Location.Line);
    }

    [Fact]
    public void ConstructedWithBase_SameUnion_StaysSilent()
    {
        Assert.Empty(Foreign(Preamble + """

            pure Make(flag: Boolean): Doc {
              return Doc { S: Status.Draft } with { S: Status.Active };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Selective imports and generic instantiation
    // -----------------------------------------------------------------------

    private const string LibModule = """
        module Test.Lib
        union Status {
          Draft
          Active
        }
        pure Take(s: Status): Integer {
          return 1;
        }
        """;

    private static List<Diagnostic> ForeignAcrossModules(string consumerSource)
    {
        var modules = new[] { TrulicParser.Parse(LibModule), TrulicParser.Parse(consumerSource) };
        return SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.ForeignUnionVariantValue)
            .ToList();
    }

    [Fact]
    public void ParameterTypeBehindASelectiveImport_IsResolved_AndDiagnosed()
    {
        // `import Test.Lib { Take }` selects the function but NOT `Status`, so
        // the consumer's symbol table cannot turn the declared parameter type
        // into a domain — while the emitted call is still typed by it. The
        // declared dependency type now resolves through the analysis set.
        var diag = Assert.Single(ForeignAcrossModules("""
            module Test.Consumer
            import Test.Lib { Take }
            union Other {
              Nix
            }
            pure Use(flag: Boolean): Integer {
              return Take(Other.Nix);
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of parameter 's' "
            + "of function 'Take'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(7, diag.Location.Line);
    }

    [Fact]
    public void SelectiveImport_SameUnion_StaysSilent()
    {
        Assert.Empty(ForeignAcrossModules("""
            module Test.Consumer
            import Test.Lib { Take, Status }
            pure Use(flag: Boolean): Integer {
              return Take(Status.Draft);
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Resolution happens in the DECLARING module.
    // A dependency's declared type name means whatever ITS import closure says
    // it means. Resolving such a name through a global, name-only index over
    // the analysis set lets a same-named declaration in any unrelated module
    // make it undecidable — and the rule goes quiet on a program that still
    // cannot build. Keeping the callee's declaring module removes the
    // question instead of answering it.
    // -----------------------------------------------------------------------

    private const string CompetingModule = """
        module Test.Other
        union Status {
          Zip
        }
        """;

    [Fact]
    public void CompetingDeclarationElsewhere_ResolvesInTheCalleesModule_AndDiagnoses()
    {
        // `Test.Other` declares an unrelated union also named `Status` and is
        // imported by nobody. The callee's parameter is `Test.Lib.Status` and
        // nothing else — the competitor is not a candidate at all.
        var modules = new[]
        {
            TrulicParser.Parse(LibModule),
            TrulicParser.Parse(CompetingModule),
            TrulicParser.Parse("""
                module Test.Consumer
                import Test.Lib { Take }
                union Other {
                  Nix
                }
                pure Use(flag: Boolean): Integer {
                  return Take(Other.Nix);
                }
                """),
        };
        var diag = Assert.Single(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of parameter 's' "
            + "of function 'Take'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(7, diag.Location.Line);
    }

    [Fact]
    public void CompetingDeclarationElsewhere_SameUnion_StaysSilent()
    {
        var modules = new[]
        {
            TrulicParser.Parse(LibModule),
            TrulicParser.Parse(CompetingModule),
            TrulicParser.Parse("""
                module Test.Consumer
                import Test.Lib { Take, Status }
                pure Use(flag: Boolean): Integer {
                  return Take(Status.Draft);
                }
                """),
        };
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);
    }

    [Fact]
    public void ForeignFieldTypeBehindASelectiveImport_WithACompetingName_IsDiagnosed()
    {
        // The same architecture on a FIELD: `Doc.S` is typed by the union its
        // own module declares, whatever the consumer can see and whatever else
        // in the analysis set shares the name.
        var modules = new[]
        {
            TrulicParser.Parse("""
                module Test.Lib
                union Status {
                  Draft
                  Active
                }
                shape Doc {
                  S: Status
                }
                """),
            TrulicParser.Parse(CompetingModule),
            TrulicParser.Parse("""
                module Test.Consumer
                import Test.Lib { Doc }
                union Other {
                  Active
                }
                pure Bump(d: Doc): Doc {
                  return d with { S: Other.Active };
                }
                """),
        };
        var diag = Assert.Single(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(
            "Value 'Active' is a variant of 'Other', not of 'Status' — the declared union of field 'S' "
            + "of 'Doc'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
        Assert.Equal(7, diag.Location.Line);
    }

    [Fact]
    public void DependencyPrivateAlias_WithACompetingAliasElsewhere_ResolvesInItsOwnModule()
    {
        // The callee's parameter is an alias PRIVATE to its module, and an
        // unrelated module declares an alias of the same name over a different
        // union. Following the chain in the declaring module's scope reaches
        // `Test.Lib.Status`; the competitor is never consulted.
        var modules = new[]
        {
            TrulicParser.Parse("""
                module Test.Lib
                union Status {
                  Draft
                  Active
                }
                type Handle: Status
                pure Take(s: Handle): Integer {
                  return 1;
                }
                """),
            TrulicParser.Parse("""
                module Test.Other
                union Zipper {
                  Zip
                }
                type Handle: Zipper
                """),
            TrulicParser.Parse("""
                module Test.Consumer
                import Test.Lib { Take }
                union Other {
                  Nix
                }
                pure Use(flag: Boolean): Integer {
                  return Take(Other.Nix);
                }
                """),
        };
        var diag = Assert.Single(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of parameter 's' "
            + "of function 'Take'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(7, diag.Location.Line);
    }

    [Fact]
    public void LocalShapeSharingAForeignUnionName_StaysSilent()
    {
        // Pinned: the required type resolves HERE, to a
        // shape. A same-named union in an unrelated module must not be reached
        // for — that would refuse valid-looking code while naming a union the
        // author never mentioned. Origin resolution keeps this answer: the
        // return type was written in this module, so this module answers.
        var modules = new[]
        {
            TrulicParser.Parse(CompetingModule),
            TrulicParser.Parse("""
                module Test.Consumer
                union Other {
                  Nix
                }
                shape Status {
                  N: Integer
                }
                pure Make(flag: Boolean): Status {
                  return Other.Nix;
                }
                """),
        };
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);
    }

    /// <summary>The origin module's own scope is ambiguous, WITH a downstream
    /// value site. TRULIC2082 is reported first, but reported is not halted:
    /// <c>SemanticAnalyzer.Analyze</c> has a single exit and runs type checking
    /// regardless, and both the symbol table and <c>VariantDomainIndex</c> are
    /// first-wins. Taking the first would state an ownership claim that was
    /// never determined, on a non-overridable error.
    /// </summary>
    private static (List<Diagnostic> All, List<Diagnostic> Foreign) AmbiguousOriginAnalysis(string value)
    {
        var modules = new[]
        {
            TrulicParser.Parse("""
                module Test.A
                union Status {
                  Draft
                }
                """),
            TrulicParser.Parse("""
                module Test.B
                union Status {
                  Zip
                }
                """),
            TrulicParser.Parse("""
                module Test.Lib
                import Test.A
                import Test.B
                pure Take(s: Status): Integer {
                  return 1;
                }
                """),
            TrulicParser.Parse($$"""
                module Test.Consumer
                import Test.Lib { Take }
                union Other {
                  Nix
                }
                pure Use(flag: Boolean): Integer {
                  return Take({{value}});
                }
                """),
        };
        var all = SemanticAnalyzer.Analyze(modules).Diagnostics.ToList();
        return (all, all.Where(d => d.Code == DiagnosticCodes.ForeignUnionVariantValue).ToList());
    }

    [Fact]
    public void AmbiguousOriginScope_Declines_RatherThanTakingTheFirstDeclaration()
    {
        var (all, foreign) = AmbiguousOriginAnalysis("Other.Nix");

        // The cross-import collision IS reported — that is what refuses the
        // program …
        Assert.Contains(
            all,
            d => d.Code == DiagnosticCodes.CrossImportCollision
                && d.Severity == DiagnosticSeverity.Error);

        // … and analysis does NOT stop there: the value site is reached. The
        // rule must decline it, because which `Status` the parameter denotes was
        // never determined. This is the whole finding — the previous version of
        // this test had no value site and so asserted nothing about the cascade
        // it was named for.
        Assert.Empty(foreign);
    }

    [Fact]
    public void AmbiguousOriginScope_TypeCheckingStillRuns_SoTheDeclineIsLoadBearing()
    {
        // Guards the premise: if analysis ever DID halt on TRULIC2082, the
        // decline above would be untested and could rot. A same-module foreign
        // value in the very same program still fires, proving the type checker
        // ran over this module set.
        var modules = new[]
        {
            TrulicParser.Parse("""
                module Test.A
                union Status {
                  Draft
                }
                """),
            TrulicParser.Parse("""
                module Test.B
                union Status {
                  Zip
                }
                """),
            TrulicParser.Parse("""
                module Test.Lib
                import Test.A
                import Test.B
                pure Take(s: Status): Integer {
                  return 1;
                }
                """),
            TrulicParser.Parse("""
                module Test.Consumer
                import Test.Lib { Take }
                union Other {
                  Nix
                }
                union Local {
                  Only
                }
                pure Use(flag: Boolean): Local {
                  return Other.Nix;
                }
                """),
        };
        Assert.Contains(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);
    }

    // -----------------------------------------------------------------------
    // Domain identity is (declaring module, name), not name.
    // -----------------------------------------------------------------------

    [Fact]
    public void ConsumerOwnedRivalUnionName_IsNotTheDependencysUnion_AndIsDiagnosed()
    {
        // Both sides resolve POSITIVELY: the value is the consumer's own
        // `Status`, the parameter is the library's hidden `Status`. Comparing
        // names alone equated two distinct nominal types and the call emitted
        // CS1503. The message qualifies both by module, since bare names would
        // read "is a variant of 'Status', not of 'Status'".
        var modules = new[]
        {
            TrulicParser.Parse(LibModule),
            TrulicParser.Parse("""
                module Test.Consumer
                import Test.Lib { Take }
                union Status {
                  Draft
                }
                pure Use(flag: Boolean): Integer {
                  return Take(Status.Draft);
                }
                """),
        };
        var diag = Assert.Single(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(
            "Value 'Draft' is a variant of 'Test.Consumer.Status', not of 'Test.Lib.Status' — the "
            + "declared union of parameter 's' of function 'Take'. The value can never be a "
            + "'Test.Lib.Status'; they are different declarations that share a name — the value must "
            + "come from 'Test.Lib.Status'.",
            diag.Message);
        Assert.Equal(7, diag.Location.Line);
    }

    [Fact]
    public void SameDeclarationReachedThroughAnImport_IsStillTheSameUnion()
    {
        // The silence twin of the identity tightening, and the invariant that
        // makes it safe: an IMPORTED union carries its DECLARING module, so the
        // consumer's `Status.Draft` and the library's parameter are one type.
        var modules = new[]
        {
            TrulicParser.Parse(LibModule),
            TrulicParser.Parse("""
                module Test.Consumer
                import Test.Lib { Take, Status }
                pure Use(flag: Boolean): Integer {
                  return Take(Status.Draft);
                }
                """),
        };
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);
    }

    [Fact]
    public void DeepPathThroughADependencyPrivateType_IsDiagnosed()
    {
        // Every path SEGMENT resolves in the module that declared the type it
        // steps through. `Outer.In` is typed by a library-private `Inner` the
        // consumer never selected; resolving hop 2 in the consumer's table
        // failed, declined the path, and leaked CS0029.
        var modules = new[]
        {
            TrulicParser.Parse("""
                module Test.Lib
                union Status {
                  Draft
                  Active
                }
                shape Inner {
                  V: Status
                }
                shape Outer {
                  In: Inner
                }
                """),
            TrulicParser.Parse("""
                module Test.Consumer
                import Test.Lib { Outer, Status }
                union Other {
                  Nix
                }
                pure Bump(o: Outer): Outer {
                  return o with { In.V: Other.Nix };
                }
                """),
        };
        var diag = Assert.Single(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of field 'V' "
            + "of 'Outer'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(7, diag.Location.Line);
    }

    [Fact]
    public void DeepPathThroughADependencyPrivateType_SameUnion_StaysSilent()
    {
        var modules = new[]
        {
            TrulicParser.Parse("""
                module Test.Lib
                union Status {
                  Draft
                  Active
                }
                shape Inner {
                  V: Status
                }
                shape Outer {
                  In: Inner
                }
                """),
            TrulicParser.Parse("""
                module Test.Consumer
                import Test.Lib { Outer, Status }
                pure Bump(o: Outer): Outer {
                  return o with { In.V: Status.Active };
                }
                """),
        };
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);
    }

    private const string GenericPreamble = """
        module Test.ForeignValue
        union Other {
          Draft
          Active
          Nix
        }
        union Status {
          Draft
          Active
        }
        shape Box<T> {
          Value: T
        }
        """;

    [Fact]
    public void GenericConstructionField_IsInstantiated_AndDiagnosed()
    {
        // `Box<Status> { Value: … }` assigns a `Status`, not a `T`. The type
        // arguments written at the construction are substituted into the
        // field's declared type before the check.
        var diag = Assert.Single(Foreign(GenericPreamble + """

            pure Make(flag: Boolean): Box<Status> {
              return Box<Status> { Value: Other.Nix };
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of field 'Value' "
            + "of 'Box'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(15, diag.Location.Line);
    }

    [Fact]
    public void GenericConstructionField_SameUnion_StaysSilent()
    {
        Assert.Empty(Foreign(GenericPreamble + """

            pure Make(flag: Boolean): Box<Status> {
              return Box<Status> { Value: Status.Draft };
            }
            """));
    }

    [Fact]
    public void GenericConstruction_WithoutTypeArguments_SubstitutesNothing()
    {
        // An arity mismatch is TRULIC2019's business; substituting a partial
        // map here would invent a type the author never wrote, so the field
        // stays typed `T`, resolves to no union, and declines.
        Assert.Empty(Foreign(GenericPreamble + """

            pure Make(flag: Boolean): Box<Status> {
              return Box { Value: Other.Nix };
            }
            """));
    }

    [Fact]
    public void GenericWithBase_Declines_TheBindersScopeCarriesNoTypeArguments()
    {
        // RESIDUAL, true today: a `with` base types through the binder's
        // scope, which maps a binding name to a type NAME (`"Box"`) — the
        // instantiation's arguments are not part of that model, so `Value`
        // resolves to `T` and declines. Closing this means widening the
        // binder's scope to carry TypeRefs, an owner-level change beyond this
        // rule. Pinned so the gap stays a decision rather than drift.
        Assert.Empty(Foreign(GenericPreamble + """

            pure Bump(b: Box<Status>): Box<Status> {
              return b with { Value: Other.Nix };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Honest declines — determine positively, or stay silent
    // -----------------------------------------------------------------------

    [Fact]
    public void AliasTypedTarget_ForeignVariant_IsDiagnosed()
    {
        // An alias RENAMES the union, so the position accepts exactly its
        // variants: the same-union spelling (below) compiles clean, while this
        // one would emit a raw CS0029.
        var diag = Assert.Single(Foreign(Preamble + """

            type StatusAlias: Status

            pure Make(flag: Boolean): StatusAlias {
              return Other.Draft;
            }
            """));
        Assert.Equal(
            "Value 'Draft' is a variant of 'Other', not of 'Status' — the declared union of the return "
            + "type of function 'Make'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
        Assert.Equal(17, diag.Location.Line);
        Assert.Equal(10, diag.Location.Column);
    }

    [Fact]
    public void AliasTypedTarget_SameUnion_StaysSilent()
    {
        // The silence twin for the flip above — including a two-hop chain, so
        // the walk resolves transitively rather than one level deep.
        Assert.Empty(Foreign(Preamble + """

            type StatusAlias: Status
            type StatusAgain: StatusAlias

            pure Make(flag: Boolean): StatusAlias {
              return Status.Draft;
            }
            pure Deep(flag: Boolean): StatusAgain {
              return Status.Active;
            }
            """));
    }

    [Fact]
    public void AliasQualifiedValue_FiresForACompetingUnion()
    {
        var diagnostic = Assert.Single(Foreign(Preamble + """

            type StatusAlias: Status

            pure Make(flag: Boolean): Other {
              return StatusAlias.Draft;
            }
            """));
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantValue, diagnostic.Code);
    }

    [Fact]
    public void AliasQualifiedValue_StaysSilentForTheAliasedUnion()
    {
        Assert.Empty(Foreign(Preamble + """

            type StatusAlias: Status

            pure Make(flag: Boolean): Status {
              return StatusAlias.Draft;
            }
            """));
    }

    [Theory]
    [InlineData("StatusAlias.Active(1)")]
    [InlineData("StatusAlias.Active { Level: 1 }")]
    public void AliasQualifiedPayloadValue_FiresForACompetingUnion(string value)
    {
        var source = Preamble + $$"""

            union PayloadStatus { Active(Level: Integer) }
            type StatusAlias: PayloadStatus

            pure F(flag: Boolean): Other {
              return {{value}};
            }
            """;

        foreach (var diagnostics in new[] { Foreign(source), ForeignViaSemanticAnalyzer(source) })
        {
            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal(DiagnosticCodes.ForeignUnionVariantValue, diagnostic.Code);
            Assert.Equal(
                "Value 'Active' is a variant of 'PayloadStatus', not of 'Other' — the declared "
                + "union of the return type of function 'F'. The value can never be a 'Other'; "
                + "qualify it with 'Other'.",
                diagnostic.Message);
            Assert.Equal(18, diagnostic.Location.Line);
            Assert.Equal(10, diagnostic.Location.Column);
        }
    }

    [Theory]
    [InlineData("StatusAlias.Active(1)")]
    [InlineData("StatusAlias.Active { Level: 1 }")]
    public void AliasQualifiedPayloadValue_StaysSilentForTheAliasedUnion(string value)
    {
        var source = Preamble + $$"""

            union PayloadStatus { Active(Level: Integer) }
            type StatusAlias: PayloadStatus

            pure F(flag: Boolean): PayloadStatus {
              return {{value}};
            }
            """;

        Assert.Empty(Foreign(source));
        Assert.Empty(ForeignViaSemanticAnalyzer(source));
    }

    [Fact]
    public void NestedArmBinder_RootedValue_Declines_TrackingTheBindersOwnedSet()
    {
        // #625 made `ExpressionTypes.ArmBoundNames` recurse into NESTED binder
        // positions, so a name bound by an inner destructuring pattern now
        // joins this rule's decline set too. That is the correct direction:
        // the walk never TYPES arm bindings, it only refuses to judge a leaf
        // rooted at one, and a nested binder is exactly as rebound as a
        // top-level one. Pinned so the interaction is a recorded consequence
        // rather than an incidental one — the decline set is the binder's to
        // define, and this rule inherits it.
        Assert.Empty(Foreign(Preamble + """

            union Wrap {
              Boxed(Inner: Doc)
            }
            pure Read(w: Wrap): Status {
              return match w {
                Wrap.Boxed(Doc { S: inner }) => inner
                _ => Status.Draft
              };
            }
            """));
    }

    [Fact]
    public void AliasOverAContainer_ForeignElement_IsDiagnosed()
    {
        // An element unwrap keyed on the literal name `List` is never reached
        // by a position typed by an alias over a container (`type Amounts:
        // List<Status>`). The TARGET side and the cross-module index both
        // follow alias chains to a union; this is the same capability, one
        // shape on.
        var diag = Assert.Single(Foreign(Preamble + """

            type Amounts: List<Status>

            pure Make(flag: Boolean): Amounts {
              return [Other.Draft];
            }
            """));
        Assert.Equal(
            "Value 'Draft' is a variant of 'Other', not of 'Status' — the declared union of the "
            + "element type of the return type of function 'Make'. The value can never be a "
            + "'Status'; qualify it with 'Status'.",
            diag.Message);
        Assert.Equal(17, diag.Location.Line);
    }

    [Fact]
    public void AliasOverAnOptionContainer_ForeignElement_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            type MaybeStatus: Option<Status>

            pure Make(flag: Boolean): MaybeStatus {
              return Some(Other.Draft);
            }
            """));
        Assert.Contains("the element type of the return type", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IndexedWriteThroughAnAliasedContainer_ForeignElement_IsDiagnosed()
    {
        // The indexed path resolves its container shape through the alias too.
        var diag = Assert.Single(Foreign(Preamble + """

            type Amounts: List<Status>

            shape Bag {
              Items: Amounts
            }

            pure Set(b: Bag): Bag {
              return b with { Items[0]: Other.Draft };
            }
            """));
        Assert.Contains("the element type of field 'Items' of 'Bag'", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AliasedContainers_SameUnionElements_StaySilent()
    {
        Assert.Empty(Foreign(Preamble + """

            type Amounts: List<Status>
            type MaybeStatus: Option<Status>

            pure Make(flag: Boolean): Amounts {
              return [Status.Draft, Status.Active];
            }
            pure Maybe(flag: Boolean): MaybeStatus {
              return Some(Status.Active);
            }
            pure Empty(flag: Boolean): Amounts {
              return [];
            }
            """));
    }

    [Fact]
    public void AliasOverANonUnion_StillDeclines()
    {
        // The residual decline, restated truthfully: an alias whose chain ends
        // at something that is not a union resolves to no variant domain, so
        // there is nothing to judge.
        Assert.Empty(Foreign(Preamble + """

            type Count: Integer

            pure Make(flag: Boolean): Count {
              return Other.Draft;
            }
            """));
    }

    [Fact]
    public void ValuePath_RootedAtAnInScopeBinding_IsNotAVariantReference()
    {
        // `d.S` is a member path on the parameter, not a variant reference —
        // even though a union field is being read. Nothing may fire.
        Assert.Empty(Foreign(Preamble + """

            pure Copy(d: Doc): Doc {
              return d with { S: d.S };
            }
            """));
    }

    [Fact]
    public void BindingNamedLikeAUnion_ShadowsTheUnionQualifier()
    {
        // An (unusual but legal) binding named `Other` makes `Other.S` a member
        // path on the binding, not a variant reference of the union `Other`.
        Assert.Empty(Foreign(Preamble + """

            pure Pick(Other: Doc): Status {
              return Other.S;
            }
            """));
    }

    [Fact]
    public void VariantTheNamedUnionDoesNotDeclare_Declines_LeftTo592()
    {
        Assert.Empty(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              return Other.Ghost;
            }
            """));
    }

    [Fact]
    public void BareVariantTheSlotsUnionDoesNotDeclare_IsRefusedAsItsQualifiedSpelling()
    {
        // A bare variant takes its union from the slot (#1116). `Status` does
        // not declare `Nix`, so the bare spelling is refused in the words
        // `Other.Nix` gets.
        var diagnostics = Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              return Nix;
            }
            """);

        var refusal = Assert.Single(diagnostics);
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of the return type "
            + "of function 'Make'. The value can never be a 'Status'; use a variant of 'Status'.",
            refusal.Message);
        Assert.Equal((15, 10), (refusal.Location.Line, refusal.Location.Column));
    }

    [Fact]
    public void BareVariantTheSlotsUnionDeclares_IsNotRefused()
    {
        // `Other` and `Status` both declare `Draft`; the slot picks `Status`.
        Assert.Empty(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              return Draft;
            }
            """));
    }

    [Fact]
    public void CallResultValue_Declines_NeverGuessesTheUnion()
    {
        Assert.Empty(Foreign(Preamble + """

            pure Pick(flag: Boolean): Other {
              return Other.Draft;
            }
            pure Make(flag: Boolean): Status {
              return Pick(flag);
            }
            """));
    }

    [Fact]
    public void ShapeQualifiedPath_IsNotAVariantReference()
    {
        Assert.Empty(Foreign(Preamble + """

            shape Box {
              Width: Integer
            }
            pure Make(flag: Boolean): Status {
              return Box.Width;
            }
            """));
    }

    [Fact]
    public void NonUnionRequiredType_Declines()
    {
        // The required side is an Integer — no union domain, nothing to judge,
        // even though the value IS a union variant (that mismatch is not this
        // rule's claim).
        Assert.Empty(Foreign(Preamble + """

            pure Make(flag: Boolean): Integer {
              return Other.Draft;
            }
            """));
    }

    [Fact]
    public void SameUnionMatchArmResults_StaySilent()
    {
        // Arm results FLOW to the return type, so the
        // load-bearing pin here is that legal same-union arms stay silent.
        Assert.Empty(Foreign(Preamble + """

            pure Make(s: Status): Status {
              return match s {
                Status.Draft => Status.Active
                _ => Status.Draft
              };
            }
            """));
    }

    [Fact]
    public void DataOnlyModule_LowersNoCodeRoot_AndYieldsNothing()
    {
        Assert.Empty(Foreign(Preamble));
    }

    // -----------------------------------------------------------------------
    // Let-shadowing: the binder's threaded scope, not the root scope
    // -----------------------------------------------------------------------

    [Fact]
    public void LetShadowedBase_UsesTheInnerBinding_NotTheParameter()
    {
        // `d` is rebound by a `let` to a shape with an `Other`-typed field, so
        // the update is correct and must not be flagged against `Doc`.
        Assert.Empty(Foreign(Preamble + """

            shape OtherDoc {
              S: Other
            }
            pure Bump(d: Doc, o: OtherDoc): OtherDoc {
              let d = o;
              return d with { S: Other.Active };
            }
            """));
    }

    [Fact]
    public void ImportedUnion_ResolvesAcrossModules()
    {
        var lib = TrulicParser.Parse("""
            module Test.Lib

            union Status {
              Draft
              Active
            }

            shape Doc {
              S: Status
            }
            """);
        var consumer = TrulicParser.Parse("""
            module Test.Consumer

            import Test.Lib { Status, Doc }

            union Other {
              Active
            }

            pure Bump(d: Doc): Doc {
              return d with { S: Other.Active };
            }
            """);
        var result = SemanticAnalyzer.Analyze([lib, consumer]);
        var diag = Assert.Single(
            result.Diagnostics, d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Contains("'Active'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Other'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Status'", diag.Message, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // Transition-arrow with-updates
    // -----------------------------------------------------------------------

    private const string TransitionPreamble = """
        module Test.ForeignValue
        union Other {
          Nix
        }
        union Ev {
          Reset
          Bump
        }
        union Lvl {
          Low
          High
        }
        """;

    [Fact]
    public void TransitionArrowWithUpdate_ForeignVariant_IsDiagnosed()
    {
        // The arrow's `with { Level: Other.Nix }` writes a DIFFERENT union's
        // variant into the Lvl-typed field; TransitionEmitter splices it
        // verbatim into `self with { Level = … }`, so without this check the
        // author saw a raw CS0029 over the generated transition method.
        var diag = Assert.Single(Foreign(TransitionPreamble + """

            shape Doc {
              State: Ev
              Level: Lvl

              transitions on State {
                Go {
                  Reset => Bump
                    with { Level: Other.Nix }
                }
              }
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Lvl' — the declared union of field 'Level' "
            + "of 'Doc'. The value can never be a 'Lvl'; use a variant of 'Lvl'.",
            diag.Message);
        Assert.Equal(20, diag.Location.Line);
        Assert.True(diag.Location.Column > 0, "column must be populated");
    }

    [Fact]
    public void TransitionArrowWithUpdate_SameUnion_StaysSilent()
    {
        Assert.Empty(Foreign(TransitionPreamble + """

            shape Doc {
              State: Ev
              Level: Lvl

              transitions on State {
                Go(next: Lvl) {
                  Reset => Bump
                    with { Level: Lvl.High }
                  Bump => Bump
                    with { Level: next }
                }
              }
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Verify-row inputs
    // -----------------------------------------------------------------------

    [Fact]
    public void VerifyRowInput_ForeignVariant_AgainstUnionTypedParameter_IsDiagnosed()
    {
        // A verify row's inputs are the subject application's arguments; the
        // manifest emitter splices them verbatim into `Weight(Other.Nix)`, so
        // without this check the mismatch surfaced as a raw CS1503 over the
        // generated verify manifest.
        var diag = Assert.Single(Foreign(Preamble + """

            pure Weight(s: Status): Integer
              verify "smoke" {
                (Other.Nix) is 1
              }
            {
              return 1;
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of parameter 's' "
            + "of function 'Weight'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(16, diag.Location.Line);
    }

    [Fact]
    public void ClaimRowInput_ForeignVariant_InARootlessModule_IsDiagnosed()
    {
        // Codex 4430721018 sweep: the declaration-surface gate keyed on
        // example rows, so a module with no code root whose only verify block
        // is an extern's `forall` claim was never walked, and the foreign
        // variant in the claim row's input went unreported. The claim is
        // itself TRULIC2043 (an extern cannot carry one), so this is the one
        // rootless shape a claim takes; the gate now reads it as RowsOf does,
        // and both faults are reported rather than one.
        var diag = Assert.Single(Foreign("""
            extern module Test.ForeignValue impl "weight.impl.cs"
            union Other {
              Nix
            }
            union Status {
              Draft
            }

            public extern Weight(s: Status, n: Integer): Integer
              verify "smoke" forall (n: Integer) {
                (Other.Nix, n) == 1
              }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of parameter 's' "
            + "of function 'Weight'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(11, diag.Location.Line);
    }

    [Fact]
    public void ClaimRowInput_OwnVariant_InARootlessModule_IsNotDiagnosed()
    {
        Assert.Empty(Foreign("""
            extern module Test.ForeignValue impl "weight.impl.cs"
            union Status {
              Draft
            }

            public extern Weight(s: Status, n: Integer): Integer
              verify "smoke" forall (n: Integer) {
                (Status.Draft, n) == 1
              }
            """));
    }

    [Fact]
    public void VerifyRowInput_NestedConstructionField_ForeignVariant_IsDiagnosed()
    {
        // The foreign variant sits INSIDE a construction in the input, not at
        // the argument's top level — the same construction-field rule applies
        // within verify inputs.
        var diag = Assert.Single(Foreign(Preamble + """

            pure Bump(d: Doc): Doc
              verify "smoke" {
                (Doc { S: Other.Active }) is { S: Status.Active }
              }
            {
              return d with { S: Status.Active };
            }
            """));
        Assert.Equal(
            "Value 'Active' is a variant of 'Other', not of 'Status' — the declared union of field 'S' "
            + "of 'Doc'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
        Assert.Equal(16, diag.Location.Line);
    }

    [Fact]
    public void VerifyRowInput_ForeignVariant_AfterANamedCapability_IsDiagnosed()
    {
        // `ManifestEmitter.BuildFunctionCall` does NOT advance the parameter
        // index on a NAMED capability input — capabilities are moved AFTER the
        // positional arguments — so `Other.Nix` is the emitted call's first
        // argument and pairs with parameter 's'. A raw index over Inputs pairs
        // the capability with 's' instead and never checks the variant at all.
        var diag = Assert.Single(Foreign(Preamble + """

            contextual Weight(s: Status): Integer
              using [Moment]
              verify "smoke" {
                (Moment: "2026-01-20T12:00:00Z", Other.Nix) is 1
              }
            {
              return 1;
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of parameter 's' "
            + "of function 'Weight'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(17, diag.Location.Line);
    }

    [Fact]
    public void VerifyRowInput_SameUnion_AfterANamedCapability_IsSilent()
    {
        // The silence twin: the same ordering with a value of the REQUIRED
        // union must stay quiet — the alignment fix must not turn a correct
        // row into a false positive.
        Assert.Empty(Foreign(Preamble + """

            contextual Weight(s: Status): Integer
              using [Moment]
              verify "smoke" {
                (Moment: "2026-01-20T12:00:00Z", Status.Active) is 1
              }
            {
              return 1;
            }
            """));
    }

    [Fact]
    public void VerifyRowInputs_SameUnion_StaySilent()
    {
        Assert.Empty(Foreign(Preamble + """

            pure Weight(s: Status): Integer
              verify "smoke" {
                (Status.Draft) is 1
                (Status.Active) is 1
              }
            {
              return 1;
            }
            pure Bump(d: Doc): Doc
              verify "smoke" {
                (Doc { S: Status.Draft }) is { S: Status.Active }
              }
            {
              return d with { S: Status.Active };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Implicit returns and annotated lets
    // -----------------------------------------------------------------------

    [Fact]
    public void ImplicitReturn_ForeignVariant_IsDiagnosed()
    {
        // The body's trailing expression statement is the implicit return
        // value (MakeBlock promotes it; EmitBlock lowers it to `return …;`),
        // so it pairs with the declared return type exactly as an explicit
        // `return` does.
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              Other.Draft;
            }
            """));
        Assert.Equal(
            "Value 'Draft' is a variant of 'Other', not of 'Status' — the declared union of the return "
            + "type of function 'Make'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
        Assert.Equal(15, diag.Location.Line);
    }

    [Fact]
    public void AnnotatedLet_ForeignVariant_IsDiagnosed()
    {
        // `let s: Status = Other.Draft;` — codegen emits a typed local, so the
        // initializer pairs with the explicit annotation.
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              let s: Status = Other.Draft;
              return s;
            }
            """));
        Assert.Equal(
            "Value 'Draft' is a variant of 'Other', not of 'Status' — the declared union of the "
            + "annotated binding 's'. The value can never be a 'Status'; qualify it with 'Status'.",
            diag.Message);
        Assert.Equal(15, diag.Location.Line);
    }

    [Fact]
    public void ImplicitReturnAndAnnotatedLet_SameUnion_StaySilent()
    {
        Assert.Empty(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              Status.Draft;
            }
            pure Bind(flag: Boolean): Status {
              let s: Status = Status.Active;
              return s;
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Example blocks and projection init
    // -----------------------------------------------------------------------

    [Fact]
    public void ExampleBlockField_ForeignVariant_IsDiagnosed()
    {
        // Examples lower to the record's full positional constructor, so a
        // foreign variant here was a raw CS1503. A rootless module (no
        // executable code) must still be checked.
        var diag = Assert.Single(Foreign("""
            module Test.ForeignValue
            union Other {
              Nix
            }
            union Status {
              Draft
              Active
            }
            shape Doc {
              S: Status

              example Start {
                S: Other.Nix
              }
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of field 'S' "
            + "of 'Doc'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(13, diag.Location.Line);
    }

    [Fact]
    public void BlockInitRecordField_ForeignVariant_IsDiagnosed()
    {
        // A block's `init { … }` initializes the shape's fields; the emitted
        // `Initial` is that shape's constructor call. Re-expressed from a
        // projection's `init` (#744, D5).
        var diag = Assert.Single(Foreign("""
            module Test.ForeignValue
            union Other {
              Nix
            }
            union Ev {
              Reset
              Bump
            }
            shape Counter {
              Latest: Ev
              transitions {
                init {
                  Latest: Other.Nix
                }
                Ev {
                  Bump: _ => unchanged
                  Reset: _ => unchanged
                }
              }
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Ev' — the declared union of field 'Latest' "
            + "of 'Counter'. The value can never be a 'Ev'; use a variant of 'Ev'.",
            diag.Message);
        Assert.Equal(13, diag.Location.Line);
    }

    [Fact]
    public void ExampleAndInit_SameUnion_StaySilent()
    {
        Assert.Empty(Foreign("""
            module Test.ForeignValue
            union Ev {
              Reset
              Bump
            }
            shape Counter {
              Latest: Ev

              example Fresh {
                Latest: Ev.Reset
              }

              transitions {
                init { Latest: Ev.Reset }

                Ev {
                  Bump: _ => unchanged
                  Reset: _ => unchanged
                }
              }
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Result flow: match arms, if branches, table rows feeding a paired
    // position
    // -----------------------------------------------------------------------

    [Fact]
    public void MatchArmResult_FlowingToReturn_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(s: Status): Status {
              return match s {
                Status.Draft => Other.Nix
                _ => Status.Draft
              };
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of the return "
            + "type of function 'Make'. The value can never be a 'Status'; use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(16, diag.Location.Line);
    }

    [Fact]
    public void TableRowResult_FlowingToReturn_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              return table (flag) {
                (true) => Other.Nix
                (_) => Status.Draft
              };
            }
            """));
        Assert.Contains("'Nix'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Other'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Status'", diag.Message, StringComparison.Ordinal);
        Assert.Equal(16, diag.Location.Line);
    }

    [Fact]
    public void IfExpressionBranch_FlowingToAnnotatedLet_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              let s: Status = if (flag) { Other.Nix } else { Status.Draft };
              return s;
            }
            """));
        Assert.Contains("annotated binding 's'", diag.Message, StringComparison.Ordinal);
        Assert.Equal(15, diag.Location.Line);
    }

    [Fact]
    public void StatementShapedTrailingMatch_ArmBlockTrailing_IsDiagnosed()
    {
        // A statement-shaped trailing match does not return itself — its arm
        // blocks' own trailing expressions do (BlockReturnSemantics), so the
        // flow follows them.
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(s: Status): Status {
              match s {
                Status.Draft => {
                  Other.Nix;
                }
                _ => {
                  return Status.Draft;
                }
              };
            }
            """));
        Assert.Contains("the return type of function 'Make'", diag.Message, StringComparison.Ordinal);
        Assert.Equal(17, diag.Location.Line);
    }

    [Fact]
    public void IfStatementBranches_ImplicitReturns_AreDiagnosed()
    {
        // An if STATEMENT's branch blocks lower via EmitBlock, so each
        // branch's trailing expression is an early `return`. Both branches
        // report — all errors, not just the first.
        var diags = Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              if (flag) {
                Other.Nix;
              } else {
                Other.Draft;
              }
              return Status.Draft;
            }
            """);
        Assert.Equal(2, diags.Count);
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of the return "
            + "type of function 'Make'. The value can never be a 'Status'; use a variant of 'Status'.",
            diags[0].Message);
        Assert.Equal([16, 18], diags.Select(d => d.Location.Line).OrderBy(l => l).ToList());
    }

    [Fact]
    public void MidBlockStatementMatch_ArmBlockTrailing_IsDiagnosed()
    {
        // A statement-position match ANYWHERE in the block (not only trailing)
        // lowers through the switch statement, whose arm blocks return their
        // trailing expressions.
        var diag = Assert.Single(Foreign(Preamble + """

            pure Make(s: Status): Status {
              match s {
                Status.Draft => {
                  Other.Nix;
                }
                _ => {
                  return Status.Draft;
                }
              };
              return Status.Active;
            }
            """));
        Assert.Contains("the return type of function 'Make'", diag.Message, StringComparison.Ordinal);
        Assert.Equal(17, diag.Location.Line);
    }

    [Fact]
    public void StatementMatchBareExpressionArm_DoesNotReturn_AndDeclines()
    {
        // In STATEMENT position a bare-expression arm body is emitted as an
        // expression statement — no `return` — so its value flows nowhere and
        // firing on it would be a false claim. (Such a statement is its own,
        // different defect: a bare variant reference is not a legal C#
        // expression statement.)
        Assert.Empty(Foreign(Preamble + """

            pure Make(s: Status): Status {
              match s {
                Status.Draft => Other.Nix
                _ => {
                  return Status.Draft;
                }
              };
              return Status.Active;
            }
            """));
    }

    [Fact]
    public void IfStatementBranch_SameUnion_StaysSilent()
    {
        Assert.Empty(Foreign(Preamble + """

            pure Make(flag: Boolean): Status {
              if (flag) {
                Status.Active;
              }
              return Status.Draft;
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Transition and projection verification inputs
    // -----------------------------------------------------------------------

    private const string TransitionVerifyPreamble = """
        module Test.ForeignValue
        union Other {
          Nix
        }
        union Ev {
          Reset
          Bump
        }
        union Lvl {
          Low
          High
        }
        shape Doc {
          State: Ev
          Level: Lvl

          example Start {
            State: Ev.Reset
            Level: Lvl.Low
          }
        """;

    [Fact]
    public void TransitionVerifyInput_ForeignVariant_IsDiagnosed()
    {
        // The verify row calls the transition entry; positional arguments
        // after the shape instance pair with the ENTRY's declared parameters,
        // and the manifest emitter splices them into the typed call.
        var diag = Assert.Single(Foreign(TransitionVerifyPreamble + """


          transitions on State {
            Go(next: Lvl) {
              Reset => Bump
                with { Level: next }
            }

            verify "goes" {
              Go(Doc.Start, Other.Nix) is { State: Ev.Bump }
            }
          }
        }
        """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Lvl' — the declared union of parameter 'next' "
            + "of transition 'Go'. The value can never be a 'Lvl'; use a variant of 'Lvl'.",
            diag.Message);
        Assert.Equal(29, diag.Location.Line);
    }

    [Fact]
    public void TransitionVerifyInput_SameUnion_StaysSilent()
    {
        Assert.Empty(Foreign(TransitionVerifyPreamble + """


          transitions on State {
            Go(next: Lvl) {
              Reset => Bump
                with { Level: next }
            }

            verify "goes" {
              Go(Doc.Start, Lvl.High) is { State: Ev.Bump }
            }
          }
        }
        """));
    }

    /// <summary>A read model's block, open for its rows (re-expressed from a
    /// projection, #744, D5).</summary>
    private const string FactRowPreamble = """
        module Test.ForeignValue
        union Other {
          Nix
        }
        union Ev {
          Reset
          Bump
        }
        shape Counter {
          Latest: Ev
          transitions {
            init {
              Latest: Ev.Reset
            }
            Ev {
              Bump: _ => unchanged
              Reset: _ => unchanged
            }
        """;

    [Fact]
    public void FactRowFact_ForeignVariant_IsDiagnosed()
    {
        // Each fact in the row's sequence feeds the block's Replay over the
        // handled union. Re-expressed from a projection's event list (#744, D5).
        var diag = Assert.Single(Foreign(FactRowPreamble + """


            verify "folds" {
              [ Other.Nix ] is { Latest: Ev.Reset }
            }
          }
        }
        """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Ev' — the declared union of the row of facts "
            + "of 'Counter'. The value can never be a 'Ev'; use a variant of 'Ev'.",
            diag.Message);
        Assert.Equal(21, diag.Location.Line);
    }

    [Fact]
    public void FactRowFacts_SameUnion_StaySilent()
    {
        Assert.Empty(Foreign(FactRowPreamble + """


            verify "folds" {
              [ Ev.Bump, Ev.Reset ] is { Latest: Ev.Reset }
            }
          }
        }
        """));
    }

    [Fact]
    public void VerifyExpectationSide_ForeignVariant_Declines_WithEvidence()
    {
        // The EXPECTATION side is a deliberate decline, verified by probe: a
        // foreign `== Other.Nix` lowers to object equality and a foreign
        // `is Other.Nix` to the pattern helpers — both COMPILE (no Roslyn
        // leak); the row simply fails at runtime, which is the verification
        // tier's own vocabulary, not a build break for this rule to replace.
        Assert.Empty(Foreign(Preamble + """

            pure Make(flag: Boolean): Status
              verify "eq" {
                (true) == Other.Nix
              }
              verify "pat" {
                (true) is Other.Nix
              }
            {
              return Status.Draft;
            }
            """));
    }

    [Fact]
    public void ArmBinderShadowingTheUnionName_Declines()
    {
        // The arm binds a payload variable named like the union `Other`, so
        // `Other.S` inside that arm is a member path on the binding — the flow
        // walk collects binder names and refuses to judge, never types them.
        Assert.Empty(Foreign(Preamble + """

            union Holder {
              Wrapped(D: Doc)
            }
            pure Make(h: Holder): Status {
              return match h {
                Holder.Wrapped(Other) => Other.S
                _ => Status.Draft
              };
            }
            """));
    }

    [Fact]
    public void SameUnionFlowResults_StaySilent()
    {
        Assert.Empty(Foreign(Preamble + """

            pure Make(s: Status, flag: Boolean): Status {
              let pick: Status = if (flag) { Status.Active } else { Status.Draft };
              return match s {
                Status.Draft => pick
                _ => table (flag) {
                  (true) => Status.Active
                  (_) => Status.Draft
                }
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Container element positions
    //
    // The emitter COERCES a literal into its declared ELEMENT type
    // (`EmitCoerced`: `[…]` against `List<T>` → `TrulicList.Of<T>(…)`,
    // `Some(x)` against `Option<T>` → `Option.Some<T>(…)`), so an element
    // answers to T — not to the container.
    // -----------------------------------------------------------------------

    private const string ContainerPreamble = """
        module Test.ForeignValue
        union Other {
          Draft
          Active
          Nix
        }
        union Status {
          Draft
          Active
        }
        shape Box {
          Items: List<Status>
        }
        """;

    [Fact]
    public void ListElement_InReturnPosition_ForeignVariant_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(ContainerPreamble + """

            pure Make(flag: Boolean): List<Status> {
              return [Other.Nix];
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of the element "
            + "type of the return type of function 'Make'. The value can never be a 'Status'; "
            + "use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(15, diag.Location.Line);
        Assert.True(diag.Location.Column > 0, "column must be populated");
    }

    [Fact]
    public void ListElement_InConstructField_ForeignVariant_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(ContainerPreamble + """

            pure Make(flag: Boolean): Box {
              return Box { Items: [Other.Nix] };
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of the element "
            + "type of field 'Items' of 'Box'. The value can never be a 'Status'; "
            + "use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(15, diag.Location.Line);
    }

    [Fact]
    public void ListElement_InCallArgument_ForeignVariant_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(ContainerPreamble + """

            pure Count(items: List<Status>): Integer {
              return items.Length;
            }
            pure Use(flag: Boolean): Integer {
              return Count([Other.Nix]);
            }
            """));
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Status' — the declared union of the element "
            + "type of parameter 'items' of function 'Count'. The value can never be a 'Status'; "
            + "use a variant of 'Status'.",
            diag.Message);
        Assert.Equal(18, diag.Location.Line);
    }

    [Fact]
    public void ListElement_InAnnotatedLet_ForeignVariant_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(ContainerPreamble + """

            pure Make(flag: Boolean): List<Status> {
              let xs: List<Status> = [Other.Nix];
              return xs;
            }
            """));
        Assert.Contains("the element type of the annotated binding 'xs'", diag.Message, StringComparison.Ordinal);
        Assert.Equal(15, diag.Location.Line);
    }

    [Fact]
    public void ListElement_InVerifyInput_ForeignVariant_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign(ContainerPreamble + """

            pure Count(items: List<Status>): Integer
              verify "smoke" {
                ([Other.Nix]) is 1
              }
            {
              return items.Length;
            }
            """));
        Assert.Contains("the element type of parameter 'items'", diag.Message, StringComparison.Ordinal);
        Assert.Equal(16, diag.Location.Line);
    }

    [Fact]
    public void OptionElement_SomeOfAForeignVariant_IsDiagnosed()
    {
        // `Some(x)` against `Option<T>` is the Option half of the coercion
        // table; the emitted `Option.Some(Other.Nix)` was a raw CS0029.
        var diag = Assert.Single(Foreign(ContainerPreamble + """

            pure Make(flag: Boolean): Option<Status> {
              return Some(Other.Nix);
            }
            """));
        Assert.Contains("the element type of the return type of function 'Make'", diag.Message, StringComparison.Ordinal);
        Assert.Equal(15, diag.Location.Line);
    }

    [Fact]
    public void NestedListElement_ForeignVariant_IsDiagnosed()
    {
        // `List<List<Status>>` unwraps one level per recursion — deliberately
        // covered rather than declined.
        var diag = Assert.Single(Foreign(ContainerPreamble + """

            pure Make(flag: Boolean): List<List<Status>> {
              return [[Other.Nix]];
            }
            """));
        Assert.Contains("the element type of the element type of the return type", diag.Message, StringComparison.Ordinal);
        Assert.Equal(15, diag.Location.Line);
    }

    [Fact]
    public void ListElement_ReachedThroughAMatchArm_IsDiagnosed()
    {
        // Elements recurse through the FLOW walk, so a match arm inside a list
        // literal is covered — deliberately, not by accident.
        var diag = Assert.Single(Foreign(ContainerPreamble + """

            pure Make(s: Status): List<Status> {
              return [match s {
                Status.Draft => Other.Nix
                _ => Status.Draft
              }];
            }
            """));
        Assert.Contains("the element type of the return type of function 'Make'", diag.Message, StringComparison.Ordinal);
        Assert.Equal(16, diag.Location.Line);
    }

    [Fact]
    public void EveryOffendingListElement_IsReported_NotJustTheFirst()
    {
        var diags = Foreign(ContainerPreamble + """

            pure Make(flag: Boolean): List<Status> {
              return [Other.Nix, Status.Draft, Other.Active];
            }
            """);
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.ForeignUnionVariantValue, d.Code));
        // Distinct columns: one per offending element, not one per literal.
        Assert.Equal(2, diags.Select(d => d.Location.Column).Distinct().Count());
    }

    [Fact]
    public void SameUnionContainerElements_InEveryPosition_StaySilent()
    {
        Assert.Empty(Foreign(ContainerPreamble + """

            pure Count(items: List<Status>): Integer {
              return items.Length;
            }
            pure Make(flag: Boolean): List<Status> {
              return [Status.Draft, Status.Active];
            }
            pure Build(flag: Boolean): Box {
              return Box { Items: [Status.Draft] };
            }
            pure Use(flag: Boolean): Integer {
              return Count([Status.Active]);
            }
            pure Bind(flag: Boolean): List<Status> {
              let xs: List<Status> = [Status.Draft];
              return xs;
            }
            pure Opt(flag: Boolean): Option<Status> {
              return Some(Status.Active);
            }
            pure Nested(flag: Boolean): List<List<Status>> {
              return [[Status.Draft]];
            }
            pure Empty(flag: Boolean): List<Status> {
              return [];
            }
            """));
    }

    [Fact]
    public void BytesListLiteral_Declines_NoUnionElementType()
    {
        // The `Bytes` row of the coercion table lowers to `byte[]`, whose
        // element type is never a union — nothing to judge, and a variant
        // there is a different defect.
        Assert.Empty(Foreign(ContainerPreamble + """

            pure Make(flag: Boolean): Bytes {
              return [1, 2, 3];
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Code roots beyond a function body
    // -----------------------------------------------------------------------

    [Fact]
    public void ForeignVariantValue_InAFactsWith_IsDiagnosed()
    {
        // Re-expressed from a projection handler's `return state with` (#744, D5).
        var diag = Assert.Single(Foreign("""
            module Test.ForeignValue
            union Other {
              Nix
            }
            union Ev {
              Reset
              Bump
            }
            shape Counter {
              Latest: Ev
              transitions {
                init {
                  Latest: Ev.Reset
                }
                Ev {
                  Bump e: _ => with { Latest: Other.Nix }
                  Reset: _ => unchanged
                }
              }
            }
            """));

        Assert.Equal(DiagnosticCodes.ForeignUnionVariantValue, diag.Code);
        Assert.Contains("'Nix'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Other'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Ev'", diag.Message, StringComparison.Ordinal);
        Assert.Equal(16, diag.Location.Line);
    }
}
