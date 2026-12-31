# Module: Standard.Digests

[Source file](../../stdlib/Digests.trulic)

_Project: `stdlib`_

**Used by (imports):** [Standard.Security](Standard.Security.md)

## Rationale

> A digest and an authentication tag are byte strings of a FIXED length,
> and the length is what a caller checks by hand today. Each alias states
> it once, so a hash function's return type carries the guarantee and the
> check runs at the boundary rather than in every rule downstream.
> 
> RETURN types only. A parameter stays Bytes: an input is whatever the
> caller has, and Standard.Security already rejects a weak salt through
> SecurityError rather than through a type. The module is not extern,
> because an extern module may hold only extern declarations, error types
> and unions (ADR-0001); Standard.Security imports these.

## Scenarios

- the digest has its declared length · `Sha256Digest` · verified
- the digest has its declared length · `Sha512Digest` · verified
- the digest has its declared length · `HmacSha256Tag` · verified
- the digest has its declared length · `HmacSha512Tag` · verified
- the digest has its declared length · `Md5Digest` · verified
- the digest has its declared length · `Sha1Digest` · verified

**Evidence in this build** · source `2275c00c7502`

- **Build:** passed
- **Examples:** 12 passed ([Sha256Digest](Standard.Digests.md#/declarations/alias/536861323536446967657374) 2, [Sha512Digest](Standard.Digests.md#/declarations/alias/536861353132446967657374) 2, [HmacSha256Tag](Standard.Digests.md#/declarations/alias/486d6163536861323536546167) 2, [HmacSha512Tag](Standard.Digests.md#/declarations/alias/486d6163536861353132546167) 2, [Md5Digest](Standard.Digests.md#/declarations/alias/4d6435446967657374) 2, [Sha1Digest](Standard.Digests.md#/declarations/alias/53686131446967657374) 2)
- **Claims about all inputs:** none
- **Outcomes:** 12 of 12 with passing evidence (12 by examples: [Sha256Digest](Standard.Digests.md#/declarations/alias/536861323536446967657374) 2, [Sha512Digest](Standard.Digests.md#/declarations/alias/536861353132446967657374) 2, [HmacSha256Tag](Standard.Digests.md#/declarations/alias/486d6163536861323536546167) 2, [HmacSha512Tag](Standard.Digests.md#/declarations/alias/486d6163536861353132546167) 2, [Md5Digest](Standard.Digests.md#/declarations/alias/4d6435446967657374) 2, [Sha1Digest](Standard.Digests.md#/declarations/alias/53686131446967657374) 2)
- **Would we notice a change?** [12 changes](Standard.Digests.md#/evidence) · 12 detected
- **Assumptions and limits:** none listed in the trust report

## Types

<a id="/declarations/alias/536861323536446967657374"></a>

### `Sha256Digest`

**Used by:** [Standard.Security](Standard.Security.md)

A SHA-256 hash: 32 bytes.

**Base type:** `Bytes`

**Constraints:**

- `value.Length == 32` rejects `InvalidSha256Digest("A SHA-256 digest is 32 bytes")`

**Verified construction:**

- **the digest has its declared length** _[verified]_ — listed examples checked
  - <a id="/types/Sha256Digest/verify/1/row/1"></a>`Bytes.Empty` rejects InvalidSha256Digest — inferred: `InvalidSha256Digest: ValidationError` _[verified]_ — execution unknown
  - `Bytes.FromHex("0000000000000000000000000000000000000000000000000000000000000000")` == Bytes.FromHex("0000000000000000000000000000000000000000000000000000000000000000") _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 changes · 2 caught by examples

- `value.Length == 32 -> true` (occurrence 1) caught by `check:Standard.Digests.Sha256Digest` ["the digest has its declared length", row 1](Standard.Digests.md#/types/Sha256Digest/verify/1/row/1)
- `== -> !=` (occurrence 1) caught by `Standard.Security.Sha256` ["NIST known-answer vectors", row 1](Standard.Security.md#/functions/Sha256/verify/1/row/1), `Standard.Security.Sha256` ["NIST known-answer vectors", row 2](Standard.Security.md#/functions/Sha256/verify/1/row/2), `check:Standard.Digests.Sha256Digest` ["the digest has its declared length", row 1](Standard.Digests.md#/types/Sha256Digest/verify/1/row/1)

<a id="/declarations/alias/536861353132446967657374"></a>

### `Sha512Digest`

**Used by:** [Standard.Security](Standard.Security.md)

A SHA-512 hash: 64 bytes.

**Base type:** `Bytes`

**Constraints:**

- `value.Length == 64` rejects `InvalidSha512Digest("A SHA-512 digest is 64 bytes")`

**Verified construction:**

- **the digest has its declared length** _[verified]_ — listed examples checked
  - <a id="/types/Sha512Digest/verify/1/row/1"></a>`Bytes.Empty` rejects InvalidSha512Digest — inferred: `InvalidSha512Digest: ValidationError` _[verified]_ — execution unknown
  - `Bytes.FromHex("00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000")` == Bytes.FromHex("00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000") _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 changes · 2 caught by examples

- `value.Length == 64 -> true` (occurrence 1) caught by `check:Standard.Digests.Sha512Digest` ["the digest has its declared length", row 1](Standard.Digests.md#/types/Sha512Digest/verify/1/row/1)
- `== -> !=` (occurrence 1) caught by `Standard.Security.Sha512` ["NIST known-answer vectors", row 1](Standard.Security.md#/functions/Sha512/verify/1/row/1), `Standard.Security.Sha512` ["NIST known-answer vectors", row 2](Standard.Security.md#/functions/Sha512/verify/1/row/2), `check:Standard.Digests.Sha512Digest` ["the digest has its declared length", row 1](Standard.Digests.md#/types/Sha512Digest/verify/1/row/1)

<a id="/declarations/alias/486d6163536861323536546167"></a>

### `HmacSha256Tag`

**Used by:** [Standard.Security](Standard.Security.md)

An HMAC-SHA256 authentication tag: 32 bytes.

**Base type:** `Bytes`

**Constraints:**

- `value.Length == 32` rejects `InvalidHmacSha256Tag("An HMAC-SHA256 tag is 32 bytes")`

**Verified construction:**

- **the digest has its declared length** _[verified]_ — listed examples checked
  - <a id="/types/HmacSha256Tag/verify/1/row/1"></a>`Bytes.Empty` rejects InvalidHmacSha256Tag — inferred: `InvalidHmacSha256Tag: ValidationError` _[verified]_ — execution unknown
  - `Bytes.FromHex("0000000000000000000000000000000000000000000000000000000000000000")` == Bytes.FromHex("0000000000000000000000000000000000000000000000000000000000000000") _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 changes · 2 caught by examples

- `value.Length == 32 -> true` (occurrence 1) caught by `check:Standard.Digests.HmacSha256Tag` ["the digest has its declared length", row 1](Standard.Digests.md#/types/HmacSha256Tag/verify/1/row/1)
- `== -> !=` (occurrence 1) caught by `Standard.Security.HmacSha256` ["RFC 4231 test case 1", row 1](Standard.Security.md#/functions/HmacSha256/verify/1/row/1), `check:Standard.Digests.HmacSha256Tag` ["the digest has its declared length", row 1](Standard.Digests.md#/types/HmacSha256Tag/verify/1/row/1)

<a id="/declarations/alias/486d6163536861353132546167"></a>

### `HmacSha512Tag`

**Used by:** [Standard.Security](Standard.Security.md)

An HMAC-SHA512 authentication tag: 64 bytes.

**Base type:** `Bytes`

**Constraints:**

- `value.Length == 64` rejects `InvalidHmacSha512Tag("An HMAC-SHA512 tag is 64 bytes")`

**Verified construction:**

- **the digest has its declared length** _[verified]_ — listed examples checked
  - <a id="/types/HmacSha512Tag/verify/1/row/1"></a>`Bytes.Empty` rejects InvalidHmacSha512Tag — inferred: `InvalidHmacSha512Tag: ValidationError` _[verified]_ — execution unknown
  - `Bytes.FromHex("00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000")` == Bytes.FromHex("00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000") _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 changes · 2 caught by examples

- `value.Length == 64 -> true` (occurrence 1) caught by `check:Standard.Digests.HmacSha512Tag` ["the digest has its declared length", row 1](Standard.Digests.md#/types/HmacSha512Tag/verify/1/row/1)
- `== -> !=` (occurrence 1) caught by `Standard.Security.HmacSha512` ["RFC 4231 test case 1", row 1](Standard.Security.md#/functions/HmacSha512/verify/1/row/1), `check:Standard.Digests.HmacSha512Tag` ["the digest has its declared length", row 1](Standard.Digests.md#/types/HmacSha512Tag/verify/1/row/1)

<a id="/declarations/alias/4d6435446967657374"></a>

### `Md5Digest`

**Used by:** [Standard.Security](Standard.Security.md)

An MD5 hash: 16 bytes. MD5 is broken; the alias exists for legacy
interoperability, exactly as Standard.Security.Md5 does.

**Base type:** `Bytes`

**Constraints:**

- `value.Length == 16` rejects `InvalidMd5Digest("An MD5 digest is 16 bytes")`

**Verified construction:**

- **the digest has its declared length** _[verified]_ — listed examples checked
  - <a id="/types/Md5Digest/verify/1/row/1"></a>`Bytes.Empty` rejects InvalidMd5Digest — inferred: `InvalidMd5Digest: ValidationError` _[verified]_ — execution unknown
  - `Bytes.FromHex("00000000000000000000000000000000")` == Bytes.FromHex("00000000000000000000000000000000") _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 changes · 2 caught by examples

- `value.Length == 16 -> true` (occurrence 1) caught by `check:Standard.Digests.Md5Digest` ["the digest has its declared length", row 1](Standard.Digests.md#/types/Md5Digest/verify/1/row/1)
- `== -> !=` (occurrence 1) caught by `Standard.Security.Md5` ["RFC 1321 known-answer vectors", row 1](Standard.Security.md#/functions/Md5/verify/1/row/1), `Standard.Security.Md5` ["RFC 1321 known-answer vectors", row 2](Standard.Security.md#/functions/Md5/verify/1/row/2), `check:Standard.Digests.Md5Digest` ["the digest has its declared length", row 1](Standard.Digests.md#/types/Md5Digest/verify/1/row/1)

<a id="/declarations/alias/53686131446967657374"></a>

### `Sha1Digest`

**Used by:** [Standard.Security](Standard.Security.md)

A SHA-1 hash: 20 bytes. SHA-1 is broken; the alias exists for legacy
interoperability, exactly as Standard.Security.Sha1 does.

**Base type:** `Bytes`

**Constraints:**

- `value.Length == 20` rejects `InvalidSha1Digest("A SHA-1 digest is 20 bytes")`

**Verified construction:**

- **the digest has its declared length** _[verified]_ — listed examples checked
  - <a id="/types/Sha1Digest/verify/1/row/1"></a>`Bytes.Empty` rejects InvalidSha1Digest — inferred: `InvalidSha1Digest: ValidationError` _[verified]_ — execution unknown
  - `Bytes.FromHex("0000000000000000000000000000000000000000")` == Bytes.FromHex("0000000000000000000000000000000000000000") _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 changes · 2 caught by examples

- `value.Length == 20 -> true` (occurrence 1) caught by `check:Standard.Digests.Sha1Digest` ["the digest has its declared length", row 1](Standard.Digests.md#/types/Sha1Digest/verify/1/row/1)
- `== -> !=` (occurrence 1) caught by `Standard.Security.Sha1` ["known-answer vectors", row 1](Standard.Security.md#/functions/Sha1/verify/1/row/1), `Standard.Security.Sha1` ["known-answer vectors", row 2](Standard.Security.md#/functions/Sha1/verify/1/row/2), `check:Standard.Digests.Sha1Digest` ["the digest has its declared length", row 1](Standard.Digests.md#/types/Sha1Digest/verify/1/row/1)

<a id="/evidence"></a>

## Module evidence

**Evidence:** 12 outcomes · 12 by rows · CC 12

**Mutation:** 12 changes · 12 caught by examples

## Trust

No trust entries.

