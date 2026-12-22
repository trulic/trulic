<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../../../docs/brand/logo-dark.svg">
  <img src="../../../logo.svg" width="56" alt="Trulic">
</picture>

# When to keep one offline guide

**Keep one file for the workloads tested here.** All 110 trials opened the guide and found the requested rule.
The slowest guide took a median of 1.03 seconds to open and 381 ms to find a rule.
That file had 1,024 modules and 8,192 examples. Its renderer used 778 MiB, so check memory on the reader’s device.

Test an indexed site with module pages if a typical device runs out of memory or repeatedly misses either [time budget](#what-the-numbers-mean).
Compare both layouts on the same rules. Keep offline access, search, cross-module links and the [same disclosure limits](../../../docs/language-reference.md#96-generated-documentation-governance-406).
These results alone do not justify a second layout.

## Results

Each pair shows **source off / embedded**. The first row uses the repository workspace.
The next three rows redistribute the same functions. The next five vary the number of examples per function.
The last two add modules and functions together.

| Modules | Functions | Examples | File (MB) | Memory (MiB) | Open (ms) | Find (ms) |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 48 | 221 | 1,494 | 6.48 / 6.91 | 409 / 441 | 613 / 648 | 113 / 112 |
| 1 | 128 | 1,024 | 4.30 / 4.40 | 248 / 255 | 234 / 249 | 41 / 37 |
| 16 | 128 | 1,024 | 4.32 / 4.42 | 255 / 260 | 234 / 248 | 50 / 34 |
| 128 | 128 | 1,024 | 4.46 / 4.57 | 272 / 279 | 266 / 282 | 77 / 74 |
| 16 | 16 | 128 | 3.73 / 3.74 | 211 / 211 | 184 / 186 | 56 / 55 |
| 16 | 16 | 1,024 | 3.97 / 4.02 | 221 / 221 | 196 / 202 | 53 / 52 |
| 16 | 16 | 4,096 | 4.81 / 4.99 | 246 / 252 | 233 / 249 | 46 / 45 |
| 16 | 16 | 16,384 | 8.22 / 8.92 | 338 / 359 | 395 / 426 | 48 / 43 |
| 16 | 16 | 32,768 | 12.78 / 14.17 | 429 / 470 | 616 / 668 | 48 / 56 |
| 512 | 512 | 4,096 | 6.98 / 7.40 | 479 / 499 | 557 / 591 | 183 / 194 |
| 1,024 | 1,024 | 8,192 | 10.34 / 11.18 | 736 / 778 | 962 / 1,029 | 361 / 381 |

File size alone is a poor guide to search time.
With source off and 4,096 examples, the guide with 16 functions took 46 ms to find a rule.
The guide with 512 functions in 512 modules took 183 ms.
At 1,024 modules the results list appeared after 59 ms, but the full task took 361 ms.
Measure the jump to the rule as well as the search.

## What takes space

In the repository guide, embedded source added 0.44 MB and 35 ms to the median open time.
In the 32,768-example guide it added 1.40 MB. The example panels alone took 5.78 MB in either mode.
The scripts took 3.60 MB in every file, including the smallest.

| Embedded guide (MB) | Listings | Examples | Evidence | Search attributes | Scripts | Other |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Repository | 0.42 | 0.55 | 1.44 | 0.16 | 3.60 | 0.74 |
| 32,768 examples | 1.40 | 5.78 | 2.08 | 1.26 | 3.60 | 0.06 |
| 1,024 modules | 0.79 | 1.74 | 2.50 | 0.39 | 3.60 | 2.17 |

[Byte counts](sizes.csv) split the original UTF-8 by markup. The filters and search use names, tags, example inputs and other attributes.
I assigned the bytes for those attributes to search first, even inside another group.
The browser builds the index from these attributes and page text. There is no separate index file.

I counted source panels as listings. Examples include the example panels and tables of verified inputs and results.
Evidence includes each module’s evidence summary, proofs, coverage, mutations, command matrices, caller panels and links that show which examples reached a branch.
It includes the reports for trust, unresolved comparisons, extern justifications and obligations.
Each nested group takes its own bytes. Rule tables and their inline example links stay in “Other” with styles, navigation, prose and other markup.
Scripts include the diagram renderer and reader controls.
The total difference between modes also includes changes outside the source panels.
For example, the repository guide shows 107 tables of verified inputs with source embedded and 89 with source off.
Both guides retain the same 1,494 examples.

## What the numbers mean

I used a three-second budget to open the guide and one second to find a rule.
A reader opens the file once but can repeat a search many times.
These are targets for this study. Check them against the tasks and machines your team uses.

The [repository workspace](https://github.com/trulic/trulic/tree/711c196fb57bd340839962972d30bc81a0a24fbf) stands in for the v0.5 reference application, which was unavailable.
Its eight projects include compiler policy, library modules and examples. The query was `AllocateStored`.
The other workspaces have one project. Each rule returns the greater of zero and an integer balance.
With N examples per rule, the balances run from −N/2 to N/2 − 1.
The query names the last rule, such as `Allowance0128` for 128 rules.

I ran five trials per file on an Apple M5 Pro with 64 GiB of RAM and macOS 26.6.
Each trial used a fresh Chromium 141.0.7390.37 headless process at 1440 × 900 with network access off.
Each pair started with `none` on odd trials and `embedded` on even trials. The OS could cache files.
Times and memory are medians. File sizes use decimal megabytes. [Trials](trials.csv) include time to the results list and the JavaScript heap.

- **Open** starts at navigation to the local file. It ends on the second animation frame after the DOM loads, with the search field visible. It excludes browser startup.
- **Memory** sums resident bytes across renderer processes after a forced garbage collection, before the query. It includes shared pages and excludes the browser and GPU processes. This is a snapshot. It includes renderer overhead and can miss the peak.
- **Find** starts when the page receives the complete name. After two frames the script selects the first result. It waits for the URL fragment to change and two more frames. The rule must have focus and its heading must be in view. This excludes typing and time to choose a result.

## Repeat the study

Use .NET SDK 11.0.101 and Node 22.20.0 on macOS. Run these commands from the repository root.
The archive pins the CLI and the repository workload to the same revision. The temporary directory keeps extra modules outside your workspace.
The largest builds can take several minutes. Let other CPU-intensive tasks finish before the browser trials.

```sh
set -e
work=$(mktemp -d /private/tmp/trulic-study.XXXXXXXX)
mkdir "$work/repo"
git archive 711c196fb57bd340839962972d30bc81a0a24fbf | tar -xf - -C "$work/repo"
cp src/Trulic.Benchmarks/OfflineGuide/*.mjs "$work/"
cd "$work"
export LANG=en_US.UTF-8 LC_ALL=en_US.UTF-8
npm install --no-save --prefix . playwright@1.56.1 parse5-sax-parser@8.0.0
./node_modules/.bin/playwright install chromium --only-shell
(cd repo && dotnet build src/Trulic.Cli -c Release)
node study.mjs build "$work" repo/src/Trulic.Cli/bin/Release/net11.0/trulic
node study.mjs measure "$work"
```

The two CSV files appear in `$work`. Group the trials by workload and mode.
In `16x8-128`, 16 modules share 128 rules with eight rows each. Without the suffix, each module has one rule.
