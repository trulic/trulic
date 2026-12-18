# Tag Governance

The signatures show which functions declare a tag on a parameter or return. The guide also hides results that depend on protected inputs. It always hides values with `@Secret`.

## @DataOwner

**Declared in:**
- `Examples.Governance`

**Applied to:**
- `Examples.Governance` — shape `User`

**Signatures with this propagating tag:** _none_

## @PII

**Declared in:**
- `Examples.Governance` — propagates

**Applied to:**
- `Examples.Governance` — assertion `ExtractEmailDomain` (`Extract domain keeps PII tag`)
- `Examples.Governance` — assertion `RedactEmail` (`Redaction declassifies`)
- `Examples.Governance` — assertion `RedactName` (`Name redaction declassifies`)
- `Examples.Governance` — field `User` (`Email`)
- `Examples.Governance` — field `User` (`FullName`)
- `Examples.Governance` — param `ExtractEmailDomain` (`email`)
- `Examples.Governance` — param `RedactEmail` (`_email`)
- `Examples.Governance` — param `RedactName` (`_name`)

**Signatures with this propagating tag:**
- `Examples.Governance.ExtractEmailDomain`
- `Examples.Governance.RedactEmail`
- `Examples.Governance.RedactName`

## @Public

**Declared in:**
- `Examples.Governance`

**Applied to:**
- `Examples.Governance` — field `PublicProfile` (`DisplayName`)
- `Examples.Governance` — field `PublicProfile` (`EmailDomain`)
- `Examples.Governance` — return `RedactEmail`
- `Examples.Governance` — return `RedactName`

**Signatures with this propagating tag:** _none_

## @Secret

**Declared in:**
- `Examples.Governance` — propagates — redacts

**Applied to:**
- `Examples.Governance` — field `User` (`PasswordHash`)

**Signatures with this propagating tag:** _none_

