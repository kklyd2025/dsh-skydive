import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
const id=process.argv[2]
assert.match(id,/^rc\d+-live\d+$/)
const lines=readFileSync('test-output/agent-desktop-series-'+id+'.log','utf8').trim().split(/\r?\n/)
assert.deepEqual(lines.filter(x=>/^(?:START |END |DONE)/.test(x)),['START latency','END latency','START cycle','END cycle','START input','DONE'])
assert.equal(lines.at(-1),'DONE')
assert.ok(!lines.some(x=>/\b(?:FAIL|ERROR|CANCEL|timeout|mismatch|unavailable)\b/.test(x)))
const section=name=>lines.slice(lines.indexOf('START '+name)+1,name==='input'?-1:lines.indexOf('END '+name))
const latency=section('latency')
for(const label of ['math','translation','extract','convert','schedule','sort']){
 for(const mode of ['agent','direct']){
   const select=key=>latency.filter(x=>x.startsWith([key,label,mode,''].join(' ')))
   const tests=select('TEST'), calls=select('CALL')
   assert.equal(tests.length,1)
   assert.match(tests[0],/ pass [1-9]\d* \d+$/)
   assert.equal(+tests[0].split(' ')[4],calls.length)
   assert.deepEqual(calls.map(x=>+x.split(' ')[3]).sort((a,b)=>a-b),calls.map((_,i)=>i+1))
   for(const c of calls){
     const [event,text,total,offset]=c.split(' ').slice(5).map(Number)
     assert.ok(0<=event&&event<=text&&text<=total&&offset>=0&&offset+total<=+tests[0].split(' ')[5]+1)
   }
 }
}
const cycle=section('cycle')
const expectOnce=prefix=>assert.equal(cycle.filter(x=>x===prefix||x.startsWith(prefix+' ')).length,1,prefix)
for(let i=0;i<24;i++){expectOnce('BEGIN '+i);expectOnce('PASS '+i)}
expectOnce('RESULT 24/24')
for(const label of ['TOPIC 0','TOPIC 1','LINKS','DOCUMENTS','EFFECT select','EFFECT observe','EFFECT recover','GAP local','GAP schedule','CALENDAR','SCOPE local','SCOPE region','SCOPE schedule','IMAGE'])expectOnce(label+' PASS')
const visible=section('input').filter(l=>l.startsWith('VISIBLE '))
if(visible.length||process.argv.includes('--visible')){
 assert.match(visible.join('\n'),/^VISIBLE PASS native task-only request\nVISIBLE PASS desktop default model answer\nVISIBLE PASS textbox-host-model-reply 0 \d+ms$/)
 console.log('PASS visible isolated WPF submission and reply')
}
assert.match(section('input').filter(l=>!l.startsWith('VISIBLE ')).join('\n'),/^PASS native task-only request\nPASS desktop default model answer\nPASS textbox-host-model-reply 0 \d+ms$/)
console.log('PASS 12 paired measurements, 38 independent case IDs, isolated native textbox roundtrip')
