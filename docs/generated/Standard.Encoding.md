# Extern module: Standard.Encoding

_Numeric model: `exact-rational-v1` (language reference §4.8)._

_Implemented by: `Encoding.impl.cs`_

## Rationale

> Safe, explicit conversion between Bytes and String formats prevents
> encoding confusion bugs and "String as Bytes" anti-patterns.
> All conversions are pure and deterministic, implemented in
> Encoding.impl.cs and purity-checked at verify time (ADR-0005).

## Errors

### `EncodingError`

Errors that can occur during encoding/decoding operations.

- **`InvalidHexCharacter`(Position: Integer, Character: String)** — Invalid hexadecimal character encountered
- **`InvalidHexLength`(Length: Integer)** — Hexadecimal string has odd length (must be even)
- **`InvalidBase64Character`(Position: Integer, Character: String)** — Invalid Base64 character encountered
- **`InvalidBase64Length`(Length: Integer)** — Base64 data length is structurally impossible (data length ≡ 1 mod 4)
- **`InvalidBase64Padding`(Expected: Integer, Actual: Integer)** — Base64 padding count does not match the data length
- **`InvalidUtf8Sequence`(Position: Integer)** — Invalid UTF-8 byte sequence
- **`Unexpected`(Extern: String, ExceptionType: String, Detail: String)** _(injected)_

## Functions

### `public extern ToHex(data: Bytes): String`

Converts bytes to hexadecimal string (lowercase).
Used for checksums, binary data display, and debugging.

**Trusted because:** TrulicBytes.ToString writes two lowercase hex digits per byte, in order, and never fails

**Rejects:** `ExternFault`

**Verified behaviors:**

- **RFC 4648 hex encoding** _[verified]_
  - `Bytes.Empty` == ""
  - `Bytes.FromString("abc")` == "616263"

### `public extern FromHex(text: String): Result<Bytes, EncodingError>`

Converts hexadecimal string to bytes.
Accepts both lowercase and uppercase hex.
Returns error for invalid hex characters or odd-length strings.

**Trusted because:** a hand-written check names an odd length or the first non-hex character, then TrulicBytes.FromHex decodes either case

**Rejects:** `EncodingError`

**Verified behaviors:**

- **decodes valid hex, rejects invalid** _[verified]_
  - `"616263"` == Bytes.FromString("abc")
  - `"0g"` rejects EncodingError.InvalidHexCharacter

### `public extern ToBase64(data: Bytes): String`

Converts bytes to Base64 string.
Uses standard Base64 alphabet with padding.

**Trusted because:** System.Convert.ToBase64String writes the RFC 4648 alphabet with padding and never fails

**Rejects:** `ExternFault`

**Verified behaviors:**

- **RFC 4648 base64 encoding** _[verified]_
  - `Bytes.Empty` == ""
  - `Bytes.FromString("abc")` == "YWJj"

### `public extern FromBase64(text: String): Result<Bytes, EncodingError>`

Converts Base64 string to bytes.
Accepts standard Base64 with or without padding.
Returns an error for invalid characters, impossible data lengths,
or wrong padding counts — each with its own variant.

**Trusted because:** a hand-written validator names a bad character, length or padding before System.Convert.FromBase64String decodes

**Rejects:** `EncodingError`

**Verified behaviors:**

- **decodes valid base64, rejects invalid** _[verified]_
  - `"YWJj"` == Bytes.FromString("abc")
  - `"YWJjZA"` == Bytes.FromString("abcd")
  - `"@@"` rejects EncodingError.InvalidBase64Character
  - `"AAAAA"` rejects EncodingError.InvalidBase64Length
  - `"AA="` rejects EncodingError.InvalidBase64Padding

### `public extern ToUtf8(text: String): Bytes`

Converts string to UTF-8 bytes.
All valid Unicode strings can be encoded.

**Trusted because:** a strict UTF8Encoding is deterministic for every well-formed string and throws on an unpaired surrogate instead of replacing it

**Rejects:** `ExternFault`

**Verified behaviors:**

- **UTF-8 encoding** _[verified]_
  - `""` == Bytes.Empty
  - `"abc"` == Bytes.FromHex("616263")
  - `"é"` == Bytes.FromHex("c3a9")

### `public extern FromUtf8(data: Bytes): Result<String, EncodingError>`

Converts UTF-8 bytes to string.
Returns error for invalid UTF-8 byte sequences.

**Trusted because:** a strict UTF8Encoding throws on invalid bytes, and the binding turns that into InvalidUtf8Sequence at the failing offset

**Rejects:** `EncodingError`

**Verified behaviors:**

- **decodes valid UTF-8, rejects invalid bytes** _[verified]_
  - `Bytes.FromString("abc")` == "abc"
  - `Bytes.FromHex("ff")` rejects EncodingError.InvalidUtf8Sequence

## Module evidence

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 0

**Mutation:** no variants

## Trust

**Totals:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 0; mutation: no variants

No trust entries.

