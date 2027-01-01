import {readFileSync} from 'node:fs'
import assert from 'node:assert/strict'

function measure(text){
  const turns=[]
  let run
  // Stage files are read in batches. Preserve native event order when
  // timestamps share a millisecond, with the host verdict before delivery.
  const priority=row=>row.includes(' native public-lookup')?0:row.includes(' host ')?1:2
  const rows=text.trim().split(/\r?\n/).sort((a,b)=>a.slice(0,12).localeCompare(b.slice(0,12))||priority(a)-priority(b))
  for(const row of rows){
    const m=/^(\d\d:\d\d:\d\d\.\d{3}) (host|native) ([a-z0-9-]+)$/.exec(row)
    if(!m)continue
    const [,time,source,event]=m
    const ms=Date.parse('2000-01-01T'+time+'Z')-Date.UTC(2000,0,1)
    // A manual handoff can start a new turn after a clarification.
    // Keep the new request separate from the first search it followed.
    if(source==='native'&&['public-lookup','query-preview-scope','launch-manual','launch-auto','context-recent-area','query-clock-omitted'].includes(event)){
      if(!run||run.end!=null){
        run={start:ms,calls:0,cancelled:0,verified:false,delivered:false}
        turns.push(run)
      }
    }
    if(!run)continue
    if(source==='native'&&['answer-delivered','snapshot-delivered'].includes(event)&&run.end!=null&&ms-run.end<1000){
      run.delivered=run.verified&&run.result==='task-ended'
      continue
    }
    if(run.end!=null)continue
    if(source==='native'){
      if(event==='launch-manual'||event==='launch-auto')run.launch=event.slice(7)
      if(event==='context-recent-area')run.area='recent'
      if(event==='query-clock-omitted')run.clockOmitted=true
      if(event.startsWith('detail-request-'))run.asked=event.slice(15)
      if(event.startsWith('anchors-'))run.anchors=event.slice(8)
      if(event.startsWith('links-'))run.links=event.slice(6)
      if(event==='document-limited')run.limited=true
      if(event==='sources-approved')run.sourceBatch=true
      if(event==='original-tab-requested'||event==='original-tab-skipped')run.original=event.slice(13)
      if(event.startsWith('front-')||event.startsWith('return-')||event.startsWith('refresh-'))run.window=event
    }
    if(source==='host'&&['read-no-selection','read-source-context','read-sources-selected','read-source-judge','read-source-unverified'].includes(event))run.selection=event.slice(5)
    if(source==='host'){
      if(event.startsWith('read-call-')){run.calls++;run.verified=false}
      if(event==='read-cancelled'||event==='read-replan')run.verified=false
      if(event==='read-cancelled')run.cancelled++
      if(event==='read-verified')run.verified=true
    }else if(['task-ended','stop','verify-result','review-ended'].includes(event)){
      run.end=ms
      run.result=event
      run.elapsed=(ms-run.start)/1000
    }
  }
  return turns
}
const sample='10:00:00.000 native public-lookup\n10:00:02.000 host read-verified\n10:00:03.000 native task-ended'
assert.equal(measure(sample)[0].delivered,false)
assert.equal(measure(sample+'\n10:00:03.001 native snapshot-delivered')[0].delivered,true)
assert.equal(measure(sample.replace('task-ended','stop')+'\n10:00:03.001 native answer-delivered')[0].delivered,false)
assert.equal(measure(sample+'\n10:00:03.000 native answer-delivered')[0].delivered,true)
assert.equal(measure(sample+'\n10:00:02.500 host read-cancelled\n10:00:03.001 native answer-delivered')[0].delivered,false)
assert.equal(measure(sample+'\n10:00:02.500 host read-call-1\n10:00:03.001 native snapshot-delivered')[0].delivered,false)
const turns=measure(sample+'\n10:00:04.000 native query-preview-scope\n10:00:05.000 native launch-manual\n10:00:06.000 native front-obstructed\n10:00:07.000 native review-ended')
assert.equal(turns.length,2)
assert.equal(turns[1].window,'front-obstructed')
assert.equal(turns[1].delivered,false)
const tag=process.argv[2]
if(!/^rc\d+(?:-resume)?$/.test(tag))throw Error('Expected release tag')
for(const turn of measure(readFileSync('test-output/'+(tag.endsWith('-resume')?tag:tag+'-live')+'-stages.log','utf8')))console.log(JSON.stringify(turn))
