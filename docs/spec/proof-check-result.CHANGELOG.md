# proof-check-result schema changelog

The schema describes each result from `trulic compile --report proofs=<DIR>`
(`compile verify --proof-artifacts` before #922; the shape did not change).

## 0.1

The first version records the claim identity, source query, proof log, check
status, and proof log size.
