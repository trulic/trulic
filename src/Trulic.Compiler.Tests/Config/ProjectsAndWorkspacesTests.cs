using System.IO;
using System.Linq;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.Config;

/// <summary>
/// Projects, references and workspaces (ADR-0050): what <see cref="TrulicRoot"/> opens for each layout, and
/// which layouts are errors.
/// </summary>
public sealed class ProjectsAndWorkspacesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-projects-" + Guid.NewGuid().ToString("N"));

    public ProjectsAndWorkspacesTests() => Directory.CreateDirectory(Path.Combine(_root, ".git"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string Write(string relativePath, string content = "module M\n")
    {
        var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    private string Relative(string path) => TrulicSources.RelativeToRoot(_root, path)!;

    private static List<string> Errors(TrulicRoot root) =>
        [.. root.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code)];

    [Fact]
    public void AWorkspace_OpensItsMembers_AndAMemberInheritsItsSettings()
    {
        Write("trulic.json", """
            {
              "projects": ["src/Billing", "src/Orders"],
              "diagnostics": { "TRULIC9001": "error", "TRULIC3019": "warning" },
              "trackers": { "PRIV": "https://w/{id}" },
              "namespace_prefix": "Acme"
            }
            """);
        Write("src/Billing/trulic.json", """{ "diagnostics": { "TRULIC3019": "none" } }""");
        Write("src/Billing/Money.trulic");
        Write("src/Orders/trulic.json", """{ "namespace_prefix": "Shop", "trackers": { "OPS": "https://o/{id}" } }""");
        Write("src/Orders/Order.trulic");

        var workspace = TrulicRoot.Open(Path.Combine(_root, "trulic.json"));

        Assert.Empty(workspace.Diagnostics);
        Assert.True(workspace.IsWorkspace);
        Assert.Empty(workspace.Sources);
        Assert.Equal(["src/Billing", "src/Orders"], workspace.Members.Select(m => Relative(m.Directory)));
        var billing = workspace.Members[0];
        var orders = workspace.Members[1];
        Assert.Equal(["src/Billing/Money.trulic"], billing.Sources.Select(Relative));
        Assert.Equal(workspace.ConfigPath, billing.WorkspaceConfigPath);
        Assert.Equal(
            [("TRULIC3019", ConfigSeverityOverride.None), ("TRULIC9001", ConfigSeverityOverride.Error)],
            billing.Config.Diagnostics.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => (d.Key, d.Value)));
        Assert.Equal("Acme", billing.Config.NamespacePrefix);
        Assert.Equal("Shop", orders.Config.NamespacePrefix);
        Assert.Equal(
            [("OPS", "https://o/{id}"), ("PRIV", "https://w/{id}")],
            orders.Config.Trackers.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => (t.Key, t.Value)));
    }

    [Fact]
    public void AMemberFoundFromItsOwnFolder_InheritsTheSameSettings()
    {
        Write("trulic.json", """{ "projects": ["Billing"], "namespace_prefix": "Acme" }""");
        Write("Billing/trulic.json", "{}");
        Write("Billing/Money.trulic");

        var member = TrulicRoot.Find(Path.Combine(_root, "Billing"))!;

        Assert.Empty(member.Diagnostics);
        Assert.False(member.IsWorkspace);
        Assert.Equal("Acme", member.Config.NamespacePrefix);
        Assert.Equal(Path.Combine(_root, "trulic.json"), member.WorkspaceConfigPath);
    }

    [Fact]
    public void AProjectBelowAWorkspaceThatDoesNotListIt_InheritsNothing()
    {
        Write("trulic.json", """{ "projects": ["Billing"], "namespace_prefix": "Acme", "exclude": ["Other/trulic.json"] }""");
        Write("Billing/trulic.json", "{}");
        Write("Billing/Money.trulic");
        Write("Other/trulic.json", "{}");
        Write("Other/Thing.trulic");

        var other = TrulicRoot.Find(Path.Combine(_root, "Other"))!;

        Assert.Empty(other.Diagnostics);
        Assert.Null(other.Config.NamespacePrefix);
        Assert.Null(other.WorkspaceConfigPath);
    }

    [Fact]
    public void AWorkspace_ReportsAModuleOutsideEveryMember_AndANestedTrulicJsonItDoesNotList()
    {
        Write("trulic.json", """{ "projects": ["Billing"] }""");
        Write("Billing/trulic.json", "{}");
        Write("Billing/Money.trulic");
        Write("Stray.trulic");
        Write("Loose/trulic.json", "{}");
        Write("Loose/Thing.trulic");

        var workspace = TrulicRoot.Open(Path.Combine(_root, "trulic.json"));

        Assert.Equal(
            [
                (DiagnosticCodes.ConfigNestedRoot,
                    $"'Loose/trulic.json' is a trulic.json inside the workspace '{_root}' that 'projects' does not list. List its folder in 'projects' of '{workspace.ConfigPath}', or add an exclude glob that matches it."),
                (DiagnosticCodes.SourceOutsideWorkspaceMember,
                    $"'Loose/Thing.trulic' is under the workspace '{workspace.ConfigPath}' but in no member. A workspace owns no module: move the file into a member, list its folder in 'projects', or exclude it."),
                (DiagnosticCodes.SourceOutsideWorkspaceMember,
                    $"'Stray.trulic' is under the workspace '{workspace.ConfigPath}' but in no member. A workspace owns no module: move the file into a member, list its folder in 'projects', or exclude it."),
            ],
            workspace.Diagnostics.Select(d => (d.Code, d.Message)));
    }

    [Theory]
    [InlineData("""{ "projects": ["Billing", "Missing"] }""", "The member 'Missing' in 'CONFIG' holds no trulic.json. A member is a folder below the workspace with a trulic.json of its own.")]
    [InlineData("""{ "projects": ["Billing", "../Outside"] }""", "The member '../Outside' in 'CONFIG' is not below the workspace folder. A member is a folder below the workspace with a trulic.json of its own.")]
    [InlineData("""{ "projects": ["Billing", "Billing/Inner"] }""", "The member 'Billing/Inner' in 'CONFIG' is inside the member 'Billing', or holds it. A member is a folder below the workspace with a trulic.json of its own.")]
    [InlineData("""{ "projects": ["Billing", "Billing"] }""", "'projects' lists the folder 'Billing' twice in 'CONFIG'.")]
    [InlineData("""{ "projects": ["Billing", "/abs"] }""", "Each 'projects' entry must be a relative folder path, such as \"src/Billing\"; \"/abs\" is not in 'CONFIG'.")]
    [InlineData("""{ "projects": ["Billing"], "references": ["Billing"] }""", "'CONFIG' lists both 'projects' and 'references'. A workspace owns no module, so it references no project: move 'references' into the member that imports from them.")]
    public void AnInvalidMember_IsTrulic4017(string workspace, string message)
    {
        var config = Write("trulic.json", workspace);
        Write("Billing/trulic.json", """{ "exclude": ["Inner/trulic.json"] }""");
        Write("Billing/Money.trulic");
        Write("Billing/Inner/trulic.json", "{}");
        Write("Billing/Inner/X.trulic");

        var root = TrulicRoot.Open(config);

        var error = Assert.Single(root.Diagnostics, d => d.Code == DiagnosticCodes.ConfigInvalidProjects);
        Assert.Equal(message.Replace("CONFIG", config, StringComparison.Ordinal), error.Message);
    }

    [Fact]
    public void AProject_ReachesItsReferences_EachBeforeTheProjectsThatReferenceIt()
    {
        Write("App/trulic.json", """{ "references": ["../Mid", "../Lib"] }""");
        Write("App/Orders.trulic");
        Write("Mid/trulic.json", """{ "references": ["../Lib"] }""");
        Write("Mid/Pass.trulic");
        Write("Lib/trulic.json", "{}");
        Write("Lib/Money.trulic");

        var app = TrulicRoot.Find(Path.Combine(_root, "App"))!;

        Assert.Empty(app.Diagnostics);
        Assert.Equal(
            [("Lib", true), ("Mid", true)],
            app.References.Select(r => (Relative(r.Project.Directory), r.Direct)));
        var mid = TrulicRoot.Find(Path.Combine(_root, "Mid"))!;
        Assert.Equal([("Lib", true)], mid.References.Select(r => (Relative(r.Project.Directory), r.Direct)));
    }

    [Fact]
    public void AReferenceOfAReference_IsReachedButNotDirect()
    {
        Write("App/trulic.json", """{ "references": ["../Mid"] }""");
        Write("App/Orders.trulic");
        Write("Mid/trulic.json", """{ "references": ["../Lib"] }""");
        Write("Mid/Pass.trulic");
        Write("Lib/trulic.json", "{}");
        Write("Lib/Money.trulic");

        var app = TrulicRoot.Find(Path.Combine(_root, "App"))!;

        Assert.Equal(
            [("Lib", false), ("Mid", true)],
            app.References.Select(r => (Relative(r.Project.Directory), r.Direct)));
    }

    [Theory]
    [InlineData("../Missing", "holds no trulic.json")]
    [InlineData(".", "is this project's own folder")]
    [InlineData("Inner", "is inside this project, or holds it")]
    [InlineData("../Space", "is a workspace. Reference one of its members instead")]
    [InlineData("../Broken", "cannot be read: JSON parse error in")]
    public void AnInvalidReference_IsTrulic4015(string folder, string problem)
    {
        Write("App/trulic.json", $$"""{ "references": ["{{folder}}"], "exclude": ["Inner/trulic.json"] }""");
        Write("App/Orders.trulic");
        Write("App/Inner/trulic.json", "{}");
        Write("App/Inner/X.trulic");
        Write("Space/trulic.json", """{ "projects": ["Member"] }""");
        Write("Space/Member/trulic.json", "{}");
        Write("Space/Member/M.trulic");
        Write("Broken/trulic.json", "{");

        var app = TrulicRoot.Find(Path.Combine(_root, "App"))!;

        var error = Assert.Single(app.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.ConfigInvalidReference, error.Code);
        Assert.StartsWith($"The reference '{folder}' in '{app.ConfigPath}' {problem}", error.Message, StringComparison.Ordinal);
        Assert.Empty(app.References);
    }

    [Fact]
    public void AReferenceCycle_IsTrulic4016()
    {
        Write("A/trulic.json", """{ "references": ["../B"] }""");
        Write("A/X.trulic");
        Write("B/trulic.json", """{ "references": ["../A"] }""");
        Write("B/Y.trulic");

        var a = TrulicRoot.Find(Path.Combine(_root, "A"))!;

        var error = Assert.Single(a.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.ConfigReferenceCycle, error.Code);
        Assert.Equal(
            $"The reference '../A' in '{Path.Combine(_root, "B", "trulic.json")}' closes a cycle: A -> B -> A. References must not form a cycle.",
            error.Message);
    }
}
