using System.Text.Json;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// Tests for module rename (declaration + imports + file rename proposal) and
/// the cumulative rename manifest at .trulic/renames.json.
/// </summary>
public class ModuleRenameAndManifestTests
{
    private const string SharedModule = """
        module Acme.Shared

        type Money: Decimal
        """;

    private const string OrdersModule = """
        module Acme.Orders

        import Acme.Shared { Money }

        shape Order {
          Total: Money
        }
        """;

    // -------------------------------------------------------------------------
    // Module rename: text edits
    // -------------------------------------------------------------------------

    [Fact]
    public void Rename_Module_RewritesDeclarationAndImports()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///Shared.trulic", SharedModule);
        workspace.OpenDocument("file:///Orders.trulic", OrdersModule);

        // Cursor on the module name in Shared.trulic (line 1, col 8)
        var outcome = RenameEngine.Rename(workspace, "file:///Shared.trulic", 1, 9, "Acme.Common");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Module declaration + import statement = 2 edits
        Assert.Equal(2, outcome.Edits.Count);
        Assert.All(outcome.Edits, e => Assert.Equal("Acme.Common", e.NewText));
        Assert.All(outcome.Edits, e => Assert.Equal("Acme.Shared".Length, e.Length));

        Assert.Contains(outcome.Edits, e => e.Uri == "file:///Shared.trulic" && e.Line == 1 && e.Column == 8);
        Assert.Contains(outcome.Edits, e => e.Uri == "file:///Orders.trulic" && e.Line == 3 && e.Column == 8);
    }

    [Fact]
    public void Rename_Module_ProposesFileRenameToNewLastSegment()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///project/Shared.trulic", SharedModule);
        workspace.OpenDocument("file:///project/Orders.trulic", OrdersModule);

        var outcome = RenameEngine.Rename(workspace, "file:///project/Shared.trulic", 1, 9, "Acme.Common");

        Assert.Null(outcome.Refusal);
        Assert.Single(outcome.FileRenames);
        Assert.Equal("file:///project/Shared.trulic", outcome.FileRenames[0].OldUri);
        Assert.Equal("file:///project/Common.trulic", outcome.FileRenames[0].NewUri);
    }

    [Fact]
    public void Rename_Module_FileNameDoesNotMatchConvention_NoFileRename()
    {
        var workspace = new TrulicWorkspace();
        // The file is named "main.trulic", not "Shared.trulic" — convention
        // doesn't hold, so the rename must not touch the file name
        workspace.OpenDocument("file:///project/main.trulic", SharedModule);
        workspace.OpenDocument("file:///project/Orders.trulic", OrdersModule);

        var outcome = RenameEngine.Rename(workspace, "file:///project/main.trulic", 1, 9, "Acme.Common");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.Empty(outcome.FileRenames);
    }

    [Fact]
    public void Rename_Module_LastSegmentUnchanged_NoFileRename()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///project/Shared.trulic", SharedModule);

        // Only the prefix changes: Acme.Shared -> Internal.Shared
        var outcome = RenameEngine.Rename(workspace, "file:///project/Shared.trulic", 1, 9, "Internal.Shared");

        Assert.Null(outcome.Refusal);
        Assert.Empty(outcome.FileRenames);
    }

    [Fact]
    public void Rename_Module_ToExistingModuleName_Refused()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///Shared.trulic", SharedModule);
        workspace.OpenDocument("file:///Orders.trulic", OrdersModule);

        var outcome = RenameEngine.Rename(workspace, "file:///Shared.trulic", 1, 9, "Acme.Orders");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal.Code);
        Assert.Contains("Acme.Orders", outcome.Refusal.Message);
    }

    [Fact]
    public void Rename_Module_ToInvalidDottedName_Refused()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///Shared.trulic", SharedModule);

        // lowercase segment violates module naming convention
        var outcome = RenameEngine.Rename(workspace, "file:///Shared.trulic", 1, 9, "acme.common");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameInvalidName, outcome.Refusal.Code);
    }

    [Fact]
    public void Rename_NonModuleSymbol_HasNoFileRenames()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///Shared.trulic", SharedModule);

        // Renaming the type Money produces no file operations
        var outcome = RenameEngine.Rename(workspace, "file:///Shared.trulic", 3, 7, "Cash");

        Assert.Null(outcome.Refusal);
        Assert.Empty(outcome.FileRenames);
    }

    // -------------------------------------------------------------------------
    // Rename manifest: cumulative log at .trulic/renames.json
    // -------------------------------------------------------------------------

    [Fact]
    public void ManifestWriter_AppendsEntryWithFullShape()
    {
        var root = CreateTempRoot();
        try
        {
            var workspace = new TrulicWorkspace();
            workspace.OpenDocument("file:///Shared.trulic", SharedModule);
            var outcome = RenameEngine.Rename(workspace, "file:///Shared.trulic", 3, 7, "Cash");

            RenameManifestWriter.Append(root, outcome);

            var manifestPath = Path.Combine(root, ".trulic", "renames.json");
            Assert.True(File.Exists(manifestPath));

            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var entries = doc.RootElement.GetProperty("renames");
            Assert.Equal(1, entries.GetArrayLength());

            var entry = entries[0];
            Assert.Equal("Money", entry.GetProperty("oldName").GetString());
            Assert.Equal("Cash", entry.GetProperty("newName").GetString());
            Assert.Equal("Type", entry.GetProperty("kind").GetString());
            Assert.Equal("Acme.Shared", entry.GetProperty("module").GetString());
            Assert.True(entry.TryGetProperty("timestamp", out _));

            var locations = entry.GetProperty("locations");
            Assert.True(locations.GetArrayLength() > 0);
            var firstLocation = locations[0];
            Assert.True(firstLocation.TryGetProperty("uri", out _));
            Assert.True(firstLocation.TryGetProperty("line", out _));
            Assert.True(firstLocation.TryGetProperty("column", out _));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ManifestWriter_AccumulatesAcrossRenames()
    {
        var root = CreateTempRoot();
        try
        {
            var workspace = new TrulicWorkspace();
            workspace.OpenDocument("file:///Shared.trulic", SharedModule);

            var first = RenameEngine.Rename(workspace, "file:///Shared.trulic", 3, 7, "Cash");
            RenameManifestWriter.Append(root, first);

            // Apply the rename and do a second one
            workspace.UpdateDocument("file:///Shared.trulic", SharedModule.Replace("Money", "Cash"));
            var second = RenameEngine.Rename(workspace, "file:///Shared.trulic", 3, 7, "Funds");
            RenameManifestWriter.Append(root, second);

            using var doc = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(root, ".trulic", "renames.json")));
            var entries = doc.RootElement.GetProperty("renames");

            Assert.Equal(2, entries.GetArrayLength());
            Assert.Equal("Cash", entries[0].GetProperty("newName").GetString());
            Assert.Equal("Funds", entries[1].GetProperty("newName").GetString());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ManifestWriter_NullRoot_DoesNothing()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///Shared.trulic", SharedModule);
        var outcome = RenameEngine.Rename(workspace, "file:///Shared.trulic", 3, 7, "Cash");

        // No workspace root — nothing to write, must not throw
        RenameManifestWriter.Append(null, outcome);
    }

    [Fact]
    public void ManifestWriter_RefusedRename_WritesNothing()
    {
        var root = CreateTempRoot();
        try
        {
            var workspace = new TrulicWorkspace();
            workspace.OpenDocument("file:///Shared.trulic", SharedModule);

            // Invalid name -> refusal -> no manifest entry
            var outcome = RenameEngine.Rename(workspace, "file:///Shared.trulic", 3, 7, "cash");
            RenameManifestWriter.Append(root, outcome);

            Assert.False(File.Exists(Path.Combine(root, ".trulic", "renames.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ManifestWriter_CorruptExistingManifest_StartsFresh()
    {
        var root = CreateTempRoot();
        try
        {
            var trulicDir = Path.Combine(root, ".trulic");
            Directory.CreateDirectory(trulicDir);
            File.WriteAllText(Path.Combine(trulicDir, "renames.json"), "{ not valid json");

            var workspace = new TrulicWorkspace();
            workspace.OpenDocument("file:///Shared.trulic", SharedModule);
            var outcome = RenameEngine.Rename(workspace, "file:///Shared.trulic", 3, 7, "Cash");

            RenameManifestWriter.Append(root, outcome);

            // The corrupt manifest is replaced rather than crashing the rename
            using var doc = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(trulicDir, "renames.json")));
            Assert.Equal(1, doc.RootElement.GetProperty("renames").GetArrayLength());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateTempRoot()
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-manifest-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
