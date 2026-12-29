// Inspect ONLY the most recent host run. Never combine cases from different launches.
import {mkdirSync,readFileSync,writeFileSync,existsSync} from 'node:fs'
import {join} from 'node:path'
import {homedir} from 'node:os'
import {createHash} from 'node:crypto'
import assert from 'node:assert/strict'

const projectRoot=new URL('../../',import.meta.url)
const pid = Number(process.argv[2])
assert.ok(Number.isSafeInteger(pid) && pid > 0, 'usage: node windows/bench/verify-host.mjs <Skydive PID>')
const root = join(homedir(),'.dsh','plugins','dsh-skydive')
const slot = readFileSync(join(root,'index.js'),'utf8').match(/\.\/(native-[ab])\/Skydive\.exe/)?.[1]
assert.ok(slot, 'missing Windows entry point')
const assets = join(root,slot)
const digest = p => createHash('sha256').update(readFileSync(p)).digest('hex')
for(const file of ['Skydive.exe','Bar.xaml']) assert.equal(digest(join(assets,file)),digest(new URL(file,projectRoot)),file)
for(const file of ['package.json','client.js','cordis.patch.yml']) assert.equal(digest(join(root,file)),digest(new URL(file,projectRoot)),file)
const localEntry=readFileSync(new URL('index.js',projectRoot),'utf8').replaceAll('./Skydive.exe','./'+slot+'/Skydive.exe')
assert.equal(readFileSync(join(root,'index.js'),'utf8'),localEntry.replace(/^\uFEFF/,''),'installed entry')
const project=readFileSync(join(assets,'speech-root.txt'),'utf8').trim()
const log = readFileSync(join(project,'test-output',slot,'diagnostic.log'),'utf8').trim().split(/\r?\n/)
const start = log.findLastIndex(line => / BEGIN \d+$/.test(line))
assert.ok(start >= 0 && log[start].endsWith(' BEGIN '+pid), 'latest run is for a different process')
const lines = log.slice(start)
if(!lines.at(-1).endsWith(' END')) {
  console.log('No END marker yet. Check host process before interpreting this run.')
  process.exit(2)
}
const index = label => lines.findIndex(line => line.includes(label))
const results = {}
const suite=process.argv[3]??'release'
assert.ok(['release','unfixed','note','release-note','marks','handoff','keys-chain','revision-chain','reference-chain','number-chain','focus-chain','grip-chain'].includes(suite))
const note=['note changed selection blocked','note dispatched=True destination exact=True','note source exact','note cancel verified','note unsaved alias verified','note append verified mouse clipboard disk unchanged','note undo restored']
if(suite==='note'||suite==='release-note'||suite==='handoff'){
  const key=suite==='release-note'?'notefocus':suite
  const begin=index('case start '+key)
  const end=index('case finished '+key)
  if(key==='notefocus')note.splice(4,0,'note unsaved foreground verified')
  if(key==='handoff')note.splice(4,0,'note handoff paused after one write','note handoff observed real foreground','note unsaved foreground verified')
  let at=begin
  results[key]=begin>=0 && end>begin && lines.slice(begin,end).some(line=>/classic Notepad ready [1-9]\d*$/.test(line)) &&
    note.every(label=>(at=lines.findIndex((line,i)=>i>at&&i<end&&line.endsWith(label)))>=0)
  if(suite==='note'||suite==='handoff'){
    console.log({pid,slot,suite,results})
    process.exit(results[key]&&!lines.some(l=>l.includes(' error '))?0:1)
  }
}
for(const [name,checks] of Object.entries({
  focus:['wrong foreground blocked','manual switch held','voice resume once','expiry and stop cleared'],
  grip:['grip hit feedback cancel edge restore dock mouse unchanged','pointer retarget cancel restart badge reduced mouse unchanged'],
  reference:['ordinal old preview cancelled new preview third zero clicks','ordinal confirmed third once','pronoun and relative previews verified','identical second window rejected stale pronoun both counts unchanged'],
  revision:['slow final queued during tab','revision discarded queue while tab blocked','late result ignored one tab zero scroll zero help'],
  keys:['keys exclusive binding verified','keys collision retained original and showed warning','keys replacement reopened stale ignored','keys disabled open retained stop','keys restored saved preference'],
  slow:['slow final queued during tab','slow action stopped ms=','late result ignored one tab zero scroll zero help'],
  midstop:['speech stop visible after tab','speech stop one tab zero scroll zero help mouse unchanged'],
  scroll:['scroll sample moved before final=True','scroll early 打开设置/向下滚动','scroll exact counts mouse unchanged','scroll two early once mouse unchanged'],
  interrupt:['queued text preempted by stop','button stale ignored','concurrent pause=True','voice stale ignored','inline controls verified','next phrase once=True','revision tab once=True original zero=True focus unchanged=True'],
  marks:['dock edges expansion reopen avoidance mouse unchanged','three labels rendered','invalid ordinal blocked','reordered tab blocked','second tab once mouse unchanged','same target repeated without switching','spoken last tab verified','next beyond last blocked','spoken previous verified mouse unchanged','stale repeat blocked','expired group blocked','switch on confirmed repeat ignored','switch changed during preview no reversal','switch off verified four changes mouse unchanged','spoken switch waiting for approval','spoken correction kept switch without write','spoken stop cleared switch no write mouse unchanged','deliberate flight interrupted no write','three speeds verified mouse unchanged'],
  drag:['drag stale blocked','drag released mouse unchanged=True','drag arrived mouse unchanged=True'],
  layout:['layout cancel verified','layout stale blocked','layout halves verified','layout restored mouse=True'],
  selection:['selection cancel verified','selection mutation blocked','selection source changed blocked','selection verified mouse=True clipboard=True','batch duplicate rejected','batch handoff foreground observed','batch focus handoff no write','batch paused during write once next untouched','batch resume and cancel verified','batch original foreground verified','batch later mutation blocked','batch three windows two writes one tab verified'],
  drop:['cancel verified','content verified mouse unchanged=True','cancel verified','mutation blocked','local route preview verified','child batch content verified mouse unchanged=True']
})){
  if(suite==='unfixed')continue
  if((suite==='focus-chain')!==(name==='focus'))continue
  if((suite==='grip-chain')!==(name==='grip'))continue
  if((suite==='reference-chain'||suite==='number-chain')!==(name==='reference'))continue
  if(suite==='number-chain'){
    checks.splice(2,0,'audio number start 再点它','audio number preview 3 automatic=False held=','audio number start 切换到上一个','audio number preview 2 automatic=False held=')
    checks.unshift('audio number start 点第二个','audio number preview 2 automatic=False held=False','audio number start 点第二个不对第三个','audio number preview 3 automatic=True held=True')
  }
  if(suite==='revision-chain'){
    if(!['revision','interrupt'].includes(name))continue
    if(name==='interrupt'){
      checks.splice(1,0,'early revision preempted old final replacement once')
      checks.unshift('decoder held single transient ignored','cancel dropped queued capture')
    }
  }else if(name==='revision')continue
  if((suite==='keys-chain')!==(name==='keys'))continue
  if(suite==='marks'&&name!=='marks')continue
  const first=index('case start '+name), end=index('case finished '+name)
  let cursor=first
  results[name]=first>=0 && end>first && checks.every(check=>{
    cursor=lines.findIndex((line,i)=>i>cursor && i<end && (check==='concurrent pause=True'
      ? /concurrent pause=True ms=\d+$/.test(line) : (check==='layout halves verified'||check.startsWith('drag ')) ? line.includes(check) : check.endsWith('held=') ? line.includes(check) : check==='slow action stopped ms=' ? /slow action stopped ms=\d+$/.test(line) : line.endsWith(check)))
    return cursor>=0
  })
}
if(suite==='marks'){
  console.log({pid,slot,suite,results})
  process.exit(results.marks&&!lines.some(l=>l.includes(' error '))?0:1)
}
const stages=['chain started pinned=False shared=0','chain switch done 切换到蓝色画板 foreground=True pinned=False','chain action done 打开设置','chain final ','chain completed before final=切换到蓝色画板 / 打开设置','chain model request 1 remaining=告诉我当前页面的编号是多少','chain verified=True requests=1'].map(index)
const row=lines[stages.at(-1)]?.match(/row=当前页面编号 (\d{6})\s+进入次数 1 answer=(.+)$/)
results.chain=stages.every((i,n)=>i>=0&&(!n||i>stages[n-1])) && lines.filter(l=>l.includes('chain model request ')).length===1 && !!row && row[2].includes(row[1])
const summary={pid,slot,results,foreground:stages[1]>=0,modelCode:row?.[1],pauseMs:lines[index('concurrent pause=True')]?.match(/ms=(\d+)/)?.[1],
  peakQueueMs:lines[index('chain peak audio queue ms=')]?.match(/ms=(\d+)/)?.[1]}
console.log(summary)
if(lines.some(l=>l.includes(' error '))||Object.values(results).some(ok=>!ok))process.exitCode=1
if(process.argv.includes('--archive')){
  const version=JSON.parse(readFileSync(join(root,'package.json'),'utf8').replace(/^\uFEFF/,'')).version
  assert.match(version,/^\d+\.\d+\.\d+$/)
  mkdirSync(new URL('test-output/host/',projectRoot),{recursive:true})
  const base='test-output/host/host-'+version.replaceAll('.','')+'-'+pid
  const save=(suffix,data)=>{
    const url=new URL(base+suffix,projectRoot)
    if(existsSync(url))assert.equal(readFileSync(url,'utf8'),data,'refusing to replace different evidence')
    else writeFileSync(url,data,{flag:'wx'})
    return digest(url)
  }
  const logSha256=save('.log',lines.join('\n')+'\n')
  const files=Object.fromEntries(['Skydive.exe','Bar.xaml','index.js','package.json','client.js','cordis.patch.yml'].map((name,i)=>[name,digest(join(i<2?assets:root,name))]))
  save('.json',JSON.stringify({version,suite,...summary,passed:!process.exitCode,logSha256,files},null,2)+'\n')
  console.log('Saved',base)
}
