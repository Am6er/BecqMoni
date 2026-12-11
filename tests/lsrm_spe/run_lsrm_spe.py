import sys; sys.stdout.reconfigure(encoding='utf-8')
import os
import re
import json
import glob
import shutil
import subprocess
import argparse
from datetime import datetime

# Константы
HERE = os.path.dirname(os.path.abspath(__file__))
# Эталонные спектры в репозиторий не входят: пути задаются переменными окружения.
# LSRM_FIXTURES — папка с файлами M_*.spe; LSRM_LABSUMS — папка с .spe учебного набора ЛСРМ;
# LSRM_XMLS — список спектров BecqMoni .xml через ';' (первый — спектр с торием); LSRM_DONOR — эталонный читатель .spe на Python.
FIXTURES = sorted(glob.glob(os.path.join(os.environ.get('LSRM_FIXTURES', ''), 'M_*.spe')))
LABSUMS = sorted(glob.glob(os.path.join(os.environ.get('LSRM_LABSUMS', ''), '**', '*.spe'), recursive=True))
XMLS = [p for p in os.environ.get('LSRM_XMLS', '').split(os.pathsep) if p]
TOL_TIME = 0.005
TOL_ENERGY_REL = 1e-9
TOL_START_S = 0.011

# Пути к инструментам и исходникам
CSC_PATH = os.environ.get('ATOMSPECTRA_CSC', r'C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe')
LSRM_DONOR = os.environ.get('LSRM_DONOR', '')
REPO_ROOT = os.path.abspath(os.path.join(HERE, '..', '..'))
LSRM_CODEC_SRC = os.environ.get('LSRM_CODEC_SRC', os.path.join(REPO_ROOT, 'BecquerelMonitor', 'Utils', 'LsrmSpeFile.cs'))

# Список мутаций
MUTATIONS = [
    {
        "id": "R-BE",
        "title": "BE вместо LE при чтении",
        "expect": "read",
        "edits": [
            ("counts[i] = (uint)(raw[o] | (raw[o + 1] << 8) | (raw[o + 2] << 16) | (raw[o + 3] << 24));",
             "counts[i] = (uint)(raw[o + 3] | (raw[o + 2] << 8) | (raw[o + 1] << 16) | (raw[o] << 24));")
        ]
    },
    {
        "id": "W-BE",
        "title": "BE вместо LE при записи",
        "expect": "write",
        "edits": [
            ("outBuf[p++] = (byte)(v & 0xFF);\n                outBuf[p++] = (byte)((v >> 8) & 0xFF);\n                outBuf[p++] = (byte)((v >> 16) & 0xFF);\n                outBuf[p++] = (byte)((v >> 24) & 0xFF);",
             "outBuf[p++] = (byte)((v >> 24) & 0xFF);\n                outBuf[p++] = (byte)((v >> 16) & 0xFF);\n                outBuf[p++] = (byte)((v >> 8) & 0xFF);\n                outBuf[p++] = (byte)(v & 0xFF);")
        ]
    },
    {
        "id": "R-OFF",
        "title": "смещение данных на 1 байт при чтении",
        "expect": "read",
        "edits": [
            ("int binStart = idx + 7;", "int binStart = idx + 8;")
        ]
    },
    {
        "id": "W-OFF",
        "title": "смещение данных на 1 байт при записи",
        "expect": "write",
        "edits": [
            ("int total = headerBytes.Length + marker.Length + data.Counts.Length * 4;",
             "int total = headerBytes.Length + marker.Length + 1 + data.Counts.Length * 4;"),
            ("Array.Copy(marker, 0, outBuf, p, marker.Length); p += marker.Length;",
             "Array.Copy(marker, 0, outBuf, p, marker.Length); p += marker.Length + 1;")
        ]
    },
    {
        "id": "R-UTF8",
        "title": "UTF-8 вместо CP-1251 в заголовке при чтении",
        "expect": "read",
        "edits": [
            ("Encoding.GetEncoding(1251).GetString(raw, 0, headerLen)",
             "Encoding.UTF8.GetString(raw, 0, headerLen)")
        ]
    },
    {
        "id": "W-UTF8",
        "title": "UTF-8 вместо CP-1251 в заголовке при записи",
        "expect": "write",
        "edits": [
            ("Encoding.GetEncoding(1251).GetBytes(sb.ToString())",
             "Encoding.UTF8.GetBytes(sb.ToString())")
        ]
    },
    {
        "id": "R-SWAP",
        "title": "перепутаны TLIVE/TREAL при чтении",
        "expect": "read",
        "edits": [
            ("fields.ContainsKey(\"TLIVE\") ? fields[\"TLIVE\"]",
             "fields.ContainsKey(\"TREAL\") ? fields[\"TREAL\"]"),
            ("fields.ContainsKey(\"TREAL\") ? fields[\"TREAL\"]",
             "fields.ContainsKey(\"TLIVE\") ? fields[\"TLIVE\"]")
        ]
    },
    {
        "id": "W-SWAP",
        "title": "перепутаны TLIVE/TREAL при записи",
        "expect": "write",
        "edits": [
            ("Add(\"TLIVE\", data.LiveTime.ToString(\"F2\", CultureInfo.InvariantCulture));",
             "Add(\"TLIVE\", data.RealTime.ToString(\"F2\", CultureInfo.InvariantCulture));"),
            ("Add(\"TREAL\", data.RealTime.ToString(\"F2\", CultureInfo.InvariantCulture));",
             "Add(\"TREAL\", data.LiveTime.ToString(\"F2\", CultureInfo.InvariantCulture));")
        ]
    },
    {
        "id": "R-COEF",
        "title": "потерян коэффициент ENERGY при чтении (a0)",
        "expect": "read",
        "edits": [
            ("start = 1;", "start = 2;")
        ]
    },
    {
        "id": "W-COEF",
        "title": "потерян коэффициент ENERGY при записи (старший)",
        "expect": "write",
        "edits": [
            ("slots[i] = i < data.EnergyCoefficients.Length ? data.EnergyCoefficients[i] : 0.0;",
             "slots[i] = i < data.EnergyCoefficients.Length - 1 ? data.EnergyCoefficients[i] : 0.0;")
        ]
    }
]

def compile_doc_harness(exeDir):
    out_exe = os.path.join(exeDir, 'LsrmDocHarness.exe')
    src = os.path.join(HERE, 'LsrmDocHarness.cs')
    refs = [
        os.path.join(exeDir, 'BecquerelMonitor.exe'),
        'System.dll', 'System.Core.dll', 'System.Xml.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', os.path.join(exeDir, 'WeifenLuo.WinFormsUI.Docking.dll')
    ]
    cmd = [CSC_PATH, '/nologo', '/target:exe', '/langversion:7.3', f'/out:{out_exe}']
    for r in refs:
        cmd.append(f'/r:{r}')
    cmd.append(src)
    
    try:
        res = subprocess.run(cmd, capture_output=True, text=True, timeout=60)
        if res.returncode != 0:
            print(f"Ошибка компиляции LsrmDocHarness:\n{res.stdout}{res.stderr}")
            sys.exit(1)
    except Exception as e:
        print(f"Ошибка запуска компилятора: {e}")
        sys.exit(1)
        
    # Копирование конфига
    src_cfg = os.path.join(exeDir, 'BecquerelMonitor.exe.config')
    dst_cfg = os.path.join(exeDir, 'LsrmDocHarness.exe.config')
    if os.path.exists(src_cfg):
        shutil.copy2(src_cfg, dst_cfg)

def compile_codec_harness(codec_src, out_exe):
    src = os.path.join(HERE, 'LsrmCodecHarness.cs')
    refs = ['System.dll', 'System.Core.dll']
    cmd = [CSC_PATH, '/nologo', '/target:exe', '/langversion:7.3', f'/out:{out_exe}']
    for r in refs:
        cmd.append(f'/r:{r}')
    cmd.extend([codec_src, src])
    
    try:
        res = subprocess.run(cmd, capture_output=True, text=True, timeout=60)
        if res.returncode != 0:
            return False, res.stderr
    except Exception as e:
        return False, str(e)
    return True, ""

def run_doc(exeDir, workDir, args):
    exe = os.path.join(exeDir, 'LsrmDocHarness.exe')
    json_path = args[-1]
    try:
        res = subprocess.run([exe] + args, capture_output=True, text=True, timeout=180)
        if res.returncode != 0:
            return None, res.stderr
        with open(json_path, 'r', encoding='utf-8') as f:
            return json.load(f), None
    except Exception as e:
        return None, str(e)

def run_codec(exe, args):
    json_path = args[-1]
    try:
        res = subprocess.run([exe] + args, capture_output=True, text=True, timeout=180)
        if res.returncode != 0:
            return None, res.stderr
        with open(json_path, 'r', encoding='utf-8') as f:
            return json.load(f), None
    except Exception as e:
        return None, str(e)

def donor(path):
    try:
        sys.path.insert(0, LSRM_DONOR)
        from gamma.io.lsrm_spe import read_lsrm_spe
        sp = read_lsrm_spe(path)
        return {
            "channels": len(sp.counts),
            "total": int(sp.counts.sum()),
            "counts": [int(x) for x in sp.counts],
            "live": sp.live_time,
            "real": sp.real_time,
            "start": sp.start_datetime,
            "energy": list(sp.energy_cal) if sp.energy_cal else None,
            "name": sp.sample_id,
            "fwhm": list(sp.stored_fwhm_calibration.coefficients) if sp.stored_fwhm_calibration else None
        }
    except Exception as e:
        return {"error": str(e)}

def fwhm_keV_at(coefs, e):
    if not coefs or e is None or e < 0:
        return 0.0
    s = 0.0
    for k, c in enumerate(coefs):
        s += c * (e ** 0.5) ** k
    return s

def energy_at(coefs, ch):
    if not coefs:
        return 0.0
    # Horner's method
    res = 0.0
    for c in reversed(coefs):
        res = res * ch + c
    return res

def compare(donor_dict, bm_dict, name_key):
    checks = {}
    if "error" in donor_dict:
        err = donor_dict["error"]
        for k in ["channels", "total", "ch3", "counts_all", "live", "real", "energy", "start", "name"]:
            checks[k] = (False, f"donor error: {err[:50]}")
        return checks

    # channels
    if donor_dict["channels"] == bm_dict.get("channels"):
        checks["channels"] = (True, "ok")
    else:
        checks["channels"] = (False, f"{donor_dict['channels']} != {bm_dict.get('channels')}")

    # total
    if donor_dict["total"] == bm_dict.get("total"):
        checks["total"] = (True, "ok")
    else:
        checks["total"] = (False, f"{donor_dict['total']} != {bm_dict.get('total')}")

    # ch3
    n = donor_dict["channels"]
    idxs = [10, n//2, n-1]
    d_counts = donor_dict["counts"]
    b_counts = bm_dict.get("counts", [])
    ok_ch3 = True
    detail_ch3 = ""
    for i in idxs:
        if i >= len(b_counts) or d_counts[i] != b_counts[i]:
            ok_ch3 = False
            detail_ch3 = f"idx {i}: {d_counts[i]} != {b_counts[i] if i < len(b_counts) else 'N/A'}"
            break
    if ok_ch3:
        checks["ch3"] = (True, f"{d_counts[10]}, {d_counts[n//2]}, {d_counts[n-1]}")
    else:
        checks["ch3"] = (False, detail_ch3)

    # counts_all
    if d_counts == b_counts:
        checks["counts_all"] = (True, "ok")
    else:
        checks["counts_all"] = (False, "lists differ")

    # live
    d_live = donor_dict["live"]
    b_live = bm_dict.get("live")
    if d_live is None and b_live is None:
        checks["live"] = (True, "ok")
    elif d_live is not None and b_live is not None and abs(d_live - b_live) <= TOL_TIME:
        checks["live"] = (True, "ok")
    else:
        checks["live"] = (False, f"{d_live} != {b_live}")

    # real
    d_real = donor_dict["real"]
    b_real = bm_dict.get("real")
    if d_real is None and b_real is None:
        checks["real"] = (True, "ok")
    elif d_real is not None and b_real is not None and abs(d_real - b_real) <= TOL_TIME:
        checks["real"] = (True, "ok")
    else:
        checks["real"] = (False, f"{d_real} != {b_real}")

    # energy
    d_energy = donor_dict["energy"]
    b_energy = bm_dict.get("energy")
    if d_energy is None and b_energy is None:
        checks["energy"] = (True, "ok")
    elif d_energy is not None and b_energy is not None:
        # Drop trailing zeros
        def drop_trailing_zeros(lst):
            if not lst: return lst
            res = lst[:]
            while res and abs(res[-1]) < 1e-15:
                res.pop()
            return res
        
        d_e = drop_trailing_zeros(d_energy)
        b_e = drop_trailing_zeros(b_energy)
        
        if len(d_e) != len(b_e):
            checks["energy"] = (False, f"len {len(d_e)} != {len(b_e)}")
        else:
            ok_e = True
            for i in range(len(d_e)):
                tol = TOL_ENERGY_REL * max(1.0, abs(d_e[i]))
                if abs(d_e[i] - b_e[i]) > tol:
                    ok_e = False
                    break
            if ok_e:
                checks["energy"] = (True, "ok")
            else:
                checks["energy"] = (False, "coeffs differ")
    else:
        checks["energy"] = (False, "one is None")

    # start
    d_start = donor_dict["start"]
    b_start = bm_dict.get("start")
    if d_start is None and b_start is None:
        checks["start"] = (True, "ok")
    elif d_start is not None and b_start is not None:
        try:
            b_dt = b_start if isinstance(b_start, datetime) else datetime.strptime(b_start, "%Y-%m-%dT%H:%M:%S.%f")
            if abs((d_start - b_dt).total_seconds()) <= TOL_START_S:
                checks["start"] = (True, "ok")
            else:
                checks["start"] = (False, f"{d_start} != {b_start}")
        except Exception:
            checks["start"] = (False, "parse error")
    else:
        checks["start"] = (False, "one is None")

    # name
    d_name = str(donor_dict.get("name", "")).strip()
    b_name = str(bm_dict.get(name_key, "")).strip()
    if d_name == b_name:
        checks["name"] = (True, "ok")
    else:
        checks["name"] = (False, f"'{d_name}' != '{b_name}'")

    return checks

def print_table(title, headers, rows):
    print(f"\n### {title}")
    print("| " + " | ".join(headers) + " |")
    print("|" + "|".join(["---"] * len(headers)) + "|")
    for row in rows:
        print("| " + " | ".join(row) + " |")

def check1(exeDir, workDir):
    print("\n## Проверка 1: Импорт в приложение (lsrm) и через SpecUtils")
    files = FIXTURES + LABSUMS
    rows_lsrm = []
    rows_spec = []
    green_lsrm = 0
    green_spec = 0
    spec_diffs = []
    fwhm_rows = []

    for i, f in enumerate(files):
        fname = os.path.basename(f)
        
        # LSrm
        json_path = os.path.join(workDir, f"chk1_lsrm_{i}.json")
        bm, err = run_doc(exeDir, workDir, ["import", "lsrm", f, json_path])
        d = donor(f)
        
        if err or (bm and not bm.get("ok")):
            err_msg = err if err else bm.get("error", "unknown")
            rows_lsrm.append([fname, f"ERROR: {err_msg[:60]}", "-", "-", "-", "-", "-", "-", "-", "-"])
        else:
            checks = compare(d, bm, "name")
            row = [fname]
            all_ok = True
            for k in ["channels", "total", "ch3", "counts_all", "live", "real", "energy", "start", "name"]:
                ok, det = checks[k]
                if ok:
                    row.append("ok")
                else:
                    row.append(f"FAIL: {det[:60]}")
                    all_ok = False
            rows_lsrm.append(row)
            if all_ok:
                green_lsrm += 1
            
            # FWHM check
            if d.get("fwhm") and bm.get("fwhm") and "keV" in bm["fwhm"]:
                n = d["channels"]
                chs = [n//4, n//2, 3*n//4]
                d_fwhm = d["fwhm"]
                d_energy = d["energy"]
                b_fwhm = bm["fwhm"]["keV"]
                
                row_f = [fname]
                for j, ch in enumerate(chs):
                    e = energy_at(d_energy, ch) if d_energy else 0.0
                    d_val = fwhm_keV_at(d_fwhm, e)
                    b_val = b_fwhm[j] if j < len(b_fwhm) else 0.0
                    rel_diff = abs(d_val - b_val) / max(1e-9, d_val) * 100
                    row_f.append(f"{d_val:.3f} / {b_val:.3f} ({rel_diff:.2f}%)")
                fwhm_rows.append(row_f)

        # SpecUtils
        json_path_s = os.path.join(workDir, f"chk1_spec_{i}.json")
        bm_s, err_s = run_doc(exeDir, workDir, ["import", "specutils", f, json_path_s])
        
        if err_s or (bm_s and not bm_s.get("ok")):
            err_msg = err_s if err_s else bm_s.get("error", "unknown")
            rows_spec.append([fname, f"ERROR: {err_msg[:60]}", "-", "-", "-", "-", "-", "-", "-", "-"])
        else:
            checks_s = compare(d, bm_s, "name")
            row_s = [fname]
            all_ok_s = True
            for k in ["channels", "total", "ch3", "counts_all", "live", "real", "energy", "start", "name"]:
                ok, det = checks_s[k]
                if ok:
                    row_s.append("ok")
                else:
                    row_s.append(f"FAIL: {det[:60]}")
                    all_ok_s = False
            rows_spec.append(row_s)
            if all_ok_s:
                green_spec += 1
            
            # Diff details
            diffs = []
            if d["channels"] != bm_s.get("channels"): diffs.append(f"channels: donor={d['channels']} specutils={bm_s.get('channels')}")
            if d["total"] != bm_s.get("total"): diffs.append(f"total: donor={d['total']} specutils={bm_s.get('total')}")
            if abs(d["live"] - bm_s.get("live", 0)) > TOL_TIME: diffs.append(f"live: donor={d['live']} specutils={bm_s.get('live')}")
            if abs(d["real"] - bm_s.get("real", 0)) > TOL_TIME: diffs.append(f"real: donor={d['real']} specutils={bm_s.get('real')}")
            if d["energy"] and bm_s.get("energy"):
                if d["energy"][:2] != bm_s["energy"][:2]:
                    diffs.append(f"energy[:2]: donor={d['energy'][:2]} specutils={bm_s['energy'][:2]}")
            if d["start"] != bm_s.get("start"):
                diffs.append(f"start: donor={d['start']} specutils={bm_s.get('start')}")
            if d["name"] != bm_s.get("name"):
                diffs.append(f"name: donor={d['name']} specutils={bm_s.get('name')}")
            if diffs:
                spec_diffs.append(f"{fname}: " + ", ".join(diffs))

    headers = ["file", "channels", "total", "ch3", "counts_all", "live", "real", "energy", "start", "name"]
    print_table("Новый импорт против донора", headers, rows_lsrm)
    print_table("SpecUtils против донора", headers, rows_spec)
    
    if spec_diffs:
        print("\nРазличия SpecUtils:")
        for d in spec_diffs:
            print(f"- {d}")
            
    if fwhm_rows:
        print_table("FWHM, кэВ", ["file", "ch n/4", "ch n/2", "ch 3n/4"], fwhm_rows)

    print(f"\nПолностью зеленых (lsrm): {green_lsrm}/{len(files)}")
    print(f"Полностью зеленых (specutils): {green_spec}/{len(files)}")
    
    return green_lsrm == len(files)

def check2(exeDir, workDir):
    print("\n## Проверка 2: Round trip")
    files = FIXTURES + LABSUMS
    rows = []
    all_ok = True
    
    for i, f in enumerate(files):
        fname = os.path.basename(f)
        out_spe = os.path.join(workDir, "rt", f"{i}.spe")
        os.makedirs(os.path.dirname(out_spe), exist_ok=True)
        json_path = os.path.join(workDir, f"chk2_{i}.json")
        
        bm, err = run_doc(exeDir, workDir, ["roundtrip", f, out_spe, json_path])
        
        if err or (bm and not bm.get("ok")):
            err_msg = err if err else bm.get("error", "unknown")
            rows.append([fname, f"ERROR: {err_msg[:60]}", "-", "-", "-", "-", "-", "-", "-", "-"])
            all_ok = False
            continue
            
        d_orig = donor(f)
        d_out = donor(out_spe)
        
        checks = compare(d_orig, d_out, "name")
        
        # Tail check
        tail_ok = True
        tail_det = "ok"
        try:
            with open(f, 'rb') as f1:
                b1 = f1.read()
            with open(out_spe, 'rb') as f2:
                b2 = f2.read()
            
            m1 = b1.find(b'SPECTR=')
            m2 = b2.find(b'SPECTR=')
            
            if m1 != -1 and m2 != -1:
                t1 = b1[m1+7:]
                t2 = b2[m2+7:]
                
                n = d_orig["channels"]
                if len(t1) % 4 == 0:
                    if t1 != t2:
                        tail_ok = False
                        tail_det = "bytes differ"
                else:
                    if t1[:4*n] != t2[:4*n]:
                        tail_ok = False
                        tail_det = "first 4*n bytes differ"
            else:
                tail_ok = False
                tail_det = "marker not found"
        except Exception as e:
            tail_ok = False
            tail_det = str(e)
            
        row = [fname]
        for k in ["channels", "total", "counts_all", "live", "real", "energy", "start", "name"]:
            ok, det = checks[k]
            if ok:
                row.append("ok")
            else:
                row.append(f"FAIL: {det[:60]}")
                all_ok = False
                
        if tail_ok:
            row.insert(4, "ok")
        else:
            row.insert(4, f"FAIL: {tail_det[:60]}")
            all_ok = False
            
        rows.append(row)

    headers = ["file", "channels", "total", "counts_all", "tail", "live", "real", "energy", "start", "name"]
    print_table("Round trip", headers, rows)
    return all_ok

def check3(exeDir, workDir):
    print("\n## Проверка 3: Экспорт документа (XML)")
    rows = []
    all_ok = True
    
    for i, f in enumerate(XMLS):
        fname = os.path.basename(f)
        out_spe = os.path.join(workDir, "x", f"{i}.spe")
        os.makedirs(os.path.dirname(out_spe), exist_ok=True)
        json_path = os.path.join(workDir, f"chk3_{i}.json")
        
        bm, err = run_doc(exeDir, workDir, ["exportxml", f, out_spe, json_path])
        
        if err or (bm and not bm.get("ok")):
            err_msg = err if err else bm.get("error", "unknown")
            rows.append([fname, f"ERROR: {err_msg[:60]}", "-", "-", "-", "-", "-", "-", "-"])
            all_ok = False
            continue
            
        d_out = donor(out_spe)
        checks = compare(d_out, bm, "name")
        
        row = [fname]
        for k in ["channels", "total", "counts_all", "live", "real", "energy", "start", "name"]:
            ok, det = checks[k]
            if ok:
                row.append("ok")
            else:
                row.append(f"FAIL: {det[:60]}")
                all_ok = False
        rows.append(row)

    headers = ["file", "channels", "total", "counts_all", "live", "real", "energy", "start", "name"]
    print_table("Экспорт XML", headers, rows)
    return all_ok

def run_mutations(workDir):
    print("\n## Мутации")
    
    # Control run
    print("Запуск контрольного прогона...")
    out_exe = os.path.join(workDir, "mut", "control", "LsrmCodecHarness.exe")
    os.makedirs(os.path.dirname(out_exe), exist_ok=True)
    
    ok, err = compile_codec_harness(LSRM_CODEC_SRC, out_exe)
    if not ok:
        print(f"CONTROL FAILED: compile error: {err}")
        return False
        
    control_ok = True
    for i, f in enumerate(FIXTURES):
        # Read check
        json_path = os.path.join(workDir, "mut", "control", f"read_{i}.json")
        bm, err = run_codec(out_exe, ["parse", f, json_path])
        if err or (bm and not bm.get("ok")):
            control_ok = False
            break
        d = donor(f)
        checks = compare(d, bm, "shifr")
        for k, (ok_c, _) in checks.items():
            if not ok_c:
                control_ok = False
                break
        if not control_ok: break
        
        # Write check
        out_spe = os.path.join(workDir, "mut", "control", f"{i}.spe")
        json_path_w = os.path.join(workDir, "mut", "control", f"write_{i}.json")
        bm_w, err_w = run_codec(out_exe, ["roundtrip", f, out_spe, json_path_w])
        if err_w or (bm_w and not bm_w.get("ok")):
            control_ok = False
            break
        d_orig = donor(f)
        d_out = donor(out_spe)
        checks_w = compare(d_orig, d_out, "name")
        for k, (ok_c, _) in checks_w.items():
            if not ok_c:
                control_ok = False
                break
        if not control_ok: break
        
    if not control_ok:
        print("CONTROL FAILED")
        return False
        
    print("Контроль пройден.")
    
    results = []
    all_mut_ok = True
    
    for mut in MUTATIONS:
        mid = mut["id"]
        mdir = os.path.join(workDir, "mut", mid)
        os.makedirs(mdir, exist_ok=True)
        
        # Read source
        with open(LSRM_CODEC_SRC, 'r', encoding='utf-8', newline='') as f:
            src = f.read()
            
        # Detect line ending
        if '\r\n' in src:
            le = '\r\n'
        else:
            le = '\n'
            
        # Apply edits
        # Все правки ищутся в исходном тексте, подстановка идёт через метки,
        # чтобы вторая правка не попала в результат первой
        patched = src
        bad_edit = None
        for k, (old, _new) in enumerate(mut["edits"]):
            old_norm = old.replace('\n', le)
            if src.count(old_norm) != 1:
                bad_edit = old_norm
                break
            patched = patched.replace(old_norm, "\x00%d\x00" % k)
        if bad_edit is not None:
            print(f"Ошибка мутации {mid}: текст не найден или не уникален: {bad_edit[:50]}...")
            results.append([mid, mut["title"], mut["expect"], "NOT RUN", "NOT RUN", "FAIL"])
            all_mut_ok = False
            continue
        for k, (_old, new) in enumerate(mut["edits"]):
            patched = patched.replace("\x00%d\x00" % k, new.replace('\n', le))
            
        # Write patched source
        patched_src_path = os.path.join(mdir, 'LsrmSpeFile.cs')
        with open(patched_src_path, 'w', encoding='utf-8', newline='') as f:
            f.write(patched)
            
        # Compile
        out_exe = os.path.join(mdir, 'LsrmCodecHarness.exe')
        ok, err = compile_codec_harness(patched_src_path, out_exe)
        if not ok:
            results.append([mid, mut["title"], mut["expect"], "NOT RUN", "NOT RUN", "FAIL"])
            all_mut_ok = False
            continue
            
        # Run checks
        read_failures = 0
        write_failures = 0
        
        for i, f in enumerate(FIXTURES):
            # Read
            json_path = os.path.join(mdir, f"read_{i}.json")
            bm, err = run_codec(out_exe, ["parse", f, json_path])
            if bm is None or not bm.get("ok"):
                read_failures += 1
            else:
                d = donor(f)
                checks = compare(d, bm, "shifr")
                for k, (ok_c, _) in checks.items():
                    if not ok_c:
                        read_failures += 1
                        break
                        
            # Write
            out_spe = os.path.join(mdir, f"{i}.spe")
            json_path_w = os.path.join(mdir, f"write_{i}.json")
            bm_w, err_w = run_codec(out_exe, ["roundtrip", f, out_spe, json_path_w])
            if bm_w is None or not bm_w.get("ok"):
                write_failures += 1
            else:
                d_orig = donor(f)
                d_out = donor(out_spe)
                checks_w = compare(d_orig, d_out, "name")
                for k, (ok_c, _) in checks_w.items():
                    if not ok_c:
                        write_failures += 1
                        break
                        
        expected = mut["expect"]
        if expected == "read":
            verdict = "RED as expected" if read_failures > 0 else "NOT RED"
        else:
            verdict = "RED as expected" if write_failures > 0 else "NOT RED"
            
        if verdict != "RED as expected":
            all_mut_ok = False
            
        results.append([mid, mut["title"], expected, str(read_failures), str(write_failures), verdict])

    headers = ["id", "title", "expected", "read_fail", "write_fail", "verdict"]
    print_table("Результаты мутаций", headers, results)
    return all_mut_ok

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('exeDir')
    parser.add_argument('workDir')
    parser.add_argument('--mutations', action='store_true')
    parser.add_argument('--only', choices=['checks', 'mutations'])
    args = parser.parse_args()
    
    os.makedirs(args.workDir, exist_ok=True)
    
    # Compile doc harness
    compile_doc_harness(args.exeDir)
    
    verdicts = {}
    
    if args.only != 'mutations':
        c1 = check1(args.exeDir, args.workDir)
        verdicts['check1'] = 'ok' if c1 else 'FAIL'
        
        c2 = check2(args.exeDir, args.workDir)
        verdicts['check2'] = 'ok' if c2 else 'FAIL'
        
        c3 = check3(args.exeDir, args.workDir)
        verdicts['check3'] = 'ok' if c3 else 'FAIL'
        
        # FWHM, масса, объём и чувствительность к их искажению — в lsrm_extra.py
        import lsrm_extra
        verdicts['check4'] = 'ok' if lsrm_extra.check4(args.exeDir, args.workDir) else 'FAIL'
        verdicts['check5'] = 'ok' if lsrm_extra.check5(args.exeDir, args.workDir) else 'FAIL'
        # сценарии устаревания пометок и смежные — в lsrm_scen.py
        import lsrm_scen
        verdicts['check6'] = 'ok' if lsrm_scen.run_all(args.exeDir, args.workDir) else 'FAIL'
        import lsrm_model
        verdicts['check7'] = 'ok' if lsrm_model.run_model(args.exeDir, args.workDir) else 'FAIL'
    if args.mutations or args.only == 'mutations':
        m = run_mutations(args.workDir)
        verdicts['mutations'] = 'ok' if m else 'FAIL'
    else:
        verdicts['mutations'] = 'skipped'
        
    # Write results
    with open(os.path.join(args.workDir, 'results.json'), 'w', encoding='utf-8') as f:
        json.dump(verdicts, f, indent=2)
        
    # Final verdict
    v_str = f"VERDICT: check1={verdicts.get('check1', 'skipped')} check2={verdicts.get('check2', 'skipped')} check3={verdicts.get('check3', 'skipped')} check4={verdicts.get('check4', 'skipped')} check5={verdicts.get('check5', 'skipped')} check6={verdicts.get('check6', 'skipped')} check7={verdicts.get('check7', 'skipped')} mutations={verdicts.get('mutations', 'skipped')}"
    print(f"\n{v_str}")
    
    # Exit code
    all_ok = True
    for k, v in verdicts.items():
        if v == 'FAIL':
            all_ok = False
            
    sys.exit(0 if all_ok else 1)

if __name__ == '__main__':
    main()
