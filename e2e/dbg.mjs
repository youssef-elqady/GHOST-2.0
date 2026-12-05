import { chromium } from 'playwright'
const base='http://127.0.0.1:3100'
const CORS={'access-control-allow-origin':base,'access-control-allow-credentials':'true','access-control-allow-headers':'*','access-control-allow-methods':'GET,POST,PUT,DELETE,OPTIONS'}
const AUTH={status:'authenticated',tokenType:'Bearer',accessToken:'stub',expiresAtUtc:new Date(Date.now()+3600000).toISOString(),user:{id:'u1',username:'amir',fullName:'Amir Goha',roles:['Admin'],welcomeName:'Amir'}}
const b=await chromium.launch(); const c=await b.newContext({viewport:{width:1600,height:813}})
await c.route('**/*', async r=>{const q=r.request();const u=new URL(q.url());const p=u.pathname
 if(q.method()==='OPTIONS')return r.fulfill({status:204,headers:CORS,body:''})
 if(!p.startsWith('/api/')&&!p.includes('/health/'))return r.fallback()
 const j=(x,s=200)=>r.fulfill({status:s,headers:{...CORS,'content-type':'application/json'},body:JSON.stringify(x)})
 if(p.endsWith('/health/ready')||p.endsWith('/health/live'))return j({status:'Ready'})
 if(p==='/api/auth/refresh'||p==='/api/auth/me')return j(AUTH)
 return j([])})
const p=await c.newPage()
await p.goto(base+'/',{waitUntil:'networkidle'}); await p.waitForTimeout(2000)
console.log('URL', p.url())
console.log('TEXT', (await p.evaluate(()=>document.body.innerText)).slice(0,400).replace(/\n+/g,' | '))
await p.screenshot({path:'/downloads/intake/dbg.png'})
await b.close()
