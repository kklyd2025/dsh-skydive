import {spawn} from 'node:child_process'
import {once} from 'node:events'
import {fileURLToPath} from 'node:url'
import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
const projectRoot=new URL('../../',import.meta.url)
const child=spawn(fileURLToPath(new URL('./Skydive.exe',projectRoot)),['--tray','--motion-check'],{windowsHide:true})
let output=''
child.stdout.setEncoding('utf8').on('data',chunk=>output+=chunk)
child.stderr.pipe(process.stderr)
const timeout=setTimeout(()=>child.kill(),35000)
try {
  const [status]=await once(child,'close')
  console.log(output.trim())
  assert.equal(status,0)
  const result=output.trim().split(/\r?\n/).map(JSON.parse).find(item=>item.motion)
  assert.ok(result?.grip && result.retarget && result.draftSafe && result.intermediate>240 && result.intermediate<392 && result.offset>0)
  assert.ok(result?.reopen && result.immediateStop && result.reduced)
  assert.ok(!readFileSync(new URL('working.png',projectRoot)).equals(readFileSync(new URL('pulse.png',projectRoot))),'static indicator')
} finally {clearTimeout(timeout)}
