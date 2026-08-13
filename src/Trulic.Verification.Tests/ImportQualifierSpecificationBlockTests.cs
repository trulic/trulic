using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Xunit;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Verification.Tests;

/// <summary>
/// The #616 review's blocking defect: the import-qualifier strip's shadowing
/// guard asked <c>Binding.BoundNames</c>, which sourced its roots from
/// <c>CodeRootEnumerator</c> — the VC roots. But <c>ManifestEmitter</c> lowers
/// every <c>verify</c> row through the same <c>ExpressionEmitter</c> that
/// performs the strip, so a binder introduced inside a verify block was
/// invisible to the guard, the qualifier was registered, and the member path
/// rooted at that binder was mangled.
/// <para>
/// The defect has two shapes and only one of them is loud. Where the mangled
/// path lands on an instance member the emitted C# fails to build (#593's own
/// symptom, in a new position). Where it lands on a STATIC member it compiles
/// clean and silently constant-folds the claim — a false claim then reports
/// <c>Verified</c>. A compile-only assertion cannot see the second, so these
/// tests pin the emitted text AND the verification outcome, in both polarities.
/// </para>
/// <para>
/// <c>proof</c> and <c>conjecture</c> rows are enumerated by
/// <c>ExpressionRootEnumerator</c> for the same reason, but no emitter lowers
/// them (proofs are discharged by SMT, conjectures interpreted by the sampler),
/// so there is no emitted text to pin and their coverage is the registry-level
/// theory in <c>ImportQualifierStrippingTests.ShadowingBinders</c>. Including
/// them costs only a declined strip and closes the position for whichever back
/// end lowers them next.
/// </para>
/// </summary>
public class ImportQualifierSpecificationBlockTests : IDisposable
{
    private readonly string _tempDir;

    public ImportQualifierSpecificationBlockTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-qualspec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    // `Ev` is exported by the imported module, and `L` is the import's alias —
    // so `L.Ev.Tock` reads exactly like an alias-qualified variant reference,
    // and the membership check alone would strip it. It is in fact a member
    // path rooted at the arm binder `L`.
    private const string LibSource = """
        module Probe.Lib

        /// An event kind.
        union Ev {
          Tick
          Tock
        }
        """;

    private static string AppSource(string expected) => $$"""
        module Probe.App

        import Probe.Lib as L

        /// A slot holding an event kind.
        shape Slot {
          Tock: Ev
        }

        /// A wrapper around a slot.
        shape Wrapper {
          Ev: Slot
        }

        /// A box that may hold a wrapper.
        union Box {
          Held(W: Wrapper)
          Nil
        }

        /// Identity over a Boolean.
        pure Ok(b: Boolean): Boolean
          verify "match binder inside a verify input" {
            (match Box.Held(Wrapper { Ev: Slot { Tock: Ev.Tick } }) {
              Box.Held(L) => L.Ev.Tock == Ev.Tock
              _ => false
            }) == {{expected}}
          }
        {
          return b;
        }
        """;

    /// <summary>
    /// The emitted arm must keep the whole path. A mis-strip rewrites it to
    /// <c>Ev.Tock == Ev.Tock</c> — a constant — leaving the arm binder unused,
    /// which is exactly why the defect is invisible to a compile-only check.
    /// </summary>
    [Fact]
    public void ArmBinderInsideAVerifyInput_KeepsTheWholePath_InTheManifest()
    {
        var manifest = EmitManifest(AppSource("true"));

        Assert.Contains(
            "Box.Variants.Held { W: var L } => (global::Trulic.Runtime.TrulicEquality.AreEqual(L.Ev.Tock, Ev.Tock)),",
            manifest,
            StringComparison.Ordinal);
        // The constant-folded form must not appear anywhere in the manifest.
        Assert.DoesNotContain("var L } => (global::Trulic.Runtime.TrulicEquality.AreEqual(Ev.Tock, Ev.Tock))", manifest, StringComparison.Ordinal);
    }

    /// <summary>
    /// The differential pair. The slot holds <c>Tick</c>, so the arm evaluates
    /// to <c>false</c>: claiming <c>true</c> must FAIL and claiming
    /// <c>false</c> must be VERIFIED. A mangled arm folds to the constant
    /// <c>true</c> and inverts both verdicts — so a single-polarity assertion
    /// would be satisfied by the bug.
    /// </summary>
    [Theory]
    [InlineData("true", VerificationState.Failed)]
    [InlineData("false", VerificationState.Verified)]
    public void ArmBinderInsideAVerifyInput_StaysDataDependent(string expected, VerificationState state)
    {
        File.WriteAllText(Path.Combine(_tempDir, "Lib.trulic"), LibSource);
        File.WriteAllText(Path.Combine(_tempDir, "App.trulic"), AppSource(expected));

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var result = Assert.Single(run.Results, r => r.TargetFunction == "Probe.App.Ok");
        Assert.Equal(state, result.State);
    }

    /// <summary>
    /// The loud shape of the same defect: the mangled path lands on an INSTANCE
    /// member, so the manifest no longer builds — #593's own <c>CS0120</c>-class
    /// symptom reintroduced in a position <c>compile check</c> still passes.
    /// The run must report no compilation error and discharge the claim.
    /// </summary>
    [Fact]
    public void ArmBinderInsideAVerifyInput_OverAShapePath_CompilesAndDischarges()
    {
        File.WriteAllText(Path.Combine(_tempDir, "Lib.trulic"), """
            module Probe.Lib

            /// A document with a level.
            shape Doc {
              Level: Integer
            }
            """);
        File.WriteAllText(Path.Combine(_tempDir, "App.trulic"), """
            module Probe.App

            import Probe.Lib as L

            /// A wrapper around a doc.
            shape Wrapper {
              Doc: Doc
            }

            /// A box that may hold a wrapper.
            union Box {
              Held(W: Wrapper)
              Nil
            }

            /// Identity over an integer.
            pure Depth(n: Integer): Integer
              verify "match binder inside a verify input" {
                (match Box.Held(Wrapper { Doc: Doc { Level: 3 } }) {
                  Box.Held(L) => L.Doc.Level
                  _ => 0
                }) == 3
              }
            {
              return n;
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var result = Assert.Single(run.Results, r => r.TargetFunction == "Probe.App.Depth");
        Assert.Equal(VerificationState.Verified, result.State);
    }

    // -----------------------------------------------------------------------

    private static string EmitManifest(string appSource)
    {
        IReadOnlyList<ModuleDecl> modules =
        [
            TrulicParser.Parse(LibSource),
            TrulicParser.Parse(appSource),
        ];

        var errors = Compiler.Analysis.SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Analysis reported errors on code that must stay legal:\n"
            + string.Join(Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var app = modules[1];
        var manifest = ManifestEmitter.Emit(app, modules)
            .FirstOrDefault(e => e.HintName.Contains("Manifest", StringComparison.Ordinal));
        Assert.True(manifest.SourceText is not null, "No verification manifest was emitted.");
        return manifest.SourceText;
    }
}
