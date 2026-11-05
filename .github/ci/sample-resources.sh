#!/usr/bin/env bash
# Raw cumulative counters retain their kernel scope; absent files stay unknown.
set -u
sleeper=''
trap '[[ -z "$sleeper" ]] || kill "$sleeper" 2>/dev/null; exit 0' TERM INT
out=$1
proc=${2:-/proc}
cgroup=${3:-/sys/fs/cgroup}
read_counter() {
    printf '[%s]\n' "$1"
    if [[ -r $2 ]]; then head -c 32768 "$2" 2>/dev/null || echo unknown; else echo unknown; fi
}
: >> "$out"
for ((sample=0; sample<720; sample++)); do
    [[ $(wc -c < "$out" 2>/dev/null || echo 0) -lt 8388608 ]] || break
    {
        printf 'sample=%s\nuptime=' "$sample"
        cat "$proc/uptime" 2>/dev/null || echo unknown
        for name in stat meminfo diskstats pressure/cpu pressure/memory pressure/io; do
            read_counter "vm/$name" "$proc/$name"
        done
        path=$(awk -F: '$1 == "0" {print $3}' "$proc/self/cgroup" 2>/dev/null)
        if [[ $path == /* && $path != *..* ]]; then
            printf 'cgroup_v2_path=%s (shared membership; not exclusive job)\n' "$path"
            for name in cpu.stat cpu.pressure memory.current memory.events memory.pressure io.stat io.pressure; do
                read_counter "cgroup/$name" "$cgroup$path/$name"
            done
        else
            echo 'cgroup_v2_path=unknown'
        fi
        # Include detached compiler servers; no command lines or environments.
        for dir in "$proc"/[0-9]*; do
            read -r comm < "$dir/comm" 2>/dev/null || continue
            case $comm in dotnet|testhost|VBCSCompiler|Trulic*) ;; *) continue;; esac
            printf 'process=%s name=%s\n' "${dir##*/}" "$comm"
            for name in stat status io; do read_counter "process/$name" "$dir/$name"; done
        done
    } 2>/dev/null | head -c "$((8388608 - $(wc -c < "$out")))" >> "$out"
    [[ ${CI_PERF_SAMPLE_ONCE:-0} != 1 ]] || break
    sleep 5 &
    sleeper=$!
    wait "$sleeper"
done
