using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The three consumers of <c>UfcsRewriter</c>'s call-return index, each over a
/// verify subject spelled <c>it(args)</c> (ADR-0012, #651).
/// <para>
/// <c>UfcsRewriter.RewriteModuleCore</c> names them where it builds the index:
/// the Boolean annotation (CS8510), the alias <c>.Value</c> depth (CS9135) and
/// the variant qualification (CS0103). An untyped subject starves all three at
/// once, and <c>it(args)</c> was untyped, because <c>ManifestEmitter</c> lowered
/// it after the rewrite. Lowering it first answers all three, so each gets a
/// fixture here rather than the one the probe corpus already carries.
/// </para>
/// <para>
/// Each fact asserts the same three observables: the whole-program
/// classification, the <c>_ =&gt; throw</c> fallback count, and the emitted text
/// the consumer itself produces — the <c>.Value</c> hop, or the qualified arm
/// pattern. The classification alone cannot separate the consumers, because a
/// subject that types for the wrong reason still compiles.
/// </para>
/// </summary>
public class SubjectApplicationConsumerE2ETests
{
    /// <summary>
    /// The Boolean annotation. The emitted call is a bare <c>bool</c>, the
    /// literal pair closes the switch, and no fallback is appended.
    /// <c>probes/602-it-subject-in-verify-row</c> carries the same program; this
    /// fact is the control the other two are read against.
    /// </summary>
    [Fact]
    public void TheBooleanAnnotation_ClosesTheSwitchOnAnItSubject()
    {
        const string source = """
            module App

            pure Flip(b: Boolean): Boolean
              verify "`it` applied inside a match subject" {
                (match it(true) { true => false
                  false => true }) == true
              }
            {
              return !b;
            }

            """;

        var manifest = AssertRowClassifies(source, "clean", fallbacks: 0);
        Assert.Contains("AppFunctions.Flip(true) switch", manifest, StringComparison.Ordinal);
    }

    /// <summary>
    /// The alias <c>.Value</c> depth. A subject typed by an alias over Boolean
    /// emits as the alias's own struct, so the scrutinee needs a <c>.Value</c>
    /// hop before the literal patterns match it. Without the annotation the hop
    /// is absent and Roslyn refuses the pattern (CS9135).
    /// </summary>
    [Fact]
    public void TheAliasValueDepth_UnwrapsAnItSubject()
    {
        const string source = """
            module App

            type Flag: Boolean

            pure Flip(f: Flag): Flag
              verify "`it` applied inside a match subject" {
                (match it(true) { true => false
                  false => true }) == true
              }
            {
              return !f;
            }

            """;

        var manifest = AssertRowClassifies(source, "clean", fallbacks: 0);
        Assert.Contains(
            "AppFunctions.Flip((global::App.Flag)(true)).Value switch",
            manifest,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The variant qualification. A subject typed by a union resolves its
    /// variant domain, so each bare arm name emits as
    /// <c>Union.Variants.Name</c>. Without the annotation the arms emit bare and
    /// name nothing the manifest binds (CS0103). The fallback stays here: two
    /// variant patterns do not exhaust the emitted C# type.
    /// </summary>
    [Fact]
    public void TheVariantQualification_QualifiesTheArmsOfAnItSubject()
    {
        const string source = """
            module App

            union Toggle {
              Set
              Unset
            }

            pure Next(t: Toggle): Toggle
              verify "`it` applied inside a match subject" {
                (match it(Toggle.Set) { Set => Toggle.Set
                  Unset => Toggle.Unset }) == Toggle.Unset
              }
            {
              return match t {
                Set => Toggle.Unset
                Unset => Toggle.Set
              };
            }

            """;

        var manifest = AssertRowClassifies(source, "clean", fallbacks: 1);
        Assert.Contains("Toggle.Variants.Set =>", manifest, StringComparison.Ordinal);
        Assert.Contains("Toggle.Variants.Unset =>", manifest, StringComparison.Ordinal);
    }

    /// <summary>
    /// Classifies the one-module program, asserts its status and its manifest's
    /// fallback count, and hands the manifest text back so the caller can assert
    /// the text its own consumer produces.
    /// </summary>
    private static string AssertRowClassifies(string source, string expected, int fallbacks)
    {
        var outcome = InvariantClassifier.ClassifySources([("App.trulic", source)]);
        Assert.True(outcome.Status == expected,
            $"expected '{expected}' but the program is '{outcome.Render()}'.\n{outcome.Detail}");

        var manifest = CodeGenPipeline
            .EmitProject([TrulicParser.Parse(source)], ["App.trulic"], config: null)
            .Single(file => file.HintName.Contains("VerificationManifest", StringComparison.Ordinal))
            .SourceText;

        var actual = manifest
            .Split("_ => throw new global::System.InvalidOperationException(\"Non-exhaustive match\")").Length - 1;
        Assert.True(fallbacks == actual,
            $"the manifest carries {actual} fallback arm(s), expected {fallbacks}. A fallback on a "
            + "switch the arms already close is CS8510; a missing one on a switch they do not "
            + "close drops an arm that can still run.");

        return manifest;
    }
}
