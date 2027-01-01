import {readFileSync} from 'node:fs'
for(const tag of process.argv.slice(2)){
 if(!/^rc\d+$/.test(tag))throw Error('version tag required')
 const lines=readFileSync('test-output/'+tag+'-live-stages.log','utf8').trim().split(/\r?\n/)
 const rows=lines.map(line=>{
   const [time,owner,event]=line.split(' ')
   return {time,t:Date.parse('2000-01-01T'+time+'Z'),owner,event}
 }).sort((a,b)=>a.t-b.t)
 let start
 for(const row of rows){
   if(row.event==='send-accessible')start=row
   if(row.event!=='task-ended'||!start)continue
   const group=rows.filter(r=>r.t>=start.t&&r.t<=row.t)
   const calls=group.flatMap(({event,t})=>{
     const match=/^(?:read|plan)-ms-\d+-\d+-\d+-(\d+)$/.exec(event)
     return match?[[Math.max(start.t,t-Number(match[1])),t]]:[]
   }).sort(([a],[b])=>a-b)
   let end=start.t,model=0
   for(const [a,b] of calls){ model+=Math.max(0,b-Math.max(end,a));end=Math.max(end,b) }
   const total=row.t-start.t
   const complete=group.filter(x=>/^(plan|read)-call-/.test(x.event)).length===calls.length
   console.log(tag,start.time,'elapsed',total,'calls',calls.length,'model',model,'other',complete?total-model:'incomplete')
   start=null
 }
}
