import assert from 'node:assert/strict'
import { readFileSync, realpathSync, statSync } from 'node:fs'
import { resolve, isAbsolute, relative, sep } from 'node:path'
import { pathToFileURL, fileURLToPath } from 'node:url'
import { createHash } from 'node:crypto'

// Fresh Node resolver only. Never import or run the plugin.
const [, , directory, expectedVersion] = process.argv
assert(directory && expectedVersion, 'Pass plugin directory and expected version')
assert(process.execArgv.includes('--experimental-import-meta-resolve'), 'Enable parent URL resolution')
const root = realpathSync(directory)
const parent = pathToFileURL(resolve(root, 'package.json')).href
function local(path) {
  const file = realpathSync(resolve(root, path))
  const name = relative(root, file)
  assert(name !== '..' && !name.startsWith('..' + sep) && !isAbsolute(name))
  return file
}
function resource(path) {
  const url = import.meta.resolve('dsh-skydive-plus/' + path, parent)
  assert.equal(realpathSync(fileURLToPath(url)), local(path))
  return JSON.parse(readFileSync(local(path), 'utf8'))
}
const pkg = resource('package.json')
assert.equal(pkg.name, 'dsh-skydive-plus')
assert.equal(pkg.version, expectedVersion)
for (const lang of ['en','zh']) {
  const { meta } = resource('locale/' + lang + '.json')
  assert.equal(meta.title, 'Skydive')
  assert(meta.description.trim())
}
assert.equal(pkg.icon, './icon.png')
const icon = local(pkg.icon)
assert(statSync(icon).size <= 256 * 1024)
const bytes = readFileSync(icon)
assert.equal(bytes.subarray(0,8).toString('hex'), '89504e470d0a1a0a')
assert(bytes.equals(readFileSync(new URL('../../icon.png', import.meta.url))))
console.log('PASS fresh metadata', pkg.version, 'en/zh Skydive', bytes.length, 'bytes', createHash('sha256').update(bytes).digest('hex'))
