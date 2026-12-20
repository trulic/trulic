using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Round-trip pins for the canonical string model (#375): <c>.Length</c> counts
/// Unicode code points, ordering is by code point (§3.1.2, ADR-0032) and
/// search is ordinal, and NFC normalization happens at the two sanctioned
/// ingest seams — the generated boundary parsers and source string literals at
/// lex time.
/// Each test emits real C#, compiles it with Roslyn, and executes it, so the
/// semantics are pinned end-to-end rather than by emitted-text substrings.
/// </summary>
public sealed class StringSemanticsE2ETests
{
    // "👍" (U+1F44D) is a single code point encoded as two UTF-16 units.
    private const string ThumbsUp = "\U0001F44D";

    // "café" in NFD: the "e" plus a combining acute accent (U+0301) — five code
    // points, visually identical to the four-code-point NFC form.
    private const string CafeNfd = "cafe\u0301";
    private const string CafeNfc = "caf\u00e9";

    [Fact]
    public void Length_CountsUnicodeCodePoints_NotUtf16Units()
    {
        var len = LoadFunction("""
            module Test.StrLen

            pure Len(s: String): Integer
            {
              return s.Length

              verify "length counts code points" {
                ("abc") == 3
              }
            }
            """, "Test.StrLen.StrLenFunctions", "Len");

        Assert.Equal(0, (long)len.Invoke(null, new object[] { "" })!);
        Assert.Equal(3, (long)len.Invoke(null, new object[] { "abc" })!);
        // One astral code point is one, not two (UTF-16 units).
        Assert.Equal(1, (long)len.Invoke(null, new object[] { ThumbsUp })!);
        // Mixed astral + BMP.
        Assert.Equal(3, (long)len.Invoke(null, new object[] { ThumbsUp + ThumbsUp + "a" })!);
        // Values handed over host-side bypass boundary normalization, so an NFD
        // combining mark counts as its own code point (documented caveat).
        Assert.Equal(5, (long)len.Invoke(null, new object[] { CafeNfd })!);
    }

    [Fact]
    public void ListAndSplitResult_Length_StillCountElements()
    {
        var assembly = LoadAssembly("""
            module Test.LenKinds

            pure Count(items: List<Integer>): Integer
            {
              return items.Length

              verify "counts elements" { ([1, 2, 3]) == 3 }
            }

            pure Parts(s: String, sep: String): Integer
            {
              return s.split(sep).Length

              verify "counts split parts" { ("a,b", ",") == 2 }
            }
            """);
        var functions = assembly.GetType("Test.LenKinds.LenKindsFunctions")!;

        var count = functions.GetMethod("Count", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(2, (long)count.Invoke(null, new object[] { TrulicList.Of(1L, 2L) })!);

        var parts = functions.GetMethod("Parts", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(3, (long)parts.Invoke(null, new object[] { "a,b,c", "," })!);
    }

    [Fact]
    public void SplitResults_AreListsAcrossEveryLoweredPosition()
    {
        var assembly = LoadAssembly("""
            module Test.SplitLists

            error PartsError {
              Unequal
            }

            pure LetEquals(s: String): Boolean
            {
              let parts = s.split(",")
              return parts == ["a", "b"]

              verify "split in a let compares by value" { ("a,b") == true }
            }

            pure Parts(s: String): List<String>
            {
              return s.split(",")

              verify "split return compares by value" { ("a,b") == ["a", "b"] }
            }

            pure Expected(): List<String>
            {
              return ["a", "b"]

              verify "split is a verification expectation" { () == ("a,b").split(",") }
            }

            pure Checked(s: String): List<String>
              rejects PartsError
              check s.split(",") == ["a", "b"] rejects PartsError.Unequal
            {
              return s.split(",")

              verify "split check accepts and rejects by value" {
                ("a,b") == ["a", "b"]
                ("a,c") rejects PartsError.Unequal
              }
            }
            """, withManifest: true);
        var functions = assembly.GetType("Test.SplitLists.SplitListsFunctions")!;

        var letEquals = functions.GetMethod("LetEquals")!;
        Assert.True((bool)letEquals.Invoke(null, ["a,b"])!);
        Assert.False((bool)letEquals.Invoke(null, ["a,c"])!);

        var parts = functions.GetMethod("Parts")!;
        var returned = parts.Invoke(null, ["a,b"]);
        Assert.IsType<TrulicList<string>>(returned);
        Assert.Equal(TrulicList.Of("a", "b"), returned);

        var checkedParts = functions.GetMethod("Checked")!;
        var accepted = checkedParts.Invoke(null, ["a,b"])!;
        Assert.True((bool)accepted.GetType().GetProperty("IsOk")!.GetValue(accepted)!);
        Assert.Equal(
            TrulicList.Of("a", "b"),
            accepted.GetType().GetProperty("Value")!.GetValue(accepted));

        var rejected = checkedParts.Invoke(null, ["a,c"])!;
        Assert.False((bool)rejected.GetType().GetProperty("IsOk")!.GetValue(rejected)!);
        Assert.Equal(
            "Unequal { }",
            rejected.GetType().GetProperty("Error")!.GetValue(rejected)!.ToString());

        var entries = EmittedManifest.EntriesIn(assembly);
        Assert.Equal(
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["split check accepts and rejects by value"] = 2,
                ["split in a let compares by value"] = 1,
                ["split is a verification expectation"] = 1,
                ["split return compares by value"] = 1,
            },
            entries.GroupBy(entry => entry.Block).ToDictionary(group => group.Key, group => group.Count()));
        Assert.Equal(5, entries.Count);
        foreach (var entry in entries)
        {
            var context = new RecordingRunContext();
            entry.Run(context);
            Assert.Equal(VerifyOutcome.Pass, context.Outcome);
        }
    }

    [Fact]
    public void StringAlias_OrderingOperators_AreOrdinal_NotCultureSensitive()
    {
        // Ordinal: 'B' (66) < 'a' (97). Every linguistic comparer (including
        // the invariant culture) orders "a" before "B", so this pins ordinal
        // deterministically regardless of the machine locale.
        var assembly = LoadAssembly("""
            module Test.StrOrd

            type Code: String
              check value.Length > 0 rejects InvalidCode("must be non-empty")
            """);

        var codeType = assembly.GetType("Test.StrOrd.Code");
        Assert.NotNull(codeType);
        var fromString = codeType!
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "op_Implicit"
                && m.ReturnType == codeType
                && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(string));
        var b = fromString.Invoke(null, new object[] { "B" })!;
        var a = fromString.Invoke(null, new object[] { "a" })!;

        var lessThan = codeType.GetMethod("op_LessThan", BindingFlags.Public | BindingFlags.Static)!;
        var greaterThan = codeType.GetMethod("op_GreaterThan", BindingFlags.Public | BindingFlags.Static)!;
        Assert.True((bool)lessThan.Invoke(null, new[] { b, a })!);
        Assert.False((bool)greaterThan.Invoke(null, new[] { b, a })!);

        var compareTo = codeType.GetMethod("CompareTo", new[] { codeType })!;
        Assert.True((int)compareTo.Invoke(b, new[] { a })! < 0);
        Assert.True((int)compareTo.Invoke(a, new[] { b })! > 0);
    }

    [Fact]
    public void BoundaryParser_NormalizesNfdInput_ToNfc()
    {
        // NFD "café" is five code points; the boundary parser must normalize to
        // NFC before checks run, so the four-code-point invariant accepts it
        // and the stored value is the canonical NFC form.
        var assembly = LoadAssembly("""
            module Test.StrNfc

            type Tag: String
              check value.Length == 4 rejects InvalidLength("must be 4 code points")
            """);

        var tagType = assembly.GetType("Test.StrNfc.Tag")!;
        var parse = tagType.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])!;
        var result = parse.Invoke(null, new object?[] { CafeNfd })!;

        var isSuccess = (bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!;
        Assert.True(isSuccess, "NFD input must parse after NFC normalization");
        var value = result.GetType().GetProperty("Value")!.GetValue(result)!;
        var raw = (string)tagType.GetProperty("Value")!.GetValue(value)!;
        Assert.Equal(CafeNfc, raw);
    }

    [Fact]
    public void BoundaryParser_IllFormedUtf16_IsInvalidFormat_NotACrash()
    {
        // A lone surrogate cannot be NFC-normalized; the parser must reject it
        // as InvalidFormat rather than throw out of string.Normalize.
        var assembly = LoadAssembly("""
            module Test.StrBad

            type Tag: String
              check value.Length > 0 rejects InvalidLength("must be non-empty")
            """);

        var tagType = assembly.GetType("Test.StrBad.Tag")!;
        var parse = tagType.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])!;
        var result = parse.Invoke(null, new object?[] { "\ud800" })!;

        var isSuccess = (bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!;
        Assert.False(isSuccess);
        var errors = ((System.Collections.IEnumerable)result.GetType()
            .GetProperty("Errors")!.GetValue(result)!).Cast<ParseError>().ToList();
        Assert.Contains(errors, e => e.Code == "InvalidFormat");
    }

    [Fact]
    public void SourceStringLiteral_IsNfcNormalized_AtLexTime()
    {
        // The literal below is written in NFD in the source text; lexing must
        // normalize the literal VALUE to NFC so `s == "café"` is independent of
        // the editor's encoding form.
        var isCafe = LoadFunction($$"""
            module Test.StrLit

            pure IsCafe(s: String): Boolean
            {
              return s == "{{CafeNfd}}"

              verify "literal equality is form-insensitive" {
                ("{{CafeNfc}}") == true
              }
            }
            """, "Test.StrLit.StrLitFunctions", "IsCafe");

        Assert.True((bool)isCafe.Invoke(null, new object[] { CafeNfc })!);
        // A host-supplied NFD argument is NOT normalized (constructor bypass):
        // it stays five code points and compares unequal to the NFC literal.
        Assert.False((bool)isCafe.Invoke(null, new object[] { CafeNfd })!);
    }

    [Fact]
    public void AstralAlias_ImplicitConversion_AcceptsSingleCodePoint()
    {
        var assembly = LoadAssembly("""
            module Test.StrEmoji

            type Reaction: String
              check value.Length == 1 rejects InvalidReaction("exactly one code point")
            """);

        var reactionType = assembly.GetType("Test.StrEmoji.Reaction")!;
        var fromString = reactionType
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "op_Implicit"
                && m.ReturnType == reactionType
                && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(string));

        // One astral code point is a valid single-code-point reaction.
        var ok = fromString.Invoke(null, new object[] { ThumbsUp });
        Assert.NotNull(ok);

        // Two code points are not.
        var ex = Assert.Throws<TargetInvocationException>(
            () => fromString.Invoke(null, new object[] { "ab" }));
        Assert.IsType<AliasValidationException>(ex.InnerException);
    }

    [Fact]
    public void SplitAndContains_PinnedOrdinalContracts()
    {
        var assembly = LoadAssembly("""
            module Test.StrOps

            pure PartCount(s: String, sep: String): Integer
            {
              return s.split(sep).Length

              verify "split part count" { ("a,b", ",") == 2 }
            }

            pure Second(s: String, sep: String): Option<String>
            {
              return s.split(sep).get(1)

              verify "second split part" { ("a@b", "@") == Some("b") }
            }

            pure Has(s: String, t: String): Boolean
            {
              return s.contains(t)

              verify "ordinal substring test" { ("abc", "b") == true }
            }
            """);
        var functions = assembly.GetType("Test.StrOps.StrOpsFunctions")!;
        var partCount = functions.GetMethod("PartCount")!;
        var second = functions.GetMethod("Second")!;
        var has = functions.GetMethod("Has")!;

        // Adjacent separators keep empty parts; nothing is trimmed or collapsed.
        Assert.Equal(3, (long)partCount.Invoke(null, new object[] { "a,,b", "," })!);
        // Empty separator: the whole string comes back as the single part.
        Assert.Equal(1, (long)partCount.Invoke(null, new object[] { "abc", "" })!);
        // Splitting the empty string yields one empty part.
        Assert.Equal(1, (long)partCount.Invoke(null, new object[] { "", "," })!);
        Assert.Equal("b", ((Option<string>)second.Invoke(null, new object[] { "a@b", "@" })!).Value);

        // contains is ordinal: no linguistic folding ("ß" never matches "ss").
        Assert.False((bool)has.Invoke(null, new object[] { "Straße", "ss" })!);
        // The empty string is a substring of everything.
        Assert.True((bool)has.Invoke(null, new object[] { "abc", "" })!);
        Assert.True((bool)has.Invoke(null, new object[] { "a@b", "@" })!);
    }

    [Fact]
    public void StartsWithAndEndsWith_AreOrdinalAndTotal()
    {
        var assembly = LoadAssembly("""
            module Test.StrEdges

            pure Starts(s: String, prefix: String): Boolean
            {
              return s.startsWith(prefix)

              verify "matches an ordinal prefix" { ("SE123", "SE") == true }
            }

            pure Ends(s: String, suffix: String): Boolean
            {
              return s.endsWith(suffix)

              verify "matches an ordinal suffix" { ("invoice.PDF", ".PDF") == true }
            }
            """);
        var functions = assembly.GetType("Test.StrEdges.StrEdgesFunctions")!;
        var starts = functions.GetMethod("Starts")!;
        var ends = functions.GetMethod("Ends")!;

        Assert.True((bool)starts.Invoke(null, ["SE123", ""])!);
        Assert.False((bool)starts.Invoke(null, ["SE", "SE123"])!);
        Assert.False((bool)starts.Invoke(null, ["straße", "STR"])!);
        Assert.True((bool)ends.Invoke(null, ["SE123", ""])!);
        Assert.False((bool)ends.Invoke(null, ["123", "SE123"])!);
        Assert.False((bool)ends.Invoke(null, ["invoice.pdf", ".PDF"])!);
    }

    [Fact]
    public void Slice_UsesCodePointStartAndCount_WithClampedBounds()
    {
        var slice = LoadFunction("""
            module Test.StrSlice

            pure Slice(s: String, start: Integer, count: Integer): String
            {
              return s.slice(start, count)

              verify "reads an IBAN country code" { ("SE355000", 0, 2) == "SE" }
            }
            """, "Test.StrSlice.StrSliceFunctions", "Slice");

        Assert.Equal("😀b", (string)slice.Invoke(null, ["a😀bc", 1L, 2L])!);
        Assert.Equal("a😀bc", (string)slice.Invoke(null, ["a😀bc", 0L, 5L])!);
        Assert.Equal("", (string)slice.Invoke(null, ["abc", 9L, 2L])!);
        Assert.Equal("bc", (string)slice.Invoke(null, ["abc", 1L, 99L])!);
        Assert.Equal("", (string)slice.Invoke(null, ["abc", 1L, 0L])!);
        Assert.Equal("", (string)slice.Invoke(null, ["abc", 1L, -1L])!);
        Assert.Equal("ab", (string)slice.Invoke(null, ["abc", -2L, 2L])!);
        Assert.Equal("", (string)slice.Invoke(null, ["", 0L, 2L])!);

        var whole = LoadFunction("""
            module Test.StrWhole

            pure Whole(s: String): String
            {
              return s.slice(0, s.Length)

              verify "whole range" { ("a😀bc") == "a😀bc" }
            }
            """, "Test.StrWhole.StrWholeFunctions", "Whole");
        Assert.Equal("a😀bc", (string)whole.Invoke(null, ["a😀bc"])!);
    }

    [Fact]
    public void Slice_ResultType_ComposesWithAStringReceiverFunction()
    {
        var function = LoadFunction("""
            module Test.StrSliceChain

            type Code: String

            pure IsCountryCode(value: String): Boolean
            {
              return value.Length == 2

              verify "accepts two code points" { ("SE") == true }
            }

            pure HasCountryCode(value: Code): Boolean
            {
              return value.slice(0, 2).IsCountryCode()

              verify "slice result composes" { ("SE355000") == true }
            }
            """, "Test.StrSliceChain.StrSliceChainFunctions", "HasCountryCode");
        var codeType = function.DeclaringType!.Assembly.GetType("Test.StrSliceChain.Code")!;
        var fromString = codeType
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(method => method.Name == "op_Implicit"
                && method.ReturnType == codeType
                && method.GetParameters() is [{ ParameterType: var parameter }]
                && parameter == typeof(string));

        Assert.True((bool)function.Invoke(null, [fromString.Invoke(null, ["SE355000"])!])!);
        Assert.False((bool)function.Invoke(null, [fromString.Invoke(null, ["S"])!])!);
    }

    [Fact]
    public void AstralLiteral_RoundTripsThroughEmission()
    {
        var thumb = LoadFunction($$"""
            module Test.StrRt

            pure Thumb(flag: Boolean): String
            {
              return "{{ThumbsUp}}"

              verify "astral literal survives the pipeline" {
                (true) == "{{ThumbsUp}}"
              }
            }
            """, "Test.StrRt.StrRtFunctions", "Thumb");

        Assert.Equal(ThumbsUp, (string)thumb.Invoke(null, new object[] { true })!);
    }

    [Fact]
    public void Sort_StringKey_IsOrdinal_RegardlessOfCurrentCulture()
    {
        // `.sort` with a raw String key must order by ordinal code points, not
        // the machine locale: every linguistic comparer (en-US, invariant, …)
        // orders "a" before "B", ordinal orders "B" (66) before "a" (97). The
        // culture is pinned in-test so the discriminator cannot depend on the
        // host's ambient locale.
        var assembly = LoadAssembly("""
            module Test.StrSort

            shape Person {
              Name: String
            }

            pure Sorted(items: List<String>): List<String>
            {
              return items.sort(s => s)

              verify "sorts ordinally" { (["b", "a"]) == ["a", "b"] }
            }

            pure ByName(people: List<Person>): List<Person>
            {
              return people.sort(p => p.Name)

              verify "sorts by an ordinal string key" {
                ([Person { Name: "a" }, Person { Name: "B" }])
                  == [Person { Name: "B" }, Person { Name: "a" }]
              }
            }
            """);
        var functions = assembly.GetType("Test.StrSort.StrSortFunctions")!;
        var sorted = functions.GetMethod("Sorted", BindingFlags.Public | BindingFlags.Static)!;

        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            foreach (var culture in new[]
            {
                CultureInfo.GetCultureInfo("en-US"),
                CultureInfo.InvariantCulture,
            })
            {
                Thread.CurrentThread.CurrentCulture = culture;
                var result = (TrulicList<string>)sorted.Invoke(null, new object[] { TrulicList.Of("a", "B") })!;
                Assert.Equal(TrulicList.Of("B", "a"), result);
            }
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }

        // Field-selector form (`p => p.Name`): same ordinal order.
        var personType = assembly.GetType("Test.StrSort.Person")!;
        var ctor = personType.GetConstructor(new[] { typeof(string) })!;
        var byName = functions.GetMethod("ByName", BindingFlags.Public | BindingFlags.Static)!;
        var people = TrulicListOf(personType, ctor.Invoke(new object[] { "a" }), ctor.Invoke(new object[] { "B" }));
        var byNameResult = (System.Collections.IEnumerable)byName.Invoke(null, new[] { people })!;
        var names = byNameResult.Cast<object>()
            .Select(p => (string)personType.GetProperty("Name")!.GetValue(p)!)
            .ToList();
        Assert.Equal(new[] { "B", "a" }, names);
    }

    [Fact]
    public void Sort_StringAliasKey_IsOrdinal()
    {
        // A constrained-alias key sorts through the alias's own CompareTo,
        // which is ordinal for string bases — the alias-keyed and raw-string
        // sorts must order the same strings identically.
        var assembly = LoadAssembly("""
            module Test.AliasSort

            type Code: String
              check value.Length > 0 rejects InvalidCode("must be non-empty")

            pure Sorted(items: List<Code>): List<Code>
            {
              return items.sort(c => c)

              verify "sorts codes" { (["b", "a"]) == ["a", "b"] }
            }
            """);

        var codeType = assembly.GetType("Test.AliasSort.Code")!;
        var fromString = codeType
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "op_Implicit"
                && m.ReturnType == codeType
                && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(string));
        var items = TrulicListOf(codeType,
            fromString.Invoke(null, new object[] { "a" })!,
            fromString.Invoke(null, new object[] { "B" })!);

        var functions = assembly.GetType("Test.AliasSort.AliasSortFunctions")!;
        var sorted = functions.GetMethod("Sorted", BindingFlags.Public | BindingFlags.Static)!;
        var result = (System.Collections.IEnumerable)sorted.Invoke(null, new[] { items })!;
        var values = result.Cast<object>().Select(c => c.ToString()).ToList();
        Assert.Equal(new[] { "B", "a" }, values);
    }

    [Fact]
    public void CollatedSort_UsesTheRequiredHostCapability()
    {
        var assembly = LoadAssembly("""
            module Test.CollatedSort

            contextual Sorted(items: List<String>): List<String>
              using [Collation]
            {
              return items.sort(item => item, Collation)

              verify "Swedish" { (["Zed", "aron"], Collation: "sv-SE") == ["aron", "Zed"] }
            }
            """);
        var sorted = assembly.GetType("Test.CollatedSort.CollatedSortFunctions")!
            .GetMethod("Sorted", BindingFlags.Public | BindingFlags.Static)!;

        static IReadOnlyList<string> Run(MethodInfo method, Collation collation, params string[] values) =>
            ((System.Collections.IEnumerable)method.Invoke(null, [TrulicList.Of(values), collation])!)
                .Cast<string>().ToList();

        using var swedish = Collation.For("sv-SE");
        using var english = Collation.For("en");
        using var pinyin = Collation.For("zh-u-co-pinyin");
        using var stroke = Collation.For("zh-u-co-stroke");

        Assert.Equal(new[] { "\uE000", "𐀀" }, Run(sorted, Collation.Ordinal, "𐀀", "\uE000"));
        Assert.Equal(new[] { "aron", "Zed", "Åke" }, Run(sorted, swedish, "Åke", "Zed", "aron"));
        Assert.Equal(new[] { "Åke", "Zed" }, Run(sorted, english, "Zed", "Åke"));
        Assert.Equal(new[] { "陈", "李", "王", "张" }, Run(sorted, pinyin, "张", "王", "李", "陈"));
        Assert.Equal(new[] { "王", "张", "李", "陈" }, Run(sorted, stroke, "陈", "李", "张", "王"));
    }

    /// <summary>
    /// The 25 code points of the Unicode <c>White_Space</c> property, as
    /// §3.1.2 states them. Numbers, so the host's <c>char.IsWhiteSpace</c>
    /// does not write the expectation it is checked against.
    /// </summary>
    private static readonly int[] WhiteSpace =
    [
        0x0009, 0x000A, 0x000B, 0x000C, 0x000D, 0x0020, 0x0085, 0x00A0, 0x1680,
        0x2000, 0x2001, 0x2002, 0x2003, 0x2004, 0x2005, 0x2006, 0x2007, 0x2008, 0x2009, 0x200A,
        0x2028, 0x2029, 0x202F, 0x205F, 0x3000,
    ];

    [Fact]
    public void Trim_RemovesExactlyTheWhiteSpaceProperty_AtBothEnds()
    {
        var trim = LoadFunction("""
            module Test.StrTrim

            pure Trimmed(s: String): String
            {
              return s.Trim

              verify "trims both ends" { ("  a b  ") == "a b" }
            }
            """, "Test.StrTrim.StrTrimFunctions", "Trimmed");
        string Run(string s) => (string)trim.Invoke(null, [s])!;

        // Every code unit of the Basic Multilingual Plane outside the
        // surrogate block, alone: exactly the 25 trim to nothing.
        Assert.Equal(25, WhiteSpace.Length);
        var removed = Enumerable.Range(0, 0x10000)
            .Where(c => c is < 0xD800 or > 0xDFFF)
            .Where(c => Run(((char)c).ToString()).Length == 0)
            .ToArray();
        Assert.Equal(WhiteSpace, removed);

        foreach (var space in WhiteSpace.Select(c => ((char)c).ToString()))
            Assert.Equal("x", Run(space + space + "x" + space));
        // The near misses: a format character or a former space separator
        // is not white space, so it stays at either end.
        foreach (var kept in new[] { 0x200B, 0xFEFF, 0x180E, 0x2060, 0x00AD })
        {
            var text = ((char)kept).ToString();
            Assert.Equal(text + "x" + text, Run(" " + text + "x" + text + " "));
        }
        var nbsp = ((char)0x00A0).ToString();
        Assert.Equal("a" + nbsp + "b", Run(" a" + nbsp + "b\t"));
        Assert.Equal("", Run(""));
        Assert.Equal(ThumbsUp, Run(" " + ThumbsUp + " "));
        var lone = ((char)0xD800).ToString();
        Assert.Equal(lone, Run(" " + lone + " "));
    }

    [Fact]
    public void Replace_IsOrdinalNonOverlappingAndTotal()
    {
        var replace = LoadFunction("""
            module Test.StrReplace

            pure Replaced(s: String, old: String, text: String): String
            {
              return s.replace(old, text)

              verify "strips a year range" { ("Plan (2025-2026)", " (2025-2026)", "") == "Plan" }
            }
            """, "Test.StrReplace.StrReplaceFunctions", "Replaced");
        string Run(string s, string old, string by) => (string)replace.Invoke(null, [s, old, by])!;

        Assert.Equal("a+b+c", Run("a-b-c", "-", "+"));
        // Left to right, and a match does not overlap the one before it.
        Assert.Equal("ba", Run("aaa", "aa", "b"));
        // The inserted text is not searched again.
        Assert.Equal("aaaa", Run("aa", "a", "aa"));
        // Total: an empty `old` matches nowhere, where the host throws.
        Assert.Equal("abc", Run("abc", "", "x"));
        Assert.Equal("abc", Run("abc", "z", "x"));
        Assert.Equal("straße", Run("straße", "SS", "x"));
        Assert.Equal(ThumbsUp, Run("a" + ThumbsUp + "a", "a", ""));
        // A match never takes half of a surrogate pair.
        var low = ((char)0xDC4D).ToString();
        Assert.Equal(ThumbsUp, Run(ThumbsUp, low, "x"));
        Assert.Equal("x" + ThumbsUp, Run(low + ThumbsUp, low, "x"));
    }

    [Fact]
    public void Join_KeepsEveryPartInOrder_EmptyOnesIncluded()
    {
        var assembly = LoadAssembly("""
            module Test.StrJoin

            type Code: String

            pure Joined(parts: List<String>, sep: String): String
            {
              return parts.join(sep)

              verify "joins" { (["a", "b", "c"], "|") == "a|b|c" }
            }

            pure JoinedCodes(a: String, b: String): String
            {
              let codes: List<Code> = [Code(a), Code(b)]
              return codes.join(",")

              verify "joins codes" { ("x", "y") == "x,y" }
            }
            """);
        var functions = assembly.GetType("Test.StrJoin.StrJoinFunctions")!;
        var join = functions.GetMethod("Joined")!;
        string Run(string sep, params string[] parts) => (string)join.Invoke(null, [TrulicList.Of(parts), sep])!;

        Assert.Equal("a|b|c", Run("|", "a", "b", "c"));
        Assert.Equal("|b", Run("|", "", "b"));
        Assert.Equal("a|", Run("|", "a", ""));
        Assert.Equal("||", Run("|", "", "", ""));
        Assert.Equal("", Run("|"));
        Assert.Equal("a", Run("|", "a"));
        Assert.Equal("ab", Run("", "a", "b"));
        Assert.Equal("x,y", (string)functions.GetMethod("JoinedCodes")!.Invoke(null, ["x", "y"])!);
    }

    /// <summary>An empty <c>[]</c> receiver takes <c>join</c>'s
    /// <c>List&lt;String&gt;</c> contract, so the empty list joins to the
    /// empty string (§3.1.2).</summary>
    [Fact]
    public void Join_OfAnEmptyListLiteral_IsTheEmptyString()
    {
        var joined = LoadFunction("""
            module Test.StrJoinEmpty

            pure Nothing(): String
            {
              return [].join("|")

              verify "empty" { () == "" }
            }
            """, "Test.StrJoinEmpty.StrJoinEmptyFunctions", "Nothing");

        Assert.Equal("", (string)joined.Invoke(null, [])!);
    }

    [Fact]
    public void EqualsIgnoringCase_IsEqualityOfTheInvariantUppercaseMappings()
    {
        var assembly = LoadAssembly("""
            module Test.StrCase

            pure Same(a: String, b: String): Boolean
            {
              return a.equalsIgnoringCase(b)

              verify "ignores case" { ("Aftonbladet.se", "AFTONBLADET.SE") == true }
            }

            pure Upper(a: String, b: String): Boolean
            {
              return a.toUpper(Locale.Invariant) == b.toUpper(Locale.Invariant)

              verify "maps up" { ("a", "A") == true }
            }

            pure Lower(a: String, b: String): Boolean
            {
              return a.toLower(Locale.Invariant) == b.toLower(Locale.Invariant)

              verify "maps down" { ("a", "A") == true }
            }
            """);
        var functions = assembly.GetType("Test.StrCase.StrCaseFunctions")!;
        bool Run(string name, string a, string b) => (bool)functions.GetMethod(name)!.Invoke(null, [a, b])!;

        var finalSigma = ((char)0x03C2).ToString();
        var sigma = ((char)0x03C3).ToString();
        var cases = new (string A, string B, bool Same)[]
        {
            ("Aftonbladet.se", "AFTONBLADET.SE", true),
            ("abc", "abd", false),
            ("", "", true),
            // The final sigma and the sigma both map up to the capital sigma,
            // and their lowercase mappings stay apart.
            (finalSigma, sigma, true),
            // A mapping, not a fold: `ß` has no one-code-point uppercase.
            ("straße", "STRASSE", false),
            ("ß", "SS", false),
            ("ß", "ß", true),
        };
        foreach (var (a, b, same) in cases)
        {
            Assert.Equal(same, Run("Same", a, b));
            Assert.Equal(Run("Upper", a, b), Run("Same", a, b));
        }
        // Where the host's tables decide the answer, the member still agrees
        // with its definition: the Turkic i forms, a titlecase digraph, and
        // the Greek final sigma.
        foreach (var (a, b) in new[] { (0x0131, 0x0069), (0x0130, 0x0069), (0x01C5, 0x01C6), (0x03C2, 0x03A3) }
                     .Select(pair => (((char)pair.Item1).ToString(), ((char)pair.Item2).ToString())))
            Assert.Equal(Run("Upper", a, b), Run("Same", a, b));
        Assert.False(Run("Lower", finalSigma, sigma));
    }

    /// <summary>
    /// §3.1.2's example, run from Trulic literals: the lexer keeps the final
    /// sigma (U+03C2 has no decomposition), both sigmas map up to the capital
    /// sigma, and their lowercase mappings differ. A Kelvin sign (U+212A) in a
    /// literal is `K` after NFC, so it equals `k` ignoring case and cannot
    /// stand for the mapping's direction.
    /// </summary>
    [Fact]
    public void EqualsIgnoringCase_OnLiterals_MatchesTheReferenceExample()
    {
        var finalSigma = ((char)0x03C2).ToString();
        var sigma = ((char)0x03C3).ToString();
        var kelvin = ((char)0x212A).ToString();
        var assembly = LoadAssembly($$"""
            module Test.StrCaseLiterals

            pure FinalSigma(): String
            {
              return "{{finalSigma}}"

              verify "kept" { () == "{{finalSigma}}" }
            }

            pure Sigmas(): Boolean
            {
              return "{{finalSigma}}".equalsIgnoringCase("{{sigma}}")

              verify "both map up" { () == true }
            }

            pure LowerSigmas(): Boolean
            {
              return "{{finalSigma}}".toLower(Locale.Invariant) == "{{sigma}}".toLower(Locale.Invariant)

              verify "the lowercase mappings differ" { () == false }
            }

            pure KelvinLiteral(): Boolean
            {
              return "{{kelvin}}".equalsIgnoringCase("k")

              verify "NFC makes it K" { () == true }
            }
            """);
        var functions = assembly.GetType("Test.StrCaseLiterals.StrCaseLiteralsFunctions")!;
        object? Run(string name) => functions.GetMethod(name)!.Invoke(null, []);

        Assert.Equal(finalSigma, (string)Run("FinalSigma")!);
        Assert.True((bool)Run("Sigmas")!);
        Assert.False((bool)Run("LowerSigmas")!);
        Assert.True((bool)Run("KelvinLiteral")!);
    }

    [Fact]
    public void Issue792Reproducer_JoinsAnEmptyPart_AndStartsWithTestsOnlyThePrefix()
    {
        const string source = """
            module Probe.StringBuilding

            pure Join(parts: List<String>): String
            {
              return parts.join("|")

              verify "joins" { (["a", "b", "c"]) == "a|b|c" }
              verify "an empty part keeps its place" { (["", "b"]) == "|b" }
              verify "an empty list joins to nothing" { ([]) == "" }
            }

            pure StartsWith(value: String, prefix: String): Boolean
            {
              return value.startsWith(prefix)

              verify "yes" { (value: "IAB21-3", prefix: "IAB21-") == true }
              verify "no, but it does contain it" { (value: "xIAB21-3", prefix: "IAB21-") == false }
            }
            """;
        var functions = LoadAssembly(source).GetType("Probe.StringBuilding.StringBuildingFunctions")!;
        var join = functions.GetMethod("Join")!;
        var startsWith = functions.GetMethod("StartsWith")!;

        Assert.Equal("a|b|c", (string)join.Invoke(null, [TrulicList.Of("a", "b", "c")])!);
        Assert.Equal("|b", (string)join.Invoke(null, [TrulicList.Of("", "b")])!);
        Assert.Equal("", (string)join.Invoke(null, [TrulicList.Of<string>()])!);
        Assert.True((bool)startsWith.Invoke(null, ["IAB21-3", "IAB21-"])!);
        Assert.False((bool)startsWith.Invoke(null, ["xIAB21-3", "IAB21-"])!);
    }

    /// <summary>Builds a <c>TrulicList&lt;T&gt;</c> for a reflection-only element type.</summary>
    private static object TrulicListOf(Type elementType, params object[] elements)
    {
        var array = Array.CreateInstance(elementType, elements.Length);
        for (var i = 0; i < elements.Length; i++)
            array.SetValue(elements[i], i);
        var of = typeof(TrulicList).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "Of" && m.IsGenericMethodDefinition)
            .MakeGenericMethod(elementType);
        return of.Invoke(null, new object[] { array })!;
    }

    private static MethodInfo LoadFunction(string source, string functionsTypeName, string methodName)
    {
        var assembly = LoadAssembly(source);
        var functionsType = assembly.GetType(functionsTypeName);
        Assert.NotNull(functionsType);
        var method = functionsType!.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);
        return method!;
    }

    private static Assembly LoadAssembly(string source, bool withManifest = false)
    {
        var module = TrulicParser.Parse(source);
        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        if (withManifest)
            emitted.AddRange(ManifestEmitter.Emit(module));
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "StringSemanticsAssembly_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        return Assembly.Load(peStream.ToArray());
    }
}
