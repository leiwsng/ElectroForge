import { readFileSync, readdirSync, existsSync } from 'node:fs';
import { resolve, dirname, join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createHash } from 'node:crypto';
import assert from 'node:assert/strict';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const lock = JSON.parse(readFileSync(join(root, 'skills/skills-lock.json'), 'utf8'));
const directories = readdirSync(join(root, 'skills'), { withFileTypes: true }).filter(x => x.isDirectory());
const names = new Set();
for (const directory of directories) {
  const path = join(root, 'skills', directory.name, 'SKILL.md');
  const content = readFileSync(path, 'utf8').replace(/\r\n/g, '\n');
  const header = /^---\nname: ([a-z0-9-]+)\ndescription: (.+)\n---\n/.exec(content);
  assert.ok(header, 'Invalid supported frontmatter: ' + path);
  assert.equal(header[1], directory.name);
  assert.ok(header[1].length < 64 && !names.has(header[1]));
  assert.ok(!content.includes('[TODO') && content.split('\n').length <= 500);
  assert.ok(header[2].length > 20);
  names.add(header[1]);
  assert.ok(lock.skills.some(x => x.name === header[1]), 'Unregistered skill');
}
assert.equal(names.size, lock.skills.length);
for (const skill of lock.skills) {
  for (const file of skill.files) {
    const path = resolve(root, file.path);
    assert.ok(relative(root, path).startsWith('skills' + (process.platform === 'win32' ? '\\' : '/')), 'Path outside skills');
    const bytes = readFileSync(path);
    assert.equal(createHash('sha256').update(bytes).digest('hex'), file.sha256, 'Integrity mismatch: ' + file.path);
    if (file.upstreamGitBlob) {
      assert.equal(createHash('sha1').update(Buffer.from('blob ' + bytes.length + '\0')).update(bytes).digest('hex'),
        file.upstreamGitBlob, 'Upstream blob mismatch: ' + file.path);
    }
  }
}
const agents = readFileSync(join(root, 'AGENTS.md'), 'utf8');
for (const name of names) assert.ok(agents.includes('skills/' + name + '/SKILL.md'), 'Missing router entry: ' + name);
for (const path of ['GEMINI.md', 'docs/agents/USAGE.zh-CN.md', 'docs/agents/DESKTOP_QA.md', 'scripts/agent/doctor.ps1', 'scripts/agent/verify.ps1']) {
  assert.ok(existsSync(join(root, path)), 'Missing support file: ' + path);
}
console.log('PASS: ' + names.size + ' skills; frontmatter, routing, support paths and locked file hashes verified.');
