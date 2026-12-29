import { spawnSync } from 'node:child_process'
import { existsSync, writeFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { join } from 'node:path'

// Run after references.ps1. Only use the test build and non-activating peers.
const root = fileURLToPath(new URL('../../', import.meta.url))
const cwd = join(root, '.scratch', 'reference-check')
if (!existsSync(join(cwd, 'ReferenceReplay.cs')) ||
    ['voice-on-demand', 'speech-root.txt'].some(name => existsSync(join(cwd, name))))
  throw Error('Expected the isolated references.ps1 build')
const tests = [
  ['--hidden-pair', 'PASS hidden pair, source unchanged, cancel held, target once'],
  ['--hidden-transfer', 'PASS three hidden processes, two verified writes, one tab']
]
const selected = process.argv.slice(2)
if (selected.length > 1 || selected.length && !tests.some(([arg]) => arg === selected[0]))
  throw Error('Expected --hidden-pair or --hidden-transfer')
const log = join(root, 'test-output', 'hidden-routing-' + Date.now() + '.log')
console.log(log)
for (const [arg, final] of tests) {
  if (selected.length && selected[0] !== arg) continue
  const result = spawnSync(join(cwd, 'Skydive.exe'), [arg], {
    cwd, windowsHide: true, timeout: 115000, encoding: 'utf8',
    env: { ...process.env, TEMP: cwd, TMP: cwd, TMPDIR: cwd }
  })
  const output = (result.stdout ?? '') + (result.stderr ?? '')
  writeFileSync(log, arg + '\n' + output + '\n', { flag: 'a' })
  if (result.error) throw result.error
  if (result.status !== 0 || !output.includes(final)) throw Error(output || 'Incomplete ' + arg + ' exit ' + result.status)
  console.log(final)
}
