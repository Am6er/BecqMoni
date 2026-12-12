/* Same simulated 48 x 200 count matrix as the introductory example.
   The controls here never touch application preferences or files. */
(function (G, data) {
  'use strict';
  const by = id => document.getElementById('wf-' + id);
  const ru = () => G.lang === 'ru';
  const L = (r, e) => ru() ? r : e;
  const cps = () => L('имп/с', 'cps');
  const kev = () => L('кэВ', 'keV');
  const clamp = (x, a, b) => Math.max(a, Math.min(b, x));
  const sum = xs => xs.reduce((a,b) => a+b, 0);
  const sequence = (n, fn) => Array.from({length:n}, (_,i) => fn(i));
  const checked = id => by(id).checked;
  const val = id => +by(id).value;
  const N = data.length, C = data[0].length, step = 5, seconds = 600;
  const allCounts = data.map(sum);
  const V = {ru:{},en:{}};
  function tr(key, r, e) {
    V.ru['lab.' + key] = r;
    V.en['lab.' + key] = e;
    return 'data-t="lab.' + key + '"';
  }
  const span = (...a) => '<span ' + tr(...a) + '></span>';
  const checkbox = (key,r,e,on=true) => '<label class="sw"><input type="checkbox" id="wf-' + key + '"' +
    (on ? ' checked' : '') + '>' + span(key,r,e) + '</label>';
  const button = (key,r,e) => '<button type="button" class="btn" id="wf-' + key + '" ' + tr(key,r,e) + '></button>';
  const slider = (key,r,e,min,max,value,inc=1) => '<label class="wf-slide" for="wf-' + key + '">' +
    span(key,r,e) + '<output id="wf-' + key + '-n" for="wf-' + key + '"></output>' +
    '<input type="range" min="' + min + '" max="' + max + '" value="' + value + '" step="' + inc + '" id="wf-' + key + '"></label>';
  const options = (key,r,e,choices) => '<label class="wf-choice">' + span(key,r,e) +
    '<select id="wf-' + key + '">' + choices.map(([v,a,b]) => '<option value="' + v + '" ' +
      tr(key + v,a,b||a) + '></option>').join('') + '</select></label>';
  const scales = [['LOG','LOG'],['LIN','LIN'],['POW','POW']];
  const panel = by('work');
  panel.innerHTML = `
    <div class="wf-head"><h3 ${tr('compare','Что меняет полоса энергии','What the energy band changes')}></h3>
      ${button('reset-view','Вернуть пример','Reset example')}</div>
    <div class="wf-controls">
      ${checkbox('band','Полоса','Band')}${checkbox('all','Все каналы','All channels')}
      ${checkbox('temp','Температура','Temperature',false)}${checkbox('dose','Мощность дозы','Dose rate',false)}
      ${checkbox('shared','Общая шкала имп/с','Shared count rate scale',false)}
      ${checkbox('zeroScale','Все графики от нуля','Start all graphs at zero',false)}
    </div>
    <div class="wf-surface">
      <canvas class="cv" id="wf-map" role="img"></canvas>
      <div id="wf-cross" hidden></div>
    </div>
    <p class="note" id="wf-guide" aria-live="polite"></p>
    <div class="wf-controls wf-tools">
      ${options('scale','Шкала','Scale',scales)}
      ${checkbox('rate','имп/с','cps')}${checkbox('kev','кэВ','keV')}
      ${checkbox('spectrum','Σ Спектр','Σ Spectrum')}${checkbox('graphs','Графики','Graphs')}
      ${button('zoom-t','Выделение','Selection')}${button('zoom-x','Полоса','Band')}
    </div>
    <div class="wf-sliders">
      ${slider('from','Первая строка','First row',1,N,25)}${slider('to','Последняя строка','Last row',1,N,36)}
      ${slider('low','Полоса от','Band from',0,C-1,128)}${slider('high','Полоса до','Band to',1,C,136)}
    </div>
    <div class="wf-head wf-presets">
      <div class="chips">${button('quiet','Фон · 1–12','Quiet · 1–12')}${button('pulse','Всплеск · 25–36','Burst · 25–36')}</div>
      <div class="chips">${button('line-a','320 кэВ','320 keV')}${button('line-b','662 кэВ','662 keV')}</div>
    </div>
    <div class="wf-readout" id="wf-sums" aria-live="polite"></div>
    <p class="note" id="wf-result"></p>`;
  const display = by('display');
  display.innerHTML = `
    <div class="wf-head"><h3 ${tr('ab','Одна запись, два изображения','One recording, two views')}></h3>
      ${button('defaults','Сбросить настройки','Reset settings')}</div>
    <div class="wf-controls">
      ${options('palette','Палитра','Palette',[['0','Сине-зелёная','Blue-green'],['1','Тепловая','Heat'],['2','Оттенки серого','Grayscale']])}
      ${options('aggregate','Объединение','Aggregation',[['max','Максимум','Maximum'],['mean','Среднее','Mean']])}
      ${options('transfer','Шкала','Scale',scales)}
    </div>
    <div class="wf-pair">
      <div><b ${tr('ref','Исходный вид','Default view')}></b><canvas class="cv" id="wf-reference" role="img"></canvas></div>
      <div><b ${tr('now','Ваши настройки','Your settings')}></b><canvas class="cv" id="wf-custom" role="img"></canvas></div>
    </div>
    <div class="wf-sliders">
      ${slider('gain','Усиление','Gain',0,300,100)}${slider('gamma','Гамма','Gamma',0.1,5,1,0.1)}
      ${slider('limit','Предел, имп/с','Limit, cps',0,1,0,0.005)}${slider('smooth','Сглаживание ±','Smoothing ±',0,5,0)}
    </div>
    <div class="wf-controls">
      ${checkbox('hide','Скрыть канал 199 на карте','Hide channel 199 on map',false)}
      ${checkbox('relative','Время от первой видимой строки','Time since first visible row',false)}
    </div>
    <div class="wf-controls">
      ${button('weak','Проявить слабую линию','Reveal a weak line')}
      ${button('flash','Сравнить со средним','Compare with mean')}
      ${button('soft','Сгладить шум','Smooth noise')}
    </div>
    <p class="note" id="wf-display-note"></p>`;
  const palettes = [
    [[8,26,52],[5,79,123],[0,177,200],[113,216,169],[252,226,124],[243,107,80]],
    [[20,14,53],[72,61,139],[199,21,133],[255,69,0],[255,215,0],[255,255,255]],
    [[0,0,0],[255,255,255]]
  ];
  const transfer = (v, mode) => mode === 'LIN' ? v : mode === 'POW' ? Math.sqrt(v) : Math.log10(1+999*v)/3;
  function colour(t,p) {
    const stops = palettes[p], q = clamp(t,0,1)*(stops.length-1);
    const k = Math.min(stops.length-2,Math.floor(q));
    return 'rgb(' + stops[k].map((v,i)=>Math.round(v+(stops[k+1][i]-v)*(q-k))).join(',') + ')';
  }
  const ink='#e1ecfd', orange='#ffac2b', gold='#ffdf48', grid='#425a76';
  function text(c, str, x, y, align='left', color=ink, size=12, max=2000) {
    c.fillStyle=color; c.font='500 '+size+'px system-ui'; c.textAlign=align;
    c.fillText(str,x,y,Math.max(1,max));
  }
  function line(c,x,y,u,v,col,width=1) {
    c.beginPath(); c.moveTo(x,y); c.lineTo(u,v); c.strokeStyle=col; c.lineWidth=width; c.stroke();
  }
  function start(canvas) {
    const {ctx:c,w,h}=G.setup(canvas);
    c.fillStyle='#21334c'; c.fillRect(0,0,w,h);
    return {c,w,h};
  }
  function drawHeat(c, rows, x,y,w,h, p,mode,limit,gamma) {
    const dx=w/rows[0].length, dy=h/rows.length;
    const lut=sequence(512,i=>colour(transfer(i/511,mode)**(1/gamma),p));
    c.save(); c.beginPath(); c.rect(x,y,w,h); c.clip();
    rows.forEach((row,r)=>row.forEach((v,i)=>{
      c.fillStyle=lut[Math.round(clamp(v/limit,0,1)*511)];
      c.fillRect(x+dx*i,y+dy*r,dx+0.65,dy+0.65);
    }));
    c.restore();
  }
  function ramp(c, x,y,w,p,max) {
    const gradient=c.createLinearGradient(x,0,x+w,0);
    palettes[p].forEach((_,i)=>{const a=i/(palettes[p].length-1);gradient.addColorStop(a,colour(a,p));});
    c.fillStyle=gradient;c.fillRect(x,y-8,w,8);
    text(c,'0 – '+Number(max.toFixed(3))+' '+cps(),x+w+6,y,'left',ink,11);
  }
  const label = (name,value) => '<div><span>'+name+'</span><strong>'+value+'</strong></div>';
  const timeStr = s => String(Math.floor(s/3600)).padStart(2,'0')+':'+String(Math.floor(s/60)%60).padStart(2,'0');
  const axis = x => checked('kev') ? x*step : x;
  let zoomTime=false, zoomEnergy=false, geometry;
  const canvas=by('map');
  [canvas,by('reference'),by('custom')].forEach(c=>BQTHEME.raw(c));
  function bounds() {
    return {a:val('from')-1,b:val('to'),lo:val('low'),hi:val('high')};
  }
  let focusKey='';
  function drawWork() {
    by('cross').hidden=true;
    const {a,b,lo,hi}=bounds();
    const rate=checked('rate'), unit=checked('kev')?kev():L('кан.','ch');
    const mode=by('scale').value;
    const first=zoomTime?a:0, end=zoomTime?b:N, left=zoomEnergy?lo:0, right=zoomEnergy?hi:C;
    const n=end-first, m=right-left;
    const selected=data.slice(a,b);
    const spectrum=sequence(C,i=>sum(selected.map(row=>row[i])));
    const band=data.map(row=>sum(row.slice(lo,hi))/seconds);
    const tracks=[
      ['band',L('Полоса','Band'),cps(),gold,band],
      ['all',L('Все','All'),cps(),'#44f2a0',allCounts.map(t=>t/seconds)],
      ['temp',L('Темп.','Temp.'),'°C','#44cafa',sequence(N,i=>21.7+0.045*i+0.15*Math.sin(i/2))],
      ['dose',L('Доза','Dose'),L('мкЗв/ч','µSv/h'),'#ff9179',sequence(N,i=>0.085+0.03*Math.sin(i/13)+0.05*(i>=24&&i<36))]
    ].filter(t=>checked('graphs')&&checked(t[0]));
    const shared=checked('shared')&&checked('all')&&checked('band');
    const plot=checked('spectrum');
    canvas.style.height=plot?'420px':'300px';
    const {c,w,h}=start(canvas);
    const narrow=w<650, top=41, x=narrow?28:40, bottom=plot?h-154:h-34;
    const th=bottom-top, tw=tracks.length?Math.min(105,Math.floor((w-x-10)*0.46/tracks.length)):0;
    const width=w-12-x-tw*tracks.length, px=x+width, dy=th/n;
    const X=i=>x+width*(i-left)/m, Y=i=>top+dy*(i-first);
    geometry={x,top,width,th,first,end,left,right,bottom,plot,plotTop:bottom+44,plotBottom:h-28};
    const values=data.slice(first,end).map(row=>row.slice(left,right).map(v=>v/seconds));
    const max=Math.max(...values.map(row=>Math.max(...row))) || 1;
    drawHeat(c,values,x,top,width,th,0,mode,max,1);
    text(c,L('Строки ','Rows ')+(first+1)+'–'+end,6,16,'left',ink,12,px-9);
    if(width>140) ramp(c,x,32,Math.min(115,width-100),0,max);
    for(let i=0;i<Math.min(n,7);i++){
      const row=first+Math.round((n-1)*i/Math.max(1,Math.min(n,7)-1));
      text(c,row+1,x-5,Y(row+0.5)+4,'right',ink,11);
    }
    const l=X(lo),r=X(hi);
    function showBand(y1,y2){
      c.fillStyle='rgba(255,215,0,.13)';c.fillRect(l,y1,r-l,y2-y1);
      [l,r].forEach(t=>line(c,t,y1,t,y2,gold,2));
    }
    showBand(top,bottom);
    tracks.forEach(([key,name,units,color,v],i)=>{
      const x0=px+tw*i+5, ww=tw-9, mid=x0+ww/2;
      text(c,name,mid,15,'center',color,12,ww+4);
      text(c,units,mid,31,'center',ink,10,ww+3);
      const slice=v.slice(first,end);
      const range=shared&&i<2?tracks[0][4].slice(first,end).concat(tracks[1][4].slice(first,end)):slice;
      const zero=checked('zeroScale');
      const min=zero?Math.min(0,...range):Math.min(...range),max=zero?Math.max(0,...range):Math.max(...range);
      [0,0.5,1].forEach(p=>line(c,x0+p*ww,top,x0+p*ww,bottom,grid));
      c.beginPath();
      slice.forEach((value,k)=>{
        const u=x0+ww*(max===min?(zero?0:0.5):(value-min)/(max-min)), v=Y(first+k+0.5);
        if(k===0) c.moveTo(u,v); else c.lineTo(u,v);
        if(n===1){ c.fillStyle=color;c.fillRect(u-2,v-2,4,4); }
      });
      c.strokeStyle=color;c.lineWidth=1.6;c.stroke();
      const f=v=>Number(v.toPrecision(3));
      text(c,f(min)+(min===max?'':'–'+f(max)),mid,bottom+16,'center',color,11,ww+3);
    });
    c.fillStyle='rgba(255,174,47,0.16)';c.fillRect(px,Y(a),tw*tracks.length,Y(b)-Y(a));
    c.strokeStyle=orange;c.lineWidth=2.5;c.strokeRect(x,Y(a),width,Y(b)-Y(a));
    for(const t of [a,b]){c.fillStyle=orange;c.fillRect(x+width/2-16,Y(t)-2.5,32,5);}
    if(plot){
      const base=h-28, y=bottom+44, height=base-y;
      const s=spectrum.slice(left,right), peak=Math.max(...s)||1;
      const cap=rate?Number((peak/((b-a)*seconds)).toPrecision(3)):peak;
      text(c,L('Макс. · ','Max. · ')+cap+' '+(rate?cps():L('имп.','counts')),x,bottom+33,'left',ink,12,width);
      for(let k=0;k<=4;k++)line(c,x+width*k/4,y,x+width*k/4,base,grid);
      c.fillStyle='#299443';c.strokeStyle='#99ef9b';c.lineWidth=1.2;
      c.beginPath();c.moveTo(x,base);
      s.forEach((v,i)=>c.lineTo(X(left+i+0.5),base-height*transfer(v/peak,mode)));
      c.lineTo(px,base);c.fill();c.stroke();showBand(y,base);
    }
    const tickN=Math.max(1,Math.min(m,Math.floor(width/66)));
    text(c,unit,5,h-9,'left',ink,11,x-7);
    for(let i=0;i<=tickN;i++){
      const k=left+Math.round(i*m/tickN);
      text(c,axis(k),X(k),h-9,i===0?'left':i===tickN?'right':'center',ink,11);
    }
    const total=sum(spectrum), count=sum(spectrum.slice(lo,hi)), secondsLive=(b-a)*seconds;
    by('sums').innerHTML=label(L('Живое время','Live time'),secondsLive+L(' с',' s'))+
      label(L('Все каналы','All channels'),total+' '+L('имп.','counts'))+
      label(L('В полосе','In band'),count+' '+L('имп.','counts'))+
      label(L('Скорость в полосе','Band rate'),(count/secondsLive).toFixed(3)+' '+cps());
    for(const key of ['from','to','low','high'])by(key+'-n').value=key==='low'||key==='high'?axis(val(key))+' '+unit:val(key);
    by('zoom-t').textContent=zoomTime?L('Всё время','All time'):L('Выделение','Selection');
    by('zoom-x').textContent=zoomEnergy?L('Все каналы','All channels'):L('Полоса','Band');
    canvas.setAttribute('aria-label',L('Строки ','Rows ')+(a+1)+'–'+b+', '+axis(lo)+'–'+axis(hi)+' '+unit);
    const hints={
      band:L('Жёлтая кривая показывает скорость счёта только в выбранной полосе. Сравните 320 и 662 кэВ.','The yellow curve tracks only the selected band. Compare 320 and 662 keV.'),
      all:L('Зелёный график охватывает все каналы. Сдвиг границ полосы его не меняет.','The green graph covers every channel. Moving the band leaves this graph unchanged.'),
      temp:L('Голубая кривая показывает температуру в °C. В программе она доступна при наличии этих данных в файле.','The blue curve shows temperature in °C when the recording includes it.'),
      dose:L('Розовая кривая показывает мощность дозы. Для неё нужны данные прибора.','The pink curve shows dose rate when the device supplies it.'),
      rate:L('Меняются единицы нижнего спектра. Чтобы получить имп/с, разделите импульсы на живое время выделения.','The spectrum units change. Divide counts by the selection’s live time to obtain cps.'),
      kev:L('В этом примере один канал занимает 5 кэВ. Выбранные импульсы остаются теми же.','Each channel spans 5 keV here. The selected counts stay the same.'),
      scale:L('LIN показывает пропорции, POW и LOG помогают различить слабые линии.','LIN preserves proportions. POW and LOG bring out weak lines.'),
      spectrum:L('Нижний спектр складывает все каналы выделенных строк. Жёлтая полоса показывает часть этой суммы.','The lower spectrum adds the selected rows channel by channel. The yellow band marks part of this sum.'),
      zeroScale:checked('zeroScale')?L('Шкала каждого бокового графика включает ноль. Снимите флажок, чтобы лучше рассмотреть небольшие колебания.','Each side graph includes zero. Clear the checkbox to see small changes in more detail.'):L('Шкалы подстроены под видимые значения.','The scales fit the visible values.'),
      graphs:L('Кнопка «Графики» скрывает и возвращает все отмеченные кривые сразу.','Graphs hides and restores all checked curves together.')
    };
    by('guide').textContent=hints[focusKey]||L('Протяните по вертикали для выбора строк. Shift + мышь задаёт полосу. Потяните за край, чтобы уточнить границу.','Drag vertically to select rows or Shift-drag for a band. Drag an edge to refine the selection.');
    by('result').textContent=!checked('graphs')||!tracks.length?L('Графики скрыты. Расчёт полосы продолжается.','The tracks are hidden. The band rate is still calculated.'):
      shared?L('На общей шкале видно, какую долю полного счёта даёт полоса. Температура и мощность дозы сохраняют свои шкалы.','The common scale shows how much the band contributes to the total rate. Temperature and dose rate keep separate scales.'):
      checked('shared')?L('Для общей шкалы включите оба графика скорости счёта.','Enable both count rate graphs to compare them on a common scale.'):
      L('У каждого графика свой диапазон. Сравните форму кривых, затем включите общую шкалу для сравнения величин.','Each graph has its own range. Compare their shapes, then turn on the shared scale to compare magnitudes.');
  }
  function pair(lo,hi,changed) {
    if(val(lo)>=val(hi)) {
      if(changed===hi) by(lo).value=val(hi)-1;
      else by(hi).value=val(lo)+1;
    }
  }
  function chooseRows(a,b) {by('from').value=a;by('to').value=b;}
  function chooseBand(a,b) {by('low').value=a;by('high').value=b;}
  function listen(host,render) {
    for(const input of host.querySelectorAll('input,select')) input.addEventListener('input',()=>render(input.id.slice(3)));
  }
  function action(key,fn,draw=drawWork) {
    by(key).addEventListener('click',()=>{fn();draw();});
  }
  listen(panel,key=>{
    focusKey=key;
    if(val('from')>val('to')) {
      if(key==='from') by('to').value=val('from'); else by('from').value=val('to');
    }
    pair('low','high',key);
    drawWork();
  });
  action('quiet',()=>chooseRows(1,12));
  action('pulse',()=>chooseRows(25,36));
  action('line-a',()=>chooseBand(60,68));
  action('line-b',()=>chooseBand(128,136));
  action('zoom-t',()=>{zoomTime=!zoomTime;});
  action('zoom-x',()=>{zoomEnergy=!zoomEnergy;});
  function reset(host){
    for(const i of host.querySelectorAll('input')) {
      if(i.type==='checkbox') i.checked=i.defaultChecked;
      else i.value=i.defaultValue;
    }
    for(const s of host.querySelectorAll('select')) s.selectedIndex=0;
  }
  action('reset-view',()=>{reset(panel);focusKey='';zoomTime=zoomEnergy=false;});
  let drag;
  function point(e) {
    const rect=canvas.getBoundingClientRect();
    return {x:e.clientX-rect.left,y:e.clientY-rect.top};
  }
  function select(e){
    const p=point(e),g=drag.area;
    focusKey='';
    if(drag.band){
      const ch=x=>clamp(g.left+Math.floor((x-g.x)/g.width*(g.right-g.left)),g.left,g.right-1);
      const a=ch(p.x), b=drag.anchor??ch(drag.x);
      chooseBand(Math.min(a,b),Math.max(a,b)+1);
    }else{
      const row=y=>clamp(g.first+Math.floor((y-g.top)/g.th*(g.end-g.first))+1,g.first+1,g.end);
      const a=row(p.y),b=drag.anchor??row(drag.y);
      chooseRows(Math.min(a,b),Math.max(a,b));
    }
    drawWork();
  }
  function hit(p,shift){
    const g=geometry,{a,b,lo,hi}=bounds();
    if(p.x<g.x||p.x>g.x+g.width)return null;
    const below=g.plot&&p.y>=g.plotTop&&p.y<=g.plotBottom;
    if(!below&&(p.y<g.top||p.y>g.bottom))return null;
    const X=i=>g.x+g.width*(i-g.left)/(g.right-g.left);
    const Y=i=>g.top+g.th*(i-g.first)/(g.end-g.first);
    const dl=Math.abs(p.x-X(lo)),dr=Math.abs(p.x-X(hi));
    const dt=Math.abs(p.y-Y(a)),db=Math.abs(p.y-Y(b));
    if(!below&&!shift&&Math.min(dt,db)<=5)return {band:false,anchor:dt<=db?b:a+1};
    if(Math.min(dl,dr)<=5)return {band:true,anchor:dl<=dr?hi-1:lo};
    return {band:below||shift};
  }
  canvas.addEventListener('pointerdown',e=>{
    if(!e.isPrimary||e.button!==0) return;
    const p=point(e),target=hit(p,e.shiftKey);
    if(!target)return;
    drag={...p,area:geometry,...target};
    canvas.setPointerCapture(e.pointerId);
    if(target.anchor===undefined)select(e);
  });
  canvas.addEventListener('pointermove',e=>{
    if(!e.isPrimary)return;
    if(drag){select(e);return;}
    const g=geometry,p=point(e),target=hit(p,e.shiftKey),cross=by('cross');
    canvas.style.cursor=target&&target.anchor!==undefined?(target.band?'ew-resize':'ns-resize'):'crosshair';
    cross.hidden=!target||p.y>g.bottom;
    if(!cross.hidden){
      Object.assign(cross.style,{left:g.x+'px',top:g.top+'px',width:g.width+'px',height:g.th+'px'});
      cross.style.setProperty('--x',(p.x-g.x)+'px');
      cross.style.setProperty('--y',(p.y-g.top)+'px');
    }
  });
  canvas.addEventListener('pointerleave',()=>{by('cross').hidden=true;});
  canvas.addEventListener('lostpointercapture',()=>{drag=null;});

  // Combine two rows per displayed line. The injected narrow pulse and the
  // last-channel strip are fixed in the two panes, as is the session gap.
  const source=data.map((row,j)=>row.map((v,i)=>i===C-1?230:
    v+(j===13&&i>=164&&i<176?140:0)));
  const gap=12;
  function displayMap(id,settings){
    const {c,w,h}=start(by(id)), {mean,p,mode,gain,gamma,clip,radius,hide,relative}=settings;
    const bins=C-(hide?1:0);
    const matrix=sequence(N/2,r=>sequence(bins,i=>{
      const a=source[2*r][i],b=source[2*r+1][i];
      return (mean?(a+b)/2:Math.max(a,b))/seconds;
    }));
    const max=(clip||Math.max(...matrix.map(row=>Math.max(...row))))/gain;
    const smooth=matrix.map((row,i)=>{
      if(!radius)return row;
      const lo=Math.max(i<gap?0:gap,i-radius),hi=Math.min(i<gap?gap:N/2,i+radius+1);
      const other=matrix.slice(lo,hi);
      return row.map((_,k)=>sum(other.map(r=>r[k]))/other.length);
    });
    const x=52,y=33,width=w-x-14,dy=(h-62)/smooth.length;
    ramp(c,x,21,Math.min(width-96,135),p,max);
    drawHeat(c,smooth,x,y,width,dy*smooth.length,p,mode,max,gamma);
    for(let i=0;i<24;i+=4){
      const t=i*seconds*2+(i>=gap?1800:0);
      text(c,relative?t+' '+L('с','s'):timeStr(8*3600+t),x-5,y+(i+.5)*dy+4,'right',ink,11);
    }
    for(const v of [0,320,662,850]){
      text(c,v,x+v*width/(bins*step),h-10,v?'center':'left',ink,11);
    }
    text(c,kev(),x-6,h-10,'right',ink,11);
    c.setLineDash([5,4]);line(c,x,y+dy*gap,x+width,y+dy*gap,'#fff6c6',1.5);c.setLineDash([]);
    by(id).setAttribute('aria-label',L('Карта','Map')+' · '+mode+' · '+max.toFixed(3)+' '+cps());
  }
  const initial={mean:false,p:0,mode:'LOG',gain:1,gamma:1,clip:0,radius:0,hide:false,relative:false};
  function drawDisplay(){
    const s={mean:by('aggregate').value==='mean',p:val('palette'),mode:by('transfer').value,
      gain:Math.round(10**((val('gain')-100)/100)*10)/10,gamma:val('gamma'),clip:val('limit'),
      radius:val('smooth'),hide:checked('hide'),relative:checked('relative')};
    by('gain-n').value=s.gain.toFixed(1);
    by('gamma-n').value=s.gamma.toFixed(1);
    by('limit-n').value=s.clip?s.clip.toFixed(3):L('Авто','Auto');
    by('smooth-n').value=s.radius?'±'+s.radius:L('Выкл.','Off');
    displayMap('reference',initial);displayMap('custom',s);
    const messages=[
      s.hide&&L('Скрыта яркая колонка справа. При автопределе остальные каналы стали контрастнее.','The bright column on the right is hidden. With automatic limits, the other channels gain contrast.'),
      s.relative&&L('После паузы видно, как меняется отсчёт секунд.','Notice the jump in elapsed seconds after the pause.'),
      s.mean&&L('В каждой полоске две строки. Всплеск у 850 кэВ занял одну из них, поэтому среднее ниже максимума.','Each strip combines two rows. The pulse near 850 keV occupies just one of them, so its mean is below its maximum.'),
      s.radius&&L('Соседние строки сглаживают шум и размывают короткий всплеск. Через пунктирную границу усреднение не идёт.','Neighbouring rows smooth noise and spread the short burst. The average stops at the dashed boundary.'),
      (s.clip||s.gain!==1||s.gamma!==1||s.mode!=='LOG'||s.p!==0)&&L('Сравните фон и слабую линию у 320 кэВ. Исходные импульсы в обоих окнах одинаковы.','Compare the background and the faint line near 320 keV. Both views use identical counts.')
    ].filter(Boolean);
    by('display-note').textContent=messages.join(' ')||L('Для сравнения попробуйте скрыть последний канал или заменить максимум средним. Пунктир отмечает паузу в записи.','Try hiding the last channel or switching from maximum to mean. The dashed line marks a pause.');
  }
  by('smooth').value=2;
  listen(display,drawDisplay);
  function example(key,fn){
    action(key,()=>{reset(display);fn();},drawDisplay);
  }
  example('defaults',()=>{});
  example('weak',()=>{by('hide').checked=true;by('gamma').value=1.4;});
  example('flash',()=>{by('aggregate').value='mean';});
  example('soft',()=>{by('smooth').value=3;});
  // A twelve-row example with an explicit time gap, a bad CRC and a zero-live-time row.
  const events=by('events');
  events.innerHTML=`
    <div class="wf-head"><h3 ${tr('flags','Какие строки попадут в сумму','Which rows contribute to the sum?')}</h3></div>
    <div class="wf-controls" id="wf-jumps">
      ${button('whole','Вся запись','Whole recording')}
      ${button('pause','Пауза 30 с','30 s gap')}
      ${button('crc','Ошибка CRC','CRC error')}
      ${button('zero','Нет живого времени','Zero live time')}
    </div>
    <canvas class="cv" id="wf-timeline" role="img"></canvas>
    <div class="wf-readout" id="wf-valid"></div>
    <p id="wf-why" class="note" aria-live="polite"></p>`;
  const timeline=by('timeline');
  BQTHEME.raw(timeline);
  const fragments={whole:[0,12],pause:[3,5],crc:[6,9],zero:[9,12]};
  let jump='whole';
  function drawEvents(){
    const {c,w,h}=start(timeline);
    const [a,b]=fragments[jump];
    for(const key in fragments)by(key).setAttribute('aria-pressed',String(key===jump));
    const dx=(w-20)/15, y=54, bar=h-94;
    const pos=i=>10+(i+(i>=4?3:0))*dx;
    const included=sequence(b-a,i=>i+a).filter(i=>i!==7&&i!==10);
    text(c,L('Строки','Rows')+' '+(a+1)+'–'+b,12,21,'left',orange,13);
    const gapX=10+4*dx;
    c.fillStyle='#19283f';c.fillRect(gapX,y,3*dx,bar);
    text(c,'+30 '+L('с','s'),gapX+dx*1.5,y+bar/2+4,'center',ink,12,dx*3-2);
    const pulses=[11,16,24,17,14,21,30,0,24,18,0,13];
    pulses.forEach((v,i)=>{
      const x=pos(i)+2, width=dx-4, invalid=i===7||i===10;
      c.globalAlpha=i>=a&&i<b?1:0.38;
      c.fillStyle=invalid?'#623348':'#304c63'; c.fillRect(x,y,width,bar);
      if(invalid) {
        c.save();c.beginPath();c.rect(x,y,width,bar);c.clip();
        for(let j=0;j<width+bar;j+=9)line(c,x+j,y,x+j-bar,y+bar,'#e4787a');
        c.restore();
        text(c,i===7?'CRC':'0 '+L('с','s'),x+width/2,y-9,'center','#ffa2a4',11,Math.max(28,width));
      }else{
        const amount=bar*v/38;
        c.fillStyle='#1da6af';c.fillRect(x,y+bar-amount,width,amount);
        text(c,v,x+width/2,y+bar-amount-4,'center','#c6ffff',11,width);
      }
      text(c,i+1,x+width/2,y+bar+20,'center',ink,12,width);
    });
    c.globalAlpha=1;c.strokeStyle=orange;c.lineWidth=2;
    c.strokeRect(pos(a),y-1,pos(b-1)+dx-pos(a),bar+2);
    by('valid').innerHTML=label(L('Выбрано строк','Selected rows'),b-a)+label(L('Учтено строк','Included rows'),included.length)+
      label(L('Живое время','Live time'),included.length*10+L(' с',' s'))+label(L('Импульсы','Counts'),sum(included.map(i=>pulses[i])));
    const why={
      whole:L('В учебной записи 12 строк. Числа над столбцами показывают импульсы, под ними — номера строк. Выберите событие, чтобы проверить расчёт.','This example has 12 rows. Numbers above the bars are counts, those below are row numbers. Choose an event to check the totals.'),
      pause:L('Строки 4 и 5 дали по 10 с. Пауза между ними добавила 30 с к показаниям часов, но в живое время вошли только 20 с.','Rows 4 and 5 contributed 10 s each. With the pause, 50 s elapsed on the clock and live time was 20 s.'),
      crc:L('Контрольная сумма строки 8 не совпала. В сумму вошли только строки 7 и 9. Участок с повреждением нельзя надёжно восстановить по соседним строкам.','Row 8 failed the checksum test. Only rows 7 and 9 contribute. The neighbouring rows cannot reconstruct the missing counts.'),
      zero:L('В строке 11 живое время равно нулю. В этом примере ASWF v6 она исключена из суммы. Участвуют строки 10 и 12.','Row 11 has zero live time. This ASWF v6 example excludes it and adds only rows 10 and 12.')
    };
    by('why').textContent=why[jump]; timeline.setAttribute('aria-label',why[jump]);
  }
  for(const key in fragments)action(key,()=>{jump=key;},drawEvents);

  const conversion=by('export');
  conversion.innerHTML=`
    <div class="wf-head"><h3 ${tr('combine','Как объединяются каналы','How channels are combined')}></h3>
      ${options('channels','Каналов в файле','Source channels',[8192,4096,2048,1024,512].map(x=>[x,x.toString()]))}</div>
    <canvas class="cv" id="wf-rebin" role="img"></canvas>
    <p class="note" id="wf-math" aria-live="polite"></p>`;
  const rebin=by('rebin');
  BQTHEME.raw(rebin);
  function drawConversion(){
    const {c,w,h}=start(rebin);
    const n=val('channels'),out=Math.min(1024,n),group=n/out;
    const values=[1,3,7,12,10,6,3,2,2,2,4,7,8,4,3,1];
    const totals=sequence(values.length/group,i=>sum(values.slice(i*group,(i+1)*group)));
    const dx=(w-28)/values.length, base=h/2-9;
    const colors=['#35c7dd','#ffd04c'];
    text(c,n+' · '+L('исходные каналы','source channels'),14,20,'left',ink,13);
    text(c,out+' · RCSPG',14,base+32,'left',ink,13);
    [values,totals].forEach((list,k)=>{
      const width=dx*(k?group:1),bottom=k?h-14:base,max=Math.max(...list);
      list.forEach((v,i)=>{
        const x=14+i*width, bar=(base-48)*v/max;
        c.fillStyle=colors[(k?i:Math.floor(i/group))%2];c.fillRect(x+1,bottom-bar,width-2,bar);
        text(c,v,x+width/2,bottom-bar-5,'center',ink,12,width-1);
      });
      line(c,14,bottom,w-14,bottom,grid);
      text(c,'Σ = '+sum(list),w-14,k?base+32:20,'right',ink,13);
    });
    by('math').textContent=group>1?
      L('Фрагмент одной строки. Каждый цвет объединяет '+group+' соседних каналов. Первая группа даёт ',
        'Part of one row. Each colour groups '+group+' adjacent channels. The first group gives ')+
        values.slice(0,group).join(' + ')+' = '+totals[0]+L(' имп. Сумма всего фрагмента сохраняется.',' counts. The total stays the same.'):
      L('В этом файле не больше 1024 каналов. Каждый канал передаётся как есть.','This file has at most 1024 channels. Each channel is exported as recorded.');
    rebin.setAttribute('aria-label',by('math').textContent);
  }
  listen(conversion,drawConversion);

  // The guide rebuilds the numbered boxes when the user changes language.
  // Delegate tap and keyboard events to the permanent picture containers.
  const switches = document.querySelectorAll('#wf-panels [aria-controls]');
  switches.forEach(button => button.addEventListener('click', () => {
    switches.forEach(other => {
      other.setAttribute('aria-pressed', String(other===button));
      document.getElementById(other.getAttribute('aria-controls')).hidden = other!==button;
    });
  }));
  document.querySelectorAll('.wf-photo').forEach(photo => {
    const items = Array.from(photo.querySelectorAll('li'));
    photo.querySelector('.wf-enlarge').addEventListener('click',()=>photo.querySelector('.shot-frame').click());
    function highlight(item) {
      const index = items.indexOf(item);
      items.forEach((entry,i) => entry.classList.toggle('on',i===index));
      photo.querySelectorAll('.hot').forEach((box,i) => box.classList.toggle('on',i===index));
    }
    photo.addEventListener('focusin', e => highlight(e.target.closest('li')));
    photo.addEventListener('focusout', () => highlight(null));
    photo.addEventListener('click', e => {
      const box = e.target.closest('.hot');
      const item = box ? items[Array.from(photo.querySelectorAll('.hot')).indexOf(box)] : e.target.closest('li');
      if(item) highlight(item);
    });
    photo.addEventListener('keydown', e => {
      if(e.key==='Escape') highlight(null);
      if(e.key==='Enter'||e.key===' '){e.preventDefault();highlight(e.target.closest('li'));}
    });
  });
  G.texts(V);
  G.onRedraw(()=>{drawWork();drawDisplay();drawEvents();drawConversion();});
})(GUIDE, rows);
