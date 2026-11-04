# Bounded build result

R1朢4 are complete for the numeric-domain foundation. Validation records are in validation.md. The source commit restricts both numeric operand positions to a closed NumericKind and translates existing WidthOf answers at the C# seam. SumResult returns Integer explicitly after excluding Decimal. Operator/result names remain at the existing wider interface; operand magic strings are removed from NumericResult and SumResult.

The cause audit starts from the assumption that arbitrary String operands are numeric. Only ExpressionTypes calls NumericResult in handwritten production C#; NumericResult calls SumResult in its three operator arms. All callers and verification rows migrate. The full Release solution build compiles the compiler, generator and downstream consumers. No shared source dependency is needed in this foundation.

NumericArithmeticDomainTests asserts the four operand parameters share exactly two variants. Its full 2󫎽2 mapping has Integer=3, Decimal=13, Boolean=16, Refused=16; the four sums have Integer=1, Decimal=3. It checks swaps and the adapter for every non-equality operator. Five invalid adapter names (including null) cross both operand positions. Existing E2E grids exercise aliases, source operands, diagnostics and emitted compilation. The dogfood corpus executes the migrated verify rows. See validation.md for measured counts and red proof.

Integration needed: root generated documentation is stale by design after the new union and signatures. Mutation hashes/rows require serialized remeasurement; the unchanged acceptances do not certify new equivalence verdicts. Preserve all migration identities until the later #1285 machinery classifies them. No baseline key is removed here. Do not call this ready or close #1285.

Parent next action: independently review this bounded commit, then serialize integration with the #1277/#1280 owners and refresh shared bootstrap/docs/baseline output as required. Source branch IDs are unchanged in this commit. Local review rounds 0; correction unused; historical ledgers unchanged; usage unavailable. No external action occurred.
