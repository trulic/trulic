import argparse
import copy
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

import validate as v

STAGE = Path(__file__).resolve().parent
ROOT = STAGE.parent.parent
PROJECT = ROOT / 'src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj'
IMAGE = PROJECT.parent / 'bin/Release/net10.0'
HOST = STAGE / 'host/bin/Release/net10.0/DirectAliasHost.dll'
FILTERS = {'local': 'FullyQualifiedName~IntrinsicReceiverGridTests&FullyQualifiedName~LocalBody&FullyQualifiedName~AnAliasIntrinsic_RunsLikeItsBase',
           'cheap': 'FullyQualifiedName~IntrinsicReceiverGridTests&FullyQualifiedName~AMemberTheReceiverDoesNotCarry_IsRefusedOnce'}
BASE = '7c202e1b0d40d2826b1511b0229631ca9b5128a6'
SOURCE_PATHS = ['src', 'stdlib', 'examples', 'patterns', 'global.json', 'nuget.config',
                'Directory.Build.props', 'Directory.Build.targets']


def write(path, value):
    with Path(path).open('x', encoding='utf-8') as stream:
        json.dump(value, stream, indent=2)
        stream.write('\n')


def files(folder):
    return sorted(path for path in folder.rglob('*') if path.is_file())


def git(*arguments):
    return subprocess.check_output(['git', '-c', 'safe.directory=' + ROOT.as_posix(), '-C', str(ROOT), *arguments])


def source_snapshot():
    head = git('rev-parse', 'HEAD').decode('ascii').strip()
    git('merge-base', '--is-ancestor', BASE, head)
    names = git('ls-files', '-z', '--', *SOURCE_PATHS).decode('utf-8').rstrip('\0').split('\0')
    assert names and len(names) == len(set(names))
    assert not git('ls-files', '--others', '--exclude-standard', '-z', '--', *SOURCE_PATHS), 'Untracked source inputs are unsupported.'
    checksums = {str(ROOT / name): v.sha(ROOT / name) for name in sorted(names)}
    changed = lambda revision: git('diff', '--name-only', '-z', revision, '--', *SOURCE_PATHS).decode('utf-8').rstrip('\0').split('\0')
    return {'head': head, 'base_head': BASE, 'tracked_source_inputs': checksums,
            'working_tree_changes_from_head': [name for name in changed(head) if name],
            'working_tree_changes_from_base': [name for name in changed(BASE) if name]}


def invoke(folder, phase, command, frozen_source, extra=(), expected_exit=0):
    from measure_owned import os_build
    assert source_snapshot() == frozen_source, 'Repository sources or HEAD changed before this phase.'
    target = folder / phase
    target.mkdir()
    source = [path for path in files(STAGE) if not {'bin', 'obj', '__pycache__'}.intersection(path.relative_to(STAGE).parts)]
    inputs = sorted(set(source + list(extra) + [Path(name) for name in frozen_source['tracked_source_inputs']]
                        + [folder / 'source-inputs.json']))
    manifest = {str(path): v.sha(path) for path in inputs}
    write(target / 'inputs.json', manifest)
    spec = {'name': 'direct-executor', 'required_os_build': os_build(), 'output_directory': str(target),
            'input_files': list(manifest), 'expected_input_manifest': str(target / 'inputs.json'),
            'commands': [{'name': phase, 'timeout_seconds': 600, 'command': command}]}
    write(target / 'spec.json', spec)
    print('Starting ' + phase, flush=True)
    code = subprocess.call([sys.executable, str(STAGE / 'measure_owned.py'), str(target / 'spec.json'),
                            '--arm', phase, '--sample', '1'], cwd=ROOT)
    receipt_path = target / f'direct-executor-{phase}-1-measurement.json'
    receipt = v.load(receipt_path)
    assert code == receipt['exit_code'] == receipt['root_exit_before_cleanup'] == expected_exit, receipt_path
    assert receipt['status'] == 'Measured' and not receipt['hard_timeout']
    assert receipt['owned_processes_before_cleanup'] == receipt['owned_processes_after_cleanup'] == 0
    assert not receipt.get('cleanup_method') and not receipt.get('cleanup_error')
    assert not receipt.get('validation_error') and receipt['validation_status'] == 'DeferredToPopulationValidator'
    assert receipt['input_sha256'] == manifest and all(v.sha(path) == checksum for path, checksum in manifest.items())
    assert receipt['raw_log_sha256'] == v.sha(receipt['raw_log'])
    assert receipt['spec_sha256'] == v.sha(target / 'spec.json')
    assert source_snapshot() == frozen_source, 'Repository sources or HEAD changed during this phase.'
    return {'receipt': str(receipt_path), 'sha256': v.sha(receipt_path), 'exit_code': code}, Path(receipt['raw_log']).read_text(encoding='utf-8-sig')


def main():
    parser = argparse.ArgumentParser(description='Isolated direct-body feasibility prototype; xUnit remains the repository framework.')
    parser.add_argument('--scope', choices=v.COUNTS, default='cheap')
    parser.add_argument('--label', required=True)
    args = parser.parse_args()
    assert os.name == 'nt', 'Owned-process wrapper requires Windows.'
    assert args.label and all(char.isalnum() or char in '-_.' for char in args.label)
    folder = ROOT / 'artifacts/direct-e2e-executor' / args.label
    folder.mkdir(parents=True, exist_ok=False)
    dotnet = shutil.which('dotnet')
    assert dotnet, '.NET 10 SDK must be on PATH.'
    os.environ.update({'GIT_CONFIG_COUNT': '1', 'GIT_CONFIG_KEY_0': 'safe.directory',
                       'GIT_CONFIG_VALUE_0': ROOT.as_posix(), 'MSBUILDDISABLENODEREUSE': '1',
                       'DOTNET_CLI_TELEMETRY_OPTOUT': '1', 'NuGetAudit': 'false'})
    phases = []
    frozen_source = source_snapshot()
    write(folder / 'source-inputs.json', frozen_source)
    build = ['-c', 'Release', '-p:UseSharedCompilation=false', '-p:NuGetAudit=false', '-m:1', '-nodeReuse:false']
    receipt, _ = invoke(folder, 'build-e2e', [dotnet, 'build', str(PROJECT)] + build, frozen_source)
    phases.append(receipt)
    receipt, _ = invoke(folder, 'build-host', [dotnet, 'build', str(STAGE / 'host/DirectAliasHost.csproj')]
                        + build + ['-p:OriginalImage=' + str(IMAGE)], frozen_source, files(IMAGE))
    phases.append(receipt)
    shutil.copyfile(IMAGE / 'Trulic.Compiler.Tests.E2E.runtimeconfig.json', HOST.with_suffix('.runtimeconfig.json'))
    closure = files(IMAGE) + files(HOST.parent)
    accepted = folder / 'accepted.trx'
    receipt, log = invoke(folder, 'xunit', [dotnet, 'vstest', str(IMAGE / 'Trulic.Compiler.Tests.E2E.dll'),
                         '/Settings:' + str(STAGE / 'serial.runsettings'), '/TestCaseFilter:' + FILTERS[args.scope],
                         '/Logger:trx;LogFileName=accepted.trx', '/ResultsDirectory:' + str(folder)], frozen_source, closure)
    phases.append(receipt)
    v.trx(accepted, args.scope)
    protocol = folder / 'protocol.json'
    receipt, _ = invoke(folder, 'protocol', [dotnet, str(HOST), 'protocol', str(protocol)], frozen_source, closure)
    phases.append(receipt)
    runtime = v.protocol(protocol)
    v.adapter_runtime(accepted, runtime)
    ledger = folder / 'ledger.json'
    receipt, log = invoke(folder, 'prepare', [dotnet, str(HOST), 'prepare', str(IMAGE), str(accepted), str(ledger), args.scope], frozen_source, closure + [accepted])
    phases.append(receipt)
    assert f'Prepared exact {v.COUNTS[args.scope]} typed rows' in log and runtime in log
    original = v.ledger(ledger, accepted, args.scope, IMAGE)
    for poison in ['stale-image', 'duplicate-id', 'missing-row', 'argument-drift']:
        value = copy.deepcopy(original)
        if poison == 'stale-image': value['TestImageSha256'] = '0' * 64
        elif poison == 'duplicate-id': value['Rows'][1]['XunitId'] = value['Rows'][0]['XunitId']
        elif poison == 'missing-row': value['Rows'].pop()
        else: value['Rows'][0]['Arguments'][0]['Text'] += '_changed'
        output = folder / (poison + '.json')
        bad_ledger = output.with_suffix('.ledger.json')
        write(bad_ledger, value)
        receipt, log = invoke(folder, poison, [dotnet, str(HOST), 'serial', str(IMAGE), str(accepted), str(output), args.scope],
                              frozen_source, closure + [accepted, bad_ledger], expected_exit=1)
        phases.append(receipt)
        expected = 'case IDs are incomplete' if poison == 'duplicate-id' else 'persisted typed ledger is stale'
        assert 'InvalidOperationException' in log and expected in log
        assert not output.exists() and not Path(str(output) + '.journal.jsonl').exists()
    output = folder / 'serial.json'
    run_ledger = output.with_suffix('.ledger.json')
    shutil.copyfile(ledger, run_ledger)
    receipt, _ = invoke(folder, 'serial', [dotnet, str(HOST), 'serial', str(IMAGE), str(accepted), str(output), args.scope],
                        frozen_source, closure + [accepted, run_ledger])
    phases.append(receipt)
    v.result(output, run_ledger, args.scope, runtime)
    write(folder / 'summary.json', {'status': 'PassedFocusedPrototype', 'scope': args.scope, 'cases': v.COUNTS[args.scope],
          'runtime': runtime, 'source_inputs': str(folder / 'source-inputs.json'),
          'source_inputs_sha256': v.sha(folder / 'source-inputs.json'),
          'protocol_states': ['Failed', 'Failed', 'Error', 'Passed'],
          'malformed_ledgers_rejected_before_bodies': 4, 'phases': phases,
          'limits': ['Restricted synchronous theory shapes only; xUnit assertions and original bodies unchanged.',
                     'Fresh xUnit TRX supplies row identity/order, not execution-start order.',
                     'No performance or general framework compatibility claim.']})
    print('Passed: ' + str(folder / 'summary.json'), flush=True)


if __name__ == '__main__':
    try:
        main()
    except Exception:
        import traceback
        traceback.print_exc()
        sys.exit(1)
