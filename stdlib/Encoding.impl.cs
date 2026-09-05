// Host implementation for the `Standard.Encoding` extern module (ADR-0005).
//
// Bound to Encoding.trulic via its `impl "Encoding.impl.cs"` clause. Every body
// is a pure, deterministic conversion: no ambient input, no side effects. The
// verify pipeline compiles this file and purity-checks it (TRULIC3011).
//
// Invalid input is reported as an EncodingError via Result — never an escaping
// exception across the domain boundary. `ToLowerInvariant` / `UTF8Encoding` use
// fixed encodings, not the ambient culture, so the results are reproducible.

using System;
using System.Text;
using Trulic.Runtime;

namespace Standard.Encoding;

public static partial class EncodingFunctions
{
    private static partial string ToHex__Impl(TrulicBytes data) => data.ToString();

    private static partial Result<TrulicBytes, EncodingError> FromHex__Impl(string text)
    {
        if (text.Length % 2 != 0)
            return Result.Error<TrulicBytes, EncodingError>(EncodingError.InvalidHexLength(text.Length));
        // Locate the actual offending character so the error payload's Position
        // and Character match the contract (not a fixed 0 + whole string).
        for (int i = 0; i < text.Length; i++)
        {
            if (!IsHexDigit(text[i]))
                return Result.Error<TrulicBytes, EncodingError>(
                    EncodingError.InvalidHexCharacter(i, text[i].ToString()));
        }
        return Result.Ok<TrulicBytes, EncodingError>(TrulicBytes.FromHex(text));
    }

    private static bool IsHexDigit(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private static partial string ToBase64__Impl(TrulicBytes data) =>
        Convert.ToBase64String(data.AsSpan());

    private static bool IsBase64Char(char c) =>
        (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
        (c >= '0' && c <= '9') || c == '+' || c == '/';

    private static partial Result<TrulicBytes, EncodingError> FromBase64__Impl(string text)
    {
        // Split off the trailing '=' run, then require the data portion to be
        // pure alphabet so the error payload's Position/Character point at the
        // actual offending byte rather than a fixed 0.
        int dataLen = text.Length;
        while (dataLen > 0 && text[dataLen - 1] == '=') dataLen--;
        for (int i = 0; i < dataLen; i++)
        {
            if (!IsBase64Char(text[i]))
                return Result.Error<TrulicBytes, EncodingError>(
                    EncodingError.InvalidBase64Character(i, text[i].ToString()));
        }

        // The contract accepts Base64 "with or without padding". A data portion
        // length ≡ 1 (mod 4) is never valid Base64 — a *structural* failure
        // (#435), reported as such rather than blaming a single character.
        int rem = dataLen % 4;
        if (rem == 1)
            return Result.Error<TrulicBytes, EncodingError>(
                EncodingError.InvalidBase64Length(dataLen));

        // Padding must be either absent or *exactly* correct for the data
        // length — `2 => "=="`, `3 => "="`, else none. Wrong-count padding
        // ("AA=", "AAAA=", "====") is malformed, not "unpadded" (#435): the
        // payload carries the expected vs supplied '=' count.
        int suppliedPad = text.Length - dataLen;
        int expectedPad = rem switch { 2 => 2, 3 => 1, _ => 0 };
        if (suppliedPad != 0 && suppliedPad != expectedPad)
            return Result.Error<TrulicBytes, EncodingError>(
                EncodingError.InvalidBase64Padding(expectedPad, suppliedPad));

        var padded = rem switch { 2 => text.Substring(0, dataLen) + "==", 3 => text.Substring(0, dataLen) + "=", _ => text.Substring(0, dataLen) };

        // Safety net: never let a FormatException escape the domain boundary.
        // After the alphabet/length/padding checks above this is unreachable in
        // practice; if it ever fires we have no character position, so report
        // the one honest payload we have — the data length — instead of
        // fabricating position 0 with the whole input as the "character" (#435).
        try
        {
            return Result.Ok<TrulicBytes, EncodingError>(TrulicBytes.From(Convert.FromBase64String(padded)));
        }
        catch (FormatException)
        {
            return Result.Error<TrulicBytes, EncodingError>(
                EncodingError.InvalidBase64Length(dataLen));
        }
    }

    // Encode with the *strict* encoder (below), not the shared lenient
    // `Encoding.UTF8`. The lenient encoder silently replaces an unpaired
    // surrogate with U+FFFD, so `ToUtf8("a\uD800b")` produced `61 EF BF BD 62`
    // — a *different* string that `FromUtf8` then decodes "successfully",
    // silent data corruption with no error. `ToUtf8` has no Result channel
    // (`String -> Bytes`), so a malformed string (an unpaired surrogate is not
    // representable in UTF-8) is a defect: the strict encoder throws
    // `EncoderFallbackException` rather than corrupting the round-trip.
    private static partial TrulicBytes ToUtf8__Impl(string text) =>
        TrulicBytes.From(StrictUtf8.GetBytes(text));

    // Cached: UTF8Encoding is stateless and thread-safe, so a single strict
    // instance avoids per-call allocation. `static readonly` is permitted by the
    // purity gate (it is a constant, not mutable ambient state). `throwOnInvalidBytes`
    // makes *both* directions strict: the decoder throws DecoderFallbackException
    // and the encoder throws EncoderFallbackException on invalid input.
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static partial Result<string, EncodingError> FromUtf8__Impl(TrulicBytes data)
    {
        try
        {
            return Result.Ok<string, EncodingError>(StrictUtf8.GetString(data.AsSpan()));
        }
        catch (DecoderFallbackException ex)
        {
            // ex.Index is the byte offset of the failing sequence within the
            // current decode, so the payload points at the actual bad byte.
            return Result.Error<string, EncodingError>(EncodingError.InvalidUtf8Sequence(ex.Index));
        }
    }
}
