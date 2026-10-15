using System.Collections;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// An <c>enum</c> (#353), emitted, compiled and run: the C# enum carries the
/// declared and implied discriminants and the alias attribute; the
/// <c>ChannelBoundary</c> companion parses a member name, its alias or its
/// declared integer and refuses everything else with <c>UnknownEnumValue</c>
/// (naming the accepted values), <c>MissingRequired</c> or <c>InvalidFormat</c>;
/// <c>.text</c> renders the alias; a shape field typed by the enum parses
/// through the same boundary; and a <c>match</c> over the enum lowers to the
/// member constants.
/// </summary>
public sealed class EnumE2ETests
{
    private const string Fixture = """
        module Test.Enums

        /// Where an order was placed.
        enum Channel {
          Web
          Store = 5
          Phone as "call_center"
        }

        shape Order {
          Channel: Channel
          Note: String
        }

        pure Label(c: Channel): String {
          return match c {
            Web => "online"
            Store => "in store"
            Phone => c.text
          };
        }

        pure Text(c: Channel): String { return c.text; }

        pure Pick(): Channel { return Channel.Store; }

        pure IsWeb(c: Channel): Boolean { return c == Channel.Web; }

        pure ChannelOf(order: Order): Channel { return order.Channel; }
        """;

    private static readonly Assembly Compiled = CompileFixture();

    private static Type EnumType => Compiled.GetType("Test.Enums.Channel")!;
    private static Type Boundary => Compiled.GetType("Test.Enums.ChannelBoundary")!;

    private static object Member(string name) => Enum.Parse(EnumType, name);

    private static (bool IsSuccess, object? Value, IReadOnlyList<ParseError> Errors) Parse(Type host, string method, object? input)
    {
        var parse = host.GetMethod(method, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{host.Name}.{method} not found");
        var result = parse.Invoke(null, new[] { input })!;
        var isSuccess = (bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!;
        var errors = ((IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!).Cast<ParseError>().ToList();
        var value = isSuccess ? result.GetType().GetProperty("Value")!.GetValue(result) : null;
        return (isSuccess, value, errors);
    }

    private static object Call(string function, params object?[] args)
    {
        var type = Compiled.GetType("Test.Enums.EnumsFunctions")!;
        var method = type.GetMethod(function, BindingFlags.Public | BindingFlags.Static)!;
        return method.Invoke(null, args)!;
    }

    // -------------------------------------------------------------------------
    // The C# enum
    // -------------------------------------------------------------------------

    [Fact]
    public void Enum_IsAHostEnum_WithDeclaredAndImpliedDiscriminants()
    {
        Assert.True(EnumType.IsEnum);
        Assert.Equal(0L, Convert.ToInt64(Member("Web")));
        Assert.Equal(5L, Convert.ToInt64(Member("Store")));
        Assert.Equal(6L, Convert.ToInt64(Member("Phone")));
        Assert.Equal(new[] { "Web", "Store", "Phone" }, Enum.GetNames(EnumType));
    }

    [Fact]
    public void AliasedMember_CarriesTheAliasAttribute_AndOthersDoNot()
    {
        var phone = EnumType.GetField("Phone")!.GetCustomAttribute<TrulicEnumAliasAttribute>();
        Assert.NotNull(phone);
        Assert.Equal("call_center", phone!.Alias);
        Assert.Null(EnumType.GetField("Web")!.GetCustomAttribute<TrulicEnumAliasAttribute>());

        Assert.Equal("call_center", TrulicEnumAliasAttribute.TextOf((Enum)Member("Phone")));
        Assert.Equal("Web", TrulicEnumAliasAttribute.TextOf((Enum)Member("Web")));
    }

    // -------------------------------------------------------------------------
    // The boundary companion
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("Web", "Web")]
    [InlineData("Store", "Store")]
    [InlineData("Phone", "Phone")]
    [InlineData("call_center", "Phone")]
    public void Parse_AcceptsMemberNameAndAlias(string input, string expected)
    {
        var (ok, value, errors) = Parse(Boundary, "Parse", input);
        Assert.True(ok, string.Join("; ", errors));
        Assert.Equal(Member(expected), value);
    }

    [Theory]
    [InlineData(0, "Web")]
    [InlineData(5, "Store")]
    [InlineData(6, "Phone")]
    public void Parse_AcceptsDeclaredDiscriminants_AsIntOrLong(int input, string expected)
    {
        var (ok, value, _) = Parse(Boundary, "Parse", input);
        Assert.True(ok);
        Assert.Equal(Member(expected), value);

        var (okLong, valueLong, _) = Parse(Boundary, "ParseDraft", (long)input);
        Assert.True(okLong);
        Assert.Equal(Member(expected), valueLong);
    }

    [Theory]
    [InlineData("web")]
    [InlineData("CallCenter")]
    [InlineData("")]
    public void Parse_UnknownString_IsUnknownEnumValue_NamingTheAcceptedValues(string input)
    {
        var (ok, _, errors) = Parse(Boundary, "Parse", input);
        Assert.False(ok);
        var error = Assert.Single(errors);
        Assert.Equal("UnknownEnumValue", error.Code);
        Assert.Equal("", error.Path);
        Assert.Equal("Web, Store, Phone, call_center", error.Meta!["availableValues"]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(-1)]
    public void Parse_UndeclaredInteger_IsUnknownEnumValue(int input)
    {
        var (ok, _, errors) = Parse(Boundary, "Parse", input);
        Assert.False(ok);
        var error = Assert.Single(errors);
        Assert.Equal("UnknownEnumValue", error.Code);
        Assert.Contains("availableValues", error.Meta!.Keys);
    }

    [Fact]
    public void Parse_Null_IsMissingRequired()
    {
        var (ok, _, errors) = Parse(Boundary, "Parse", null);
        Assert.False(ok);
        Assert.Equal("MissingRequired", Assert.Single(errors).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(1.5)]
    public void Parse_OtherKinds_AreInvalidFormat(object input)
    {
        var (ok, _, errors) = Parse(Boundary, "Parse", input);
        Assert.False(ok);
        Assert.Equal("InvalidFormat", Assert.Single(errors).Code);
    }

    [Fact]
    public void Format_RendersTheWireString()
    {
        var format = Boundary.GetMethod("Format", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal("Web", format.Invoke(null, new[] { Member("Web") }));
        Assert.Equal("call_center", format.Invoke(null, new[] { Member("Phone") }));

        // A value no member declares reaches Format only through a host cast:
        // a defect, not a rejection.
        var undeclared = Enum.ToObject(EnumType, 42);
        var thrown = Assert.Throws<TargetInvocationException>(() => format.Invoke(null, new[] { undeclared }));
        Assert.IsType<InvalidOperationException>(thrown.InnerException);
    }

    [Fact]
    public void TryParse_AnswersAnOption()
    {
        var tryParse = Boundary.GetMethod("TryParse", BindingFlags.Public | BindingFlags.Static)!;

        var some = tryParse.Invoke(null, new object[] { "call_center" })!;
        Assert.True((bool)some.GetType().GetProperty("IsSome")!.GetValue(some)!);
        Assert.Equal(Member("Phone"), some.GetType().GetProperty("Value")!.GetValue(some));

        var none = tryParse.Invoke(null, new object[] { "nope" })!;
        Assert.True((bool)none.GetType().GetProperty("IsNone")!.GetValue(none)!);
    }

    // -------------------------------------------------------------------------
    // Enum values inside Trulic
    // -------------------------------------------------------------------------

    [Fact]
    public void Match_LowersToMemberConstants_AndTextRendersTheAlias()
    {
        Assert.Equal("online", Call("Label", Member("Web")));
        Assert.Equal("in store", Call("Label", Member("Store")));
        Assert.Equal("call_center", Call("Label", Member("Phone")));

        Assert.Equal("Store", Call("Text", Member("Store")));
        Assert.Equal("call_center", Call("Text", Member("Phone")));
    }

    [Fact]
    public void QualifiedMember_AndEquality_Run()
    {
        Assert.Equal(Member("Store"), Call("Pick"));
        Assert.Equal(true, Call("IsWeb", Member("Web")));
        Assert.Equal(false, Call("IsWeb", Member("Phone")));
    }

    // -------------------------------------------------------------------------
    // An enum-typed field on a shape
    // -------------------------------------------------------------------------

    [Fact]
    public void ShapeField_ParsesThroughTheEnumBoundary()
    {
        var order = Compiled.GetType("Test.Enums.Order")!;

        var (ok, value, errors) = Parse(order, "Parse",
            new Dictionary<string, object?> { ["Channel"] = "call_center", ["Note"] = "n" });
        Assert.True(ok, string.Join("; ", errors));
        Assert.Equal(Member("Phone"), Call("ChannelOf", value));

        var (okInt, valueInt, _) = Parse(order, "Parse",
            new Dictionary<string, object?> { ["Channel"] = 5, ["Note"] = "n" });
        Assert.True(okInt);
        Assert.Equal(Member("Store"), Call("ChannelOf", valueInt));
    }

    [Fact]
    public void ShapeField_UnknownValue_IsReportedAtTheFieldPath()
    {
        var order = Compiled.GetType("Test.Enums.Order")!;

        var (ok, _, errors) = Parse(order, "Parse",
            new Dictionary<string, object?> { ["Channel"] = "fax", ["Note"] = "n" });
        Assert.False(ok);
        var error = Assert.Single(errors);
        Assert.Equal("Channel", error.Path);
        Assert.Equal("UnknownEnumValue", error.Code);
        Assert.Equal("Web, Store, Phone, call_center", error.Meta!["availableValues"]);
    }

    [Fact]
    public void ShapeField_Errors_Accumulate_AndDraftTolerantsAMissingField()
    {
        var order = Compiled.GetType("Test.Enums.Order")!;

        var (ok, _, errors) = Parse(order, "Parse", new Dictionary<string, object?> { ["Channel"] = "fax" });
        Assert.False(ok);
        Assert.Contains(errors, e => e.Path == "Channel" && e.Code == "UnknownEnumValue");
        Assert.Contains(errors, e => e.Path == "Note" && e.Code == "MissingRequired");

        var (okDraft, _, draftErrors) = Parse(order, "ParseDraft", new Dictionary<string, object?> { ["Channel"] = "fax" });
        Assert.False(okDraft);
        Assert.Equal("Channel", Assert.Single(draftErrors).Path);
    }

    // -------------------------------------------------------------------------

    private static Assembly CompileFixture()
    {
        var module = TrulicParser.Parse(Fixture);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException(
                "Fixture failed analysis:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "Enums_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            RoslynReferences.NrtStrictOptions);

        using var pe = new MemoryStream();
        var result = CompilationCache.Emit(compilation, pe);
        if (!result.Success)
            throw new InvalidOperationException(
                "Fixture failed to compile:\n" + string.Join("\n",
                    result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                        .Select(d => $"  {d.Location}: {d.GetMessage()}")));
        return Assembly.Load(pe.ToArray());
    }
}
