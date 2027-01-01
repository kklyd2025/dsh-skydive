import fs from 'node:fs'
import assert from 'node:assert/strict'
const tag=process.argv[2]
assert.match(tag,/^rc\d+$/)
const rows=fs.readFileSync('test-output/'+tag+'-live-stages.log','utf8').trim().split(/\r?\n/).map(line=>{
 const [time,owner,event]=line.split(' ')
 return {time,owner,event}
}).sort((a,b)=>a.time.localeCompare(b.time))
const steps=['send-accessible','submit-accepted','read-intent-query','window-tab-bound','results-ready','read-proposal-openLink','sources-approved','original-tab-requested','effect-dispatched','effect-bound','original-bound-review','read-source-draft','read-source-judge','read-verified','original-answer-delivered']
const starts=rows.flatMap(({event},i)=>event==='send-accessible'?[i]:[])
let passes=0
for(const [n,k] of starts.entries()){
 const events=rows.slice(k,starts[n+1]).map(r=>r.event)
 let i=0
 for(const event of events)if(event===steps[i])i++
 const duplicate=events.filter(e=>e==='submit-accepted').length!==1||events.filter(e=>e==='original-tab-requested').length>1
 const stale=events.slice(events.indexOf('effect-bound')+1).some(x=>['results-settling','effect-unconfirmed','read-replan','original-proof-failed'].includes(x))
 const passed=i===steps.length&&!duplicate&&!stale
 console.log(rows[k].time,passed?'PASS':'NOT PROVEN',i+'/'+steps.length,'first missing',steps[i]??'-','end',events.at(-1))
 if(passed)passes++
}
if(!passes)process.exitCode=1
