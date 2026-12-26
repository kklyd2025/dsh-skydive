// DSH integration harness. Never launch a tray, register shortcuts or open a mic.
import {spawn} from 'node:child_process'
import {fileURLToPath,pathToFileURL} from 'node:url'
import {writeFileSync,renameSync} from 'node:fs'
import {once} from 'node:events'
export const inject=['llm']
export function apply(ctx,config){
  ctx.effect(()=>{
    const entry=pathToFileURL(process.env.SKYDIVE_CHECK_ENTRY)
    const output=process.env.SKYDIVE_CHECK_OUTPUT
    const abort=new AbortController()
    let child
    const result={host:process.pid,model:config.model,provider:config.provider,stage:'import',passed:false}
    async function run(){
      const {nativePath,plan}=await import(entry.href)
      result.stage='pair'
      const bin=fileURLToPath(new URL(nativePath('win32'),entry))
      child=spawn(bin,['--hidden-pair-audio'],{windowsHide:true,stdio:['ignore','pipe','ignore']})
      result.native=child.pid
      let log=''
      child.stdout.setEncoding('utf8').on('data',s=>log+=s)
      const [code]=await once(child,'close')
      result.lines=log.split(/\r?\n/).filter(s=>/^(PASS |source=|destination |next |heard )/.test(s))
      const row=log.match(/^destination 1 (当前页面编号 (\d{6})\s+进入次数 1)\r?$/m)
      if(code!==0||!row||!log.includes('PASS hidden pair, source unchanged, cancel held, target once'))return
      result.stage='model'
      result.expected=row[2]
      const timer=setTimeout(()=>abort.abort(),45000)
      try{
        const answer=await plan(ctx.llm,config,{
          task:'告诉我当前页面的编号是多少，只回答六位数字。',answerOnly:true,
          controls:[{id:0,kind:'Text',name:row[1]}]
        },abort.signal)
        result.action=answer.action
        result.matches=answer.message?.match(/\d+/g)??[]
        result.passed=answer.action==='answer'&&result.matches.length===1&&result.matches[0]===row[2]
        result.stage='done'
      }finally{clearTimeout(timer)}
    }
    run().catch(e=>{result.error=e.name}).finally(()=>{
      writeFileSync(output+'.tmp',JSON.stringify(result,null,2))
      renameSync(output+'.tmp',output)
    })
    return ()=>{abort.abort();if(child&&child.exitCode===null)child.kill()}
  })
}
