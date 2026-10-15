import argparse
import ctypes
from ctypes import wintypes
import datetime
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import time
import winreg


def os_build():
    with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, r'SOFTWARE\Microsoft\Windows NT\CurrentVersion') as key:
        return '.'.join(str(winreg.QueryValueEx(key, name)[0]) for name in ('CurrentBuildNumber', 'UBR'))


def hashes(paths):
    return {str(path): hashlib.sha256(Path(path).read_bytes()).hexdigest() for path in paths}


kernel = ctypes.WinDLL('kernel32', use_last_error=True)
psapi = ctypes.WinDLL('psapi', use_last_error=True)


class ProcessEntry(ctypes.Structure):
    _fields_ = [('size', wintypes.DWORD), ('usage', wintypes.DWORD), ('pid', wintypes.DWORD),
                ('heap', ctypes.c_size_t), ('module', wintypes.DWORD), ('threads', wintypes.DWORD),
                ('parent', wintypes.DWORD), ('priority', wintypes.LONG), ('flags', wintypes.DWORD),
                ('exe', wintypes.WCHAR * 260)]


class MemoryCounters(ctypes.Structure):
    _fields_ = [('size', wintypes.DWORD), ('faults', wintypes.DWORD)] + [
        (name, ctypes.c_size_t) for name in ('peak_working_set', 'working_set', 'peak_paged', 'paged',
                                          'peak_nonpaged', 'nonpaged', 'pagefile', 'peak_pagefile')]


kernel.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
kernel.OpenProcess.restype = wintypes.HANDLE
kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
kernel.CloseHandle.argtypes = [wintypes.HANDLE]
kernel.GetProcessTimes.argtypes = [wintypes.HANDLE] + [ctypes.POINTER(wintypes.FILETIME)] * 4
kernel.GetExitCodeProcess.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD)]
psapi.GetProcessMemoryInfo.argtypes = [wintypes.HANDLE, ctypes.POINTER(MemoryCounters), wintypes.DWORD]
kernel.Process32FirstW.argtypes = kernel.Process32NextW.argtypes = [wintypes.HANDLE, ctypes.POINTER(ProcessEntry)]

class BasicLimits(ctypes.Structure):
    _fields_ = [('process_time', ctypes.c_longlong), ('job_time', ctypes.c_longlong),
                ('flags', wintypes.DWORD), ('minimum_ws', ctypes.c_size_t), ('maximum_ws', ctypes.c_size_t),
                ('active_limit', wintypes.DWORD), ('affinity', ctypes.c_size_t),
                ('priority', wintypes.DWORD), ('scheduling', wintypes.DWORD)]

class IoCounters(ctypes.Structure):
    _fields_ = [(name, ctypes.c_ulonglong) for name in ('reads', 'writes', 'other', 'read_bytes', 'write_bytes', 'other_bytes')]

class ExtendedLimits(ctypes.Structure):
    _fields_ = [('basic', BasicLimits), ('io', IoCounters), ('process_memory', ctypes.c_size_t),
                ('job_memory', ctypes.c_size_t), ('peak_process_memory', ctypes.c_size_t), ('peak_job_memory', ctypes.c_size_t)]

class JobAccounting(ctypes.Structure):
    _fields_ = [(name, ctypes.c_longlong) for name in ('user', 'kernel', 'period_user', 'period_kernel')] + [
        (name, wintypes.DWORD) for name in ('faults', 'total_processes', 'active_processes', 'terminated_processes')]

class ThreadEntry(ctypes.Structure):
    _fields_ = [('size', wintypes.DWORD), ('usage', wintypes.DWORD), ('tid', wintypes.DWORD),
                ('pid', wintypes.DWORD), ('priority', wintypes.LONG), ('delta', wintypes.LONG), ('flags', wintypes.DWORD)]

kernel.CreateJobObjectW.argtypes = [ctypes.c_void_p, wintypes.LPCWSTR]
kernel.CreateJobObjectW.restype = wintypes.HANDLE
kernel.SetInformationJobObject.argtypes = [wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD]
kernel.QueryInformationJobObject.argtypes = [wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD, ctypes.c_void_p]
kernel.AssignProcessToJobObject.argtypes = [wintypes.HANDLE, wintypes.HANDLE]
kernel.IsProcessInJob.argtypes = [wintypes.HANDLE, wintypes.HANDLE, ctypes.POINTER(wintypes.BOOL)]
kernel.TerminateJobObject.argtypes = [wintypes.HANDLE, wintypes.UINT]
kernel.Thread32First.argtypes = kernel.Thread32Next.argtypes = [wintypes.HANDLE, ctypes.POINTER(ThreadEntry)]
kernel.OpenThread.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
kernel.OpenThread.restype = wintypes.HANDLE
kernel.GetProcessIdOfThread.argtypes = [wintypes.HANDLE]
kernel.ResumeThread.argtypes = [wintypes.HANDLE]
kernel.ResumeThread.restype = wintypes.DWORD

def require(success):
    if not success:
        raise ctypes.WinError(ctypes.get_last_error())

class OwnedJob:
    def __init__(self):
        self.handle = kernel.CreateJobObjectW(None, None)
        require(self.handle)
        limits = ExtendedLimits()
        limits.basic.flags = 0x2000  # KILL_ON_JOB_CLOSE; descendants cannot break away.
        try:
            require(kernel.SetInformationJobObject(self.handle, 9, ctypes.byref(limits), ctypes.sizeof(limits)))
        except BaseException:
            self.close()
            raise

    def accounting(self):
        value = JobAccounting()
        require(kernel.QueryInformationJobObject(self.handle, 1, ctypes.byref(value), ctypes.sizeof(value), None))
        return value

    def pids(self):
        capacity = 32
        while True:
            buffer = ctypes.create_string_buffer(8 + capacity * ctypes.sizeof(ctypes.c_size_t))
            if kernel.QueryInformationJobObject(self.handle, 3, buffer, len(buffer), None):
                count = ctypes.c_ulong.from_buffer(buffer, 4).value
                return list((ctypes.c_size_t * count).from_buffer(buffer, 8))
            if ctypes.get_last_error() != 234:
                require(False)
            capacity *= 2

    def assign_and_resume(self, process):
        require(kernel.AssignProcessToJobObject(self.handle, wintypes.HANDLE(int(process._handle))))
        snapshot = kernel.CreateToolhelp32Snapshot(4, 0)
        require(snapshot and snapshot != wintypes.HANDLE(-1).value)
        try:
            entry = ThreadEntry()
            entry.size = ctypes.sizeof(entry)
            found = False
            if kernel.Thread32First(snapshot, ctypes.byref(entry)):
                while True:
                    if entry.pid == process.pid:
                        thread = kernel.OpenThread(0x802, False, entry.tid)
                        require(thread)
                        try:
                            if kernel.GetProcessIdOfThread(thread) != process.pid:
                                raise RuntimeError('Initial thread owner changed')
                            previous = kernel.ResumeThread(thread)
                            if previous == 0xffffffff or previous != 1:
                                raise RuntimeError('Initial process thread was not suspended exactly once')
                            found = True
                        finally:
                            kernel.CloseHandle(thread)
                        break
                    if not kernel.Thread32Next(snapshot, ctypes.byref(entry)):
                        break
            if not found:
                raise RuntimeError('Suspended initial process thread not found')
        finally:
            kernel.CloseHandle(snapshot)

    def terminate_and_drain(self, code):
        if self.accounting().active_processes:
            require(kernel.TerminateJobObject(self.handle, code))
        deadline = time.monotonic() + 10
        while self.accounting().active_processes:
            if time.monotonic() >= deadline:
                raise TimeoutError('Owned job did not drain')
            time.sleep(0.02)

    def close(self):
        if self.handle:
            kernel.CloseHandle(self.handle)
            self.handle = None


class ProcessMonitor:
    def __init__(self, job):
        self.job = job
        self.handles = {}
        self.cpu = {}
        self.peak_process_bytes = 0
        self.peak_tree_bytes = 0

    def sample(self):
        for pid in self.job.pids():
            handle = kernel.OpenProcess(0x410, False, pid)
            if not handle:
                continue
            member = wintypes.BOOL()
            if not kernel.IsProcessInJob(handle, self.job.handle, ctypes.byref(member)) or not member.value:
                kernel.CloseHandle(handle)
                continue
            times = [wintypes.FILETIME() for _ in range(4)]
            if not kernel.GetProcessTimes(handle, *[ctypes.byref(value) for value in times]):
                kernel.CloseHandle(handle)
                continue
            identity = (pid, (times[0].dwHighDateTime << 32) + times[0].dwLowDateTime)
            if identity in self.handles:
                kernel.CloseHandle(handle)
            else:
                self.handles[identity] = handle
        total_memory = 0
        for identity, handle in self.handles.items():
            times = [wintypes.FILETIME() for _ in range(4)]
            if kernel.GetProcessTimes(handle, *[ctypes.byref(t) for t in times]):
                self.cpu[identity] = sum((t.dwHighDateTime << 32) + t.dwLowDateTime for t in times[2:]) / 10000000
            memory = MemoryCounters()
            memory.size = ctypes.sizeof(memory)
            if psapi.GetProcessMemoryInfo(handle, ctypes.byref(memory), memory.size):
                total_memory += memory.working_set
                self.peak_process_bytes = max(self.peak_process_bytes, memory.peak_working_set)
        self.peak_tree_bytes = max(self.peak_tree_bytes, total_memory)

    def finish(self):
        self.sample()
        accounting = self.job.accounting()
        for handle in self.handles.values():
            kernel.CloseHandle(handle)
        return {'cpu_seconds': (accounting.user + accounting.kernel) / 10000000,
                'sampled_process_cpu_seconds': sum(self.cpu.values()), 'peak_process_rss_bytes': self.peak_process_bytes,
                'sampled_peak_tree_rss_bytes': self.peak_tree_bytes, 'observed_processes': len(self.handles),
                'job_total_processes': accounting.total_processes,
                'owned_process_identities': [{'pid': pid, 'created': created} for pid, created in self.handles]}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('spec', type=Path)
    parser.add_argument('--arm', required=True)
    parser.add_argument('--sample', required=True)
    args = parser.parse_args()
    spec_bytes = args.spec.read_bytes()
    spec = json.loads(spec_bytes)
    arms = [item for item in spec['commands'] if item['name'] == args.arm]
    assert len(arms) == 1
    item = arms[0]
    root = Path.cwd()
    out = root / spec.get('output_directory', 'artifacts/test-helper-results')
    out.mkdir(parents=True, exist_ok=True)
    name = f"{spec['name']}-{item['name']}-{args.sample}"
    assert all(char.isalnum() or char in '-_.' for char in name)
    record_path = out / (name + '-measurement.json')
    log_path = out / (name + '.log')
    assert not record_path.exists() and not log_path.exists() and not (out / (name + '.trx')).exists()
    inputs = hashes(spec.get('input_files', []))
    if 'expected_input_manifest' in spec:
        expected = json.loads(Path(spec['expected_input_manifest']).read_text(encoding='utf-8-sig'))
        assert inputs == expected, 'Input snapshot differs from independently frozen inputs'
    command = [part.replace('{name}', name).replace('{out}', str(out)) for part in item['command']]
    before_os = os_build()
    assert before_os == spec['required_os_build']
    limit = float(item.get('timeout_seconds', 1770))
    assert 0 < limit <= 1770, 'Leave cleanup time inside the 30-minute outer cap'
    row = {'name': name, 'command': command, 'working_directory': str(root),
           'started_utc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
           'os_build_before': before_os, 'input_sha256': inputs,
           'spec_sha256': hashlib.sha256(spec_bytes).hexdigest(),
           'wrapper_sha256': hashlib.sha256(Path(__file__).read_bytes()).hexdigest(),
           'raw_log': str(log_path), 'timeout_seconds': limit, 'hard_timeout': False,
           'validation_status': 'NotStarted', 'status': 'Starting'}

    def persist():
        temporary = record_path.with_suffix('.json.tmp')
        temporary.write_text(json.dumps(row, indent=2) + '\n', encoding='utf-8')
        temporary.replace(record_path)

    persist()
    started = time.perf_counter()
    interrupted = None
    with log_path.open('xb') as log:
        job = OwnedJob()
        process = None
        monitor = ProcessMonitor(job)
        try:
            process = subprocess.Popen(command, cwd=root, stdout=log, stderr=subprocess.STDOUT,
                                       creationflags=0x4)
            job.assign_and_resume(process)
            monitor.sample()
            row.update(pid=process.pid, status='Running', ownership='PrivateKillOnCloseJob')
            persist()
            while process.poll() is None:
                monitor.sample()
                elapsed = time.perf_counter() - started
                if elapsed >= limit:
                    row['hard_timeout'] = True
                    break
                try:
                    process.wait(timeout=min(2.0, limit - elapsed))
                except subprocess.TimeoutExpired:
                    pass
        except BaseException as error:
            interrupted = error
            row['interruption'] = repr(error)
        finally:
            try:
                row['root_exit_before_cleanup'] = process.poll() if process else None
                monitor.sample()
                row['owned_processes_before_cleanup'] = job.accounting().active_processes
                if row['owned_processes_before_cleanup']:
                    job.terminate_and_drain(124 if row['hard_timeout'] else 125)
                    row.update(kill_exit_code=0, cleanup_method='TerminateJobObject')
                if process is not None:
                    if process.poll() is None:
                        process.kill()  # Popen retains the exact handle if assignment failed before execution.
                    process.wait(timeout=10)
                row['owned_processes_after_cleanup'] = job.accounting().active_processes
                assert row['owned_processes_after_cleanup'] == 0
            except BaseException as error:
                row['cleanup_error'] = repr(error)
                raise
            finally:
                try:
                    actual_exit = process.poll() if process else None
                    row.update(exit_code=actual_exit, wall_seconds=time.perf_counter() - started,
                               status='ProcessComplete' if actual_exit is not None else 'CleanupFailed',
                               validation_status='Pending', **monitor.finish())
                    persist()
                finally:
                    job.close()
    try:
        row['os_build_after'] = os_build()
        assert row['os_build_after'] == before_os, 'OS changed during arm'
        assert hashes(inputs) == inputs, 'Frozen inputs changed during arm'
        assert args.spec.read_bytes() == spec_bytes, 'Spec changed during arm'
        raw = log_path.read_bytes()
        row['raw_log_sha256'] = hashlib.sha256(raw).hexdigest()
        row['console_decode_replacements'] = raw.decode('utf-8-sig', errors='replace').count('\ufffd')
        row['trx_exists'] = (out / (name + '.trx')).exists()
        row['validation_status'] = 'Interrupted' if interrupted else 'DeferredToPopulationValidator'
        row['status'] = 'Interrupted' if interrupted else 'Measured'
    except BaseException as error:
        row['validation_status'] = 'Failed'
        row['validation_error'] = repr(error)
        raise
    finally:
        persist()
        print(json.dumps({key: value for key, value in row.items() if key != 'input_sha256'}), flush=True)
    if interrupted is not None:
        raise interrupted
    return 124 if row['hard_timeout'] else process.returncode


if __name__ == '__main__':
    raise SystemExit(main())
