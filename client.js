window.__ModuleLoader__.load({
  id: 'dsh-skydive',
  factory(require) {
    const React = require('react'), h = React.createElement
    async function request(op,ticket) {
      const url = '/dsh-skydive.json?op='+op+(ticket?'&ticket='+encodeURIComponent(ticket):'')
      const response=await fetch(url,{method:'GET',cache:'no-store',credentials:'same-origin'})
      if(response.status===403)throw Error('请从托盘完全退出 DeepSeek Harness 后重新打开，以加载新版插件。')
      if(!response.ok)throw Error((await response.text())||'HTTP '+response.status)
      return response.json()
    }
    async function call(op) {
      try {
        const status=await request('status')
        if(op==='status')return status
        if(!status.ticket)throw Error('请完全退出并重启 DeepSeek Harness 以加载新版插件。')
        return await request(op,status.ticket)
      } catch(e){if(op!=='status')window.alert('Skydive · '+e.message)}
    }
    function dock(el){
      if(!el)return
      const actions=el.closest('[class*="footerActions"]')
      const profile=actions?.nextElementSibling
      if(!profile?.className?.includes('settingsArea'))return
      const foot=actions.parentElement
      const position=foot.style.position,padding=profile.style.paddingRight,box=profile.style.boxSizing
      function align(){
        const wide=foot.clientWidth>135
        foot.style.position=wide?'relative':position
        profile.style.boxSizing=wide?'border-box':box
        profile.style.paddingRight=wide?'46px':padding
        Object.assign(el.style,{position:wide?'absolute':'static',right:wide?'10px':'',bottom:wide?Math.max(0,(profile.offsetHeight-34)/2)+'px':''})
      }
      const observer=new ResizeObserver(align)
      observer.observe(foot);observer.observe(profile);align()
      return ()=>{observer.disconnect();foot.style.position=position;profile.style.paddingRight=padding;profile.style.boxSizing=box}
    }
    function Button() {
      const [info,update]=React.useState(null)
      const button=React.useRef(null),pending=React.useRef(false),revision=React.useRef(0)
      const check=React.useRef(0)
      async function click(){
        if(pending.current)return
        pending.current=true
        revision.current++
        try{
          const state=await call(info?.busy?'stop':info?.visible?'hide':'show')
          if(state)update(state)
        }finally{pending.current=false}
      }
      React.useEffect(()=>{
        if(info?.busy||pending.current)return
        const el=button.current
        if(!el?.isConnected)return
        const initial=info?.sidebarCheck&&check.current===0
        const shown=check.current===1&&info?.visible&&info.opened===1&&el.title==='隐藏 Skydive'
        if(!initial&&!shown)return
        const r=el.getBoundingClientRect()
        if(!r.width||!r.height||!el.contains(document.elementFromPoint(r.left+r.width/2,r.top+r.height/2)))return
        if(initial){check.current=1;el.click();return}
        const timer=setTimeout(()=>{
          if(el.isConnected&&!pending.current&&el.title==='隐藏 Skydive'){
            check.current=2
            el.click()
          }
        },550)
        return ()=>clearTimeout(timer)
      },[info])
      React.useEffect(()=>dock(button.current),[])
      React.useEffect(()=>{
        let live=true
        const poll=async()=>{
          if(pending.current)return
          const id=++revision.current,state=await call('status')
          if(live&&id===revision.current)update(state||null)
        }
        poll()
        const timer=setInterval(poll,1500)
        return ()=>{live=false;clearInterval(timer)}
      },[])
      return h('button', {
        ref:button,title:info?.busy?'停止 Skydive':info?.visible?'隐藏 Skydive':info?.running?'打开 Skydive · 已就绪':info?'打开 Skydive':'Skydive · 正在连接', 'aria-label':info?.busy?'停止 Skydive':'Skydive', onClick:click,
        style:{background:'transparent',border:0,color:info?.busy?'#e87670':'inherit',zIndex:1,width:34,height:34,alignItems:'center',justifyContent:'center',borderRadius:10,transition:'opacity .15s ease',opacity:.62,padding:5,cursor:'pointer',display:'flex'},
        onMouseEnter:e=>e.currentTarget.style.opacity=1, onMouseLeave:e=>e.currentTarget.style.opacity=.62
      }, info?.busy?h('span',{style:{width:13,height:13,borderRadius:3,background:'currentColor'}}):h('svg',{width:24,height:24,viewBox:'0 0 24 24',fill:'currentColor'},
        h('path',{fillRule:'evenodd',d:'M9 1Q12 -1 15 1Q20 1 21 5Q25 8 23 13Q24 17 19 20Q17 25 11 23Q6 24 4 20Q0 18 1 13Q-1 9 2 6Q3 2 7 2ZM7.6 10L9.9 16.3Q11 18.6 13 16.9L14 14L17 13Q19 11 16.6 9.9L10 7.6Q7 7 7.6 10Z'})))
    }
    return {inject:['slots'],apply(ctx){
      ctx.slots.inject('sidebar.footer.action',()=>ctx.slots.register({name:'sidebar.footer.action',id:'skydive',order:5},Button))
    }}
  }
})
