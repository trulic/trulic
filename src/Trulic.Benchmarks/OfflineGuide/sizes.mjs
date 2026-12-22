import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { SAXParser } from 'parse5-sax-parser';

const groups = new Map([
  ['listing', 'listings'], ['examples', 'examples'], ['checked', 'examples'],
  ...['proofs', 'coverage', 'catches', 'matrix', 'callers', 'evidence', 'evidence-summary', 'shown-by']
    .map(c => [c, 'evidence']),
]);
const reports = new Set(['trust-report', 'unresolved-comparisons', 'extern-justifications', 'obligation-map']);
const search = new Set(['data-name', 'data-reqs', 'data-tags', 'data-trust', 'data-missing', 'data-capabilities',
  'data-command', 'data-passage', 'data-verdict', 'data-input', 'data-result']);

export function sizes(path) {
  const html = readFileSync(path, 'utf8');
  const bytes = { listings: 0, examples: 0, evidence: 0, search: 0, scripts: 0, other: 0 };
  const stack = [];
  let last = 0;
  let section = 'other';
  function count(to) {
    assert.ok(to >= last);
    bytes[section] += Buffer.byteLength(html.slice(last, to));
    last = to;
  }

  // Parser offsets refer to the original string. Serializing the DOM would change the bytes.
  const parser = new SAXParser({ sourceCodeLocationInfo: true });
  parser.on('startTag', ({ tagName, attrs, sourceCodeLocation: loc }) => {
    const classes = attrs.find(a => a.name === 'class')?.value.split(/\s+/) ?? [];
    const id = attrs.find(a => a.name === 'id')?.value;
    const key = tagName === 'script' ? 'scripts'
      : reports.has(id) ? 'evidence' : classes.map(c => groups.get(c)).find(Boolean);
    if (key || stack.at(-1)?.name === tagName) {
      count(loc.startOffset);
      stack.push({ name: tagName, section });
      if (key) section = key;
    }
    for (const attr of attrs) {
      if (!search.has(attr.name)) continue;
      const field = loc.attrs[attr.name];
      count(field.startOffset);
      bytes.search += Buffer.byteLength(html.slice(field.startOffset, field.endOffset));
      last = field.endOffset;
    }
  });
  parser.on('endTag', ({ tagName, sourceCodeLocation: loc }) => {
    if (stack.at(-1)?.name !== tagName) return;
    count(loc.endOffset);
    section = stack.pop().section;
  });
  parser.end(html);
  count(html.length);
  assert.equal(stack.length, 0);
  const total = Buffer.byteLength(html);
  assert.equal(Object.values(bytes).reduce((a, b) => a + b), total);
  return { total, ...bytes };
}
