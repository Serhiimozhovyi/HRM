"""Генератор прототипів HRM: спільна оболонка (стилі, іконки, shot-режим) + тіло ініціативи."""
import sys, pathlib

CSS = r"""
:root{
  --board:#18181b; --board-2:#27272a; --board-ink:#fafafa; --board-mute:#a1a1aa;
  --bg:#ffffff; --bg-2:#fafafa; --bg-3:#f4f4f5; --line:#e4e4e7; --line-2:#d4d4d8;
  --ink:#18181b; --ink-2:#3f3f46; --mute:#71717a; --mute-2:#a1a1aa;
  --acc:#4f46e5; --acc-2:#eef2ff; --acc-3:#c7d2fe;
  --ai:#7c3aed; --ai-2:#f5f3ff; --ai-3:#ddd6fe;
  --ok:#059669; --ok-2:#ecfdf5; --warn:#d97706; --warn-2:#fffbeb; --bad:#dc2626; --bad-2:#fef2f2;
  --r:8px; --r-2:12px;
  --sans:Inter,ui-sans-serif,system-ui,-apple-system,"Segoe UI",Roboto,sans-serif;
  --mono:"JetBrains Mono",ui-monospace,SFMono-Regular,Menlo,monospace;
}
*{box-sizing:border-box;margin:0;padding:0}
body{background:var(--board);color:var(--board-ink);font:14px/1.5 var(--sans);-webkit-font-smoothing:antialiased}
.wrap{max-width:1480px;margin:0 auto;padding:56px 40px 96px}
svg.i{width:16px;height:16px;stroke:currentColor;fill:none;stroke-width:2;stroke-linecap:round;stroke-linejoin:round;flex:none;vertical-align:-3px}
svg.i.s{width:14px;height:14px}
/* шапка дошки */
.kicker{font:600 12px/1 var(--mono);letter-spacing:.08em;text-transform:uppercase;color:var(--acc-3)}
h1{font-size:36px;line-height:1.15;font-weight:700;letter-spacing:-.02em;margin:12px 0 14px;max-width:960px}
.lede{color:var(--board-mute);font-size:16px;max-width:880px}
.lede a{color:var(--acc-3)}
.approve{display:grid;grid-template-columns:repeat(auto-fit,minmax(260px,1fr));gap:12px;margin:28px 0 8px}
.approve>div{background:var(--board-2);border:1px solid #3f3f46;border-radius:var(--r-2);padding:16px 18px}
.approve b{display:block;font-size:13px;margin-bottom:4px}
.approve span{color:var(--board-mute);font-size:13px}
.legend{display:flex;gap:18px;flex-wrap:wrap;margin-top:18px;color:var(--board-mute);font-size:12px}
.legend i{display:inline-block;width:10px;height:10px;border-radius:3px;margin-right:6px;vertical-align:-1px}
/* секції */
.sec{margin-top:72px}
.sec>h2{font-size:22px;letter-spacing:-.01em;display:flex;gap:12px;align-items:baseline}
.sec>h2 .n{font:600 13px var(--mono);color:var(--acc-3)}
.sec>.desc{color:var(--board-mute);max-width:900px;margin:6px 0 22px}
.row{display:flex;flex-direction:column;gap:16px}
.row.full{grid-template-columns:1fr}
/* рамка браузера */
.browser{background:var(--bg);color:var(--ink);border-radius:var(--r-2);overflow:hidden;box-shadow:0 20px 50px rgba(0,0,0,.45)}
.bbar{height:36px;background:var(--bg-3);border-bottom:1px solid var(--line);display:flex;align-items:center;gap:8px;padding:0 14px}
.bbar i{width:10px;height:10px;border-radius:50%;background:var(--line-2)}
.bbar .url{margin-left:14px;flex:1;max-width:520px;height:22px;border-radius:6px;background:var(--bg);border:1px solid var(--line);font:12px/20px var(--mono);color:var(--mute);padding:0 10px}
.app{display:grid;grid-template-columns:216px minmax(0,1fr);min-height:560px;background:var(--bg-3)}
.appnav{padding:14px 10px;display:flex;flex-direction:column;gap:2px;font-size:13px;color:var(--ink-2)}
.appnav .brand{display:flex;align-items:center;gap:8px;font-weight:700;padding:4px 8px 14px;color:var(--ink)}
.brand-mark{position:relative;flex:none;width:28px;height:28px;border-radius:5px;background:var(--acc);color:#fff;font:700 13px/1 var(--sans);letter-spacing:-.02em;display:flex;align-items:flex-end;padding:0 0 4px 4px}.brand-mark i{position:absolute;top:3px;right:3px;font:600 6px/1 var(--sans);font-style:normal;letter-spacing:0}.brand-wm{font-weight:400;white-space:nowrap}.brand-wm b{font-weight:700}
.appnav .grp{font:600 11px var(--mono);text-transform:uppercase;letter-spacing:.06em;color:var(--mute-2);padding:12px 8px 4px}
.appnav a{display:flex;align-items:center;gap:9px;padding:6px 8px;border-radius:6px;color:inherit;text-decoration:none}
.appnav a.on{background:var(--bg);color:var(--ink);font-weight:600;box-shadow:0 1px 2px rgba(0,0,0,.06)}
.appnav a .cnt{margin-left:auto;font:11px var(--mono);color:var(--mute)}
.main{background:var(--bg);margin:8px 8px 8px 0;border:1px solid var(--line);border-radius:var(--r-2);padding:20px 24px;min-width:0}
.ph{display:flex;align-items:center;gap:12px;margin-bottom:16px}
.ph h3{white-space:nowrap;font-size:18px;letter-spacing:-.01em}
.ph .sub{color:var(--mute);font-size:13px}
.ph .sp{flex:1}
.crumbs{font-size:12px;color:var(--mute);margin-bottom:6px}
/* елементи */
.btn{display:inline-flex;align-items:center;gap:6px;height:32px;padding:0 12px;border-radius:7px;border:1px solid var(--line-2);background:var(--bg);color:var(--ink);font:500 13px var(--sans);white-space:nowrap}
.btn.p{background:var(--acc);border-color:var(--acc);color:#fff}
.btn.ai{background:var(--ai-2);border-color:var(--ai-3);color:var(--ai)}
.btn.g{border-color:transparent;background:transparent;color:var(--ink-2)}
.btn.sm{height:26px;padding:0 9px;font-size:12px}
.chip{display:inline-flex;align-items:center;gap:5px;height:22px;padding:0 8px;border-radius:999px;background:var(--bg-3);color:var(--ink-2);font-size:12px;font-weight:500;white-space:nowrap}
.chip.acc{background:var(--acc-2);color:var(--acc)} .chip.ai{background:var(--ai-2);color:var(--ai)}
.chip.ok{background:var(--ok-2);color:var(--ok)} .chip.warn{background:var(--warn-2);color:var(--warn)} .chip.bad{background:var(--bad-2);color:var(--bad)}
.mono{font-family:var(--mono)} .mute{color:var(--mute)} .sm{font-size:12px} .b{font-weight:600}
.tabs{display:flex;gap:2px;border-bottom:1px solid var(--line);margin-bottom:16px}
.tabs span{padding:8px 12px;font-size:13px;color:var(--mute);border-bottom:2px solid transparent;margin-bottom:-1px}
.tabs span.on{color:var(--ink);border-color:var(--acc);font-weight:600}
.card{border:1px solid var(--line);border-radius:var(--r-2);background:var(--bg);padding:14px 16px}
.card h4{font-size:13px;margin-bottom:10px;display:flex;align-items:center;gap:8px}
.card+.card{margin-top:12px}
.grid2{display:grid;grid-template-columns:1fr 1fr;gap:12px}
.grid3{display:grid;grid-template-columns:repeat(3,1fr);gap:12px}
.grid4{display:grid;grid-template-columns:repeat(4,1fr);gap:12px}
.split{display:grid;grid-template-columns:minmax(0,1fr) 300px;gap:16px}
.field{display:flex;flex-direction:column;gap:5px;font-size:12px;color:var(--ink-2);font-weight:500}
.input{min-height:34px;white-space:nowrap;overflow:hidden;border:1px solid var(--line-2);border-radius:7px;padding:0 10px;display:flex;align-items:center;gap:8px;font-size:13px;color:var(--ink);font-weight:400;background:var(--bg)}
.input.ro{background:var(--bg-2);color:var(--ink-2)}
.input.area{white-space:normal;min-height:64px;align-items:flex-start;padding:8px 10px}
.input .src{margin-left:auto;font:11px var(--mono);color:var(--ok)}
.ai-box{border:1px solid var(--ai-3);background:var(--ai-2);border-radius:var(--r-2);padding:12px 14px;color:var(--ink)}
.ai-box h4{color:var(--ai);font-size:13px;display:flex;gap:8px;align-items:center;margin-bottom:6px}
.ai-box .note{font-size:11px;color:var(--mute);margin-top:8px}
.warn-box{border:1px solid #fcd34d;background:var(--warn-2);border-radius:var(--r-2);padding:10px 14px;font-size:13px}
.tbl{width:100%;border-collapse:collapse;font-size:13px}
.tbl th{font-weight:500;color:var(--mute);font-size:12px;text-align:left;padding:8px 10px;border-bottom:1px solid var(--line);white-space:nowrap}
.tbl td{padding:9px 10px;border-bottom:1px solid var(--line);vertical-align:middle}
.tbl tr:last-child td{border-bottom:0}
.av{width:28px;height:28px;border-radius:50%;background:var(--acc-2);color:var(--acc);display:inline-grid;place-items:center;font-size:11px;font-weight:700;flex:none}
.who{display:flex;align-items:center;gap:9px}
.who small{display:block;color:var(--mute);font-size:12px}
.kpi{border:1px solid var(--line);border-radius:var(--r-2);padding:12px 14px}
.kpi small{color:var(--mute);font-size:12px}
.kpi b{display:block;font-size:24px;letter-spacing:-.02em;margin-top:2px}
.kpi em{font-style:normal;font-size:12px;color:var(--ok)} .kpi em.bad{color:var(--bad)}
.bar{height:8px;border-radius:4px;background:var(--bg-3);overflow:hidden}
.bar>i{display:block;height:100%;background:var(--acc);border-radius:4px}
.hbar b{white-space:nowrap;text-align:right}
.grid2>.card+.card,.grid3>.card+.card,.grid4>.card+.card{margin-top:0}
.hbar{display:grid;grid-template-columns:120px 1fr auto;gap:10px;align-items:center;font-size:12px;margin:7px 0}
.kanban{display:grid;grid-auto-flow:column;grid-auto-columns:minmax(0,1fr);gap:10px;overflow:hidden}
.col{min-width:0;background:var(--bg-2);border:1px solid var(--line);border-radius:var(--r-2);padding:10px}
.col>header{white-space:nowrap;display:flex;align-items:center;gap:6px;font-size:12px;font-weight:600;margin-bottom:8px}
.col>header .cnt{font:11px var(--mono);color:var(--mute)}
.col>header .sla{margin-left:auto;font:11px var(--mono);color:var(--mute)}
.kc{background:var(--bg);border:1px solid var(--line);border-radius:9px;padding:9px 10px;font-size:12px;margin-bottom:8px;box-shadow:0 1px 2px rgba(0,0,0,.04)}
.kc .nm{font-weight:600;font-size:13px}
.kc .meta{display:flex;gap:6px;align-items:center;margin-top:6px;flex-wrap:wrap}
.kc.late{border-color:#fca5a5}
.score{font:600 11px var(--mono);color:var(--ai)}
.steps{display:flex;gap:0;align-items:center;font-size:12px}
.steps span{display:flex;align-items:center;gap:6px;color:var(--mute)}
.steps span.d{color:var(--ok)} .steps span.c{color:var(--acc);font-weight:600}
.steps i{width:28px;height:1px;background:var(--line-2);margin:0 8px}
.tl{position:relative;padding-left:18px;font-size:12px}
.tl:before{content:"";position:absolute;left:5px;top:4px;bottom:4px;width:1px;background:var(--line-2)}
.tl>div{position:relative;margin-bottom:10px}
.tl>div:before{content:"";position:absolute;left:-17px;top:4px;width:9px;height:9px;border-radius:50%;background:var(--bg);border:2px solid var(--line-2)}
.tl>div.ai:before{border-color:var(--ai)} .tl>div.ok:before{border-color:var(--ok)}
.tl time{font-family:var(--mono);color:var(--mute);font-size:11px;margin-right:6px}
.slots{display:grid;grid-template-columns:60px repeat(5,1fr);font-size:11px;border:1px solid var(--line);border-radius:var(--r);overflow:hidden}
.slots>div{border-right:1px solid var(--line);border-bottom:1px solid var(--line);height:30px;padding:4px 6px}
.slots .h{background:var(--bg-2);font-weight:600;height:auto}
.slots .t{font-family:var(--mono);color:var(--mute)}
.slots .busy{background:repeating-linear-gradient(45deg,var(--bg-3),var(--bg-3) 4px,var(--bg) 4px,var(--bg) 8px)}
.slots .free{background:var(--ok-2);color:var(--ok);font-weight:600}
.slots .pick{background:var(--acc);color:#fff;font-weight:600}
.dot{width:8px;height:8px;border-radius:50%;display:inline-block;background:var(--mute-2)}
.dot.ok{background:var(--ok)} .dot.warn{background:var(--warn)} .dot.bad{background:var(--bad)} .dot.acc{background:var(--acc)} .dot.ai{background:var(--ai)}
.list{display:flex;flex-direction:column}
.list>div{display:flex;align-items:center;gap:10px;padding:9px 0;border-bottom:1px solid var(--line);font-size:13px}
.list>div:last-child{border-bottom:0}
.list .r{margin-left:auto}
.diff td.x{background:var(--warn-2)}
.check{width:16px;height:16px;border-radius:4px;border:1.5px solid var(--line-2);display:inline-grid;place-items:center;flex:none}
.check.on{background:var(--acc);border-color:var(--acc);color:#fff}
.msg{border:1px solid var(--line);border-radius:var(--r-2);padding:12px 14px;font-size:13px;background:var(--bg)}
.msg .hd{display:flex;gap:8px;align-items:center;font-size:12px;color:var(--mute);margin-bottom:6px}
.var{font-family:var(--mono);font-size:12px;background:var(--acc-2);color:var(--acc);border-radius:4px;padding:0 4px}
.lock{display:flex;gap:8px;align-items:center;font-size:12px;color:var(--mute);border:1px dashed var(--line-2);border-radius:var(--r);padding:8px 10px}
/* бічна панель правил */
.side{display:grid;grid-template-columns:minmax(0,2fr) minmax(0,1fr);gap:16px;align-items:start}
.side .panel:only-child{grid-column:1/-1}
.panel{background:var(--board-2);border:1px solid #3f3f46;border-radius:var(--r-2);padding:16px 18px}
.panel h5{font:600 11px var(--mono);letter-spacing:.06em;text-transform:uppercase;color:var(--board-mute);margin-bottom:10px}
.plist{list-style:none;display:grid;grid-template-columns:1fr 1fr;gap:9px 24px;font-size:13px;color:#e4e4e7}
.plist li{display:grid;grid-template-columns:54px 1fr;gap:8px}
.plist li b{font:600 11px/20px var(--mono);color:var(--acc-3)}
.plist li.ai b{color:#c4b5fd}
.panel p{font-size:13px;color:#d4d4d8}
/* питання і примітки */
.qs{counter-reset:q;list-style:none;display:flex;flex-direction:column;gap:10px;max-width:960px}
.qs li{counter-increment:q;background:var(--board-2);border:1px solid #3f3f46;border-radius:var(--r-2);padding:12px 16px 12px 52px;position:relative;font-size:14px}
.qs li:before{content:counter(q);position:absolute;left:16px;top:12px;font:600 13px var(--mono);color:var(--acc-3)}
.qs li small{display:block;color:var(--board-mute);margin-top:3px}
.endnote{margin-top:48px;color:var(--board-mute);font-size:12px;border-top:1px solid #3f3f46;padding-top:16px}
/* shot-режим */
body[data-measured] .wrap{padding:0;max-width:none}
body[data-measured] .sec{margin:0;padding:32px;width:var(--shot-w,1480px)}
"""

SPRITE = {
 "plus":'<path d="M12 5v14M5 12h14"/>',
 "check":'<path d="M20 6 9 17l-5-5"/>',
 "x":'<path d="M18 6 6 18M6 6l12 12"/>',
 "search":'<circle cx="11" cy="11" r="7"/><path d="m21 21-4.3-4.3"/>',
 "cal":'<rect x="3" y="4" width="18" height="18" rx="2"/><path d="M16 2v4M8 2v4M3 10h18"/>',
 "chart":'<path d="M3 3v18h18"/><path d="M7 16v-4M12 16V8M17 16v-7"/>',
 "list":'<path d="M8 6h13M8 12h13M8 18h13M3 6h.01M3 12h.01M3 18h.01"/>',
 "user":'<circle cx="12" cy="8" r="4"/><path d="M4 21a8 8 0 0 1 16 0"/>',
 "users":'<circle cx="9" cy="8" r="4"/><path d="M1 21a8 8 0 0 1 16 0M17 4a4 4 0 0 1 0 8M23 21a8 8 0 0 0-5-7.4"/>',
 "mail":'<rect x="2" y="4" width="20" height="16" rx="2"/><path d="m22 7-10 6L2 7"/>',
 "send":'<path d="M22 2 11 13M22 2l-7 20-4-9-9-4z"/>',
 "spark":'<path d="M12 3l1.9 5.1L19 10l-5.1 1.9L12 17l-1.9-5.1L5 10l5.1-1.9z"/><path d="M19 15l.8 2.2L22 18l-2.2.8L19 21l-.8-2.2L16 18l2.2-.8z"/>',
 "alert":'<path d="M10.3 3.9 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0z"/><path d="M12 9v4M12 17h.01"/>',
 "clock":'<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>',
 "file":'<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><path d="M14 2v6h6M8 13h8M8 17h5"/>',
 "link":'<path d="M10 13a5 5 0 0 0 7.5.5l3-3a5 5 0 0 0-7-7l-1.7 1.7"/><path d="M14 11a5 5 0 0 0-7.5-.5l-3 3a5 5 0 0 0 7 7l1.7-1.7"/>',
 "merge":'<circle cx="6" cy="6" r="3"/><circle cx="6" cy="18" r="3"/><circle cx="18" cy="12" r="3"/><path d="M6 9v6M9 6h3a3 3 0 0 1 3 3v0M9 18h3a3 3 0 0 0 3-3"/>',
 "filter":'<path d="M22 3H2l8 9.5V19l4 2v-8.5z"/>',
 "brief":'<rect x="2" y="7" width="20" height="14" rx="2"/><path d="M16 7V5a2 2 0 0 0-2-2h-4a2 2 0 0 0-2 2v2"/>',
 "shield":'<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/>',
 "heart":'<path d="M20.8 4.6a5.5 5.5 0 0 0-7.8 0L12 5.7l-1-1.1a5.5 5.5 0 0 0-7.8 7.8L12 21l8.8-8.6a5.5 5.5 0 0 0 0-7.8z"/>',
 "gear":'<circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-2.9 1.2V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-2.9-1.2l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1A1.7 1.7 0 0 0 3 15H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.2-2.9l-.1-.1A2 2 0 1 1 7 5.2l.1.1A1.7 1.7 0 0 0 10 4.1V4a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 2.9 1.2l.1-.1A2 2 0 1 1 19.8 8l-.1.1A1.7 1.7 0 0 0 21 11h.1a2 2 0 1 1 0 4z"/>',
 "home":'<path d="M3 10 12 3l9 7v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/><path d="M9 22V12h6v10"/>',
 "chev":'<path d="m9 18 6-6-6-6"/>',
 "down":'<path d="m6 9 6 6 6-6"/>',
 "star":'<path d="m12 2 3.1 6.3 6.9 1-5 4.9 1.2 6.8L12 17.8 5.8 21l1.2-6.8-5-4.9 6.9-1z"/>',
 "video":'<rect x="2" y="6" width="14" height="12" rx="2"/><path d="m22 8-6 4 6 4z"/>',
 "bell":'<path d="M6 8a6 6 0 0 1 12 0c0 7 3 9 3 9H3s3-2 3-9"/><path d="M10.3 21a1.9 1.9 0 0 0 3.4 0"/>',
 "upload":'<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4M17 8l-5-5-5 5M12 3v12"/>',
 "download":'<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4M7 10l5 5 5-5M12 15V3"/>',
 "lock":'<rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>',
 "eye":'<path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8S1 12 1 12z"/><circle cx="12" cy="12" r="3"/>',
 "book":'<path d="M4 19.5A2.5 2.5 0 0 1 6.5 17H20V2H6.5A2.5 2.5 0 0 0 4 4.5z"/><path d="M4 19.5A2.5 2.5 0 0 0 6.5 22H20v-5"/>',
 "flag":'<path d="M4 22V4s1-1 4-1 5 2 8 2 4-1 4-1v11s-1 1-4 1-5-2-8-2-4 1-4 1"/>',
 "msg":'<path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/>',
 "tg":'<path d="m22 3-20 8 7 2 2 7 4-5 5 4z"/><path d="m9 13 9-6"/>',
 "refresh":'<path d="M21 12a9 9 0 0 1-15.5 6.3L3 16M3 12a9 9 0 0 1 15.5-6.3L21 8"/><path d="M21 3v5h-5M3 21v-5h5"/>',
 "target":'<circle cx="12" cy="12" r="9"/><circle cx="12" cy="12" r="5"/><circle cx="12" cy="12" r="1"/>',
 "trend":'<path d="m22 7-8.5 8.5-5-5L2 17"/><path d="M16 7h6v6"/>',
 "pen":'<path d="M12 20h9"/><path d="M16.5 3.5a2.1 2.1 0 0 1 3 3L7 19l-4 1 1-4z"/>',
 "doc":'<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><path d="M14 2v6h6"/>',
 "mic":'<rect x="9" y="2" width="6" height="12" rx="3"/><path d="M5 10a7 7 0 0 0 14 0M12 17v5"/>',
 "grad":'<path d="M22 10 12 5 2 10l10 5 10-5z"/><path d="M6 12v5c3 2 9 2 12 0v-5"/>',
 "medal":'<circle cx="12" cy="15" r="6"/><path d="M8.2 10.4 5 2h4l3 6 3-6h4l-3.2 8.4"/>',
 "logout":'<path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4M16 17l5-5-5-5M21 12H9"/>',
 "login":'<path d="M15 3h4a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2h-4M10 17l5-5-5-5M15 12H3"/>',
 "sitemap":'<rect x="9" y="2" width="6" height="5" rx="1"/><rect x="2" y="17" width="6" height="5" rx="1"/><rect x="16" y="17" width="6" height="5" rx="1"/><path d="M12 7v5M5 17v-5h14v5"/>',
}

def ic(name, cls="i"):
    return f'<svg class="{cls}"><use href="#i-{name}"/></svg>'

def sprite():
    syms = "".join(f'<symbol id="i-{k}" viewBox="0 0 24 24">{v}</symbol>' for k, v in SPRITE.items())
    return f'<svg width="0" height="0" style="position:absolute" aria-hidden="true">{syms}</svg>'

SHOT_JS = r"""
(function(){
  var p=new URLSearchParams(location.search).get('shot');
  if(!p) return;
  document.querySelectorAll('[data-shot]').forEach(function(s){ if(s.getAttribute('data-shot')!==p) s.remove(); });
  document.querySelectorAll('.wrap>header,.wrap>.endnote,.wrap>.qs-sec').forEach(function(e){ if(!e.closest('[data-shot="'+p+'"]')) e.remove(); });
  var s=document.querySelector('[data-shot]');
  if(s){ var w=getComputedStyle(s).getPropertyValue('--shot-w'); if(w) document.body.style.width=w.trim(); }
  document.body.setAttribute('data-measured','');
})();
"""

NAV_DEFAULT = [
 ("grp","Робота"),("home","Головна",""),("bell","Вхідні","7"),
 ("grp","Підбір"),("file","Заявки на підбір","4"),("brief","Вакансії","18"),("users","Кандидати","312"),("cal","Співбесіди",""),
 ("grp","Персонал"),("login","Прийом і адаптація",""),("logout","Звільнення",""),("doc","Кадрові події",""),("shield","Військовий облік",""),
 ("grp","Люди"),("sitemap","Кабінет керівника",""),("grad","Розвиток",""),("heart","Психологічна служба",""),("medal","Ветерани",""),
 ("grp","Аналітика"),("chart","Звіти",""),("gear","Налаштування",""),
]

BRAND = '<span class="brand-mark"><i>AC</i>Hr</span><span class="brand-wm">AgriChain <b>HRM</b></span>'

def browser(url, active, body, nav=None, minh=None):
    nav = nav or NAV_DEFAULT
    items = [f'<div class="brand">{BRAND}</div>']
    for it in nav:
        if it[0] == "grp":
            items.append(f'<div class="grp">{it[1]}</div>')
        else:
            on = ' class="on"' if it[1] == active else ''
            cnt = f'<span class="cnt">{it[2]}</span>' if len(it) > 2 and it[2] else ''
            items.append(f'<a{on}>{ic(it[0])}{it[1]}{cnt}</a>')
    st = f' style="min-height:{minh}px"' if minh else ''
    return (f'<div class="browser"><div class="bbar"><i></i><i></i><i></i><div class="url">hrm.agrichain.com.ua{url}</div></div>'
            f'<div class="app"{st}><nav class="appnav">{"".join(items)}</nav><div class="main">{body}</div></div></div>')

def side(rules, note=None, title="Правила екрана"):
    lis = []
    for r in rules:
        code, text = r[0], r[1]
        cls = ' class="ai"' if len(r) > 2 and r[2] == "ai" else ''
        lis.append(f'<li{cls}><b>{code}</b><span>{text}</span></li>')
    out = f'<div class="panel"><h5>{title}</h5><ul class="plist">{"".join(lis)}</ul></div>'
    if note:
        out += f'<div class="panel"><h5>Примітка</h5><p>{note}</p></div>'
    return f'<aside class="side">{out}</aside>'

def section(n, shot, title, desc, frame, side_html="", width=1480):
    row_cls = "row" if side_html else "row full"
    return (f'<section class="sec" data-shot="{shot}" style="--shot-w:{width}px">'
            f'<h2><span class="n">{n}</span>{title}</h2><p class="desc">{desc}</p>'
            f'<div class="{row_cls}">{frame}{side_html}</div></section>')

def page(title, kicker, h1, lede, approve, sections, questions, endnote):
    ap = "".join(f'<div><b>{a}</b><span>{b}</span></div>' for a, b in approve)
    qs = "".join(f'<li>{q}<small>{s}</small></li>' for q, s in questions)
    legend = ('<div class="legend"><span><i style="background:#4f46e5"></i>дія користувача</span>'
              '<span><i style="background:#7c3aed"></i>AI через хуки агентів (ADR-0007), асинхронно, людина підтверджує</span>'
              '<span><i style="background:#059669"></i>дані підтягнуто з системи-джерела</span>'
              '<span><i style="background:#d97706"></i>потребує уваги / SLA</span></div>')
    return f"""<!DOCTYPE html>
<html lang="uk"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>{title}</title><meta name="claude:search" content="Прототип екранів HR-системи HRM AgriChain: рамки браузера з інтерфейсом на темній дошці, під кожним екраном вимоги BRD, які він закриває. Mockup, wireframe, UI-прототип."><style>{CSS}</style></head>
<body>{sprite()}<div class="wrap">
<header><div class="kicker">{kicker}</div><h1>{h1}</h1><p class="lede">{lede}</p>
<div class="approve">{ap}</div>{legend}</header>
{"".join(sections)}
<section class="sec qs-sec"><h2><span class="n">?</span>Відкриті питання до відділу</h2><p class="desc">Відповіді потрібні до затвердження BRD. Прототип показує найімовірніший варіант.</p><ol class="qs">{qs}</ol></section>
<p class="endnote">{endnote}</p>
</div><script>{SHOT_JS}</script></body></html>
"""

def portal(url, body, title="кабінет кандидата"):
    return (f'<div class="browser"><div class="bbar"><i></i><i></i><i></i><div class="url">jobs.agrichain.com.ua{url}</div></div>'
            f'<div style="background:var(--bg-3);padding:0 0 24px"><div style="display:flex;align-items:center;gap:10px;padding:14px 28px;background:var(--bg);border-bottom:1px solid var(--line);font-weight:700;font-size:14px">'
            f'{BRAND}<span style="color:var(--mute);font-weight:500">·</span>{title}</div>'
            f'<div style="max-width:880px;margin:24px auto 0;background:var(--bg);border:1px solid var(--line);border-radius:var(--r-2);padding:24px 28px">{body}</div></div></div>')
