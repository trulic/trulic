# Extern module: Standard.Encoding

[Source file](../../stdlib/Encoding.trulic)

_Project: `stdlib`_

_Implemented by: `Encoding.impl.cs`_

## Rationale

> Safe, explicit conversion between Bytes and String formats prevents
> encoding confusion bugs and "String as Bytes" anti-patterns.
> All conversions are pure and deterministic, implemented in
> Encoding.impl.cs and purity-checked at verify time (ADR-0005).

## Scenarios

- RFC 4648 hex encoding · `ToHex` · verified
- decodes valid hex, rejects invalid · `FromHex` · verified
- RFC 4648 base64 encoding · `ToBase64` · verified
- decodes valid base64, rejects invalid · `FromBase64` · verified
- UTF-8 encoding · `ToUtf8` · verified
- decodes valid UTF-8, rejects invalid bytes · `FromUtf8` · verified

**Evidence in this build** · source `e2d290759c12`

- **Build:** passed
- **Examples:** 16 passed ([ToHex](Standard.Encoding.md#/declarations/function/546f486578) 2, [FromHex](Standard.Encoding.md#/declarations/function/46726f6d486578) 2, [ToBase64](Standard.Encoding.md#/declarations/function/546f426173653634) 2, [FromBase64](Standard.Encoding.md#/declarations/function/46726f6d426173653634) 5, [ToUtf8](Standard.Encoding.md#/declarations/function/546f55746638) 3, [FromUtf8](Standard.Encoding.md#/declarations/function/46726f6d55746638) 2)
- **Claims about all inputs:** none
- **Outcomes:** no branch outcomes to cover
- **Would we notice a change?** no changes tested
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/546f486578"></a>

### `public extern ToHex`(data: `Bytes`): `String`

Converts bytes to hexadecimal string (lowercase).
Used for checksums, binary data display, and debugging.

**Trusted because:** TrulicBytes.ToString writes two lowercase hex digits per byte, in order, and never fails

**Rejects:** `ExternFault`

**Verified behaviors:**

- **RFC 4648 hex encoding** _[verified]_ — listed examples checked
  - `Bytes.Empty` == "" _[verified]_ — execution unknown
  - `Bytes.FromString("abc")` == "616263" _[verified]_ — execution unknown

<a id="/declarations/function/46726f6d486578"></a>

### `public extern FromHex`(text: `String`): Result\<Bytes, [EncodingError](Standard.Encoding.md#/declarations/error/456e636f64696e674572726f72)\>

Converts hexadecimal string to bytes.
Accepts both lowercase and uppercase hex.
Returns error for invalid hex characters or odd-length strings.

**Trusted because:** a hand-written check names an odd length or the first non-hex character, then TrulicBytes.FromHex decodes either case

**Rejects:** [EncodingError](Standard.Encoding.md#/declarations/error/456e636f64696e674572726f72)

**Verified behaviors:**

- **decodes valid hex, rejects invalid** _[verified]_ — listed examples checked
  - `"616263"` == Bytes.FromString("abc") _[verified]_ — execution unknown
  - `"0g"` rejects EncodingError.InvalidHexCharacter _[verified]_ — execution unknown

<a id="/declarations/function/546f426173653634"></a>

### `public extern ToBase64`(data: `Bytes`): `String`

Converts bytes to Base64 string.
Uses standard Base64 alphabet with padding.

**Trusted because:** System.Convert.ToBase64String writes the RFC 4648 alphabet with padding and never fails

**Rejects:** `ExternFault`

**Verified behaviors:**

- **RFC 4648 base64 encoding** _[verified]_ — listed examples checked
  - `Bytes.Empty` == "" _[verified]_ — execution unknown
  - `Bytes.FromString("abc")` == "YWJj" _[verified]_ — execution unknown

<a id="/declarations/function/46726f6d426173653634"></a>

### `public extern FromBase64`(text: `String`): Result\<Bytes, [EncodingError](Standard.Encoding.md#/declarations/error/456e636f64696e674572726f72)\>

Converts Base64 string to bytes.
Accepts standard Base64 with or without padding.
Returns an error for invalid characters, impossible data lengths,
or wrong padding counts — each with its own variant.

**Trusted because:** a hand-written validator names a bad character, length or padding before System.Convert.FromBase64String decodes

**Rejects:** [EncodingError](Standard.Encoding.md#/declarations/error/456e636f64696e674572726f72)

**Verified behaviors:**

- **decodes valid base64, rejects invalid** _[verified]_ — listed examples checked
  - `"YWJj"` == Bytes.FromString("abc") _[verified]_ — execution unknown
  - `"YWJjZA"` == Bytes.FromString("abcd") _[verified]_ — execution unknown
  - `"@@"` rejects EncodingError.InvalidBase64Character _[verified]_ — execution unknown
  - `"AAAAA"` rejects EncodingError.InvalidBase64Length _[verified]_ — execution unknown
  - `"AA="` rejects EncodingError.InvalidBase64Padding _[verified]_ — execution unknown

<a id="/declarations/function/546f55746638"></a>

### `public extern ToUtf8`(text: `String`): `Bytes`

Converts string to UTF-8 bytes.
All valid Unicode strings can be encoded.

**Trusted because:** a strict UTF8Encoding is deterministic for every well-formed string and throws on an unpaired surrogate instead of replacing it

**Rejects:** `ExternFault`

**Verified behaviors:**

- **UTF-8 encoding** _[verified]_ — listed examples checked
  - `""` == Bytes.Empty _[verified]_ — execution unknown
  - `"abc"` == Bytes.FromHex("616263") _[verified]_ — execution unknown
  - `"é"` == Bytes.FromHex("c3a9") _[verified]_ — execution unknown

<a id="/declarations/function/46726f6d55746638"></a>

### `public extern FromUtf8`(data: `Bytes`): Result\<String, [EncodingError](Standard.Encoding.md#/declarations/error/456e636f64696e674572726f72)\>

Converts UTF-8 bytes to string.
Returns error for invalid UTF-8 byte sequences.

**Trusted because:** a strict UTF8Encoding throws on invalid bytes, and the binding turns that into InvalidUtf8Sequence at the failing offset

**Rejects:** [EncodingError](Standard.Encoding.md#/declarations/error/456e636f64696e674572726f72)

**Verified behaviors:**

- **decodes valid UTF-8, rejects invalid bytes** _[verified]_ — listed examples checked
  - `Bytes.FromString("abc")` == "abc" _[verified]_ — execution unknown
  - `Bytes.FromHex("ff")` rejects EncodingError.InvalidUtf8Sequence _[verified]_ — execution unknown

## Errors

<a id="/declarations/error/456e636f64696e674572726f72"></a>

### `EncodingError`

Errors that can occur during encoding/decoding operations.

- **`InvalidHexCharacter`(Position: `Integer`, Character: `String`)** — Invalid hexadecimal character encountered
- **`InvalidHexLength`(Length: `Integer`)** — Hexadecimal string has odd length (must be even)
- **`InvalidBase64Character`(Position: `Integer`, Character: `String`)** — Invalid Base64 character encountered
- **`InvalidBase64Length`(Length: `Integer`)** — Base64 data length is structurally impossible (data length ≡ 1 mod 4)
- **`InvalidBase64Padding`(Expected: `Integer`, Actual: `Integer`)** — Base64 padding count does not match the data length
- **`InvalidUtf8Sequence`(Position: `Integer`)** — Invalid UTF-8 byte sequence
- **`Unexpected`(Extern: `String`, ExceptionType: `String`, Detail: `String`)** _(injected)_

<a id="/evidence"></a>

## Module evidence

**Evidence:** no branch outcomes to cover · CC 0

**Mutation:** No changes tested

## Trust

No trust entries.

