using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Pins the <c>ClaimDescriptors</c> field the manifest emits beside
/// <c>VerifyEntries</c> (ADR-0024). A consumer that reads the manifest alone
/// can discharge the <c>verify</c> tier and nothing else; without a descriptor
/// per <c>proof</c> / <c>conjecture</c> claim it reports a green result that
/// silently omits a whole verification tier.
/// <para>
/// Every assertion here pins the WHOLE emitted field — the region from the
/// field declaration through its closing brace — rather than a substring, so a
/// mutation to any name, literal, line, column, kind, or target fails. The
/// surrounding manifest (the verify rows themselves) stays pinned by
/// <see cref="ManifestEmitterGoldenTests"/>, whose golden also carries the
/// empty-descriptor form for a verify-only module.
/// </para>
/// </summary>
public class ManifestClaimDescriptorTests
{
    private static string EmitManifest(string source)
    {
        var module = TrulicParser.Parse(source);
        var outputs = ManifestEmitter.Emit(module).ToList();
        Assert.Single(outputs);
        // Emission uses Environment.NewLine; normalise so the expected blocks
        // below are checkout- and platform-independent.
        return outputs[0].SourceText.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private const string FieldHeader =
        "    public static readonly global::System.Collections.Generic.IReadOnlyList<global::Trulic.Runtime.Verification.ClaimDescriptor> ClaimDescriptors = new global::Trulic.Runtime.Verification.ClaimDescriptor[]";
    private const string ClaimDescriptorConstruction = "new global::Trulic.Runtime.Verification.ClaimDescriptor(";
    private const string VerifyEntryConstruction = "new global::Trulic.Runtime.Verification.VerifyEntry(";

    /// <summary>
    /// The whole emitted <c>ClaimDescriptors</c> field, from its declaration
    /// through the closing <c>};</c>, so the comparison is over the complete
    /// region and not a fragment of it.
    /// </summary>
    private static string ClaimDescriptorsField(string code)
    {
        var start = code.IndexOf(FieldHeader, StringComparison.Ordinal);
        Assert.True(start >= 0,
            "Manifest emitted no ClaimDescriptors field. Emitted:\n" + code);
        var terminator = code.IndexOf("\n    };", start, StringComparison.Ordinal);
        Assert.True(terminator >= 0,
            "ClaimDescriptors field is unterminated. Emitted:\n" + code);
        return code[start..(terminator + "\n    };".Length)];
    }

    private static int Occurrences(string haystack, string needle)
    {
        var count = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0;
             i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }

    /// <summary>Claims declared in the source, counted off the AST — the other
    /// side of every count assertion below comes from the emitted text, so
    /// neither side is derived from the other.</summary>
    private static int DeclaredClaimCount(string source) =>
        TrulicParser.Parse(source).Declarations.OfType<FunctionDecl>()
            .Sum(f => f.ProofBlocks.Count + f.ConjectureBlocks.Count);

    // -----------------------------------------------------------------------
    // proof
    // -----------------------------------------------------------------------

    [Fact]
    public void ProofBlock_EmitsDescriptor_WithNameFileLineColumnBlockKindAndTarget()
    {
        const string Source = """
            module Test.Claims

            pure Double(n: Integer): Integer
              verify "doubles" {
                (2) == 4
              }
              proof "doubling equals self addition" forall (n) where n >= 0 && n <= 100 {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """;

        var code = EmitManifest(Source);

        Assert.Equal(
            FieldHeader + "\n"
            + "    {\n"
            + "        " + ClaimDescriptorConstruction + "\n"
            + "            Name: \"proof_Double_doubling_equals_self_addition\",\n"
            + "            SourceFile: \"\",\n"
            + "            Line: 7,\n"
            + "            Column: 3,\n"
            + "            Block: \"doubling equals self addition\",\n"
            + "            Kind: global::Trulic.Runtime.Verification.ClaimKind.Proof,\n"
            + "            TargetFunction: \"Test.Claims.Double\"),\n"
            + "    };",
            ClaimDescriptorsField(code));
    }

    /// <summary>
    /// The source file is stamped onto every descriptor, exactly as it is onto
    /// every verify entry — a descriptor without one cannot be navigated to.
    /// </summary>
    [Fact]
    public void ProofDescriptor_CarriesTheSourceFileTheEmitterWasGiven()
    {
        var module = TrulicParser.Parse("""
            module Test.Claims

            pure Double(n: Integer): Integer
              proof "doubles" forall (n) {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """);

        var code = ManifestEmitter.Emit(module, [], sourceFile: "src/Claims.trulic")
            .Single().SourceText.Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Equal(
            FieldHeader + "\n"
            + "    {\n"
            + "        " + ClaimDescriptorConstruction + "\n"
            + "            Name: \"proof_Double_doubles\",\n"
            + "            SourceFile: \"src/Claims.trulic\",\n"
            + "            Line: 4,\n"
            + "            Column: 3,\n"
            + "            Block: \"doubles\",\n"
            + "            Kind: global::Trulic.Runtime.Verification.ClaimKind.Proof,\n"
            + "            TargetFunction: \"Test.Claims.Double\"),\n"
            + "    };",
            ClaimDescriptorsField(code));
    }

    // -----------------------------------------------------------------------
    // conjecture
    // -----------------------------------------------------------------------

    [Fact]
    public void ConjectureBlock_EmitsDescriptor_WithNameFileLineColumnBlockKindAndTarget()
    {
        const string Source = """
            module Test.Claims

            pure Add(a: Decimal, b: Decimal): Decimal
              verify "adds" {
                (1.0, 2.0) == 3.0
              }
              conjecture "addition commutes" forall (a, b) {
                (a, b) == it(b, a)
              }
            {
              return a + b;
            }
            """;

        var code = EmitManifest(Source);

        Assert.Equal(
            FieldHeader + "\n"
            + "    {\n"
            + "        " + ClaimDescriptorConstruction + "\n"
            + "            Name: \"conjecture_Add_addition_commutes\",\n"
            + "            SourceFile: \"\",\n"
            + "            Line: 7,\n"
            + "            Column: 3,\n"
            + "            Block: \"addition commutes\",\n"
            + "            Kind: global::Trulic.Runtime.Verification.ClaimKind.Conjecture,\n"
            + "            TargetFunction: \"Test.Claims.Add\"),\n"
            + "    };",
            ClaimDescriptorsField(code));
    }

    // -----------------------------------------------------------------------
    // Ordering, multiplicity, and the one-descriptor-per-BLOCK rule
    // -----------------------------------------------------------------------

    /// <summary>
    /// The verification runtime reports ONE result per claim block, not one per
    /// assertion inside it (<c>ProofConjectureDispatcher</c> loops over blocks).
    /// A descriptor that split per assertion would name rows the runtime never
    /// produces, so a consumer could never reconcile them.
    /// </summary>
    [Fact]
    public void ClaimBlockWithSeveralAssertions_EmitsExactlyOneDescriptor()
    {
        const string Source = """
            module Test.Claims

            pure Add(a: Decimal, b: Decimal): Decimal
              proof "algebra" forall (a, b) {
                (a, b) == it(b, a)
                (a, 0.0) == a
              }
            {
              return a + b;
            }
            """;

        var code = EmitManifest(Source);

        Assert.Equal(1, DeclaredClaimCount(Source));
        Assert.Equal(1, Occurrences(code, ClaimDescriptorConstruction));
        Assert.Equal(
            FieldHeader + "\n"
            + "    {\n"
            + "        " + ClaimDescriptorConstruction + "\n"
            + "            Name: \"proof_Add_algebra\",\n"
            + "            SourceFile: \"\",\n"
            + "            Line: 4,\n"
            + "            Column: 3,\n"
            + "            Block: \"algebra\",\n"
            + "            Kind: global::Trulic.Runtime.Verification.ClaimKind.Proof,\n"
            + "            TargetFunction: \"Test.Claims.Add\"),\n"
            + "    };",
            ClaimDescriptorsField(code));
    }

    /// <summary>
    /// Descriptors follow declaration order, proofs before conjectures within
    /// each function — the order <c>ProofConjectureDispatcher</c> walks, so the
    /// descriptor list and the runtime's result list line up.
    /// </summary>
    [Fact]
    public void SeveralClaimsAcrossFunctions_EmitInDeclarationOrder_ProofsBeforeConjectures()
    {
        const string Source = """
            module Test.Claims

            pure Double(n: Integer): Integer
              conjecture "grows" forall (n) where n > 0 {
                (n) > n
              }
              proof "doubles" forall (n) {
                (n) == n + n
              }
            {
              return n * 2;
            }

            pure Negate(n: Integer): Integer
              proof "involutive" forall (n) {
                (n) == 0 - n
              }
            {
              return 0 - n;
            }
            """;

        var code = EmitManifest(Source);

        Assert.Equal(3, DeclaredClaimCount(Source));
        Assert.Equal(
            FieldHeader + "\n"
            + "    {\n"
            + "        " + ClaimDescriptorConstruction + "\n"
            + "            Name: \"proof_Double_doubles\",\n"
            + "            SourceFile: \"\",\n"
            + "            Line: 7,\n"
            + "            Column: 3,\n"
            + "            Block: \"doubles\",\n"
            + "            Kind: global::Trulic.Runtime.Verification.ClaimKind.Proof,\n"
            + "            TargetFunction: \"Test.Claims.Double\"),\n"
            + "        " + ClaimDescriptorConstruction + "\n"
            + "            Name: \"conjecture_Double_grows\",\n"
            + "            SourceFile: \"\",\n"
            + "            Line: 4,\n"
            + "            Column: 3,\n"
            + "            Block: \"grows\",\n"
            + "            Kind: global::Trulic.Runtime.Verification.ClaimKind.Conjecture,\n"
            + "            TargetFunction: \"Test.Claims.Double\"),\n"
            + "        " + ClaimDescriptorConstruction + "\n"
            + "            Name: \"proof_Negate_involutive\",\n"
            + "            SourceFile: \"\",\n"
            + "            Line: 15,\n"
            + "            Column: 3,\n"
            + "            Block: \"involutive\",\n"
            + "            Kind: global::Trulic.Runtime.Verification.ClaimKind.Proof,\n"
            + "            TargetFunction: \"Test.Claims.Negate\"),\n"
            + "    };",
            ClaimDescriptorsField(code));
    }

    /// <summary>
    /// A claim label collapses to an identifier the same way the verification
    /// runtime collapses it (<c>ProofConjectureDispatcher.Sanitize</c>): every
    /// non-alphanumeric character becomes <c>_</c>. The label itself is carried
    /// verbatim in <c>Block</c>.
    /// </summary>
    [Fact]
    public void ClaimLabelWithPunctuation_SanitisesTheNameAndKeepsTheBlockVerbatim()
    {
        const string Source = """
            module Test.Claims

            pure Abs(n: Integer): Integer
              proof "n >= 0 => f(n) == n" forall (n) where n >= 0 {
                (n) == n
              }
            {
              return n;
            }
            """;

        var code = EmitManifest(Source);

        Assert.Equal(
            FieldHeader + "\n"
            + "    {\n"
            + "        " + ClaimDescriptorConstruction + "\n"
            + "            Name: \"proof_Abs_n____0____f_n_____n\",\n"
            + "            SourceFile: \"\",\n"
            + "            Line: 4,\n"
            + "            Column: 3,\n"
            + "            Block: \"n >= 0 => f(n) == n\",\n"
            + "            Kind: global::Trulic.Runtime.Verification.ClaimKind.Proof,\n"
            + "            TargetFunction: \"Test.Claims.Abs\"),\n"
            + "    };",
            ClaimDescriptorsField(code));
    }

    // -----------------------------------------------------------------------
    // Scope: verify rows are NOT duplicated as descriptors
    // -----------------------------------------------------------------------

    /// <summary>
    /// The accidental-duplication guard. A <c>verify</c> row keeps its full
    /// <c>VerifyEntries</c> treatment — the manifest can run it — and must
    /// never also appear as a descriptor, which would make a consumer report
    /// the same claim twice, once green and once skipped.
    /// </summary>
    [Fact]
    public void VerifyOnlyModule_EmitsEmptyClaimDescriptors_AndKeepsItsVerifyEntries()
    {
        const string Source = """
            module Test.Claims

            pure Double(n: Integer): Integer
              verify "doubles" {
                (2) == 4
                (3) == 6
              }
            {
              return n * 2;
            }
            """;

        var code = EmitManifest(Source);

        Assert.Equal(0, DeclaredClaimCount(Source));
        Assert.Equal(0, Occurrences(code, ClaimDescriptorConstruction));
        Assert.Equal(2, Occurrences(code, VerifyEntryConstruction));
        Assert.Equal(FieldHeader + "\n    {\n    };", ClaimDescriptorsField(code));
    }

    /// <summary>
    /// Whole-module verification conditions (check satisfiability, rejection
    /// completeness, match exhaustiveness, invariant preservation, decision
    /// tables) are synthesised at discharge time and carry no source span, so
    /// they are not descriptors (ADR-0024). This fixture is dense in exactly
    /// the constructs that generate them and declares no claim block; the
    /// descriptor list must stay empty while the manifest is still emitted.
    /// </summary>
    [Fact]
    public void ModuleVcBearingConstructs_ProduceNoDescriptors()
    {
        const string Source = """
            module Test.ModuleVc

            union Grade {
              Low
              High
            }

            error RateError {
              Negative
              TooLarge
            }

            shape Quote {
              Amount: Decimal
            }

            pure Classify(n: Integer): Grade
              verify "classifies" {
                (1) == Grade.Low
              }
            {
              return match n {
                _ when n < 10 => Grade.Low
                _ => Grade.High
              };
            }

            pure Rate(amount: Decimal): Decimal
              rejects RateError
              check amount >= 0.0 rejects RateError.Negative
              check amount <= 100.0 rejects RateError.TooLarge
              verify "rates" {
                (10.0) == 10.0
              }
            {
              return amount;
            }
            """;

        var code = EmitManifest(Source);

        Assert.Equal(0, DeclaredClaimCount(Source));
        Assert.Equal(0, Occurrences(code, ClaimDescriptorConstruction));
        Assert.Equal(FieldHeader + "\n    {\n    };", ClaimDescriptorsField(code));
        // Non-vacuous: the manifest WAS emitted, so an empty descriptor list is
        // a stated "no claims here" and not an absent field.
        Assert.Equal(2, Occurrences(code, VerifyEntryConstruction));
    }

    // -----------------------------------------------------------------------
    // Emission gate: a claim-only module still needs a manifest
    // -----------------------------------------------------------------------

    /// <summary>
    /// The module ADR-0024 exists for. A module whose only obligations are
    /// <c>proof</c> / <c>conjecture</c> claims emitted no manifest at all
    /// before this change, so a consumer reading the manifest saw nothing —
    /// the exact silent-omission the descriptors are meant to prevent, at its
    /// worst. The manifest is now emitted with an empty <c>VerifyEntries</c>
    /// and the claims listed.
    /// </summary>
    [Fact]
    public void ClaimOnlyModule_EmitsAManifest_WithEmptyVerifyEntriesAndItsDescriptors()
    {
        const string Source = """
            module Test.ProofOnly

            pure Double(n: Integer): Integer
              proof "doubles" forall (n) {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """;

        var code = EmitManifest(Source);

        Assert.Equal(0, Occurrences(code, VerifyEntryConstruction));
        Assert.Contains(
            "    public static readonly global::System.Collections.Generic.IReadOnlyList<global::Trulic.Runtime.Verification.VerifyEntry> VerifyEntries = new global::Trulic.Runtime.Verification.VerifyEntry[]\n    {\n    };",
            code,
            StringComparison.Ordinal);
        Assert.Equal(
            FieldHeader + "\n"
            + "    {\n"
            + "        " + ClaimDescriptorConstruction + "\n"
            + "            Name: \"proof_Double_doubles\",\n"
            + "            SourceFile: \"\",\n"
            + "            Line: 4,\n"
            + "            Column: 3,\n"
            + "            Block: \"doubles\",\n"
            + "            Kind: global::Trulic.Runtime.Verification.ClaimKind.Proof,\n"
            + "            TargetFunction: \"Test.ProofOnly.Double\"),\n"
            + "    };",
            ClaimDescriptorsField(code));
    }

    /// <summary>
    /// The early-out is unchanged for a module with no obligations of any
    /// tier: no verify rows, no claims, no manifest. Emitting an empty one
    /// would put a discoverable manifest type in every domain-types-only
    /// assembly.
    /// </summary>
    [Fact]
    public void ModuleWithNoObligations_EmitsNoManifest()
    {
        var module = TrulicParser.Parse("""
            module Test.Quiet

            shape Quote {
              Amount: Decimal
            }

            pure Identity(n: Integer): Integer
            {
              return n;
            }
            """);

        Assert.Empty(ManifestEmitter.Emit(module));
    }

    /// <summary>
    /// An <c>extern</c> function's claims are undischargeable by the manifest
    /// for a second reason (the SMT encoder cannot see through a C# body,
    /// TRULIC3013) — which makes surfacing them as an explicit refusal more
    /// important, not less. The dispatcher walks every function declaration,
    /// extern included, so the descriptor list must too.
    /// </summary>
    [Fact]
    public void ExternFunctionClaims_AreDescribedToo()
    {
        const string Source = """
            module Test.Ext

            extern Hash(n: Integer): Integer
              proof "stable" forall (n) {
                (n) == it(n)
              }
            """;

        var code = EmitManifest(Source);

        Assert.Equal(1, DeclaredClaimCount(Source));
        Assert.Equal(
            FieldHeader + "\n"
            + "    {\n"
            + "        " + ClaimDescriptorConstruction + "\n"
            + "            Name: \"proof_Hash_stable\",\n"
            + "            SourceFile: \"\",\n"
            + "            Line: 4,\n"
            + "            Column: 3,\n"
            + "            Block: \"stable\",\n"
            + "            Kind: global::Trulic.Runtime.Verification.ClaimKind.Proof,\n"
            + "            TargetFunction: \"Test.Ext.Hash\"),\n"
            + "    };",
            ClaimDescriptorsField(code));
    }
}
