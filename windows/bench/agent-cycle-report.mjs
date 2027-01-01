import {readFileSync} from 'node:fs'
import assert from 'node:assert/strict'
const id=process.argv[2]
assert.match(id,/^rc\d+-live\d+$/)
const rows=readFileSync('test-output/agent-desktop-cycle-'+id+'.log','utf8').trim().split(/\r?\n/)
let total=0,extra=0
const times=[]
const count=rows.includes('RESULT 11/11')&&id.startsWith('rc33-')?11:id.startsWith('rc34-')?13:Number(id.match(/^rc(\d+)/)[1])<38?14:Number(id.match(/^rc(\d+)/)[1])<41?15:Number(id.match(/^rc(\d+)/)[1])<56?18:Number(id.match(/^rc(\d+)/)[1])<60?20:Number(id.match(/^rc(\d+)/)[1])<67?23:24
if(Number(id.match(/^rc(\d+)/)[1])>=62){
  for(let i=0;i<2;i++)assert.match(rows.shift(),new RegExp('^TOPIC '+i+' PASS [0-9]+ [a-z,-]+$'))
}
for(let i=0;i<count;i++){
  assert.equal(rows.shift(),'BEGIN '+i)
  let waits=0
  let timed=0
  while(rows[0]?.startsWith('OBSERVE ')||rows[0]?.startsWith('TIMING ')){
    if(rows[0].startsWith('TIMING ')){
      const [,index,call,phase,first,text,total,offset,...rest]=rows.shift().split(' ')
      assert.equal(+index,i)
      assert.equal(+call,++timed)
      if(offset!==undefined)assert.match(offset,/^[0-9]+$/)
      assert.match(phase,/^[a-z-]{1,40}$/)
      assert.ok(!rest.length&&[first,text,total].every(x=>/^(?:-1|[0-9]+)$/.test(x))&&+total>=0&&+first<=+total&&+text<=+total)
      continue
    }
    const step=rows.shift().split(' ')
    assert.equal(+step[1],i)
    assert.equal(+step[2],++waits)
    assert.ok(waits<=3)
  }
  if(timed)assert.equal(timed,rows[0]?.startsWith('CALLS ')?+rows[0].split(' ')[2]:1)
  if(rows[0]?.startsWith('CALLS ')){
    const rec=rows.shift().split(' ')
    assert.equal(+rec[1],i)
    assert.ok(+rec[2]>1&&+rec[2]<=(count>=23?6+waits*2:4))
    extra+=+rec[2]-1
  }
  if(rows[0]?.startsWith('CHECK ')){
    const [,index,events]=rows.shift().split(' ')
    assert.equal(+index,i)
    assert.ok(events.split(',').every(code=>['unbound-partial','rows-verified','rows-proposed','rows-incomplete','rows-reconcile','rows-audit'].includes(code)))
  }
  if(i===9)assert.equal(rows.shift(),'SOURCES both')
  const row=rows.shift()
  assert.match(row,new RegExp('^PASS '+i+' [a-zA-Z]+ [0-9]+$'))
  const ms=Number(row.split(' ').at(-1))
  times.push(ms)
  total+=ms
}
assert.equal(rows.shift(),'RESULT '+count+'/'+count)
if(Number(id.match(/^rc(\d+)/)[1])>=46){
  assert.equal(rows.shift(),'LINKS PASS')
  assert.equal(rows.shift(),'DOCUMENTS PASS')
}
assert.equal(rows.shift(),'IMAGE begin')
assert.match(rows.shift(),/^IMAGE PASS \d+$/)
assert.deepEqual(rows,['DONE'])
times.sort((a,b)=>a-b)
console.log('PASS synthetic decisions='+count+' extraRequests='+extra+' medianMs='+((times[Math.floor((count-1)/2)]+times[Math.floor(count/2)])/2)+' maxMs='+times.at(-1)+' totalMs='+total+' image=PASS')
