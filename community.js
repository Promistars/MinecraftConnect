(() => {
'use strict';
const $=id=>document.getElementById(id), root=$('hub'), view=$('hub-view'), msg=$('hub-msg');
let state, tab='world', metric='play', who, chart='tps', working=false, timer, clean=()=>{}, last=0;
const dims={overworld:'主世界',the_nether:'下界',the_end:'末地'};
const labels={play:'游玩时长',mined:'挖掘方块',distance:'移动距离',kills:'生物击杀',deaths:'死亡次数',achievements:'进度'};
const charts={tps:['TPS',1],mspt:['每刻耗时 · ms',2],heap:['堆内存 · MiB',3],gc:['GC 累计 · ms',4],chunk:['区块峰值 · ms',5],relay1:['线路一 · ms',6],relay2:['线路二 · ms',7],relay3:['线路三 · ms',8]};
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
const url=op=>'/mc?hub='+op;
async function api(op,body){
 const opts={cache:'no-store',credentials:'same-origin'};
 if(body!==undefined)Object.assign(opts,{method:'POST',headers:{'X-FriendsMC-Action':'1'},body:body instanceof Blob?body:JSON.stringify(body)});
 const r=await fetch(url(op),opts);
 if(r.status===401){lock();throw Error('请点击「用联机工具授权」。');}
 if(r.status===403 && state?.admin && tab==='admin'){
  renewAdmin();
  throw Error('管理授权已过期。重新授权后请再次确认操作。');
 }
 if(!r.ok){const t=await r.text();throw Error(t.length<110&&!t.includes('<')?t:'操作未完成，请稍后再试。');}
 return r.json();
}
function lock(){
 clean();state=null;view.replaceChildren();$('hub-who').replaceChildren();$('hub-content').hidden=true;$('hub-locked').hidden=false;
 $('hub-photo').close();$('hub-photo').querySelector('img').removeAttribute('src');
}
async function update(force=false,authArea=''){
 if(working){if(force||authArea)setTimeout(()=>update(force,authArea),350);return;}
 working=true;
 try{
  const old=state;state=await api('state');last=Date.now();
  // Opening the map adds height above the wardrobe. Preserve the visible
  // section at render time, including any scrolling done while pairing.
  const wardrobe=$('community');
  const anchor=authArea==='closet'?wardrobe:root;
  const top=anchor.getBoundingClientRect().top;
  $('hub-locked').hidden=true;$('hub-content').hidden=false;
  const me=state.players.find(p=>p.name===state.me);
  $('hub-who').replaceChildren(...(me?[face(me)]:[]),state.me+(state.admin?' · 服主':''));
  if(!old||old.me!==state.me||old.admin!==state.admin||force||tab==='status')show(tab);
  else if(authArea && tab==='admin' && $('hub-reauth')){
   if(view.querySelector('.h-section')){
    $('admin-renew').remove();
    flash('管理授权已更新，请再次确认刚才的操作。');
   }else show('admin');
  }
  else if(tab==='world')drawmap();
  if(!old && authArea && authArea!=='ticket' && top<innerHeight){
   const moved=anchor.getBoundingClientRect().top-top;
   if(Math.abs(moved)>=1)window.scrollBy({top:moved,behavior:'instant'});
  }
 }catch(e){if(state)flash('暂时无法更新手册，保留上次数据。');else if(authArea)flash('暂时无法读取手册，请检查网络后刷新本页。');}
 finally{
  working=false;
  document.dispatchEvent(new CustomEvent('friendsmc-handbook-ready',{detail:authArea}));
 }
}
async function save(op,data,result='已保存'){
 await api(op,data);await update(true);flash(result);
}
function show(k){
 clean();clean=()=>{};tab=k;
 const tabs={world:'世界地图',rank:'玩家榜',pins:'坐标',photos:'相册',news:'公告',status:'服况'};
 if(state.admin)tabs.admin='服主管理';
 if(!Object.hasOwn(tabs,k))tab='world';
 $('hub-tabs').replaceChildren(...Object.keys(tabs).map(id=>{
  const a=button(tabs[id],()=>show(id));a.setAttribute('aria-pressed',id===tab);return a;
 }));
 view.replaceChildren();({world,rank,pins,photos,news,status,admin})[tab]();
}
const spawn=[0,0];
let center=[...spawn],scale=.64,drawmap=()=>{};
function world(){
 const map=div('h-map'),canvas=el('canvas'),ctx=canvas.getContext('2d'),coord=div('h-coord');
 canvas.setAttribute('aria-label','主世界地图，可拖动，用滚轮或加减按钮缩放');map.append(canvas,coord);
 const images=new Map();let raf,drag;
 function draw(){
  const w=canvas.clientWidth,h=canvas.clientHeight;if(!w||!h)return;
  const px=Math.min(2,window.devicePixelRatio||1);
  canvas.width=w*px;canvas.height=h*px;ctx.scale(px,px);ctx.imageSmoothingEnabled=false;
  const X=x=>Math.round(w/2+(x-center[0])*scale),Z=z=>Math.round(h/2+(z-center[1])*scale);
  for(const [rx,rz,v] of state.atlas.tiles||[]){
   const x=X(rx*512),z=Z(rz*512),x1=X(rx*512+512),z1=Z(rz*512+512);
   if(x>w||z>h||x1<0||z1<0)continue;
   const src=url('tile&x='+rx+'&z='+rz+'&v='+v);
   if(!images.has(src)){const img=new Image();images.set(src,img);img.onload=drawmap;img.src=src;}
   const img=images.get(src);if(img.complete&&img.naturalWidth)ctx.drawImage(img,x,z,x1-x,z1-z);
  }
  function marker(x,z,t,color){
   const left=X(x),top=Z(z);
   if(left<0||top<0||left>w||top>h)return;
   ctx.font='bold 12px "Microsoft YaHei",sans-serif';ctx.textAlign='center';
   const tw=ctx.measureText(t).width+12;
   ctx.fillStyle='#173531ed';ctx.fillRect(left-tw/2,top-31,tw,21);ctx.fillRect(left-6,top-6,12,12);
   ctx.fillStyle=color;ctx.fillRect(left-4,top-4,8,8);ctx.fillText(t,left,top-16);
  }
  marker(...spawn,'出生点','#ffd6df');
  state.board.pins.filter(p=>p.world==='overworld').forEach(p=>marker(p.x,p.z,p.title,'#ffe18d'));
  state.players.forEach(p=>{if(p.position?.dimension==='minecraft:overworld')marker(p.position.x,p.position.z,p.name,'#a8f3cd');});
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
 const zoomers=row(button('−',()=>zoom(.7)),button('＋',()=>zoom(1.45)),button('出生点',()=>{center=[...spawn];scale=.75;drawmap();}));
 const share=state.board.share.includes(state.me);
 view.append(line(b('主世界 · 北 ↑'),zoomers),map,
   line(hint('拖动探索，滚轮缩放。地形取自已保存区块，深色格为无数据区域。'),button(share?'停止共享我的位置':'向队友共享我的位置',()=>{
   if(!share&&!confirm('允许已认证的队友在地图上查看你在线时的主世界位置？可随时关闭。'))return;
    return save('share',{on:!share},share?'已停止共享位置':'已向队友共享位置');
   })),hint('地形扫描 '+stamp(state.atlas.at)+' · 玩家位置默认隐藏。坐标标记仅用于查看。'));
 const obs=new ResizeObserver(drawmap);obs.observe(canvas);drawmap();
 clean=()=>{obs.disconnect();cancelAnimationFrame(raf);images.forEach(i=>i.onload=null);drawmap=()=>{};};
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
  view.append(line(div('',b(item.title),hint(dims[item.world]+' · '+xyz+' · '+item.by)),
    row(item.world==='overworld'?button('定位',()=>{center=[item.x,item.z];scale=1.6;show('world');}):null,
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
 if(!state.board.notices.length)view.append(empty('暂无公告'));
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
 ...['线路一','线路二','线路三'].map(n=>card(n,Number.isFinite(state.routes[n])?state.routes[n]+' ms':'未响应','服务器回环'))),
 hint('线路数值是服务器经各节点返回本服的 TLS 握手耗时。你电脑到服务器的实测延迟请看联机工具。'),plot());
}
function renewAdmin(){
 if($('hub-reauth'))return;
 const action=el('button','h-main','重新授权');
 action.type='button';action.id='hub-reauth';action.dataset.mcAuth='admin';
 const status=div('auth-status');status.id='admin-auth-status';status.setAttribute('role','status');
 const panel=div('h-card',row(b('管理授权已过期'),action),status);
 panel.id='admin-renew';
 if(view.querySelector('.h-section'))view.append(panel);
 else view.replaceChildren(panel);
}
async function admin(){
 view.append(hint('正在读取管理信息…'));
 try{
  const a=await api('admin');if(tab!=='admin'||!state)return;
  const backups=a.backups.records||[], words=input('游戏和网页同时发布','text',140);
  view.replaceChildren();
  const code=div('h-card');code.hidden=true;
  const reload=button('刷新',()=>show('admin'));
  view.append(section('服务器管理',line(hint('仅服主可用。管理授权有效期为 15 分钟，过期后可在这里重新授权。'),reload),
    form([words],'发布公告',async()=>{if(confirm('发到游戏聊天和公告栏？'))await save('notice',{text:words.value},'公告已发出');}),
    line(b(a.maintenance?'已预约维护':'无人维护'),button(a.maintenance?'取消维护':'预约安全重启',()=>{
      if(confirm(a.maintenance?'取消排队中的重启？':'连续无人 60 秒后先备份，再确认无人并重启，确定安排？'))return save(a.maintenance?'cancel':'schedule',{},a.maintenance?'已取消':'已预约无人重启');
    })),
    hint('正常手动停服会保持关闭。异常退出时守护器会在 10 分钟内最多尝试 3 次。')));
  const archives=el('details','',el('summary','','查看已校验的备份 · '+backups.length),
    ...backups.map(x=>line(stamp(x.at),value(x.size/1048576)+' MiB')));
  view.append(section('整服备份',line(div('',b('最近备份 '+stamp(backups[0]?.at)),hint(({failed:'上次备份失败',running:'正在备份并校验',waiting:'已排队',ready:'每 6 小时备份 · 保留最近 12 份'})[a.backups.state]||'等待状态')),
    button('立即备份',()=>save('backup',{},'备份已提交，稍后刷新查看结果。'))),archives));
  const codes=el('details','',el('summary','','未使用的邀请码 · '+a.codes.length));
  for(const key of a.codes)codes.append(line('编号 '+key,button('撤销',async()=>{
   if(confirm('确认撤销此未使用的邀请码？'))await save('revoke',{key},'已撤销');},'h-danger')));
  view.append(section('邀请码',line(hint('生成的原码只显示一次。下方编号用于核对与撤销。'),button('生成一个',async()=>{
    const result=await api('issue',{});code.hidden=false;
    code.replaceChildren(line(el('code','',result.code),button('复制',async()=>{await navigator.clipboard.writeText(result.code);flash('已复制');})),hint('编号 '+result.key+' · 刷新或离开本页后不再显示原码。刷新后可撤销。'));
   })),code,codes));
  const people=section('白名单与权限',hint('设备指纹来自当前绑定记录。调整 OP 前会核对近期备份，移出白名单会断开连接。'));
  for(const p of a.people){
   const controls=row(),desc=div('',b(p.name),hint((p.allowed?'已准入':'已停用')+' · '+(p.level?'OP '+p.level:'普通玩家')+' · 设备 '+p.device));
   if(p.name!==state.me){
    const send=async(change,label)=>{if(confirm('确定对 '+p.name+' 执行「'+label+'」？'))await save('role',{name:p.name,change},'已核对游戏服权限记录');};
    if(p.allowed){
     const lvl=select({'0':'普通玩家','1':'1 级','2':'2 级 · 游戏指令','3':'3 级 · 管理权限'},String(p.level),()=>{});
     controls.append(lvl,button('应用',()=>send('level'+lvl.value,'权限改为 '+lvl.value+' 级')));
    }
    controls.append(button(p.allowed?'移出白名单':'恢复准入',()=>send(p.allowed?'deny':'allow',p.allowed?'移出白名单':'恢复准入'),p.allowed?'h-danger':''));
   }else controls.append(b('服主 · 已保护'));
   people.append(line(desc,controls));
  }
  view.append(people,section('最近的断线与重启',...a.events.slice(-10).reverse().map(x=>line(stamp(x[0]),x[1])),
   a.events.length?null:hint('开始记录后暂无事件。')),section('控制台摘要',hint('只读 · 原日志时间为 UTC。省略聊天、凭证和地址。'),el('pre','',a.console.join('\n')||'暂无记录')));
 }catch(e){if(tab==='admin' && state?.admin && !$('hub-reauth'))view.replaceChildren(hint(e.message),button('重试',()=>show('admin')));}
}
document.addEventListener('friendsmc-authorized',e=>update(false,e.detail));
document.addEventListener('friendsmc-skin-changed',()=>update(tab==='rank'));
update();
setInterval(()=>{if(state&&!document.hidden&&Date.now()-last>10500)update();},12000);
document.addEventListener('visibilitychange',()=>{if(!document.hidden&&Date.now()-last>10000)update();});
})();
