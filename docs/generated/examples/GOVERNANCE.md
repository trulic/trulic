# Tag Governance

Every tag mentioned by the repo, with its declaration(s), application sites, and propagation targets. Tags that are applied but never declared are surfaced with an empty **Declared in** section so drift is visible.

## @DataOwner

**Declared in:** 
- `Examples.Governance`

**Applied to:**
- `Examples.Governance` — shape `User`

**Propagates through:** _none_

## @PII

**Declared in:** 
- `Examples.Governance` — propagates

**Applied to:**
- `Examples.Governance` — assertion `ExtractEmailDomain` (`Extract domain keeps PII tag`)
- `Examples.Governance` — field `User` (`Email`)
- `Examples.Governance` — field `User` (`FullName`)
- `Examples.Governance` — param `ExtractEmailDomain` (`email`)

**Propagates through:**
- `Examples.Governance.ExtractEmailDomain`

## @Public

**Declared in:** 
- `Examples.Governance`

**Applied to:**
- `Examples.Governance` — field `PublicProfile` (`DisplayName`)
- `Examples.Governance` — field `PublicProfile` (`EmailDomain`)

**Propagates through:** _none_

## @Secret

**Declared in:** 
- `Examples.Governance` — propagates — blocks [Logging]

**Applied to:**
- `Examples.Governance` — field `User` (`PasswordHash`)

**Propagates through:** _none_

