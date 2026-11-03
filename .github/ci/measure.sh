#!/usr/bin/env bash
# Re-enter a selected step under GNU time with GitHub's existing bash -e semantics.
if [[ ${BASH_SOURCE[0]} != "$0" && ${CI_PERF_RUNNING:-} == "$0" ]]; then
    unset CI_PERF_RUNNING
    return 0
fi
export CI_PERF_RUNNING="$0"
if [[ ${BASH_SOURCE[0]} != "$0" ]]; then
    set -- "$0"
fi
set +e
set -u
export CI_PERF_TEST_ARGS='' CI_PERF_BUILD_ARGS=''
start=1793692800 # 2026-11-03T08:00:00Z
end=1793865600   # 2026-11-05T08:00:00Z
now=$(date +%s 2>/dev/null)
if [[ ! $now =~ ^[0-9]+$ ]] || [[ ${CI_PERF_DISABLED:-0} == 1 || $now -lt $start || $now -ge $end ]]; then
    exec bash -e "$@"
fi
root=${CI_PERF_ROOT:-artifacts/ci-performance-telemetry}
if [[ ! -x /usr/bin/time ]] || ! mkdir -p "$root" || ! probe=$(mktemp "$root/step.XXXXXXXX"); then
    echo 'CI performance telemetry unavailable; metrics are unknown.' >&2
    exec bash -e "$@"
fi
export CI_PERF_TEST_ARGS="--logger trx --results-directory $root/trx/$(basename "$probe")"
export CI_PERF_BUILD_ARGS="-bl:$root/$(basename "$probe").binlog;ProjectImports=None -p:ReportAnalyzer=true"
export MSBUILDLOGALLENVIRONMENTVARIABLES=0
if [[ ! -f $root/environment.txt ]]; then
    {
        printf 'collector=GNU time\nmode=%s\nrevision=%s\nrun=%s\nattempt=%s\njob=%s\nrunner_os=%s\nimage=%s\nimage_version=%s\n' \
            "${TRULIC_GRIDS:-unknown}" "$(git rev-parse HEAD)" "${GITHUB_RUN_ID:-local}" \
            "${GITHUB_RUN_ATTEMPT:-local}" "${GITHUB_JOB:-local}" "${RUNNER_OS:-unknown}" \
            "${ImageOS:-unknown}" "${ImageVersion:-unknown}"
        printf 'event=%s\nconfiguration=Release\n' "${GITHUB_EVENT_NAME:-local}"
        uname -a
        /usr/bin/time --version | head -1
        dpkg-query -W time
        sha256sum /usr/bin/time
        dotnet --info
        dotnet-coverage --version
        lscpu
        cat /proc/meminfo
        cat /proc/self/cgroup
        while IFS=: read -r hierarchy controllers path; do
            mount=/sys/fs/cgroup
            [[ -z $controllers ]] || mount="$mount/$controllers"
            while :; do
                for name in cpu.max memory.max cpuset.cpus.effective cpu.cfs_quota_us cpu.cfs_period_us memory.limit_in_bytes cpuset.cpus; do
                    file="$mount$path/$name"
                    [[ ! -r $file ]] || { printf '\n%s=' "$file"; cat "$file"; }
                done
                [[ $path != / ]] || break
                path=$(dirname "$path")
            done
        done < /proc/self/cgroup
        for name in cpu.max memory.max cpuset.cpus.effective; do
            printf '\ncgroup_root_%s=' "$name"
            cat "/sys/fs/cgroup/$name" 2>/dev/null || echo unknown
        done
        printf '\naffinity='; taskset -pc $$
    } > "$root/environment.txt" 2>&1
fi
printf 'started_utc=%s\naction=%s\nscript_sha256=%s\n' "$(date -u +%FT%TZ)" "${GITHUB_ACTION:-local}" "$(sha256sum "$1" | cut -d' ' -f1)" > "$probe"
/usr/bin/time -a -o "$probe" -f 'wall_seconds=%e\nuser_seconds=%U\nsystem_seconds=%S\nmax_process_rss_kib=%M\nmajor_faults=%F\nminor_faults=%R\nfilesystem_inputs=%I\nfilesystem_outputs=%O' bash -e "$@"
command_status=$?
printf 'exit=%s\n' "$command_status" >> "$probe"
exit "$command_status"
