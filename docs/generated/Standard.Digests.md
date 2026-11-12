# Module: Standard.Digests

_Numeric model: `exact-rational-v1` (language reference §4.8)._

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

## Types

### `Sha256Digest`

A SHA-256 hash: 32 bytes.

**Base type:** `Bytes`

**Constraints:**

- `value.Length == 32` rejects `InvalidSha256Digest("A SHA-256 digest is 32 bytes")`

**Verified construction:**

- **the digest has its declared length** _[verified]_
  - `Bytes.Empty` rejects InvalidSha256Digest — inferred: `InvalidSha256Digest: ValidationError`
  - `Bytes.FromHex("0000000000000000000000000000000000000000000000000000000000000000")` == Bytes.FromHex("0000000000000000000000000000000000000000000000000000000000000000")

### `Sha512Digest`

A SHA-512 hash: 64 bytes.

**Base type:** `Bytes`

**Constraints:**

- `value.Length == 64` rejects `InvalidSha512Digest("A SHA-512 digest is 64 bytes")`

**Verified construction:**

- **the digest has its declared length** _[verified]_
  - `Bytes.Empty` rejects InvalidSha512Digest — inferred: `InvalidSha512Digest: ValidationError`
  - `Bytes.FromHex("00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000")` == Bytes.FromHex("00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000")

### `HmacSha256Tag`

An HMAC-SHA256 authentication tag: 32 bytes.

**Base type:** `Bytes`

**Constraints:**

- `value.Length == 32` rejects `InvalidHmacSha256Tag("An HMAC-SHA256 tag is 32 bytes")`

**Verified construction:**

- **the digest has its declared length** _[verified]_
  - `Bytes.Empty` rejects InvalidHmacSha256Tag — inferred: `InvalidHmacSha256Tag: ValidationError`
  - `Bytes.FromHex("0000000000000000000000000000000000000000000000000000000000000000")` == Bytes.FromHex("0000000000000000000000000000000000000000000000000000000000000000")

### `HmacSha512Tag`

An HMAC-SHA512 authentication tag: 64 bytes.

**Base type:** `Bytes`

**Constraints:**

- `value.Length == 64` rejects `InvalidHmacSha512Tag("An HMAC-SHA512 tag is 64 bytes")`

**Verified construction:**

- **the digest has its declared length** _[verified]_
  - `Bytes.Empty` rejects InvalidHmacSha512Tag — inferred: `InvalidHmacSha512Tag: ValidationError`
  - `Bytes.FromHex("00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000")` == Bytes.FromHex("00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000")

### `Md5Digest`

An MD5 hash: 16 bytes. MD5 is broken; the alias exists for legacy
interoperability, exactly as Standard.Security.Md5 does.

**Base type:** `Bytes`

**Constraints:**

- `value.Length == 16` rejects `InvalidMd5Digest("An MD5 digest is 16 bytes")`

**Verified construction:**

- **the digest has its declared length** _[verified]_
  - `Bytes.Empty` rejects InvalidMd5Digest — inferred: `InvalidMd5Digest: ValidationError`
  - `Bytes.FromHex("00000000000000000000000000000000")` == Bytes.FromHex("00000000000000000000000000000000")

### `Sha1Digest`

A SHA-1 hash: 20 bytes. SHA-1 is broken; the alias exists for legacy
interoperability, exactly as Standard.Security.Sha1 does.

**Base type:** `Bytes`

**Constraints:**

- `value.Length == 20` rejects `InvalidSha1Digest("A SHA-1 digest is 20 bytes")`

**Verified construction:**

- **the digest has its declared length** _[verified]_
  - `Bytes.Empty` rejects InvalidSha1Digest — inferred: `InvalidSha1Digest: ValidationError`
  - `Bytes.FromHex("0000000000000000000000000000000000000000")` == Bytes.FromHex("0000000000000000000000000000000000000000")

## Outcome owner evidence

### `check:Standard.Digests.Sha256Digest`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `check:Standard.Digests.Sha512Digest`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `check:Standard.Digests.HmacSha256Tag`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `check:Standard.Digests.HmacSha512Tag`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `check:Standard.Digests.Md5Digest`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `check:Standard.Digests.Sha1Digest`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Module evidence

**Evidence:** 12 outcomes · 12 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 12

**Mutation:** 12 variants · 12 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 12 outcomes · 12 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 12; mutation: 12 variants · 12 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

