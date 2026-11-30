'use strict'

/**
 * Local stand-in for the two GHOST services, used only to smoke-test the desktop
 * shell without the real backend:
 *   5153 /health/ready  -> {"status":"Ready"}   (same shape as the real API)
 *   3000 /              -> a plain page that stands in for the frontend
 * It never touches a database and stores nothing.
 */

const http = require('node:http')

const page = (title) => `<!DOCTYPE html>
<html lang="ar" dir="rtl"><head><meta charset="utf-8"><title>${title}</title>
<style>
  html,body{height:100%;margin:0;background:#0e0e0d;color:#f7f5ef;
    font-family:'Segoe UI',Tahoma,Arial,sans-serif;display:grid;place-items:center}
  .box{text-align:center;border:1px dashed #3a3a34;border-radius:14px;padding:34px 40px}
  h1{font-size:20px;margin:0 0 8px}p{color:#a2a19b;font-size:12px;margin:0}
</style></head>
<body><div class="box"><h1>${title}</h1>
<p>صفحة فحص محلية — دي مش شاشة GHOST الحقيقية.</p></div></body></html>`

http.createServer((req, res) => {
  res.writeHead(200, { 'content-type': 'application/json' })
  res.end(JSON.stringify({ status: 'Ready', checks: { database: 'Ready' } }))
}).listen(5153, '127.0.0.1', () => console.log('fake api on 5153'))

http.createServer((req, res) => {
  const title = req.url.startsWith('/admin') ? 'شاشة الإدارة (فحص)' : 'شاشة الموظف (فحص)'
  res.writeHead(200, { 'content-type': 'text/html; charset=utf-8' })
  res.end(page(title))
}).listen(3000, '127.0.0.1', () => console.log('fake frontend on 3000'))
