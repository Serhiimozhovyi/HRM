const { chromium } = require('playwright');
(async()=>{
  const [,, file, out, shot] = process.argv;
  const b = await chromium.launch(); const p = await b.newPage({viewport:{width:1480,height:900}});
  const errs=[]; p.on('pageerror',e=>errs.push(e.message));
  await p.goto('file://'+file+(shot?'?shot='+shot:''));
  await p.screenshot({path:out, fullPage:true}); console.log('errors',errs); await b.close();
})();
