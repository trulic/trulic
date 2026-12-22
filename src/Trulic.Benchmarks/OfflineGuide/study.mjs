import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { appendFileSync, copyFileSync, mkdirSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { measure } from './browser.mjs';
import { sizes } from './sizes.mjs';

const [command, directory, binary] = process.argv.slice(2);
const root = resolve(directory);
const modes = ['none', 'embedded'];
const pad = n => String(n).padStart(4, '0');

function sample(modules, rows, rules = modules) {
  assert.equal(rules % modules, 0);
  const id = modules + 'x' + rows + (rules === modules ? '' : '-' + rules);
  return { id, modules, rows, rules, query: 'Allowance' + pad(rules) };
}

const workloads = [
  { id: 'repo', query: 'AllocateStored', modules: 48 },
  ...[1, 16, 128].map(count => sample(count, 8, 128)),
  ...[8, 64, 256, 1024, 2048].map(rows => sample(16, rows)),
  sample(512, 8), sample(1024, 8),
];

function generate(workspace, { modules, rows, rules }) {
  const project = join(workspace, 'rules');
  mkdirSync(workspace);
  mkdirSync(project);
  writeFileSync(join(workspace, 'trulic.json'), JSON.stringify({ projects: ['rules'], docs: { formats: ['html'] } }));
  writeFileSync(join(project, 'trulic.json'), '{}');
  const cases = Array.from({ length: rows }, (_, k) => {
    const n = k - Math.floor(rows / 2);
    return '    (' + n + ') == ' + Math.max(0, n);
  });
  const perModule = rules / modules;
  for (let i = 1; i <= modules; i++) {
    const source = ['module Plans.Region' + pad(i)];
    for (let j = (i - 1) * perModule + 1; j <= i * perModule; j++) {
      source.push('',
        'pure Allowance' + pad(j) + '(balance: Integer): Integer {',
        '  if (balance < 0) { return 0 }',
        '  return balance',
        '',
        '  verify "allowance" {', ...cases, '  }', '}');
    }
    writeFileSync(join(project, pad(i) + '.trulic'), source.join('\n') + '\n');
  }
}

function build(workload) {
  const workspace = join(root, workload.id);
  if (workload.rules) generate(workspace, workload);
  for (const mode of modes) {
    execFileSync(resolve(binary), ['compile', '--docs-source', mode], { cwd: workspace, stdio: 'inherit' });
    copyFileSync(join(workspace, 'docs/generated/index.html'), join(workspace, mode + '.html'));
  }
}

async function compare(workload) {
  const { id, query, modules, rules, rows } = workload;
  const file = mode => join(root, id, mode + '.html');
  for (const mode of modes) {
    const parts = sizes(file(mode));
    assert.equal(parts.listings > 0, mode === 'embedded');
    const { total, listings, examples, evidence, search, scripts, other } = parts;
    const line = [id, mode, total, listings, examples, evidence, search, scripts, other];
    appendFileSync(join(root, 'sizes.csv'), line.join(',') + '\n');
  }
  for (let trial = 1; trial <= 5; trial++) {
    for (const mode of trial % 2 ? modes : modes.toReversed()) {
      const result = await measure(file(mode), query);
      assert.equal(result.modules, modules);
      assert.equal(result.rows, rules ? rules * rows : 1494);
      if (rules) assert.equal(result.rules, rules);
      const { chromium, ready, results, find, rss, heap } = result;
      const line = [id, mode, trial, chromium, modules, result.rows, ready, results, find, rss, heap].join(',');
      appendFileSync(join(root, 'trials.csv'), line + '\n');
      console.log(line);
    }
  }
}

if (command === 'build') {
  for (const workload of workloads) build(workload);
} else if (command === 'measure') {
  writeFileSync(join(root, 'sizes.csv'), 'workload,mode,total,listings,examples,evidence,search,scripts,other\n', { flag: 'wx' });
  writeFileSync(join(root, 'trials.csv'), 'workload,mode,trial,chromium,modules,rows,ready_ms,results_ms,find_ms,rss_bytes,heap_bytes\n', { flag: 'wx' });
  for (const workload of workloads) await compare(workload);
} else {
  throw Error('Use build DIRECTORY CLI or measure DIRECTORY');
}
