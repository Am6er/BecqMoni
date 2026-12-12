/* Interactive, synthetic examples for the spectrogram guide. */
(function (W, D) {
  'use strict';
  const recordHost = D.getElementById('wf-record-demo');
  const backgroundHost = D.getElementById('wf-background-demo');
  const G = W.GUIDE;
  if ((!recordHost && !backgroundHost) || !G) return;

  const words = {
    ru: {
      interval: 'Интервал строки', start: 'Старт', stop: 'Стоп', resume: 'Продолжить', reset: 'Новый набор', follow: 'Следить за новыми строками',
      running: 'Измерение идёт', paused: 'Остановлено', idle: 'Готово к измерению', row: 'Строк', elapsed: 'Живое время', total: 'Импульсы',
      fixed:'Окно закреплено', negative:'Ниже нуля',
      recordHelp: 'Нажмите «Старт». Учебное время идёт в 6 раз быстрее. Переключите «Следить», чтобы увидеть разницу. При включённой настройке окно прокручивается за новыми строками. Стоп сохраняет текущий неполный интервал. Продолжить добавляет следующие строки.',
      map: 'Карта · интенсивность по каналам и времени', history: 'Скорость счёта по строкам', timeAxis: 'Время ↓', channels: 'Канал', rate: 'имп/с',
      backgroundHelp: 'Выберите режим и сравните кривые. Наложение показывает скорости образца и фона. Вычитание масштабирует фон по живому времени и оставляет отрицательную разность видимой.',
      overlay: 'Наложить', subtract: 'Вычесть', hidden: 'Скрыть', sampleTime: 'Живое время образца', backgroundTime: 'Живое время фона',
      sample: 'Образец', background: 'Фон', net: 'Разность', band: 'Выбранная полоса', counts: 'Имп.', scaled: 'Фон, приведённый ко времени образца',
      sourceRate: 'Скорость счёта', viewRate: 'Видно', cps: 'имп/с', sampleSpectrum: 'Спектр образца', backgroundSpectrum: 'Спектр фона',
      sampleCanvas: 'Синтетическая карта и график приращений при наборе', backgroundCanvas: 'Синтетические спектры образца и фона',
      state: 'Состояние измерения', setting: 'Настройка', result: 'Результат режима',
      explainOverlay: 'Две скорости счёта показаны отдельно. Для сравнения записей разной длительности используйте имп/с.',
      explainSubtract: 'Фон пересчитан на живое время образца. В полосе фон составляет {0} имп. Оставшаяся разность равна {1} имп. Отрицательные каналы сохранены.',
      explainHidden: 'Кривая фона временно скрыта. Фоновая привязка сохранена и может снова отображаться или вычитаться.',
      rowTip: 'Длительность одной строки в живом времени. Прибор может передавать снимки реже.',
      followTip: 'При включении просмотр переходит к последним строкам. Выключите настройку, чтобы зафиксировать отображаемое окно.',
      subtractTip: 'Масштабировать фон по живому времени образца, затем вычесть по каналам.',
      empty: 'После старта появятся строки спектрограммы.',
      tick: 'с', recordTitle: 'Как накапливаются строки спектрограммы', backgroundTitle: 'Что меняет вычитание фона'
    },
    en: {
      interval: 'Row interval', start: 'Start', stop: 'Stop', resume: 'Resume', reset: 'New run', follow: 'Follow new rows',
      running: 'Measurement running', paused: 'Stopped', idle: 'Ready to measure', row: 'Rows', elapsed: 'Live time', total: 'Counts',
      fixed:'View locked', negative:'Below zero',
      recordHelp: 'Click Start. Demo time runs six times faster. Toggle Follow to compare the two behaviors. When enabled, the view moves to new rows. Stop saves the current partial interval. Resume appends more rows.',
      map: 'Map · intensity by channel and time', history: 'Count rate by row', timeAxis: 'Time ↓', channels: 'Channel', rate: 'cps',
      backgroundHelp: 'Choose a mode and compare the curves. Overlay shows sample and background count rates. Subtract scales the background by live time and keeps negative differences visible.',
      overlay: 'Overlay', subtract: 'Subtract', hidden: 'Hide', sampleTime: 'Sample live time', backgroundTime: 'Background live time',
      sample: 'Sample', background: 'Background', net: 'Net', band: 'Selected band', counts: 'Counts', scaled: 'Background at sample live time',
      sourceRate: 'Count rate', viewRate: 'Visible', cps: 'cps', sampleSpectrum: 'Sample spectrum', backgroundSpectrum: 'Background spectrum',
      sampleCanvas: 'Synthetic spectrogram and count increments while measuring', backgroundCanvas: 'Synthetic sample and background spectra',
      state: 'Measurement state', setting: 'Setting', result: 'Mode result',
      explainOverlay: 'The two count rates are shown separately. Use counts per second to compare recordings of different lengths.',
      explainSubtract: 'Background is scaled to the sample live time. The background contains {0} counts in the band. The remaining difference is {1} counts. Negative channels are preserved.',
      explainHidden: 'The background curve is hidden temporarily. Its reference is kept and can be shown or subtracted again.',
      rowTip: 'Live time per row. The detector may deliver snapshots less often.',
      followTip: 'When enabled, the view moves to the newest rows. Turn it off to hold the current view window.',
      subtractTip: 'Scale the background to sample live time, then subtract channel by channel.',
      empty: 'Spectrogram rows appear after Start.',
      tick: 's', recordTitle: 'How spectrogram rows accumulate', backgroundTitle: 'What background subtraction changes'
    }
  };
  const text = key => (words[G.lang] || words.en)[key];
  const clamp = (n, lo, hi) => Math.max(lo, Math.min(hi, n));
  const node = (tag, cls, value) => {
    const e = D.createElement(tag);
    if (cls) e.className = cls;
    if (value !== undefined) e.textContent = value;
    return e;
  };
  const fmt = n => Math.round(n).toLocaleString(G.lang === 'ru' ? 'ru-RU' : 'en-US');

  function makeShell(host, key, titleKey) {
    if (!host) return null;
    const shell = node('div', 'wf-example');
    const heading = node('h3', 'wf-example-title');
    const help = node('p', 'wf-example-help');
    host.append(shell);
    shell.append(heading, help);
    return { shell, heading, help, key, titleKey };
  }

  const record = makeShell(recordHost, 'recordHelp', 'recordTitle');
  const background = makeShell(backgroundHost, 'backgroundHelp', 'backgroundTitle');

  function control(labelKey, type, min, max, initial, tipKey) {
    const label = node('label', 'wf-example-control');
    label.title = text(tipKey || labelKey);
    const title = node('span', '', text(labelKey));
    let input;
    if (type === 'range') {
      input = node('input', 'wf-example-range');
      input.type = 'range'; input.min = min; input.max = max; input.value = initial;
      input.step = 1;
      const output = node('output', 'wf-example-value', initial);
      label.append(title, output, input);
      input.addEventListener('input', () => { output.value = input.value; output.textContent = input.value; });
      input.output = output;
    } else {
      input = node('input', 'wf-example-check');
      input.type = 'checkbox'; input.checked = !!initial;
      label.classList.add('wf-follow');
      label.append(input, title);
    }
    return { label, input };
  }

  function action(key, cls) {
    const b = node('button', 'btn' + (cls ? ' ' + cls : ''), text(key));
    b.type = 'button'; b.dataset.key = key;
    return b;
  }

  function metric(key, value) {
    const box = node('div', 'wf-example-metric');
    box.append(node('span', 'wf-example-metric-name', text(key)));
    const out = node('output', 'wf-example-metric-value', value);
    box.append(out);
    return { box, out, key };
  }

  function fitCanvas(canvas, aspect) {
    const rect = canvas.getBoundingClientRect();
    const cssWidth = Math.max(280, rect.width || 640);
    const cssHeight = Math.max(aspect>4?120:186, Math.round(cssWidth / aspect));
    const ratio = Math.min(2, W.devicePixelRatio || 1);
    canvas.style.height = cssHeight + 'px';
    const width = Math.round(cssWidth * ratio), height = Math.round(cssHeight * ratio);
    if (canvas.width !== width || canvas.height !== height) {
      canvas.width = width; canvas.height = height;
    }
    const g = canvas.getContext('2d');
    g.setTransform(ratio, 0, 0, ratio, 0, 0);
    return { g, w: cssWidth, h: cssHeight };
  }

  const recordUi = record && (() => {
    const ui = {};
    const toolbar = node('div', 'wf-example-toolbar');
    const interval = control('interval', 'range', 2, 12, 6, 'rowTip');
    interval.input.step = 2;
    const follow = control('follow', 'check', 0, 1, true, 'followTip');
    const start = action('start', 'main');
    const stop = action('stop');
    const resume = action('resume');
    const reset = action('reset');
    const buttons = node('div', 'wf-example-buttons');
    buttons.append(start, stop, resume, reset);
    toolbar.append(interval.label, follow.label, buttons);

    const metrics = node('div', 'wf-example-metrics');
    const rows = metric('row', '0');
    const live = metric('elapsed', '0 s');
    const counts = metric('total', '0');
    const status = metric('state', text('idle'));
    metrics.append(rows.box, live.box, counts.box, status.box);
    const map = node('canvas', 'wf-example-canvas wf-example-map');
    map.setAttribute('role', 'img');
    const graph = node('canvas', 'wf-example-canvas wf-example-history');
    graph.setAttribute('role', 'img');
    const plots = node('div', 'wf-example-plots');
    const mapFigure = node('figure', 'wf-example-figure');
    mapFigure.append(node('figcaption', '', text('map')), map);
    const graphFigure = node('figure', 'wf-example-figure');
    graphFigure.append(node('figcaption', '', text('history')), graph);
    plots.append(mapFigure, graphFigure);
    const note = node('p', 'wf-example-note');
    record.shell.append(toolbar, metrics, plots, note);

    let rowsData = [];
    let running = false;
    let followNew = true;
    let rowIndex = 0;
    let partial = 0;
    let timer = 0;
    let lastTick = 0;
    let fixedWindowEnd = 0;
    const intervalSeconds = () => +interval.input.value;
    let activeIntervalSeconds = intervalSeconds();
    const rowCounts = i => Array.from({ length: 64 }, (_, ch) => {
      const continuum = 3 + 12 * Math.exp(-Math.pow((ch - 12) / 8, 2)) + 6 * Math.exp(-Math.pow((ch - 44) / 11, 2));
      const burst = i%24 >= 5 && i%24 <= 9 ? 42 * Math.exp(-Math.pow((ch - 34) / 6, 2)) : 0;
      return Math.max(0, Math.round(continuum * (1 + 0.12*Math.sin(i)) + burst + ((i * 17 + ch * 13) % 8)));
    });
    const countRow = (bins, seconds) => bins.reduce((s, n) => s + n, 0) * seconds;

    function drawMap() {
      const { g, w, h } = fitCanvas(map, 2.45);
      const left = 42, top = 20, right = w - 12, bottom = h - 24;
      const visible = Math.max(8, Math.floor((bottom - top) / 9));
      const end = followNew ? rowsData.length : clamp(fixedWindowEnd, 0, rowsData.length);
      const first = Math.max(0, end - visible);
      note.textContent = text('viewRate')+' · '+(end ? (first+1)+'–'+end : '0')+' / '+rowsData.length+
        ' · '+(followNew ? text('follow') : text('fixed'));
      const cw = (right - left) / 64, rh = (bottom - top) / visible;
      g.clearRect(0, 0, w, h); g.fillStyle = '#08172b'; g.fillRect(0, 0, w, h);
      for (let r = 0; r < visible; r++) {
        const index = first + r;
        if (index >= end) continue;
        const bins = rowsData[index].bins;
        for (let c = 0; c < bins.length; c++) {
          const v = Math.min(1, Math.sqrt(bins[c] / 65));
          const hue = 197 - v * 151;
          g.fillStyle = `hsl(${hue} ${69 + 13 * v}% ${8 + 53 * v}%)`;
          g.fillRect(left + c * cw, top + r * rh, cw + 0.6, rh + 0.4);
        }
      }
      g.strokeStyle = '#435879'; g.lineWidth = 1;
      for (let c = 0; c <= 4; c++) {
        const x = left + (right - left) * c / 4;
        g.beginPath(); g.moveTo(x, top); g.lineTo(x, bottom); g.stroke();
      }
      g.fillStyle = '#d6e5fa'; g.font = '12px system-ui'; g.textAlign = 'center';
      for (let c = 0; c <= 4; c++) g.fillText(String(c * 16), left + (right - left) * c / 4, h - 6);
      g.textAlign = 'left'; g.fillText(text('timeAxis'), 6, 13);
      g.textAlign = 'left'; g.fillText(text('channels'), 4, h - 6, left - 12);
      if (end === 0) {
        g.fillStyle = '#d6e5fa'; g.textAlign = 'center'; g.fillText(!followNew ? text('fixed') : text('empty'), w / 2, h / 2, w - 24);
      }
    }

    function drawHistory() {
      const { g, w, h } = fitCanvas(graph, 4.7);
      const left = 44, right = w - 10, top = 10, bottom = h - 26;
      g.clearRect(0, 0, w, h); g.fillStyle = '#0b1528'; g.fillRect(0, 0, w, h);
      const end = followNew ? rowsData.length : fixedWindowEnd;
      const values = rowsData.slice(Math.max(0,end-48),end).map(r=>r.rate);
      const max = Math.max(1, ...values) * 1.15;
      const x = i => left + (right - left) * i / Math.max(1, values.length - 1);
      const y = v => bottom - v / max * (bottom - top);
      g.strokeStyle = '#354866'; g.fillStyle = '#cbd8ef'; g.font = '11px system-ui'; g.textAlign = 'right';
      for (let tick = 0; tick <= 2; tick++) {
        const yy = bottom - (bottom - top) * tick / 2;
        g.beginPath(); g.moveTo(left, yy); g.lineTo(right, yy); g.stroke();
        g.fillText((max * tick / 2).toFixed(1), left - 5, yy + 4);
      }
      if (values.length) {
        if(values.length===1){g.fillStyle='#a4f18e';g.fillRect(left-2,y(values[0])-2,5,5);}
        g.beginPath(); g.moveTo(x(0), bottom);
        values.forEach((v, i) => g.lineTo(x(i), y(v)));
        g.lineTo(x(values.length - 1), bottom); g.closePath();
        g.fillStyle = 'rgba(49, 176, 75, .55)'; g.fill();
        g.beginPath(); values.forEach((v, i) => i ? g.lineTo(x(i), y(v)) : g.moveTo(x(i), y(v)));
        g.strokeStyle = '#a4f18e'; g.lineWidth = 2; g.stroke();
      }
      if (running && followNew && partial > 0) {
        g.fillStyle = '#ffcc33'; g.fillRect(right - 2, top, 2, bottom - top);
      }
      g.fillStyle = '#cbd8ef'; g.textAlign = 'left'; g.fillText(String(end-values.length+(values.length?1:0)), left, h - 7);
      g.textAlign = 'right'; g.fillText(`${text('row')} · ${end}`, right, h - 7);
    }

    function render() {
      const n = rowsData.length;
      rows.out.textContent = fmt(n);
      live.out.textContent = `${fmt(rowsData.reduce((s, r) => s + r.seconds, 0) + partial)} ${text('tick')}`;
      counts.out.textContent = fmt(rowsData.reduce((s, r) => s + r.counts, 0) + (running ? Math.round(countRow(rowCounts(n), partial)) : 0));
      status.out.textContent = text(running ? 'running' : n ? 'paused' : 'idle');
      status.box.dataset.running = running ? 'true' : 'false';
      start.disabled = running || n>0;
      start.classList.toggle('main',!running&&!n);
      stop.classList.toggle('main',running);
      resume.classList.toggle('main',!running&&n>0);
      stop.disabled = !running;
      resume.disabled = running || !n;
      interval.input.disabled = running || n>0;
      drawMap(); drawHistory();
    }

    function finishInterval(seconds) {
      if (seconds <= 0) return;
      const bins = rowCounts(rowIndex++);
      const counts = countRow(bins, seconds);
      rowsData.push({ bins, seconds, counts, rate: bins.reduce((s, v) => s + v, 0) });
      partial = 0;
    }

    function step(now) {
      if (!running) return;
      if(now-lastTick<100){timer=W.requestAnimationFrame(step);return;}
      const delta = Math.min(1, Math.max(0, (now - lastTick) / 1000));
      partial += delta * 6;
      lastTick = now;
      while(partial>=activeIntervalSeconds) {
        const rest=partial-activeIntervalSeconds;
        finishInterval(activeIntervalSeconds);
        partial=rest;
      }
      render();
      timer = W.requestAnimationFrame(step);
    }

    function begin() {
      if (running) return;
      activeIntervalSeconds = intervalSeconds();
      running = true; partial = 0; lastTick = performance.now();
      timer = W.requestAnimationFrame(step); render();
    }
    start.addEventListener('click',begin);
    resume.addEventListener('click',begin);
    stop.addEventListener('click', () => {
      if (!running) return;
      running = false;
      if (timer) W.cancelAnimationFrame(timer);
      finishInterval(partial);
      render();
    });
    reset.addEventListener('click', () => {
      running = false;
      if (timer) W.cancelAnimationFrame(timer);
      rowsData = []; rowIndex = 0; partial = 0; fixedWindowEnd = 0;
      render();
    });
    follow.input.addEventListener('change', () => { followNew = follow.input.checked; fixedWindowEnd = rowsData.length; render(); });
    interval.input.addEventListener('input', () => render());
    ui.render = render;
    ui.setLanguage = () => {
      interval.label.title = text('rowTip'); follow.label.title = text('followTip');
      interval.label.firstChild.textContent = text('interval')+', '+text('tick'); follow.label.lastChild.textContent = text('follow');
      interval.input.output.textContent = interval.input.value;
      start.textContent = text('start'); stop.textContent = text('stop'); resume.textContent = text('resume'); reset.textContent = text('reset');
      mapFigure.firstChild.textContent = text('map'); graphFigure.firstChild.textContent = text('history')+', '+text('cps');
      map.setAttribute('aria-label', text('sampleCanvas')); graph.setAttribute('aria-label', text('history'));
      rows.box.firstChild.textContent = text('row'); live.box.firstChild.textContent = text('elapsed');
      counts.box.firstChild.textContent = text('total'); status.box.firstChild.textContent = text('state');
      render();
    };
    return ui;
  })();

  const backgroundUi = background && (() => {
    const ui = {};
    const toolbar = node('div', 'wf-example-toolbar wf-background-toolbar');
    const sampleDuration = control('sampleTime', 'range', 30, 240, 120);
    const backgroundDuration = control('backgroundTime', 'range', 30, 240, 60);
    sampleDuration.input.step = backgroundDuration.input.step = 30;
    const mode = node('div', 'wf-example-mode');
    const modeButtons = ['overlay', 'subtract', 'hidden'].map((key, i) => {
      const b = action(key, i === 1 ? 'main' : ''); b.dataset.mode = key; b.setAttribute('aria-pressed', String(i === 1)); return b;
    });
    mode.append(...modeButtons);
    toolbar.append(sampleDuration.label, backgroundDuration.label, mode);
    const metrics = node('div', 'wf-example-metrics wf-background-metrics');
    const sampleMetric = metric('sample', '—');
    const backgroundMetric = metric('background', '—');
    const totalMetric = metric('scaled', '—');
    const resultMetric = metric('net', '—');
    metrics.append(sampleMetric.box, backgroundMetric.box, totalMetric.box, resultMetric.box);
    const chart = node('canvas', 'wf-example-canvas wf-background-chart');
    chart.setAttribute('role', 'img');
    const chartFigure = node('figure', 'wf-example-figure');
    chartFigure.append(node('figcaption', '', text('sampleSpectrum')), chart);
    const note = node('p', 'wf-example-note');
    background.shell.append(toolbar, metrics, chartFigure, note);

    const channelCount = 128;
    const sampleShape = Array.from({ length: channelCount }, (_, i) => {
      const continuum = 10 + 7 * Math.exp(-Math.pow((i - 26) / 15, 2));
      const peak = 53 * Math.exp(-Math.pow((i - 75) / 4.2, 2));
      const second = 22 * Math.exp(-Math.pow((i - 102) / 7, 2));
      return Math.round(continuum + peak + second);
    });
    const backgroundShape = Array.from({ length: channelCount }, (_, i) => {
      const continuum = 12 + 10 * Math.exp(-Math.pow((i - 29) / 17, 2));
      const peak = 15 * Math.exp(-Math.pow((i - 75) / 5.2, 2));
      const broad = 24 * Math.exp(-Math.pow((i - 51) / 11, 2));
      return Math.round(continuum + peak + broad);
    });
    let currentMode = 'subtract';
    const sampleSeconds = () => +sampleDuration.input.value;
    const backgroundSeconds = () => +backgroundDuration.input.value;
    const band = { from: 68, to: 84 };

    function bandSum(shape) { return shape.slice(band.from, band.to).reduce((sum, v) => sum + v, 0); }
    function draw() {
      const { g, w, h } = fitCanvas(chart, 2.55);
      const left = 44, right = w - 18, top = 28, bottom = h - 34;
      const scale = sampleSeconds() / backgroundSeconds();
      const sampleRate = sampleShape.map(v => v / sampleSeconds());
      const backgroundRate = backgroundShape.map(v => v / backgroundSeconds());
      const bgEquivalent = backgroundShape.map(v => v * scale);
      const netEquivalent = sampleShape.map((v, i) => v - bgEquivalent[i]);
      const values = currentMode === 'subtract' ? netEquivalent.map(v => v / sampleSeconds()) : sampleRate.concat(backgroundRate);
      const max = Math.max(1, ...values.map(v => Math.abs(v))) * 1.16;
      const min = currentMode === 'subtract' ? -max : 0;
      const x = i => left + (right - left) * i / (channelCount - 1);
      const y = v => bottom - (v - min) / (max - min || 1) * (bottom - top);
      g.clearRect(0, 0, w, h); g.fillStyle = '#0b1528'; g.fillRect(0, 0, w, h);
      g.font = '11px system-ui'; g.strokeStyle = '#354866'; g.fillStyle = '#d0def3'; g.textAlign = 'right';
      for (let k = 0; k <= 4; k++) {
        const v = min + (max - min) * k / 4, yy = y(v);
        g.beginPath(); g.moveTo(left, yy); g.lineTo(right, yy); g.stroke();
        g.fillText(v.toFixed(2), left - 6, yy + 4);
      }
      const zero = y(0);
      g.fillStyle = 'rgba(255,204,51,.14)';
      g.fillRect(x(band.from), top, x(band.to) - x(band.from), bottom - top);
      g.strokeStyle = '#ffcc33'; g.setLineDash([4, 3]);
      [band.from, band.to].forEach(i => { g.beginPath(); g.moveTo(x(i), top); g.lineTo(x(i), bottom); g.stroke(); });
      g.setLineDash([]);
      g.strokeStyle = '#8fa0bc'; g.lineWidth = 1.4;
      g.beginPath(); g.moveTo(left, zero); g.lineTo(right, zero); g.stroke();
      const trace = (values, color, fill, baseline) => {
        g.beginPath(); values.forEach((v, i) => i ? g.lineTo(x(i), y(v)) : g.moveTo(x(i), y(v)));
        if (fill) {
          g.lineTo(x(values.length - 1), y(baseline)); g.lineTo(x(0), y(baseline)); g.closePath();
          g.fillStyle = fill; g.fill();
          g.beginPath(); values.forEach((v, i) => i ? g.lineTo(x(i), y(v)) : g.moveTo(x(i), y(v)));
        }
        g.strokeStyle = color; g.lineWidth = 2; g.stroke();
      };
      if (currentMode === 'overlay') {
        trace(sampleRate, '#9bef91', 'rgba(49,176,75,.22)', 0);
        trace(backgroundRate, '#63d9ef', null, 0);
      } else if (currentMode === 'subtract') {
        trace(netEquivalent.map(v => v / sampleSeconds()), '#9bef91', 'rgba(49,176,75,.25)', 0);
        // Make negative channels easy to recognize.
        g.save(); g.beginPath(); g.rect(left, zero, right - left, bottom - zero); g.clip();
        g.beginPath(); netEquivalent.forEach((v, i) => i ? g.lineTo(x(i), y(v / sampleSeconds())) : g.moveTo(x(i), y(v / sampleSeconds())));
        g.strokeStyle = '#ff8b74'; g.lineWidth = 2; g.stroke(); g.restore();
      } else {
        trace(sampleRate, '#9bef91', 'rgba(49,176,75,.22)', 0);
      }
      g.fillStyle = '#d0def3'; g.textAlign = 'left'; g.fillText('0', left, h - 8);
      g.textAlign = 'center'; g.fillText('64', (left + right) / 2, h - 8);
      g.textAlign = 'right'; g.fillText('127', right, h - 8);
      g.textAlign = 'left'; g.fillText(text('cps'), 4, 15, left-6);
      const legend = currentMode === 'overlay'
        ? [[ '#9bef91', text('sample') ], [ '#63d9ef', text('background') ]]
        : currentMode === 'subtract' ? [[ '#9bef91', text('net') ], [ '#ff8b74', text('negative') ]] : [[ '#9bef91', text('sample') ]];
      g.textAlign = 'left';
      legend.forEach(([color, label], i) => {
        const lx = left + i * Math.min(170, (right - left) / 2);
        g.strokeStyle = color; g.beginPath(); g.moveTo(lx, 11); g.lineTo(lx + 17, 11); g.stroke();
        g.fillStyle = '#d0def3'; g.fillText(label, lx + 22, 15);
      });

      const sampleBandCounts = bandSum(sampleShape);
      const backgroundBandCounts = bandSum(backgroundShape);
      const backgroundAtSample = backgroundBandCounts * scale;
      const netBandCounts = sampleBandCounts - backgroundAtSample;
      sampleMetric.out.textContent = `${(sampleBandCounts / sampleSeconds()).toFixed(2)} ${text('cps')} · ${fmt(sampleBandCounts)} ${text('counts').toLowerCase()}`;
      backgroundMetric.out.textContent = `${(backgroundBandCounts / backgroundSeconds()).toFixed(2)} ${text('cps')} · ${fmt(backgroundBandCounts)} ${text('counts').toLowerCase()}`;
      totalMetric.out.textContent = `${fmt(backgroundAtSample)} ${text('counts').toLowerCase()}`;
      resultMetric.out.textContent = `${fmt(netBandCounts)} ${text('counts').toLowerCase()}`;
      resultMetric.box.dataset.negative = netBandCounts < 0 ? 'true' : 'false';
      const modeText = currentMode === 'overlay' ? text('explainOverlay') :
        currentMode === 'hidden' ? text('explainHidden') : text('explainSubtract').replace('{0}', fmt(backgroundAtSample)).replace('{1}', fmt(netBandCounts));
      note.textContent = modeText;
    }

    modeButtons.forEach(b => b.addEventListener('click', () => {
      currentMode = b.dataset.mode;
      modeButtons.forEach(item => {
        const selected = item === b;
        item.classList.toggle('main', selected);
        item.setAttribute('aria-pressed', String(selected));
      });
      draw();
    }));
    [sampleDuration, backgroundDuration].forEach(c => c.input.addEventListener('input', draw));
    ui.setLanguage = () => {
      sampleDuration.label.firstChild.textContent = text('sampleTime')+', '+text('tick');
      sampleDuration.label.title=text('sampleTime');
      backgroundDuration.label.firstChild.textContent = text('backgroundTime')+', '+text('tick');
      backgroundDuration.label.title=text('backgroundTime');
      sampleDuration.input.output.textContent = sampleDuration.input.value;
      backgroundDuration.input.output.textContent = backgroundDuration.input.value;
      modeButtons.forEach((b, i) => { b.textContent = text(['overlay', 'subtract', 'hidden'][i]); });
      chartFigure.firstChild.textContent = text('band')+' · '+text('channels')+' 68–83';
      chart.setAttribute('aria-label', text('backgroundCanvas'));
      note.textContent = '';
      background.help.textContent = text('backgroundHelp');
      [sampleMetric, backgroundMetric, totalMetric, resultMetric].forEach(m => { m.box.firstChild.textContent = text(m.key); });
      draw();
    };
    return ui;
  })();

  function refreshLanguage() {
    if (recordUi) {
      record.heading.textContent = text(record.titleKey);
      record.help.textContent = text('recordHelp');
      recordUi.setLanguage();
    }
    if (backgroundUi) {
      background.heading.textContent = text(background.titleKey);
      backgroundUi.setLanguage();
    }
  }

  const resize = () => {
    if (recordUi) recordUi.render();
    if (backgroundUi) backgroundUi.setLanguage();
  };
  if (W.ResizeObserver) {
    const observer = new ResizeObserver(resize);
    if (record) observer.observe(record.shell);
    if (background) observer.observe(background.shell);
  } else W.addEventListener('resize', resize);
  G.onRedraw(refreshLanguage);
  refreshLanguage();
})(window, document);
