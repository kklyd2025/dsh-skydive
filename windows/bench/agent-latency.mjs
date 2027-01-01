import {readFileSync} from 'node:fs'
import assert from 'node:assert/strict'
const [current,baseline]=process.argv.slice(2)
function load(id){
  assert.match(id,/^rc\d+-live\d+$/)
  const rows=new Map(),lines=readFileSync('test-output/agent-desktop-cycle-'+id+'.log','utf8').trim().split(/\r?\n/)
  for(const line of lines){
    const [key,num,a,b,c,d,e,f]=line.split(' ')
    if(key==='BEGIN')rows.set(num,{id:num,calls:1,parts:[]})
    if(key==='CALLS')rows.get(num).calls=Number(a)
    if(key==='TIMING')rows.get(num).parts.push({phase:b,first:+c,text:+d,ms:+e,offset:f===undefined?null:+f})
    if(key==='PASS')Object.assign(rows.get(num),{action:a,ms:+b})
  }
  assert.equal(lines.at(-1),'DONE')
  assert.ok(lines.includes('RESULT '+rows.size+'/'+rows.size))
  return rows
}
const live=load(current),old=load(baseline)
const sum=(arr,f)=>arr.reduce((n,p)=>n+f(p),0)
const cases=[...live.values()].sort((a,b)=>b.ms-a.ms)
for(const row of cases){
  assert.equal(row.parts.length,row.calls)
  const prev=old.get(row.id)
  console.log(row.id,prev.action+'->'+row.action,'ms',prev.ms,row.ms,'calls',prev.calls,row.calls,
    'phase:firstEvent/firstText/elapsed@start',row.parts.map(p=>p.phase+':'+[p.first,p.text,p.ms].join('/')+'@'+(p.offset??'?')).join(' '))
}
const parts=cases.flatMap(r=>r.parts)
const complete=parts.filter(p=>p.first>=0&&p.text>=p.first&&p.ms>=p.text)
console.log('calls',parts.length,'streamMs',sum(parts,p=>p.ms),'caseMs',sum(cases,r=>r.ms),
 'fullMeasurements',complete.length,'toEventMs',sum(complete,p=>p.first),'eventToTextMs',sum(complete,p=>p.text-p.first),'textToEndMs',sum(complete,p=>p.ms-p.text))
if(parts.every(p=>p.offset!==null)){
  let overlap=0,windows=0
  for(const row of cases){
    let end=0,repeated=0
    for(const part of [...row.parts].sort((a,b)=>a.offset-b.offset)){
      repeated+=Math.max(0,Math.min(part.ms,end-part.offset))
      end=Math.max(end,part.offset+part.ms)
    }
    if(repeated>2){
      windows++
      overlap+=repeated
      console.log('overlapMs',row.id,repeated)
    }
  }
  console.log('overlappingCases',windows,'overlapMs',overlap)
}
