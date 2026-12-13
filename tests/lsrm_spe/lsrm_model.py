import sys; sys.stdout.reconfigure(encoding='utf-8')

import os
import run_lsrm_spe as D
import lsrm_scen as S

# относительная допустимая погрешность ширины (каналы * dE/dch против полинома ЛСРМ в кэВ)
TOL_WIDTH = 1e-6
# относительная допустимая погрешность точного пересчёта при изменении числа каналов
TOL_RESCALE = 1e-9
# относительная допустимая погрешность коэффициентов FWHM при цикле через .xml
TOL_XML = 1e-9
# относительная допустимая погрешность массы и объёма в круге через .xml (печать G10: 5e-10)
TOL_MV = 1e-9


def _fmt_num(v):
    # форматирование числа: -1 -> н/д, иначе %.3g
    if v is None:
        return "н/д"
    try:
        if float(v) == -1.0:
            return "н/д"
    except (TypeError, ValueError):
        pass
    return "%.3g" % v


def _fmt_bool(v):
    # булево значение в строку
    return "да" if v else "нет"


def _pair_first(text):
    # первое число из "значение;погрешность" либо None
    try:
        return float(str(text).split(";")[0])
    except (TypeError, ValueError):
        return None


def _mass_volume_ok(src_hdr, out_hdr):
    # положительное значение должно дойти до записи с точностью TOL_MV (относительно), неположительное и отсутствующее — не записываться
    parts, ok = [], True
    for key in ("SAMPLEMASS", "SAMPLEVOLUME"):
        s = _pair_first(src_hdr.get(key))
        o = _pair_first(out_hdr.get(key))
        if s is not None and s > 0:
            good = o is not None and abs(o - s) <= TOL_MV * abs(s)
        else:
            good = o is None
        ok = ok and good
        parts.append("%s -> %s" % (s, o))
    return ok, "; ".join(parts)


def run_model(exeDir, workDir):
    # компиляция сценариев и подготовка входных файлов
    S.compile_scen(exeDir)
    inputs = S.prepare_inputs(workDir)
    paths = D.FIXTURES + D.LABSUMS
    tag_counter = 0
    all_ok = True

    # Таблица 1: проверка модели ширины, пересчёта и копии
    rows1 = []
    for p in paths:
        tag_counter += 1
        tag = "m%d" % tag_counter
        res, spe, err = S.run_scen(exeDir, workDir, "modelcheck", p, "-", tag)
        if err is not None:
            rows1.append([os.path.basename(p), err, "", "", "", "FAIL"])
            all_ok = False
            continue
        if res is None:
            rows1.append([os.path.basename(p), "нет JSON", "", "", "", "FAIL"])
            all_ok = False
            continue
        dw = res.get("devWidth")
        dr = res.get("devRescale")
        cs = res.get("cloneSame")
        mn = res.get("monotonic")
        ok = (dw is not None and dw <= TOL_WIDTH and
              dr is not None and dr <= TOL_RESCALE and
              cs is True and mn is True)
        rows1.append([
            p,
            _fmt_num(dw),
            _fmt_num(dr),
            _fmt_bool(cs),
            _fmt_bool(mn),
            "ok" if ok else "FAIL"
        ])
        if not ok:
            all_ok = False
    D.print_table("Проверка 7а: модель ширины ЛСРМ, пересчёт, копия",
                  ["файл", "devWidth", "devRescale", "cloneSame", "monotonic", "итог"],
                  rows1)

    # Таблица 2: FWHM через .xml
    rows2 = []
    for p in paths:
        tag_counter += 1
        tag = "m%d" % tag_counter
        res, spe, err = S.run_scen(exeDir, workDir, "xml", p, "-", tag)
        if err is not None:
            rows2.append([os.path.basename(p), err, "", "", "FAIL"])
            all_ok = False
            continue
        if res is None:
            rows2.append([os.path.basename(p), "нет JSON", "", "", "FAIL"])
            all_ok = False
            continue
        try:
            out_hdr = S.header(spe)
            src_hdr = S.header(p)
        except Exception as e:
            rows2.append([os.path.basename(p), str(e), "", "", "FAIL"])
            all_ok = False
            continue
        fwhm_out = out_hdr.get("FWHM")
        fwhm_src = src_hdr.get("FWHM")
        poly_out = S.poly(fwhm_out) if fwhm_out is not None else None
        poly_src = S.poly(fwhm_src) if fwhm_src is not None else None
        ok = S.same_poly(poly_out, poly_src, TOL_XML)
        mv_ok, mv_text = _mass_volume_ok(src_hdr, out_hdr)
        ok = ok and mv_ok
        rows2.append([
            os.path.basename(p),
            str(fwhm_src) if fwhm_src is not None else "нет",
            str(fwhm_out) if fwhm_out is not None else "нет",
            mv_text,
            "ok" if ok else "FAIL"
        ])
        if not ok:
            all_ok = False
    D.print_table("Проверка 7б: FWHM через .xml (импорт, сохранить .xml, открыть, экспорт)",
                  ["файл", "ключ FWHM в источнике", "ключ FWHM в записи", "масса/объём источник -> запись", "итог"],
                  rows2)

    # Таблица 3: поиск пиков с моделью и с подгонкой
    rows3 = []
    for key in ("m0", "hpge"):
        p = inputs[key]
        tag_counter += 1
        tag = "m%d" % tag_counter
        res, spe, err = S.run_scen(exeDir, workDir, "peaks", p, "-", tag)
        if err is not None:
            rows3.append([os.path.basename(p), err, "", "", "", "FAIL", "", ""])
            all_ok = False
            continue
        if res is None:
            rows3.append([os.path.basename(p), "нет JSON", "", "", "", "FAIL", "", ""])
            all_ok = False
            continue
        pm = res.get("peaksModel")
        pf = res.get("peaksFit")
        fok = res.get("fitOk")
        fdev = res.get("fitDev")
        ok = pm is not None and pm > 0
        rows3.append([
            p,
            _fmt_num(pm),
            _fmt_num(pf),
            _fmt_bool(fok),
            _fmt_num(fdev),
            "ok" if ok else "FAIL",
            str(res.get("energiesModel", "")),
            _fmt_num(res.get("peaksDefault")) + " (" + str(res.get("energiesDefault", "")) + ")"
        ])
        if not ok:
            all_ok = False
    D.print_table("Проверка 7в: поиск пиков с моделью ЛСРМ и с подогнанной Sqrt-моделью",
                  ["файл", "пиков с моделью", "пиков с Sqrt-подгонкой", "подгонка прошла", "расхождение подгонки", "итог", "энергии пиков с моделью, кэВ", "пиков с кривой по умолчанию"],
                  rows3)

    # Таблица 4: проверка разумности подгонки (только для кривых не из модели ЛСРМ)
    rows4 = []
    for key in ("m0", "hpge"):
        tag_counter += 1
        res, spe, err = S.run_scen(exeDir, workDir, "sanity", inputs[key], "-", "m%d" % tag_counter)
        if err is not None or res is None:
            rows4.append([os.path.basename(inputs[key]), str(err), "", "", "FAIL"])
            all_ok = False
            continue
        ok = res.get("goodSane") is True and res.get("negativeSane") is False and res.get("wideSane") is False
        rows4.append([os.path.basename(inputs[key]), _fmt_bool(res.get("goodSane")), _fmt_bool(res.get("negativeSane")) + ": " + str(res.get("negativeWhy")), _fmt_bool(res.get("wideSane")) + ": " + str(res.get("wideWhy")), "ok" if ok else "FAIL"])
        all_ok = all_ok and ok
    D.print_table("Проверка 7г: разумность подгонки FWHM (допуск 5 %, ширина > 0 на 30-3000 кэВ)",
                  ["файл", "годная принята (ждём да)", "отрицательная принята (ждём нет)", "вдвое шире принята (ждём нет)", "итог"],
                  rows4)

    # Таблица 6: панель калибровки по FWHM показывает модель ЛСРМ (создана без показа на экране, снимок — DrawToBitmap)
    rows6 = []
    for key in ("m0", "hpge", "synth_tail"):
        tag_counter += 1
        png = os.path.join(workDir, "shots", "panel_%s.png" % key)
        res, spe, err = S.run_scen(exeDir, workDir, "panel", inputs[key], png, "m%d" % tag_counter)
        if err is not None or res is None:
            rows6.append([key, str(err), "", "", "", "FAIL"])
            all_ok = False
            continue
        ok6 = (res.get("hasModel") is True and res.get("panelVisible") is True and res.get("formulaVisible") is True
               and res.get("comboVisible") is True and res.get("comboIndex") == 3 and "ЛСРМ" in str(res.get("formula")))
        rows6.append([key, _fmt_bool(res.get("hasModel")), _fmt_bool(res.get("panelVisible")),
                      "%s / %s" % (res.get("comboIndex"), res.get("comboText")), str(res.get("formula"))[:60], "ok" if ok6 else "FAIL"])
        all_ok = all_ok and ok6
    D.print_table("Проверка 7е: панель FWHM показывает модель ЛСРМ (панель, список кривых, формула)",
                  ["файл", "модель есть", "панель видна", "кривая в списке", "формула", "итог"], rows6)

    # Таблица 7ж: ширина убывает на начале шкалы дольше допустимого - модель не строится
    tag_counter += 1
    res, spe, err = S.run_scen(exeDir, workDir, "attach", inputs["synth_head"], "lsrm", "m%d" % tag_counter)
    ok8 = err is None and res is not None and res.get("type") != "LsrmSqrtPolyFwhmCalibration"
    D.print_table("Проверка 7ж: убывающая ширина на начале шкалы (>10 %) - модель не строится",
                  ["файл", "тип кривой", "итог"],
                  [["synth_head", str(res.get("type") if res else err), "ok" if ok8 else "FAIL"]])
    all_ok = all_ok and ok8

    # Таблица 5: поле окна хранит значение меньше шага без округления (создано без показа)
    tag_counter += 1
    res, spe, err = S.run_scen(exeDir, workDir, "uibox", "-", "-", "m%d" % tag_counter)
    ok5 = err is None and res is not None and abs(res.get("kgValue", 0) - 0.0005) < 1e-15 and abs(res.get("gValue", 0) - 0.5) < 1e-12 and abs(res.get("kgBack", 0) - 0.0005) < 1e-15
    D.print_table("Проверка 7д: поле массы окна не округляет значение меньше шага (кг: 0,0005; г: 0,5)",
                  ["поле, кг", "поле, г", "обратно в double", "итог"],
                  [[str(res.get("kgValue")) if res else str(err), str(res.get("gValue")) if res else "", str(res.get("kgBack")) if res else "", "ok" if ok5 else "FAIL"]])
    all_ok = all_ok and ok5

    return all_ok
