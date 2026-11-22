"""Run paired trulic compile experiments from the repository root.

Supports two comparison workflows:
  1. Single instrumented binary (historical prototype patch at eab84aefa):
     selects key mode via TRULIC_SPIKE_KEYS (current, shared, requested).
  2. Two separate binaries (--cli-current / --cli-candidate) built with
     trace-only.patch: compares base binary vs head binary directly without
     any key-mode switch in production code.
"""

import argparse
import ctypes
import hashlib
import itertools
import json
import os
from pathlib import Path
import platform
import re
import shutil
import statistics
import subprocess
import time


REPO = Path(__file__).resolve().parents[3]
DEFAULT_CLI = REPO / "src/Trulic.Cli/bin/Release/net10.0/trulic.dll"
POLICY = REPO / "src/Trulic.Compiler/Analysis/ConversionLatticePolicy.trulic"
EXAMPLES = ("CourierDispatch", "FunctionImports", "MutationStrengthened", "Orders", "PropertyVerification", "Shared")
PROJECT = "src/Trulic.Cli/Trulic.Cli.csproj"
ALL_MODES = ("current", "shared", "requested", "candidate")
IDENTITY = ("Subject", "Operator", "Edit", "Occurrence")

ROOT_ROW_FILE = Path("src/Trulic.Verification.Execution/VerificationPolicy.trulic")
ROOT_ROW_BEFORE = (
    "(failed: 2, unverified: 1, refused: 3, sampled: 4, failOnFailed: true, "
    "failOnUnverified: true, failOnRefused: true, failOnSampled: true) == 10"
)
ROOT_ROW_AFTER = (
    "(failed: 2, unverified: 1, refused: 3, sampled: 4, failOnFailed: true, "
    "failOnUnverified: true, failOnRefused: true, failOnSampled: true) == 5 + 5"
)

HEARTBEAT_RE = re.compile(r"^Mutation: (?:preparing|looking up|compiling|running|assessing) ")
EXTERN_IMPL_RE = re.compile(r'^\s*extern\s+module\s+\S+\s+impl\s+(.+)$', re.MULTILINE)
QUOTED_STRING_RE = re.compile(r'"([^"]+)"')

HELPERS = """module Spike.Helpers

pure Run(n: Integer): Integer
  verify "ordinary" {
    (1) == 2
  }
{
  return n + 1;
}

pure Expected(n: Integer): Integer
  verify "ordinary" {
    (1) == 3
  }
{
  return Value(n);
}

private pure Value(n: Integer): Integer
{
  return n + 2;
}
"""

CALLER = """module Spike.Caller

import Spike.Helpers as H

private pure Offset(n: Integer): Integer
{
  return H.Run(n) + 1;
}

pure Judge(n: Integer): Integer
  verify "ordinary" {
    (1) == H.Expected(1)
  }
{
  return Offset(n);
}
"""


def pin_cpu(count, first):
    if count is None or count <= 0:
        return None
    if os.name == "nt":
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        process = ctypes.c_void_p(kernel.GetCurrentProcess())
        allowed = ctypes.c_size_t()
        system = ctypes.c_size_t()
        if not kernel.GetProcessAffinityMask(process, ctypes.byref(allowed), ctypes.byref(system)):
            raise ctypes.WinError(ctypes.get_last_error())
        cores = [i for i in range(allowed.value.bit_length()) if allowed.value & (1 << i)]
        selected = cores[first:first + count] if first is not None else cores[-count:]
        assert len(selected) == count
        if not kernel.SetProcessAffinityMask(process, ctypes.c_size_t(sum(1 << i for i in selected))):
            raise ctypes.WinError(ctypes.get_last_error())
    else:
        cores = sorted(os.sched_getaffinity(0))
        selected = cores[first:first + count] if first is not None else cores[-count:]
        assert len(selected) == count
        os.sched_setaffinity(0, selected)
    return selected


def child_cpu(process):
    if os.name != "nt":
        import resource
        usage = resource.getrusage(resource.RUSAGE_CHILDREN)
        return usage.ru_utime + usage.ru_stime
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    created, exited, system, user = (ctypes.c_uint64() for _ in range(4))
    if not kernel.GetProcessTimes(ctypes.c_void_p(int(process._handle)),
                                  ctypes.byref(created), ctypes.byref(exited),
                                  ctypes.byref(system), ctypes.byref(user)):
        raise ctypes.WinError(ctypes.get_last_error())
    return (system.value + user.value) / 10_000_000


def host_cpu():
    if os.name != "nt":
        return None
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    idle, system, user = (ctypes.c_uint64() for _ in range(3))
    if not kernel.GetSystemTimes(ctypes.byref(idle), ctypes.byref(system), ctypes.byref(user)):
        raise ctypes.WinError(ctypes.get_last_error())
    # GetSystemTimes kernel/system time includes idle time.
    return idle.value, system.value + user.value


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def replace_once(path, before, after):
    source = path.read_text(encoding="utf-8")
    assert source.count(before) == 1, (path, before)
    path.write_text(source.replace(before, after), encoding="utf-8")


def _matches_exclude(rel_posix, patterns):
    for pattern in patterns:
        norm = pattern.replace("\\", "/")
        if norm.endswith("/**"):
            prefix = norm[:-3]
            if rel_posix == prefix or rel_posix.startswith(prefix + "/"):
                return True
        elif rel_posix == norm:
            return True
    return False


def _discover_root_files():
    """Return relative paths of all .trulic sources and extern .impl.cs files in the root trulic.json system."""
    config = read_json(REPO / "trulic.json")
    excludes = config.get("exclude", [])
    tracked = subprocess.check_output(["git", "ls-files", "*.trulic"], cwd=REPO, text=True).splitlines()
    files = set()
    for rel in tracked:
        rel_posix = rel.replace("\\", "/")
        if _matches_exclude(rel_posix, excludes):
            continue
        files.add(rel_posix)
        source_path = REPO / rel_posix
        text = source_path.read_text(encoding="utf-8-sig")
        for match in EXTERN_IMPL_RE.finditer(text):
            for impl_rel in QUOTED_STRING_RE.findall(match.group(1)):
                impl_path = (source_path.parent / impl_rel).resolve().relative_to(REPO.resolve())
                files.add(impl_path.as_posix())
    return sorted(files)


def prepare(root, corpus):
    root.mkdir()
    if corpus == "root":
        config = read_json(REPO / "trulic.json")
        config.pop("exclude", None)
        (root / "trulic.json").write_text(json.dumps(config, indent=2) + "\n", encoding="utf-8")
        for rel in _discover_root_files():
            dest = root / rel
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(REPO / rel, dest)
        return

    config = read_json(REPO / "trulic.json")
    config["docs"]["formats"] = ["markdown", "json"]
    config.pop("exclude", None)
    (root / "trulic.json").write_text(json.dumps(config), encoding="utf-8")
    if corpus == "real":
        for name in EXAMPLES:
            path = REPO / "examples" / f"{name}.trulic"
            shutil.copyfile(path, root / path.name)
        shutil.copyfile(POLICY, root / POLICY.name)
    elif corpus == "synthetic":
        (root / "Helpers.trulic").write_text(HELPERS, encoding="utf-8")
        (root / "Caller.trulic").write_text(CALLER, encoding="utf-8")
        shutil.copyfile(REPO / "examples/MutationUnderConstrained.trulic", root / "Witness.trulic")
    else:
        raise ValueError(f"Unknown corpus: {corpus}")


def compile_once(root, logs, mode, label, timeout, cli_map, use_mode_env):
    logs.mkdir(parents=True, exist_ok=True)
    trace_path = logs / "trace.json"
    env = dict(os.environ, TRULIC_SPIKE_TRACE=str(trace_path), NO_COLOR="1")
    if use_mode_env:
        env["TRULIC_SPIKE_KEYS"] = mode
    else:
        env.pop("TRULIC_SPIKE_KEYS", None)
    cli_path = cli_map[mode]
    command = ["dotnet", str(cli_path), "compile", "--update-baseline"]
    cpu_before = child_cpu(None) if os.name != "nt" else 0
    load_before = host_cpu()
    started = time.time()
    clock = time.perf_counter()
    with (logs / "console.txt").open("wb") as output:
        with subprocess.Popen(command, cwd=root, env=env, stdout=output, stderr=subprocess.STDOUT) as process:
            try:
                code = process.wait(timeout=timeout)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()
                raise
            wall = time.perf_counter() - clock
            cpu = child_cpu(process) - cpu_before
    load_after = host_cpu()
    host_busy_total = None
    host_busy_other = None
    if load_before and load_after and load_after[1] != load_before[1]:
        delta_idle = load_after[0] - load_before[0]
        delta_total = load_after[1] - load_before[1]
        delta_busy = max(0, delta_total - delta_idle)
        host_busy_total = delta_busy / delta_total
        # Exclude the measured CLI process's CPU time (100-ns ticks) from total busy time.
        # Solver child processes remain in hostBusyOther because Windows GetProcessTimes
        # reports only the direct CLI process.
        child_ticks = cpu * 10_000_000
        host_busy_other = max(0.0, delta_busy - child_ticks) / delta_total
    evidence = root / ".trulic/mutation-results.json"
    baseline = root / "mutation-baseline.json"
    docs = root / "docs/generated/docs.json"
    for path in (evidence, baseline, docs, trace_path):
        if not path.is_file() or code not in (0, 1):
            raise RuntimeError(f"{label} exited {code}, expected {path}. See {logs / 'console.txt'}")
    for path in (evidence, baseline, docs):
        shutil.copyfile(path, logs / path.name)
    trace = read_json(trace_path)
    key_records = trace.pop("keys")
    keys = {tuple(row[field] for field in IDENTITY): (row["Key"], row["Hit"]) for row in key_records}
    assert len(keys) == len(key_records), f"duplicate identity in {label}"
    variants = [variant for decl in read_json(evidence)["Declarations"].values() for variant in decl["Details"]]
    result = dict(label=label, mode=mode, cli=str(cli_path), exit=code, started=started, wall=wall, cpu=cpu,
                  hostBusyTotal=host_busy_total, hostBusyOther=host_busy_other,
                  files=sum(path.is_file() for path in root.rglob("*.trulic")), keys=len(keys),
                  nonNullKeys=sum(value is not None for value, _ in keys.values()),
                  hits=sum(hit for _, hit in keys.values()),
                  witnesses=sum(bool(variant.get("Witness")) for variant in variants),
                  samples=sum(variant.get("Sampling") is not None for variant in variants), **trace)
    result["evidenceSha256"] = hashlib.sha256(evidence.read_bytes()).hexdigest()
    (logs / "metrics.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(result), flush=True)
    console = (logs / "console.txt").read_text(encoding="utf-8")
    lines = []
    for line in console.replace(str(root), "<root>").splitlines():
        if line.startswith(("╭", "├", "╰")):
            continue
        if HEARTBEAT_RE.match(line):
            continue
        if line.startswith("│"):
            cells = [cell.strip() for cell in line.strip("│").split("│")]
            if cells[0] == "Time":
                continue
            line = "│".join(cells)
        lines.append(line)
    return code, keys, lines, result


def compare(left, right, label, left_path, right_path):
    if left[:2] != right[:2]:
        mismatches = [key for key in left[1].keys() | right[1].keys() if left[1].get(key) != right[1].get(key)]
        raise AssertionError(f"{label}: exit or key/hit mismatch, {mismatches[:8]}")
    assert left[2] == right[2], f"{label}: CLI output differs in {left_path} and {right_path}"
    for name in ("mutation-results.json", "mutation-baseline.json", "docs.json"):
        assert (left_path / name).read_bytes() == (right_path / name).read_bytes(), (label, name)


def _run_corpus_steps(root, home, corpus, mode, label_prefix, phases, timeout, cli_map, use_mode_env):
    step_logs = {}
    step_obs = {}

    def observe(step):
        logs = home / step
        step_logs[step] = logs
        step_obs[step] = compile_once(root, logs, mode, f"{label_prefix}-{step}", timeout, cli_map, use_mode_env)

    if corpus in ("real", "root"):
        if "cold" in phases:
            observe("cold")
        if "warm" in phases:
            observe("warm")
        if "row" in phases:
            if corpus == "real":
                replace_once(root / "FunctionImports.trulic", "(raw: 50, lo: 0, hi: 100) == 50",
                             "(raw: 50, lo: 0, hi: 100) == 25 + 25")
            else:
                replace_once(root / ROOT_ROW_FILE, ROOT_ROW_BEFORE, ROOT_ROW_AFTER)
            observe("row")
    elif corpus == "synthetic":
        observe("cold")
        replace_once(root / "Helpers.trulic", "return n + 1;", "return 1 + n;")
        (root / ".trulic/mutation-results.json").unlink()
        observe("body-helper")
        replace_once(root / "Helpers.trulic", "return n + 2;", "return 2 + n;")
        (root / ".trulic/mutation-results.json").unlink()
        observe("spec-helper")
        replace_once(root / "Caller.trulic", "== H.Expected(1)", "== H.Expected(0 + 1)")
        (root / ".trulic/mutation-results.json").unlink()
        observe("expectation")
    else:
        raise ValueError(f"Unknown corpus: {corpus}")

    return step_logs, step_obs


def _verify_corpus_invariants(corpus, states, base_obs):
    if corpus in ("real", "root"):
        if "cold" in states:
            assert base_obs["cold"][1], f"{corpus} cold produced zero keys"
        if "warm" in states:
            assert not base_obs["warm"][1], f"{corpus} warm produced unexpected keys"
        if "row" in states:
            assert base_obs["row"][1], f"{corpus} row edit produced zero keys"
    elif corpus == "synthetic":
        for before, after in itertools.pairwise(states):
            previous = base_obs[before][1]
            latest = base_obs[after][1]
            common = [key for key in previous.keys() & latest.keys() if key[0] == "Spike.Caller.Offset"]
            changed = [key for key in common if previous[key][0] != latest[key][0]]
            assert changed and len(changed) == len(common), f"{after} left a common Offset key unchanged"
            print(f"{before} -> {after}: {len(changed)} common Offset identities changed keys", flush=True)


def run_unpaired(output, corpus, modes, phases, timeout, cli_map, use_mode_env):
    """Run each mode once (dry-run / synthetic correctness check) and compare every mode against current."""
    paths = {}
    observations = {}
    states = tuple(phases) if corpus in ("real", "root") else ("cold", "body-helper", "spec-helper", "expectation")
    for mode in modes:
        home = output / f"{corpus}-{mode}"
        root = home / "system"
        home.mkdir(parents=True)
        prepare(root, corpus)
        step_logs, step_obs = _run_corpus_steps(
            root, home, corpus, mode, f"{corpus}-{mode}", states, timeout, cli_map, use_mode_env)
        for step in states:
            paths[mode, step] = step_logs[step]
            observations[mode, step] = step_obs[step]

    base_mode = modes[0]
    for step in states:
        for other in modes[1:]:
            compare(observations[base_mode, step], observations[other, step],
                    f"{corpus}-{base_mode}-vs-{other}-{step}",
                    paths[base_mode, step], paths[other, step])
    if "current" in modes:
        _verify_corpus_invariants(corpus, states, {s: observations["current", s] for s in states})
    print(f"Matched {corpus} ({', '.join(modes)}) across {', '.join(states)}", flush=True)
    return {mode: {step: observations[mode, step][3] for step in states} for mode in modes}


def run_pair(output, corpus, candidate, pair, order, phases, timeout, cli_map, use_mode_env):
    paths = {}
    observations = {}
    states = tuple(phases)
    for mode in order:
        home = output / f"{corpus}-{candidate}-pair{pair}-{mode}"
        root = home / "system"
        home.mkdir(parents=True)
        prepare(root, corpus)
        step_logs, step_obs = _run_corpus_steps(
            root, home, corpus, mode, f"{corpus}-{candidate}-pair{pair}-{mode}", states, timeout, cli_map, use_mode_env)
        for step in states:
            paths[mode, step] = step_logs[step]
            observations[mode, step] = step_obs[step]

    for step in states:
        compare(observations["current", step], observations[candidate, step],
                f"{corpus}-{candidate}-pair{pair}-{step}",
                paths["current", step], paths[candidate, step])
    _verify_corpus_invariants(corpus, states, {s: observations["current", s] for s in states})
    print(f"Matched {corpus} {candidate} pair {pair} ({' -> '.join(order)}) across {', '.join(states)}", flush=True)
    return {
        "pair": pair,
        "order": list(order),
        "phases": {
            step: {
                "current": observations["current", step][3],
                candidate: observations[candidate, step][3],
            }
            for step in states
        },
    }


def replay_modes(output, seed, modes, timeout, cli_map, use_mode_env):
    results = {}
    for mode in modes:
        root = output / mode / "system"
        logs = output / mode / "replay"
        shutil.copytree(seed, root)
        (root / ".trulic/mutation-results.json").unlink()
        results[mode] = compile_once(root, logs, mode, f"cache-replay-{mode}", timeout, cli_map, use_mode_env)
        assert any(hit for _, hit in results[mode][1].values()), f"No cache hit in replay for {mode}"
    base = modes[0]
    for other in modes[1:]:
        compare(results[base], results[other], f"cache-replay-{base}-vs-{other}",
                output / base / "replay", output / other / "replay")
    print(f"Matched outcome-cache replay ({', '.join(modes)}) using entries from {seed}", flush=True)
    return {mode: results[mode][3] for mode in modes}


def evaluate_candidate(corpus, candidate, pairs, phases):
    """Apply the R6 paired decision rule per workload and candidate."""
    warm_deltas = []
    if "warm" in phases:
        warm_deltas = [
            p["phases"]["warm"]["current"]["wall"] - p["phases"]["warm"][candidate]["wall"]
            for p in pairs
        ]
    warm_max_abs = max((abs(d) for d in warm_deltas), default=0.0)

    workloads = {}
    for phase in phases:
        cur_walls = [p["phases"][phase]["current"]["wall"] for p in pairs]
        cand_walls = [p["phases"][phase][candidate]["wall"] for p in pairs]
        wall_savings = [c - k for c, k in zip(cur_walls, cand_walls)]
        cur_keys = [p["phases"][phase]["current"]["keyMs"] for p in pairs]
        cand_keys = [p["phases"][phase][candidate]["keyMs"] for p in pairs]
        key_savings = [c - k for c, k in zip(cur_keys, cand_keys)]

        med_wall_saving = statistics.median(wall_savings)
        med_key_saving = statistics.median(key_savings)
        cur_key_med = statistics.median(cur_keys)
        cand_key_med = statistics.median(cand_keys)

        if phase == "warm":
            verdict = "control"
        elif all(s > 0 for s in wall_savings) and med_wall_saving > warm_max_abs:
            verdict = "gain"
        elif all(s < 0 for s in wall_savings) and (-med_wall_saving) > warm_max_abs:
            verdict = "regression"
        else:
            verdict = "inconclusive"

        workloads[phase] = {
            "pairs": len(pairs),
            "currentWallMedianS": round(statistics.median(cur_walls), 4),
            "candidateWallMedianS": round(statistics.median(cand_walls), 4),
            "medianWallSavingS": round(med_wall_saving, 4),
            "wallSavingsS": [round(s, 4) for s in wall_savings],
            "warmControlMaxAbsDiffS": round(warm_max_abs, 4),
            "currentKeyMedianMs": round(cur_key_med, 3),
            "candidateKeyMedianMs": round(cand_key_med, 3),
            "medianKeySavingMs": round(med_key_saving, 3),
            "medianKeySavingPct": round((med_key_saving / cur_key_med * 100.0), 2) if cur_key_med > 0 else 0.0,
            "verdict": verdict,
        }

    measured_phases = [p for p in ("cold", "row") if p in workloads]
    verdicts = [workloads[p]["verdict"] for p in measured_phases]
    if any(v == "regression" for v in verdicts):
        overall = "regression"
    elif any(v == "gain" for v in verdicts):
        overall = "proceed_candidate"
    else:
        overall = "no_repeatable_gain"

    return {
        "corpus": corpus,
        "candidate": candidate,
        "repeats": len(pairs),
        "warmControlMaxAbsDiffS": round(warm_max_abs, 4),
        "workloads": workloads,
        "decision": overall,
    }


def print_summary(summaries):
    print("\n=== DECISION SUMMARY ===", flush=True)
    header = (
        f"{'Corpus':<8} {'Candidate':<10} {'Phase':<6} {'Pairs':>5} "
        f"{'CurWall(s)':>10} {'CandWall(s)':>11} {'MedSave(s)':>10} {'WarmMax|d|':>10} "
        f"{'CurKey(ms)':>10} {'CandKey(ms)':>11} {'Verdict':<14}"
    )
    print(header, flush=True)
    print("-" * len(header), flush=True)
    for item in summaries:
        for phase, stats in item["workloads"].items():
            print(
                f"{item['corpus']:<8} {item['candidate']:<10} {phase:<6} {stats['pairs']:>5} "
                f"{stats['currentWallMedianS']:>10.3f} {stats['candidateWallMedianS']:>11.3f} "
                f"{stats['medianWallSavingS']:>+10.3f} {stats['warmControlMaxAbsDiffS']:>10.3f} "
                f"{stats['currentKeyMedianMs']:>10.1f} {stats['candidateKeyMedianMs']:>11.1f} "
                f"{stats['verdict']:<14}",
                flush=True,
            )
        print(f"  => {item['corpus']} / {item['candidate']}: {item['decision']}", flush=True)


def parse_corpora(raw):
    if raw == "both":
        return ["synthetic", "real"]
    if raw == "all":
        return ["synthetic", "real", "root"]
    items = [part.strip() for part in raw.split(",") if part.strip()]
    valid = {"real", "synthetic", "root"}
    for item in items:
        if item not in valid:
            raise argparse.ArgumentTypeError(f"Invalid corpus '{item}'. Expected one of real, synthetic, root, both, all.")
    return items


def parse_modes(raw_list, default_modes):
    if not raw_list:
        return list(default_modes)
    result = []
    for entry in raw_list:
        for part in entry.split(","):
            name = part.strip()
            if not name:
                continue
            if name not in ALL_MODES:
                raise argparse.ArgumentTypeError(f"Invalid mode '{name}'. Expected one of {', '.join(ALL_MODES)}.")
            if name not in result:
                result.append(name)
    return result


def parse_phases(raw):
    if not raw:
        return ["cold", "warm", "row"]
    items = [part.strip() for part in raw.split(",") if part.strip()]
    valid = {"cold", "warm", "row"}
    for item in items:
        if item not in valid:
            raise argparse.ArgumentTypeError(f"Invalid phase '{item}'. Expected cold, warm, row.")
    if "warm" in items and "cold" not in items:
        raise argparse.ArgumentTypeError("Phase 'warm' requires 'cold' in the same run.")
    if "row" in items and "cold" not in items:
        raise argparse.ArgumentTypeError("Phase 'row' requires 'cold' in the same run.")
    return items


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--repeats", default=3, type=int, help="number of alternating pairs per candidate")
    parser.add_argument("--cores", type=int, default=None, help="pin CPU affinity and DOTNET_PROCESSOR_COUNT to N logical CPUs")
    parser.add_argument("--first-core", type=int, help="offset into the CPU affinity allowed at launch")
    parser.add_argument("--corpus", default="both", help="real, synthetic, root, both, all, or comma-separated list")
    parser.add_argument("--modes", nargs="+", help="modes to run (current/shared/requested for single-binary; current/candidate for two-binary)")
    parser.add_argument("--phases", default="cold,warm,row", help="phases for real/root corpora (comma-separated: cold,warm,row)")
    parser.add_argument("--unpaired", action="store_true", help="run each selected mode once without alternating pairs (for dry runs)")
    parser.add_argument("--timeout", type=int, default=3600, help="per-compile timeout in seconds")
    parser.add_argument("--cli-current", type=Path, help="path to base trulic.dll (with trace-only.patch) for base-vs-head binary comparison")
    parser.add_argument("--cli-candidate", type=Path, help="path to head trulic.dll (with trace-only.patch) for base-vs-head binary comparison")
    parser.add_argument("--skip-build", action="store_true")
    parser.add_argument("--build-only", action="store_true")
    parser.add_argument("--replay-from", type=Path, help="copy a measured system and discard its declaration evidence")
    args = parser.parse_args()

    two_binary = args.cli_current is not None or args.cli_candidate is not None
    if two_binary and (args.cli_current is None or args.cli_candidate is None):
        parser.error("--cli-current and --cli-candidate must be provided together")
    if two_binary and args.build_only:
        parser.error("--build-only cannot be combined with --cli-current/--cli-candidate")

    corpora = parse_corpora(args.corpus)
    default_modes = ("current", "candidate") if two_binary else ("current", "shared", "requested")
    modes = parse_modes(args.modes, default_modes)
    phases = parse_phases(args.phases)

    if two_binary:
        if any(m not in ("current", "candidate") for m in modes):
            parser.error("Two-binary mode supports only --modes current candidate")
        cli_map = {
            "current": args.cli_current.resolve(),
            "candidate": args.cli_candidate.resolve(),
        }
        for label, path in cli_map.items():
            if not path.is_file():
                parser.error(f"--cli-{label} does not exist: {path}")
        use_mode_env = False
        args.skip_build = True
    else:
        cli_map = {m: DEFAULT_CLI for m in ALL_MODES}
        use_mode_env = True

    if args.build_only and args.skip_build:
        parser.error("--build-only and --skip-build cannot be combined")
    if not args.build_only:
        if not args.output:
            parser.error("--output is required to run the experiments")
        args.output = args.output.resolve()
        args.output.mkdir(parents=True, exist_ok=False)

    selected = pin_cpu(args.cores, args.first_core)
    if args.cores is not None and args.cores > 0:
        os.environ["DOTNET_PROCESSOR_COUNT"] = str(args.cores)
    print(f"{platform.platform()} on logical CPUs {selected or 'all'}; {args}", flush=True)

    if not args.skip_build:
        build_env = dict(
            os.environ,
            MSBUILDDISABLENODEREUSE="1",
            DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER="1",
        )
        command = [
            "dotnet", "build", PROJECT, "-c", "Release", "-nr:false",
            "-p:UseSharedCompilation=false", "-p:RunAnalyzers=false",
        ]
        subprocess.run(command, cwd=REPO, env=build_env, check=True)
    if args.build_only:
        return

    if args.replay_from:
        replay_result = replay_modes(args.output, args.replay_from.resolve(), modes, args.timeout, cli_map, use_mode_env)
        (args.output / "summary.json").write_text(
            json.dumps({"replayFrom": str(args.replay_from.resolve()), "modes": replay_result}, indent=2) + "\n",
            encoding="utf-8",
        )
        return

    summaries = []
    unpaired_results = {}

    if "synthetic" in corpora:
        unpaired_results["synthetic"] = run_unpaired(
            args.output, "synthetic", modes, phases, args.timeout, cli_map, use_mode_env)

    for corpus in corpora:
        if corpus == "synthetic":
            continue
        if args.unpaired:
            unpaired_results[corpus] = run_unpaired(
                args.output, corpus, modes, phases, args.timeout, cli_map, use_mode_env)
            continue

        if "current" not in modes:
            parser.error("Paired mode requires 'current' in --modes.")
        candidates = [m for m in modes if m != "current"]
        if not candidates:
            parser.error("Paired mode requires at least one candidate mode.")

        for candidate in candidates:
            pairs = []
            for pair in range(1, args.repeats + 1):
                order = ("current", candidate) if pair % 2 else (candidate, "current")
                pairs.append(run_pair(
                    args.output, corpus, candidate, pair, order, phases, args.timeout, cli_map, use_mode_env))
            summary = evaluate_candidate(corpus, candidate, pairs, phases)
            summary["pairDetails"] = pairs
            summaries.append(summary)

    payload = {"summaries": summaries, "unpaired": unpaired_results}
    (args.output / "summary.json").write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
    if summaries:
        print_summary(summaries)


if __name__ == "__main__":
    main()
