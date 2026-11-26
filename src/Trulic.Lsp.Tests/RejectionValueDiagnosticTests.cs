namespace Trulic.Lsp.Tests;

public class RejectionValueDiagnosticTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void EditorJudgesRejectingCheckHeads(bool foreign, bool ufcs)
    {
        const string uri = "file:///heads.trulic";
        var source = "module Test.Values\nerror E { Bad }\nerror Other { Spare }\n"
            + $"pure Mk(n: Integer): E rejects {(foreign ? "Other" : "E")} check n != 9 rejects {(foreign ? "Other.Spare" : "E.Bad")}\n"
            + $"verify \"mk\" {{ (7) == E.Bad\n(9) rejects {(foreign ? "Other.Spare" : "E.Bad")} }} {{ return E.Bad; }}\n"
            + "pure F(n: Integer): Integer rejects E\ncheck n == 1 rejects " + (ufcs ? "n.Mk()" : "Mk(n)")
            + "\nverify \"f\" { (1) == 1\n(7) rejects E.Bad\n(9) rejects E.Bad } { return n; }";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);
        Assert.Equal(foreign ? new[] { "TRULIC2028:Function 'F' rejects 'E' but calls 'Mk' which rejects 'Other'; use match to handle the rejection" } : [],
            workspace.GetDiagnostics(uri).Select(d => $"{d.Code}:{d.Message}"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EditorRequiresRowsForEveryValueKind(bool multi)
    {
        const string uri = "file:///values.trulic";
        var source = "module Test.Values\nerror E { Bad, Worse }\npure Mk(n: Integer): E verify \"mk\" { (7) == E.Bad\n(8) == E.Worse } { return if (n == 7) { E.Bad } else { E.Worse }; }\n"
            + "pure F(n: Integer): Integer rejects " + (multi ? "E.Bad | E.Worse" : "E")
            + "\ncheck n == 1 rejects Mk(n)\nverify \"f\" { (1) == 1\n(7) rejects E.Bad } { return n; }";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);
        Assert.Equal(new[] { "TRULIC3002:Rejection 'E.Worse' is used in function 'F' but has no verification" },
            workspace.GetDiagnostics(uri).Select(d => $"{d.Code}:{d.Message}"));
    }
}
