using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Ties the two tables every built-in constructor surface rests on (#795,
/// #798, ADR-0029).
/// <para>
/// <c>BuiltInConstructors</c> decides what
/// <c>BuiltInConstructorAnalyzer</c> ACCEPTS.
/// <c>ExpressionEmitter.IntrinsicConstructors</c> decides what actually LOWERS.
/// A constructor in the first and not the second passes analysis. It then emits
/// a call to a host member that may not exist. A constructor in the second and
/// not the first is refused on a program the emitter could lower.
/// </para>
/// <para>
/// The two sides are read from different files, so neither can drift without
/// this failing. <c>ScalarLiteralClaimCorrespondenceTests</c> is the same shape
/// for the literal spellings. The equivalent gap there was a shipped soundness
/// defect.
/// </para>
/// <para>
/// The OWNER is an axis, read from the table rather than listed, so a third
/// built-in scalar with constructors crosses every question here on the day it
/// is added.
/// </para>
/// </summary>
public class BuiltInConstructorSurfaceTests
{
    public static TheoryData<string> OwnerNames()
    {
        var data = new TheoryData<string>();
        foreach (var owner in BuiltInConstructors.Owners) data.Add(owner);
        return data;
    }

    private static string[] EmitterLowered(string owner) =>
        ExpressionEmitter.IntrinsicConstructorNames
            .Where(pair => pair.Head == owner)
            .Select(pair => pair.Member)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    private static string[] AnalyzerAccepted(string owner) =>
        BuiltInConstructors.CallNames
            .Where(pair => pair.Owner == owner)
            .Select(pair => pair.Member)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    [Theory]
    [MemberData(nameof(OwnerNames))]
    public void EveryConstructorTheAnalyzerAccepts_IsOneTheEmitterLowers(string owner)
    {
        var accepted = AnalyzerAccepted(owner);

        // A derivation that returned nothing would make the sweep vacuous.
        Assert.NotEmpty(accepted);

        Assert.Equal(EmitterLowered(owner), accepted);
    }

    /// <summary>
    /// The emitter's table carries no pair whose head is not an owner here. A
    /// lowering with no analyzer row is a spelling nothing closes.
    /// </summary>
    [Fact]
    public void EveryLoweringTheEmitterCarries_HasAnOwnerInTheSurfaceTable()
    {
        var strays = ExpressionEmitter.IntrinsicConstructorNames
            .Where(pair => BuiltInConstructors.Named(pair.Head, pair.Member) is null)
            .Select(pair => $"{pair.Head}.{pair.Member}")
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        // `List.Repeat` and the two `Bytes` forms are lowered without a
        // constructor surface, because neither name is a built-in SCALAR whose
        // members would otherwise reach the emitter unwatched.
        Assert.Equal(["Bytes.FromHex", "Bytes.FromString", "List.Repeat"], strays);
    }

    /// <summary>
    /// The VALUE spelling has no entry in the emitter's constructor table. It
    /// lowers through the scalar ABI as an ordinary qualified name. So it must
    /// NOT appear there. Stating that keeps the sweep above honest.
    /// </summary>
    [Fact]
    public void TheValueSpelling_IsNotACompileTimeConstructor()
    {
        var values = BuiltInConstructors.All
            .SelectMany(o => o.Constructors.Where(c => c.IsValue).Select(c => $"{o.Name}.{c.Name}"))
            .ToArray();

        Assert.Equal(["Zone.Utc"], values);
        Assert.DoesNotContain("Utc", EmitterLowered("Zone"));
    }

    /// <summary>
    /// EVERY public member the runtime type carries, derived rather than
    /// listed. Emitted code lives in another assembly, so those members are
    /// public. On a <c>Zone.</c> path the language offers three of them and
    /// refuses the rest.
    /// <para>
    /// Derived because a hand-written list probed with <c>GetMethod</c> could
    /// not see a PROPERTY at all. <c>Zone.Utc.Id</c> reached one, and the gate
    /// was blind to it by construction. A FIELD is the same blind spot one step
    /// over, so the filter names all three.
    /// </para>
    /// </summary>
    public static TheoryData<string, string> PublicRuntimeMembers()
    {
        var data = new TheoryData<string, string>();
        foreach (var owner in BuiltInConstructors.Owners)
        foreach (var name in RuntimeTypeOf(owner)
            .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static
                | BindingFlags.DeclaredOnly)
            .Where(m => m.MemberType is MemberTypes.Method or MemberTypes.Property
                or MemberTypes.Field)
            .Select(m => m.Name)
            .Where(n => !n.StartsWith("get_", StringComparison.Ordinal)
                && !n.StartsWith("set_", StringComparison.Ordinal)
                && !n.StartsWith("op_", StringComparison.Ordinal)
                && n is not ("Equals" or "GetHashCode" or "ToString"))
            .Distinct(StringComparer.Ordinal))
        {
            data.Add(owner, name);
        }
        return data;
    }

    /// <summary>
    /// The runtime type an owner's ABI lands on, read from the scalar ABI table
    /// rather than written down beside it, so an owner whose host type moves
    /// fails here rather than being swept against a stale one.
    /// <para>
    /// The POLICY, not <c>CommonEmitter.MapType</c>: that wrapper answers from
    /// the module being emitted, and its declaration set is thread-static, so
    /// the answer here would depend on what ran before.
    /// </para>
    /// </summary>
    private static Type RuntimeTypeOf(string owner)
    {
        var csType = global::Trulic.Compiler.CodeGen.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(owner);
        var found = typeof(Trulic.Runtime.Zone).Assembly.GetType(csType);
        Assert.True(found is not null, $"`{owner}` maps to `{csType}`, which the runtime has no type for");
        return found!;
    }

    /// <summary>
    /// Every public runtime member on a <c>Zone.</c> path is either one the
    /// surface NAMES, or one the analyzer REFUSES. Asserted by running the
    /// analyzer rather than by reading the list, so the claim is about
    /// behaviour.
    /// </summary>
    [Theory]
    [MemberData(nameof(PublicRuntimeMembers))]
    public void APublicRuntimeMember_IsEitherNamedBySurface_OrRefused(string owner, string member)
    {
        var refusals = Refusals($"{owner}.{member}");

        if (BuiltInConstructors.Named(owner, member) is not null)
        {
            // A constructor written in its own form is silent; the wrong form
            // has its own rows in BuiltInConstructorAnalyzerTests.
            return;
        }

        var refusal = Assert.Single(refusals);
        Assert.Equal(DiagnosticCodes.InvalidBuiltInConstructor, refusal.Code);
        Assert.Contains(member, refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The host ABI is reached through a longer path too. `Zone.Utc.Id`
    /// compiled and answered, because the analyzer matched a two-part path
    /// only.
    /// </summary>
    [Theory]
    [InlineData("Zone.Utc.Id")]
    [InlineData("Zone.Utc.Whatever")]
    [InlineData("Zone.Of(\"UTC\").Id")]
    [InlineData("CalendarDuration.Months(1).Months")]
    [InlineData("CalendarDuration.Of(1, 2, 3).Whatever")]
    public void APathThroughABuiltInValue_IsRefused(string expression)
    {
        var refusal = Assert.Single(
            Refusals(expression), d => d.Message.Contains("carries none", StringComparison.Ordinal));

        Assert.Equal(DiagnosticCodes.InvalidBuiltInConstructor, refusal.Code);
    }

    /// <summary>
    /// One declaration of every kind the parser accepts. The axis below is
    /// READ from the switch that decides which kinds bind a type name.
    /// </summary>
    private const string EveryDeclarationKind = """
        module Test.Kinds

        shape AShape {
          Label: String
        }

        entity AnEntity {
          Id: Uuid
          Label: String
        }

        union AUnion {
          One
          Two
        }

        error AnError {
          Bad
        }

        trait ATrait {
          Label: String
        }

        type AnAlias: String

        tag ATag

        pure AFunction(t: String): String { return t; }
        """;

    /// <summary>
    /// Every declaration kind that can bind the name <c>Zone</c>, plus the two
    /// that bind the CALL spelling instead.
    /// <see cref="TheDeclarationAxis_ReadsTheSwitchThatBindsATypeName"/> fails
    /// until a new kind has a row here.
    /// </summary>
    public static TheoryData<string, string> Declarations()
    {
        var data = new TheoryData<string, string>();
        foreach (var owner in BuiltInConstructors.Owners)
        {
            foreach (var declaration in BindsTheName(owner)) data.Add(owner, declaration);
            data.Add(owner, $"pure {owner}(t: String): String {{ return t; }}");
            data.Add(owner, $"extern {owner}(t: String): String");
        }
        return data;
    }

    private static string[] BindsTheName(string owner) =>
    [
        $"shape {owner} {{\n  Label: String\n}}",
        $"entity {owner} {{\n  Id: Uuid\n  Label: String\n}}",
        $"union {owner} {{\n  One\n  Two\n}}",
        $"error {owner} {{\n  Bad\n}}",
        $"trait {owner} {{\n  Label: String\n}}",
        $"type {owner}: String",
        $"tag {owner}",
    ];

    /// <summary>
    /// The axis above covers every kind <c>VariantDomains.DeclaredTypeName</c>
    /// recognises. A kind with no row here reaches the run-time entry point
    /// unwatched. The derivation is what keeps the sweep honest.
    /// </summary>
    [Fact]
    public void TheDeclarationAxis_ReadsTheSwitchThatBindsATypeName()
    {
        var recognized = Kinds(TrulicParser.Parse(EveryDeclarationKind).Declarations);

        // A derivation that returned nothing would make the sweep vacuous.
        Assert.NotEmpty(recognized);

        var covered = BindsTheName("Zone")
            .SelectMany(d => TrulicParser.Parse("module Test.Axis\n" + d).Declarations)
            .Select(d => d.GetType().Name);

        Assert.Empty(recognized.Except(covered, StringComparer.Ordinal));
    }

    /// <summary>
    /// The collision message tells the author which declaration takes the name
    /// over. It hand-writes that list, and the list is
    /// <c>VariantDomains.TakesTheCSharpName</c> over the axis above. So a new
    /// declaration kind fails here rather than shipping a message that omits
    /// it. <see cref="TheDeclarationAxis_ReadsTheSwitchThatBindsATypeName"/>
    /// forces the row, and this reads the row's keyword.
    /// </summary>
    [Fact]
    public void TheCollisionMessage_NamesEveryKindThatTakesTheName()
    {
        var message = Assert.Single(
            BuiltInConstructorAnalyzer.Analyze(
                TrulicParser.Parse(
                    "module Test.Collision\n"
                    + "pure Rule(Zone: String): Boolean { return Zone.Anything == 1; }"),
                [])).Message;

        var byKeyword = BindsTheName("Zone")
            .Select(declaration => (
                Keyword: declaration.Split(' ')[0],
                Declared: TrulicParser.Parse("module Test.Axis\n" + declaration)
                    .Declarations.Single()))
            .ToList();

        // A derivation that returned nothing would make the sweep vacuous.
        Assert.NotEmpty(byKeyword);

        foreach (var (keyword, declared) in byKeyword)
        {
            Assert.Equal(
                VariantDomains.TakesTheCSharpName(declared),
                message.Contains($"`{keyword}`", StringComparison.Ordinal));
        }
    }

    private static List<string> Kinds(IEnumerable<Ast.AstNode> declarations) =>
        declarations
            .Where(d => VariantDomains.DeclaredTypeName(d) is not null)
            .Select(d => d.GetType().Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// WHO OWNS THE NAME has one answer, and the two halves must give it.
    /// <para>
    /// The analyzer declines for the owner it reads. The other side is the
    /// EMITTED TEXT. It reads the head of the emitted path, against the C# name
    /// the module's own declaration lands under. Reading what emission
    /// REGISTERED asks a different question. That question answers yes for
    /// <c>trait Zone</c> and <c>tag Zone</c>, which land as <c>IZone</c> and
    /// <c>ZoneAttribute</c>. The emitted <c>Zone</c> then still reads the
    /// runtime type, and <c>Zone.Named</c> throws at run time.
    /// </para>
    /// <para>
    /// A function of the name owns no C# type at all. It silences the analyzer
    /// while the emitter maps every <c>Zone</c> path to
    /// <c>Trulic.Runtime.Zone</c>. The gate is then off over code that reaches
    /// the run-time entry point.
    /// </para>
    /// <para>
    /// The analyzer side reaches <c>EmittedTypeNames.ForDeclaration</c> through
    /// production code, and the expected side must not. Both sides derived from
    /// that switch agree whatever it answers, so a wrong entry moves them
    /// together and this passes. The expected side reads the type names the
    /// emitted C# DECLARES, through the host's own parser.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(Declarations))]
    public void TheTwoHalves_AgreeOnWhoOwnsTheName(string owner, string declaration)
    {
        var module = TrulicParser.Parse(
            $"module Test.OwnBuiltIn\n{declaration}\n"
            + $"pure F(): Boolean {{ return {owner}.Anything == 1; }}");

        var emitted = EmittedFiles(module);
        var head = EmittedHead(emitted);
        // The analyzer answers for every owner at once, so the verdict for THIS
        // owner is the refusals whose message names its path.
        var analyzerDeclined = BuiltInConstructorAnalyzer.Analyze(module, [module])
            .All(d => !d.Message.Contains($"{owner}.Anything", StringComparison.Ordinal));
        var emitterOwns = TypesDeclaredIn(emitted).Contains(head);

        Assert.True(
            analyzerDeclined == emitterOwns,
            $"The analyzer {(analyzerDeclined ? "declined" : "refused")} and the emitted head is "
            + $"`{head}`, which this module {(emitterOwns ? "declares" : "does not declare")}. "
            + "Analyzer silence over an emitted head the module never declares leaves every "
            + $"`{owner}` path bound to the built-in with nothing watching it.");
    }

    private static List<string> EmittedFiles(Ast.ModuleDecl module)
    {
        CommonEmitter.SetBuiltInNamesOwnedInCSharp(null);
        return CSharpEmitter.Emit(module).Select(e => e.SourceText).ToList();
    }

    /// <summary>The head of the emitted <c>Zone.Anything</c> path, which is
    /// what the host actually resolves.</summary>
    private static string EmittedHead(IEnumerable<string> emitted)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            string.Join("\n", emitted), @"([A-Za-z_][A-Za-z0-9_.]*)\.Anything");

        Assert.True(match.Success, "the probe expression is not in the emitted C#");
        return match.Groups[1].Value;
    }

    /// <summary>Every type name the emitted C# declares, read by the host's own
    /// parser. A dotted head such as <c>Trulic.Runtime.Zone</c> matches none of
    /// them. A bare head matches only a type this module emits.</summary>
    private static HashSet<string> TypesDeclaredIn(IEnumerable<string> emitted) =>
        emitted
            .SelectMany(file => Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(file)
                .GetRoot()
                .DescendantNodes()
                .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.BaseTypeDeclarationSyntax>())
            .Select(declared => declared.Identifier.Text)
            .ToHashSet(StringComparer.Ordinal);

    private static List<Diagnostic> Refusals(string expression)
    {
        var module = TrulicParser.Parse(
            "module Test.Surface\n"
            + "pure Rule(): Boolean\n"
            + "{\n"
            + $"  return TrulicText.Of({expression}) == \"x\";\n"
            + "}");

        return BuiltInConstructorAnalyzer.Analyze(module, [module]).ToList();
    }

    /// <summary>
    /// The derivation is not vacuous, and it reaches the two members that
    /// matter: <c>Named</c> throws at run time, and <c>Id</c> is a PROPERTY the
    /// old probe could not see.
    /// </summary>
    [Fact]
    public void TheDerivedMemberSet_ReachesTheHostAbi()
    {
        var members = PublicRuntimeMembers()
            .Cast<object[]>()
            .Select(row => $"{(string)row[0]}.{(string)row[1]}")
            .ToArray();

        Assert.Contains("Zone.Named", members);
        Assert.Contains("Zone.Id", members);
        Assert.Contains("Zone.Project", members);
        Assert.Contains("Zone.OffsetAt", members);
        // The two the span reads its counts back through, and the two spellings
        // the host gives the shorthand constructors.
        Assert.Contains("CalendarDuration.Months", members);
        Assert.Contains("CalendarDuration.Days", members);
        Assert.Contains("CalendarDuration.OfMonths", members);
        Assert.Contains("CalendarDuration.OfDays", members);
    }
}
