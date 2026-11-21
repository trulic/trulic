using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2169 at a declaration named after a member of the C# type it emits
/// as, and at a field named after its own shape or entity (#1241). Every
/// name of each kind's table is refused at the declaration; a name another
/// kind holds stays free. That each table is exactly the names its emitted
/// type cannot carry is <c>HostMemberNameTests</c> (E2E), which compiles them.
/// </summary>
public class HostMemberNameAnalyzerTests
{
    /// <summary>A declaration of each kind named <c>name</c>, at line 7.</summary>
    private static string Declaration(string kind, string name) => kind switch
    {
        "shape" => $"shape {name} {{\n  K: Integer\n}}\n",
        "entity" => $"entity {name} {{\n  Id: Uuid\n  K: Integer\n}}\n",
        "union" => $"union {name} {{\n  Other(K: Integer)\n  Nothing\n}}\n",
        "type union" => $"union {name}(Card) {{\n  Other(K: Integer)\n}}\n",
        "error" => $"error {name} {{\n  Bad(K: Integer)\n}}\n",
        "enum" => $"enum {name} {{\n  Alpha\n  Beta\n}}\n",
        "type" => $"type {name}: Integer\n",
        "trait" => $"trait {name} {{\n  K: Integer\n}}\n",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static List<Diagnostic> Errors(string declarations) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.Names

            shape Card {
              Number: Integer
            }

            {{declarations}}
            """)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();

    private static readonly (string Kind, IReadOnlyCollection<string> Table)[] Tables =
    [
        ("shape", ShapeEmitter.ReservedNames),
        ("entity", EntityEmitter.ReservedNames),
        ("union", UnionEmitter.ReservedUnionNames),
        ("type union", UnionEmitter.ReservedTypeUnionNames),
        ("error", UnionEmitter.ReservedErrorNames),
        ("enum", EnumEmitter.ReservedNames),
        ("type", TypeEmitter.ReservedNames),
    ];

    public static TheoryData<string, string> ReservedNames()
    {
        var data = new TheoryData<string, string>();
        foreach (var (kind, table) in Tables)
            foreach (var name in table.Order(StringComparer.Ordinal))
                data.Add(kind, name);
        return data;
    }

    /// <summary>Every name a kind's emitted type cannot carry is refused at the
    /// declaration, naming it.</summary>
    [Theory]
    [MemberData(nameof(ReservedNames))]
    public void ADeclarationNamedAfterAMemberOfItsHostType_IsRefused(string kind, string name)
    {
        var error = Assert.Single(Errors(Declaration(kind, name)));

        Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
        Assert.Equal(7, error.Location.Line);
        Assert.Contains($"`{name}`", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A name another kind holds is free where the kind's own type
    /// carries it: a record's <c>GetType</c> is never named through the type,
    /// an enum has no boundary members of its own, an alias no
    /// <c>Variants</c>, a trait is an interface with none of them.</summary>
    [Theory]
    [InlineData("shape", "GetType")]
    [InlineData("shape", "Value")]
    [InlineData("shape", "CompareTo")]
    [InlineData("entity", "Finalize")]
    [InlineData("error", "Parse")]
    [InlineData("error", "GetType")]
    [InlineData("enum", "Parse")]
    [InlineData("enum", "Variants")]
    [InlineData("type", "Variants")]
    [InlineData("type", "GetType")]
    [InlineData("union", "Value")]
    [InlineData("union", "CompareTo")]
    [InlineData("type union", "CompareTo")]
    [InlineData("trait", "Equals")]
    [InlineData("trait", "Parse")]
    public void ANameItsOwnHostTypeCarries_IsAccepted(string kind, string name)
    {
        var errors = Errors(Declaration(kind, name));

        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => $"{e.Code}: {e.Message}")));
    }

    /// <summary>A field named after its own shape, entity or inline case
    /// would be a member named as its type (CS0542 on a shape, CS8866 on a
    /// case's record): refused at the field.</summary>
    [Theory]
    [InlineData("shape Code {\n  Code: String\n}\n", 8)]
    [InlineData("entity Ref {\n  Id: Uuid\n  Ref: String\n}\n", 9)]
    [InlineData("entity Id {\n  Id: Uuid\n}\n", 8)]
    [InlineData("union Mark {\n  Spot(Spot: String)\n  None2\n}\n", 8)]
    [InlineData("error Fault {\n  Low(Low: Integer)\n}\n", 8)]
    [InlineData("union Tender(Card) {\n  Cash(Cash: Integer)\n}\n", 8)]
    public void AFieldNamedAfterItsDeclaration_IsRefusedAtTheField(string declaration, int line)
    {
        var error = Assert.Single(Errors(declaration));

        Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
        Assert.Equal(line, error.Location.Line);
    }

    /// <summary>Every name TRULIC2169 refuses for a field of a positional
    /// record, with whether the record declares it (it cannot hold both) or
    /// <c>object</c> gives it (reserved).</summary>
    public static TheoryData<string, bool> RecordFieldNames()
    {
        var data = new TheoryData<string, bool>();
        foreach (var name in CommonEmitter.PositionalRecordMembers.Order(StringComparer.Ordinal))
            data.Add(name, false);
        foreach (var name in CommonEmitter.ReservedObjectMembers.Order(StringComparer.Ordinal))
            data.Add(name, true);
        data.Add(CommonEmitter.RecordForbiddenMember, false);
        return data;
    }

    private static string RecordFieldMessage(string subject, string name, string record, string noun, bool reserved) =>
        name == CommonEmitter.RecordForbiddenMember
            ? $"{subject} has the name `{name}`, and C# does not allow a member of that name in the {record}. "
              + $"Rename the {noun}."
        : reserved
            ? $"{subject} has the name `{name}`, a member the {record} inherits from `object`, and the field's "
              + $"positional parameter would bind to that member, which C# refuses. Rename the {noun}."
            : $"{subject} has the name of a member `{name}` the {record} declares, and a type cannot hold both. "
              + $"Rename the {noun}.";

    /// <summary>A payload field named after a member its case's record
    /// declares, or after a reserved member of <c>object</c>, is refused at
    /// the field, in a union and in an error.</summary>
    [Theory]
    [MemberData(nameof(RecordFieldNames))]
    public void ACaseFieldNamedAfterAMemberOfItsRecord_IsRefusedAtTheField(string field, bool reserved)
    {
        foreach (var kind in new[] { "union", "error" })
        {
            var error = Assert.Single(Errors($"{kind} Mark {{\n  Spot(Note: String, {field}: String)\n  Other\n}}\n"));

            Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
            Assert.Equal(
                RecordFieldMessage(
                    $"the field `{field}` of the case `Spot` of {kind} `Mark`", field, "C# record the case emits as",
                    "field", reserved),
                error.Message);
            Assert.Equal((8, 22), (error.Location.Line, error.Location.Column));
        }
    }

    /// <summary>A shape's or an entity's field named after a reserved member
    /// of <c>object</c> is refused at the field, as a case's is.</summary>
    [Theory]
    [InlineData("shape", "GetType")]
    [InlineData("shape", "MemberwiseClone")]
    [InlineData("shape", "ReferenceEquals")]
    [InlineData("entity", "GetType")]
    [InlineData("entity", "ReferenceEquals")]
    [InlineData("shape", "Clone")]
    [InlineData("entity", "Clone")]
    public void ARecordFieldNamedAfterAReservedMember_IsRefusedAtTheField(string kind, string field)
    {
        var identity = kind == "entity" ? "  Id: Uuid\n" : "";
        var error = Assert.Single(Errors($"{kind} Label {{\n{identity}  {field}: String\n}}\n"));

        Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
        Assert.Equal(
            RecordFieldMessage($"the field `{field}` of {kind} `Label`", field, "C# record it emits as", "field", true),
            error.Message);
        Assert.Equal((kind == "entity" ? 9 : 8, 3), (error.Location.Line, error.Location.Column));
    }

    /// <summary>A transition parameter is the field of its <c>Command</c>
    /// record named in PascalCase, so it is refused as that field would be,
    /// at the parameter.</summary>
    [Theory]
    [MemberData(nameof(RecordFieldNames))]
    public void ATransitionParameterNamedAfterAMemberOfItsCommand_IsRefusedAtTheParameter(string field, bool reserved)
    {
        var parameter = char.ToLowerInvariant(field[0]) + field[1..];
        var error = Assert.Single(Errors(
            "union Phase {\n  Open\n  Done\n}\n\nshape Ticket {\n  State: Phase\n  N: Integer\n\n"
            + $"  transitions on State {{\n    Close({parameter}: Integer): Open => Done\n    Reopen: Done => Open\n  }}\n}}\n"));

        Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
        Assert.Equal(
            RecordFieldMessage(
                $"the parameter `{parameter}` of transition `Close`, the field `{field}` of its `Command` record,",
                field, "C# record", "parameter", reserved),
            error.Message);
        Assert.Equal((17, 11), (error.Location.Line, error.Location.Column));
    }

    /// <summary>
    /// An example is a static member of its record's class, so it is refused
    /// at the example for its owner's name, a field, a member the record
    /// declares and a nested type its checks generate. A generic shape's
    /// examples sit on its companion class, which holds the owner's name and
    /// the nested types.
    /// </summary>
    [Theory]
    [InlineData("shape Box {\n  K: Integer\n  example Box {\n    K: 1\n  }\n}\n", "Box", 9, "owner")]
    [InlineData("shape Box<T> {\n  K: Integer\n  V: T\n  example Box: Box<Integer> {\n    K: 1\n    V: 2\n  }\n}\n", "Box", 10, "owner")]
    [InlineData("shape Box {\n  K: Integer\n  example K {\n    K: 1\n  }\n}\n", "K", 9, "C# record it emits as")]
    [InlineData("shape Box {\n  K: Integer\n  example Parse {\n    K: 1\n  }\n}\n", "Parse", 9, "C# record it emits as")]
    [InlineData("shape Box {\n  K: Integer\n  check K > 0 rejects Low\n  example Rejection {\n    K: 1\n  }\n}\n", "Rejection", 10, "C# record it emits as")]
    [InlineData("shape Box<T> {\n  K: Integer\n  V: T\n  check K > 0 rejects Low\n  example Variants: Box<Integer> {\n    K: 1\n    V: 2\n  }\n}\n", "Variants", 11, "class that holds its examples")]
    public void AnExampleNamedAfterAMemberOfItsClass_IsRefusedAtTheExample(string declaration, string name, int line, string record)
    {
        var error = Assert.Single(Errors(declaration));

        Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
        Assert.Equal(
            record == "owner"
                ? $"the example `{name}` of shape `Box` has its owner's name, and on the host a member may not share "
                  + "its type's name. Rename the example."
                : RecordFieldMessage($"the example `{name}` of shape `Box`", name, record, "example", false),
            error.Message);
        Assert.Equal((line, 3), (error.Location.Line, error.Location.Column));
    }

    /// <summary>A field named after a nested type the record's checks
    /// generate is refused at the field: <c>Rejection</c> beside an inline
    /// rejection, <c>CreateRejection</c> beside checks of two owners.</summary>
    [Theory]
    [InlineData("shape Box {\n  K: Integer\n  Rejection: Integer\n  check K > 0 rejects Small\n}\n", "Rejection", 9)]
    [InlineData("error Fault {\n  Low\n}\n\nshape Box {\n  K: Integer\n  CreateRejection: Integer\n  check K > 0 rejects Small\n  check K != 5 rejects Fault.Low\n}\n", "CreateRejection", 13)]
    public void AFieldNamedAfterANestedTypeOfItsChecks_IsRefusedAtTheField(string declaration, string field, int line)
    {
        var error = Assert.Single(Errors(declaration));

        Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
        Assert.Equal(
            RecordFieldMessage($"the field `{field}` of shape `Box`", field, "C# record it emits as", "field", false),
            error.Message);
        Assert.Equal((line, 3), (error.Location.Line, error.Location.Column));
    }

    /// <summary>An owner nothing declares is TRULIC2001 alone: it is no second
    /// owner, so a record named <c>CreateRejection</c> gets no refusal for a
    /// union its checks would not generate.</summary>
    [Fact]
    public void AnUndeclaredOwner_CountsNoSecondOwner()
    {
        var error = Assert.Single(Errors(
            "error Fault {\n  Low\n}\n\nshape CreateRejection {\n  K: Integer\n  check K > 0 rejects AdHoc.Bad(\"no\")\n"
            + "  check K != 5 rejects Fault.Low\n  example One {\n    K: 1\n  }\n}\n"));

        Assert.Equal(DiagnosticCodes.UndefinedType, error.Code);
    }

    /// <summary>A record check whose head reads a field (<c>rejects Kind.Bad</c>
    /// beside a field <c>Kind</c>) names a value, not an owner, so it is that
    /// refusal alone (TRULIC2123) and no second owner of a union.</summary>
    [Fact]
    public void AFieldHeadedRejection_CountsNoOwner()
    {
        var error = Assert.Single(Errors(
            "error Kind {\n  Bad\n}\n\nerror Fault {\n  Low\n}\n\nshape CreateRejection {\n  Kind: Integer\n  K: Integer\n"
            + "  check K > 0 rejects Kind.Bad\n  check K != 5 rejects Fault.Low\n}\n"));

        Assert.Equal(DiagnosticCodes.UndeclaredMember, error.Code);
    }

    /// <summary>A parameter named after another transition is accepted: its
    /// field hides the other transition's record.</summary>
    [Fact]
    public void ATransitionParameterNamedAfterAnotherTransition_IsAccepted()
    {
        var errors = Errors(
            "union Phase {\n  Open\n  Done\n}\n\nshape Ticket {\n  State: Phase\n  N: Integer\n\n"
            + "  transitions on State {\n    Close(reopen: Integer): Open => Done\n      with { N: reopen }\n"
            + "    Reopen: Done => Open\n  }\n}\n");

        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => $"{e.Code}: {e.Message}")));
    }

    /// <summary>A payload field named after another case, <c>Variants</c>,
    /// a parser or the <c>Command</c> union is accepted: its property hides
    /// the union's member (<c>VariantFieldNameTests</c> compiles each).</summary>
    [Theory]
    [InlineData("Other")]
    [InlineData("Variants")]
    [InlineData("Parse")]
    [InlineData("ParseAt")]
    [InlineData("Command")]
    public void ACaseFieldNamedAfterAMemberOfItsUnion_IsAccepted(string field)
    {
        var errors = Errors(
            $"union Mark {{\n  Spot(Note: String, {field}: String)\n  Other\n\n  transitions {{\n    Finish: Spot => Other\n  }}\n}}\n");

        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => $"{e.Code}: {e.Message}")));
    }

    private const string Phase = "union Phase {\n  Open\n  Done\n}\n";

    /// <summary>A union whose own block generates commands (#744).</summary>
    private static string CommandUnion(string name) =>
        $"union {name} {{\n  Open(K: Integer)\n  Done\n\n  transitions {{\n    Finish: Open => Done\n  }}\n}}\n";

    /// <summary>A union whose own block makes it a status column and
    /// generates commands (#744).</summary>
    private static string StatusUnion(string name) =>
        $"union {name} {{\n  Open\n  Done\n\n  transitions {{\n    init Open\n    Finish: Open => Done\n  }}\n}}\n";

    /// <summary>A payload-free union a shape's block governs: a status column
    /// with no block of its own (#744).</summary>
    private static string GovernedUnion(string name) =>
        $"union {name} {{\n  Open\n  Done\n}}\n\nshape Holder {{\n  State: {name}\n\n  transitions on State {{\n    Finish: Open => Done\n  }}\n}}\n";

    /// <summary>A union that declares its graph, decorated by a shape: the
    /// shape generates the producers, so the union no command union (#744).</summary>
    private static string DecoratedUnion(string name) =>
        $"union {name} {{\n  Open\n  Done\n\n  transitions {{\n    init Open\n    Finish: Open => Done\n  }}\n}}\n\n"
        + $"shape Holder {{\n  State: {name}\n  N: Integer\n\n  transitions on State {{\n    Finish\n      with {{ N: 1 }}\n  }}\n}}\n";

    private static string BlockShape(string name) =>
        Phase + $"\nshape {name} {{\n  State: Phase\n\n  transitions on State {{\n    Finish: Open => Done\n  }}\n}}\n";

    private static string BlockEntity(string name) =>
        Phase + $"\nentity {name} {{\n  Id: Uuid\n  State: Phase\n\n  transitions on State {{\n    Finish: Open => Done\n  }}\n}}\n";

    private static string DecoratingShape(string name) =>
        "union Phase {\n  Open\n  Done\n\n  transitions {\n    init Open\n    Finish: Open => Done\n  }\n}\n\n"
        + $"shape {name} {{\n  State: Phase\n  N: Integer\n\n  transitions on State {{\n    Finish\n      with {{ N: 1 }}\n  }}\n}}\n";

    private static string BlockTypeUnion(string name) =>
        $"union {name}(Card) {{\n  Open\n  Done\n\n  transitions {{\n    Finish: Open => Done\n  }}\n}}\n";

    private static readonly Dictionary<string, Func<string, string>> Machines = new(StringComparer.Ordinal)
    {
        ["command union"] = CommandUnion,
        ["status union"] = StatusUnion,
        ["governed union"] = GovernedUnion,
        ["decorated union"] = DecoratedUnion,
        ["shape with a block"] = BlockShape,
        ["entity with a block"] = BlockEntity,
        ["decorating shape"] = DecoratingShape,
        ["type union with a block"] = BlockTypeUnion,
    };

    /// <summary>
    /// A <c>transitions</c> block adds members to the type it governs (#744):
    /// the nested <c>Command</c> union where the block generates commands,
    /// and a status column's <c>Name</c> and <c>Parse</c>. A declaration that
    /// generates one cannot take its name.
    /// </summary>
    [Theory]
    [InlineData("command union", "Command")]
    [InlineData("status union", "Command")]
    [InlineData("status union", "Name")]
    [InlineData("governed union", "Name")]
    [InlineData("decorated union", "Name")]
    [InlineData("shape with a block", "Command")]
    [InlineData("entity with a block", "Command")]
    [InlineData("decorating shape", "Command")]
    [InlineData("type union with a block", "Command")]
    public void ADeclarationNamedAfterAMemberItsTransitionsGenerate_IsRefused(string machine, string name)
    {
        var errors = Errors(Machines[machine](name));

        var error = Assert.Single(errors, e => e.Code == DiagnosticCodes.HostMemberName);
        Assert.Contains($"`{name}`", error.Message, StringComparison.Ordinal);
        Assert.True(errors.Count == 1, string.Join("\n", errors.Select(e => $"{e.Code}: {e.Message}")));
    }

    /// <summary>
    /// Without the member the name is free: a union with no block and no
    /// governor is no status column and generates no commands; a decorated
    /// union's commands are its decorator's; a union with a payload is no
    /// status column; a type union is none either, since its type cases
    /// carry values; a generic block, and one whose transitions overload a
    /// name, generate no command union.
    /// </summary>
    [Theory]
    [InlineData("union Command {\n  Open\n  Done\n}\n")]
    [InlineData("union Name {\n  Open\n  Done\n}\n")]
    [InlineData("decorated union", "Command")]
    [InlineData("command union", "Name")]
    [InlineData("type union with a block", "Name")]
    [InlineData("union Command<T> {\n  Open(K: List<T>)\n  Done\n\n  transitions {\n    Finish: Open => Done\n  }\n}\n")]
    [InlineData("union Command {\n  Open\n  Done\n\n  transitions {\n    Go(k: Integer): Open => Done\n    Go(k: Decimal): Open => Done\n  }\n}\n")]
    public void ANameNoTransitionsGenerate_IsAccepted(string machineOrSource, string? name = null)
    {
        var source = name is null ? machineOrSource : Machines[machineOrSource](name);

        Assert.DoesNotContain(Errors(source), e => e.Code == DiagnosticCodes.HostMemberName);
    }

    /// <summary>
    /// A case of a union or an error, and a transition where its block
    /// generates <c>Command</c>, emits as a C# record of its own name, so it
    /// may not take a member that record declares; one that sits in another
    /// record may not take <c>Clone</c>; and a case without a payload may not
    /// take a boundary parser of its union. Each is refused at the case or
    /// the transition, and every one in a declaration is reported.
    /// </summary>
    [Fact]
    public void ACaseOrATransitionNamedAfterAMemberOfItsRecord_IsRefusedAtEachOne()
    {
        var errors = Errors(
            "union Mark {\n  Equals(K: Integer)\n  Clone\n  Parse\n  Deconstruct(K: Integer)\n  Fine\n}\n\n"
            + "shape Door {\n  Q: Integer\n\n  transitions {\n    init { Q: 0 }\n\n    ToString(x: Integer) {\n"
            + "      _ => with { Q: x }\n    }\n  }\n}\n");

        Assert.All(errors, error => Assert.Equal(DiagnosticCodes.HostMemberName, error.Code));
        Assert.Equal(
            [
                (8, "the case `Equals` of union `Mark` emits as a C# record `Equals`, which declares a member `Equals` of "
                    + "its own, and a type cannot hold a member of its own name. Rename the case."),
                (9, "the case `Clone` of union `Mark` is a member of the C# record union `Mark` emits as, and C# does not "
                    + "allow a member named `Clone` in a record. Rename the case."),
                (10, "the case `Parse` of union `Mark` has no payload, so it emits as a static member `Parse` of the C# "
                    + "record union `Mark` emits as, beside the method `Parse` that record declares. Rename the case, or "
                    + "give it a payload."),
                (11, "the case `Deconstruct` of union `Mark` emits as a C# record `Deconstruct`, which declares a member "
                    + "`Deconstruct` of its own, and a type cannot hold a member of its own name. Rename the case."),
                (21, "the transition `ToString` of shape `Door` emits as a C# record `ToString`, which declares a member "
                    + "`ToString` of its own, and a type cannot hold a member of its own name. Rename the transition."),
            ],
            errors.Select(e => (e.Location.Line, e.Message)));
    }

    /// <summary>Where no such record or member exists the name is free: a case
    /// of a union with type cases named <c>Clone</c> (the union is a struct),
    /// a case without a payload named <c>Deconstruct</c>, a case with one named
    /// <c>Parse</c>, and a transition named <c>ToString</c> or <c>Command</c>
    /// in a generic block, which generates no <c>Command</c> union.</summary>
    [Theory]
    [InlineData("union Pay(Card) {\n  Clone(K: Integer)\n}\n")]
    [InlineData("union Mark {\n  Deconstruct\n  Fine\n}\n")]
    [InlineData("union Mark {\n  Parse(K: Integer)\n  Fine\n}\n")]
    [InlineData("shape Door<T> {\n  Q: Integer\n  V: T\n\n  transitions {\n    ToString(x: Integer) {\n      _ => with { Q: x }\n    }\n  }\n}\n")]
    [InlineData("shape Door<T> {\n  Q: Integer\n  V: T\n\n  transitions {\n    Command(x: Integer) {\n      _ => with { Q: x }\n    }\n  }\n}\n")]
    public void ACaseOrATransitionWhoseRecordHoldsNoSuchMember_IsAccepted(string declaration)
    {
        var errors = Errors(declaration);

        Assert.True(errors.Count == 0, string.Join("; ", errors.Select(e => $"{e.Code} {e.Message}")));
    }
}
