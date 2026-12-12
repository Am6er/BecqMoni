/* Two small, self-contained spectrogram exercises for spectrogram.html. */
(function (W, D) {
  'use strict';
  const host = D.getElementById('waterfall-games');
  const G = W.GUIDE;
  if (!host || !G) return;

  const words = {
    ru: {
      g1: '1. Найдите всплеск во времени', d1: 'Протяните мышь или палец по вертикали. Выделите только яркие строки всплеска. Время идёт сверху вниз.',
      first: 'Первая строка', last: 'Последняя строка', check: 'Проверить', hint: 'Подсказка', again: 'Начать заново',
      prompt1: 'Выделите интервал со всплеском.', hint1: 'Первая яркая строка идёт сразу после 7-й. Всплеск длится четыре строки.',
      g2: '2. Выберите полосу энергии', d2: 'Протяните по спектру полосу шириной 30–50 кэВ. Совместите её центр с линией 662 кэВ с точностью до 5 кэВ.',
      low: 'От, кэВ', high: 'До, кэВ', prompt2: 'Охватите линию 662 кэВ, сохранив полосу достаточно узкой.',
      hint2: 'Отложите по 20 кэВ в обе стороны от жёлтой линии.',
      retry1: 'Попробуйте выделить строки вокруг яркого всплеска.', win1: 'Верно! Вы выделили время события.',
      retry2: 'Полоса пока не охватывает линию 662 кэВ достаточно точно.', win2: 'Отлично! Полоса накрыла пик 662 кэВ.',
      keyboard: 'Используйте Tab и клавиши со стрелками для точной настройки границ.', mapAlt: 'Синтетическая карта счёта по времени и энергии. Яркое событие отмечено в центре.', graphAlt: 'Синтетический спектр с пиком около 662 кэВ.'
    },
    en: {
      g1: '1. Find the event in time', d1: 'Drag vertically with a mouse or finger to select just the bright rows of the burst. Time runs down the map.',
      first: 'First row', last: 'Last row', check: 'Check', hint: 'Hint', again: 'Try again',
      prompt1: 'Select the interval containing the burst.', hint1: 'The first bright row follows row 7. The burst lasts four rows.',
      g2: '2. Choose an energy band', d2: 'Drag across the spectrum to select a band 30–50 keV wide. Centre it within 5 keV of the 662 keV line.',
      low: 'From, keV', high: 'To, keV', prompt2: 'Cover the 662 keV line with a reasonably narrow band.',
      hint2: 'Try placing the edges 20 keV either side of the yellow line.',
      retry1: 'Try selecting the rows around the bright burst.', win1: 'Correct! You selected the event interval.',
      retry2: 'The band does not cover the 662 keV line closely enough yet.', win2: 'Great! The band covers the 662 keV peak.',
      keyboard: 'Use Tab and the arrow keys to adjust the boundaries precisely.', mapAlt: 'Synthetic count-rate map by time and energy. A bright event appears near the centre.', graphAlt: 'Synthetic spectrum with a peak near 662 keV.'
    }
  };
  const text = (key) => (words[G.lang] || words.en)[key];
  const el = (tag, cls, content) => { const n = D.createElement(tag); if (cls) n.className = cls; if (content) n.textContent = content; return n; };
  const clamp = (v, a, b) => Math.max(a, Math.min(b, v));

  const lead = el('p', 'wf-game-keys', text('keyboard'));
  const grid = el('div', 'wf-games-grid');
  host.append(grid, lead);

  function makeCard() {
    const card = el('article', 'card wf-game');
    const title = el('h3');
    const intro = el('p', 'wf-game-intro');
    const canvas = el('canvas', 'wf-game-canvas');
    canvas.tabIndex = 0;
    canvas.setAttribute('role', 'img');
    const controls = el('div', 'wf-game-controls');
    const status = el('p', 'wf-game-status');
    status.setAttribute('role', 'status');
    status.setAttribute('aria-live', 'polite');
    const actions = el('div', 'row wf-game-actions');
    const hint = el('p', 'wf-game-hint');
    hint.hidden = true;
    const check = el('button', 'btn main', text('check'));
    const showHint = el('button', 'btn', text('hint'));
    const again = el('button', 'btn', text('again'));
    actions.append(check, showHint, again);
    card.append(title, intro, canvas, controls, actions, hint, status);
    grid.append(card);
    return { card, title, intro, canvas, controls, status, hint, check, showHint, again };
  }

  const timeGame = makeCard();
  const bandGame = makeCard();
  let time = { first: 1, last: 16 };
  let band = { low: 0, high: 1000 };

  function rangeControl(root, key, min, max, value, onInput) {
    const label = el('label', 'wf-range-label');
    label.textContent = text(key);
    const valueText = el('output', 'wf-range-value');
    const input = el('input', 'wf-range');
    input.type = 'range'; input.min = String(min); input.max = String(max); input.value = String(value);
    input.setAttribute('aria-label', text(key));
    input.addEventListener('input', () => { valueText.value = input.value; valueText.textContent = input.value; onInput(+input.value); });
    label.append(input, valueText);
    root.controls.append(label);
    return input;
  }

  let firstInput, lastInput, lowInput, highInput;
  function setTime(first, last) {
    time.first = clamp(first, 1, 16); time.last = clamp(last, time.first, 16);
    firstInput.value = String(time.first); lastInput.min = String(time.first); lastInput.value = String(time.last);
    firstInput.nextSibling.value = firstInput.value; firstInput.nextSibling.textContent = firstInput.value;
    lastInput.nextSibling.value = lastInput.value; lastInput.nextSibling.textContent = lastInput.value;
    clearStatus(timeGame, 'prompt1');
    drawMap();
  }
  function setBand(low, high) {
    band.low = clamp(low, 0, 980); band.high = clamp(high, band.low + 20, 1000);
    lowInput.value = String(band.low); highInput.max = '1000'; highInput.min = String(band.low + 20); highInput.value = String(band.high);
    lowInput.nextSibling.value = lowInput.value; lowInput.nextSibling.textContent = lowInput.value;
    highInput.nextSibling.value = highInput.value; highInput.nextSibling.textContent = highInput.value;
    clearStatus(bandGame, 'prompt2');
    drawBand();
  }

  firstInput = rangeControl(timeGame, 'first', 1, 16, time.first, v => setTime(v, Math.max(v, time.last)));
  lastInput = rangeControl(timeGame, 'last', 1, 16, time.last, v => setTime(Math.min(v, time.first), v));
  lowInput = rangeControl(bandGame, 'low', 0, 980, band.low, v => setBand(v, Math.max(v + 20, band.high)));
  highInput = rangeControl(bandGame, 'high', 20, 1000, band.high, v => setBand(Math.min(v - 20, band.low), v));

  function canvasSize(canvas, ratio) {
    const box = canvas.getBoundingClientRect();
    const dpr = Math.min(2, W.devicePixelRatio || 1);
    const width = Math.max(280, box.width || 640), height = Math.round(width / ratio);
    if (canvas.width !== Math.round(width * dpr) || canvas.height !== Math.round(height * dpr)) {
      canvas.width = Math.round(width * dpr); canvas.height = Math.round(height * dpr);
    }
    canvas.plotSize = { width, height };
    const ctx = canvas.getContext('2d');
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    return { ctx, width, height };
  }
  function drawMap() {
    const { ctx: c, width: w, height: h } = canvasSize(timeGame.canvas, 2.5);
    const left = 44, top = 12, right = w - 12, bottom = h - 25;
    const cw = (right - left) / 32, rh = (bottom - top) / 16;
    c.clearRect(0, 0, w, h); c.fillStyle = '#071326'; c.fillRect(0, 0, w, h);
    for (let r = 0; r < 16; r++) for (let x = 0; x < 32; x++) {
      const base = 10 + 16 * Math.exp(-Math.pow((x - 11) / 5, 2)) + 7 * Math.exp(-Math.pow((x - 26) / 7, 2));
      const burst = r >= 7 && r <= 10 ? 84 * Math.exp(-Math.pow((x - 18) / 4.8, 2)) : 0;
      const v = Math.min(1, (base + burst + ((r * 13 + x * 7) % 17)) / 112);
      c.fillStyle = `hsl(${196 - 156 * v} ${70 + 15 * v}% ${9 + 51 * v}%)`;
      c.fillRect(left + x * cw, top + r * rh, cw + 0.6, rh + 0.6);
    }
    c.fillStyle = 'rgba(255,204,51,.23)'; c.fillRect(left, top + (time.first - 1) * rh, right - left, (time.last - time.first + 1) * rh);
    c.strokeStyle = '#ffcc33'; c.lineWidth = 2;
    c.strokeRect(left, top + (time.first - 1) * rh, right - left, (time.last - time.first + 1) * rh);
    c.fillStyle = '#d9e8ff'; c.font = '12px system-ui'; c.textAlign = 'right';
    for (let r = 0; r < 16; r += 3) c.fillText(String(r + 1), left - 8, top + (r + 0.7) * rh);
    c.textAlign = 'center'; c.fillText(G.lang === 'ru' ? 'Строки · время ↓' : 'Rows · time ↓', (left + right) / 2, h - 5);
  }
  function drawBand() {
    const { ctx: c, width: w, height: h } = canvasSize(bandGame.canvas, 2.5);
    const left = 22, top = 12, right = w - 19, bottom = h - 24, plotH = bottom - top;
    c.clearRect(0, 0, w, h); c.fillStyle = '#101a2e'; c.fillRect(0, 0, w, h);
    const curve = e => 0.08 + 0.8 * Math.exp(-Math.pow((e - 662) / 22, 2)) + 0.38 * Math.exp(-Math.pow((e - 180) / 55, 2)) + 0.2 * Math.exp(-Math.pow((e - 940) / 42, 2));
    const y = e => bottom - curve(e) * plotH;
    const x = e => left + (right - left) * e / 1000;
    c.fillStyle = 'rgba(255,204,51,.22)'; c.fillRect(x(band.low), top, x(band.high) - x(band.low), plotH);
    c.strokeStyle = '#425777'; c.lineWidth = 1;
    for (const e of [0, 200, 400, 600, 800, 1000]) { c.beginPath(); c.moveTo(x(e), top); c.lineTo(x(e), bottom); c.stroke(); c.fillStyle = '#d9e8ff'; c.font = '11px system-ui'; c.textAlign = 'center'; c.fillText(String(e), x(e), h - 5); }
    c.beginPath(); c.moveTo(x(0), y(0)); for (let e = 2; e <= 1000; e += 2) c.lineTo(x(e), y(e));
    c.lineTo(x(1000), bottom); c.lineTo(x(0), bottom); c.closePath(); c.fillStyle = 'rgba(42,172,78,.75)'; c.fill();
    c.beginPath(); for (let e = 0; e <= 1000; e += 2) { if (!e) c.moveTo(x(e), y(e)); else c.lineTo(x(e), y(e)); }
    c.strokeStyle = '#9bef91'; c.lineWidth = 1.5; c.stroke();
    c.strokeStyle = '#ffe05c'; c.lineWidth = 2; c.beginPath(); c.moveTo(x(662), top); c.lineTo(x(662), bottom); c.stroke();
    c.fillStyle = '#ffe05c'; c.textAlign = 'left'; c.fillText('662', x(662) + 16, top + 10);
    for (const edge of [band.low, band.high]) c.fillRect(x(edge) - 1, top, 2, plotH);
    c.fillStyle = '#d9e8ff'; c.textAlign = 'right'; c.fillText(G.lang === 'ru' ? 'кэВ' : 'keV', right - 4, top + 10);
  }

  function canvasDrag(canvas, direction, setter) {
    let start = null;
    const point = e => {
      const r = canvas.getBoundingClientRect();
      const { width, height } = canvas.plotSize;
      const y = (e.clientY - r.top - canvas.clientTop) * height / canvas.clientHeight;
      const x = (e.clientX - r.left - canvas.clientLeft) * width / canvas.clientWidth;
      return direction === 'y' ? clamp(1 + Math.floor((y - 12) * 16 / (height - 37)), 1, 16)
        : clamp(Math.round((x - 22) * 1000 / (width - 41)), 0, 1000);
    };
    canvas.addEventListener('pointerdown', e => { if (!e.isPrimary || e.button !== 0) return; start = point(e); canvas.setPointerCapture(e.pointerId); setter(start, start); e.preventDefault(); });
    canvas.addEventListener('pointermove', e => { if (start !== null && (e.buttons || e.pointerType === 'touch')) setter(Math.min(start, point(e)), Math.max(start, point(e))); });
    canvas.addEventListener('pointerup', e => { if (start !== null) { setter(Math.min(start, point(e)), Math.max(start, point(e))); start = null; } });
    canvas.addEventListener('lostpointercapture', () => { start = null; });
    canvas.addEventListener('keydown', e => {
      if (!['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight'].includes(e.key)) return;
      e.preventDefault(); const step = e.shiftKey ? 3 : 1;
      if (direction === 'y') setTime(time.first + (e.key === 'ArrowUp' ? -step : e.key === 'ArrowDown' ? step : 0), time.last + (e.key === 'ArrowDown' ? step : e.key === 'ArrowUp' ? -step : 0));
      else {
        const delta = e.key === 'ArrowLeft' ? -step : e.key === 'ArrowRight' ? step : 0;
        setBand(band.low + delta, band.high + delta);
      }
    });
  }
  canvasDrag(timeGame.canvas, 'y', (a, b) => setTime(a, Math.max(a, b)));
  canvasDrag(bandGame.canvas, 'x', (a, b) => setBand(Math.min(a, Math.max(0, b - 20)), Math.max(a + 20, b)));

  function clearStatus(game, key) {
    game.status.className = 'wf-game-status';
    game.status.dataset.key = key;
    game.status.textContent = text(key);
  }

  function setStatus(game, key, good) {
    game.status.dataset.key = key;
    game.status.textContent = text(key);
    game.status.classList.toggle('is-good', good);
    game.status.classList.toggle('is-bad', !good);
  }
  function refreshLanguage() {
    lead.textContent = text('keyboard');
    timeGame.title.textContent = text('g1'); timeGame.intro.textContent = text('d1');
    bandGame.title.textContent = text('g2'); bandGame.intro.textContent = text('d2');
    timeGame.check.textContent = bandGame.check.textContent = text('check');
    timeGame.showHint.textContent = bandGame.showHint.textContent = text('hint');
    timeGame.again.textContent = bandGame.again.textContent = text('again');
    timeGame.canvas.setAttribute('aria-label', text('mapAlt')); bandGame.canvas.setAttribute('aria-label', text('graphAlt'));
    firstInput.setAttribute('aria-label', text('first')); lastInput.setAttribute('aria-label', text('last'));
    lowInput.setAttribute('aria-label', text('low')); highInput.setAttribute('aria-label', text('high'));
    [[firstInput, 'first'], [lastInput, 'last'], [lowInput, 'low'], [highInput, 'high']].forEach(([input, key]) => {
      input.parentElement.firstChild.nodeValue = text(key);
    });
    timeGame.hint.textContent = text('hint1'); bandGame.hint.textContent = text('hint2');
    timeGame.status.textContent = text(timeGame.status.dataset.key || 'prompt1');
    bandGame.status.textContent = text(bandGame.status.dataset.key || 'prompt2');
    drawMap(); drawBand();
  }

  timeGame.check.addEventListener('click', () => {
    const good = time.first === 8 && time.last === 11;
    setStatus(timeGame, good ? 'win1' : 'retry1', good);
  });
  bandGame.check.addEventListener('click', () => {
    const good = band.high - band.low >= 30 && band.high - band.low <= 50 && Math.abs((band.low + band.high) / 2 - 662) <= 5;
    setStatus(bandGame, good ? 'win2' : 'retry2', good);
  });
  timeGame.showHint.addEventListener('click', () => { timeGame.hint.hidden = !timeGame.hint.hidden; });
  bandGame.showHint.addEventListener('click', () => { bandGame.hint.hidden = !bandGame.hint.hidden; });
  timeGame.again.addEventListener('click', () => { setTime(1, 16); timeGame.hint.hidden = true; timeGame.status.className = 'wf-game-status'; timeGame.status.textContent = text('prompt1'); });
  bandGame.again.addEventListener('click', () => { setBand(0, 1000); bandGame.hint.hidden = true; bandGame.status.className = 'wf-game-status'; bandGame.status.textContent = text('prompt2'); });
  G.onRedraw(refreshLanguage);
  setTime(1, 16); setBand(0, 1000);
  refreshLanguage();
})(window, document);
