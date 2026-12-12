(() => {
  const el = id => document.getElementById(id);
  const panel = el('closet-panel'), grid = el('closet-grid');
  const file = el('skin-file'), model = el('skin-model'), save = el('skin-save');
  const wear = el('skin-wear'), drop = el('skin-delete');
  const notice = msg => { el('closet-notice').textContent = msg; };
  const ticket=/^#closet=([0-9a-f]{64})$/.exec(location.hash);
  if (ticket) history.replaceState(null,'','/mc#community');
  let items = [], chosen, local, busy = false, viewer, library, selection = 0, owner;
  const endpoint = op => '/mc?closet=' + op;
  async function api(op, body) {
    const r = await fetch(endpoint(op), {method:body===undefined?'GET':'POST',body,cache:'no-store'});
    if (r.status===401) {
      panel.hidden = true;
      el('closet-login').hidden = false;
      el('closet-version').hidden = false;
      el('closet-help').textContent = '请重新使用 Windows 联机工具授权。';
      throw Error('授权已过期或设备已换绑，请重新授权。');
    }
    if (!r.ok) {
      const text = await r.text();
      throw Error(text.length<100 && !text.includes('<') ? text : '暂时无法处理，请稍后重试。');
    }
    return r.json();
  }
  async function refresh() {
    if (document.hidden) return;
    const count = el('online-count'), people = el('players');
    try {
      const data = await api('online');
      count.textContent = '在线玩家  ' + data.players.length + ' / ' + data.limit;
      people.replaceChildren();
      if (!data.players.length) people.textContent = '还没有人在线';
      for (const p of data.players) {
        const tag = document.createElement('span'), img = new Image();
        tag.className = 'player'; img.src = p.face; img.alt = '';
        tag.append(img,document.createTextNode(p.name)); people.append(tag);
      }
    } catch { count.textContent = '在线状态暂时不可用'; people.replaceChildren(); }
  }
  function sync() {
    save.disabled = busy || !local;
    wear.disabled = busy || !chosen || chosen.active;
    wear.textContent = chosen?.active ? '正在穿' : '穿上这件';
    drop.disabled = busy || !chosen || chosen.active || chosen.builtin;
    file.disabled = busy;
    model.disabled = busy || !local;
    for (const b of grid.children) {
      b.disabled = busy; b.setAttribute('aria-pressed',String(b.dataset.id===chosen?.id));
    }
  }
  function loadLib() {
    if (!library) library = new Promise((resolve,reject) => {
      const script = document.createElement('script');
      script.src = endpoint('viewer'); script.onload=resolve; script.onerror=reject;
      document.head.append(script);
    });
    return library;
  }
  async function show(img,type) {
    const token = ++selection;
    try {
      await loadLib();
      if (token!==selection) return;
      if (!viewer) {
        const canvas = el('skin-preview');
        viewer = new skinview3d.SkinViewer({canvas,width:canvas.clientWidth||220,height:canvas.clientHeight||280});
        viewer.controls.enablePan = false;
        viewer.controls.enableZoom = false;
        viewer.playerObject.rotation.y = -.32;
        new ResizeObserver(() => {
          if (canvas.clientWidth) viewer.setSize(canvas.clientWidth,canvas.clientHeight);
        }).observe(canvas);
      }
      await viewer.loadSkin(img,{model:type==='slim'?'slim':'default'});
      el('preview-hint').textContent = '拖动旋转 · '+(type==='slim'?'细臂':'宽臂');
    } catch { el('preview-hint').textContent = '预览加载失败，请开启浏览器硬件加速并刷新'; }
  }
  function select(item) {
    file.value=''; local=null; chosen=item;
    model.value=item?.model||'classic'; sync();
    if (item) show(item.image,item.model);
    else { ++selection; viewer?.loadSkin(null); el('preview-hint').textContent='选择皮肤后拖动旋转'; }
  }
  async function list(preferred,renew=false) {
    const data = await api('list');
    const keep=renew && data.name===owner;
    if (keep && !local) preferred=chosen?.id;
    owner=data.name;
    panel.hidden=false; el('closet-login').hidden=true; el('closet-version').hidden=true;
    el('closet-help').textContent=data.name+' · 已通过设备验证';
    items=data.items; grid.replaceChildren();
    if (!items.length) grid.textContent='衣柜还是空的，先选一张皮肤吧。';
    for (const item of items) {
      const b=document.createElement('button'), c=document.createElement('canvas');
      c.width=c.height=8;c.className='skin-face';b.className='plain';b.dataset.id=item.id;
      item.image=new Image();
      item.image.onload=()=>{
        const ctx=c.getContext('2d');
        for (const x of [8,40]) ctx.drawImage(item.image,x,8,8,8,0,0,8,8);
      };
      item.image.src=endpoint('image&id='+item.id);
      b.append(c,document.createTextNode(item.name+(item.builtin?' · 内置':'')+(item.active?' · 已穿':'')));
      b.onclick=()=>{notice('');select(item);};grid.append(b);
    }
    if (keep && local) return;
    const item=items.find(x=>x.id===preferred)||items.find(x=>x.active)||items[0];
    if (item) await item.image.decode();
    select(item);
    if (data.job?.running && !preferred) await monitor(data.job);
  }
  async function run(fn) {
    if (busy) return;
    busy=true; sync(); notice('');
    try { await fn(); } catch(e) { notice(e.message); }
    finally {busy=false;sync();}
  }
  file.onchange=()=>run(async()=>{
    const upload=file.files[0];
    if (!upload) return;
    local=null;chosen=null;
    if (upload.size>262144 || upload.type!=='image/png') throw Error('请选择 256 KB 以内的 PNG 文件。');
    const img=new Image(),url=URL.createObjectURL(upload);
    try {img.src=url;await img.decode();} finally {URL.revokeObjectURL(url);}
    if (img.naturalWidth!==64||img.naturalHeight!==64) throw Error('需要 64 × 64 的皮肤图片。');
    local={img,upload};await show(img,model.value);
  });
  model.onchange=()=>{if(local)show(local.img,model.value);};
  save.onclick=()=>run(async()=>{
    const name=local.upload.name.replace(/\.png$/i,'').trim().slice(0,24)||'新皮肤';
    const result=await api('upload&model='+model.value+'&name='+encodeURIComponent(name),local.upload);
    await list(result.id);notice('已存入衣柜，点击「穿上这件」应用。');
  });
  wear.onclick=()=>run(async()=>{
    notice('正在检查签名…');
    await monitor(await api('wear&id='+chosen.id,''));
  });
  async function monitor(job) {
    while(job.running) {
      notice(job.message);
      await new Promise(r=>setTimeout(r,1500));
      job=await api('progress');
    }
    if(job.ok) {await list(job.id);refresh();document.dispatchEvent(new Event('friendsmc-skin-changed'));}
    notice(job.message||'请刷新查看当前皮肤。');
  }
  drop.onclick=()=>{if(confirm('从衣柜移除这件皮肤？')) run(async()=>{await api('delete&id='+chosen.id,'');await list();});};
  // Only the challenge goes to the launcher. The polling secret stays in this tab.
  let pending;
  function authPost(op,body) {
    return fetch(endpoint(op),{method:'POST',headers:{'X-FriendsMC-Action':'1'},body,
      credentials:'same-origin',cache:'no-store',redirect:'error',signal:AbortSignal.timeout(12000)});
  }
  function endAuth(job,text='') {
    if (job!==pending) return;
    pending=null;
    clearTimeout(job.timer);
    clearTimeout(job.expiry);
    clearTimeout(job.help);
    document.querySelectorAll('[data-mc-auth]').forEach(btn=>{btn.disabled=false;});
    job.btn.textContent=job.label;
    job.status.textContent=text;
  }
  function authorized(area) {
    document.dispatchEvent(new CustomEvent('friendsmc-authorized',{detail:area}));
    run(()=>list(undefined,true));
  }
  async function poll(job) {
    if (job!==pending) return;
    try {
      const reply=await authPost('finish',job.secret);
      if (job!==pending) return;
      if (reply.status===202) {
        job.timer=setTimeout(()=>poll(job),1200);
      } else if (reply.status===200 && (await reply.json()).name) {
        if (job!==pending) return;
        endAuth(job);
        authorized(job.area);
      } else if (reply.status===403) {
        endAuth(job,'已拒绝授权。确认是本人操作后，可重新点击授权。');
      } else if (reply.status===410) {
        endAuth(job,'本次授权已过期，请重新点击授权。');
      } else {
        endAuth(job,'授权未完成，请稍后重试。');
      }
    } catch { endAuth(job,'网络连接中断，请重新点击授权。'); }
  }
  function launchAuth(job) {
    job.ready=false;
    job.btn.disabled=true;
    job.btn.textContent='配对码 '+job.code;
    const digits=document.createElement('strong');
    digits.textContent=job.code;
    job.status.replaceChildren('配对码 ',digits,'　首次配对请核对工具弹窗中的数字，一致才点「是」。已配对的浏览器会自动完成。');
    try { location.assign('friendsmc-mc://authorize/'+job.challenge); }
    catch { endAuth(job,'无法打开联机工具。请先运行新版工具，再点击授权。');return; }
    job.timer=setTimeout(()=>poll(job),700);
    job.help=setTimeout(()=>{
      if (job!==pending) return;
      const cancel=document.createElement('button');
      cancel.type='button';cancel.textContent='取消等待';
      cancel.onclick=()=>endAuth(job,'已停止等待。若工具没有打开，请先重启联机工具完成更新，再点击授权。');
      job.status.append(' ',cancel);
    },10000);
  }
  async function beginAuth(btn) {
    if (pending) {
      if (pending.btn===btn && pending.ready) launchAuth(pending);
      return;
    }
    const area=btn.dataset.mcAuth, status=el(area+'-auth-status');
    const job=pending={area,btn,status,label:btn.textContent};
    document.querySelectorAll('.auth-status').forEach(x=>{x.textContent='';});
    document.querySelectorAll('[data-mc-auth]').forEach(x=>{x.disabled=true;});
    btn.textContent='准备授权…';
    try {
      const reply=await authPost('begin','');
      if (job!==pending) return;
      if (!reply.ok) {endAuth(job,'暂时无法开始授权，请稍后重试。');return;}
      const {challenge,secret,ttl,code}=await reply.json();
      if (job!==pending) return;
      if (![challenge,secret].every(s=>typeof s==='string' && /^[a-f0-9]{64}$/.test(s)) ||
          !Number.isFinite(ttl) || ttl<=0 || typeof code!=='string' || !/^\d{6}$/.test(code)) {
        endAuth(job,'授权服务暂时不可用，请稍后重试。');return;
      }
      Object.assign(job,{challenge,secret,code});
      job.expiry=setTimeout(()=>endAuth(job,'授权超时。请重新打开工具完成更新，然后点击授权重试。'),ttl*1000);
      // A slow connection can consume the browser's transient user activation.
      if (navigator.userActivation && !navigator.userActivation.isActive) {
        job.ready=true;
        btn.disabled=false;
        btn.textContent='打开联机工具';
        status.textContent='授权已准备好，请再点击一次打开联机工具。';
      } else launchAuth(job);
    } catch { endAuth(job,'无法连接授权服务，请检查网络后重试。'); }
  }
  document.addEventListener('click',e=>{
    const btn=e.target.closest('[data-mc-auth]');
    if (!btn || btn.disabled) return;
    e.preventDefault();
    beginAuth(btn);
  });
  window.addEventListener('pagehide',()=>{if(pending)endAuth(pending);});
  // K points to the wardrobe itself, below both the map and the player list.
  // A native smooth scroll would keep aiming at the old, collapsed layout.
  function pinLanding(target) {
    const events=new AbortController();
    const html=document.documentElement, previous=html.style.scrollBehavior;
    html.style.scrollBehavior='auto';
    let ready=false,frame=0;
    function place(){
      // Preview images or an outstanding skin signature can finish much later.
      if(events.signal.aborted || (!ready && panel.hidden))return;
      const delta=target.getBoundingClientRect().top-12;
      if(Math.abs(delta)>=1)window.scrollBy({top:delta,behavior:'instant'});
    }
    const observer=new ResizeObserver(place);
    const deadline=setTimeout(stop,30000);
    function stop(){
      if(events.signal.aborted)return;
      events.abort();observer.disconnect();clearTimeout(deadline);cancelAnimationFrame(frame);
      html.style.scrollBehavior=previous;
    }
    for(const type of ['wheel','touchstart','pointerdown','keydown','hashchange','pagehide']){
      window.addEventListener(type,stop,{signal:events.signal,capture:true,passive:true});
    }
    for(const node of [el('hub'),document.querySelector('.roster'),panel,document.body])observer.observe(node);
    const loaded=document.readyState==='complete'?Promise.resolve():
      new Promise(resolve=>window.addEventListener('load',resolve,{once:true,signal:events.signal}));
    const rendered=new Promise(resolve=>{
      document.addEventListener('friendsmc-handbook-ready',event=>{
        if(!ticket||event.detail==='ticket')resolve();
      },{signal:events.signal});
    });
    return (auth,roster)=>{
      Promise.resolve(auth).finally(()=>{ready=true;place();});
      Promise.allSettled([auth,roster,rendered,loaded,document.fonts.ready]).then(()=>{
        if(events.signal.aborted)return;
        frame=requestAnimationFrame(()=>{place();frame=requestAnimationFrame(()=>{place();stop();});});
      });
    };
  }
  const destination=ticket?document.querySelector('.closet-head'):
    location.hash==='#community'?el('community'):location.hash==='#hub'?el('hub'):null;
  const landing=destination && pinLanding(destination);
  const roster=refresh();
  setInterval(refresh,12000);document.addEventListener('visibilitychange',refresh);
  if (ticket) {
    const auth=run(async()=>{
      try { await api('redeem',ticket[1]); }
      finally { document.dispatchEvent(new CustomEvent('friendsmc-authorized',{detail:'ticket'})); }
      await list();
    });
    landing(auth,roster);
  } else {
    if(landing)landing(null,roster);
    fetch(endpoint('list'),{cache:'no-store'}).then(r=>{if(r.ok)run(()=>list());}).catch(()=>{});
  }
})();
