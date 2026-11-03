#!/usr/bin/env bash
set -euo pipefail
proc=${1:-/proc/self/cgroup}
root=${2:-/sys/fs/cgroup}
cpu_path='' memory_path='' version=v1
while IFS=: read -r id controllers path; do
    if [[ $id == 0 && -z $controllers ]]; then
        cpu_path=$path memory_path=$path version=v2
        break
    fi
    case ,$controllers, in *,cpu,*) cpu_path=$path;; esac
    case ,$controllers, in *,memory,*) memory_path=$path;; esac
done < "$proc"
[[ -n $cpu_path && -n $memory_path ]] || { echo 'CPU/memory limits unknown' >&2; exit 1; }
cpu_bound=0
path=$cpu_path
while :; do
    if [[ $version == v2 ]]; then
        [[ $path != / || -e $root/cpu.max ]] || break
        [[ -r $root$path/cpu.max ]] || { echo 'CPU limit unknown' >&2; exit 1; }
        read -r quota period < "$root$path/cpu.max"
    else
        [[ -r $root/cpu$path/cpu.cfs_quota_us && -r $root/cpu$path/cpu.cfs_period_us ]] || { echo 'CPU limit unknown' >&2; exit 1; }
        quota=$(cat "$root/cpu$path/cpu.cfs_quota_us")
        period=$(cat "$root/cpu$path/cpu.cfs_period_us")
    fi
    [[ $period =~ ^[0-9]+$ && $period -gt 0 ]] || { echo 'CPU period unknown' >&2; exit 1; }
    if [[ $quota != max && $quota != -1 ]]; then
        [[ $quota =~ ^[0-9]+$ ]] || { echo 'CPU quota unknown' >&2; exit 1; }
        [[ $quota -ge $((2 * period)) ]] || { echo 'CPU quota is below two CPUs' >&2; exit 1; }
        [[ $quota -ne $((2 * period)) ]] || cpu_bound=1
    fi
    [[ $path != / ]] || break
    path=$(dirname "$path")
done
minimum=9223372036854775807
path=$memory_path
while :; do
    file="$root$path/memory.max"
    [[ $version != v1 ]] || file="$root/memory$path/memory.limit_in_bytes"
    [[ $version != v2 || $path != / || -e $file ]] || break
    [[ -r $file ]] || { echo 'Memory limit unknown' >&2; exit 1; }
    memory=$(cat "$file")
    if [[ $memory != max ]]; then
        [[ $memory =~ ^[0-9]+$ ]] || { echo 'Memory limit unknown' >&2; exit 1; }
        [[ $memory -ge $minimum ]] || minimum=$memory
    fi
    [[ $path != / ]] || break
    path=$(dirname "$path")
done
[[ $cpu_bound == 1 && $minimum == 8589934592 ]] || { echo 'Expected two CPUs and 8 GiB; actual limits differ or are unknown' >&2; exit 1; }
printf 'cgroup=%s\ncpu_cores=2\nmemory_bytes=8589934592\n' "$version"
