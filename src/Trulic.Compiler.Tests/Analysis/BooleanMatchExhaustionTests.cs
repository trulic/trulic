using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #602: a Boolean subject covered by unguarded <c>true</c> and <c>false</c>
/// arms EXHAUSTS the emitted C# switch. Three questions have to agree, and this
/// class asserts each of them separately so a regression names its own layer:
/// whether the rewriter typed the subject
/// (<see cref="MatchExpr.SubjectIsBoolean"/>), where the arms close the match
/// (<see cref="MatchArmSubsumption.ClosingArmIndex"/>, which the emitter's
/// dead-arm drop and TRULIC2049 both read), and whether the emitted switch
/// needs the synthesised fallback
/// (<see cref="MatchArmSubsumption.ExhaustsEmittedSwitch"/>).
/// <para>
/// Every fire assertion has a silence twin: the closer must stay quiet on a
/// half-covered domain, on a GUARDED literal (which may fail to fire), and on a
/// subject the compiler could not positively type.
/// </para>
/// </summary>
public class BooleanMatchExhaustionTests
{
    /// <summary>
    /// The FIRST match in a module, as production analyzers and the emitter see
    /// it: after <c>UfcsRewriter</c>, which is where the annotation is written.
    /// Reading the parsed AST instead would assert about a tree no consumer of
    /// this annotation ever holds.
    /// </summary>
    private static MatchExpr RewrittenMatch(string source, string functionName = "F")
    {
        var module = UfcsRewriter.RewriteModule(TrulicParser.Parse(source));
        var function = module.Declarations.OfType<FunctionDecl>()
            .Single(f => string.Equals(f.Name, functionName, StringComparison.Ordinal));
        var found = FindMatches(function.Body!).ToList();
        Assert.NotEmpty(found);
        return found[0];
    }

    private static IEnumerable<MatchExpr> FindMatches(AstNode node)
    {
        if (node is MatchExpr match)
            yield return match;
        foreach (var child in AstWalk.Children(node))
            foreach (var nested in FindMatches(child))
                yield return nested;
    }

    // -----------------------------------------------------------------------
    // The annotation: which subjects the rewriter can positively type
    // -----------------------------------------------------------------------

    [Theory]
    // A declared Boolean parameter — the simplest spelling.
    [InlineData("pure F(n: Boolean): Integer {\n  return match n {\n    true => 1\n    false => 2\n  };\n}", "", true)]
    // Through an alias chain, however deep: the subject is unwrapped to its
    // primitive `.Value` before the literal patterns see it.
    [InlineData("pure F(n: Flag): Integer {\n  return match n {\n    true => 1\n    false => 2\n  };\n}",
        "type Flag: Boolean", true)]
    [InlineData("pure F(n: Deep): Integer {\n  return match n {\n    true => 1\n    false => 2\n  };\n}",
        "type Flag: Boolean\ntype Deep: Flag", true)]
    // A shape field, resolved through the field index.
    [InlineData("pure F(d: Doc): Integer {\n  return match d.Flag {\n    true => 1\n    false => 2\n  };\n}",
        "shape Doc {\n  Flag: Boolean\n}", true)]
    // The Boolean-producing expression forms: a comparison, a connective, a
    // negation, and a literal all denote Boolean by the language's own rules.
    [InlineData("pure F(n: Integer): Integer {\n  return match (n > 0) {\n    true => 1\n    false => 2\n  };\n}", "", true)]
    [InlineData("pure F(a: Boolean, b: Boolean): Integer {\n  return match (a && b) {\n    true => 1\n    false => 2\n  };\n}", "", true)]
    [InlineData("pure F(a: Boolean): Integer {\n  return match (!a) {\n    true => 1\n    false => 2\n  };\n}", "", true)]
    [InlineData("pure F(n: Integer): Integer {\n  return match true {\n    true => 1\n    false => 2\n  };\n}", "", true)]
    // A `let` binding inherits the type of the expression it binds.
    [InlineData("pure F(n: Integer): Integer {\n  let p = n > 0;\n  return match p {\n    true => 1\n    false => 2\n  };\n}", "", true)]
    // A call result, from the callee's declared return type.
    [InlineData("pure F(n: Integer): Integer {\n  return match P(n) {\n    true => 1\n    false => 2\n  };\n}",
        "pure P(n: Integer): Boolean {\n  return n > 0;\n}", true)]
    // NOT Boolean: another primitive, an alias over one, a union, and — the
    // control that matters most — a WRAPPER around Boolean, whose emitted
    // scrutinee no pair of literal patterns exhausts.
    [InlineData("pure F(n: Integer): Integer {\n  return match n {\n    1 => 1\n    _ => 2\n  };\n}", "", false)]
    [InlineData("pure F(n: Cents): Integer {\n  return match n {\n    1 => 1\n    _ => 2\n  };\n}",
        "type Cents: Integer", false)]
    [InlineData("pure F(s: Status): Integer {\n  return match s {\n    Draft => 1\n    _ => 2\n  };\n}",
        "union Status {\n  Draft\n  Active\n}", false)]
    [InlineData("pure F(n: Option<Boolean>): Integer {\n  return match n {\n    Some(b) => 1\n    None => 0\n  };\n}",
        "", false)]
    // Declined, not guessed: an unresolvable subject leaves the annotation
    // unset, and `false` is the conservative answer everywhere it is read.
    [InlineData("pure F(xs: List<Boolean>): Integer {\n  return match xs.Length {\n    1 => 1\n    _ => 2\n  };\n}",
        "", false)]
    public void SubjectIsBoolean_IsSetOnlyForAPositivelyTypedBooleanSubject(
        string function, string preamble, bool expected)
    {
        var source = "module Test.Annot\n" + preamble + "\n" + function + "\n";
        Assert.Equal(expected, RewrittenMatch(source).SubjectIsBoolean);
    }

    [Theory]
    // The chain's intermediate is filtered out of the consumer's import. How
    // `Flag` unfolds is a property of `Flag`, declared in B — the consumer's
    // import list gets no vote on it, so the walk must not be gated on that
    // filter.
    [InlineData("import Probe.Lib { Flag }", "", true)]
    // ... and stays so when the consumer separately declares that same name.
    // Indexing the intermediate into the consumer's flat map would poison it
    // here and answer `false` on a legal program.
    [InlineData("import Probe.Lib { Flag }", "type Bit: Integer", true)]
    // The unfiltered control, and the one where the head itself is not
    // imported at all — which the consumer genuinely cannot name.
    [InlineData("import Probe.Lib", "", true)]
    [InlineData("import Probe.Lib { Bit }", "", false)]
    public void SubjectIsBoolean_FollowsAChainThroughItsDeclaringModule(
        string import, string consumerDecl, bool expected)
    {
        var lib = TrulicParser.Parse("""
            module Probe.Lib
            type Bit: Boolean
            type Flag: Bit
            """);
        var app = TrulicParser.Parse($$"""
            module Probe.App
            {{import}}
            {{consumerDecl}}
            pure F(n: Flag): Integer {
              return match n {
                true => 1
                false => 2
              };
            }
            """);

        var rewritten = UfcsRewriter.RewriteModule(app, allModules: [lib, app]);
        var match = FindMatches(
            rewritten.Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        Assert.Equal(expected, match.SubjectIsBoolean);
    }

    [Theory]
    // Same simple name, SAME base, declared in two different modules and so
    // carrying different `SourceLocation`s — must resolve, not poison.
    [InlineData("Boolean", "Boolean", true)]
    // Same base with GENERIC arguments: the record's default equality compares
    // `TypeArgs` with the default comparer, which is REFERENCE equality for a
    // list, so this poisons even when the locations match.
    [InlineData("List<Boolean>", "List<Boolean>", false)]
    public void VisibleAliasIndex_ComparesBasesStructurally(
        string localBase, string importedBase, bool expectBoolean)
    {
        // `TypeRef` declares no equality override, so the compiler-generated
        // one folds in `Location` — always different across two modules — and
        // compares `TypeArgs` by reference. `TypeRef.StructurallyEquals` exists
        // for exactly this, and the alias-comparison lowering uses it one
        // screen away.
        //
        // Driven through `RewriteModule` on a module set that semantic analysis
        // would REFUSE (TRULIC2003/2082 catch both-visible collisions before
        // codegen), because that is the input this branch actually serves: the
        // LSP's live path mid-edit and VC generation both run the rewriter over
        // ASTs that are not analysis-clean, and it must answer coherently there
        // rather than throw or pick a declaration at random.
        var lib = TrulicParser.Parse($"module Probe.Lib\ntype Flag: {importedBase}\n");
        var app = TrulicParser.Parse(
            $"module Probe.App\nimport Probe.Lib {{ Flag }}\ntype Flag: {localBase}\n"
            + "pure F(n: Flag): Integer {\n"
            + "  return match n {\n    true => 1\n    false => 2\n  };\n}\n");

        var rewritten = UfcsRewriter.RewriteModule(app, allModules: [lib, app]);
        var match = FindMatches(
            rewritten.Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        Assert.Equal(expectBoolean, match.SubjectIsBoolean);
    }

    [Fact]
    public void ConflictingVisibleAlias_IsDiagnosedAndTheRewriterDoesNotThrow()
    {
        var lib = TrulicParser.Parse("module Probe.Lib\ntype Flag: Integer\n");
        var app = TrulicParser.Parse("""
            module Probe.App
            import Probe.Lib { Flag }
            type Flag: Boolean
            pure F(n: Flag): Integer {
              return match n {
                true => 1
                false => 2
              };
            }
            """);

        var duplicate = Assert.Single(
            SemanticAnalyzer.Analyze([lib, app]).Diagnostics,
            d => d.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.Contains("Flag", duplicate.Message, StringComparison.Ordinal);
        Assert.Equal(new SourceLocation(2, 1), duplicate.Location);

        var rewritten = UfcsRewriter.RewriteModule(app, allModules: [lib, app]);
        Assert.NotNull(rewritten);
    }

    [Theory]
    // The field owner declared in an IMPORTED module, in all three spellings
    // that feed the field index, plus the unfiltered import. An index that is
    // current-module-only cannot type the subject, and the emitted switch gets
    // its fallback back — CS8510 through EmitProject -> Roslyn.
    [InlineData("shape", "import Probe.Lib { Settings }", true)]
    [InlineData("entity", "import Probe.Lib { Settings }", true)]
    [InlineData("shape", "import Probe.Lib", true)]
    // The filter is honoured: a module imported WITHOUT exposing the type does
    // not contribute it, so nothing is typed from it.
    [InlineData("shape", "import Probe.Lib { Other }", false)]
    public void SubjectIsBoolean_ResolvesAFieldOwnerFromAnImportedModule(
        string kind, string import, bool expected)
    {
        var idField = kind == "entity" ? "  Id: Uuid\n" : "";
        var lib = TrulicParser.Parse(
            $"module Probe.Lib\n{kind} Settings {{\n{idField}  Enabled: Boolean\n}}\n"
            + "shape Other {\n  N: Integer\n}\n");
        var app = TrulicParser.Parse(
            $"module Probe.App\n{import}\n"
            + "pure Pick(s: Settings): Integer {\n"
            + "  return match s.Enabled {\n    true => 1\n    false => 2\n  };\n}\n");

        var rewritten = UfcsRewriter.RewriteModule(app, allModules: [lib, app]);
        var match = FindMatches(
            rewritten.Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        Assert.Equal(expected, match.SubjectIsBoolean);
    }

    [Theory]
    // The crossed grid: an imported owner whose field is typed by an alias the
    // import does NOT expose. An import filter gates the FIRST lookup of a name
    // the AUTHOR wrote, and nothing downstream of it. `Settings.Enabled: Flag`
    // is internal to `Settings`, so `Flag` resolves where it was DECLARED.
    [InlineData("direct", " { Settings }", true)]
    [InlineData("alias", " { Settings }", true)]
    [InlineData("alias", " { Settings, Flag }", true)]    // the filter admits Flag
    [InlineData("alias", "", true)]
    public void SubjectIsBoolean_UnfoldsAnImportedFieldTypeInItsDeclaringModule(
        string typing, string filter, bool expected)
    {
        var decls = typing == "direct"
            ? "shape Settings {\n  Enabled: Boolean\n}\n"
            : "type Flag: Boolean\nshape Settings {\n  Enabled: Flag\n}\n";
        var lib = TrulicParser.Parse("module Probe.Lib\n" + decls);
        var app = TrulicParser.Parse(
            $"module Probe.App\nimport Probe.Lib{filter}\n"
            + "pure Pick(s: Settings): Integer {\n"
            + "  return match s.Enabled {\n    true => 1\n    false => 2\n  };\n}\n");

        var rewritten = UfcsRewriter.RewriteModule(app, allModules: [lib, app]);
        var match = FindMatches(
            rewritten.Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        Assert.Equal(expected, match.SubjectIsBoolean);
    }

    [Fact]
    public void HiddenFieldTypeCannotBeAffectedByASameNamedConsumerAlias()
    {
        // THE INVARIANT, stated directly: a name the consumer
        // cannot spell must never affect the resolution of a name it wrote, and
        // vice versa. `Probe.Lib.Flag` is internal to `Settings`; `Probe.App`
        // declares an unrelated `Flag: Integer`. Neither may disturb the other.
        //
        // `Assert.False(SubjectIsBoolean)` would NOT be a conservative
        // assertion here. Declining also stops the `.Value` unwrap, so the
        // subject stays the WRAPPER and the literal patterns fail against it —
        // CS9135, which keeping the fallback has no bearing on. An
        // analyzer-level assertion cannot see that; the emit-backed twin in
        // `Trulic.Compiler.Tests.E2E` is what covers it.
        var lib = TrulicParser.Parse(
            "module Probe.Lib\ntype Flag: Boolean\nshape Settings {\n  Enabled: Flag\n}\n");
        var app = TrulicParser.Parse(
            "module Probe.App\nimport Probe.Lib { Settings }\n"
            + "type Flag: Integer\n"
            + "shape Local {\n  N: Flag\n}\n"
            + "pure Pick(s: Settings): Integer {\n"
            + "  return match s.Enabled {\n    true => 1\n    false => 2\n  };\n}\n"
            + "pure Count(l: Local): Integer {\n"
            + "  return match l.N {\n    1 => 1\n    _ => 2\n  };\n}\n");

        var rewritten = UfcsRewriter.RewriteModule(app, allModules: [lib, app]);
        var functions = rewritten.Declarations.OfType<FunctionDecl>().ToList();

        // The imported field resolves through ITS module: Boolean.
        var imported = FindMatches(functions.Single(f => f.Name == "Pick").Body!).Single();
        Assert.True(imported.SubjectIsBoolean);

        // The consumer's own alias is untouched by it: still Integer, still not
        // Boolean. Asserted in both directions so the test cannot pass by the
        // two simply never meeting.
        var own = FindMatches(functions.Single(f => f.Name == "Count").Body!).Single();
        Assert.False(own.SubjectIsBoolean);
    }

    [Fact]
    public void SubjectIsBoolean_PrefersALocalFieldOwnerOverAnImportedOne()
    {
        // First-wins, so a local declaration shadows an imported one of the same
        // name. The two differ in the FIELD's type, which is the only input the
        // answer reads, so this fails if the imported one is taken.
        var lib = TrulicParser.Parse(
            "module Probe.Lib\nshape Settings {\n  Enabled: Integer\n}\n");
        var app = TrulicParser.Parse(
            "module Probe.App\nimport Probe.Lib { Settings }\n"
            + "shape Settings {\n  Enabled: Boolean\n}\n"
            + "pure Pick(s: Settings): Integer {\n"
            + "  return match s.Enabled {\n    true => 1\n    false => 2\n  };\n}\n");

        var rewritten = UfcsRewriter.RewriteModule(app, allModules: [lib, app]);
        var match = FindMatches(
            rewritten.Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        Assert.True(match.SubjectIsBoolean);
    }

    [Fact]
    public void SubjectIsBoolean_IsNeverSetByTheParser()
    {
        // The annotation is derived, so a tree that has not been through the
        // rewriter must not carry it — any consumer reading a parsed AST gets
        // the conservative answer rather than a stale one.
        var module = TrulicParser.Parse("""
            module Test.Parsed
            pure F(n: Boolean): Integer {
              return match n {
                true => 1
                false => 2
              };
            }
            """);
        var parsed = FindMatches(module.Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        Assert.False(parsed.SubjectIsBoolean);
    }

    // -----------------------------------------------------------------------
    // The closing boundary
    // -----------------------------------------------------------------------

    [Theory]
    // Both literals close the match at the LATER of the two, in either order.
    [InlineData("true => 1\nfalse => 2", 1)]
    [InlineData("false => 1\ntrue => 2", 1)]
    [InlineData("true => 1\n_ when p => 3\nfalse => 2", 2)]
    // An unguarded wildcard closes it wherever it appears.
    [InlineData("true => 1\n_ => 2\nfalse => 3", 1)]
    // Nothing closes a half-covered domain, and a GUARD never closes anything:
    // when it is false the arm does not fire, so it cannot count towards the
    // cover.
    [InlineData("true => 1", -1)]
    [InlineData("true => 1\nfalse when p => 2", -1)]
    [InlineData("true when p => 1\nfalse when p => 2", -1)]
    [InlineData("true => 1\n_ when p => 2", -1)]
    public void ClosingArmIndex_IsTheArmAtWhichTheBooleanDomainIsCovered(string arms, int expected)
    {
        var source = "module Test.Close\npure F(n: Boolean, p: Boolean): Integer {\n"
            + "  return match n {\n" + arms + "\n};\n}\n";
        Assert.Equal(expected, MatchArmSubsumption.ClosingArmIndex(RewrittenMatch(source)));
    }

    [Theory]
    // A subject the rewriter can type, one it cannot, and one that is not
    // Boolean at all. The boundary is a function of the TYPED tree, so the
    // assertion is that every consumer sees that tree — not that the answer is
    // type-free.
    [InlineData("module T\npure F(n: Boolean, p: Boolean): Integer {\n  return match n {\n    true => 1\n    false => 2\n    _ when p => 3\n  };\n}\n", 1)]
    [InlineData("module T\npure F(n: Integer, p: Boolean): Integer {\n  return match n {\n    true => 1\n    false => 2\n    _ when p => 3\n  };\n}\n", -1)]
    [InlineData("module T\npure F(n: Integer, p: Boolean): Integer {\n  return match n {\n    1 => 1\n    _ => 2\n    _ when p => 3\n  };\n}\n", 1)]
    [InlineData("module T\npure F(n: Boolean, p: Boolean): Integer {\n  return match n {\n    true => 1\n    _ when p => 3\n  };\n}\n", -1)]
    public void ClosingArmIndex_ReadsTheTypedTree(string source, int expected)
    {
        var rewritten = UfcsRewriter.RewriteModule(TrulicParser.Parse(source));
        var match = FindMatches(
            rewritten.Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        Assert.Equal(expected, MatchArmSubsumption.ClosingArmIndex(match));
    }

    [Fact]
    public void SubjectAnnotation_MovesTheEmittedArmSet_SoItBelongsInTheLogicHash()
    {
        // The annotation cannot be excluded from the Logic Hash: the type gate
        // on `ClosingArmIndex` means flipping the annotation moves the LIVE ARM
        // SET, which moves arm INDICES, which are the branch-outcome ids every
        // trace and coverage claim is fingerprinted over. Asserted in both
        // directions so it cannot pass by the annotation being inert.
        var module = TrulicParser.Parse("""
            module Test.Gate
            pure F(n: Boolean, p: Boolean): Integer {
              return match n {
                true => 1
                false => 2
                _ when p => 3
              };
            }
            """);
        var off = FindMatches(module.Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        var on = off with { SubjectIsBoolean = true };

        Assert.Equal([0, 1, 2], MatchArmSubsumption.LiveArms(off).Select(a => a.Index));
        Assert.Equal([0, 1], MatchArmSubsumption.LiveArms(on).Select(a => a.Index));
        Assert.False(MatchArmSubsumption.ExhaustsEmittedSwitch(off));
        Assert.True(MatchArmSubsumption.ExhaustsEmittedSwitch(on));

        // ... and the hash follows it, so a cached claim cannot be replayed
        // across a change that moves the arms.
        Assert.NotEqual(LogicHasher.NodeHash(off), LogicHasher.NodeHash(on));
    }

    [Fact]
    public void IllTypedSubject_ProducesNoUnreachableWarning_AndKeepsEveryArm()
    {
        // The round-4 P1: two unguarded literal arms do NOT close a match whose
        // subject is not Boolean. The analyzer must stay silent — a warning here
        // told the author, in the editor, to delete an arm that is the only one
        // that can ever fire — and the emitter must keep the arm. The program's
        // real error is elsewhere — a Boolean pattern over an Integer subject —
        // and being broken elsewhere never made this claim true. That error is
        // reported by TRULIC2101 (#642), and declaring it here pins the
        // separation: the ill-typed arm draws the type diagnostic and the
        // unreachability claim stays empty. `alsoExpected` is asserted in both
        // directions by the helper, so this is a retirement of #642's gap on
        // this exact fixture, not a filter over it.
        var source = """
            module Test.IllTyped
            pure F(n: Integer): Integer {
              return match n {
                true => 1
                false => 2
                _ => 3
              };
            }
            """;
        Assert.Empty(UnreachableArmWarnings(
            source, alsoExpected: DiagnosticCodes.LiteralPatternTypeMismatch));

        var rewritten = UfcsRewriter.RewriteModule(TrulicParser.Parse(source));
        var match = FindMatches(
            rewritten.Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        Assert.False(match.SubjectIsBoolean);
        // The boundary is the trailing WILDCARD at index 2 — the only thing
        // that genuinely closes this match — not the literal pair at index 1.
        Assert.Equal(2, MatchArmSubsumption.ClosingArmIndex(match));
        Assert.Equal([0, 1, 2], MatchArmSubsumption.LiveArms(match).Select(a => a.Index));
    }

    // -----------------------------------------------------------------------
    // What the emitter asks
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("true => 1\nfalse => 2", true)]
    [InlineData("true => 1\nfalse => 2\n_ when p => 3", true)]
    [InlineData("true => 1\n_ => 2", true)]
    [InlineData("true => 1", false)]
    [InlineData("true => 1\nfalse when p => 2", false)]
    [InlineData("_ when p => 1", false)]
    public void ExhaustsEmittedSwitch_DecidesWhetherTheFallbackIsSynthesised(string arms, bool expected)
    {
        var source = "module Test.Exhaust\npure F(n: Boolean, p: Boolean): Integer {\n"
            + "  return match n {\n" + arms + "\n};\n}\n";
        Assert.Equal(expected, MatchArmSubsumption.ExhaustsEmittedSwitch(RewrittenMatch(source)));
    }

    [Fact]
    public void ExhaustsEmittedSwitch_IsFalseForAFullVariantCover()
    {
        // A union cover closes the match in Trulic but NOT in C#: the arms are
        // type patterns over the backing records and `_` still catches null, so
        // the fallback stays reachable and load-bearing. Pinned because the
        // owner's Trulic-level answer (`ClosedByUnguardedArms` with the variant
        // set) is deliberately not the one the emitter asks.
        var source = """
            module Test.Union
            union Status {
              Draft
              Active
            }
            pure F(s: Status): Integer {
              return match s {
                Draft => 1
                Active => 2
              };
            }
            """;
        var match = RewrittenMatch(source);
        Assert.False(MatchArmSubsumption.ExhaustsEmittedSwitch(match));
        // ... while the Trulic-level question, asked with the domain, says the
        // match IS total. The two answers differ by design.
        Assert.True(MatchArmSubsumption.ClosedByUnguardedArms(
            match, ["Draft", "Active"], subjectIsBoolean: false));
    }

    // -----------------------------------------------------------------------
    // The analyzer half: codegen must never drop an unflagged arm
    // -----------------------------------------------------------------------

    private static List<Diagnostic> UnreachableArmWarnings(
        string source, ModuleDecl? imported = null, params string[] alsoExpected)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        if (imported is not null)
        {
            var lib = new SymbolTable(imported.Name);
            lib.Register(imported);
            foreach (var import in module.Imports)
                symbols.ImportFrom(lib, import);
        }
        // Symbol table AND module set, mirroring what `SemanticAnalyzer` hands
        // the rewrite. A helper that passed only the table would test a call
        // shape production does not make.
        var rewritten = UfcsRewriter.RewriteModule(
            module,
            symbols,
            allModules: imported is null ? [module] : [imported, module]);
        var all = TransitionAnalyzer.CheckMatchExhaustiveness(rewritten, symbols).ToList();
        // The filter must hide NOTHING. Every caller asserts over the returned
        // list, so a fixture that started also drawing TRULIC2097 / TRULIC2077 /
        // TRULIC2086 would keep every one of them green while the analyzer said
        // something new about the very match under test. Asserted once here
        // rather than at each call site, so the whole class is a complete-set
        // claim about this analyzer's output.
        var other = all
            .Where(d => d.Code != DiagnosticCodes.UnreachableMatchArm)
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}) {d.Message}")
            .ToList();
        var unexpected = other
            .Where(o => !alsoExpected.Any(code => o.StartsWith(code, StringComparison.Ordinal)))
            .ToList();
        Assert.True(unexpected.Count == 0,
            "CheckMatchExhaustiveness reported diagnostics beyond TRULIC2049 and the codes this "
            + "fixture declares, which every assertion in this class filters away:\n  "
            + string.Join("\n  ", unexpected));
        // …and a declared code that stopped arriving is equally a change: the
        // fixture would no longer be the shape it claims to be.
        foreach (var code in alsoExpected)
        {
            Assert.True(other.Any(o => o.StartsWith(code, StringComparison.Ordinal)),
                $"This fixture declares it also draws {code}, but the analyzer no longer reports "
                + "it — the fixture is not exercising the shape it was written for.");
        }
        return all.Where(d => d.Code == DiagnosticCodes.UnreachableMatchArm).ToList();
    }

    [Fact]
    public void ArmAfterABooleanPair_IsReportedUnreachable()
    {
        var diag = Assert.Single(UnreachableArmWarnings("""
            module Test.Dead
            pure F(n: Boolean, p: Boolean): Integer {
              return match n {
                true => 1
                false => 2
                _ when p => 3
              };
            }
            """));

        Assert.Equal("TRULIC2049", diag.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        // The message must name the dead arm's position and why it is dead, so
        // the author can find the arm to delete.
        Assert.Equal(
            "Match arm 3 is unreachable because arms 1-2 already cover both Boolean values (true and false)",
            diag.Message);
        Assert.Equal(6, diag.Location.Line);
    }

    [Fact]
    public void AliasSubject_AnswersTheSame_WhereverTheAliasIsDeclared()
    {
        // A missed warning on the imported spelling would not be conservative:
        // the same unresolved subject also feeds `ContractValidator`, so
        // `RequiredDistinctTraces` would be computed over arms codegen removes
        // and the imported spelling would FAIL analysis with TRULIC3005
        // — 4 traces demanded of a body the emitted switch runs in 2 — while
        // the local spelling passes. A diagnostic that fires only because a
        // declaration moved modules is not conservative.
        //
        // The rule the two spellings must obey is that they are the same
        // program, so the assertion is equality, not a count: where a module
        // declares an alias cannot change what is said about code that uses it.
        const string Body = """
            pure F(n: Flag, p: Boolean): Integer {
              return match n {
                true => 1
                false => 2
                _ when p => 3
              };
            }
            """;

        var imported = UnreachableArmWarnings(
            "module Test.Imported\nimport Test.Lib { Flag }\n" + Body,
            TrulicParser.Parse("module Test.Lib\ntype Flag: Boolean\n"));
        var local = UnreachableArmWarnings("module Test.Local\ntype Flag: Boolean\n" + Body);

        Assert.Equal(local.Count, imported.Count);
        // ... and not equal by both being empty, which is how the old gap would
        // have satisfied an equality assertion.
        Assert.Single(local);
    }

    [Fact]
    public void CallSubject_AnswersTheSame_HoweverTheCallIsSpelled()
    {
        // The SPELLING dual of the test above. `Read(s)` and
        // `s.Read()` are the same call; the second parses as a CallExpr whose
        // target is a member access and only becomes the first once the rewrite
        // lowers it. Typing the subject BEFORE that lowering answers the two
        // spellings differently — and, exactly as with the imported alias, the
        // silent half is not the safe half: the same unresolved subject leaves
        // the emitted switch carrying an unreachable `_ => throw` (CS8510) and
        // feeds the trace-count contract arms codegen removes.
        //
        // Asserted as equality between spellings, plus a non-vacuity check, so
        // "both silent" cannot pass for agreement.
        const string Decls = """
            shape Settings {
              Enabled: Boolean
            }
            pure Read(s: Settings): Boolean {
              return s.Enabled;
            }
            """;
        const string Arms = """
                true => 1
                false => 2
                _ when p => 3
              };
            }
            """;

        var direct = UnreachableArmWarnings(
            "module Test.DirectSpelling\n" + Decls
            + "\npure F(s: Settings, p: Boolean): Integer {\n  return match Read(s) {\n" + Arms);
        var ufcs = UnreachableArmWarnings(
            "module Test.UfcsSpelling\n" + Decls
            + "\npure F(s: Settings, p: Boolean): Integer {\n  return match s.Read() {\n" + Arms);

        Assert.Equal(direct.Count, ufcs.Count);
        Assert.Single(direct);
        // The same arm, for the same reason — not merely the same count.
        Assert.Equal(direct[0].Message, ufcs[0].Message);
        Assert.Equal(
            "Match arm 3 is unreachable because arms 1-2 already cover both Boolean values (true and false)",
            ufcs[0].Message);
    }

    /// <summary>
    /// A lowercase name at the top of an arm binds the whole value (#1241,
    /// D16), so it closes the match as `_` does, and the warning says so in
    /// those words, over any subject: not the Boolean pair's wording.
    /// </summary>
    [Theory]
    [InlineData("Integer", "1", "m")]
    [InlineData("Boolean", "true", "flag")]
    [InlineData("String", "\"a\"", "s")]
    public void ArmAfterATopBinder_IsUnreachable_InTheBindersOwnWords(string type, string literal, string binder)
    {
        var diag = Assert.Single(UnreachableArmWarnings($$"""
            module Test.DeadBinder
            pure F(n: {{type}}): Integer {
              return match n {
                {{literal}} => 1
                {{binder}} => 2
                _ => 3
              };
            }
            """));

        Assert.Equal(
            $"Match arm 3 is unreachable because arm 2 binds '{binder}', which matches all values",
            diag.Message);
    }

    /// <summary>The error path: a guarded binder can fail to fire, so it
    /// closes nothing and the arm after it stays reachable.</summary>
    [Fact]
    public void ArmAfterAGuardedTopBinder_StaysReachable()
    {
        Assert.Empty(UnreachableArmWarnings("""
            module Test.LiveBinder
            pure F(n: Integer): Integer {
              return match n {
                m when m > 1 => 2
                _ => 3
              };
            }
            """));
    }

    [Fact]
    public void ArmAfterAWildcard_KeepsItsOwnWording()
    {
        // The wildcard closer's message is unchanged by #602 — the two closers
        // report different reasons through the same code.
        var diag = Assert.Single(UnreachableArmWarnings("""
            module Test.DeadWildcard
            pure F(n: Boolean): Integer {
              return match n {
                true => 1
                _ => 2
                false => 3
              };
            }
            """));

        Assert.Equal(
            "Match arm 3 is unreachable because arm 2 is a wildcard (_) that matches all values",
            diag.Message);
    }

    [Theory]
    // Each row declares the OTHER codes its shape legitimately draws, so the
    // TRULIC2049 filter hides nothing: a guarded-only closure is genuinely a
    // TRULIC2097, and a row that stopped drawing one it declares has stopped
    // being the shape it was written for.
    // Nothing after the closer: the pair IS the last thing in the match.
    [InlineData("true => 1\nfalse => 2")]
    // The pair completes on the LAST arm, so the guarded arm between them is
    // still reachable — a false positive here would flag working code.
    [InlineData("true => 1\n_ when p => 3\nfalse => 2")]
    // Half a domain closes nothing.
    [InlineData("true => 1\n_ when p => 2", "TRULIC2097")]
    // A guarded literal may fail to fire, so the pair never completes.
    [InlineData("true when p => 1\nfalse => 2\n_ => 3")]
    public void ReachableArms_ProduceNoUnreachableWarning(string arms, params string[] alsoExpected)
    {
        var source = "module Test.Silence\npure F(n: Boolean, p: Boolean): Integer {\n"
            + "  return match n {\n" + arms + "\n};\n}\n";
        Assert.Empty(UnreachableArmWarnings(source, imported: null, alsoExpected));
    }

    [Fact]
    public void BooleanLiteralArms_OverANonBooleanSubject_ProduceNoUnreachableWarning()
    {
        // The closer is gated on the subject's type, not on the arms' shape: a
        // union subject whose variants happen to be named `True`/`False` covers
        // nothing Boolean, and a later arm stays live.
        Assert.Empty(UnreachableArmWarnings("""
            module Test.NotBoolean
            union Tri {
              Yes
              No
              Maybe
            }
            pure F(t: Tri, p: String): Integer {
              return match t {
                Yes => 1
                No => 2
                _ when p == "y" => 3
              };
            }
            """,
            imported: null,
            // The shape's own diagnostics: a guarded arm cannot close the
            // match, and `Maybe` is uncovered. Declared so the TRULIC2049
            // filter is not hiding them.
            "TRULIC2097", "TRULIC2077"));
    }

    // -----------------------------------------------------------------------
    // Determinability of the arm-derived counts (#602)
    // -----------------------------------------------------------------------

    /// <summary>
    /// The differential the trace-coverage checker rests on. One module, two
    /// module sets: with the alias's declaring module present the subject types
    /// and the count is determined; without it the SAME source is unanswerable.
    /// Asserting only one half would pass against a predicate stuck on either
    /// constant.
    /// </summary>
    [Fact]
    public void BooleanClosureUndetermined_SeparatesAResolvedAliasFromAnUnresolvedOne()
    {
        var lib = TrulicParser.Parse("module Det.Lib\n\ntype Flag: Boolean\n");
        var app = TrulicParser.Parse(
            "module Det.App\n\nimport Det.Lib { Flag }\n\n"
            + "pure F(n: Flag, p: Boolean): Integer {\n"
            + "  return match n {\n    true => 1\n    false => 2\n    _ when p => 3\n  };\n}\n");

        var withLib = FindMatches(UfcsRewriter.RewriteModule(app, allModules: [lib, app])
            .Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        Assert.True(withLib.SubjectIsBoolean);
        Assert.False(MatchArmSubsumption.BooleanClosureUndetermined(withLib));

        var withoutLib = FindMatches(UfcsRewriter.RewriteModule(app, allModules: [app])
            .Declarations.OfType<FunctionDecl>().Single().Body!).Single();
        Assert.False(withoutLib.SubjectIsBoolean);
        Assert.True(MatchArmSubsumption.BooleanClosureUndetermined(withoutLib));
    }

    [Theory]
    // An untyped subject only makes the arm set unanswerable where the Boolean
    // pair would have MOVED the boundary. An unguarded wildcard closes the
    // match whatever the subject is...
    [InlineData("true => 1\n_ => 2\nfalse => 3", false)]
    // ...as does having no Boolean pair to close with: half a domain, a guarded
    // half, or no Boolean literals at all leave the boundary where it was.
    [InlineData("true => 1\n_ when p => 2", false)]
    [InlineData("true => 1\nfalse when p => 2", false)]
    [InlineData("1 => 1\n2 => 2", false)]
    // Only the shape whose boundary the typing decides is undetermined.
    [InlineData("true => 1\nfalse => 2\n_ when p => 3", true)]
    public void BooleanClosureUndetermined_OnlyWhereTheTypingMovesTheBoundary(
        string arms, bool expected)
    {
        // `Marker` is declared nowhere in the set, so the rewrite cannot type
        // the subject and `SubjectIsBoolean` stays false for every row.
        var source = "module Det.Untyped\n\nimport Det.Absent { Marker }\n\n"
            + "pure F(n: Marker, p: Boolean): Integer {\n"
            + "  return match n {\n" + arms + "\n};\n}\n";
        var match = RewrittenMatch(source);
        Assert.False(match.SubjectIsBoolean);
        Assert.Equal(expected, MatchArmSubsumption.BooleanClosureUndetermined(match));
    }

    /// <summary>
    /// The function-level lift, and the reason it is worth having: the SAME
    /// unresolved subject makes one function unanswerable and leaves its
    /// neighbour — which never asks the question — fully determined. A
    /// module-wide predicate cannot express that difference.
    /// </summary>
    [Fact]
    public void RequiredTracesAreDetermined_IsPerFunction_NotPerModule()
    {
        var module = UfcsRewriter.RewriteModule(TrulicParser.Parse(
            "module Det.Mixed\n\nimport Det.Absent { Marker }\n\n"
            + "pure Asks(n: Marker, p: Boolean, q: Boolean): Integer {\n"
            + "  return match n {\n    true => 1\n    false => 2\n    _ when p && q => 3\n  };\n}\n"
            + "pure DoesNot(k: Integer): Integer {\n"
            + "  if (k > 10) { return 2; }\n  return 1;\n}\n"));

        FunctionDecl Function(string name) => module.Declarations.OfType<FunctionDecl>()
            .Single(f => string.Equals(f.Name, name, StringComparison.Ordinal));

        Assert.False(ComplexityAnalyzer.RequiredTracesAreDetermined(Function("Asks")));
        Assert.True(ComplexityAnalyzer.RequiredTracesAreDetermined(Function("DoesNot")));
    }

    /// <summary>
    /// A body with no <c>match</c> at all is always determined — nothing in the
    /// TCC walk other than the Boolean closer depends on a resolved type, so a
    /// partial module set must not cost these functions their check.
    /// </summary>
    [Fact]
    public void RequiredTracesAreDetermined_IsTrueForABodyWithNoMatch()
    {
        var module = UfcsRewriter.RewriteModule(TrulicParser.Parse(
            "module Det.NoMatch\n\nimport Det.Absent { Marker }\n\n"
            + "pure Rank(k: Integer): Integer {\n"
            + "  if (k > 100) { return 4; }\n  if (k > 50) { return 3; }\n"
            + "  if (k > 25) { return 2; }\n  if (k > 0) { return 1; }\n  return 0;\n}\n"));
        Assert.True(ComplexityAnalyzer.RequiredTracesAreDetermined(
            module.Declarations.OfType<FunctionDecl>().Single()));
    }
}
