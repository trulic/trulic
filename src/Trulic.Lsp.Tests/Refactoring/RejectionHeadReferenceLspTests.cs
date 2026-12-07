using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

public class RejectionHeadReferenceLspTests
{
    private const string LibUri = "file:///lib.trulic";
    private const string AppUri = "file:///app.trulic";

    private const string Lib = """
        module P.Lib

        error E { Low }
        """;

    private static readonly string PrivateLib = Lib.Replace("error E", "private error E", StringComparison.Ordinal);

    private const string HostUri = "file:///host.trulic";
    private const string Host = """
        extern module P.Host impl "Host.impl.cs"

        import P.Lib
        public extern Fetch(n: Integer): Result<Integer, E>
        """;

    private static string App(string channel, string check, string row, string rest = "") => $$"""
        module P.App

        import P.Lib as L
        pure F(n: Integer): Integer
          rejects {{channel}}
          check n > 0 rejects {{check}}
          verify "f" { (1) == 1
            (0) rejects {{row}} }
        { return n; }
        {{rest}}
        """;

    private static TrulicWorkspace Open(string app, string lib = Lib)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(LibUri, lib);
        workspace.OpenDocument(AppUri, app);
        return workspace;
    }

    private static (string, int, int)[] Sorted(IEnumerable<(string Uri, int Line, int Column)> spans) =>
        spans.OrderBy(s => s.Uri, StringComparer.Ordinal).ThenBy(s => s.Line).ThenBy(s => s.Column).ToArray();

    private static (string, int, int)[] References(TrulicWorkspace workspace, string uri, int line, int column) =>
        Sorted(ReferencesResolver.Resolve(workspace, uri, line, column, includeDeclaration: false)
            .Select(r => (r.Uri, r.Line, r.Column)));

    [Fact]
    public void QualifiedHeads_AreReferencesOfTheMember_FromEitherEnd()
    {
        var workspace = Open(App("L.E", "L.E.Low", "L.E.Low"));
        var uses = new[] { (AppUri, 6, 27), (AppUri, 8, 21) };

        Assert.Equal(uses, References(workspace, LibUri, 3, 11));
        foreach (var (uri, line, column) in uses)
        {
            var definition = DefinitionResolver.Resolve(workspace, uri, line, column);
            Assert.NotNull(definition);
            Assert.Equal((LibUri, 3, 11), (definition.Uri, definition.Line, definition.Column));
            Assert.Equal(uses, References(workspace, uri, line, column));
        }
    }

    /// <summary>A head written with a type argument that repeats the case's
    /// name keeps the reference on the case, not on the argument, behind an
    /// import qualifier or not, with a payload or not.</summary>
    [Theory]
    [InlineData("L.E", "L.E<Empty>.Empty", "L.E<Empty>.Empty", 34, 28)]
    [InlineData("L.E", "L.E<Empty>.Empty(n)", "L.E<Empty>.Empty(0)", 34, 28)]
    [InlineData("E", "E<Empty>.Empty", "E<Empty>.Empty", 32, 26)]
    [InlineData("E", "E<Empty>.Empty(n)", "E<Empty>.Empty(0)", 32, 26)]
    public void Rename_OfAHeadWithATypeArgument_EditsTheCaseNotTheArgument(
        string channel, string check, string row, int checkColumn, int rowColumn)
    {
        var lib = check.EndsWith(')') ? "Empty(Code: Integer)" : "Empty";
        var workspace = Open(App(channel, check, row, """

            shape Empty { Code: Integer }
            """), Lib.Replace("Low", lib, StringComparison.Ordinal));
        var expected = new[] { (AppUri, 6, checkColumn), (AppUri, 8, rowColumn), (LibUri, 3, 11) };

        foreach (var (uri, line, column) in expected)
        {
            var outcome = RenameEngine.Rename(workspace, uri, line, column, "Void");
            Assert.Null(outcome.Refusal);
            Assert.Equal(expected, Sorted(outcome.Edits!.Select(e => (e.Uri, e.Line, e.Column))));
        }
    }

    [Fact]
    public void Rename_OfAQualifiedHead_EditsTheDeclarationAndBothHeads_OnTheMemberAlone()
    {
        var workspace = Open(App("L.E", "L.E.Low", "L.E.Low"));

        var outcome = RenameEngine.Rename(workspace, AppUri, 8, 21, "Under");

        Assert.Null(outcome.Refusal);
        Assert.Equal(
            new[] { (AppUri, 6, 27), (AppUri, 8, 21), (LibUri, 3, 11) },
            Sorted(outcome.Edits!.Select(e => (e.Uri, e.Line, e.Column))));
        Assert.All(outcome.Edits!, e => Assert.Equal(("Under", 3), (e.NewText, e.Length)));
    }

    public static TheoryData<string, string, (string, int, int)[]> ChannelSelectedRows() => new()
    {
        { "E", "E.Low", [(AppUri, 6, 25), (AppUri, 8, 17)] },
        { "L.E", "Low", [(AppUri, 6, 23), (AppUri, 8, 17)] },
        { "E.Low", "Low", [(AppUri, 5, 13), (AppUri, 6, 23), (AppUri, 8, 17)] },
    };

    [Theory]
    [MemberData(nameof(ChannelSelectedRows))]
    public void ABareRow_TheChannelSelects_IsAReferenceBesideTheCheck(
        string channel, string check, (string, int, int)[] uses)
    {
        var workspace = Open(App(channel, check, "Low"));

        Assert.Equal(uses, References(workspace, LibUri, 3, 11));
        var definition = DefinitionResolver.Resolve(workspace, AppUri, 8, 17);
        Assert.NotNull(definition);
        Assert.Equal((LibUri, 3, 11), (definition.Uri, definition.Line, definition.Column));
    }

    [Theory]
    [InlineData("E", "Low { Code: n }", "Low { Code: 0 }", 23, 17)]
    [InlineData("L.E", "L.E.Low(n)", "L.E.Low(0)", 27, 21)]
    public void AHeadWithAPayload_IsAReferenceOfItsMember(
        string channel, string check, string row, int checkColumn, int rowColumn)
    {
        var workspace = Open(App(channel, check, row),
            Lib.Replace("Low", "Low(Code: Integer)", StringComparison.Ordinal));

        Assert.Equal(
            new[] { (AppUri, 6, checkColumn), (AppUri, 8, rowColumn) },
            References(workspace, LibUri, 3, 11));
    }

    [Fact]
    public void ANamesakeInAnotherError_KeepsItsOwnReferences()
    {
        var workspace = Open(App("E", "Low", "Low", """

            error Other { Low }
            pure G(n: Integer): Integer
              rejects Other
              check n > 0 rejects Low
              verify "g" { (1) == 1
                (0) rejects Other.Low }
            { return n; }
            """));

        Assert.Equal(new[] { (AppUri, 6, 23), (AppUri, 8, 17) }, References(workspace, LibUri, 3, 11));
        Assert.Equal(new[] { (AppUri, 14, 23), (AppUri, 16, 23) }, References(workspace, AppUri, 11, 15));
    }

    /// <summary>A type of the case's name, on line 11, is no reading of a
    /// row the clause selects: rename of the case edits the row, and rename
    /// of the type leaves it.</summary>
    [Fact]
    public void ATypeOfTheCasesName_KeepsOnlyItsOwnReferences()
    {
        var workspace = Open(App("L.E", "L.E.Low", "Low", """

            shape Low { Code: Integer }
            """));

        Assert.Equal(new[] { (AppUri, 6, 27), (AppUri, 8, 17) }, References(workspace, LibUri, 3, 11));
        Assert.Empty(References(workspace, AppUri, 11, 7));
        Assert.Equal(
            new[] { (AppUri, 6, 27), (AppUri, 8, 17), (LibUri, 3, 11) },
            Sorted(RenameEngine.Rename(workspace, LibUri, 3, 11, "Under").Edits!.Select(e => (e.Uri, e.Line, e.Column))));
    }

    /// <summary>A bare head two channels carry (TRULIC2170), a bare head
    /// the clause's channel lacks while another visible error has it
    /// (TRULIC3004), and a qualifier that binds no module name nothing the
    /// compiler resolves, in the check and in the row alike.</summary>
    [Theory]
    [InlineData("E | Other", "Low", "Low", "error Other { Low }", 23, 17)]
    [InlineData("Other", "Low", "Low", "error Other { High }", 23, 17)]
    [InlineData("L.E", "X.E.Low", "X.E.Low", "", 27, 21)]
    public void AnAmbiguousOrUnresolvedHead_StaysUnattached(
        string channel, string check, string row, string rest, int checkColumn, int rowColumn)
    {
        var workspace = Open(App(channel, check, row, rest));

        Assert.Null(DefinitionResolver.Resolve(workspace, AppUri, 6, checkColumn));
        Assert.Null(DefinitionResolver.Resolve(workspace, AppUri, 8, rowColumn));
        Assert.Empty(References(workspace, LibUri, 3, 11));
    }

    /// <summary>A selective import that leaves the error out (TRULIC2001)
    /// hides it behind the qualifier too.</summary>
    [Fact]
    public void AHeadBehindAHiddenOwner_StaysUnattached()
    {
        var workspace = Open(App("Extra", "L.E.Low", "L.E.Low")
            .Replace("import P.Lib as L", "import P.Lib as L { Extra }", StringComparison.Ordinal),
            Lib + "\n\nerror Extra { Bad }");

        Assert.Null(DefinitionResolver.Resolve(workspace, AppUri, 6, 27));
        Assert.Null(DefinitionResolver.Resolve(workspace, AppUri, 8, 21));
        Assert.Empty(References(workspace, LibUri, 3, 11));
    }

    /// <summary>With no clause the function's check throws its case, and its
    /// rows observe the cases the checks name, bare or qualified.</summary>
    [Theory]
    [InlineData("L.E.Low", 21)]
    [InlineData("Low", 17)]
    public void AThrowingCheckAndItsRows_AreReferencesOfTheMember(string row, int rowColumn)
    {
        var workspace = Open($$"""
            module P.App

            import P.Lib as L
            pure F(n: Integer): Integer
              check n > 0 rejects L.E.Low
              verify "f" { (1) == 1
                (0) rejects {{row}} }
            { return n; }
            """);

        Assert.Equal(new[] { (AppUri, 5, 27), (AppUri, 7, rowColumn) }, References(workspace, LibUri, 3, 11));
    }

    private const string RangeUri = "file:///range.trulic";

    private const string Range = """
        module P.Range

        type Limit: Integer
          check value > 0 rejects Low("too low")
          verify "limit" { (1) == 1
            (0) rejects Low }
        """;

    /// <summary>The clause selects the imported error for the bare row,
    /// and with two channels carrying it (TRULIC2170) nothing; the alias's
    /// own rejection keeps only its own row.</summary>
    [Theory]
    [InlineData("E", "", true)]
    [InlineData("E | Other", "error Other { Low }", false)]
    [InlineData("Other", "error Other { High }", false)]
    public void ABareRow_NeverReachesAnAliasRejectionOfTheSameName(string channel, string rest, bool selected)
    {
        var workspace = Open(App(channel, "E.Low", "Low", rest)
            .Replace("import P.Lib as L", "import P.Lib as L\nimport P.Range", StringComparison.Ordinal));
        workspace.OpenDocument(RangeUri, Range);

        Assert.Equal(new[] { (RangeUri, 6, 17) }, References(workspace, RangeUri, 4, 27));
        Assert.Equal(
            selected ? new[] { (AppUri, 7, 25), (AppUri, 9, 17) } : new[] { (AppUri, 7, 25) },
            References(workspace, LibUri, 3, 11));
        if (!selected)
            Assert.Null(DefinitionResolver.Resolve(workspace, AppUri, 9, 17));
    }

    /// <summary>A parameter that shadows the import's name (TRULIC2165)
    /// makes the check's head a value path, which names no case; a verify
    /// row does not see the parameter, so its head still names the case.</summary>
    [Fact]
    public void AShadowingParameter_MakesOnlyTheCheckHeadAValue()
    {
        var workspace = Open(App("E", "L.E.Low", "L.E.Low")
            .Replace("pure F(n: Integer)", "pure F(L: Integer)", StringComparison.Ordinal));

        Assert.Null(DefinitionResolver.Resolve(workspace, AppUri, 6, 27));
        Assert.Equal(new[] { (AppUri, 8, 21) }, References(workspace, LibUri, 3, 11));
    }

    /// <summary>The <c>Unexpected</c> case an extern adds to its error has no
    /// source declaration, so a row naming it stays as the base walk left
    /// it, and rename is not refused.</summary>
    [Fact]
    public void AnExternsInjectedCase_StaysUnattached()
    {
        var workspace = Open("""
            module P.App

            import P.Lib as L
            import P.Host
            pure F(n: Integer): Integer
              rejects L.E
              verify "f" { (1) == 1
                (0) rejects L.E.Unexpected
                (-1) rejects Unexpected }
            { return Fetch(n); }
            """);
        workspace.OpenDocument(HostUri, Host);

        Assert.Null(DefinitionResolver.Resolve(workspace, AppUri, 8, 21));
        Assert.Empty(References(workspace, AppUri, 9, 18));
        Assert.Null(RenameEngine.Rename(workspace, AppUri, 8, 21, "Other").Refusal);
    }

    /// <summary>A case with no source declaration (an extern's injected
    /// <c>Unexpected</c>, a member of an error private to its module) is no
    /// reason to keep the ordinary walk's guess, a same-named alias
    /// rejection.</summary>
    [Fact]
    public void AnUndeclaredOrPrivateCase_NeverReachesAnAliasOfTheSameName()
    {
        var injected = Open("""
            module P.App

            import P.Lib as L
            import P.Host
            import P.Range
            pure F(n: Integer): Integer
              rejects L.E
              verify "f" { (1) == 1
                (-1) rejects Unexpected }
            { return Fetch(n); }
            """);
        injected.OpenDocument(HostUri, Host);
        injected.OpenDocument(RangeUri, Range.Replace("Low", "Unexpected", StringComparison.Ordinal));

        Assert.Null(DefinitionResolver.Resolve(injected, AppUri, 9, 18));
        Assert.Equal(new[] { (RangeUri, 6, 17) }, References(injected, RangeUri, 4, 27));

        var hidden = Open(App("L.E", "L.E.Low", "Low")
            .Replace("import P.Lib as L", "import P.Lib as L\nimport P.Range", StringComparison.Ordinal), PrivateLib);
        hidden.OpenDocument(RangeUri, Range);

        Assert.Null(DefinitionResolver.Resolve(hidden, AppUri, 9, 17));
        Assert.Equal(new[] { (RangeUri, 6, 17) }, References(hidden, RangeUri, 4, 27));
    }

    /// <summary>A built-in error's case keeps the ordinary walk's reference,
    /// and rename there is refused as for any built-in.</summary>
    [Fact]
    public void ACheckNamingABuiltInErrorCase_KeepsItsBuiltInReference()
    {
        var workspace = Open(App("CalendarShiftFault", "NoSuchDayInMonth", "NoSuchDayInMonth"));

        Assert.Equal(new[] { (AppUri, 6, 23) }, References(workspace, AppUri, 6, 23));
        Assert.Equal("TRULIC5001", RenameEngine.Rename(workspace, AppUri, 6, 23, "Other").Refusal?.Code);
    }

    /// <summary>An owner private to its module (TRULIC2176) names nothing
    /// another module can reach.</summary>
    [Fact]
    public void AHeadBehindAPrivateOwner_StaysUnattached()
    {
        var workspace = Open(App("L.E", "L.E.Low", "L.E.Low"), PrivateLib);

        Assert.Null(DefinitionResolver.Resolve(workspace, AppUri, 6, 27));
        Assert.Null(DefinitionResolver.Resolve(workspace, AppUri, 8, 21));
        Assert.Empty(References(workspace, LibUri, 3, 19));

        var bare = Open(App("E", "Low", "Low")
            .Replace("import P.Lib as L", "import P.Lib", StringComparison.Ordinal), PrivateLib);

        Assert.Null(DefinitionResolver.Resolve(bare, AppUri, 6, 23));
        Assert.Null(DefinitionResolver.Resolve(bare, AppUri, 8, 17));
        Assert.Empty(References(bare, LibUri, 3, 19));
    }

    [Fact]
    public void AValueInTheCheckAndTheRow_KeepsItsOwnReferences()
    {
        var workspace = Open(App("L.E", "L.E.Low", "L.E.Low"));

        Assert.Equal(new[] { (AppUri, 6, 9), (AppUri, 9, 10) }, References(workspace, AppUri, 4, 8));
    }
}
