// Run only the local, non-activating UI Automation peers. Never start DSH.
import {spawn} from 'node:child_process'
import {once} from 'node:events'
import {createHash} from 'node:crypto'
import {readFileSync, mkdirSync, writeFileSync} from 'node:fs'
import {fileURLToPath} from 'node:url'
import {homedir} from 'node:os'
import {join} from 'node:path'
import assert from 'node:assert/strict'

const projectRoot=new URL('../../',import.meta.url)
const local=fileURLToPath(new URL('Skydive.exe',projectRoot))
let exe=local
if(process.argv.includes('--installed')){
  const root=join(homedir(),'.dsh','plugins','dsh-skydive')
  const slot=readFileSync(join(root,'index.js'),'utf8').match(/\.\/(native-[ab])\/Skydive\.exe/)?.[1]
  assert.ok(slot,'installed entry missing')
  exe=join(root,slot,'Skydive.exe')
  assert.ok(readFileSync(local).equals(readFileSync(exe)),'installed binary differs')
  assert.ok(readFileSync(join(root,slot,'Bar.xaml')).equals(readFileSync(new URL('Bar.xaml',projectRoot))))
  console.log('installed',slot)
}
const digest=()=>createHash('sha256').update(readFileSync(exe)).digest('hex')
const sha=digest()
const dir=new URL('test-output/',projectRoot)
mkdirSync(dir,{recursive:true})
const start=Date.now()
const audio=process.argv.includes('--audio')
const child=spawn(exe,[audio?'--hidden-pair-audio':'--hidden-pair'],{windowsHide:true,timeout:180000,stdio:['ignore','pipe','pipe']})
let log=exe===local?'':'installed '+exe.split(/[\\/]/).at(-2)+'\n'
for(const stream of [child.stdout,child.stderr]){
  stream.setEncoding('utf8')
  stream.on('data',text=>{log+=text;process.stdout.write(text)})
}
const [code,signal]=await once(child,'close')
const path=new URL('pair-'+start+'-'+child.pid+'.log',dir)
writeFileSync(path,log+'\nexit='+code+' signal='+signal+' ms='+(Date.now()-start)+'\nsha256='+sha+'\n',{flag:'wx'})
console.log(fileURLToPath(path))
assert.equal(code,0)
assert.ok(log.includes('PASS window correction, incomplete, rescoring, reset, stop and cancel'))
assert.ok(log.includes('combined route 切换到编辑器然后打开设置'))
if(audio)assert.deepEqual([...log.matchAll(/^heard (\S+) => .+$/gm)].map(m=>m[1]),['第二个窗口','第一个窗口，不对，第二个窗口','第二个窗口然后打开设置','打开设置','再点它','下一个'])
assert.equal(digest(),sha)
const match=log.match(/source=(\d+) destination=(\d+)/)
assert.ok(match&&match[1]!==match[2])
for(const id of match.slice(1))assert.ok(log.includes('ready '+id+' ms='))
const first=log.match(/first 1 当前页面编号 (\d{6}) +进入次数 1 rect=/)
assert.ok(first)
assert.ok(log.includes('destination 1 当前页面编号 '+first[1]+'   进入次数 1'))
assert.ok(log.includes('PASS repeat reference retained, horizontal translation rejected'))
assert.ok(log.includes('next 2 帮助次数 1 设置次数 1'))
assert.ok(log.includes('PASS hidden pair, source unchanged, cancel held, target once'))
