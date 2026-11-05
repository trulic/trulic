# STE PR draft — held for dependency distribution decision

## Problem

The CLI can reject repeated reports before compile executes. With equals syntax, it can drop the first report.

The strict parser can lose ancestor help. It can also supply a missing value and execute a command.

The released0.57.2 package retains these defects. Its API also requires four command override changes.

## Solution

The prototype corrects two Spectre owners on the existing0.55source line. It selects the registered default during parsing and preserves ancestor help.

It removes synthetic argument insertion, so missing values remain parser errors. It preserves branch arguments and named commands.

The parent accepts strict rejection of unsupported options. Callers must correct or remove unsupported options; accepted spellings and command paths stay unchanged.

The existing dependency line avoids the unrelated Console/API migration. It requires an owned source build or package maintenance process.

The coordinator must choose that process before the dependency change ships. The prototype does not install a fork or feed.

The full CLI fixture passes1097tests. The upstream suite passes474tests. Native fixtures produce complete reports and a checked proof.

Original-source controls fail before the patch and pass afterward. All historical failures retain their original attribution.

The shipping integration still needs Source Link, license, security, CI and final product gate checks. The current product source remains unchanged.

Reviewed locally: 0 rounds. Verdict: pending.
