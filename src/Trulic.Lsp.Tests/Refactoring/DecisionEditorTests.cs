using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

public class DecisionEditorTests
{
    private const string Policy = "file:///Policy.trulic";
    private const string Orders = "file:///Orders.trulic";
    private const string Other = "file:///Other.trulic";
    private const string Terms = """
        module pricing.Policy
        [#Terms]: "Which rate?"
        """;
    private const string Fees = """
        module Orders
        const Fee: Integer = 2 [#pricing.Policy.Terms, #Terms] // keep
        const Tax: Integer = 1 [#pricing.Policy.Terms]
        [#Terms]: "Which rate?" { reference [#pricing.Policy.Terms] }
        """;

    private static TrulicWorkspace Shared()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Policy, Terms, 4);
        workspace.OpenDocument(Orders, Fees, 7);
        workspace.OpenDocument(Other, "module Other\nconst X: Integer = 1 [#Terms]\n[#Terms]: \"Which rate?\"", 8);
        return workspace;
    }

    [Fact]
    public void RenameFromACitationUpdatesEveryTargetWithoutAnImport()
    {
        var workspace = Shared();
        var rename = RenameEngine.Rename(workspace, Orders, 4, 55, "Window");
        Assert.Null(rename.Refusal);
        Assert.Equal(new[]
        {
            new RenameEdit(Orders, 2, 41, 5, "Window"),
            new RenameEdit(Orders, 3, 41, 5, "Window"),
            new RenameEdit(Orders, 4, 54, 5, "Window"),
            new RenameEdit(Policy, 2, 3, 5, "Window"),
        }, rename.Edits);
        Assert.Equal(4, rename.DocumentVersions[Policy]);
        Assert.Equal(7, rename.DocumentVersions[Orders]);
    }

    [Fact]
    public void NavigationDistinguishesCitationsFromTheTargetsTheyDescribe()
    {
        var workspace = Shared();
        Assert.Equal(new DefinitionResult(Policy, 2, 3), DefinitionResolver.Resolve(workspace, Orders, 2, 43));
        Assert.Equal(new DefinitionResult(Policy, 2, 3), DefinitionResolver.Resolve(workspace, Orders, 4, 55));
        Assert.Equal(new DefinitionResult(Orders, 4, 3), DefinitionResolver.Resolve(workspace, Orders, 2, 50));
        Assert.Equal(new[]
        {
            new ReferenceLocation(Policy, 2, 3, 5, UsageKind.Definition),
            new ReferenceLocation(Orders, 2, 41, 5, UsageKind.DecisionTarget),
            new ReferenceLocation(Orders, 3, 41, 5, UsageKind.DecisionTarget),
            new ReferenceLocation(Orders, 4, 54, 5, UsageKind.DecisionCitation),
        }, ReferencesResolver.Resolve(workspace, Policy, 2, 4, true));
    }

    [Fact]
    public void ALocalNumberCanBecomeANameButCannotReplaceASharedName()
    {
        var workspace = Shared();
        Assert.Equal(DiagnosticCodes.RenameInvalidName, RenameEngine.Rename(workspace, Policy, 2, 4, "7").Refusal?.Code);
        workspace.OpenDocument(Other, "module Other\nconst X: Integer = 1 [#9, #Terms]\n[#Terms]: \"Which?\" { reference [#9] }\n[#9]: \"When?\"");
        Assert.Equal(DiagnosticCodes.RenameConflict, RenameEngine.Rename(workspace, Other, 4, 3, "Terms").Refusal?.Code);
        Assert.Equal(new RenameRange(4, 3, 1, "9"), RenameEngine.PrepareRename(workspace, Other, 4, 3).Range);
        var renamed = RenameEngine.Rename(workspace, Other, 4, 3, "When");
        Assert.Null(renamed.Refusal);
        Assert.Equal(new[] { "When", "When", "When" }, renamed.Edits!.Select(e => e.NewText));
    }

    [Fact]
    public void AProtectedTargetRemovesNavigationAndRefactoringFromPublicUses()
    {
        var workspace = Shared();
        Assert.NotNull(DefinitionResolver.Resolve(workspace, Orders, 2, 42));
        workspace.UpdateDocument(Other, "module Other\ntag Secret redacts\nshape Account {\n @Secret Pin: Integer [#pricing.Policy.Terms, #\"Protect?\"]\n}");
        Assert.Empty(workspace.GetDiagnostics(Other).Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Null(DefinitionResolver.Resolve(workspace, Orders, 2, 42));
        Assert.Empty(ReferencesResolver.Resolve(workspace, Policy, 2, 4, true));
        Assert.Null(RenameEngine.PrepareRename(workspace, Orders, 2, 42).Range);
        Assert.Null(DecisionEdits.InlineAt(workspace.Snapshot(Other)!, 4, 51));
        Assert.Null(RenameEngine.Rename(workspace, Policy, 1, 10, "Rates.Policy").Edits);
    }

    [Fact]
    public void AHiddenCitationCannotDiscloseItsLocationOrBecomeADanglingReference()
    {
        var workspace = Shared();
        workspace.UpdateDocument(Other, "module Other\nconst X: Integer = 1 [#Note]\ntag Secret redacts\n@Secret\n"
            + "[#Note]: \"Which rate?\" { reference [#pricing.Policy.Terms] }");
        Assert.Empty(workspace.GetDiagnostics(Other).Where(d => d.Severity == DiagnosticSeverity.Error));
        var uses = ReferencesResolver.Resolve(workspace, Policy, 2, 4, false);
        Assert.Equal(new[] { Orders, Orders, Orders }, uses.Select(r => r.Uri));
        Assert.Null(DefinitionResolver.Resolve(workspace, Other, 5, 54));
        Assert.Equal(DiagnosticCodes.RenameConflict, RenameEngine.Rename(workspace, Policy, 2, 4, "Price").Refusal?.Code);
    }

    [Theory]
    [InlineData("Terms", DiagnosticCodes.RenameConflict)]
    [InlineData("01", DiagnosticCodes.RenameInvalidName)]
    [InlineData("Bad.Name", DiagnosticCodes.RenameInvalidName)]
    public void ExtractionRefusesAnInvalidOrOccupiedName(string input, string code)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Orders, "module Orders\nconst Fee: Integer = 2 [#\"Ask?\", #Terms]\n[#Terms]: \"When?\"", 4);
        var outcome = DecisionEdits.Extract(workspace, Orders, 2, 28, 4, input);
        Assert.Null(outcome.Edits);
        Assert.Equal(code, outcome.Refusal?.Code);
    }

    [Fact]
    public void ModuleRenameWaitsUntilAllFilesParse()
    {
        var workspace = Shared();
        workspace.UpdateDocument(Other, "module Other\nconst Broken: Integer =");
        var rename = RenameEngine.Rename(workspace, Policy, 1, 9, "Prices");
        Assert.Null(rename.Edits);
        Assert.Equal(DiagnosticCodes.RenameConflict, rename.Refusal?.Code);
    }

    [Fact]
    public void NeitherRenameNorExtractionCanCaptureAnUnresolvedReference()
    {
        var workspace = Shared();
        workspace.UpdateDocument(Policy, Terms + "\nconst Fee: Integer = 2 [#\"Which rate?\", #Missing]");
        workspace.UpdateDocument(Other, "module Other\nconst Fee: Integer = 3 [#pricing.Policy.Other]");
        Assert.Equal(DiagnosticCodes.RenameConflict, RenameEngine.Rename(workspace, Policy, 2, 3, "Missing").Refusal?.Code);
        var extract = DecisionEdits.Extract(workspace, Policy, 3, 29, workspace.GetDocumentVersion(Policy), "Other");
        Assert.Equal(DiagnosticCodes.RenameConflict, extract.Refusal?.Code);
    }

    [Fact]
    public void ANumberRequiresExactlyOneTarget()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Policy, Terms);
        Assert.Equal(DiagnosticCodes.RenameInvalidName, RenameEngine.Rename(workspace, Policy, 2, 3, "7").Refusal?.Code);
    }

    [Fact]
    public void ReservedNamesStayInvalidWhenAnUnrelatedErrorAlreadyExists()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Orders, "module Orders\nconst Broken: Integer = missing\n"
            + "const Fee: Integer = 2 [#\"Ask?\", #Terms]\n[#Terms]: \"When?\"", 4);
        foreach (var name in Token.Keywords.Keys.Where(n => char.IsUpper(n[0])).Concat(["Fee__Body", "Fee__Impl"]))
        {
            var extract = DecisionEdits.Extract(workspace, Orders, 3, 28, 4, name);
            Assert.Equal(DiagnosticCodes.RenameInvalidName, extract.Refusal?.Code);
            Assert.Equal(DiagnosticCodes.RenameInvalidName, RenameEngine.Rename(workspace, Orders, 4, 3, name).Refusal?.Code);
        }
    }

    [Fact]
    public void DuplicateDefinitionsRefuseAPartialRename()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Orders, "module Orders\nconst Fee: Integer = 2 [#Terms]\n[#Terms]: \"A?\"\n[#Terms]: \"B?\"");
        foreach (var line in new[] { 3, 4 })
        {
            var rename = RenameEngine.Rename(workspace, Orders, line, 3, "Window");
            Assert.Null(rename.Edits);
            Assert.Equal(DiagnosticCodes.RenameAmbiguousSymbol, rename.Refusal?.Code);
        }
    }

    [Theory]
    [InlineData("Prices.Terms")]
    [InlineData("pricing.Policy.Typo")]
    public void ModuleRenameRefusesUnresolvedDecisionQualifiers(string marker)
    {
        var workspace = Shared();
        workspace.UpdateDocument(Other, $"module Other\nconst Fee: Integer = 3 [#{marker}]");
        var rename = RenameEngine.Rename(workspace, Policy, 1, 10, "Prices");
        Assert.Null(rename.Edits);
        Assert.Equal(DiagnosticCodes.RenameConflict, rename.Refusal?.Code);
    }

    [Fact]
    public void CitationsInDuplicateDefinitionsStillReferToTheirOwnDecision()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Orders, "module Orders\nconst Fee: Integer = 2 [#Terms, #Note, #\"Ask?\"]\n"
            + "[#Terms]: \"When?\"\n[#Note]: \"A?\"\n[#Note]: \"B?\" { reference [#Terms] reference [#Other] }", 4);
        var rename = RenameEngine.Rename(workspace, Orders, 3, 3, "Window");
        Assert.Null(rename.Refusal);
        Assert.Equal(new[] { 2, 3, 5 }, rename.Edits!.Select(e => e.Line));
        Assert.Equal(DiagnosticCodes.RenameConflict, DecisionEdits.Extract(workspace, Orders, 2, 44, 4, "Other").Refusal?.Code);
    }

    [Fact]
    public void ModuleRenameRewritesQualifiersOnTargetsAndCitations()
    {
        var workspace = Shared();
        var rename = RenameEngine.Rename(workspace, Policy, 1, 10, "Rates.Policy");
        Assert.Null(rename.Refusal);
        Assert.Equal(new[]
        {
            new RenameEdit(Orders, 2, 26, 14, "Rates.Policy"),
            new RenameEdit(Orders, 3, 26, 14, "Rates.Policy"),
            new RenameEdit(Orders, 4, 39, 14, "Rates.Policy"),
            new RenameEdit(Policy, 1, 8, 14, "Rates.Policy"),
        }, rename.Edits);
    }
}
