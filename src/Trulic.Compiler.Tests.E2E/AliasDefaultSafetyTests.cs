using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// End-to-end runtime tests for #1577 (null alias base rejected before any check runs)
/// and #1760 (alias default classification and runtime guards across operations, arrays,
/// chains, secret bases, and JSON serialization).
/// </summary>
public sealed class AliasDefaultSafetyTests
{
    private static readonly Lazy<MetadataReference[]> CachedRefs = new(() =>
    [
        MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Console).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(System.Collections.Immutable.ImmutableArray).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(JsonSerializer).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Option).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(System.Numerics.BigInteger).Assembly.Location),
        MetadataReference.CreateFromFile(Assembly.Load("System.Runtime").Location),
        MetadataReference.CreateFromFile(Assembly.Load("System.Collections").Location),
        MetadataReference.CreateFromFile(Assembly.Load("netstandard").Location),
    ], LazyThreadSafetyMode.ExecutionAndPublication);

    private static Assembly CompileAndLoad(string trulicSource, string? hostCSharp = null, string? extraModule = null)
    {
        var modules = new List<ParsedModule> { TrulicParser.Parse(trulicSource) };
        if (extraModule is not null)
            modules.Add(TrulicParser.Parse(extraModule));

        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);

        var trees = new List<SyntaxTree>();
        foreach (var module in modules)
        {
            foreach (var (hint, code) in CSharpEmitter.Emit(module, modules))
                trees.Add(CSharpSyntaxTree.ParseText(code, path: hint));
        }
        if (hostCSharp is not null)
            trees.Add(CSharpSyntaxTree.ParseText(hostCSharp, path: "Host.cs"));

        var compilation = CSharpCompilation.Create(
            $"AliasSafety_{Guid.NewGuid():N}",
            trees,
            CachedRefs.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var ms = new MemoryStream();
        var emit = compilation.Emit(ms);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        ms.Position = 0;
        return Assembly.Load(ms.ToArray());
    }

    private static void RunHost(Assembly assembly, string methodName)
    {
        var host = assembly.GetType("HostRunner")!;
        var method = host.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static)!;
        try
        {
            method.Invoke(null, null);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
        }
    }

    [Fact]
    public void Issue1577_NullBaseRejectedStructurallyBeforeChecks_AtConstructionEntryAndBoundary()
    {
        const string source = """
            module P4.Refs

            tag Secret propagates redacts

            type Code: String
              check value.Length == 3 rejects InvalidCode("a code has three characters")

            type Names: List<String>
              check value.Length > 0 rejects NoNames("at least one name")

            shape Account {
              Balance: Integer
            }

            type Vip: Account
              check value.Balance > 100 rejects NotVip("a VIP holds more than 100")

            shape Holder {
              Code: Code
              @Secret
              SecretCode: Code
            }

            pure ReadCode(code: Code): Integer
            {
              return code.Value.Length

              verify "reads" { ("abc") == 3 }
            }

            pure ReadNames(names: Names): Integer
            {
              return names.Value.Length

              verify "reads" { (["a"]) == 1 }
            }

            pure ReadVip(vip: Vip): Integer
            {
              return vip.Value.Balance

              verify "reads" { (Account { Balance: 200 }) == 200 }
            }

            pure ConstantCode(code: Code): Integer
            {
              return 42

              verify "ignores param" { ("abc") == 42 }
            }
            """;

        const string host = """
            using System;
            using System.Collections.Generic;
            using P4.Refs;
            using Trulic.Runtime;

            public static class HostRunner
            {
                private static AliasValidationException AssertThrowsAlias(Action action)
                {
                    try
                    {
                        action();
                        throw new Exception("Expected AliasValidationException, but succeeded.");
                    }
                    catch (AliasValidationException ex)
                    {
                        return ex;
                    }
                }

                public static void Run()
                {
                    // 1. Entry checks with default(Code), default(Vip), and ignored-param ConstantCode(default)
                    var exReadCode = AssertThrowsAlias(() => RefsFunctions.ReadCode(default));
                    if (exReadCode.Error.Code != "MissingRequired" || exReadCode.Rejection is not null)
                        throw new Exception($"ReadCode wrong failure: code={exReadCode.Error.Code}, rej={exReadCode.Rejection}");

                    var exReadVip = AssertThrowsAlias(() => RefsFunctions.ReadVip(default));
                    if (exReadVip.Error.Code != "MissingRequired" || exReadVip.Rejection is not null)
                        throw new Exception($"ReadVip wrong failure: code={exReadVip.Error.Code}, rej={exReadVip.Rejection}");

                    var exConst = AssertThrowsAlias(() => RefsFunctions.ConstantCode(default));
                    if (exConst.Error.Code != "MissingRequired" || exConst.Rejection is not null)
                        throw new Exception($"ConstantCode wrong failure: code={exConst.Error.Code}, rej={exConst.Rejection}");

                    // 2. Control: ReadNames(default) has empty TrulicList (non-null) -> fails predicate with NoNames
                    var exNames = AssertThrowsAlias(() => RefsFunctions.ReadNames(default));
                    if (exNames.Error.Message != "at least one name" || !Equals(exNames.Rejection, Names.NoNames))
                        throw new Exception($"ReadNames control mismatch: msg={exNames.Error.Message}, rej={exNames.Rejection}");

                    // 3. Direct construction with null base rejects structurally before predicate
                    var exCreateCode = AssertThrowsAlias(() => Code.Create(null!));
                    if (exCreateCode.Error.Code != "MissingRequired" || exCreateCode.Rejection is not null)
                        throw new Exception($"Code.Create(null) wrong failure: {exCreateCode}");

                    var exCtorCode = AssertThrowsAlias(() => _ = new Code(null!));
                    if (exCtorCode.Error.Code != "MissingRequired" || exCtorCode.Rejection is not null)
                        throw new Exception($"new Code(null) wrong failure: {exCtorCode}");

                    var exCastCode = AssertThrowsAlias(() => { var _ = (Code)(string)null!; });
                    if (exCastCode.Error.Code != "MissingRequired" || exCastCode.Rejection is not null)
                        throw new Exception($"(Code)null wrong failure: {exCastCode}");

                    var exCreateVip = AssertThrowsAlias(() => Vip.Create(null!));
                    if (exCreateVip.Error.Code != "MissingRequired" || exCreateVip.Rejection is not null)
                        throw new Exception($"Vip.Create(null) wrong failure: {exCreateVip}");

                    if (Code.Validate(null!)) throw new Exception("Code.Validate(null) must be false");
                    if (Vip.Validate(null!)) throw new Exception("Vip.Validate(null) must be false");

                    // 4. Real predicate failure on non-null value keeps declared rejection
                    var realFail = Code.Create("ab");
                    if (!realFail.IsError || !Equals(realFail.Error, Code.InvalidCode))
                        throw new Exception($"Expected InvalidCode rejection for 'ab', got {realFail}");

                    var realFailCast = AssertThrowsAlias(() => { var _ = (Code)"ab"; });
                    if (!Equals(realFailCast.Rejection, Code.InvalidCode))
                        throw new Exception($"Expected InvalidCode on cast, got {realFailCast.Rejection}");

                    // 5. Boundary parser: root null, nested path, redaction, real predicate failure
                    var parsedNullCode = Code.Parse(null);
                    if (parsedNullCode.IsSuccess || parsedNullCode.Errors.Count != 1 || parsedNullCode.Errors[0].Code != "MissingRequired" || parsedNullCode.Errors[0].Path != "")
                        throw new Exception($"Code.Parse(null) mismatch: {parsedNullCode}");

                    var parsedNullVip = Vip.Parse(null);
                    if (parsedNullVip.IsSuccess || parsedNullVip.Errors.Count != 1 || parsedNullVip.Errors[0].Code != "MissingRequired")
                        throw new Exception($"Vip.Parse(null) mismatch: {parsedNullVip}");

                    var parsedHolder = Holder.Parse(new Dictionary<string, object?>
                    {
                        ["Code"] = null,
                        ["SecretCode"] = "topsecretvalue",
                    });
                    if (parsedHolder.IsSuccess || parsedHolder.Errors.Count != 2)
                        throw new Exception($"Holder.Parse expected 2 errors, got {parsedHolder}");
                    if (parsedHolder.Errors[0].Path != "Code" || parsedHolder.Errors[0].Code != "MissingRequired")
                        throw new Exception($"Nested null mismatch: {parsedHolder.Errors[0]}");
                    if (parsedHolder.Errors[1].Path != "SecretCode" || parsedHolder.Errors[1].Code != "InvalidCode")
                        throw new Exception($"Nested secret fail mismatch: {parsedHolder.Errors[1]}");
                    if (parsedHolder.Errors[1].Message?.Contains("topsecretvalue", StringComparison.Ordinal) == true)
                        throw new Exception($"Secret leaked in parse error message: {parsedHolder.Errors[1]}");
                }
            }
            """;

        var asm = CompileAndLoad(source, host);
        RunHost(asm, "Run");
    }

    [Fact]
    public void Issue1760_AllThreeClassifications_RuntimeGuardsArraysChainsSecretBaseAndJson()
    {
        const string source = """
            module P4.Defaults

            tag Secret propagates redacts

            // Valid default (0 >= 0)
            type NonNeg: Integer
              check value >= 0 rejects Negative("must be non-negative")

            type OuterNonNeg: NonNeg

            // Invalid default (0 > 0 is false)
            type Positive: Integer
              check value > 0 rejects NotPositive("must be positive")

            type OuterPos: Positive

            // Unknown default (Date check is host-only -> CoreIR refuses -> Unknown)
            type AfterYearZero: Date
              check value.Year >= 1 rejects TooEarly("year >= 1")

            type AfterYear2000: Date
              check value.Year >= 2000 rejects TooOld("year >= 2000")

            // Secret base shape
            shape SecretCred {
              @Secret
              Token: String
            }

            type ValidCred: SecretCred
              check value.Token.Length >= 8 rejects WeakToken("at least 8 chars")
            """;

        const string host = """
            using System;
            using System.Diagnostics;
            using System.Reflection;
            using System.Text.Json;
            using P4.Defaults;
            using Trulic.Runtime;
            using Trulic.Runtime.Internal;

            public static class HostRunner
            {
                private static void AssertThrows<TEx>(Action action, string label) where TEx : Exception
                {
                    try
                    {
                        action();
                        throw new Exception($"Expected {typeof(TEx).Name} for {label}, but succeeded.");
                    }
                    catch (TEx)
                    {
                    }
                }

                private static void AssertKind(Type t, TrulicAliasDefaultKind expected)
                {
                    var attr = t.GetCustomAttribute<TrulicAliasDefaultAttribute>()
                        ?? throw new Exception($"Missing TrulicAliasDefaultAttribute on {t.Name}");
                    if (attr.Kind != expected)
                        throw new Exception($"{t.Name}: expected {expected}, got {attr.Kind}");
                }

                public static void Run()
                {
                    // 1. Published classifications across metadata
                    AssertKind(typeof(NonNeg), TrulicAliasDefaultKind.Valid);
                    AssertKind(typeof(OuterNonNeg), TrulicAliasDefaultKind.Valid);
                    AssertKind(typeof(Positive), TrulicAliasDefaultKind.Invalid);
                    AssertKind(typeof(OuterPos), TrulicAliasDefaultKind.Invalid);
                    AssertKind(typeof(AfterYearZero), TrulicAliasDefaultKind.Unknown);
                    AssertKind(typeof(AfterYear2000), TrulicAliasDefaultKind.Unknown);
                    AssertKind(typeof(ValidCred), TrulicAliasDefaultKind.Invalid);

                    // 2. Valid default equals constructed zero with identical hash
                    NonNeg defNonNeg = default;
                    NonNeg zeroNonNeg = NonNeg.Create(0).Value;
                    if (!defNonNeg.Equals(zeroNonNeg) || defNonNeg != zeroNonNeg)
                        throw new Exception("default(NonNeg) must equal constructed 0");
                    if (defNonNeg.GetHashCode() != zeroNonNeg.GetHashCode())
                        throw new Exception("default(NonNeg) hash must match constructed 0");
                    if (defNonNeg.Value != 0 || (long)defNonNeg != 0)
                        throw new Exception("default(NonNeg) value mismatch");
                    if (JsonSerializer.Serialize(defNonNeg) != "0")
                        throw new Exception("default(NonNeg) JSON mismatch");

                    // 3. Invalid default (including array element and alias chain) throws on every use
                    Positive[] arr = new Positive[1];
                    Positive bad = arr[0];
                    Positive good = Positive.Create(5).Value;

                    AssertThrows<AliasValidationException>(() => _ = bad.Value, "read");
                    AssertThrows<AliasValidationException>(() => { bad.Deconstruct(out _); }, "deconstruct");
                    AssertThrows<AliasValidationException>(() => _ = bad + 1, "arithmetic");
                    AssertThrows<AliasValidationException>(() => _ = bad.CompareTo(good), "CompareTo lhs");
                    AssertThrows<AliasValidationException>(() => _ = good.CompareTo(bad), "CompareTo rhs");
                    AssertThrows<AliasValidationException>(() => _ = bad > good, "operator >");
                    AssertThrows<AliasValidationException>(() => _ = bad < good, "operator <");
                    AssertThrows<AliasValidationException>(() => _ = bad.Equals(good), "Equals lhs");
                    AssertThrows<AliasValidationException>(() => _ = good.Equals(bad), "Equals rhs");
                    AssertThrows<AliasValidationException>(() => _ = bad == good, "operator ==");
                    AssertThrows<AliasValidationException>(() => _ = bad.GetHashCode(), "GetHashCode");
                    AssertThrows<AliasValidationException>(() => { long _ = bad; }, "implicit conversion");
                    AssertThrows<JsonException>(() => JsonSerializer.Serialize(bad), "JSON serialize");

                    // Safe ToString and DebuggerDisplay never throw
                    if (bad.ToString() != "<invalid Positive>")
                        throw new Exception($"Unexpected bad.ToString(): '{bad}'");
                    if (typeof(Positive).GetCustomAttribute<DebuggerDisplayAttribute>() is null)
                        throw new Exception("Missing DebuggerDisplayAttribute on Positive");

                    // Alias chain: default(OuterPos) and OuterPos.Create(default(Positive)) both throw
                    OuterPos badChain = (new OuterPos[1])[0];
                    AssertThrows<AliasValidationException>(() => _ = badChain.Value, "chain read");
                    AssertThrows<AliasValidationException>(() => _ = OuterPos.Create(default), "chain Create(default)");
                    if (badChain.ToString() != "<invalid OuterPos>")
                        throw new Exception($"Unexpected badChain.ToString(): '{badChain}'");

                    // 4. Unknown default runs actual checks on use without a solver
                    AfterYearZero okUnknown = (new AfterYearZero[1])[0]; // default DateOnly is 0001-01-01 -> Year == 1 >= 1 -> passes!
                    AfterYearZero constructedOk = AfterYearZero.Create(new DateOnly(1, 1, 1)).Value;
                    if (!okUnknown.Equals(constructedOk) || okUnknown.GetHashCode() != constructedOk.GetHashCode())
                        throw new Exception("Valid unknown default must equal constructed value with identical hash");

                    AfterYear2000 badUnknown = (new AfterYear2000[1])[0]; // Year == 1 < 2000 -> fails!
                    AssertThrows<AliasValidationException>(() => _ = badUnknown.Value, "unknown invalid read");
                    AssertThrows<JsonException>(() => JsonSerializer.Serialize(badUnknown), "unknown invalid JSON");
                    if (badUnknown.ToString() != "<invalid AfterYear2000>")
                        throw new Exception($"Unexpected badUnknown.ToString(): '{badUnknown}'");

                    // 5. Secret base: no leak on failed construction, safe ToString, failed JSON write
                    try
                    {
                        _ = new ValidCred(new SecretCred("s3cr3t"));
                        throw new Exception("Expected weak secret cred to throw");
                    }
                    catch (AliasValidationException ex)
                    {
                        if (ex.Message.Contains("s3cr3t", StringComparison.Ordinal))
                            throw new Exception($"Secret leaked into exception message: {ex.Message}");
                    }

                    ValidCred defCred = default;
                    if (defCred.ToString() != "<invalid ValidCred>")
                        throw new Exception($"Unexpected defCred.ToString(): '{defCred}'");
                    AssertThrows<JsonException>(() => JsonSerializer.Serialize(defCred), "secret default JSON");

                    ValidCred okCred = ValidCred.Create(new SecretCred("super-secret-token")).Value;
                    if (okCred.ToString().Contains("super-secret-token", StringComparison.Ordinal))
                        throw new Exception($"Secret leaked into ToString(): {okCred}");
                }
            }
            """;

        var asm = CompileAndLoad(source, host);
        RunHost(asm, "Run");
    }

    [Fact]
    public void ReviewRegressions_UncheckedRefChain_StructurallyInvalidDefaults_AndGenericSecretRedaction()
    {
        const string source = """
            module P4.ReviewRegressions

            tag Secret propagates redacts

            // P1-1: constrained alias over unchecked alias over reference type
            type Text: String

            type AnyCode: Text
              check true rejects Impossible

            type NonEmptyCode: Text
              check value.Value.Length > 0 rejects Empty

            // P1-2: constrained alias over type-union struct and non-zero enum with `check true`
            union Pick(Integer, String)

            type AnyPick: Pick
              check true rejects Impossible

            enum NonZero {
              A = 1
              B = 2
            }

            type AnyEnum: NonZero
              check true rejects Impossible

            // P1-3: secret redaction through closed generics and union type cases
            shape Credentials {
              @Secret
              Token: String
            }

            shape Box<T> {
              Item: T
            }

            type StrongBox: Box<Credentials>
              check value.Item.Token.Length >= 12 rejects TooShort("too short")

            union SecretUnion(Credentials, Integer)

            type StrongUnion: SecretUnion
              check false rejects NeverValid("never")
            """;

        const string host = """
            using System;
            using System.Text.Json;
            using P4.ReviewRegressions;
            using Trulic.Runtime;

            public static class HostRunner
            {
                private static TEx AssertThrows<TEx>(Action action, string label) where TEx : Exception
                {
                    try { action(); }
                    catch (TEx ex) { return ex; }
                    catch (Exception ex) { throw new Exception($"{label}: expected {typeof(TEx).Name}, got {ex.GetType().Name}: {ex.Message}"); }
                    throw new Exception($"{label}: expected {typeof(TEx).Name}, succeeded");
                }

                public static void Run()
                {
                    // P1-1: null through unchecked alias chain rejected as MissingRequired before predicate
                    if (AnyCode.Validate(default(Text)))
                        throw new Exception("AnyCode.Validate(default(Text)) must be false");
                    var exCreate = AssertThrows<AliasValidationException>(() => AnyCode.Create(default(Text)), "AnyCode.Create(default)");
                    if (exCreate.Error.Code != "MissingRequired")
                        throw new Exception($"Expected MissingRequired, got {exCreate.Error.Code}");
                    if (NonEmptyCode.Validate(default(Text)))
                        throw new Exception("NonEmptyCode.Validate(default(Text)) must be false");
                    var exLen = AssertThrows<AliasValidationException>(() => _ = new NonEmptyCode(default(Text)), "NonEmptyCode(default)");
                    if (exLen.Error.Code != "MissingRequired")
                        throw new Exception($"Expected MissingRequired, got {exLen.Error.Code}");
                    AssertThrows<AliasValidationException>(() => _ = default(AnyCode).Value, "default(AnyCode).Value");

                    // P1-2: type-union and non-zero enum defaults rejected at runtime and on JSON write
                    if (AnyPick.Validate(default(Pick)))
                        throw new Exception("AnyPick.Validate(default(Pick)) must be false");
                    AssertThrows<AliasValidationException>(() => _ = default(AnyPick).Value, "default(AnyPick).Value");
                    AssertThrows<JsonException>(() => JsonSerializer.Serialize(default(AnyPick)), "JSON default(AnyPick)");

                    if (AnyEnum.Validate(default(NonZero)))
                        throw new Exception("AnyEnum.Validate(default(NonZero)) must be false");
                    AssertThrows<AliasValidationException>(() => _ = default(AnyEnum).Value, "default(AnyEnum).Value");
                    AssertThrows<JsonException>(() => JsonSerializer.Serialize(default(AnyEnum)), "JSON default(AnyEnum)");

                    // Valid controls still succeed
                    var validPick = AnyPick.Create(new Pick(42L)).Value;
                    if (!validPick.Value.TryGet(out long n) || n != 42L)
                        throw new Exception("Valid AnyPick failed");
                    var validEnum = AnyEnum.Create(NonZero.A).Value;
                    if (validEnum.Value != NonZero.A)
                        throw new Exception("Valid AnyEnum failed");

                    // P1-3: closed generic and union type-case secret redaction
                    var box = new Box<Credentials>(new Credentials("top-secret-val-123"));
                    var okBox = StrongBox.Create(box).Value;
                    if (okBox.ToString().Contains("top-secret-val-123", StringComparison.Ordinal))
                        throw new Exception($"Secret leaked in StrongBox.ToString(): {okBox}");
                    var weakEx = AssertThrows<AliasValidationException>(
                        () => _ = new StrongBox(new Box<Credentials>(new Credentials("short-sec"))),
                        "StrongBox weak");
                    if (weakEx.Message.Contains("short-sec", StringComparison.Ordinal))
                        throw new Exception($"Secret leaked in StrongBox exception: {weakEx.Message}");

                    var unionEx = AssertThrows<AliasValidationException>(
                        () => _ = new StrongUnion(new SecretUnion(new Credentials("union-secret-xyz"))),
                        "StrongUnion");
                    if (unionEx.Message.Contains("union-secret-xyz", StringComparison.Ordinal))
                        throw new Exception($"Secret leaked in StrongUnion exception: {unionEx.Message}");
                }
            }
            """;

        var asm = CompileAndLoad(source, host);
        RunHost(asm, "Run");
    }
}
