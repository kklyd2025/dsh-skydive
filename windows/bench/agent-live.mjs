import {appendFileSync} from 'node:fs'
import {pathToFileURL} from 'node:url'
export const inject=['llm','agentDefaultModel']
export function apply(ctx){
  const log=line=>appendFileSync(process.env.SKYDIVE_REPORT,line+'\n')
  ctx.effect(()=>{
    const controller=new AbortController()
    import(pathToFileURL(process.env.SKYDIVE_ENTRY))
      .then(({checkPlanner})=>checkPlanner(ctx,controller.signal,log))
      .catch(()=>log('ERROR harness\nDONE'))
    return ()=>controller.abort()
  })
}
