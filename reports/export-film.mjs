import {readFileSync,writeFileSync,mkdirSync} from 'node:fs'
import {createHash} from 'node:crypto'
import {spawnSync} from 'node:child_process'
import {join} from 'node:path'
import {homedir} from 'node:os'
import {fileURLToPath} from 'node:url'
import assert from 'node:assert/strict'

const pid=Number(process.argv[2])
assert.ok(Number.isSafeInteger(pid)&&pid>0)
const here=fileURLToPath(new URL('../',import.meta.url))
mkdirSync(join(here,'archive','media'),{recursive:true})
mkdirSync(join(here,'test-output','host'),{recursive:true})
const cwd=join(here,'.scratch','film-'+pid)
const root=join(homedir(),'.dsh','plugins','dsh-skydive')
const slot=readFileSync(join(root,'index.js'),'utf8').match(/\.\/(native-[ab])\/Skydive\.exe/)?.[1]
assert.ok(slot)
const hash=p=>createHash('sha256').update(readFileSync(p)).digest('hex')
for(const f of ['Skydive.exe','Bar.xaml'])assert.equal(hash(join(root,slot,f)),hash(join(here,f)))
const log=readFileSync(join(here,'test-output',slot,'diagnostic.log'),'utf8').trim().split(/\r?\n/)
const run=log.slice(log.findLastIndex(x=>/ BEGIN \d+$/.test(x)))
assert.ok(run[0].endsWith(' BEGIN '+pid)&&run.at(-1).endsWith(' END')&&run.some(x=>x.endsWith('film reopen verified')))
const frames=readFileSync(join(cwd,'frames.txt'),'utf8').trim().split(/\r?\n/).map((row,i)=>{
  const [,time,stage,name]=row.match(/^(\d+) ([0-6]) (\d{4}\.png)$/)
  assert.equal(name,String(i).padStart(4,'0')+'.png')
  return {ms:Number(time),stage:Number(stage),name,hash:hash(join(cwd,name))}
})
assert.ok(run.some(x=>x.includes('film frames='+frames.length+' elapsed=')))
for(const stage of [0,1,2,3,4,5,6]){
  const samples=frames.filter(f=>f.stage===stage)
  assert.ok(new Set(samples.map(f=>f.hash)).size>=2,'no movement in stage '+stage)
}
const duration=frames.at(-1).ms+350
const version=JSON.parse(readFileSync(join(here,'package.json'),'utf8').replace(/^\uFEFF/,'')).version
assert.match(version,/^\d+\.\d+\.\d+$/)
const timestamp=ms=>'0:00:'+String(Math.floor(ms/1000)).padStart(2,'0')+'.'+String(Math.floor(ms/10)%100).padStart(2,'0')
const out=join(here,'archive','media','Skydive-UI-'+version+'.mp4')
const playlist=frames.map((f,i)=>{
  const dt=(frames[i+1]?.ms??duration)-f.ms
  assert.ok(dt>0)
  return 'file '+f.name+'\nduration '+dt/1000
}).join('\n')+'\nfile '+frames.at(-1).name+'\n'
writeFileSync(join(cwd,'list.txt'),playlist)
let subtitles=`[Script Info]
ScriptType: v4.00+
PlayResX: 1080
PlayResY: 1440
[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: Base,Microsoft YaHei,46,&H00FCF6F4,&H00FFFFFF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,7,0,0,0,1
[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
`
const event=(t,end,body)=>subtitles+='Dialogue: 0,'+timestamp(t)+','+timestamp(end)+',Base,,0,0,0,,'+body+'\n'
const mint='D3E48D',muted='D6BEAD',white='FFF6F5'
const line=(x,y,s,c,text,b=0,t=0,end=duration)=>event(t,end,`{\\pos(${x},${y})\\fs${s}\\c&H${c}&\\b${b}}${text}`)
line(72,82,39,mint,'DSH    /    Skydive',1)
line(730,85,32,muted,'Windows   ·   '+version)
line(72,195,83,white,'一句话还没说完，',1)
line(72,305,83,white,'我想改口了。',1)
line(72,1320,31,muted,'独立插件    ·    真实浮窗    ·    固定文案演示    ·    无麦克风录音')
const scenes=[[0,'输入指令','输入框跟着文字展开'],[2,'执行中','右侧方块可以随时停止'],[3,'暂停','可以继续，也可以直接改口'],[4,'改口','新指令替换草稿，旧任务保持暂停'],[5,'语音字幕','音量条和字幕跟随输入变化']]
for(const [i,[stage,title,desc]] of scenes.entries()){
  const at=stage===0?0:frames.find(f=>f.stage===stage).ms
  const end=i+1===scenes.length?duration:frames.find(f=>f.stage===scenes[i+1][0]).ms
  line(72,986,38,mint,'0'+(i+1)+'    /    '+title,1,at,end)
  line(72,1070,50,white,desc,0,at,end)
  event(at,end,`{\\pos(${72+190*i},1210)\\p1\\c&H${mint}&}m 0 0 l 174 0 174 7 0 7`)
}
writeFileSync(join(cwd,'labels.ass'),subtitles)
const filter='[0:v]drawbox=x=0:y=484:w=1080:h=416:color=0x202b40:t=fill,drawbox=x=72:y=1210:w=934:h=7:color=0x33435b:t=fill[base];[base][1:v]overlay=44:540:shortest=1,ass=labels.ass,format=yuv420p'
const p=spawnSync('ffmpeg',['-loglevel','error','-y','-f','lavfi','-i','color=c=0x101626:s=1080x1440:r=25','-f','concat','-i','list.txt','-filter_complex',filter,'-an','-c:v','libx264','-threads','3','-preset','veryfast','-crf','16','-movflags','+faststart',out],{cwd,windowsHide:true,encoding:'utf8',timeout:90000})
assert.equal(p.status,0,p.stderr||p.error?.message)
writeFileSync(join(here,'test-output','host','host-film-'+pid+'.log'),run.join('\n')+'\n')
console.log({pid,slot,frames:frames.length,duration,out})
