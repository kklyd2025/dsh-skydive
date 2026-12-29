// Strictly paired selected fixtures. No claims about app or hardware latency.
import { readFileSync } from 'node:fs'
import { basename } from 'node:path'

const [base,candidate]=process.argv.slice(2)
if(!candidate||base===candidate)throw Error('Pass different baseline and candidate logs')
function read(path){
  const lines=readFileSync(path,'utf8').trim().split(/\r?\n/)
  const end=/^matched=(\d+)\/(\d+) duplicates=0 elapsedMs=(\d+) workerExit=0 workerJoinMs=(\d+)$/.exec(lines.pop())
  if(!end||+end[2]!==lines.length||lines.length<2)throw Error('Incomplete run '+path)
  let previous=0,pid
  const rows=lines.map((line,i)=>{
    const [number,...tokens]=line.split(' ')
    const r=Object.fromEntries(tokens.map(t=>t.split('=')))
    if(!i)pid=r.workerPid
    if(+number!==i||r.selected!=='1'||r.expected!=='打开设置'||r.noise!=='480'||
       !(+r.sourceRound>previous)||+r.sourceRound%12!==11||!(+pid>0)||r.workerPid!==pid||
       r.workerExit!=='-'||!(+r.earlyMs>=0)||!(+r.startedMs>=0)||r.stopConflicts!=='0'||
       !r.trace||r.firstControl!=='-'||!/^(-1|\d+)$/.test(r.finalTailMs))
      throw Error('Unexpected fixture at '+i+' in '+path)
    previous=+r.sourceRound
    const finals=r.trace.split('|').filter(s=>/^(decoder|endpoint|navigation):/.test(s))
    if(r.actual===r.expected&&(finals.length!==1||!/^(\w+):打开设置\/[1-9]\d*\//.test(finals[0])||
      !(+finals[0].split('/')[2]>=.70&&+finals[0].split('/')[2]<=1)||+r.finalTailMs<0))
      throw Error('No matching scored final for '+r.sourceRound)
    r.natural=finals.length===1&&finals[0].startsWith('decoder:')
    // Older paired logs name all forced finals "endpoint". Identify a
    // navigation final only with the 800 ms stable-background marker.
    r.navigation=finals.length===1&&/^(navigation|endpoint):/.test(finals[0])&&
      /(?:^|\|)v\d+\/\d+\/\d+\/800:打开设置\//.test(r.trace)
    return r
  })
  if(rows.filter(r=>r.actual===r.expected).length!==+end[1])throw Error('Invalid total')
  console.log(basename(path),end[1]+'/'+end[2],'loadMs',rows[0].loadMs,'backlog',rows.at(-1).backlogEpoch,
    'delayed',rows.at(-1).delayed,'joinMs',end[4])
  return rows
}
const a=read(base),b=read(candidate)
if(a.length!==b.length||a.some((r,i)=>r.sourceRound!==b[i].sourceRound))throw Error('Unpaired fixtures')
if(!a.every(r=>r.natural)||!b.some(r=>r.navigation))throw Error('Expected natural baseline followed by a navigation trial')
console.log('candidate navigation finals',b.filter(r=>r.navigation).length,'of',b.length)
console.log('source baselineTailMs candidateTailMs deltaMs baselineText candidateText')
for(const [i,r] of a.entries()){
  const other=b[i]
  console.log(r.sourceRound,r.finalTailMs,other.finalTailMs,
    r.actual===r.expected&&other.actual===other.expected?other.finalTailMs-r.finalTailMs:'NA',
    r.actual||'(missing)',other.actual||'(missing)')
}
if([...a,...b].some(r=>r.actual!==r.expected||r.delayed!=='0'||r.backlogEpoch!=='0'))
  throw Error('No latency comparison on incomplete, delayed or backlogged delivery')
const median=v=>{const s=v.slice().sort((x,y)=>x-y);return (s[Math.floor((s.length-1)/2)]+s[Math.floor(s.length/2)])/2}
for(const [label,rows] of [['baseline',a],['candidate',b]]){
  const tails=rows.map(r=>+r.finalTailMs)
  console.log(label,'firstMs',tails[0],'medianMs',median(tails),'maxMs',Math.max(...tails),
    'afterFirstMedianMs',median(tails.slice(1)))
}
console.log('faster pairs',b.filter((r,i)=>+r.finalTailMs<+a[i].finalTailMs).length,'of',b.length)
