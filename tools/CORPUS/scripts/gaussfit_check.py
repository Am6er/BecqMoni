# -*- coding: utf-8 -*-
u"""`V13`: чего стоит починка демпфера в `gaussfit` — измерение, а не рассуждение.

Меряется СТАДИЯ 1 конвейера корпуса на своих копиях (`scripts/_corpus_raw`),
хранившейся калибровкой и моделью разрешения ГРУППЫ из `corpus/detectors.csv`,
допусками первого прохода `corpus_calib.calibrate` (2.5 ПШПВ, ширина 0.35…2.6).
Полного корпусного прогона FSA тут нет и не нужно: вопрос — какие ЛИНИИ находит
сопоставитель, а он живёт целиком в `corpus_calib.match_lines`.
Мерка фиксирует множитель a модели a·√E по ПШПВ(662) из `detectors.csv`.
При пересборке множитель сначала оценивается по сырому спектру, затем
уточняется по опорным линиям и проходам. Кривая ПШПВ готового корпуса
описывает разрешение после подгонки.

⛔ Мерка обязана проверять не только «вернулось больше», но и «вернулось
настоящее». Поэтому считается три вещи:

1. **Что нашлось** — старым фитом (`--ref=` файл прежнего `gaussfit`) и новым,
   поимённо, с разбивкой по частям корпуса (`corpus/parts.csv`).
2. **Настоящая ли линия** — проверка бугра (`bump_ok`) по САМИМ отсчётам:
   сглаженные тройкой, они обязаны иметь ВНУТРЕННЮЮ вершину, поднятую на 3√N
   над прямой по краям окна и спадающую на столько же по ОБЕ стороны.

   ⛔ **Прежде тут стояло «гаусс не участвует вовсе», и это было неверно**
   (`T95`, найдено встречной проверкой 27.08.2026, перемерено 05.09.2026):
   последним условием шло `abs(mu - вершина) <= ПШПВ`, где `mu` — ПОДОГНАННЫЙ
   центр, приходящий аргументом. Замер зависимости, данные не менялись,
   менялся только `mu`: подстановка заведомо плохого фита (`mu` сдвинут на
   одну ПШПВ) переворачивала вердикт у **211 линий из 557** понятной части
   (доля с вершиной 61.9 % → 24.1 %), 117 из 274 непонятной, 31 из 87
   германия. Так что проверка была зависима от фита, как её ни называй.

   Теперь она разведена на ДВА независимо считаемых вопроса, и они больше не
   смешиваются в одном числе:

     * `ok` — **вершина есть**, фит в этом не участвует;
     * `mu_hit` — **фит сел ИМЕННО НА НЕЁ** (тот самый зажим по `mu`),
       считается и печатается отдельной колонкой.

   ⚖ Снятие зажима прежних чисел НЕ ТРОНУЛО: на всём корпусе оно перевернуло
   **0 вердиктов** (0 из 557 / 0 из 274 / 0 из 87) — то есть у гейта нет
   принятых линий, где настоящая вершина есть, а фит сел мимо неё дальше чем
   на ПШПВ. Прежние доли остаются в силе, но теперь это ИЗМЕРЕНО, а не
   принято на слово.

   ⚖ Мерка откалибрована по ШТАТНОМУ набору: из 473 линий, которые
   находит и прежний фит (понятная часть, 81 спектр из 81), вершину имеют
   337 — 71.2 %; у непонятной 69.9 %, и это доля по 33 спектрам ИЗ 40:
   семёрки `corpus_def.LEGACY` в мерке нет и не будет (см. `frozen_keys`).
   Это и есть уровень, с которым сравнивают долю у вернувшихся.
   ⚠ Доля «с вершиной» — величина ПРИЗНАКА, а не корпуса (`V17`): она
   печатается вместе с именем признака, и цитировать её без имени нельзя.
3. **Не выросли ли фантомы** — отрицательный контроль: тем же кодом ищутся
   линии, СДВИНУТЫЕ на ±5 ПШПВ от настоящих, то есть заведомо стоящие не там.
   Всё найденное там — ложь по построению, и сравнение старого фита с новым
   говорит, не начал ли фит лепить пики из континуума.

Запуск (ничего не меняет, ничего не пересобирает):

    python tools/CORPUS/scripts/gaussfit_check.py [--only=KEY,KEY] [--csv=файл]
                                                  [--ref=прежний_gaussfit.py]
                                                  [--raw=каталог_сырья]

`--raw=` берёт сырьё не из `scripts/_corpus_raw`, а из указанного каталога.
Это НЕ удобство: сторож охвата (`Coverage`, код возврата 3) без него нечем
проверить, а сторож, который ни разу не отказал, ничего не сторожит. Готовится
битый вход — копия каталога, где один спектр удалён или обрезан, — и мерка
обязана НАЗВАТЬ его поимённо и вернуть 3. Проверено 05.09.2026, см. `T76`.
"""
import os
import sys
import csv
import io
import importlib.util

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

import corpus_def                                     # noqa: E402
import corpus_calib                                   # noqa: E402
import calibrate                                      # noqa: E402
import build_corpus                                   # noqa: E402
import gaussfit                                       # noqa: E402
from spectrum import Spectrum                         # noqa: E402

RAW = os.path.join(HERE, '_corpus_raw')
PARTS = os.path.join(HERE, '..', 'corpus', 'parts.csv')
DETECTORS = os.path.join(HERE, '..', 'corpus', 'detectors.csv')

#: допуски первого прохода `corpus_calib.calibrate`
TOL, WLO, WHI = 2.5, 0.35, 2.6
#: на сколько ПШПВ отодвигается линия в отрицательном контроле
FAKE_OFFSET = 5.0


def load_ref(path):
    u"""Прежний `gaussfit` отдельным модулем — для сравнения бок о бок."""
    spec = importlib.util.spec_from_file_location('gaussfit_ref', path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def det_res_a():
    u"""a модели разрешения группы: FWHM(E) = a·√E, a = ПШПВ(662)/√662."""
    out = {}
    with io.open(DETECTORS, encoding='utf-8-sig', newline='') as f:
        for row in csv.DictReader(f):
            out[row['det']] = (float(row['fwhm_662_pct']) / 100.0 * 662.0
                               / np.sqrt(662.0))
    return out


def parts_of():
    out = {}
    if os.path.isfile(PARTS):
        with io.open(PARTS, encoding='utf-8-sig', newline='') as f:
            for row in csv.DictReader(f):
                out[row['spectrum']] = row['part']
    return out


# ---------------------------------------------------------------------------
# `T76`: ОХВАТ — сколько спектров каждой части мерка посчитала из скольких
# ---------------------------------------------------------------------------
#: Части корпуса в порядке печати; '?' — спектр, которого нет в `parts.csv`.
PARTS_ORDER = ('known', 'unknown', 'excluded', '?')


def frozen_keys():
    u"""Ключи, у которых своей копии в `_corpus_raw` НЕТ И НЕ БУДЕТ.

    Это семёрка `corpus_def.LEGACY` — побайтные копии исходного исследования.
    ⚠ Это СЕМЬ спектров, а не девять: в `data/calibration.json` записей 9, но
    два из них — `AS80_Th232WT20` и `RC103_Th232WT20` — идут обычным
    конвейером, своя копия в `_corpus_raw` у них есть, и заморожёнными они не
    являются. Сверено 26.08.2026: `set(calibration.json) - set(LEGACY)` —
    ровно эти два ключа, и оба лежат в `_corpus_raw`.
    В корпус они попадают готовыми из `scripts/spectra`
    (`build_corpus.main`: `shutil.copyfile`, без `extract`), а их калибровка
    берётся ГОТОВОЙ из `data/calibration.json`
    (`build_corpus.legacy_manifest`). То есть стадий 1 и 2 у них не происходит
    вовсе — и это видно в самом корпусе: в `corpus/manifest.csv` у всех семи
    пусто поле `ecal_rms_fwhm`, ровно то число, которое считают эти мерки.

    ⛔ **Поэтому «положить их в `_corpus_raw`» дефект не чинит, а прячет.**
    Файлы в `scripts/spectra` — не сырьё, а РЕЗУЛЬТАТ: их пишет
    `apply_calibration.py`, применяя готовые коэффициенты из
    `data/calibration.json`. Сверено 26.08.2026 поимённо: в
    `scripts/spectra/ASN16_Th232.xml` стоит
    `[-15.06405718884492, 0.4082753620881187, 3.193712135084497e-06]` — ровно
    поле `ecal` той же записи `calibration.json`. Подсунув такой файл стадии 1,
    мерка скормила бы ей её собственный ответ (а хранившуюся кривую
    `corpus_calib.choose` ещё и привилегирует: кандидат должен побить её с
    запасом, `keep_margin=0.9`), и семь спектров выглядели бы благополучнее
    прочих ста двадцати двух по построению. Отдельный заново сделанный
    `extract` тоже не годится: он мерил бы конвейер, которого у этих спектров
    в корпусе нет.

    Единственная честная мера — НАЗВАТЬ охват, чем `Coverage` и занимается.
    """
    return set(e['key'] for e in corpus_def.LEGACY)


class Coverage(object):
    u"""Охват мерки по частям корпуса: посчитано из объявленного.

    Правило проекта — каждое число обязано называть свою часть
    (known / unknown / excluded). Мерка, живущая на `scripts/_corpus_raw`,
    молча теряла семь спектров непонятной части и печатала «unknown 33», где
    читатель имел право прочесть «вся непонятная часть» (`T76`). Здесь
    знаменатель берётся из `corpus/parts.csv`, а не из того, что удалось
    прочитать, поэтому неполный охват виден сам, без сверки глазами.

    Стадии добавляются `add()`. У стадии есть признак `hard`:

      * `hard=True` — вход мерки. Всё, чего тут нет и что не объявлено
        замороженным (`frozen_keys`), — сломанный охват: печатается ⛔ и
        уходит в код возврата.
      * `hard=False` — отсев самой мерки (нет линий, нет неподвижного набора).
        Это не дефект, но и не «часть целиком», поэтому охват всё равно
        печатается, а число рядом с ним обязано его называть.
    """

    def __init__(self, requested=None, frozen=None):
        u"""`frozen` — ключи, отсутствие которых ОЖИДАЕМО и не есть дефект.

        ⛔ ОБЯЗАТЕЛЕН, умолчания нет (`T186`, 12.09.2026). Прежнее умолчание
        `frozen_keys()` было верно только для мерок, живущих на
        `scripts/_corpus_raw`; мерке, читающей `corpus/spectra`, семёрка
        `LEGACY` доступна наравне со всеми, и «объяснить» её пропажу значило
        бы завести новую немую дыру ровно того рода, о котором `T76`. Поэтому
        мерка НАЗЫВАЕТ, что заморожено: на `_corpus_raw` — `frozen_keys()`,
        на `corpus/spectra` — `set()`; забытый довод — отказ словами, а не
        молчаливая семёрка «ожидаемо отсутствующих».
        """
        if frozen is None:
            sys.exit(u'Coverage: довод frozen обязателен (T186): frozen_keys() для '
                     u'мерки на _corpus_raw, set() для мерки на corpus/spectra')
        self.part = parts_of()
        self.want = [e['key'] for e in corpus_def.ALL
                     if requested is None or e['key'] in requested]
        self.subset = requested is not None
        self.unknown_keys = (sorted(set(requested) - set(self.want))
                             if requested else [])
        self.frozen = set(frozen) & set(self.want)
        self.stages = []          # [(имя, множество ключей, hard)]

    # -- служебное ---------------------------------------------------------
    def order(self):
        seen = set(self.part.get(k, '?') for k in self.want)
        return [p for p in PARTS_ORDER if p in seen]

    def _by_part(self, keys):
        out = {}
        for k in keys:
            p = self.part.get(k, '?')
            out[p] = out.get(p, 0) + 1
        return out

    def add(self, name, keys, hard=False):
        u"""Записать стадию; возвращает множество ключей, которые до неё дошли."""
        ks = set(keys) & set(self.want)
        self.stages.append((name, ks, hard))
        return ks

    def declared(self, part):
        u"""Знаменатель охвата: сколько спектров этой части ОБЪЯВЛЕНО.

        Один на всех. Считать его на месте по `parts.csv` — значит завести
        вторую копию правила «сколько всего в части», а разойтись две копии
        могут молча.
        """
        return self._by_part(self.want).get(part, 0)

    def counted(self, name):
        u"""Числитель охвата стадии по частям: {'known': 81, ...}."""
        for nm, ks, _hard in self.stages:
            if nm == name:
                return self._by_part(ks)
        return {}

    def tag(self, name):
        u"""Тег рядом с итоговым числом: 'known 81/81 · unknown 33/40 (!)'."""
        dec = self._by_part(self.want)
        got = self.counted(name)
        if not got and not any(nm == name for nm, _k, _h in self.stages):
            return u'охват ?'
        bits = []
        for p in self.order():
            g, d = got.get(p, 0), dec.get(p, 0)
            bits.append(u'%s %d/%d%s' % (p, g, d, u'' if g == d else u' (!)'))
        return u'охват ' + u' · '.join(bits)

    def warn(self, name, what=u'строка'):
        u"""⚠ ПРЯМО РЯДОМ С ЧИСЛОМ: какие части посчитаны НЕ ЦЕЛИКОМ.

        У охвата два читателя, и оба обязательны. Код возврата (`report`)
        останавливает работу, когда пропало то, что пропасть не должно;
        а эта строка печатается ТАМ ЖЕ, где стоит итоговое число, потому что
        именно число цитируют — и «unknown» рядом с ним читается как вся
        непонятная часть, пока не написано обратное.

        Возвращает число неполных частей.
        """
        dec = self._by_part(self.want)
        got = self.counted(name)
        n = 0
        for p in self.order():
            g, d = got.get(p, 0), dec.get(p, 0)
            if g == d:
                continue
            n += 1
            print(u'⚠ ОХВАТ НЕПОЛОН: %s «%s» посчитана по %d спектрам из %d — '
                  u'это НЕ вся часть, и цитировать её как часть нельзя'
                  % (what, p, g, d))
        return n

    def report(self, title=u'ОХВАТ МЕРКИ'):
        u"""Печатает таблицу охвата; возвращает число НЕОБЪЯСНЁННЫХ пропусков."""
        print(u'')
        print(u'=== %s: ПОСЧИТАНО / ОБЪЯВЛЕНО В corpus/parts.csv ===' % title)
        # (`T186`) Что заморожено — вслух: читатель сводки видит, чьё
        # отсутствие мерка считает ожидаемым, а не узнаёт это по молчанию.
        print(u'заморожено (отсутствие ОЖИДАЕМО): %s'
              % (u', '.join(sorted(self.frozen)) if self.frozen else u'ничего'))
        if self.subset:
            print(u'⚠ прогон по ключу --only: знаменатель — запрошенные %d '
                  u'спектров, а не весь корпус' % len(self.want))
            if self.unknown_keys:
                print(u'⚠ в --only есть ключи, которых НЕТ в corpus_def: %s'
                      % u', '.join(self.unknown_keys))
        cols = self.order()
        dec = self._by_part(self.want)
        print(u'%-38s %s %11s' % (u'стадия',
                                  u' '.join(u'%11s' % p for p in cols),
                                  u'ВСЕГО'))
        for nm, ks, _hard in self.stages:
            got = self._by_part(ks)
            cells = []
            for p in cols:
                g, d = got.get(p, 0), dec.get(p, 0)
                cells.append(u'%11s' % (u'%d/%d%s' % (g, d,
                                                      u'' if g == d else u' !')))
            tot = u'%d/%d%s' % (len(ks), len(self.want),
                                u'' if len(ks) == len(self.want) else u' !')
            print(u'%-38s %s %11s' % (nm[:38], u' '.join(cells), tot))

        bad = 0
        shown = None            # поимённый список не повторяется у стадии,
        for nm, ks, hard in self.stages:   # которая ничего нового не потеряла
            miss = [k for k in self.want if k not in ks]
            if not miss:
                continue
            if set(miss) == shown:
                continue
            shown = set(miss)
            exp = [k for k in miss if k in self.frozen]
            unexp = [k for k in miss if k not in self.frozen]
            print(u'')
            print(u'  «%s»: вне мерки %d из %d' % (nm, len(miss), len(self.want)))
            if exp:
                print(u'    ОЖИДАЕМО — семёрка corpus_def.LEGACY, стадий 1 и 2 у '
                      u'неё в корпусе нет (%d): %s' % (len(exp),
                                                       u', '.join(sorted(exp))))
            if unexp and hard:
                bad += len(unexp)
                print(u'    ⛔ НЕОЖИДАННО, охват СЛОМАН (%d): %s'
                      % (len(unexp), u', '.join(sorted(unexp)[:12])))
            elif unexp:
                print(u'    отсеяла сама мерка — не дефект охвата, но и не часть '
                      u'целиком (%d): %s'
                      % (len(unexp), u', '.join(sorted(unexp)[:12])))
        if bad:
            print(u'')
            print(u'⛔ ОХВАТ СЛОМАН: %d спектров не посчитано и не объяснено. '
                  u'Числа мерки корпус НЕ описывают — код возврата 3.' % bad)
        return bad


# ---------------------------------------------------------------------------
# независимая проверка «бугор есть»
# ---------------------------------------------------------------------------
def bump_ok(counts, ch0, sigma0, mu=None, window=2.2):
    u"""Есть ли в окне настоящий пик — БЕЗ всякого гаусса.

    ⛔ Первый вариант проверки (максимум ОСТАТКА над прямой по краям) годился
    не полностью и был пойман на `G1S24_Y88_P5` 198.1 кэВ: там отсчёты растут
    поперёк всего окна МОНОТОННО (14672 → 25019, ни одной вершины), а остаток
    над прямой всё равно выпуклый — континуум просто изогнут, — и проверка
    говорила «да». Гаусс на такой изгиб садится шириной во всё окно
    (ПШПВ 23.1 канала при модельных 9.1) и получает z около тысячи.

    Поэтому требуется ВЕРШИНА В САМИХ ОТСЧЁТАХ: сглаженные тройкой отсчёты
    обязаны иметь ВНУТРЕННИЙ максимум, значимо (3√N) поднятый и над прямой по
    краям, и над своими соседями по ОБЕ стороны.

    ⛔ `T95`, 05.09.2026: ЗАЖИМ `abs(mu - вершина) <= ПШПВ` ИЗ ВЕРДИКТА УБРАН.
    Он делал проверку зависимой от фита при заявленной независимости — замер
    на неизменных данных с подменённым `mu` (сдвиг на одну ПШПВ) переворачивал
    вердикт у 211 линий из 557 понятной части. Ответ на вопрос «сел ли фит на
    эту вершину» никуда не делся: он возвращается ОТДЕЛЬНО (`mu_hit`) и
    считается отдельной колонкой, чтобы два разных вопроса не смешивались в
    одном числе. Снятие зажима не тронуло НИ ОДНОГО вердикта на всём корпусе
    (0 из 557 / 0 из 274 / 0 из 87), то есть прежние доли остаются в силе.

    ⚠ Признак называется `пик-3√N` и живёт также в `gate_blind_check.vertex`
    (`V17`: доля с вершиной — величина ПРИЗНАКА, цитировать только с именем).

    Возвращает (годится, высота над прямой, порог 3√N, фит сел на эту вершину).
    `mu_hit` равен None, когда `mu` не передан, и False, когда вершины нет.
    """
    n = len(counts)
    half = max(4, int(round(window * sigma0)))
    lo = int(max(0, round(ch0 - half)))
    hi = int(min(n - 1, round(ch0 + half)))
    if hi - lo + 1 < 8:
        return False, 0.0, 0.0, None
    x = np.arange(lo, hi + 1, dtype=float)
    y = np.asarray(counts[lo:hi + 1], dtype=float)
    ys = np.convolve(y, np.ones(3) / 3.0, mode='same')
    ys[0], ys[-1] = y[0], y[-1]
    edge = max(2, x.size // 6)
    xe = np.concatenate([x[:edge], x[-edge:]])
    ye = np.concatenate([y[:edge], y[-edge:]])
    try:
        b1, b0 = np.polyfit(xe, ye, 1)
    except Exception:
        b1, b0 = 0.0, float(np.median(ye))
    k = int(np.argmax(ys))
    top = float(y[k] - (b0 + b1 * x[k]))
    need = 3.0 * np.sqrt(max(y[k], 1.0))
    if k < 1 or k > x.size - 2:
        return False, top, need, False   # вершины нет — окно на склоне
    if top < need:
        return False, top, need, False   # над континуумом ничего не поднялось
    drop = min(float(ys[k] - ys[:k].min()), float(ys[k] - ys[k + 1:].min()))
    if drop < need:
        return False, top, need, False   # спада по обе стороны нет — это ступень
    mu_hit = (None if mu is None
              else bool(abs(mu - x[k]) <= sigma0 * gaussfit.FWHM_SIGMA))
    return True, top, need, mu_hit


# ---------------------------------------------------------------------------
# один спектр
# ---------------------------------------------------------------------------
def lines_of(entry, sp, res_a):
    ent = dict(entry)
    ent['wanted'] = build_corpus.wanted_lines(entry)
    calibrate.sample_lines = build_corpus.sample_lines
    return calibrate.curate(ent, lambda e: res_a * np.sqrt(max(float(e), 5.0)),
                            min_purity=0.45)


def run_match(fitter, counts, cal, lines, res_a):
    u"""`match_lines` тем или иным фитом. -> (найденное, разбеги, упоры в σ)."""
    old_ex, old_pk = corpus_calib.fit_peak_ex, corpus_calib.fit_peak
    old_gf = corpus_calib.gaussfit
    corpus_calib.fit_peak_ex = fitter['peak_ex']
    corpus_calib.fit_peak = fitter['peak']
    corpus_calib.gaussfit = fitter['mod']
    try:
        found = corpus_calib.match_lines(counts, cal, lines, res_a,
                                         tol_fwhm=TOL, width_lo=WLO, width_hi=WHI)
        noconv = list(corpus_calib.LAST_NOCONV)
        bound = list(corpus_calib.LAST_BOUND)
    finally:
        corpus_calib.fit_peak_ex, corpus_calib.fit_peak = old_ex, old_pk
        corpus_calib.gaussfit = old_gf
    return found, noconv, bound


def fake_lines(lines, res_a, sign):
    u"""Те же линии, отодвинутые на ±5 ПШПВ — отрицательный контроль."""
    out = []
    for e_ref, label, purity, e_table in lines:
        fw = res_a * np.sqrt(max(e_ref, 5.0))
        e2 = e_ref + sign * FAKE_OFFSET * fw
        if e2 < 20.0:
            continue
        out.append((e2, label + '/ЛОЖЬ', purity, e2))
    return out


def main():
    only = None
    csv_out = None
    raw_dir = RAW
    # `T76`: у кода возврата 3 появился читатель (`tools/check_corpus_coverage.py`),
    # и звать ради него ПОЛНУЮ мерку нельзя — она идёт минуты, а сторож обязан
    # укладываться в приёмку коммита. `--coverage-only` останавливает мерку сразу
    # после стадии чтения, то есть ровно там, где считается `hard=True`-стадия
    # охвата. ⛔ Второй копии правила чтения при этом НЕ ЗАВОДИТСЯ: это тот же
    # цикл по `corpus_def.ALL` и тот же `Spectrum(raw)`, просто без фитов.
    coverage_only = False
    ref_path = os.path.join(HERE, 'gaussfit_ref.py')
    for a in sys.argv[1:]:
        if a == '--coverage-only':
            coverage_only = True
        elif a.startswith('--only='):
            only = set(a.split('=', 1)[1].split(','))
        elif a.startswith('--csv='):
            csv_out = a.split('=', 1)[1]
        elif a.startswith('--raw='):
            raw_dir = a.split('=', 1)[1]
        elif a.startswith('--ref='):
            ref_path = a.split('=', 1)[1]
        elif a.startswith('--shi='):
            gaussfit.SIGMA_HI_FRAC = float(a.split('=', 1)[1])
        elif a.startswith('--slo='):
            gaussfit.SIGMA_LO_FRAC = float(a.split('=', 1)[1])
    if not os.path.isfile(ref_path):
        print(u'нет прежнего gaussfit: %s' % ref_path)
        print(u'достать: git show HEAD~1:tools/CORPUS/scripts/gaussfit.py > %s'
              % ref_path)
        return 2
    ref = load_ref(ref_path)

    def ref_peak_ex(counts, mu0, sigma0, window=2.6, nmin=8):
        return ref.fit_peak(counts, mu0, sigma0, window=window, nmin=nmin), 'ok'

    fitters = {
        # mod=gaussfit и у старого: оттуда берутся только имена исходов, а
        # `ref_peak_ex` всегда отдаёт 'ok' — прежний фит их не различал вовсе.
        'старый': dict(mod=gaussfit, peak=ref.fit_peak, peak_ex=ref_peak_ex),
        'новый': dict(mod=gaussfit, peak=gaussfit.fit_peak,
                      peak_ex=gaussfit.fit_peak_ex),
    }

    res_by_det = det_res_a()
    part_of = parts_of()
    cov = Coverage(requested=only, frozen=frozen_keys())   # мерка на _corpus_raw (T186)
    if os.path.abspath(raw_dir) != os.path.abspath(RAW):
        print(u'⚠ сырьё берётся НЕ из scripts/_corpus_raw, а из %s' % raw_dir)
    # (`T205`) ИЗЛИШЕК сырья — вслух. `Coverage` видит недостачу (объявлено, но не
    # посчитано), а файлы, которых в `corpus_def.ALL` нет вовсе, до 12.09.2026 не
    # видел никто: каталог назывался «копией стадии 1», а держал 28 чужих спектров
    # (`AS21_PuAm`, `CZT_*`, `OBS_*`, `*_25cm`…). Пары `*_bg` — законные (фон к
    # спектру), в излишек не идут. Мерки чужое не читают, числа целы, поэтому это
    # печать, а не отказ.
    known = set(e['key'] for e in corpus_def.ALL)
    stray = sorted(f[:-4] for f in os.listdir(raw_dir)
                   if f.lower().endswith('.xml') and f[:-4] not in known
                   and not f[:-4].endswith('_bg'))
    print(u'в %s спектров сверх corpus_def.ALL: %d%s'
          % (os.path.basename(os.path.normpath(raw_dir)), len(stray),
             (u' — ' + u', '.join(stray[:8]) + (u', …' if len(stray) > 8 else u''))
             if stray else u''))
    read_ok = []                  # спектры, до которых мерка вообще дошла
    rows = []
    detail = []
    for e in corpus_def.ALL:
        key = e['key']
        if only and key not in only:
            continue
        raw = os.path.join(raw_dir, key + '.xml')
        if not os.path.isfile(raw):
            print(u'%-24s НЕТ своей копии в %s'
                  % (key, os.path.basename(os.path.normpath(raw_dir))))
            continue
        res_a = res_by_det.get(e['det'])
        if res_a is None:
            print(u'%-24s НЕТ группы %s в detectors.csv' % (key, e['det']))
            continue
        try:
            sp = Spectrum(raw)
        except Exception as ex:
            print(u'%-24s ОШИБКА чтения: %s' % (key, ex))
            continue
        read_ok.append(key)
        if coverage_only:
            continue
        cal = corpus_calib.Ecal(sp.ecal, sp.n)
        lines = lines_of(e, sp, res_a)
        if not lines:
            print(u'%-24s НЕТ курированных линий — в сводку не попадёт' % key)
            continue

        got = {}
        nocv = {}
        for name, f in fitters.items():
            found, noconv, bnd = run_match(f, sp.counts, cal, lines, res_a)
            got[name] = dict((round(a['e_ref'], 3), a) for a in found)
            nocv[name] = (noconv, bnd)

        fake = dict((nm, [0, 0]) for nm in fitters)
        for sign in (+1.0, -1.0):
            fl = fake_lines(lines, res_a, sign)
            if not fl:
                continue
            for nm, f in fitters.items():
                for a in run_match(f, sp.counts, cal, fl, res_a)[0]:
                    fake[nm][0] += 1
                    ch0 = cal.channel(a['e_ref'])
                    dedch = abs(cal.dEdch(ch0))
                    fw = max(res_a * np.sqrt(max(a['e_ref'], 5.0))
                             / max(dedch, 1e-9), 1.2)
                    if bump_ok(sp.counts, ch0, fw / gaussfit.FWHM_SIGMA, a['ch'])[0]:
                        fake[nm][1] += 1
        fake_old, fake_old_bump = fake['старый']
        fake_new, fake_new_bump = fake['новый']

        only_new = sorted(set(got['новый']) - set(got['старый']))
        only_old = sorted(set(got['старый']) - set(got['новый']))
        moved = 0
        for k in set(got['новый']) & set(got['старый']):
            a, b = got['новый'][k], got['старый'][k]
            if abs(a['ch'] - b['ch']) > 0.05 * max(b['fwhm'], 1e-6):
                moved += 1

        real = 0
        miss_mu = 0               # `T95`: вершина есть, а фит сел мимо неё
        for k in only_new:
            a = got['новый'][k]
            ch0 = cal.channel(a['e_ref'])
            dedch = abs(cal.dEdch(ch0))
            fwhm_ch = max(res_a * np.sqrt(max(a['e_ref'], 5.0)) / max(dedch, 1e-9), 1.2)
            ok, top, need, mu_hit = bump_ok(
                sp.counts, ch0, fwhm_ch / gaussfit.FWHM_SIGMA, a['ch'])
            real += 1 if ok else 0
            miss_mu += 1 if (ok and mu_hit is False) else 0
            detail.append(dict(key=key, det=e['det'], part=part_of.get(key, '?'),
                               e_ref=a['e_ref'], label=a['label'], ch=a['ch'],
                               sig=a['sig'], sig_fit=a.get('sig_fit', 0.0),
                               fwhm=a['fwhm'], fwhm_model=fwhm_ch,
                               bump='да' if ok else 'НЕТ',
                               mu_hit=('—' if mu_hit is None
                                       else ('да' if mu_hit else 'НЕТ')),
                               top=top, need=need))

        rows.append(dict(key=key, det=e['det'], part=part_of.get(key, '?'),
                         old=len(got['старый']), new=len(got['новый']),
                         gain=len(only_new), lost=len(only_old), moved=moved,
                         real=real, miss_mu=miss_mu,
                         noconv_old=len(nocv['старый'][0]),
                         noconv_new=len(nocv['новый'][0]),
                         bound_new=len(nocv['новый'][1]),
                         fake_old=fake_old, fake_new=fake_new,
                         fake_old_bump=fake_old_bump,
                         fake_new_bump=fake_new_bump))

    # ---- сводка ----------------------------------------------------------
    # `T76`: охват идёт ПЕРЕД числами, а не после, и знаменатель у него из
    # `parts.csv`, а не из того, что удалось прочитать.
    cov.add(u'прочитано из _corpus_raw', read_ok, hard=True)
    if coverage_only:
        # Стадия «в сводке» не считалась — печатать её нулём было бы ложью
        # о неполном охвате там, где мерка просто не работала.
        bad = cov.report()
        print(u'')
        print(u'--coverage-only: считана ТОЛЬКО стадия чтения; чисел мерки нет.')
        return 3 if bad else 0
    cov.add(u'в сводке (есть курированные линии)', [r['key'] for r in rows])
    bad = cov.report()

    print(u'')
    print(u'%-22s %-9s %-8s %5s %5s %6s %6s %6s %6s %7s %7s' % (
        u'спектр', u'группа', u'часть', u'стар', u'нов', u'+нов', u'-пот',
        u'сдвиг', u'бугор', u'ложь_с', u'ложь_н'))
    for r in sorted(rows, key=lambda a: -a['gain']):
        if r['gain'] or r['lost'] or r['fake_new'] != r['fake_old']:
            print(u'%-22s %-9s %-8s %5d %5d %6d %6d %6d %6d %7d %7d' % (
                r['key'], r['det'], r['part'], r['old'], r['new'], r['gain'],
                r['lost'], r['moved'], r['real'], r['fake_old'], r['fake_new']))

    print(u'')
    print(u'%-10s %9s %6s %6s %6s %6s %6s %8s %8s %8s' % (
        u'часть', u'ОХВАТ', u'стар', u'нов', u'+нов', u'бугор', u'-пот',
        u'спектр+', u'ложь_с', u'ложь_н'))
    for part in PARTS_ORDER:
        sub = [r for r in rows if r['part'] == part]
        if not sub:
            continue
        # ⛔ `T76`: в этой колонке стоял ОДИН счётчик — сколько спектров попало в
        # сводку. Он читался как «вся часть» и молча означал 33 из 40. Теперь
        # рядом с числами стоит дробь, и неполнота видна в той же строке.
        # Знаменатель берётся у `Coverage`, а не считается здесь заново: второй
        # копии правила «сколько в части всего» быть не должно.
        d = cov.declared(part)
        cover = u'%d/%d%s' % (len(sub), d, u'' if len(sub) == d else u' !')
        print(u'%-10s %9s %6d %6d %6d %6d %6d %8d %8d %8d' % (
            part, cover, sum(r['old'] for r in sub), sum(r['new'] for r in sub),
            sum(r['gain'] for r in sub), sum(r['real'] for r in sub),
            sum(r['lost'] for r in sub),
            sum(1 for r in sub if r['gain']),
            sum(r['fake_old'] for r in sub), sum(r['fake_new'] for r in sub)))
        print(u'%-10s %9s %6s %6s %6s %6s %6s %8s %8d %8d  <- из них с бугром'
              % ('', '', '', '', '', '', '', '',
                 sum(r['fake_old_bump'] for r in sub),
                 sum(r['fake_new_bump'] for r in sub)))
    print(u'⛔ части НЕ СКЛАДЫВАЮТСЯ — числа разных моделей')
    print(u'⚠ «бугор» — доля по признаку `пик-3√N`; это величина ПРИЗНАКА, а не '
          u'корпуса (`V17`), цитировать только вместе с его именем.')
    # `T95`: второй вопрос — «сел ли фит НА эту вершину» — стоит отдельно и
    # больше не подмешивается в долю «бугор».
    print(u'⚠ `T95`: вершина есть, а фит сел от неё дальше ПШПВ — %d случаев '
          u'из %d (в вердикт «бугор» это БОЛЬШЕ не входит)'
          % (sum(r['miss_mu'] for r in rows), sum(r['real'] for r in rows)))
    cov.warn(u'в сводке (есть курированные линии)')

    print(u'')
    print(u'предел σ: %.2f…%.2f от затравки' % (gaussfit.SIGMA_LO_FRAC,
                                                gaussfit.SIGMA_HI_FRAC))
    print(u'исходы фита за прогон (новый): %s' % gaussfit.STATS)
    print(u'РАЗБЕГ (`LAST_NOCONV`): старый фит не различал его вовсе; новый — %d '
          u'линий. Упор в предел σ (`LAST_BOUND`): %d — это в основном '
          u'«линии нет», сторожем не служит.'
          % (sum(r['noconv_new'] for r in rows), sum(r['bound_new'] for r in rows)))
    # ⛔ Прежде здесь стояло «по корпусу». Корпус — 129 спектров, а сумма взята
    # по тем, что дошли до сводки; `T76` — ровно про эту подмену.
    print(u'   ^ не «по корпусу», а по: %s'
          % cov.tag(u'в сводке (есть курированные линии)'))

    if detail:
        print(u'')
        print(u'%-22s %8s %-22s %8s %7s %7s %6s' % (
            u'спектр', u'E, кэВ', u'линия', u'z', u'ПШПВ', u'модель', u'бугор'))
        for d in sorted(detail, key=lambda a: -a['sig'])[:60]:
            print(u'%-22s %8.2f %-22s %8.1f %7.2f %7.2f %6s' % (
                d['key'], d['e_ref'], d['label'][:22], d['sig'], d['fwhm'],
                d['fwhm_model'], d['bump']))

    if csv_out:
        with io.open(csv_out, 'w', encoding='utf-8', newline='') as f:
            w = csv.writer(f)
            w.writerow(['spectrum', 'det', 'part', 'e_ref', 'label', 'ch', 'sig',
                        'sig_fit', 'fwhm', 'fwhm_model', 'bump', 'mu_hit',
                        'top', 'need'])
            for d in detail:
                w.writerow([d['key'], d['det'], d['part'], '%.3f' % d['e_ref'],
                            d['label'], '%.3f' % d['ch'], '%.2f' % d['sig'],
                            '%.2f' % d['sig_fit'],
                            '%.3f' % d['fwhm'], '%.3f' % d['fwhm_model'],
                            d['bump'], d['mu_hit'],
                            '%.1f' % d['top'], '%.1f' % d['need']])
        print(u'\nподробности: %s' % csv_out)
    # `T76`: у признака есть ЧИТАТЕЛЬ — код возврата. 3 = охват сломан
    # (пропало то, что пропасть не должно); ожидаемая семёрка сюда не входит,
    # иначе сторож кричал бы всегда и его перестали бы слушать.
    return 3 if bad else 0


if __name__ == '__main__':
    # Мерка печатает ⛔ и ⚠: на cp1251 прогон падал `UnicodeEncodeError` в самом конце,
    # ПОСЛЕ всех вычислений и до сводки. Признак, не доехавший до бумаги, признаком не является.
    # T137: cp1251-консоль не роняет печать знаков вне неё (⛔, →, σ): приговор кодом важнее вида.
    # Кодировка utf-8, а не «replace/backslashreplace при cp1251»: по замеру G5 06.09.2026
    # (handover/g5-cp1251/04-readers.md) оба канала агента и check_all.py декодируют utf-8, и
    # при cp1251 ВЕСЬ русский приходит как ������. Решение Amber 06.09.2026 — utf-8 тем же
    # блоком (G7). Блок в теле __main__, а не у импортов: модуль импортируют, и потоки
    # импортёра трогать нельзя.
    for _stream in (sys.stdout, sys.stderr):
        try:
            _stream.reconfigure(encoding='utf-8', errors='replace')
        except (AttributeError, ValueError):  # поток подменён (StringIO) или закрыт
            pass
    sys.exit(main())
