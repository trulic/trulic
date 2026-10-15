import hashlib
import json
from pathlib import Path
import xml.etree.ElementTree as ET

NS = {'t': 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}
COUNTS = {'local': 756, 'cheap': 1515}
CLASS = 'Trulic.Compiler.Tests.E2E.IntrinsicReceiverGridTests'
PREFIXES = {'local': CLASS + '+LocalBody.AnAliasIntrinsic_RunsLikeItsBase',
            'cheap': CLASS + '.AMemberTheReceiverDoesNotCarry_IsRefusedOnce'}


def sha(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def load(path):
    return json.loads(Path(path).read_text(encoding='utf-8-sig'))


def trx(path, scope):
    document = ET.parse(path)
    rows = document.findall('./t:Results/t:UnitTestResult', NS)
    count = COUNTS[scope]
    summary = document.find('./t:ResultSummary', NS)
    assert summary is not None and summary.get('outcome') == 'Completed'
    counters = summary.find('t:Counters', NS).attrib
    assert all(name in counters for name in ['total', 'executed', 'passed'])
    assert len(rows) == int(counters['total']) == int(counters['executed']) == int(counters['passed']) == count
    assert all(int(value) == 0 for name, value in counters.items() if name not in ['total', 'executed', 'passed'])
    assert all(row.get('outcome') == 'Passed' and row.get('testName', '').startswith(PREFIXES[scope] + '(') for row in rows)
    assert len({row.attrib['testId'] for row in rows}) == len({row.attrib['executionId'] for row in rows}) == count
    assert len({row.attrib['testName'] for row in rows}) == count
    definitions = document.findall('./t:TestDefinitions/t:UnitTest', NS)
    by_id = {row.attrib['id']: row for row in definitions}
    entries = document.findall('./t:TestEntries/t:TestEntry', NS)
    assert len(definitions) == len(by_id) == len(entries) == count
    assert set(by_id) == {row.attrib['testId'] for row in rows}
    assert {(row.attrib['testId'], row.attrib['executionId']) for row in entries} == {
        (row.attrib['testId'], row.attrib['executionId']) for row in rows}
    for row in rows:
        definition = by_id[row.attrib['testId']]
        assert definition.attrib['name'] == row.attrib['testName']
        assert definition.find('t:Execution', NS).attrib['id'] == row.attrib['executionId']
        method = definition.find('t:TestMethod', NS)
        assert method is not None and method.attrib['className'] == PREFIXES[scope].rsplit('.', 1)[0]
        assert method.attrib['name'].startswith(PREFIXES[scope].rsplit('.', 1)[1])
    return [row.attrib for row in rows]


def arguments(name, scope):
    tail = name[len(PREFIXES[scope]) + 1:-1]
    result, parameters = [], []
    while tail:
        parameter, remainder = tail.split(': ', 1)
        value, end = json.JSONDecoder().raw_decode(remainder)
        assert isinstance(value, str) or type(value) is int
        parameters.append(parameter)
        result.append({'Type': 'Int32' if type(value) is int else 'String',
                       'Text': value if isinstance(value, str) else None,
                       'Integer': value if type(value) is int else None})
        tail = remainder[end:]
        if tail:
            assert tail.startswith(', ')
            tail = tail[2:]
    expected = ['kind', 'member', 'application', 'depth', 'root', 'argumentDepth', 'route', 'emissionContext'] if scope == 'local' else ['kind', 'member', 'spelling']
    assert parameters == expected
    return result


def ledger(path, accepted_trx, scope, image):
    value = load(path)
    expected = trx(accepted_trx, scope)
    assert value['Scope'] == scope and len(value['Rows']) == COUNTS[scope]
    assert [row['Ordinal'] for row in value['Rows']] == list(range(COUNTS[scope]))
    assert len({row['XunitId'] for row in value['Rows']}) == COUNTS[scope]
    assert all(row['XunitId'] for row in value['Rows'])
    for row, oracle in zip(value['Rows'], expected):
        assert (row['Id'], row['Name'], row['ExpectedOutcome']) == (oracle['testId'], oracle['testName'], 'Passed')
        assert row['Arguments'] == arguments(oracle['testName'], scope)
    assert value['TestImageSha256'].lower() == sha(image / 'Trulic.Compiler.Tests.E2E.dll')
    assert value['AcceptedTrxSha256'].lower() == sha(accepted_trx)
    required = {'Trulic.Compiler.Tests.E2E', 'Trulic.Compiler', 'Trulic.Runtime', 'Microsoft.CodeAnalysis',
                'Microsoft.CodeAnalysis.CSharp', 'xunit.assert', 'xunit.core', 'xunit.abstractions', 'xunit.execution.dotnet'}
    assert set(value['Images']) == required
    assert all(checksum.lower() == sha(image / (name + '.dll')) for name, checksum in value['Images'].items())
    return value


def protocol(path):
    value = load(path)
    assert value['Complete'] and value['Runtime'].startswith('.NET 10.')
    assert [row['State'] for row in value['Outcomes']] == ['Failed', 'Failed', 'Error', 'Passed']
    assert all(row['Error'] for row in value['Outcomes'][:3]) and value['Outcomes'][3]['Error'] is None
    assert 'TargetInvocationException' not in value['Outcomes'][1]['Error']
    return value['Runtime']


def adapter_runtime(path, runtime):
    document = ET.parse(path)
    output = '\n'.join(node.text or '' for node in document.findall('.//t:StdOut', NS))
    assert 'xUnit.net VSTest Adapter v2.8.2+699d445a1a (64-bit ' + runtime + ')' in output


def result(path, ledger_path, scope, runtime):
    value, expected = load(path), load(ledger_path)
    count = COUNTS[scope]
    assert value['Scope'] == scope and value['Mode'] == 'serial' and value['WorkerDegree'] == 1
    assert value['Complete'] and value['Runtime'] == runtime
    assert value['OriginalTestImageSha256'] == expected['TestImageSha256']
    assert value['LedgerSha256'].lower() == sha(ledger_path)
    assert value['Outcomes'] == {'Passed': count, 'Failed': 0, 'Error': 0, 'NotExecuted': 0}
    assert len(value['Rows']) == count
    for row, oracle in zip(value['Rows'], expected['Rows']):
        assert all(row[key] == oracle[key] for key in ['Ordinal', 'Id', 'XunitId', 'Name', 'Arguments'])
        assert row['Outcome'] == 'Passed' and row['Error'] is None
    journal = [json.loads(line) for line in Path(str(path) + '.journal.jsonl').read_text(encoding='utf-8-sig').splitlines()]
    assert len(journal) == 2 * count
    starts = [row for row in journal if row.get('State') == 'Started']
    ends = [row for row in journal if 'Outcome' in row]
    assert sorted(row['Ordinal'] for row in starts) == sorted(row['Ordinal'] for row in ends) == list(range(count))
    assert all(row['Outcome'] == 'Passed' and row['Error'] is None for row in ends)
    assert all(row['Id'] == expected['Rows'][row['Ordinal']]['Id'] for row in journal)
    assert sorted(ends, key=lambda row: row['Ordinal']) == value['Rows']
    return value
