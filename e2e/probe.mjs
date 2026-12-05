import { chromium } from 'playwright'
const base='http://127.0.0.1:3100'
const CORS={'access-control-allow-origin':base,'access-control-allow-credentials':'true','access-control-allow-headers':'*','access-control-allow-methods':'GET,POST,PUT,DELETE,OPTIONS'}
const AUTH={status:'authenticated',tokenType:'Bearer',accessToken:'stub-token',expiresAtUtc:new Date(Date.now()+3600000).toISOString(),user:{id:'u1',username:'amir',fullName:'Amir Goha',roles:['Staff'],welcomeName:'Amir'}}
const mk=(id,name,ing,unit,stock)=>({id,name,barcode:null,sku:null,category:ing?'خامات':'مشروبات',unit,salePrice:ing?0:15,avgCost:0,stockQuantity:stock,status:'Active',stockLevel:'Ok',trackStock:true,staffPrice:null,createdById:'u1',createdAt:'2026-12-01T10:00:00Z',isIngredient:ing,packSize:null,packName:null,prepSteps:null})
const PRODUCTS=[mk('i1','بن تركي',true,'كجم',2.5),mk('i2','لبن',true,'لتر',12),mk('p1','شاي بلبن',false,'كوب',0)]
const b=await chromium.launch(); const c=await b.newContext({viewport:{width:1366,height:768},locale:'ar-EG'})
await c.route('**/*',async r=>{const q=r.request(),u=new URL(q.url()),p=u.pathname
 if(q.method()==='OPTIONS')return r.fulfill({status:204,headers:CORS,body:''})
 if(!p.startsWith('/api/')&&!p.includes('/health/'))return r.fallback()
 const j=(x,s=200)=>r.fulfill({status:s,headers:{...CORS,'content-type':'application/json'},body:JSON.stringify(x)})
 if(p.endsWith('/health/ready')||p.endsWith('/health/live'))return j({status:'Ready',databaseReachable:true,migrationsApplied:true})
 if(p==='/api/auth/refresh'||p==='/api/auth/me')return j(AUTH)
 if(p==='/api/products')return j(PRODUCTS)
 if(p==='/api/shifts/current'||p==='/api/business-days/current')return j({message:'none'},404)
 return j([])})
const page=await c.newPage(); await page.goto(base+'/',{waitUntil:'networkidle'}); await page.waitForTimeout(1200)
const nav=page.getByRole('button',{name:/توريد المخزون/}).first(); if(await nav.count()){await nav.click();await page.waitForTimeout(700)}
await page.locator('#intake-product-search').click(); await page.waitForTimeout(300)
await page.keyboard.press('ArrowDown'); await page.waitForTimeout(200)
const info=await page.evaluate(()=>{
  const el=document.querySelector('#intake-product-options [role=option].is-active')
  if(!el)return {none:true}
  const cs=getComputedStyle(el)
  const matched=[]
  for(const sh of document.styleSheets){ let rules; try{rules=sh.cssRules}catch{continue}
    for(const r of rules){ if(!r.selectorText)continue
      for(const sel of r.selectorText.split(',')){ try{ if(el.matches(sel.trim())) matched.push({sel:sel.trim(),bg:r.style.background||r.style.backgroundColor||'',outline:r.style.outline||''}) }catch{} } } }
  return {text:el.textContent.slice(0,18), bg:cs.backgroundColor, outline:`${cs.outlineStyle} ${cs.outlineWidth} ${cs.outlineColor}`, matched}
})
console.log(JSON.stringify(info,null,1))
await b.close()
