import fs from 'node:fs'
const reports=[]
const tags=process.argv.slice(2)
if(!tags.length)tags.push('rc89','rc90','rc91','rc92')
if(tags.some(tag=>!/^rc\d+$/.test(tag)))throw Error('expected release tag')
for(const tag of tags){
 const file=tag==='rc89'?'latency':'series'
 const lines=fs.readFileSync('test-output/agent-desktop-'+file+'-'+tag+'-live01.log','utf8').trim().split(/\r?\n/)
 for(const line of lines){
   const pair=line.match(/^TEST (\w+) agent (\w+) (\d+) (\d+)$/)
   const pass=line.match(/^(?:PASS|FAIL) (\d+) (\w+) (\d+)$/)
   if(!pair&&!pass)continue
   const [,id,state]=pair??pass
   const elapsed=+(pair?.[4]??pass[3])
   const prefix=pair?'CALL '+id+' agent ':'TIMING '+id+' '
   const spans=lines.filter(l=>l.startsWith(prefix)).map(l=>{
     const [n,stage,first,text,total,offset]=l.slice(prefix.length).split(' ')
     return {n:+n,stage,start:+offset,end:+offset + +total}
   }).sort((a,b)=>a.start-b.start)
   if(!spans.length||spans.some(s=>!Number.isFinite(s.end)))throw Error(id)
   let end=0,union=0
   for(const s of spans){
     union+=Math.max(0,Math.min(elapsed,s.end)-Math.max(end,s.start))
     end=Math.max(end,s.end)
   }
   reports.push({tag,group:pair?'pair':'main',id,state,elapsed,modelMs:union,localMs:elapsed-union,calls:spans.length,retries:spans.filter(s=>s.stage.startsWith('retry-')).length})
 }
}
const csv=[Object.keys(reports[0]).join(','),...reports.map(x=>Object.values(x).join(','))]
fs.writeFileSync('test-output/'+tags.at(-1)+'-exclusive.csv',csv.join('\n')+'\n')
for(const tag of new Set(reports.map(x=>x.tag))){
 for(const group of ['pair','main']){
   const a=reports.filter(r=>r.group===group&&r.tag===tag)
   if(!a.length)continue
   const sum=k=>a.reduce((t,r)=>t+r[k],0)
   const ms=a.map(r=>r.localMs)
   console.log(tag,group,'n',a.length,'localMs',sum('localMs'),'range',Math.min(...ms),Math.max(...ms),'calls',sum('calls'),'retries',sum('retries'))
   if(group==='pair')console.log(a.map(r=>r.id+' '+r.localMs).join(', '))
 }
}
