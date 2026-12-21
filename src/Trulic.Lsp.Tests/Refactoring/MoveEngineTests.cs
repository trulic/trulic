using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// Tests for the Move engine: relocating a top-level declaration to another
/// module, with import-graph adjustments, cycle refusal, and extern refusal.
/// </summary>
public class MoveEngineTests
{
    // -------------------------------------------------------------------------
    // Clean move: no dependencies in either direction
    // -------------------------------------------------------------------------

    private const string SourceWithStandalone = """
        module Mv.Source

        shape Standalone {
          Name: String
          Count: Integer
        }

        type Keep: String
        """;

    private const string TargetModule = """
        module Mv.Target

        type Unrelated: Integer
        """;

    [Fact]
    public void Move_StandaloneShape_CutsFromSourceAndInsertsIntoTarget()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", SourceWithStandalone);
        workspace.OpenDocument("file:///target.trulic", TargetModule);

        // Cursor on "Standalone" (line 3, col 7)
        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 3, 8, "Mv.Target");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // One deletion in source covering the shape block
        var deletion = outcome.Edits.Single(e => e.Uri == "file:///source.trulic" && e.NewText.Length == 0);
        Assert.Equal(3, deletion.StartLine);
        Assert.True(deletion.EndLine >= 6, $"deletion should cover the whole block, got end line {deletion.EndLine}");

        // One insertion in target containing the shape text
        var insertion = outcome.Edits.Single(e => e.Uri == "file:///target.trulic");
        Assert.Contains("shape Standalone {", insertion.NewText);
        Assert.Contains("Count: Integer", insertion.NewText);
        // Inserted after the module declaration (line 1)
        Assert.True(insertion.StartLine > 1);
    }

    [Fact]
    public void Move_CutSite_DoesNotLeaveDoubledBlankLine()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", SourceWithStandalone);
        workspace.OpenDocument("file:///target.trulic", TargetModule);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 3, 8, "Mv.Target");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Apply the source edits and verify the cut site has no doubled blank line
        var sourceEdits = outcome.Edits.Where(e => e.Uri == "file:///source.trulic").ToList();
        var result = ExtractEngineTests.ApplyEdits(SourceWithStandalone, sourceEdits);

        Assert.DoesNotContain("\n\n\n", result);
        // The remaining declaration is still intact
        Assert.Contains("type Keep: String", result);
    }

    [Fact]
    public void Move_NoDependencies_AddsNoImports()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", SourceWithStandalone);
        workspace.OpenDocument("file:///target.trulic", TargetModule);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 3, 8, "Mv.Target");

        Assert.NotNull(outcome.Edits);
        Assert.DoesNotContain(outcome.Edits, e => e.NewText.Contains("import"));
    }

    // -------------------------------------------------------------------------
    // Move with docs and tags: the whole span travels
    // -------------------------------------------------------------------------

    private const string SourceWithDocumented = """
        module Mv.Source

        tag Important

        /// A documented shape with a tag.
        @Important
        shape Documented {
          Name: String

          example Standard {
            Name: "doc"
          }
        }
        """;

    [Fact]
    public void Move_DeclarationWithDocsTagsAndExamples_MovesWholeSpan()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", SourceWithDocumented);
        workspace.OpenDocument("file:///target.trulic", TargetModule);

        // Cursor on "Documented" (line 7, col 7)
        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 7, 8, "Mv.Target");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var insertion = outcome.Edits.Single(e =>
            e.Uri == "file:///target.trulic" && e.NewText.Contains("shape Documented"));
        // Doc comment, tag application, and nested example all travel
        Assert.Contains("/// A documented shape with a tag.", insertion.NewText);
        Assert.Contains("@Important", insertion.NewText);
        Assert.Contains("example Standard {", insertion.NewText);

        // The moved shape applies @Important, which stays behind in the source
        // module — so the target also needs an import for it
        Assert.Contains(outcome.Edits, e =>
            e.Uri == "file:///target.trulic" && e.NewText.Contains("import Mv.Source { Important }"));

        // Deletion starts at the doc comment line (5), not the shape keyword line (7)
        var deletion = outcome.Edits.Single(e => e.Uri == "file:///source.trulic" && e.NewText.Length == 0);
        Assert.Equal(5, deletion.StartLine);
    }

    // -------------------------------------------------------------------------
    // Import adjustments
    // -------------------------------------------------------------------------

    private const string SourceWithDependency = """
        module Mv.Source

        import Mv.Other { Helper }

        shape Moved {
          Extra: Helper
        }
        """;

    private const string OtherModule = """
        module Mv.Other

        type Helper: Decimal
        """;

    [Fact]
    public void Move_DeclarationWithExternalDependency_TargetGainsImport_SourceLosesIt()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", SourceWithDependency);
        workspace.OpenDocument("file:///target.trulic", TargetModule);
        workspace.OpenDocument("file:///other.trulic", OtherModule);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 5, 8, "Mv.Target");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Target gains the dependency import
        Assert.Contains(outcome.Edits, e =>
            e.Uri == "file:///target.trulic" && e.NewText.Contains("import Mv.Other { Helper }"));

        // Source's now-unused import is stripped
        Assert.Contains(outcome.Edits, e =>
            e.Uri == "file:///source.trulic" && e.StartLine == 3 && e.NewText.Length == 0);
    }

    private const string SourceStillUsing = """
        module Mv.Source

        shape Moved {
          Name: String
        }

        pure Use(m: Moved): String
        {
          return m.Name
        }
        """;

    [Fact]
    public void Move_SourceStillReferencesDeclaration_SourceGainsImport()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", SourceStillUsing);
        workspace.OpenDocument("file:///target.trulic", TargetModule);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 3, 8, "Mv.Target");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Source needs to import the moved shape from its new home
        Assert.Contains(outcome.Edits, e =>
            e.Uri == "file:///source.trulic" && e.NewText.Contains("import Mv.Target { Moved }"));
    }

    private const string ConsumerModule = """
        module Mv.Consumer

        import Mv.Source { Standalone, Keep }

        shape Wrapper {
          Inner: Standalone
          Label: Keep
        }
        """;

    [Fact]
    public void Move_ReferencingModule_SelectiveImportSplitAcrossModules()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", SourceWithStandalone);
        workspace.OpenDocument("file:///target.trulic", TargetModule);
        workspace.OpenDocument("file:///consumer.trulic", ConsumerModule);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 3, 8, "Mv.Target");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var consumerEdits = outcome.Edits.Where(e => e.Uri == "file:///consumer.trulic").ToList();
        Assert.NotEmpty(consumerEdits);

        // The consumer's import of Standalone moves from Mv.Source to Mv.Target;
        // Keep stays imported from Mv.Source
        var combined = string.Join("\n", consumerEdits.Select(e => e.NewText));
        Assert.Contains("import Mv.Target { Standalone }", combined);
        Assert.Contains("Keep", combined); // Keep remains imported from source
        Assert.DoesNotContain("import Mv.Source { Standalone", combined);
    }

    // -------------------------------------------------------------------------
    // Refusals
    // -------------------------------------------------------------------------

    private const string ExternTarget = """
        extern module Mv.Native impl "Native.impl.cs"

        extern Hash(input: String): String
        """;

    [Fact]
    public void Move_ToExternModule_Refused()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", SourceWithStandalone);
        workspace.OpenDocument("file:///native.trulic", ExternTarget);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 3, 8, "Mv.Native");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.MoveTargetIsExternModule, outcome.Refusal.Code);
        Assert.Contains("Mv.Native", outcome.Refusal.Message);
    }

    private const string CycleSource = """
        module Mv.Source

        type Keep: String

        shape Moved {
          Name: Keep
        }

        pure Use(m: Moved): Keep
        {
          return m.Name
        }
        """;

    [Fact]
    public void Move_CreatingImportCycle_RefusedWithCyclePath()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", CycleSource);
        workspace.OpenDocument("file:///target.trulic", TargetModule);

        // Moving Moved to Mv.Target: target would need Keep from source,
        // and source would need Moved from target -> cycle
        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 5, 8, "Mv.Target");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.MoveCreatesImportCycle, outcome.Refusal.Code);
        // The cycle is reported in the message
        Assert.Contains("Mv.Source", outcome.Refusal.Message);
        Assert.Contains("Mv.Target", outcome.Refusal.Message);
    }

    [Fact]
    public void Move_TargetModuleDoesNotExist_RefusedUnlessCreating()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", SourceWithStandalone);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 3, 8, "Mv.Nonexistent");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Contains("Mv.Nonexistent", outcome.Refusal.Message);
    }

    [Fact]
    public void Move_PositionNotOnDeclaration_NoOp()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", SourceWithStandalone);
        workspace.OpenDocument("file:///target.trulic", TargetModule);

        // Line 2 is blank
        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 2, 1, "Mv.Target");

        Assert.Null(outcome.Edits);
        Assert.Null(outcome.Refusal);
    }

    // -------------------------------------------------------------------------
    // Move to a new module (file creation)
    // -------------------------------------------------------------------------

    [Fact]
    public void Move_ToNewModule_CreatesFileWithModuleDeclarationAndShape()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///project/source.trulic", SourceWithStandalone);

        var outcome = MoveEngine.Move(
            workspace, "file:///project/source.trulic", 3, 8, "Mv.Fresh",
            newModuleUri: "file:///project/Fresh.trulic");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.NotNull(outcome.NewFile);

        Assert.Equal("file:///project/Fresh.trulic", outcome.NewFile.Uri);
        Assert.StartsWith("module Mv.Fresh", outcome.NewFile.Content, StringComparison.Ordinal);
        Assert.Contains("shape Standalone {", outcome.NewFile.Content);

        // Source still gets the deletion edit
        Assert.Contains(outcome.Edits, e => e.Uri == "file:///project/source.trulic" && e.NewText.Length == 0);
    }

    // -------------------------------------------------------------------------
    // File-corruption regressions (#505, #428). Each re-parses the post-edit
    // target/source text to structurally pin that the move keeps it compiling.
    // -------------------------------------------------------------------------

    private static string ApplyFor(string source, IReadOnlyList<RangeEdit> edits, string uri) =>
        ExtractEngineTests.ApplyEdits(source, edits.Where(e => e.Uri == uri).ToList());

    private static void AssertParses(string text)
    {
        var (module, diagnostics) = TrulicParser.TryParse(text);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    // #505 mode 1: moving a declaration into the very module that imports it
    // must strip the now-invalid import in the TARGET (the moved name is now
    // local; the source no longer exports it).
    private const string ImporterSource = """
        module Mv.Src

        shape Moved {
          Name: String
        }

        type Other: String
        """;

    private const string ImporterTarget = """
        module Mv.Dst

        import Mv.Src { Moved }

        shape Uses {
          M: Moved
        }
        """;

    [Fact]
    public void Move_IntoConsumerThatImportsIt_StripsNowInvalidTargetImport()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///src.trulic", ImporterSource);
        workspace.OpenDocument("file:///dst.trulic", ImporterTarget);

        // Cursor on "Moved" (line 3)
        var outcome = MoveEngine.Move(workspace, "file:///src.trulic", 3, 8, "Mv.Dst");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var target = ApplyFor(ImporterTarget, outcome.Edits, "file:///dst.trulic");

        // The dangling `import Mv.Src { Moved }` is gone; Moved now resolves
        // locally in the target.
        Assert.DoesNotContain("import Mv.Src { Moved }", target);
        Assert.Contains("shape Moved {", target);
        AssertParses(target);
    }

    // #505 mode 2: a target with a `namespace` clause and no imports. The
    // grammar requires namespace immediately after module and before any
    // import, so a moved-in dependency's import must land AFTER the namespace.
    private const string DepSource = """
        module Mv.Src

        type Dep: String

        shape Moved {
          D: Dep
        }
        """;

    private const string PlainTarget = """
        module Mv.Dst

        shape Existing {
          X: Integer
        }
        """;

    [Fact]
    public void Move_IntoTargetWithoutImports_InsertsImportAfterModuleHeader()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///src.trulic", DepSource);
        workspace.OpenDocument("file:///dst.trulic", PlainTarget);

        // Cursor on "Moved" (line 5)
        var outcome = MoveEngine.Move(workspace, "file:///src.trulic", 5, 8, "Mv.Dst");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // The generated import references the dependency the moved shape needs.
        var importEdit = outcome.Edits.Single(
            e => e.Uri == "file:///dst.trulic" && e.NewText.Contains("import Mv.Src"));
        // It must be inserted below the module header (line 1), never above it.
        Assert.True(importEdit.StartLine >= 2,
            $"import must go after the module header, got line {importEdit.StartLine}");

        var target = ApplyFor(PlainTarget, outcome.Edits, "file:///dst.trulic");
        Assert.Contains("import Mv.Src { Dep }", target);
        // The module header still precedes the inserted import.
        Assert.True(
            target.IndexOf("module Mv.Dst", StringComparison.Ordinal)
                < target.IndexOf("import Mv.Src", StringComparison.Ordinal),
            "module header must precede the inserted import");
        AssertParses(target);
    }

    // #428: when the source still uses the moved declaration and already has a
    // selective import of the target module, merge the moved name into that
    // import instead of emitting a duplicate `import Mv.Dst { ... }` line.
    private const string MergeSource = """
        module Mv.Src

        import Mv.Dst { Existing }

        shape Moved {
          Name: String
        }

        shape StillHere {
          E: Existing
          M: Moved
        }
        """;

    private const string MergeTarget = """
        module Mv.Dst

        shape Existing {
          Id: String
        }
        """;

    // Rewriting/merging an aliased selective import must preserve the
    // `as <Alias>` clause. An aliased selective import registers both the
    // bare and the alias-qualified name, so dropping the alias breaks every
    // `Alias.Name` reference.
    private const string AliasTarget = """
        module Mv.Dst

        pure Anchor(): Integer {
          return 1
        }
        """;

    private const string AliasSource = """
        module Mv.Src

        import Mv.Dst as D { Anchor }

        pure Helper(): Integer {
          return 2
        }

        shape Moved {
          Tag: String
        }

        pure Keeper(m: Moved): Integer {
          return D.Anchor()
        }
        """;

    private const string AliasReferrer = """
        module Mv.Ref

        import Mv.Src as S { Moved, Helper }

        pure Consume(m: Moved): Integer {
          return S.Helper()
        }
        """;

    [Fact]
    public void Move_PreservesAliasWhenMergingAndWhenStrippingSelectiveImports()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///dst.trulic", AliasTarget);
        workspace.OpenDocument("file:///src.trulic", AliasSource);
        workspace.OpenDocument("file:///ref.trulic", AliasReferrer);

        // Cursor on "Moved" (line 9 of src)
        var outcome = MoveEngine.Move(workspace, "file:///src.trulic", 9, 8, "Mv.Dst");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // (a) Source still uses Moved (Keeper's param) and already imports the
        //     target aliased — the moved name merges INTO that aliased import,
        //     alias kept, so the `D.Anchor()` call still resolves.
        var source = ApplyFor(AliasSource, outcome.Edits, "file:///src.trulic");
        Assert.Contains("import Mv.Dst as D { Anchor, Moved }", source);
        AssertParses(source);

        // (b) The referrer's aliased source import has Moved stripped out, alias
        //     kept, so the `S.Helper()` call still resolves.
        var referrer = ApplyFor(AliasReferrer, outcome.Edits, "file:///ref.trulic");
        Assert.Contains("import Mv.Src as S { Helper }", referrer);
        AssertParses(referrer);
    }

    [Fact]
    public void Move_SourceStillUsesMoved_MergesIntoExistingSelectiveImport()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///src.trulic", MergeSource);
        workspace.OpenDocument("file:///dst.trulic", MergeTarget);

        // Cursor on "Moved" (line 5)
        var outcome = MoveEngine.Move(workspace, "file:///src.trulic", 5, 8, "Mv.Dst");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var source = ApplyFor(MergeSource, outcome.Edits, "file:///src.trulic");

        // Exactly one import of Mv.Dst, carrying both names (sorted).
        var importLines = source
            .Split('\n')
            .Where(l => l.TrimStart().StartsWith("import Mv.Dst", StringComparison.Ordinal))
            .ToList();
        Assert.Single(importLines);
        Assert.Contains("Existing", importLines[0]);
        Assert.Contains("Moved", importLines[0]);
        AssertParses(source);
    }

    /// <summary>The target imports the moved shape and the shape needs another name from its module: the one import
    /// loses the one name and gains the other in one edit (#1795).</summary>
    [Fact]
    public void Move_TargetImportLosesTheMovedNameAndGainsItsDependency_InOneEdit()
    {
        const string source = """
            module Mv.Source

            type Keep: String
            type Amount: Integer

            shape Invoice {
                Cost: Amount
            }
            """;
        const string target = """
            module Mv.Target

            import Mv.Source { Invoice, Keep }

            shape Entry {
                Value: Invoice
                Tag: Keep
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", source);
        workspace.OpenDocument("file:///target.trulic", target);

        var outcome = MoveEngine.Move(workspace, "file:///source.trulic", 6, 8, "Mv.Target");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal("""
            module Mv.Target

            import Mv.Source { Amount, Keep }

            shape Entry {
                Value: Invoice
                Tag: Keep
            }

            shape Invoice {
                Cost: Amount
            }

            """.Replace("\r\n", "\n"), ApplyFor(target, outcome.Edits, "file:///target.trulic"));
    }
}
