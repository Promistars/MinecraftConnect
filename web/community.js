(() => {
'use strict';
const $=id=>document.getElementById(id), root=$('hub'), view=$('hub-view'), msg=$('hub-msg');
let state, tab='world', metric='play', who, chart='tps', member, working, timer, clean=()=>{}, last=0;
let renewing=null;
const dims={overworld:'主世界',the_nether:'下界',the_end:'末地'};
const labels={play:'游玩时长',mined:'挖掘方块',distance:'移动距离',kills:'生物击杀',deaths:'死亡次数',achievements:'进度'};
const charts={tps:['TPS',1],mspt:['每刻耗时 · ms',2],heap:['堆内存 · MiB',3],gc:['GC 累计 · ms',4],chunk:['区块峰值 · ms',5],bj:['线路一 · ms',6],wh:['线路二 · ms',7],sh:['线路三 · ms',8]};
function el(tag,cls,...kids){
 const x=document.createElement(tag);if(cls)x.className=cls;
 x.append(...kids.filter(n=>n!=null));return x;
}
const div=(cls,...args)=>el('div',cls,...args), row=(...a)=>div('h-row',...a), line=(...a)=>div('h-line',...a);
const b=t=>el('b','',t), hint=t=>el('p','h-hint',t), section=(title,...a)=>div('h-section',el('h3','',title),...a), empty=t=>div('h-empty',t);
const stamp=t=>!t?'暂无记录':new Date(typeof t==='number'?t*1000:t).toLocaleString('zh-CN',{timeZone:'Asia/Shanghai',month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit',hour12:false});
const value=(n,k=0)=>Number.isFinite(n)?n.toFixed(k):'—';
function flash(t){clearTimeout(timer);msg.textContent=t;timer=setTimeout(()=>{msg.textContent='';},7500);}
function button(title,fn,cls){
 const x=el('button',cls,title);x.type='button';
 x.onclick=async()=>{if(x.disabled)return;x.disabled=true;try{await fn();}catch(e){flash(e.message);}finally{x.disabled=false;}};
 return x;
}
function select(options,key,fn){
 const s=el('select');Object.keys(options).forEach(k=>s.add(new Option(options[k],k)));s.value=key;s.onchange=()=>fn(s.value);return s;
}
function input(ph,type='text',max=40){
 const x=el('input');x.type=type;x.placeholder=ph;x.setAttribute('aria-label',ph);x.required=true;if(type==='text')x.maxLength=max;return x;
}
function form(fields,title,fn){
 const submit=el('button','h-main',title),f=el('form','',...fields,submit);
 f.onsubmit=async e=>{e.preventDefault();if(submit.disabled)return;submit.disabled=true;try{await fn();}catch(ex){flash(ex.message);}finally{submit.disabled=false;}};return f;
}
const card=(label,v,note,cls='')=>div('h-card '+cls,b(label),el('strong','',v),note?hint(note):null);
function face(p){const img=el('img','h-face');img.alt='';img.src=p.face;return img;}
function lobby(data){
 const news=$('member-update'),links=$('lobby-links');
 if(!links||!news)return;
 const latest=data?.board?.notices?.[0];
 news.hidden=!latest;$('first-visit').hidden=!!latest;
 if(!latest)news.replaceChildren();
 else if(news.dataset.notice!==latest.id||!news.childElementCount){
   const a=el('a','',latest.text);a.href='#hub/news';a.title=latest.text;
   news.replaceChildren(b('最新公告'),a,el('small','',stamp(latest.at)));
   news.dataset.notice=latest.id;
 }
 links.hidden=!data;
 if(!data){links.replaceChildren();news.removeAttribute('data-notice');return;}
 if(!links.childElementCount){
   for(const [id,name] of [['status','服况'],['news','全部公告'],['photos','相册']]){
     const a=el('a','',name);a.href='#hub/'+id;links.append(a);
   }
 }
 const status=links.firstElementChild,p=data.pulse;
 status.classList.toggle('quiet',!data.ready||!!p?.paused);
 status.textContent=!data.ready?'服况 · 等待采样':p?.paused?'服况 · 空服暂停':
    Number.isFinite(p?.tps)?'服况 · TPS '+value(p.tps,1):'查看服况';
}
function roster(data){
 lobby(data);
 const count=$('online-count'),people=$('players');
 people.replaceChildren();
 if(!data){count.textContent='授权后查看在线玩家';return;}
 if(!data.ready){count.textContent='暂未收到游戏服在线数据';return;}
 const players=data.players.filter(p=>p.online);
 count.textContent='在线玩家  '+players.length+(data.limit?' / '+data.limit:'');
 if(!players.length)people.textContent='暂无白名单玩家在线';
 for(const p of players)people.append(el('span','player',p.face?face(p):null,p.name));
}
const url=op=>'/mc?hub='+op;
async function api(op,body){
 const active=member;
 if(!active)throw Error('请先授权。');
 const opts={cache:'no-store',credentials:'same-origin'};
 if(['admin','restore','backups','backup'].includes(op))opts.signal=AbortSignal.timeout(15000);
 if(op==='player-settings'||op==='role')opts.signal=AbortSignal.timeout(9000);
 if(op==='state')opts.signal=AbortSignal.timeout(10000);
 if(op==='traffic-sync')opts.signal=AbortSignal.timeout(60000);
 if(op==='routes')opts.signal=AbortSignal.timeout(20000);
 if(body!==undefined)Object.assign(opts,{method:'POST',headers:{'X-FriendsMC-Action':'1'},body:body instanceof Blob?body:JSON.stringify(body)});
 if(op.startsWith('addon-'))opts.signal=AbortSignal.timeout(op==='addon-upload'?180000:90000);
 let endpoint=url(op);
 if(op==='addon-upload'){
   endpoint+='&name='+encodeURIComponent(body.name);
   opts.body=body;opts.headers['Content-Type']='application/octet-stream';
 }
 const r=await fetch(endpoint,opts);
 if(member!==active)throw Error('登录状态已变化。');
 if(r.status===401){document.dispatchEvent(new Event('friendsmc-expired'));throw Error('请重新授权。');}
 if(r.status===403 && op!=='state' && state?.admin && tab==='admin'){
  renewAdmin();
  throw Error('管理授权已过期。重新授权后请再次确认操作。');
 }
 if(!r.ok){const t=await r.text();throw Error(t.length<110&&!t.includes('<')?t:'操作未完成，请稍后再试。');}
 return r.json();
}
function lock(){
 ++viewRevision;desk=null;document.querySelectorAll('.owner-shortcut').forEach(a=>a.remove());
 member=working=state=who=renewing=null;last=0;tab='world';clean();clean=()=>{};
 layer='overworld';cameras.clear();
 for(const tile of terrain.values())cancelTile(tile);
 terrain.clear();tileEpoch++;
 roster(null);
 view.replaceChildren();$('hub-tabs').replaceChildren();$('hub-content').hidden=$('hub-load').hidden=true;
 clearTimeout(timer);msg.textContent='';
 $('hub-photo').close();$('hub-photo').querySelector('img').removeAttribute('src');
}
function loading(text,retry=false){
 $('hub-load').hidden=!text;
 $('hub-load-text').textContent=text;
 $('hub-retry').hidden=!retry;
}
async function update(force=false,authArea=''){
 const active=member;
 if(!active)return;
 if(working===active){
  if(force)setTimeout(()=>{if(member===active)update(true);},350);
  return;
 }
 working=active;
 if(!state || !$('hub-load').hidden)loading('已授权，正在加载生存手册…');
 try{
  // Only the read is retried. In particular, never repeat pairing or mutations.
  const old=state;
  let data;
  for(let attempt=0;attempt<2;attempt++){
   try{data=await api('state');break;}
   catch(e){
    if(member!==active)return;
    if(attempt)throw e;
    if(!old)loading('已授权，正在重新加载生存手册…');
    await new Promise(resolve=>setTimeout(resolve,550));
    if(member!==active)return;
   }
  }
  if(member!==active)return;
  if(data.me!==member.name){document.dispatchEvent(new Event('friendsmc-expired'));return;}
  state=data;
  roster(data);
  loading('');$('hub-content').hidden=false;
  syncIdentity(state.players.find(p=>p.name===state.me));
  const target=handbookPath();
  if(!old||old.me!==state.me||old.admin!==state.admin||force||tab==='status'||renewing===active){
   show(target.page);
  }else if(tab==='world')drawmap();
  else if(tab==='admin')desk?.paintOverview();
 }catch(e){
  if(member===active&&tab!=='admin'&&state)$('online-count').textContent='在线名单暂未更新';
  if(member===active)loading(state?'手册暂时无法更新，保留上次数据。':'已授权，手册暂时加载失败。仍可使用皮肤衣柜。',true);
 }
 finally{
  if(working===active){
   working=null;last=Date.now();
   document.dispatchEvent(new CustomEvent('friendsmc-handbook-ready',{detail:authArea}));
  }
 }
}
async function save(op,data,result='已保存'){
 await api(op,data);await update(true);flash(result);
}
const chapters={world:'世界地图',rank:'玩家榜',pins:'坐标',photos:'相册',news:'公告',status:'服况'};
const ownerChapters={
 overview:['管理总览','总览','M1 1h6v6H1zm8 0h6v6H9zM1 9h6v6H1zm8 0h6v6H9z'],
 traffic:['流量看板','流量','M1 8h3v7H1zm5-6h4v13H6zm6 3h3v10h-3z'],
 routes:['玩家线路','线路','M1 6h4v4H1zm5 1h2V3h3v2h-1v6h1v2H8V9H6zm6-6h3v5h-3zm0 9h3v5h-3z'],
 backups:['备份与回档','备份','M2 1h12v3H2zm1 4h10v9H3zm3 2v2h4V7z'],
 addons:['模组与材质包','资源','M1 3h3V2h3V1h2v1h3v1h1v2h-3v1H9v1H7V6H4V5H1zm0 4h2v1h3v1h1v6H5v-1H3v-1H1zm8 2h1V8h3V7h2v6h-2v1h-2v1H9z'],
 construction:['世吞施工','施工','M4 2h7v1h2v2h1v7h-2V8h-2V6H8V4H4zm4 5h2v2H9v1H8v1H7v1H6v1H5v1H4v1H1v-3h1v-1h1v-1h1V9h1V8h1V7z'],
 permissions:['白名单与权限','权限','M5 1h6v6H5zM3 9h10v2h2v4H1v-4h2z'],
 invites:['邀请码','邀请','M1 3h14v4h-2v2h2v4H1V9h2V7H1zm6 2v2H5v2h2v2h2V9h2V7H9V5z']
};
let desk=null,viewRevision=0;
function handbookPath(){
 const parts=location.hash.slice(1).split('/');
 if(parts[0]!=='hub')return {page:'world',area:'overview'};
 const owner=parts[1]==='admin'&&state?.admin;
 return {page:owner?'admin':Object.hasOwn(chapters,parts[1])?parts[1]:'world',
  area:owner&&Object.hasOwn(ownerChapters,parts[2])?parts[2]:'overview'};
}
function handLink(id){
 const link=el('a','',ownerChapters[id][0]);
 link.href='#hub/admin/'+id;
 return link;
}
function jumpTab(id){
 const next=id==='world'?'#hub':'#hub/'+id;
 if(location.hash!==next)location.hash=next;
}
function syncIdentity(me){
 const label=$('hub-who'),account=$('account');
 const name=state.me+(state.admin?' · 服主':'')+' · 已授权';
 if(label.textContent!==name||(label.querySelector('img')?.getAttribute('src')||'')!==(me?.face||'')){
  label.replaceChildren(...(me?.face?[face(me)]:[]),el('span','',name));
 }
 if((account.querySelector('img')?.getAttribute('src')||'')!==(me?.face||'')){
  account.querySelector('img')?.remove();
  if(me?.face){const avatar=face(me);avatar.alt='';account.prepend(avatar);}
 }
 for(const slot of [$('hub-who').parentNode,$('lobby')?.querySelector('.section-row')]){
  if(!slot)continue;
  const old=slot.querySelector('.owner-shortcut');
  if(!state.admin){old?.remove();continue;}
  if(!old){const link=handLink('traffic');link.className='owner-shortcut';slot.insertBefore(link,slot.lastElementChild);}
 }
}
function sectionTitle(){
 if(root.hidden)return;
 const area=view.querySelector('.desk-nav a[aria-current]')?.title;
 const name=tab==='admin'?(area||'服主管理'):chapters[tab];
 document.title=name+' · 生存手册 · FriendsMC_server';
}
function show(k){
 renewing=null;
 ++viewRevision;clean();clean=()=>{};desk=null;tab=k;
 const tabs={...chapters};
 if(state.admin)tabs.admin='服主管理';
 if(!Object.hasOwn(tabs,k))tab='world';
 $('hub-tabs').replaceChildren(...Object.keys(tabs).map(id=>{
  const a=button(tabs[id],()=>jumpTab(id));a.dataset.book=id;
  a.setAttribute('aria-pressed',id===tab);return a;
 }));
 view.dataset.book=tab;
 view.replaceChildren();sectionTitle();({world,rank,pins,photos,news,status,admin})[tab]();
}
const maps={
 overworld:{name:'主世界',home:[0,0],zoom:.64,tip:'粉色为出生点，浅绿为共享位置。'},
 the_nether:{name:'下界中层',home:[0,0],zoom:1.35,tip:'从 Y=96 向下找有两格净空的地面或熔岩面。暗红色为封闭区域。'},
 nether_roof:{name:'下界基岩上层',home:[0,0],zoom:1.35,tip:'显示 Y≥128 的建筑和道路。灰色为基岩顶，暗红色为基岩缺口。'},
 the_end:{name:'末地',home:[0,0],zoom:1.15,tip:'淡黄色为末地石，深紫色为虚空。缩小地图可查看外岛。'}
};
let layer='overworld',drawmap=()=>{};
const cameras=new Map();
const pinLayer=p=>p.world==='the_nether'&&p.y>=128?'nether_roof':p.world;
const cameraKey=(id=layer)=>id==='nether_roof'?'the_nether':id;
// Keep private images in this page only. The server's no-store policy stays intact.
const terrain=new Map(),tileLimit=48;
let onScreen=new Set(),tileEpoch=0;
function cancelTile(tile){
 if(!tile.pending)return;
 tile.pending.onload=tile.pending.onerror=null;
 tile.pending.removeAttribute('src');
 tile.pending=null;
}
function terrainTile(key,version,background=false){
 let tile=terrain.get(key);
 if(!tile)tile={};
 terrain.delete(key);terrain.set(key,tile);
 if(tile.version===version){
  if(tile.pending&&!background)tile.pending.fetchPriority='high';
  if(tile.pending||!tile.failedAt||Date.now()-tile.failedAt<10000)return tile;
 }
 cancelTile(tile);
 const img=new Image();
 tile.version=version;tile.pending=img;tile.failedAt=0;
 img.fetchPriority=background?'low':'high';
 img.onload=img.onerror=()=>{
  if(tile.pending!==img)return;
  tile.pending=null;img.onload=img.onerror=null;
  // Replace the previous image only after its new version has loaded.
  if(img.naturalWidth)tile.image=img;
  else tile.failedAt=Date.now();
  if(onScreen.has(key))drawmap();
 };
 // A new authorization must not reuse the document's previous Image resources.
 img.src=url('tile&'+key+'&v='+version+'&epoch='+tileEpoch);
 return tile;
}
function trimTerrain(){
 for(const [key,tile] of terrain){
  if(terrain.size<=tileLimit)break;
  if(!onScreen.has(key)){cancelTile(tile);terrain.delete(key);}
 }
}
const atlasFor=id=>id==='overworld'?state.atlas:state.atlas.layers?.[id];
function inView(atlas,center,scale,w,h){
 const result=[];
 for(const [rx,rz,v] of atlas?.tiles||[]){
  const dx=(rx*512+256-center[0])*scale,dz=(rz*512+256-center[1])*scale;
  if(Math.abs(dx)>=w/2+256*scale||Math.abs(dz)>=h/2+256*scale)continue;
  result.push({rx,rz,v,key:'x='+(rx+(atlas.offset||0))+'&z='+rz,distance:dx*dx+dz*dz});
 }
 return result.sort((a,b)=>a.distance-b.distance);
}
function world(){
 const spec=maps[layer],main=layer==='overworld';
 const camera=cameraKey();
 let {center,scale}=cameras.get(camera)||{center:spec.home,scale:spec.zoom};
 const tabs=div('h-layers');
 tabs.setAttribute('role','group');tabs.setAttribute('aria-label','地图图层');
 for(const [id,item] of Object.entries(maps)){
  const btn=button(item.name,()=>{
   if(layer===id)return;
   layer=id;show('world');
   view.querySelector('.h-layers [aria-pressed=true]').focus({preventScroll:true});
  });
  btn.dataset.layer=id;btn.setAttribute('aria-pressed',layer===id);tabs.append(btn);
 }
 const map=div('h-map'),canvas=el('canvas'),ctx=canvas.getContext('2d'),coord=div('h-coord');
 const note=div('h-map-note'),scanned=hint('');
 note.setAttribute('role','status');note.hidden=true;
 canvas.setAttribute('aria-label',spec.name+'地图，可拖动，用滚轮或加减按钮缩放');
 map.append(canvas,coord,div('h-north','北 ↑'),note);
 let raf,drag,warmTimer;
 function warm(){
  const network=navigator.connection;
  if(root.hidden||document.hidden||!canvas.isConnected||network?.saveData||['slow-2g','2g'].includes(network?.effectiveType))return;
  // Warm only the next viewport, prioritizing the matching Nether level.
  const other=Object.keys(maps).filter(id=>id!==layer);
  other.sort((a,b)=>Number(cameraKey(b)===camera)-Number(cameraKey(a)===camera));
  let slots=2;
  for(const tile of terrain.values())if(tile.pending)slots--;
  for(const id of other){
   const target=cameraKey(id)===camera?{center,scale}:cameras.get(cameraKey(id));
   const near=inView(atlasFor(id),target?.center||maps[id].home,target?.scale||maps[id].zoom,
                     canvas.clientWidth,canvas.clientHeight);
   for(const {key,v} of near.slice(0,6)){
    if(terrain.has(key))continue;
    if(slots<=0){warmTimer=setTimeout(warm,250);return;}
    terrainTile(key,v,true);trimTerrain();slots--;
   }
  }
 }
 function draw(){
  clearTimeout(warmTimer);
  const w=canvas.clientWidth,h=canvas.clientHeight;if(!w||!h)return;
  const px=Math.min(2,window.devicePixelRatio||1);
  canvas.width=w*px;canvas.height=h*px;ctx.scale(px,px);ctx.imageSmoothingEnabled=false;
  const X=x=>Math.round(w/2+(x-center[0])*scale),Z=z=>Math.round(h/2+(z-center[1])*scale);
  const atlas=atlasFor(layer);
  const tiles=atlas?.tiles||[];
  scanned.textContent='地形扫描 '+stamp(atlas?.at)+' · 拖动探索，滚轮缩放。网格为未测绘区域。';
  const visible=inView(atlas,center,scale,w,h);
  onScreen=new Set(visible.map(t=>t.key));
  let loading=0,failed=0,painted=0;
  for(const {rx,rz,v,key} of visible){
   const x=X(rx*512),z=Z(rz*512),x1=X(rx*512+512),z1=Z(rz*512+512);
   const tile=terrainTile(key,v);
   if(tile.pending)loading++;
   if(tile.failedAt)failed++;
   if(tile.image){ctx.drawImage(tile.image,x,z,x1-x,z1-z);painted++;}
  }
  trimTerrain();
  if(!loading&&!failed&&visible.length<=tileLimit-18)warmTimer=setTimeout(warm,450);
  note.textContent=!tiles.length?'该图层暂无已测绘区块':!visible.length?'此处暂无地图，试试缩小或回到中心':
   failed?'部分地图更新失败，稍后自动重试':!painted?'正在加载地形…':'';
  note.hidden=!note.textContent;
  function marker(x,z,t,color){
   const left=X(x),top=Z(z);
   if(left<0||top<0||left>w||top>h)return;
   ctx.font='bold 12px "Microsoft YaHei",sans-serif';ctx.textAlign='center';
   const tw=ctx.measureText(t).width+12;
   ctx.fillStyle='#173531ed';ctx.fillRect(left-tw/2,top-31,tw,21);ctx.fillRect(left-6,top-6,12,12);
   ctx.fillStyle=color;ctx.fillRect(left-4,top-4,8,8);ctx.fillText(t,left,top-16);
  }
  if(main)marker(0,0,'出生点','#ffd6df');
  state.board.pins.filter(p=>pinLayer(p)===layer).forEach(p=>marker(p.x,p.z,p.title,'#ffe18d'));
  if(main)state.players.forEach(p=>{if(p.position?.dimension==='minecraft:overworld')marker(p.position.x,p.position.z,p.name,'#a8f3cd');});
  coord.textContent='X '+Math.round(center[0])+'   Z '+Math.round(center[1])+'   ·   '+Math.round(scale*100)+'%';
 }
 drawmap=()=>{cancelAnimationFrame(raf);raf=requestAnimationFrame(draw);};
 const zoom=(n,x=0,y=0)=>{
  const s=Math.min(5,Math.max(.075,scale*n));
  center=[center[0]+x*(1/scale-1/s),center[1]+y*(1/scale-1/s)];scale=s;drawmap();
 };
 canvas.onwheel=e=>{e.preventDefault();zoom(e.deltaY>0?.8:1.25,e.offsetX-canvas.clientWidth/2,e.offsetY-canvas.clientHeight/2);};
 canvas.onpointerdown=e=>{canvas.setPointerCapture(e.pointerId);drag=[e.clientX,e.clientY,...center];};
 canvas.onpointermove=e=>{
  if(drag){center=[drag[2]-(e.clientX-drag[0])/scale,drag[3]-(e.clientY-drag[1])/scale];drawmap();}
  else coord.textContent='X '+Math.floor(center[0]+(e.offsetX-canvas.clientWidth/2)/scale)+'   Z '+Math.floor(center[1]+(e.offsetY-canvas.clientHeight/2)/scale);
 };
 canvas.onpointercancel=canvas.onpointerup=canvas.onlostpointercapture=()=>{drag=null;};
 const zoomers=row(button('−',()=>zoom(.7)),button('＋',()=>zoom(1.45)),button(main?'出生点':'回到原点',()=>{center=spec.home;scale=spec.zoom;drawmap();}));
 zoomers.classList.add('h-zoom');
 zoomers.children[0].setAttribute('aria-label','缩小');zoomers.children[1].setAttribute('aria-label','放大');
 const share=state.board.share.includes(state.me);
 view.append(div('h-map-bar',tabs,zoomers),map,
   line(hint(spec.tip),main?button(share?'停止共享我的位置':'向队友共享我的位置',()=>{
   if(!share&&!confirm('允许已认证的队友在地图上查看你在线时的主世界位置？可随时关闭。'))return;
    return save('share',{on:!share},share?'已停止共享位置':'已向队友共享位置');
   }):null),scanned);
 const obs=new ResizeObserver(drawmap);obs.observe(canvas);draw();
 clean=()=>{cameras.set(camera,{center,scale});obs.disconnect();cancelAnimationFrame(raf);clearTimeout(warmTimer);onScreen.clear();trimTerrain();drawmap=()=>{};};
}
const num=(p,k)=>k==='achievements'?p.achievements.length:p[k];
function display(p,k){return k==='play'?(p.play/3600).toFixed(1)+' h':k==='distance'?(p.distance/1000).toFixed(1)+' km':num(p,k).toLocaleString('zh-CN');}
function portrait(p){
 const c=el('canvas'),im=new Image();c.width=16;c.height=32;c.setAttribute('aria-label',p.name+' 的皮肤');
 im.onload=()=>{
  const ctx=c.getContext('2d');
  for(const [sx,sy,w,h,x,y] of [[8,8,8,8,4,0],[40,8,8,8,4,0],[20,20,8,12,4,8],[20,36,8,12,4,8],[44,20,4,12,0,8],[44,36,4,12,0,8],[36,52,4,12,12,8],[52,52,4,12,12,8],[4,20,4,12,4,20],[4,36,4,12,4,20],[20,52,4,12,8,20],[4,52,4,12,8,20]])ctx.drawImage(im,sx,sy,w,h,x,y,w,h);
 };im.src=url('skin&who='+encodeURIComponent(p.name)+'&v='+p.avatar);return c;
}
function rank(){
 const list=[...state.players].sort((a,b)=>num(b,metric)-num(a,metric));
 if(!list.length){view.append(empty('还没有统计记录。'));return;}
 const p=list.find(x=>x.name===(who||state.me))||list[0];
 const ranks=div('h-rank',...list.map((a,i)=>{
  const r=button('',()=>{who=a.name;show('rank');});r.setAttribute('aria-pressed',a.name===p.name);
  r.replaceChildren(b(String(i+1)),face(a),b(a.name),display(a,metric));return r;
 }));
 const info=div('',div('h-profile',portrait(p),div('',b(p.name),div('',p.online?'在线':'离线'),div('','首次记录 '+stamp(p.first)))),
  ...Object.keys(labels).map(k=>line(labels[k],b(display(p,k)))));
 const ad=el('details','',el('summary','','已完成进度 · '+p.achievements.length),...p.achievements.map(a=>el('span','h-tag',a)));
 info.append(ad);
 view.append(line(b('玩家排行榜'),select(labels,metric,k=>{metric=k;show('rank');})),hint('选择玩家查看个人主页。数据来自游戏存档，首次记录以保留的进服日志为准。'),div('h-split',ranks,info));
}
function remove(x,key){
 if(x.by!==state.me&&!state.admin)return null;
 return button('移除',()=>{if(confirm('确认移除这条内容？'))return save('remove',{id:x.id,category:key},'已移除');},'h-danger');
}
function pins(){
 const title=input('位置名称','text',26),x=input('X','number'),y=input('Y','number'),z=input('Z','number'),dir=select(dims,'overworld',()=>{});
 y.min=-64;y.max=319;
 view.append(b('公共坐标'),hint('只对本服已验证的队友可见。请先征得建造者同意，再分享私人基地或机器位置。'),
 form([title,dir,x,y,z],'收藏坐标',()=>save('pin',{title:title.value,x:+x.value,y:+y.value,z:+z.value,world:dir.value})));
 if(!state.board.pins.length)view.append(empty('还没有公共坐标。可以先记下第一座农场的位置。'));
 for(const item of state.board.pins){
  const xyz=[item.x,item.y,item.z].join(' ');
  view.append(line(div('',b(item.title),hint(maps[pinLayer(item)].name+' · '+xyz+' · '+item.by)),
    row(button('定位',()=>{layer=pinLayer(item);cameras.set(cameraKey(),{center:[item.x,item.z],scale:1.6});jumpTab('world');}),
    button('复制坐标',async()=>{await navigator.clipboard.writeText(xyz);flash('坐标已复制');}),remove(item,'pins'))));
 }
}
function photos(){
 const file=input('选择游戏截图','file'),title=input('截图标题');
 file.accept='image/png,image/jpeg,image/webp';
 view.append(b('服务器相册'),hint('仅本服成员可看。请检查截图里的聊天和坐标。每人最多 30 张，上传后会移除图片元数据。'),
 form([file,title],'上传截图',async()=>{
  const f=file.files[0];if(!f||f.size>16*1024*1024)throw Error('请选择 16 MB 以内的图片。');
  const im=await createImageBitmap(f),c=el('canvas');
  let blob,scale=Math.min(1600/im.width,1100/im.height,1);
  for(let i=0;i<4;i++){
   c.width=Math.max(1,Math.round(im.width*scale));c.height=Math.max(1,Math.round(im.height*scale));
   c.getContext('2d').drawImage(im,0,0,c.width,c.height);
   blob=await new Promise(ok=>c.toBlob(ok,'image/jpeg',.88));
   if(blob&&blob.size<1000000)break;scale*=.75;
  }
  im.close();if(!blob||blob.size>=1000000)throw Error('请压缩图片后再试。');
  await save('upload&title='+encodeURIComponent(title.value),blob,'已发布到队友相册');
 }));
 const gallery=div('h-gallery');
 if(!state.board.photos.length)view.append(empty('还没有截图。来记录第一台机器吧。'));
 for(const item of state.board.photos){
  const img=el('img');img.loading='lazy';img.alt=item.title;img.src=url('photo&id='+item.id);
  const open=button('',()=>{const d=$('hub-photo');d.querySelector('img').src=img.src;d.showModal();},'h-photo-btn');open.append(img);
  gallery.append(div('h-card',open,line(b(item.title),remove(item,'photos')),hint(item.by+' · '+stamp(item.at))));
 }
 view.append(gallery);
}
function news(){
 view.append(b('服主公告'));
 for(const a of state.board.notices)view.append(line(div('',b(a.text),hint(a.by+' · '+stamp(a.at))),remove(a,'notices')));
 const guide=(title,body,href,text)=>{
   const link=el('a','',text);link.href=href;
   return div('h-card',b(title),el('p','',body),link);
 };
 view.append(div('h-grid',
  guide('网页导航与衣柜','首页可查看最新公告和服况。手册各栏可直接收藏，皮肤衣柜随网页切换日景和夜景。','#appearance-guide','查看新界面用法'),
  guide('聊天时间与历史记录','按 T 后把鼠标停在头像或昵称上可查看发送时间。粘贴截图后按回车发送，重进后向上滚动可查看近期公聊。','#chat-guide','查看聊天操作和隐私说明'),
  guide('启动器更新','重新打开平时使用的 EXE，等更新完成再进服。新版会保留上一版备份。','#mods-guide','查看更新步骤'),
  guide('背包整理与交易','背包整理已改用 Inventory Profiles Next。首次交易前，可在村民交易界面按 C 刷新。','#mod-tips','查看游戏快捷键'),
  guide('假人挂机','把食物放在假人普通背包。饥饿值降到 16 或以下会自动进食，随后继续原动作。','#survival-guide','查看假人和墓碑说明')));
}
function plot(){
 const series=state.graph,idx=charts[chart][1];
 const samples=series.map(p=>p[idx]).filter(Number.isFinite), high=Math.max(1,...samples,chart==='tps'?20:0);
 const canvas=el('canvas','h-chart');canvas.width=1000;canvas.height=170;const ctx=canvas.getContext('2d');
 ctx.strokeStyle='#48695a';ctx.lineWidth=1;
 for(let y=18;y<=158;y+=35){ctx.beginPath();ctx.moveTo(0,y);ctx.lineTo(1000,y);ctx.stroke();}
 ctx.strokeStyle='#c9ee95';ctx.lineWidth=3;ctx.beginPath();let started=false;
 series.forEach((point,i)=>{
  if(!Number.isFinite(point[idx])){started=false;return;}
  const x=(i+120-series.length)*1000/119,y=158-140*point[idx]/high;
  if(started)ctx.lineTo(x,y);else ctx.moveTo(x,y);
  ctx.fillStyle='#c9ee95';ctx.fillRect(x-2,y-2,4,4);started=true;
 });
 ctx.stroke();if(!samples.length){ctx.fillStyle='#fff2ca';ctx.font='22px sans-serif';ctx.fillText('暂无活动样本',30,90);}
 return div('',line(b('最近一小时'),select(Object.fromEntries(Object.entries(charts).map(([k,v])=>[k,v[0]])),chart,k=>{chart=k;show('status');})),
 canvas,div('h-chart-label','−60 min',samples.length?'最高 '+value(Math.max(...samples),1):'空服暂停或采样中','现在'));
}
function status(){
 const p=state.pulse;
 view.append(line(b(!state.ready?'暂未收到采样':p.paused?'空服暂停':('运行中 · '+state.players.filter(x=>x.online).length+' 人在线')),hint('采样 '+stamp(p.at))),
 div('h-stats',card('TPS',p.paused?'暂停':value(p.tps,1)),card('平均 MSPT',value(p.mspt,2),'P95 '+value(p.p95,2)+' ms'),
 card('堆内存',value(p.heap)+' MiB','上限 '+value(p.heapMax)+' MiB'),card('GC 次数',value(p.gc),'累计 '+value(p.gcMs)+' ms'),
 card('区块载入',value(p.chunks)+' 个','近一次采样 · 峰值 '+value(p.chunkPeak,1)+' ms'),
 ...Object.keys({线路一:1,线路二:1,线路三:1}).map(n=>card(n+'线路',Number.isFinite(state.routes[n])?state.routes[n]+' ms':'未响应','服务器回环'))),
 hint('线路数值是服务器经各节点返回本服的 TLS 握手耗时。你电脑到服务器的实测延迟请看联机工具。'),plot());
}
function renewAdmin(){
 if($('hub-reauth'))return;
 ++viewRevision;
 clean();clean=()=>{};desk=null;
 const action=el('button','h-main','重新授权');
 action.type='button';action.id='hub-reauth';action.dataset.mcAuth='admin';
 const status=div('auth-status');status.id='admin-auth-status';status.setAttribute('role','status');
 const panel=div('h-card',row(b('管理授权已过期'),action),hint('完成授权后将返回当前栏目，不会自动执行之前的操作。'),status);
 panel.id='admin-renew';
 view.replaceChildren(panel);
 if(!root.hidden&&!document.hidden)panel.scrollIntoView({block:'nearest'});
}
const backupTime=t=>t?new Date(t*1000+8*3600000).toISOString().slice(0,19).replace('T',' '):'—';
const jobLabels={queued:'已排队',verifying:'正在校验并解密备份',extracting:'正在解包并检查世界',
 countdown:'已发游戏公告，等待停服',saving:'正在保存当前世界',stopping:'正在安全停服',
 switching:'正在切换并复核文件',starting:'正在启动游戏服',done:'回档完成，游戏服已就绪',
 failed:'回档失败，未切换存档',expired:'请求已过期，未执行回档',reverted:'切换失败，已重新启动原世界',
 inspect:'未确认恢复结果，请检查服务端状态，勿重复提交'};
function mountBackups(panel,initial){
 let seq=0,next,posted=false,report,revision,localStart=0,offset=0,modal;
 const start=el('button','h-main','手动备份');start.type='button';start.onclick=()=>submit('backup',{});
 const retry=button('刷新状态',()=>refresh());
 const sync=hint('正在读取备份状态…'),summary=div('bk-status'),history=el('details','bk-history');
 const title=el('summary'),list=div('bk-list'),activity=div('bk-activity'),note=hint('');
 history.append(title,list);
 activity.setAttribute('role','status');sync.setAttribute('aria-live','polite');
 panel.replaceChildren(line(el('h3','','整服备份'),row(start,retry)),activity,summary,history,sync,note);
 const valid=()=>panel.isConnected&&!panel.hidden&&tab==='admin'&&!!member&&!$('hub-reauth');
 const busy=()=>posted||!report||report.restoring||['waiting','running'].includes(report.state);
 function schedule(ms){
  clearTimeout(next);
  if(valid()&&!root.hidden&&!document.hidden)next=setTimeout(refresh,ms);
 }
 function close(){
  if(modal){modal.close();modal.remove();modal=null;}
 }
 function controls(){
  start.disabled=busy()||!report.fresh;
  for(const x of list.querySelectorAll('button'))x.disabled=busy()||!report.canRestore;
 }
 function choose(snap){
  if(!valid()||busy()||!report.canRestore)return;
  close();
  const field=input('输入“回档”确认','text',2);
  const cancel=button('取消',close);
  const confirm=button('确认回档',async()=>{
   if(!valid()||field.value!=='回档'||busy()||!report.canRestore)return;
   close();
   await submit('restore',{snapshot:snap.snapshot,at:snap.at,confirm:'回档 '+snap.snapshot});
  },'h-danger');
  confirm.disabled=true;
  field.oninput=()=>{confirm.disabled=field.value!=='回档';};
  const name=el('h3','','确认回档到这份备份？');name.id='bk-confirm-title';
  modal=el('dialog','bk-confirm',name,b('开始备份 · '+backupTime(snap.started)+' 中国标准时间'),
   hint('备份编号 '+snap.snapshot),hint('主世界、下界、末地及所有玩家的背包、位置和进度会一起回退。权限、设备绑定和服务配置保留。'),
   hint('校验通过后发公告，倒计时 60 秒再停服。只保留最近一次成功回档前的世界，更早的回档副本将自动清理。提交后关闭网页不会取消任务。'),
   el('label','','请输入“回档”确认',field),row(cancel,confirm));
  modal.setAttribute('aria-labelledby',name.id);
  modal.oncancel=e=>{e.preventDefault();close();};
  panel.append(modal);modal.showModal();field.focus();
 }
 function display(){
  if(!report)return;
  const job=report.restore||{},now=Math.floor((Date.now()+offset)/1000);
  const blocks=[];
  if(posted)blocks.push(b('正在提交，请勿重复操作…'));
  if(report.restoring){
   const seconds=job.step==='countdown'?' · '+Math.max(0,job.deadline-now)+' 秒':'';
   blocks.push(b('回档 · '+(jobLabels[job.step]||'等待状态')+seconds),
    hint((job.savedAt?'目标存档 ':'备份开始 ')+backupTime(job.savedAt||job.started)));
   if(now-job.updated>210)blocks.push(hint('任务状态长时间未更新，请核实服务端情况。'));
  }else if(report.state==='running'||report.state==='waiting'){
   const elapsed=Math.max(0,now-(report.runningSince||localStart||now));
   blocks.push(b((report.state==='waiting'?'备份已排队':Number.isFinite(report.flushMs)?'已存档，正在打包与校验':'正在保存世界')+' · '+elapsed+' 秒'),
    hint('校验通过后，下面的最近备份和列表会自动更新。'));
  }else{
   if(report.state==='failed')blocks.push(b('上次备份失败，预计 '+backupTime(report.retryAt)+' 重试。'));
   if(report.state==='deferred')blocks.push(hint('自动备份正在等待空服，最迟 '+backupTime(report.deadline)+' 执行。'));
   if(job.step)blocks.push(hint('上次回档 · '+(jobLabels[job.step]||job.step)+' · '+backupTime(job.updated)));
   if(report.fresh&&report.state==='ready'&&report.records?.length)blocks.push(b('最近一次备份已通过校验。'));
  }
  if(!report.fresh&&!report.restoring&&report.state!=='running')blocks.push(hint('备份服务状态已过期，正在重新核对。'));
  if(busy())blocks.push(el('progress','bk-progress'));
  activity.replaceChildren(...blocks);
 }
 function draw(data){
  report=data;offset=(data.checked||Date.now()/1000)*1000-Date.now();
  if(!busy())localStart=0;
  if(data.state==='waiting'&&!localStart&&data.requested)localStart=Math.floor(data.requested/1000);
  const records=data.records||[],last=records[0];
  if(!data.canRestore)close();
  const key=JSON.stringify(records);
  if(key!==revision){
   close();revision=key;
   summary.replaceChildren(b(last?'最近备份 · '+backupTime(last.started||last.at):'暂无已校验的备份'),
    last?hint('校验完成 '+backupTime(last.at)+' · '+bytes(last.size)+(Number.isFinite(last.flushMs)?' · 强制存档 '+value(last.flushMs/1000,2)+' 秒':'')):'',
    hint('每 6 小时自动备份，优先等空服，最多延后 2 小时。最多 '+data.keep+' 份，已用 '+bytes(records.reduce((s,x)=>s+x.size,0))+' / '+bytes(data.budget)+'。'));
   title.textContent='查看备份与回档 · '+records.length+' 份';
   list.replaceChildren(hint('按备份开始时间排列，均为中国标准时间。完成校验的时间会晚于存档时间。'),
    ...records.map(snap=>line(div('bk-meta',b(backupTime(snap.started||snap.at)),hint(bytes(snap.size)+' · 校验完成 '+backupTime(snap.at))),
     button('回档到此处',()=>choose(snap),'h-danger'))));
  }
  sync.textContent='状态更新于 '+backupTime(data.checked)+' · 中国标准时间';
  note.textContent=data.fresh&&!data.canRestore&&!busy()?'暂不可回档，请检查游戏服、待执行的维护和备份任务。':'';
  display();controls();schedule(busy()?2400:12000);
 }
 function error(e){
  if(!valid())return;
  sync.textContent='状态未更新 · '+e.message+'  正在重试，显示的是上次数据。';
  start.disabled=true;for(const x of list.querySelectorAll('button'))x.disabled=true;
  close();schedule(4000);
 }
 async function refresh(){
  if(!valid()||posted||root.hidden||document.hidden||panel.closest('[hidden]'))return;
  const n=++seq;clearTimeout(next);
  try{
   const data=await api('backups');
   if(n===seq&&valid())draw(data);
  }catch(e){if(n===seq)error(e);}
 }
 async function submit(op,body){
  if(busy()||!valid())return;
  clearTimeout(next);++seq;posted=true;localStart=Math.floor((Date.now()+offset)/1000);
  controls();display();
  try{
   const result=await api(op,body);posted=false;
   if(!valid())return;
   if(result.records)draw(result);else await refresh();
  }catch(e){
   posted=false;
   if(valid()){
    activity.replaceChildren(b('提交结果待核对 · '+e.message));
    schedule(900);
   }
  }
 }
 function visible(){if(!document.hidden)refresh();}
 const clock=setInterval(()=>{if(valid()&&!root.hidden&&!document.hidden&&report&&(report.restoring||busy()))display();},1000);
 document.addEventListener('visibilitychange',visible);
 panel.reloadBackups=()=>{++seq;refresh();};
 panel.pauseBackups=()=>{++seq;clearTimeout(next);close();};
 panel.disposeBackups=()=>{panel.pauseBackups();clearInterval(clock);document.removeEventListener('visibilitychange',visible);};
 draw(initial);
 refresh();
}
const traceColors=['#a7e59a','#ffbc74','#78d9ff','#f3a0c8','#c7b3ff','#ff8585','#7be4d3'];
const traceReasons={initial:'首次选线',lost:'原线路断开',slow:'延迟升高',ack:'确认停滞',better:'择优切换',quota:'平台已停用'};
const primaryRelayDate=t=>new Date(t+8*3600000).toISOString();
const traceTime=(t,precise=false)=>primaryRelayDate(t).slice(11,precise?23:19);
const traceStamp=t=>primaryRelayDate(t).slice(5,19).replace('T',' ');
const ms=v=>Number.isFinite(v)?v+' ms':'—';

function latencyPlot(data){
 const canvas=el('canvas','rt-canvas'),surface=div('rt-surface',canvas);
 canvas.tabIndex=0;
 canvas.setAttribute('aria-label','各线路延迟峰值曲线，使用左右方向键查看时间点');
 const legend=div('rt-legend'),readout=div('rt-readout');
 const hidden=new Set(), {begin,end,step,series}=data;
 const span=Math.max(end-begin,1);
 const pins=data.changes.filter(c=>c[3]!=='initial');
 series.forEach((s,i)=>{
  const item=button('',()=>{
   if(hidden.has(i))hidden.delete(i);
   else if(series.some((other,j)=>j!==i&&other.count&&!hidden.has(j)))hidden.add(i);
   item.setAttribute('aria-pressed',!hidden.has(i));
   draw();
  });
  item.style.setProperty('--trace',traceColors[i]);
  item.append(div('rt-name',el('i'),s.name),el('strong','',ms(s.median)),
   el('small','',s.count?'P95 '+s.p95+' · 峰值 '+s.peak:'无采样'));
  item.setAttribute('aria-pressed','true');
  item.title=s.name+' · '+s.count+' 次采样，点击显示或隐藏';
  if(!s.count)item.disabled=true;
  legend.append(item);
 });
 const ctx=canvas.getContext('2d');
 let cursor=null,width=0,left=0,right=0;
 function draw(){
  width=canvas.clientWidth;
  if(!width)return;
  const height=canvas.clientHeight,ratio=Math.min(2,devicePixelRatio||1);
  canvas.width=Math.round(width*ratio);canvas.height=Math.round(height*ratio);
  ctx.scale(ratio,ratio);
  const top=21,bottom=height-32;
  const visible=series.filter((s,i)=>s.count&&!hidden.has(i));
  const peak=Math.max(50,...visible.map(s=>s.peak));
  const unit=10**Math.floor(Math.log10(peak/4));
  const high=Math.ceil(peak/4/unit)*unit*4;
  left=Math.max(41,(''+high).length*7+13);right=width-12;
  const x=at=>left+(at-begin)/span*(right-left);
  const y=v=>bottom-v/high*(bottom-top);
  ctx.font='12px Consolas, monospace';ctx.textBaseline='middle';
  ctx.textAlign='right';ctx.fillStyle='#c2dbcc';ctx.strokeStyle='#386056';
  for(let n=0;n<=4;n++){
   const v=n*high/4;
   ctx.fillText(v,left-8,y(v));
   ctx.beginPath();ctx.moveTo(left,y(v));ctx.lineTo(right,y(v));ctx.stroke();
  }
  const ticks=width<480?2:width<720?4:6;
  for(let n=0;n<=ticks;n++){
   const at=begin+span*n/ticks;
   ctx.textAlign=n===0?'left':n===ticks?'right':'center';
   ctx.fillText(traceTime(at).slice(0,span<=900000?8:5),x(at),height-14);
  }
  ctx.setLineDash([3,4]);ctx.strokeStyle='#ffe4a391';ctx.fillStyle='#ffe4a3';
  for(const pixel of new Set(pins.map(c=>Math.round(x(c[0]))))){
   ctx.beginPath();ctx.moveTo(pixel,top);ctx.lineTo(pixel,bottom);ctx.stroke();
   ctx.fillRect(pixel-2,top-7,5,5);
  }
  ctx.setLineDash([]);ctx.lineWidth=1.8;ctx.lineJoin='round';
  series.forEach((s,i)=>{
   if(!s.count||hidden.has(i))return;
   ctx.strokeStyle=ctx.fillStyle=traceColors[i];
   ctx.beginPath();
   let last=-1;
   for(const [at,v] of s.points){
    const slot=Math.floor((at-begin)/step);
    if(last<0||slot!==last+1)ctx.moveTo(x(at),y(v));else ctx.lineTo(x(at),y(v));
    ctx.fillRect(x(at)-1.3,y(v)-1.3,2.6,2.6);
    last=slot;
   }
   ctx.stroke();
  });
  if(cursor===null){
   readout.textContent='每 '+step/1000+' 秒取峰值（ms） · 虚线标记主线切换 · 指向或轻触曲线查看数值';
   return;
  }
  ctx.strokeStyle='#fffde7';ctx.lineWidth=1;
  ctx.beginPath();ctx.moveTo(x(cursor),top);ctx.lineTo(x(cursor),bottom);ctx.stroke();
  const slot=Math.floor((cursor-begin)/step);
  readout.replaceChildren(b(traceTime(begin+slot*step)+' 起'));
  series.forEach((s,i)=>{
   if(!s.count||hidden.has(i))return;
   const point=s.points.find(pt=>Math.floor((pt[0]-begin)/step)===slot);
   const label=el('span','',s.name+' '+ms(point?.[1]));
   label.style.color=traceColors[i];readout.append(label);
   if(point){
    ctx.fillStyle=traceColors[i];ctx.fillRect(x(point[0])-3,y(point[1])-3,6,6);
   }
  });
 }
 function focus(at){
  cursor=Math.min(end,Math.max(begin,at));
  draw();
 }
 canvas.onpointermove=canvas.onpointerdown=e=>{
  if(right>left)focus(begin+span*(e.clientX-canvas.getBoundingClientRect().left-left)/(right-left));
 };
 canvas.onkeydown=e=>{
  if(e.key==='Escape'){cursor=null;draw();return;}
  if(!['ArrowLeft','ArrowRight'].includes(e.key))return;
  e.preventDefault();
  focus((cursor??begin)+(e.key==='ArrowLeft'?-step:step));
 };
 const observer=new ResizeObserver(draw);
 observer.observe(canvas);
 surface.append(readout);
 const node=div('rt-plot',div('rt-caption','中位延迟（ms） · 点击线路可隐藏或显示'),legend,surface);
 return {node,focus,dispose:()=>observer.disconnect()};
}

function routeChanges(changes,plot){
 const list=div('rt-events'),pager=row(),box=div('rt-log',line(b('主线切换记录'),pager),list);
 const size=6;
 let page=0;
 function render(){
  list.replaceChildren();
  for(const [at,from,to,reason,oldMs,newMs] of changes.slice(page*size,(page+1)*size)){
   const entry=button('',()=>{
    for(const sibling of list.children)sibling.removeAttribute('aria-current');
    entry.setAttribute('aria-current','true');
    if(plot){
     plot.focus(at);
     if(plot.node.getBoundingClientRect().top<0)plot.node.scrollIntoView({block:'nearest'});
    }
   });
   entry.append(el('time','',traceStamp(at)+'.'+traceTime(at,true).slice(-3)),
    b(from?from+' → '+to:to),el('span','',from?ms(oldMs)+' → '+ms(newMs):ms(newMs)),
    el('span','rt-reason',traceReasons[reason]));
   list.append(entry);
  }
  if(!changes.length)list.append(hint('此时段没有选线或切换记录。'));
  if(changes.length>size){
   const prev=button('上一页',()=>{page--;render();}),next=button('下一页',()=>{page++;render();});
   prev.disabled=page===0;next.disabled=(page+1)*size>=changes.length;
   pager.replaceChildren(prev,(page+1)+' / '+Math.ceil(changes.length/size),next);
  }
 }
 render();
 return box;
}

function routePanel(adminData){
 const recent=adminData.routePlayers||{};
 const names=new Set([...Object.keys(recent).sort((a,b)=>recent[b]-recent[a]),...adminData.people.map(p=>p.name)]);
 const panel=section('玩家线路'),controls=div('rt-filter'),output=div('rt-output');
 panel.id='hub-routes';panel.append(controls,output);
 if(!names.size){output.append(empty('暂无已绑定的玩家。'));return panel;}
 const person=el('select'),period=el('select');
 for(const name of names)person.add(new Option(name,name));
 for(const [id,title] of [['latest','最近上报'],['15','最近 15 分钟'],['60','最近 1 小时'],
   ['360','最近 6 小时'],['1440','最近 24 小时'],['custom','自定义时间']])period.add(new Option(title,id));
 const start=input('开始时间','datetime-local'),end=input('结束时间','datetime-local');
 start.value=primaryRelayDate(Date.now()-3600000).slice(0,16);
 end.value=primaryRelayDate(Date.now()).slice(0,16);
 const field=(title,control)=>el('label','',el('span','',title),control);
 const beginField=field('开始',start),endField=field('结束',end);
 const query=button('查询',()=>load(),'h-main');
 controls.append(field('玩家',person),field('时段 · 中国标准时间',period),beginField,endField,query);
 let serial=0,plot;
 panel.disposeRoutes=()=>{serial++;plot?.dispose();};
 async function load(){
  const id=++serial;
  plot?.dispose();plot=null;
  const custom=period.value==='custom';
  beginField.hidden=endField.hidden=!custom;
  const body={player:person.value,period:custom||period.value==='latest'?period.value:Number(period.value)};
  if(custom){
   body.begin=Date.parse(start.value+'+08:00');body.end=Date.parse(end.value+'+08:00');
   if(!(body.begin<body.end)){output.replaceChildren(empty('请选择有效的起止时间。'));return;}
   if(body.end-body.begin>86400000){output.replaceChildren(empty('请选择最近 7 天内的时段，每次最多 24 小时。'));return;}
  }
  output.replaceChildren(hint('正在读取线路记录…'));
  try{
   const data=await api('routes',body);
   if(id!==serial||!panel.isConnected)return;
   if(body.period==='latest'){
    // Keep short sessions legible without changing any explicitly chosen range.
    const first=Math.min(data.end,...data.series.map(s=>s.points[0]?.[0]??data.end),
     data.changes.at(-1)?.[0]??data.end);
    const trim=Math.floor((Math.min(first-data.step,data.end-15000)-data.begin)/data.step);
    data.begin+=Math.max(0,trim)*data.step;
   }
   const switches=data.changes.filter(c=>c[3]!=='initial').length;
   const span=traceStamp(data.begin)+' – '+traceStamp(data.end);
   output.replaceChildren(line(b(data.player+' · 切换 '+switches+' 次'),hint(span+'（中国标准时间）')));
   if(data.series.some(s=>s.count)){
    plot=latencyPlot(data);
    output.append(plot.node);
   }else{
    output.append(empty('此时段没有延迟采样。可查看「最近上报」，或确认玩家使用 1.9.2.0 及以上版本联机工具。'));
   }
   if(plot||data.changes.length)output.append(routeChanges(data.changes,plot));
  }catch(e){
   if(id===serial && panel.isConnected)output.replaceChildren(empty(e.message));
  }
 }
 person.onchange=()=>load();
 period.onchange=()=>load();
 for(const field of [start,end])field.oninput=()=>{
  serial++;plot?.dispose();plot=null;
  output.replaceChildren(hint('时间已修改，点「查询」查看这段时间的记录。'));
 };
 panel.loadRoutes=load;
 return panel;
}

function bytes(n){
 if(!Number.isFinite(n))return '未校准';
 const i=n<1024?0:Math.min(4,Math.floor(Math.log2(n)/10));
 return (n/1024**i).toFixed(i?2:0)+' '+['B','KiB','MiB','GiB','TiB'][i];
}
function dailyTraffic(panel,data){
 let {daily,days}=data;
 const pick=(key,title,options)=>{
   const prev=panel.querySelector('.meter-'+key)?.value;
   const control=select(options,prev&&Object.hasOwn(options,prev)?prev:'',draw);
   control.className='meter-'+key;
   control.setAttribute('aria-label',title);
   return control;
 };
 const choices=(key,all)=>Object.fromEntries([['',all],...[...new Set(daily.map(r=>r[key]))].sort().map(x=>[x,x])]);
 const player=pick('player','按玩家查看',choices('player','全部玩家'));
 const route=pick('route','按线路查看',choices('route','全部线路'));
 const day=pick('day','按日期查看',Object.fromEntries(days.map((d,i)=>[i?d:'',i?d:'今天 · '+d.slice(5)])));
 const chart=div('meter-week'),summary=div('meter-summary'),detail=div('meter-breakdown');
 const part=r=>r.covered===null?'未统计':bytes(r.reused+r.compressed)+(r.covered<r.up+r.down?' *':'');
 const totals=items=>{
   const t={up:0,down:0,covered:null,reused:0,compressed:0};
   for(const r of items){
     t.up+=r.up;t.down+=r.down;
     if(r.covered!=null){
       t.covered=(t.covered||0)+r.covered;t.reused+=r.reused;t.compressed+=r.compressed;
     }
   }
   return t;
 };
 function draw(){
   const selected=day.value||days[0];
   const matches=daily.filter(r=>(!player.value||r.player===player.value)&&(!route.value||r.route===route.value));
   const series=days.map(date=>{
     const rows=matches.filter(r=>r.day===date),t=totals(rows);
     return {date,rows,t,used:t.up+t.down,saved:t.reused+t.compressed};
   });
   const peak=Math.max(1,...series.map(x=>x.used+x.saved));
   const focusedDate=chart.contains(document.activeElement)?document.activeElement.dataset.date:null;
   chart.replaceChildren(...series.slice().reverse().map(({date,rows,t,used,saved})=>{
     const label=date+' · '+(rows.length?'实耗 '+bytes(used)+' · 节省 '+part(t):'无上报');
     const bar=div('mw-bar');
     for(const [cls,n] of [['mw-used',used],['mw-saved',saved]]){
       const seg=div(cls);seg.style.height=(100*n/peak)+'%';bar.append(seg);
     }
     const btn=el('button','',bar,el('span','',date.slice(5).replace('-','/')));
     btn.type='button';btn.title=label;btn.dataset.date=date;btn.setAttribute('aria-label',label);
     btn.setAttribute('aria-pressed',String(date===selected));
     btn.onclick=()=>{day.value=date===days[0]?'':date;draw();};
     return btn;
   }));
   if(focusedDate)Array.from(chart.children).find(btn=>btn.dataset.date===focusedDate)?.focus({preventScroll:true});
   const {rows,t,used,saved}=series.find(x=>x.date===selected);
   if(!rows.length){
     summary.replaceChildren(empty('这一天没有符合条件的上报记录。'));detail.replaceChildren();return;
   }
   const measured=t.covered!==null;
   const rate=t.covered+saved>0?(100*saved/(t.covered+saved)).toFixed(1)+'%':'—';
   summary.replaceChildren(div('meter-numbers',
     card('实际收发',bytes(used),'上行 '+bytes(t.up)+' · 下行 '+bytes(t.down)),
     card('已节省',part(t),measured?'缓存复用 '+bytes(t.reused)+' · 压缩 '+bytes(t.compressed):'需要 1.9.5.0 或更新版'),
     card('节省率',rate,measured?'可统计的实际收发 '+bytes(t.covered):'缺少节省记录')),
     measured&&t.covered<used?hint('* 有 '+bytes(used-t.covered)+' 来自旧版，仅计入实耗。'):'');
   const heads=['玩家','线路','实际收发','已节省','缓存复用','压缩'];
   const table=el('table','',el('thead','',el('tr','',...heads.map(h=>el('th','',h)))));
   const body=el('tbody','');
   for(const r of rows){
     const vals=[r.player,r.route,bytes(r.up+r.down),part(r),r.covered===null?'—':bytes(r.reused),r.covered===null?'—':bytes(r.compressed)];
     const tr=el('tr','',...vals.map((v,i)=>{
       const td=el('td','',v);td.dataset.label=heads[i];return td;
     }));
     body.append(tr);
   }
   table.append(body);detail.replaceChildren(table);
 }
 draw();
 const section=div('meter-daily',el('h3','','每日用量与节省'),hint('中国标准时间 · 最近 7 天 · 可同时筛选玩家和线路'),
   div('meter-filters',day,player,route),
   div('mw-key',el('span','','实际收发'),el('span','','已节省'),hint('点击日期查看明细')),
   chart,summary,detail,
   hint('只统计首次成功交付的缓存复用与压缩差额。节省率 = 已节省 ÷（可统计的实际收发 + 已节省）。降低视距、挂机和减少探测省下的数据无法直接测量，不计入。'));
 const refreshOptions=(control,values)=>{
   const entries=Object.entries(values),prev=control.value;
   if(entries.length===control.length&&entries.every(([k,v],i)=>control[i].value===k&&control[i].text===v))return;
   control.replaceChildren(...entries.map(([k,v])=>new Option(v,k)));
   control.value=Object.hasOwn(values,prev)?prev:'';
 };
 let signature=JSON.stringify([days,daily]);
 section.refreshData=next=>{
   const key=JSON.stringify([next.days,next.daily]);
   if(signature===key)return;
   signature=key;
   ({daily,days}=next);
   refreshOptions(player,choices('player','全部玩家'));
   refreshOptions(route,choices('route','全部线路'));
   refreshOptions(day,Object.fromEntries(days.map((d,i)=>[i?d:'',i?d:'今天 · '+d.slice(5)])));
   draw();
 };
 return section;
}
function meterStamp(t,day=false){
 if(!Number.isFinite(t)||t<=0)return '暂无记录';
 const s=backupTime(t);return day?s.slice(5):s.slice(11);
}
function mountTraffic(panel,initial,reported,refresh){
 let busy=false,cooldown=0,running=false,timer,lastGood=0,missed=false;
 const cards=new Map(),grid=div('meter-grid'),timeline=div('meter-clock'),result=hint('');
 const lists=div('meter-usage'),daily=div('meter-history');
 const sync=el('button','h-main','立即同步'),read=button('刷新看板',refresh);
 sync.type='button';sync.id='meter-sync';
 read.id='meter-read';read.title='读取服务器已有数据，不向平台发起余额查询';
 sync.title='向三家平台查询余额，每 60 秒可查一次';
 result.setAttribute('role','status');
 function countdown(){
   clearTimeout(timer);
   const left=Math.ceil((cooldown-Date.now())/1000);
   sync.disabled=busy||running||left>0;
   sync.textContent=busy||running?'同步中…':left>0?'立即同步（'+left+'s）':'立即同步';
   if(left>0)timer=setTimeout(()=>{if(panel.isConnected)countdown();},1000);
 }
 const freshness=el('span','meter-live'),batch=el('span'),platform=el('span');
 const silence=hint('');silence.hidden=true;silence.classList.add('meter-idle');
 timeline.append(freshness,platform,batch);
 function inspectAge(){
   const late=missed||Date.now()-lastGood>30000;
   freshness.classList.toggle('late',late);
   freshness.textContent=(late?'上次看板读取 ':'看板读取 ')+meterStamp(panel.readAt);
   freshness.title='中国标准时间 '+backupTime(panel.readAt)+(late?' · 等待新数据':' · 此页可见时约每 12 秒读取');
 }
 const tick=setInterval(()=>{if(!panel.closest('[hidden]')&&!document.hidden)inspectAge();},5000);
 panel.disposeMeter=()=>{clearTimeout(timer);clearInterval(tick);};
 panel.revision=0;
 const title=line(el('h3','','流量看板'),row(read,sync));
 title.classList.add('meter-head');
 const explain=el('a','','三个时间怎么看？');explain.href='#traffic-help';
 const policy=el('details','meter-note',el('summary','','统计口径与线路调度'),
   hint('看板读取时间和平台查询时间均为中国标准时间。平台每 30 分钟自动查询一次，手动同步间隔 60 秒。ME Frp 三地共享额度，OpenFrp 仅提供普通流量余额。'),
   hint('仅统计 1.9.3.0 起已上报的联机帧，含热备副本。短连接、未上报部分、握手与加密开销未计入。估算剩余为校准值减去上报量，实际扣费以平台为准。'),
   hint('低于 1 GiB 降低优先级，低于 256 MiB 尽量保留。估算耗尽仍可救急。停用后不再新选，现有主线等其他线路就绪再切换。'));
 panel.replaceChildren(title,timeline,result,
   el('p','h-hint','此页约每 12 秒读取一次，平台每 30 分钟查余额。签到后可点「立即同步」。 ',explain),
   silence,grid,policy,daily,lists);
 const valid=()=>panel.isConnected&&tab==='admin'&&!$('hub-reauth');
 async function send(op,body){
   if(!valid())return;
   if(busy||running){flash('正在更新流量，请稍后再操作。');return;}
   const manual=op==='traffic-sync';
   busy=true;panel.revision++;
   if(manual)result.textContent='正在向三家平台查询余额…';
   countdown();
   try{
     const data=await api(op,body);
     if(!valid())return;
     paint(data);
     panel.onWrite?.(data);
     if(!manual)flash('流量设置已保存，联机工具每 30 秒检查一次。');
   }catch(e){
     if(valid())result.textContent=e.name==='TimeoutError'?'查询超时，稍后将自动核对结果。':e.message;
   }finally{busy=false;panel.revision++;countdown();}
 }
 sync.onclick=()=>{if(!sync.disabled)send('traffic-sync',{});};
 const update=body=>send('traffic',body);
 panel.paintMeter=(data,revision,latestBatch)=>{
   if(!valid()||busy||!data||revision!==panel.revision||data.at<panel.readAt)return;
   reported=latestBatch;
   paint(data);
 };
 panel.missedRead=()=>{missed=true;inspectAge();};
 function paint(data){
 const job=data.manualSync;
 running=Boolean(job?.started&&!job.finished);
 cooldown=Date.now()+Math.max(0,(job?.retryAt||0)-data.at)*1000;
 countdown();
 missed=false;lastGood=Date.now();panel.readAt=data.at;inspectAge();
 const checked=data.pools.map(p=>p.sync?.checked).filter(Number.isFinite);
 const latest=checked.length?Math.max(...checked):null;
 const age=t=>meterStamp(t,!!t&&backupTime(t).slice(0,10)!==backupTime(data.at).slice(0,10));
 platform.textContent='最近查余额 '+age(latest/1000);
 batch.textContent='线路上报 '+age(reported/1000);
 const minutes=reported?Math.floor((data.at-reported/1000)/60):0;
 silence.hidden=!!reported&&minutes<2;
 silence.textContent=reported?'近 '+minutes+' 分钟没有新的联机上报，累计用量保持不变。':'最近 7 天没有收到联机工具的线路上报。';
 timeline.title='中国标准时间 · 余额按各平台最后一次成功查询校准，玩家上报来自联机工具';
 if(running)result.textContent='正在向三家平台查询余额…';
 else if(job?.finished){
   result.textContent='上次手动同步 '+age(job.finished)+' · '+data.pools.map(p=>
     p.pool+(job.results?.[p.pool]?' 已读取':' 未读到余额')).join('　');
 }else result.textContent='';
 const labels={pending:'待接入',normal:'正常',unknown:'按延迟选线',low:'节流',reserve:'尽量保留',off:'停用'};
 const results={signed:'签到成功',already:'已签到',login:'需重新授权',challenge:'待签到，需完成验证',unconfirmed:'签到未确认',unavailable:'接口暂不可用',manual:'签到需在官网确认',setup:'待授权余额查询'};
 const panels={'ME Frp':'https://www.mefrp.com/','樱花':'https://www.natfrp.com/user/','OpenFrp':'https://console.openfrp.net/'};
 for(const p of data.pools){
  const status=el('span','meter-status '+p.state,labels[p.state]);
  const box=div('meter-reading',line(b(p.pool),status),hint('估算剩余'),el('strong','',bytes(p.left)));
  const s=p.sync;
  if(p.balance>0){
   const bar=el('meter','');bar.min=0;bar.max=p.balance;bar.value=p.left;
   bar.setAttribute('aria-label',p.pool+' 估算剩余流量占校准余额的比例');box.append(bar);
  }
  box.append(div('meter-totals',div('',el('small','','今日'),b(bytes(p.today))),div('',el('small','','本月'),b(bytes(p.month)))));
  if(s){
   const stale=data.at*1000-s.checked>3600000;
   const match=s.observed===s.checked&&s.applied===p.at;
   box.append(hint('上次检查 '+age(s.checked/1000)+' · '+(results[s.result]||'待确认')),
     hint(s.observed?'平台读数 '+bytes(s.reading)+(s.observed===s.checked?'':' · '+age(s.observed/1000)):'尚未读到平台余额'));
   if(stale)box.append(b('超过一小时未检查，请核对同步任务。'));
   if(s.observed!==s.checked)box.append(b('本次未读到余额，保留上次估算。'));
   if(s.observed===s.checked&&!match)box.append(hint('本次保留了手动设置。'));
  }else box.append(hint('等待首次自动检查'));
  if(p.at&&p.balance!==null&&s?.applied!==p.at)box.append(hint('手动校准 '+age(p.at/1000)+' · '+bytes(p.balance)));
  const days=p.left===null||!p.recent?null:p.left/p.recent;
  const forecast=el('span','',days===null?'暂无估计':'约 '+(days>999?'999+':days.toFixed(1))+' 天');
  forecast.title='按最近 24 个整点时段用量估算';
  if(panels[p.pool]){
   const link=el('a','','官网签到 ↗');
   link.href=panels[p.pool];link.target='_blank';link.rel='noopener noreferrer';
   link.setAttribute('aria-label',p.pool+' 官网签到，在新标签页打开');
   box.append(div('meter-foot',forecast,link));
  }
  const current=cards.get(p.pool);
  if(current){
   const previous=current.card.firstElementChild;
   if(!previous.isEqualNode(box)){
     const focused=previous.contains(document.activeElement);
     previous.replaceWith(box);
     if(focused)box.querySelector('a')?.focus({preventScroll:true});
   }
   current.enabled=p.enabled;
   current.toggle.textContent=p.enabled?'暂停选线':'恢复选线';
   continue;
  }
  const item={enabled:p.enabled};
  const amount=input('当前余额','number');amount.min='0';amount.max='1048576';amount.step='any';
  const unit=select({GiB:'GiB',MiB:'MiB',GB:'GB',MB:'MB'},'GiB',()=>{});
  unit.setAttribute('aria-label','余额单位');
  const edit=el('details','',el('summary','','校准与调度'),
    hint('两次同步之间可手动校准。手填 0 会持续暂停，清除校准可解除。单独暂停选线后，自动同步不会恢复选线。'),
    form([amount,unit],'校准余额',async()=>{
      const balance=Math.round(amount.valueAsNumber*({GiB:1073741824,MiB:1048576,GB:1e9,MB:1e6})[unit.value]);
      if(!Number.isSafeInteger(balance)||balance<0)throw Error('请填写有效余额。');
      if(confirm(p.pool+' 的余额将重设为 '+bytes(balance)+'，确定吗？'))await update({pool:p.pool,balance});
    }));
  item.toggle=button(p.enabled?'暂停选线':'恢复选线',async()=>{
    if(confirm((item.enabled?'暂停':'恢复')+p.pool+' 的全部线路？'))await update({pool:p.pool,enabled:!item.enabled});
  });
  edit.append(row(button('清除校准',async()=>{if(confirm('清除 '+p.pool+' 余额估算？'))await update({pool:p.pool,balance:null});}),item.toggle));
  item.card=div('h-card',box,edit);cards.set(p.pool,item);grid.append(item.card);
 }
 const players=new Map(),routes=new Map();
 for(const [name,route,up,down] of data.rows){
   for(const [m,key] of [[players,name],[routes,route]]){
     const t=m.get(key)||[0,0];t[0]+=up;t[1]+=down;m.set(key,t);
   }
 }
 function usage(title,m){
   return el('details','meter-list',el('summary','',title+' · '+m.size),
     ...[...m].sort((a,b)=>b[1][0]+b[1][1]-a[1][0]-a[1][1]).map(([key,[up,down]])=>
       line(b(key),el('span','','↑ '+bytes(up)+'　↓ '+bytes(down)),b(bytes(up+down)))),
     m.size?null:hint('今日暂无新版工具的流量记录。'));
 }
 for(const [i,next] of [usage('今日玩家用量（全部线路）',players),usage('今日各线路用量',routes)].entries()){
   const live=lists.children[i];
   if(!live)lists.append(next);
   else{
     live.firstElementChild.textContent=next.firstElementChild.textContent;
     while(live.childElementCount>1)live.lastElementChild.remove();
     live.append(...Array.from(next.children).slice(1));
   }
 }
 if(data.daily){
   if(!daily.firstChild)daily.append(dailyTraffic(panel,data));
   else daily.firstChild.refreshData(data);
 }
 }
 paint(initial);
}

function renderConstruction(panel,data){
 const model=data.construction;
 if(!panel||!model||$('hub-reauth'))return;
 const people=model.players,selected=people.filter(p=>p.enabled).length;
 const online=people.filter(p=>p.enabled&&p.live).length;
 const buildStamp=model.at?'最近回执 '+backupTime(model.at):'等待游戏服回执';
 const signature=JSON.stringify([model.fresh,model.synced,model.revision,people]);
 if(panel.snapshot===signature){panel.querySelector('.build-time').textContent=buildStamp;return;}
 panel.snapshot=signature;
 const title=line(el('h3','','世吞施工模式'),b('已开启 '+selected+' 人 · '+(model.synced?'在线生效 '+online+' 人':model.fresh?'同步中':'等待回执')));
 panel.replaceChildren(title,line(b('施工视距上限 20 · 模拟半径 17'),el('span','build-time',buildStamp)),
   hint('设置随账号保留。选中的真人上线后自动加载，离线时暂停。建议将客户端渲染距离调至 20 或更高。'),
   hint('开机前确认 1225 个区块已就绪，按 F3 + G 核对边界。移动、离开或关闭前先停机。'));
 for(const p of people){
  const live=p.enabled&&model.synced&&p.live;
  const detail=live?'实际视距 '+live.view+' · 运算区块 '+live.readyChunks+' / 1225'+
    (live.readyChunks===1225?' 已就绪':' 加载中')+(live.view<20?' · 请调高渲染距离':''):
    !model.fresh?'实时数据已过期，等待游戏服回执':!model.synced?'同步中，等待游戏服确认':
    !p.enabled?'日常模式 · 视距上限 8 · 模拟半径 10':
    p.online===false?'离线 · 上线自动加载':p.online?'在线 · 等待加载回执':'在线状态待确认';
  const label=p.enabled?'关闭施工':'开启施工';
  const toggle=button(label,async()=>{
   if(!confirm('为 '+p.name+' '+label+'？'+(p.enabled?'请确认世吞已停机，额外加载范围会撤销。':'在线时会增加服务器负载和流量，离线后保留选择。')))return;
   const result=await api('construction',{name:p.name,enabled:!p.enabled,revision:model.revision});
   if(!panel.isConnected||$('hub-reauth'))return;
   panel.invalidate?.();
   renderConstruction(panel,result);
   flash('已保存 '+p.name+' 的设置，正在核对游戏服状态。');
  },p.enabled?'':'h-main');
  toggle.setAttribute('aria-label',p.name+' '+label);
  const info=div('build-detail',line(b(p.name),el('span','build-state',p.enabled?'已开启 · 视距 20 / 模拟 17':'未开启')),hint(detail));
  if(live){
   const meter=el('progress');meter.max=1225;meter.value=live.readyChunks;
   meter.setAttribute('aria-label',p.name+' 运算区块');info.append(meter);
  }
  panel.append(div('h-line build-player'+(p.enabled?' build-selected':''),info,toggle));
 }
 if(!people.length)panel.append(hint('暂无已绑定的白名单玩家。'));
}

function mountPlayerSettings(panel,area,initial){
 const job=div('role-job'),note=hint(''),list=div('role-people');
 job.setAttribute('role','status');
 panel.append(job,note,list);
 let timer,seq=0,lastData=initial,signature='',disposed=false,submitting=false,lastGood=Date.now();
 const alive=()=>!disposed&&panel.isConnected&&tab==='admin'&&!$('hub-reauth');
 const target=level=>level?'OP '+level+' 级':'普通玩家';
 function draw(data){
  lastData=data;
  const task=data.roleJob, busy=!!task&&['backup','applying'].includes(task.step);
  if(area)renderConstruction(area,data);
  const next=JSON.stringify([data.people,task,submitting]);
  if(next===signature)return;
  signature=next;
  job.hidden=!task;
  if(task){
   job.className='role-job role-'+task.step;
   job.replaceChildren(b(task.name+' → '+target(task.level)+' · '+({backup:'等待备份',applying:'正在应用',done:'已完成',failed:'未完成'}[task.step])),hint(task.message+' '+backupTime(task.at)));
  }
  list.replaceChildren();
  for(const p of data.people){
   const controls=row(),desc=div('role-person',b(p.name),hint((p.allowed?'已准入':'已停用')+' · '+target(p.level)+' · 设备 '+p.device));
   if(p.name!==state.me){
    if(p.allowed){
     const options={'0':'普通玩家','1':'1 级','2':'2 级 · 游戏指令','3':'3 级 · 管理权限'};
     const lvl=select(options,String(p.level),()=>{apply.disabled=blocked||Number(lvl.value)===p.level;});
     lvl.setAttribute('aria-label',p.name+' 权限');
     const blocked=busy||submitting;
     lvl.disabled=blocked;
     if(p.level===4)lvl.add(new Option('当前 4 级','4',true,true));
     const apply=button('应用',async()=>{
      const level=Number(lvl.value);
      if(level===p.level||blocked||submitting||level===4)return;
      if(!confirm('将 '+p.name+' 从 '+target(p.level)+' 改为 '+target(level)+'？备份通过后会自动应用。'))return;
      submitting=true;seq++;clearTimeout(timer);note.textContent='正在提交，请稍候…';draw(lastData);
      try{
       const result=await api('role',{name:p.name,change:'level'+level,before:p.level});
       if(!alive())return;
       note.textContent='';
       lastData={...lastData,roleJob:result.roleJob};
       $('hub-backups')?.reloadBackups?.();
      }catch(e){
       if(alive()){note.textContent=e.name==='TimeoutError'?'提交结果待核对，正在刷新，请勿重复提交。':e.message;flash(note.textContent);}
      }finally{
       submitting=false;
       if(alive()){draw(lastData);refresh();}
      }
     },'h-main');
     apply.disabled=true;
     controls.append(lvl,apply);
    }
    const change=p.allowed?'deny':'allow',label=p.allowed?'移出白名单':'恢复准入';
    const whitelist=button(label,async()=>{
     if(confirm('确定对 '+p.name+' 执行「'+label+'」？'))await save('role',{name:p.name,change},'已核对游戏服权限记录');
    },p.allowed?'h-danger':'');
    whitelist.disabled=busy||submitting;
    controls.append(whitelist);
   }else controls.append(b('服主 · 已保护'));
   list.append(line(desc,controls));
  }
 }
 function schedule(delay){clearTimeout(timer);if(!disposed)timer=setTimeout(refresh,delay);}
 function invalidate(){seq++;schedule(2200);}
 async function refresh(){
  if(!alive()||root.hidden||document.hidden||submitting||
     (panel.closest('[hidden]')&&(!area||area.closest('[hidden]'))))return;
  clearTimeout(timer);
  const n=++seq;
  try{
   const data=await api('player-settings');
   if(!alive()||n!==seq)return;
   if(note.dataset.retry){note.textContent='';delete note.dataset.retry;}
   lastGood=Date.now();
   draw(data);
  }catch(e){
   if(!alive()||n!==seq)return;
   note.textContent='暂时无法刷新，请稍后核对。';note.dataset.retry='1';
   if(area&&Date.now()-lastGood>14000){
    renderConstruction(area,{construction:{...lastData.construction,synced:false,fresh:false}});
   }
  }finally{if(n===seq&&alive())schedule(3000);}
 }
 if(area)area.invalidate=invalidate;
 const visible=()=>{if(!document.hidden)refresh();};
 document.addEventListener('visibilitychange',visible);
 panel.reloadPlayers=refresh;
 panel.disposePlayers=()=>{disposed=true;seq++;clearTimeout(timer);document.removeEventListener('visibilitychange',visible);};
 draw(initial);schedule(3000);
}

function mountAddons(panel){
 const targets={client:'玩家客户端',server:'仅服务端',both:'客户端和服务端'};
 const channel={release:'正式版',beta:'测试版',alpha:'预览版'};
 const label=i=>i.kind==='mod'?'模组':'材质包';
 const active=()=>panel.isConnected&&tab==='admin'&&!$('hub-reauth');
 const info=hint('正在读取资源列表…'),status=hint(''),installed=div('ad-installed'),drafts=div('ad-drafts');
 const kind=select({mod:'Fabric 模组',resourcepack:'材质包'},'mod',()=>{results.replaceChildren();searchStatus.textContent='';});
 const query=input('输入名称或关键词','text',80);query.required=false;kind.setAttribute('aria-label','资源类型');
 const results=div('ad-results'),searchStatus=hint('');
 const file=el('input');file.type='file';file.accept='.jar,.zip';file.multiple=true;file.hidden=true;
 const drop=el('button','ad-drop',b('拖入 JAR / ZIP 文件，或点击选择'),hint('支持多选 · 单个最多 96 MiB · 按内部信息识别类型和版本'));
 drop.type='button';
 const shelf=el('details','ad-shelf',el('summary','','搜索或上传资源'));
 const searchForm=form([kind,query],'搜索',()=>search(0));searchForm.classList.add('ad-search');
 shelf.append(searchForm,searchStatus,results,drop,file);
 status.setAttribute('role','status');searchStatus.setAttribute('role','status');
 let busy=false,current,searchId=0;
 const describe=i=>line(b(i.title),el('span','ad-pill',label(i)+' · '+bytes(i.size)));
 function meta(i){
   return hint([i.kind==='pack'?'资源格式 '+i.version:i.id+' · '+i.version,i.name,
     i.source?'Modrinth / '+i.source:'本地上传'].join('　'));
 }
 function error(e){return e.name==='TimeoutError'?'请求超时，请刷新列表核对结果。':e.message;}
 async function run(text,fn){
   if(!active()||busy)return;
   busy=true;status.textContent=text;
   panel.setAttribute('aria-busy','true');
   try{await fn();}
   catch(e){if(active())status.textContent=error(e);}
   finally{busy=false;panel.removeAttribute('aria-busy');}
 }
 function change(op,i,target){
   const install=op==='addon-apply',discard=op==='addon-discard';
   const action=install?'确认安装':discard?'丢弃待确认文件':'撤回资源';
   const dest=target||i.target;
   const server=dest==='server'||dest==='both'||i.previousServer;
   if(!confirm(action+'「'+i.title+'」？'+(dest?'\n范围 · '+targets[dest]:'')+
     (install&&i.replace?'\n将替换已发布的 '+i.replace+'，安装范围以本次选择为准。':'')+
     (discard?'':(server?'\n服务端文件立即变更，下次重启生效。':'')+
       (dest!=='server'||i.previousClient?'\n玩家下次一键进服时同步。':'')+
       (install&&i.kind==='mod'?'\n模组可运行代码。请确认你信任来源并已测试。':''))))return;
   return run('正在校验资源和前置…',async()=>{
     const data=await api(op,{sha:i.sha,revision:current.revision,...(target?{target}:{})});
     if(!active())return;
     draw(data);
     status.textContent=discard?'已丢弃。':(install?'已发布。':'已撤回。')+(server?'服务端下次重启生效。':'')+
       (dest!=='server'||i.previousClient?'玩家下次一键进服时同步。':'');
   });
 }
 function draft(i){
   const box=div('h-card',describe(i),meta(i));
   if(i.kind==='mod'){
     box.append(hint('Minecraft '+i.requirement+' · 必需前置 '+(i.depends.join('、')||'未声明')));
   }
   if(i.replace)box.append(hint('更新将替换 '+i.replace+'，并按本次选择调整安装范围。'));
   if(i.note)box.append(hint(i.note));
   const issue=el('p','ad-error');
   const selectTarget=select(Object.fromEntries(i.targets.map(t=>[t,targets[t]])),i.targets[0],check);
   selectTarget.setAttribute('aria-label','安装范围');
   const apply=button(i.replace?'确认更新':'确认安装',()=>change('addon-apply',i,selectTarget.value),'h-main');
   function check(){
     const selected=selectTarget.value==='both'?['client','server']:[selectTarget.value];
     const messages=[i.error,...selected.flatMap(t=>i.issues[t]||[])].filter(Boolean);
     issue.textContent=messages.join('；');issue.hidden=!messages.length;
     apply.disabled=messages.length>0;
   }
   check();
   box.append(issue,row(selectTarget,apply,button('丢弃',()=>change('addon-discard',i))));
   return box;
 }
 function draw(data){
   current=data;
   info.textContent='附加资源第 '+data.revision+' 版 · 已发布 '+data.items.length+' 项 · 待确认 '+data.drafts.length+' 项';
   drafts.replaceChildren();
   if(data.drafts.length)drafts.append(el('h4','','待确认'),...data.drafts.map(draft));
   installed.replaceChildren(...data.items.map(i=>div('ad-item',line(b(i.title),el('span','ad-pill',targets[i.target]),
      button('撤回',()=>change('addon-remove',i),'h-danger')),meta(i))));
 }
 function reload(){
   return run('正在核对清单…',async()=>{
     const data=await api('addon-list');
     if(active()){draw(data);status.textContent='';}
   });
 }
 async function stage(files){
   if(!files.length)return;
   return run('正在检查文件…',async()=>{
     let count=0;const errors=[];
     for(const f of files){
       if(!active())return;
       const remote=!!f.project;
       status.textContent=(remote?'正在从 Modrinth 下载并校验 ':'正在上传并识别 ')+f.name+'…';
       try{
         if(f.size>96*1024**2||!f.size)throw Error('文件须大于 0，且不超过 96 MiB。');
         const data=remote?await api('addon-fetch',{project:f.project,version:f.version})
            :await api('addon-upload',f);
         if(active()){draw(data);count++;}
       }catch(e){errors.push(f.name+' · '+error(e));}
     }
     if(!active())return;
     status.textContent=(count?'已暂存 '+count+' 项，请核对下方的版本和安装范围。':'')+errors.join('；');
     if(count&&!errors.length){shelf.open=false;status.scrollIntoView({block:'nearest'});}
   });
 }
 async function versions(p,box){
   const data=await api('addon-versions',{project:p.id});
   if(!box.isConnected)return;
   if(!data.versions.length){box.replaceChildren(hint('没有可用的 26.4 版本。'));return;}
   const list=select(Object.fromEntries(data.versions.map(v=>[v.id,(channel[v.channel]||v.channel)+' · '+v.version])),
     data.versions[0].id,showVersion);
   const detail=hint('');list.setAttribute('aria-label','选择版本');
   const selected=()=>data.versions.find(v=>v.id===list.value);
   function showVersion(){const v=selected();detail.textContent=v.name+' · '+bytes(v.size);}
   showVersion();
   box.replaceChildren(row(list,button('加入待确认',()=>stage([{...selected(),project:p.id,version:list.value}]),'h-main')),detail);
 }
 async function search(offset){
   const n=++searchId,category=kind.value,q=query.value.trim();
   searchStatus.textContent='正在搜索 Modrinth…';results.replaceChildren();
   try{
     const data=await api('addon-search',{query:q,kind:category,offset});
     if(n!==searchId||!active()||category!==kind.value)return;
     searchStatus.textContent=data.rows.length?'Modrinth · 26.4 · 第 '+(offset/8+1)+' 页':'没有匹配的 26.4 资源，可换用英文名称或直接上传。';
     for(const p of data.rows){
       const detail=div('ad-versions');
       const pick=button('选择版本',async()=>{
         detail.replaceChildren(hint('正在查询版本…'));
         try{await versions(p,detail);}catch(e){detail.replaceChildren(hint(error(e)));}
       });
       const source=el('a','',p.title+' ↗');
       source.href='https://modrinth.com/'+(p.project_type==='mod'?'mod':'resourcepack')+'/'+encodeURIComponent(p.id);
       source.target='_blank';source.rel='noopener noreferrer';
       results.append(div('ad-item',line(source,pick),hint(p.author+' · '+p.downloads.toLocaleString('zh-CN')+' 次下载'),hint(p.desc),detail));
     }
     if(offset||data.more)results.append(row(offset?button('上一页',()=>search(offset-8)):null,data.more?button('下一页',()=>search(offset+8)):null));
   }catch(e){if(n===searchId)searchStatus.textContent=error(e);}
 }
 drop.onclick=()=>file.click();
 file.onchange=()=>{stage(Array.from(file.files));file.value='';};
 for(const event of ['dragenter','dragover','dragleave','drop'])drop.addEventListener(event,e=>{
   e.preventDefault();e.stopPropagation();
   drop.classList.toggle('ad-over',event==='dragenter'||event==='dragover');
   if(event==='drop')stage(Array.from(e.dataTransfer.files));
 });
 panel.replaceChildren(line(el('h3','','模组与材质包'),button('刷新列表',reload)),info,
   hint('仅管理看板添加的资源。客户端由启动器同步，材质包默认关闭。服务端模组需重启才生效。'),
   shelf,status,drafts,installed);
 panel.refreshAddons=reload;
}

function iconFor(id){
 const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');
 svg.setAttribute('viewBox','0 0 16 16');svg.setAttribute('aria-hidden','true');
 const path=document.createElementNS(svg.namespaceURI,'path');
 path.setAttribute('d',ownerChapters[id][2]);path.setAttribute('fill-rule','evenodd');
 svg.append(path);return svg;
}
function lastBatch(data){
 const received=Object.values(data.routePlayers||{}).filter(Number.isFinite);
 return received.length?Math.max(...received):null;
}
function mountOverview(panel,initial,refresh){
 const summary=div('desk-summary');
 const badge=el('span','desk-badge'),online=el('strong'),stats=div('desk-stats');
 const title=div('desk-banner',div('',badge,online,stats));
 const words=input('发布到游戏聊天和网页','text',140);
 const publish=section('发布公告',form([words],'发布公告',async()=>{
  if(confirm('将这条公告同时发到游戏聊天和网页？'))await save('notice',{text:words.value},'公告已发出');
 }));
 const maintenance=section('服务器维护');
 const events=div('desk-events'),logs=el('pre');
 const more=el('details','desk-more',el('summary','','断线记录与控制台'),events,
   hint('最近 10 条断线与重启记录按中国标准时间显示。下方为 UTC 原日志摘要，已省略聊天、凭证和地址。'),logs);
 const sync=button('刷新',refresh);
 panel.append(line(el('h3','','管理总览'),sync),title,summary,div('desk-tools',publish,maintenance),more);
 const tiles={};
 for(const [id,label] of [['traffic','今日流量'],['backups','最近备份'],['construction','施工模式']]){
   if(id==='traffic'&&!initial.traffic||id==='construction'&&!initial.construction)continue;
   const link=handLink(id),amount=el('strong'),note=el('small');
   tiles[id]={amount,note};
   link.replaceChildren(row(iconFor(id),b(label)),amount,note);summary.append(link);
 }
 function tile(id,amount,note){
   const t=tiles[id];if(!t)return;
   t.amount.textContent=amount;t.note.textContent=note;
 }
 let scheduled,logKey;
 return data=>{
   const p=state.pulse||{};
   badge.textContent=!state.ready?'等待游戏服采样':p.paused?'空服暂停':'服务器运行中';
   badge.dataset.quiet=String(!state.ready||!!p.paused);
   online.textContent=state.ready?state.players.filter(x=>x.online).length+' 人在线':'在线状态暂不可用';
   stats.replaceChildren(el('span','','TPS '+(p.paused?'暂停':value(p.tps,1))),el('span','','MSPT '+value(p.mspt,1)+' ms'));
   if(data.traffic){
     const used=data.traffic.rows.reduce((acc,r)=>acc+r[2]+r[3],0);
     const t=lastBatch(data);
     tile('traffic',bytes(used),t?'最近上报 '+meterStamp(t/1000):'全部线路 · 暂无上报');
   }
   const snap=data.backups?.records?.[0];
   tile('backups',snap?stamp(snap.started||snap.at):'暂无备份',
    data.backups?.restoring?'正在回档':data.backups?.state==='running'?'正在备份':snap?'已校验 · '+bytes(snap.size):'查看备份状态');
   if(data.construction){
     const list=data.construction.players.filter(x=>x.enabled);
     tile('construction',list.length+' 人开启',data.construction.synced?'在线生效 '+list.filter(x=>x.live).length+' 人':'等待游戏服回执');
   }
   if(scheduled!==!!data.maintenance){
     scheduled=!!data.maintenance;
     maintenance.replaceChildren(el('h3','','服务器维护'),
       line(b(scheduled?'已预约重启':'未预约重启'),button(scheduled?'取消维护':'预约安全重启',()=>{
         if(confirm(scheduled?'取消排队中的重启？':'连续无人 60 秒后先备份，确认无人后重启。是否预约？'))
            return save(scheduled?'cancel':'schedule',{},scheduled?'已取消':'已预约无人重启');
       })),hint('连续无人 60 秒后先备份，再确认无人后重启。'));
   }
   const key=JSON.stringify([data.events,data.console]);
   if(key!==logKey){
     logKey=key;
     events.replaceChildren(...data.events.slice(-10).reverse().map(x=>line(stamp(x[0]),x[1])));
     if(!data.events.length)events.append(hint('开始记录后暂无事件。'));
     logs.textContent=data.console.join('\n')||'暂无记录';
   }
 };
}
function mountInvites(panel){
 const code=div('h-card');code.hidden=true;
 const codes=el('details',''),caption=el('summary'),list=div('');
 codes.append(caption,list);
 const create=button('生成一个',async()=>{
   const result=await api('issue',{});
   if(!panel.isConnected||panel.closest('[hidden]'))return;
   code.hidden=false;
   code.replaceChildren(line(el('code','',result.code),button('复制',async()=>{
     await navigator.clipboard.writeText(result.code);flash('已复制');
   })),hint('编号 '+result.key+' · 离开本栏后不会再显示原码。'));
   desk?.refresh();
 },'h-main');
 panel.append(el('h3','','邀请码'),line(hint('每位新成员使用一个专属邀请码。请私下转交，不要发到公告。'),create),code,codes);
 let keys;
 panel.forgetCode=()=>{code.replaceChildren();code.hidden=true;};
 return data=>{
   const next=JSON.stringify(data.codes);
   if(keys===next)return;
   keys=next;
   caption.textContent='未使用的邀请码 · '+data.codes.length;
   list.replaceChildren(...data.codes.map(key=>line('编号 '+key,button('撤销',async()=>{
     if(confirm('确认撤销此未使用的邀请码？'))await save('revoke',{key},'已撤销');
   },'h-danger'))));
 };
}
// Retain form inputs between admin sections, but tear down all private UI on expiry.
async function admin(){
 const revision=viewRevision;
 view.append(hint('正在读取管理信息…'));
 try{
  const initial=await api('admin');
  if(revision!==viewRevision||tab!=='admin'||!state?.admin)return;
  const nav=el('nav','desk-nav'),body=div('desk-body'),warning=div('desk-warning');
  nav.setAttribute('aria-label','管理栏目');
  warning.setAttribute('role','status');warning.hidden=true;
  const navBox=div('desk-side',nav,hint('管理授权有效期 1 小时'));
  const back=el('a','','‹ 生存手册');back.href='#hub';
  const mobile=div('desk-mobile',back,b('服主管理'));
  const shell=div('desk',mobile,navBox,body);
  view.replaceChildren(shell);body.append(warning);
  const pages={},links={};
  for(const [id,[title,short]] of Object.entries(ownerChapters)){
   if((id==='construction'&&!initial.construction)||(id==='traffic'&&!initial.traffic))continue;
   const link=handLink(id);
   link.setAttribute('aria-label',title);link.title=title;
   link.replaceChildren(iconFor(id),el('span','desk-long',title),el('span','desk-short',short));
   nav.append(link);links[id]=link;
   const page=el('section','desk-page');page.dataset.area=id;page.hidden=true;
   page.setAttribute('aria-label',title);body.append(page);pages[id]=page;
  }
  let active,latest=initial,started=false,routeStarted=false,assetsStarted=false;
  let poll,disposed=false,reading=false,queued=false;
  const valid=()=>!disposed&&revision===viewRevision&&shell.isConnected;
  const visible=()=>valid()&&!document.hidden&&!root.hidden;
  const archives=div('h-section');archives.id='hub-backups';pages.backups.append(archives);
  const addons=div('h-section');addons.id='hub-addons';pages.addons.append(addons);
  const area=pages.construction;
  if(area)area.id='hub-construction';
  const meter=pages.traffic;
  if(meter)meter.id='hub-traffic';
  const people=section('白名单与权限',hint('应用 OP 等级时先核对 5 分钟内的备份，必要时自动备份。移出白名单会断开连接。'));
  people.id='hub-permissions';pages.permissions.append(people);
  const routes=routePanel(initial);pages.routes.append(routes);
  const overview=mountOverview(pages.overview,initial,refresh);
  const invites=mountInvites(pages.invites);
  const delay=()=>['traffic','overview'].includes(active)?12000:30000;
  function schedule(ms=delay()){
   clearTimeout(poll);
   if(visible())poll=setTimeout(refresh,ms);
  }
  function pause(){
   clearTimeout(poll);
   archives.pauseBackups?.();
   pages.invites.forgetCode();
  }
  function dispose(){
   disposed=true;pause();
   meter?.disposeMeter?.();routes.disposeRoutes?.();
   archives.disposeBackups?.();people.disposePlayers?.();
   document.removeEventListener('visibilitychange',visibility);
  }
  clean=dispose;
  async function refresh(){
   if(!visible())return;
   if(reading){queued=true;return;}
   reading=true;clearTimeout(poll);
   const meterVersion=meter?.revision;
   let failed=false;
   try{
    // This request reads the server snapshot only. It never starts a provider lookup.
    const data=await api('admin');
    if(!valid())return;
    warning.hidden=true;warning.replaceChildren();
    if(meter&&data.traffic&&(meterVersion!==meter.revision||data.traffic.at<meter.readAt)){
      data.traffic=latest.traffic;
      data.routePlayers=latest.routePlayers;
    }
    latest=data;overview(data);invites(data);
    meter?.paintMeter?.(data.traffic,meterVersion,lastBatch(data));
   }catch(e){
    if(!valid())return;
    failed=true;
    warning.hidden=false;
    warning.replaceChildren(el('span','','看板读取失败，保留上次数据。5 秒后重试。'),button('重试',refresh));
    meter?.missedRead?.();
   }finally{
    reading=false;
    if(valid()){schedule(queued?0:failed?5000:delay());queued=false;}
   }
  }
  function select(id){
   if(!valid())return;
   const first=!started;
   if(!pages[id])id='overview';
   for(const key of Object.keys(pages)){
    pages[key].hidden=key!==id;
    if(key===id)links[key].setAttribute('aria-current','page');
    else links[key].removeAttribute('aria-current');
   }
   if(active!==id){clearTimeout(timer);msg.textContent='';}
   if(id!=='invites')pages.invites.forgetCode();
   if(id!=='backups')archives.pauseBackups?.();
   active=id;started=true;sectionTitle();
   if(!visible())return;
   if(id==='addons'&&!assetsStarted){assetsStarted=true;mountAddons(addons);}
   if(id==='routes'&&!routeStarted){routeStarted=true;routes.loadRoutes?.();}
   if(id==='backups')archives.reloadBackups();
   if(id==='permissions'||id==='construction')people.reloadPlayers();
   if(first)schedule();else refresh();
  }
  function visibility(){
   if(!visible()){clearTimeout(poll);return;}
   select(active);
  }
  document.addEventListener('visibilitychange',visibility);
  mountBackups(archives,initial.backups);
  mountPlayerSettings(people,area,initial);
  if(meter){
   meter.onWrite=traffic=>{latest={...latest,traffic};overview(latest);};
   mountTraffic(meter,initial.traffic,lastBatch(initial),refresh);
  }
  invites(initial);overview(initial);
  desk={select,refresh,pause,paintOverview:()=>overview(latest)};
  select(handbookPath().area);
 }catch(e){
  if(revision===viewRevision&&tab==='admin'&&state?.admin&&!$('hub-reauth')){
   clean();desk=null;
   view.replaceChildren(hint(e.message),button('重试',()=>show('admin')));
  }
 }
}
document.addEventListener('friendsmc-page',()=>{
 if(!member||!state)return;
 if(root.hidden){desk?.pause();return;}
 const target=handbookPath();
 if(target.page!==tab)show(target.page);
 else if(tab==='admin')desk?.select(target.area);
 else if(tab==='world')drawmap();
 sectionTitle();
 if(!document.hidden&&Date.now()-last>10000)update();
});
document.addEventListener('friendsmc-locked',lock);
document.addEventListener('friendsmc-authorized',e=>{
 member=e.detail;
 renewing=member.area==='admin'?member:null;
 update(false,member.area);
});
$('hub-retry').onclick=()=>update();
document.addEventListener('friendsmc-skin-changed',()=>update(tab==='rank'));
setInterval(()=>{if(member&&!document.hidden&&Date.now()-last>10500)update();},12000);
document.addEventListener('visibilitychange',()=>{if(member&&!document.hidden&&Date.now()-last>10000)update();});
})();
