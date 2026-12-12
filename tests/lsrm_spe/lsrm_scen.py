import sys; sys.stdout.reconfigure(encoding='utf-8')
import os
import json
import subprocess
import shutil

import run_lsrm_spe as D

TOL_FWHM_DOC = 0.05

CASES = [
    ("1", "смена калибровки энергии", "energy", "m0", "dash", [("exact_file", "a", 0)]),
    ("1", "смена калибровки энергии", "energy", "hpge", "dash", [("exact_file", "a", 0)]),
    ("2", "кривая ширины заменена другой моделью", "fwhmother", "m0", "dash", [("not_exact_file", "a", 0), ("docfit_or_absent", None, 0)]),
    ("2", "кривая ширины заменена другой моделью", "fwhmother", "hpge", "dash", [("not_exact_file", "a", 0), ("docfit_or_absent", None, 0)]),
    ("2", "коэффициенты кривой ЛСРМ изменены", "fwhmfit", "m0", "dash", [("not_exact_file", "a", 0)]),
    ("3", "та же кривая записана заново", "fwhmsame", "m0", "dash", [("exact_file", "a", 0)]),
    ("3", "та же кривая записана заново", "fwhmsame", "hpge", "dash", [("exact_file", "a", 0)]),
    ("4", "второй импорт в тот же документ", "second", "cyl", "hpge", [("exact_file", "b", 0)]),
    ("4", "второй импорт в тот же документ", "second", "m0", "hpge", [("exact_file", "b", 0), ("card_like_source", "b", 0)]),
    ("4", "второй импорт в тот же документ", "second", "m0", "stripped", [("absent_fwhm", None, 0)]),
    ("4", "второй импорт без массы и объёма", "second", "m0", "co60", [("mass_absent", None, 0), ("volume_absent", None, 0)]),
    ("6", "отказавший импорт CSV не трогает документ", "csvfail", "m0", "csvbad", [("exact_file", "a", 0), ("card_like_source", "a", 0), ("mass_like_source", "a", 0), ("volume_like_source", "a", 0)]),
    ("6", "успешная замена CSV сбрасывает всё прежнее", "csvok", "m0", "csvok", [("not_exact_file", "a", 0), ("card_absent", None, 0), ("mass_absent", None, 0), ("volume_absent", None, 0)]),
    ("5", "очистка спектра", "clear", "m0", "dash", [("exact_file", "a", 0)]),
    ("5", "очистка спектра", "clear", "hpge", "dash", [("exact_file", "a", 0)]),
    ("6", "замена спектра другим форматом", "replace", "m0", "wt20", [("not_exact_file", "a", 0), ("docfit_or_absent", None, 0)]),
    ("6", "замена спектра другим форматом", "replace", "hpge", "wt20", [("not_exact_file", "a", 0), ("docfit_or_absent", None, 0), ("card_absent", None, 0)]),
    ("7", "через .xml", "xml", "m0", "dash", [("exact_file", "a", 0), ("mass_like_source", "a", 0), ("volume_like_source", "a", 0)]),
    ("7", "через .xml", "xml", "hpge", "dash", [("exact_file", "a", 0)]),
    ("7", "через .xml", "xml", "ba", "dash", [("mass_absent", None, 0), ("volume_absent", None, 0)]),
    ("8", "документ не из LSRM", "foreign", "amber", "dash", [("docfit_or_absent", None, 0), ("mass_absent", None, 0), ("volume_absent", None, 0)]),
    ("8", "документ не из LSRM", "newn42", "dash", "wt20", [("docfit_or_absent", None, 0), ("mass_absent", None, 0), ("volume_absent", None, 0)]),
    ("9", "копия результата", "clone", "m0", "dash", [("exact_file", "a", 0), ("card_like_source", "a", 0), ("volume_like_source", "a", 0)]),
    ("9", "копия результата", "clone", "hpge", "dash", [("exact_file", "a", 0), ("card_like_source", "a", 0)]),
    ("10", "в документе уже нестандартная кривая", "preset", "hpge", "dash", [("exact_file", "a", 0)]),
    ("11", "масса и объём введены пользователем", "entered", "ba", "dash", [("mass_equals", 1000, 0), ("volume_equals", 1000, 0)]),
    ("11", "масса и объём введены пользователем", "userset", "ba", "dash", [("mass_equals", 700, 0), ("volume_equals", 2000, 0)]),
    ("14", "хвост шкалы: ширина чуть убывает за пределами подгонки", "xml", "synth_tail", "dash", [("exact_file", "a", 0)]),
    ("13", "малые масса и объём 0,5 г / 0,05 мл", "clone", "synth_small", "dash", [("mass_rel", 0.5, 0), ("volume_rel", 0.05, 0)]),
    ("13", "малые масса и объём 0,5 г / 0,05 мл через .xml", "xml", "synth_small", "dash", [("mass_rel", 0.5, 0), ("volume_rel", 0.05, 0)]),
    ("13", "около нуля 1e-6 г / 1e-6 мл через .xml", "xml", "synth_tiny", "dash", [("mass_rel", 1e-6, 0), ("volume_rel", 1e-6, 0)]),
    ("13", "большие 250000 г / 300000 мл через .xml", "xml", "synth_big", "dash", [("mass_rel", 250000, 0), ("volume_rel", 300000, 0)]),
    ("13", "ноль: не записывается, причина в примечании", "xml", "synth_zero", "dash", [("mass_absent", None, 0), ("volume_absent", None, 0), ("note_mentions", "SAMPLEMASS", 0), ("note_mentions", "SAMPLEVOLUME", 0)]),
    ("13", "отрицательные: не записываются, причина в примечании", "clone", "synth_neg", "dash", [("mass_absent", None, 0), ("volume_absent", None, 0), ("note_mentions", "SAMPLEMASS", 0), ("note_mentions", "SAMPLEVOLUME", 0)]),
]


def header(path):
    """Читает текстовый заголовок LSRM-файла до маркера SPECTR= и возвращает словарь ключей."""
    with open(path, 'rb') as f:
        data = f.read()
    idx = data.find(b'SPECTR=')
    if idx == -1:
        idx = len(data)
    head = data[:idx].decode('cp1251', errors='replace')
    res = {}
    for line in head.split('\r\n'):
        if '=' in line:
            k, v = line.split('=', 1)
            res[k.strip()] = v.strip()
    return res


def poly(text):
    """Разбирает строку полинома в список коэффициентов, отбрасывая степень и хвостовые нули."""
    if not text:
        return None
    parts = text.split(',')
    if len(parts) < 2:
        return None
    try:
        coeffs = [float(x) for x in parts[1:]]
    except ValueError:
        return None
    while len(coeffs) > 1 and coeffs[-1] == 0.0:
        coeffs.pop()
    return coeffs


def fwhm_at(c, e):
    """Вычисляет значение полинома ширины в точке энергии e."""
    if not c:
        return 0.0
    se = e ** 0.5
    res = 0.0
    for k in range(len(c)):
        res += c[k] * (se ** k)
    return res


def same_poly(a, b, tol=1e-9):
    """Сравнивает два полинома с относительной погрешностью."""
    if a is None and b is None:
        return True
    if a is None or b is None:
        return False
    if len(a) != len(b):
        return False
    for x, y in zip(a, b):
        if abs(x - y) > tol * max(1.0, abs(x)):
            return False
    return True


def docfit_problem(c, js):
    """Проверяет физическую корректность и соответствие кривой ширины документу."""
    if c is None:
        return None
    energy_coeffs = js.get("energy")
    channels = js.get("channels")
    if not energy_coeffs or not channels:
        return None

    def energy(ch):
        res = 0.0
        for coef in reversed(energy_coeffs):
            res = res * ch + coef
        return res

    emin = energy(0)
    emax = energy(channels - 1)
    start = max(30, emin)
    end = min(3000, emax)
    e = start
    while e <= end:
        if fwhm_at(c, e) <= 0:
            return "отрицательная ширина при E={:.1f} кэВ".format(e)
        e += 10

    doc_fwhm = js.get("docFwhmKeV")
    if doc_fwhm is not None:
        targets = [100, 661.7, 1460, 2614]
        for i, t in enumerate(targets):
            if i < len(doc_fwhm) and doc_fwhm[i] is not None:
                doc_val = doc_fwhm[i]
                calc_val = fwhm_at(c, t)
                if abs(calc_val - doc_val) > TOL_FWHM_DOC * doc_val:
                    percent = abs(calc_val - doc_val) / doc_val * 100
                    return "расхождение с кривой документа при E={:.1f}: {:.2f} %".format(t, percent)
    return None


def prepare_inputs(workDir):
    """Готовит входные файлы для сценариев, включая генерацию из git и модификацию заголовков."""
    m0 = D.FIXTURES[0]
    hpge = next(p for p in D.LABSUMS if os.path.basename(p).startswith("2011_02_14_background"))
    cyl = next(p for p in D.LABSUMS if os.path.basename(p).startswith("Cyllinder-1l-SiO2"))
    co60 = next(p for p in D.LABSUMS if os.path.basename(p).startswith("Co-60_Point25"))
    ba = next(p for p in D.LABSUMS if os.path.basename(p).startswith("2012_09_07_Ba133"))
    wt20 = D.XMLS[0]

    scen_in = os.path.join(workDir, "scen_in")
    os.makedirs(scen_in, exist_ok=True)

    amber_path = os.path.join(scen_in, "Th-232_amber.xml")
    r = subprocess.run(["git", "-C", D.REPO_ROOT, "show", "HEAD:handover/p34-fit-floor/amber/scene/Th-232_amber.xml"], capture_output=True)
    with open(amber_path, 'wb') as f:
        f.write(r.stdout)

    stripped_path = os.path.join(scen_in, "stripped.spe")
    with open(D.FIXTURES[2], 'rb') as f:
        data = f.read()
    idx = data.find(b'SPECTR=')
    if idx == -1:
        idx = len(data)
    head = data[:idx]
    rest = data[idx:]
    lines = head.split(b'\r\n')
    new_lines = [l for l in lines if not l.startswith(b'FWHM=')]
    new_head = b'\r\n'.join(new_lines)
    with open(stripped_path, 'wb') as f:
        f.write(new_head + rest)

    # синтетические массы/объёмы: M_cs с подменёнными SAMPLEMASS/SAMPLEVOLUME (граммы / миллилитры)
    with open(D.FIXTURES[0], "rb") as f:
        base = f.read()
    cut = base.find(b"SPECTR=")
    base_lines = [l for l in base[:cut].split(b"\r\n") if not l.startswith((b"SAMPLEMASS=", b"SAMPLEVOLUME="))]
    synth = {}
    for tag, m, v in (("small", "0.5", "0.05"), ("tiny", "0.000001", "0.000001"), ("zero", "0.0", "0.0"), ("neg", "-3.0", "-2.0"), ("big", "250000", "300000")):
        path = os.path.join(scen_in, "synth_%s.spe" % tag)
        head = b"\r\n".join(base_lines[:-1] + [("SAMPLEMASS=%s;0.0" % m).encode(), ("SAMPLEVOLUME=%s;0.0" % v).encode(), base_lines[-1]])
        with open(path, "wb") as f:
            f.write(head + base[cut:])
        synth["synth_" + tag] = path

    # хвост шкалы за пределами подгонки: ширина в каналах чуть убывает на двух верхних каналах (как у реальных файлов Gamma-1S)
    tail_head = ("SHIFR=synth_tail\r\nTLIVE=100.00\r\nTREAL=100.00\r\n"
                 "ENERGY=4,1.27159055459132,2.64779625031742,0.00179213186305103,-3.3148E-6,1.9768E-9,0,0,0\r\n"
                 "FWHM=3,-0.4464256905125,1.0611014913725,0.0366457534171,-0.0003184872005,0,0,0\r\n"
                 "SPECTRSIZE=1024\r\nSPECTR=").encode()
    synth_tail = os.path.join(scen_in, "synth_tail.spe")
    with open(synth_tail, "wb") as f:
        f.write(tail_head + b"".join((7 + i % 11).to_bytes(4, "little") for i in range(1024)))
    synth["synth_tail"] = synth_tail

    # начало шкалы: ширина убывает до канала ~133 из 1024 (больше 10 % шкалы) - модель обязана отказаться
    head_head = ("SHIFR=synth_head\r\nTLIVE=100.00\r\nTREAL=100.00\r\n"
                 "ENERGY=1,0,3,0,0,0,0,0,0\r\n"
                 "FWHM=2,45,-4,0.1,0,0,0,0\r\n"
                 "SPECTRSIZE=1024\r\nSPECTR=").encode()
    synth_head = os.path.join(scen_in, "synth_head.spe")
    with open(synth_head, "wb") as f:
        f.write(head_head + b"".join((7 + i % 11).to_bytes(4, "little") for i in range(1024)))
    synth["synth_head"] = synth_head

    with open(os.path.join(scen_in, "bad.csv"), "w", encoding="utf-8", newline="") as f:
        f.write("not a spectrum\n1,2,3\n")
    with open(os.path.join(scen_in, "ok.csv"), "w", encoding="utf-8", newline="") as f:
        f.write("Channel,Counts (TotalTime=100.0s)\n" + "".join("%d,%d\n" % (i, 5 + i % 7) for i in range(256)))

    return {
        **synth,
        "csvbad": os.path.join(scen_in, "bad.csv"),
        "csvok": os.path.join(scen_in, "ok.csv"),
        "m0": m0,
        "co60": co60,
        "hpge": hpge,
        "cyl": cyl,
        "ba": ba,
        "wt20": wt20,
        "amber": amber_path,
        "stripped": stripped_path,
        "dash": "-"
    }


def compile_scen(exeDir):
    """Компилирует C#-харнес и копирует конфигурацию."""
    src_dir = os.path.dirname(os.path.abspath(__file__))
    src = os.path.join(src_dir, "LsrmScenHarness.cs")
    out_exe = os.path.join(exeDir, "LsrmScenHarness.exe")
    args = [
        D.CSC_PATH, '/nologo', '/target:exe', '/langversion:7.3',
        '/out:' + out_exe,
        '/r:' + os.path.join(exeDir, "BecquerelMonitor.exe"),
        '/r:' + os.path.join(exeDir, "WeifenLuo.WinFormsUI.Docking.dll"),
        '/r:System.dll', '/r:System.Core.dll', '/r:System.Xml.dll',
        '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
        src
    ]
    r = subprocess.run(args, capture_output=True, text=True)
    if r.returncode != 0:
        print(r.stdout)
        print(r.stderr)
        sys.exit(1)
    src_cfg = os.path.join(exeDir, "BecquerelMonitor.exe.config")
    dst_cfg = os.path.join(exeDir, "LsrmScenHarness.exe.config")
    if os.path.exists(src_cfg):
        shutil.copy2(src_cfg, dst_cfg)


def run_scen(exeDir, workDir, scenario, a, b, tag):
    """Запускает харнес с заданным сценарием и возвращает результат."""
    scen_dir = os.path.join(workDir, "scen")
    os.makedirs(scen_dir, exist_ok=True)
    spe_path = os.path.join(scen_dir, tag + ".spe")
    json_path = os.path.join(scen_dir, tag + ".json")
    exe = os.path.join(exeDir, "LsrmScenHarness.exe")
    args = [exe, scenario, a, b, spe_path, json_path]
    try:
        r = subprocess.run(args, capture_output=True, timeout=180, cwd=exeDir)
    except subprocess.TimeoutExpired:
        return None, spe_path, "timeout"
    
    js = None
    err = None
    if r.returncode != 0:
        err = "return code {}".format(r.returncode)
    else:
        try:
            with open(json_path, 'r', encoding='utf-8') as f:
                js = json.load(f)
            if not js.get("ok"):
                err = "harness reported failure"
        except Exception as e:
            err = "json error: {}".format(e)
    
    return js, spe_path, err


# ключи карточки пробы, которые экспорт берёт из пометок импорта
CARD_KEYS = ("NOMER", "GEOMETRY", "DETECTOR", "OPERATOR", "TYPE", "CONFIGNAME")


def check_expectation(kind, arg, out, src, js):
    """Выполняет проверку ожидания и возвращает (успех, деталь)."""
    if kind == "exact_file":
        return same_poly(poly(out.get("FWHM")), poly(src.get("FWHM"))), ""
    if kind == "not_exact_file":
        if "FWHM" not in out:
            return True, ""
        return not same_poly(poly(out["FWHM"]), poly(src.get("FWHM"))), ""
    if kind == "absent_fwhm":
        return "FWHM" not in out, ""
    if kind == "docfit_or_absent":
        if "FWHM" not in out:
            return True, ""
        p = poly(out["FWHM"])
        prob = docfit_problem(p, js)
        return prob is None, prob if prob else ""
    if kind == "refusal_if_absent":
        if "FWHM" in out:
            return True, ""
        ref = js.get("refusal")
        return isinstance(ref, str) and len(ref) > 0, ""
    if kind == "mass_absent":
        return "SAMPLEMASS" not in out, ""
    if kind == "volume_absent":
        return "SAMPLEVOLUME" not in out, ""
    if kind == "mass_equals":
        if "SAMPLEMASS" not in out:
            return False, "SAMPLEMASS отсутствует"
        try:
            val = float(out["SAMPLEMASS"].split(";")[0])
            return abs(val - arg) <= 1e-9 * max(1, arg), ""
        except Exception:
            return False, "ошибка парсинга массы"
    if kind == "volume_equals":
        if "SAMPLEVOLUME" not in out:
            return False, "SAMPLEVOLUME отсутствует"
        try:
            val = float(out["SAMPLEVOLUME"].split(";")[0])
            return abs(val - arg) <= 1e-9 * max(1, arg), ""
        except Exception:
            return False, "ошибка парсинга объема"
    if kind == "mass_like_source":
        if "SAMPLEMASS" not in out or "SAMPLEMASS" not in src:
            return False, "SAMPLEMASS отсутствует"
        try:
            vo = float(out["SAMPLEMASS"].split(";")[0])
            vs = float(src["SAMPLEMASS"].split(";")[0])
            return abs(vo - vs) <= 1e-9 * max(1, abs(vs)), ""
        except Exception:
            return False, "ошибка парсинга"
    if kind == "volume_like_source":
        if "SAMPLEVOLUME" not in out or "SAMPLEVOLUME" not in src:
            return False, "SAMPLEVOLUME отсутствует"
        try:
            vo = float(out["SAMPLEVOLUME"].split(";")[0])
            vs = float(src["SAMPLEVOLUME"].split(";")[0])
            return abs(vo - vs) <= 1e-9 * max(1, abs(vs)), ""
        except Exception:
            return False, "ошибка парсинга"
    if kind in ("mass_rel", "volume_rel"):
        key = "SAMPLEMASS" if kind == "mass_rel" else "SAMPLEVOLUME"
        if key not in out:
            return False, key + " отсутствует"
        val = float(out[key].split(";")[0])
        return abs(val - arg) <= 1e-9 * abs(arg), "%s != %s" % (val, arg)
    if kind == "note_mentions":
        return arg in str(js.get("note", "")), "примечание без «%s»" % arg
    if kind == "card_like_source":
        bad = [k for k in CARD_KEYS if src.get(k) and out.get(k) != src[k]]
        return not bad, ",".join(bad)
    if kind == "card_absent":
        bad = [k for k in CARD_KEYS if k in out]
        return not bad, ",".join(bad)
    return False, "неизвестный вид проверки"


def run_all(exeDir, workDir):
    """Запускает все сценарии и печатает итоговую таблицу."""
    compile_scen(exeDir)
    inputs = prepare_inputs(workDir)
    rows = []
    all_ok = True
    counter = 0

    for num, name, scenario, a_name, b_name, expectations in CASES:
        counter += 1
        tag = "c{}".format(counter)
        a_path = inputs[a_name]
        b_path = inputs[b_name]
        
        js, spe_path, err = run_scen(exeDir, workDir, scenario, a_path, b_path, tag)
        
        out = {}
        if os.path.exists(spe_path):
            try:
                out = header(spe_path)
            except Exception:
                pass
        
        src_a = {}
        if a_name != "dash" and os.path.exists(a_path):
            try:
                src_a = header(a_path)
            except Exception:
                pass
        src_b = {}
        if b_name != "dash" and os.path.exists(b_path):
            try:
                src_b = header(b_path)
            except Exception:
                pass

        file_col = os.path.basename(a_path)
        if b_name != "dash":
            file_col += " / " + os.path.basename(b_path)

        for kind, arg, xfail in expectations:
            if err:
                ok = False
                detail = err
            else:
                src = src_a if arg == "a" else (src_b if arg == "b" else {})
                ok, detail = check_expectation(kind, arg, out, src, js)
            
            if xfail == 1:
                if ok:
                    res = "FAIL (ожидалось красное)"
                    all_ok = False
                else:
                    res = "ok (ожидаемо красный)"
            else:
                if ok:
                    res = "ok"
                else:
                    res = "FAIL"
                    all_ok = False
            
            rows.append([num, name, file_col, kind, res, detail])

    # Сценарий 12: проверка ключей карточки и COMMENT
    for i, path in enumerate(D.FIXTURES + D.LABSUMS):
        tag = "k{}".format(i)
        out_spe = os.path.join(workDir, "scen", tag + ".spe")
        out_json = os.path.join(workDir, "scen", tag + ".json")
        js, err = D.run_doc(exeDir, workDir, ["roundtrip", path, out_spe, out_json])
        
        src = {}
        try:
            src = header(path)
        except Exception:
            pass
        
        out = {}
        if os.path.exists(out_spe):
            try:
                out = header(out_spe)
            except Exception:
                pass
        
        ok = True
        details = []
        
        if (out.get("COMMENT") or "") != (src.get("COMMENT") or ""):  # пустой COMMENT и отсутствующий ключ равнозначны
            ok = False
            details.append("COMMENT")
        
        keys = ["NOMER", "GEOMETRY", "DETECTOR", "OPERATOR", "TYPE", "CONFIGNAME"]
        for k in keys:
            if src.get(k):
                if out.get(k) != src[k]:
                    ok = False
                    details.append(k)
        
        if not ok:
            all_ok = False
            res = "FAIL"
            detail = ", ".join(details)
        else:
            res = "ok"
            detail = ""
        
        rows.append(["12", "ключи карточки и COMMENT в круге", os.path.basename(path), "keys_comment", res, detail])

    D.print_table("Проверка 6: сценарии устаревания пометок и смежные", ["№", "сценарий", "файл", "ожидание", "итог", "деталь"], rows)
    return all_ok
