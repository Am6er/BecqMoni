import sys; sys.stdout.reconfigure(encoding='utf-8')
import os
import json
import run_lsrm_spe as D

# Инициализация пути для импорта референсного читателя
sys.path.insert(0, D.LSRM_DONOR)
from gamma.io.lsrm_spe import read_lsrm_spe


def read_ref(path):
    """Читает референсные значения из файла LSRM SPE."""
    try:
        sp = read_lsrm_spe(path)
        fwhm = None
        if sp.stored_fwhm_calibration is not None:
            fwhm = list(sp.stored_fwhm_calibration.coefficients)
        
        return {
            "fwhm": fwhm,
            "mass_kg": sp.sample_mass_kg,
            "volume_ml": sp.sample_volume_ml
        }
    except Exception as e:
        return {"error": str(e)}


def trim(c):
    """Убирает хвостовые нули из списка коэффициентов."""
    if c is None:
        return None
    lst = list(c)
    # Убираем хвостовые 0.0, но оставляем хотя бы один элемент
    while len(lst) > 1 and lst[-1] == 0.0:
        lst.pop()
    return lst


def fwhm_equal(a, b, tol=1e-9):
    """Сравнивает списки FWHM с относительной погрешностью."""
    if a is None and b is None:
        return True
    if a is None or b is None:
        return False
    
    a_t = trim(a)
    b_t = trim(b)
    
    if len(a_t) != len(b_t):
        return False
        
    for x, y in zip(a_t, b_t):
        if abs(x - y) > tol * max(1.0, abs(x)):
            return False
    return True


def num_equal(a, b, tol=1e-9):
    """Сравнивает числовые значения с относительной погрешностью."""
    if a is None and b is None:
        return True
    if a is None or b is None:
        return False
    return abs(a - b) <= tol * max(1e-12, abs(a))


def check4(exeDir, workDir):
    """Проверка 4: FWHM, масса и объём."""
    c4_dir = os.path.join(workDir, "c4")
    os.makedirs(c4_dir, exist_ok=True)
    
    headers = ["Файл", "fwhm", "mass", "volume", "imp_mass", "imp_vol"]
    rows = []
    all_ok = True
    
    all_paths = D.FIXTURES + D.LABSUMS
    
    for i, path in enumerate(all_paths):
        base_name = os.path.basename(path)
        out_spe = os.path.join(c4_dir, f"{i}.spe")
        out_json = os.path.join(c4_dir, f"{i}.json")
        
        # Инициализация строки с дефисами
        row = [base_name, "-", "-", "-", "-", "-"]
        
        try:
            # Запуск roundtrip
            result, err = D.run_doc(exeDir, workDir, ["roundtrip", path, out_spe, out_json])
            
            if err or result is None:
                row[1] = f"FAIL: {err if err else 'no result'}"
                all_ok = False
                rows.append(row)
                continue
            
            # Чтение референсных значений
            a = read_ref(path)
            b = read_ref(out_spe)
            
            # Проверка ошибок чтения
            if "error" in a or "error" in b:
                err_msg = a.get("error") or b.get("error")
                row[1] = f"FAIL: {err_msg}"
                all_ok = False
                rows.append(row)
                continue
            
            # Сравнение FWHM
            if fwhm_equal(a["fwhm"], b["fwhm"]):
                row[1] = "ok"
            else:
                # Вычисление максимальной относительной разницы для отладки
                max_diff = 0.0
                if a["fwhm"] is None or b["fwhm"] is None:
                    row[1] = "FAIL: one is None"
                else:
                    a_t = trim(a["fwhm"])
                    b_t = trim(b["fwhm"])
                    if len(a_t) != len(b_t):
                        row[1] = "FAIL: len mismatch"
                    else:
                        for x, y in zip(a_t, b_t):
                            if x != 0:
                                diff = abs(x - y) / abs(x)
                                if diff > max_diff:
                                    max_diff = diff
                        row[1] = f"FAIL: {max_diff:.2e}"
                all_ok = False
            
            # Сравнение массы
            if num_equal(a["mass_kg"], b["mass_kg"]):
                row[2] = "ok"
            else:
                row[2] = "FAIL"
                all_ok = False
            
            # Сравнение объема
            if num_equal(a["volume_ml"], b["volume_ml"]):
                row[3] = "ok"
            else:
                row[3] = "FAIL"
                all_ok = False
            
            # Проверка импорта массы из JSON
            if a["mass_kg"] is None:
                row[4] = "n/a"
            else:
                if num_equal(a["mass_kg"], result["weightKg"]):
                    row[4] = "ok"
                else:
                    row[4] = "FAIL"
                    all_ok = False
            
            # Проверка импорта объема из JSON (конвертация мл -> л)
            if a["volume_ml"] is None:
                row[5] = "n/a"
            else:
                vol_l = a["volume_ml"] / 1000.0
                if num_equal(vol_l, result["volumeL"]):
                    row[5] = "ok"
                else:
                    row[5] = "FAIL"
                    all_ok = False
                    
        except Exception as e:
            row[1] = f"FAIL: {str(e)}"
            all_ok = False
            
        rows.append(row)
        
    D.print_table("Круговой путь: FWHM, масса, объём (допуск 1e-9 относительно)", headers, rows)
    return all_ok


def distort(src_bytes, kind):
    """Искажает значение в заголовке файла LSRM SPE."""
    # Определяем ключ и функцию преобразования
    if kind == "fwhm":
        key = b"FWHM"
        def transform(val_bytes):
            # val_bytes: b"<n>,<c0>,<c1>..."
            parts = val_bytes.split(b',')
            if len(parts) < 2:
                raise ValueError("Неверный формат FWHM")
            # Индекс 1 - первый коэффициент после степени
            try:
                c0 = float(parts[1])
            except:
                raise ValueError("Не удалось распарсить коэффициент FWHM")
            new_c0 = repr(c0 + 1.0).encode('ascii')
            parts[1] = new_c0
            return b','.join(parts)
            
    elif kind == "mass":
        key = b"SAMPLEMASS"
        def transform(val_bytes):
            # val_bytes: b"<value>;<err>" или b"<value>"
            if b';' in val_bytes:
                val_part, rest = val_bytes.split(b';', 1)
                rest = b';' + rest
            else:
                val_part = val_bytes
                rest = b''
            try:
                v = float(val_part)
            except:
                raise ValueError("Не удалось распарсить массу")
            new_v = repr(v * 2.0).encode('ascii')
            return new_v + rest
            
    elif kind == "volume":
        key = b"SAMPLEVOLUME"
        def transform(val_bytes):
            if b';' in val_bytes:
                val_part, rest = val_bytes.split(b';', 1)
                rest = b';' + rest
            else:
                val_part = val_bytes
                rest = b''
            try:
                v = float(val_part)
            except:
                raise ValueError("Не удалось распарсить объем")
            new_v = repr(v * 2.0).encode('ascii')
            return new_v + rest
    else:
        raise ValueError(f"Неизвестный тип искажения: {kind}")

    # Поиск строки с ключом
    # Формат: \r\nKEY=VALUE\r\n
    # Ключ может быть в начале файла или после \r\n
    
    # Разбиваем на строки, сохраняя разделители
    # Проще итерировать по байтам или использовать splitlines с keepends
    lines = src_bytes.split(b'\r\n')
    
    # Если файл не заканчивается \r\n, последняя строка может быть без него
    # Но обычно заголовок заканчивается \r\n перед бинарными данными
    # Однако splitlines может разбить бинарные данные, если в них есть \r\n.
    # Лучше искать позицию ключа вручную.
    
    # Ищем позицию ключа
    # Ключ должен начинаться с начала строки.
    # Строки разделены \r\n.
    
    # Алгоритм:
    # 1. Ищем вхождения key + b'='
    # 2. Проверяем, что перед ним начало файла или \r\n
    # 3. Находим конец строки (\r\n)
    # 4. Заменяем значение
    
    pos = 0
    while True:
        idx = src_bytes.find(key + b'=', pos)
        if idx == -1:
            break
        
        # Проверяем начало строки
        if idx == 0:
            is_start = True
        else:
            # Проверяем, что перед idx стоит \r\n
            if idx >= 2 and src_bytes[idx-2] == 13 and src_bytes[idx-1] == 10:
                is_start = True
            else:
                is_start = False
        
        if is_start:
            # Найдено начало строки с ключом
            # Ищем конец строки
            end_idx = src_bytes.find(b'\r\n', idx)
            if end_idx == -1:
                # Строка до конца файла (маловероятно для заголовка, но возможно)
                end_idx = len(src_bytes)
            
            # Извлекаем значение
            # Формат: KEY=VALUE
            val_start = idx + len(key) + 1
            val_bytes = src_bytes[val_start:end_idx]
            
            # Преобразуем значение
            new_val_bytes = transform(val_bytes)
            
            # Собираем новый файл
            new_bytes = src_bytes[:val_start] + new_val_bytes + src_bytes[end_idx:]
            return new_bytes
        
        # Продолжаем поиск после текущего вхождения
        pos = idx + 1
        
    raise ValueError(f"нет ключа {key.decode('ascii')}")


def check5(exeDir, workDir):
    """Проверка 5: чувствительность проверок к искажению FWHM, массы, объёма."""
    c5_dir = os.path.join(workDir, "c5")
    os.makedirs(c5_dir, exist_ok=True)
    
    base = D.FIXTURES[0]
    
    # Чтение референсных значений исходного файла
    r0 = read_ref(base)
    if "error" in r0:
        # Если не удалось прочитать исходный файл, считаем проверку проваленной
        D.print_table("Чувствительность проверок к искажению (FWHM, масса, объём)", 
                      ["искажение", "сравнение видит", "импорт видит", "экспорт переносит", "посторонние не изменились", "итог"],
                      [["fwhm", "FAIL", "FAIL", "FAIL", "FAIL", f"FAIL: {r0['error']}"]])
        return False

    # Импорт исходного файла
    orig_json_path = os.path.join(c5_dir, "orig.json")
    j0, err0 = D.run_doc(exeDir, workDir, ["import", "lsrm", base, orig_json_path])
    if err0 or j0 is None:
        D.print_table("Чувствительность проверок к искажению (FWHM, масса, объём)", 
                      ["искажение", "сравнение видит", "импорт видит", "экспорт переносит", "посторонние не изменились", "итог"],
                      [["fwhm", "FAIL", "FAIL", "FAIL", "FAIL", f"FAIL: {err0 if err0 else 'no result'}"]])
        return False

    headers = ["искажение", "сравнение видит", "импорт видит", "экспорт переносит", "посторонние не изменились", "итог"]
    rows = []
    all_ok = True
    
    kinds = ["fwhm", "mass", "volume"]
    
    for kind in kinds:
        row = [kind, "-", "-", "-", "-", "-"]
        try:
            # Чтение исходных байтов
            with open(base, 'rb') as f:
                src_bytes = f.read()
            
            # Искажение
            distorted_bytes = distort(src_bytes, kind)
            
            # Запись искаженного файла
            distorted_path = os.path.join(c5_dir, f"{kind}.spe")
            with open(distorted_path, 'wb') as f:
                f.write(distorted_bytes)
            
            # Чтение референсных значений искаженного файла
            r1 = read_ref(distorted_path)
            if "error" in r1:
                row[5] = f"FAIL: {r1['error']}"
                all_ok = False
                rows.append(row)
                continue
            
            # Импорт искаженного файла
            imp_json_path = os.path.join(c5_dir, f"{kind}_imp.json")
            j1, err_imp = D.run_doc(exeDir, workDir, ["import", "lsrm", distorted_path, imp_json_path])
            if err_imp or j1 is None:
                row[5] = f"FAIL: {err_imp if err_imp else 'no result'}"
                all_ok = False
                rows.append(row)
                continue
            
            # Roundtrip искаженного файла
            rt_spe_path = os.path.join(c5_dir, f"{kind}_rt.spe")
            rt_json_path = os.path.join(c5_dir, f"{kind}_rt.json")
            jr, err_rt = D.run_doc(exeDir, workDir, ["roundtrip", distorted_path, rt_spe_path, rt_json_path])
            if err_rt or jr is None:
                row[5] = f"FAIL: {err_rt if err_rt else 'no result'}"
                all_ok = False
                rows.append(row)
                continue
            
            # Чтение референсных значений roundtrip файла
            r2 = read_ref(rt_spe_path)
            if "error" in r2:
                row[5] = f"FAIL: {r2['error']}"
                all_ok = False
                rows.append(row)
                continue
            
            # Определение искаженного параметра
            if kind == "fwhm":
                q_distorted = "fwhm"
                q_others = ["mass", "volume"]
            elif kind == "mass":
                q_distorted = "mass"
                q_others = ["fwhm", "volume"]
            else:
                q_distorted = "volume"
                q_others = ["fwhm", "mass"]
            
            # Функции сравнения для каждого параметра
            def cmp_fwhm(r_a, r_b):
                return not fwhm_equal(r_a["fwhm"], r_b["fwhm"])
            
            def cmp_mass(r_a, r_b):
                return not num_equal(r_a["mass_kg"], r_b["mass_kg"])
            
            def cmp_volume(r_a, r_b):
                return not num_equal(r_a["volume_ml"], r_b["volume_ml"])
            
            # Функции сравнения JSON для импорта
            def imp_fwhm(j_a, j_b):
                # Сравнение объектов fwhm
                f_a = j_a.get("fwhm")
                f_b = j_b.get("fwhm")
                if f_a is None and f_b is None:
                    return False
                if f_a is None or f_b is None:
                    return True
                # Сравнение списков keV
                if f_a.get("keV") != f_b.get("keV"):
                    return True
                return False
            
            def imp_mass(j_a, j_b):
                return not num_equal(j_a.get("weightKg"), j_b.get("weightKg"))
            
            def imp_volume(j_a, j_b):
                return not num_equal(j_a.get("volumeL"), j_b.get("volumeL"))
            
            # Вычисление cmp_detect, imp_detect, exp_carries для искаженного параметра
            if q_distorted == "fwhm":
                cmp_d = cmp_fwhm(r0, r1)
                imp_d = imp_fwhm(j0, j1)
                exp_c = fwhm_equal(r1["fwhm"], r2["fwhm"]) # True если равны
            elif q_distorted == "mass":
                cmp_d = cmp_mass(r0, r1)
                imp_d = imp_mass(j0, j1)
                exp_c = num_equal(r1["mass_kg"], r2["mass_kg"])
            else:
                cmp_d = cmp_volume(r0, r1)
                imp_d = imp_volume(j0, j1)
                exp_c = num_equal(r1["volume_ml"], r2["volume_ml"])
            
            # Проверка посторонних параметров
            others_ok = True
            for q in q_others:
                if q == "fwhm":
                    if cmp_fwhm(r0, r1):
                        others_ok = False
                    if imp_fwhm(j0, j1):
                        others_ok = False
                elif q == "mass":
                    if cmp_mass(r0, r1):
                        others_ok = False
                    if imp_mass(j0, j1):
                        others_ok = False
                else:
                    if cmp_volume(r0, r1):
                        others_ok = False
                    if imp_volume(j0, j1):
                        others_ok = False
            
            # Формирование строки
            row[1] = "да" if cmp_d else "нет"
            row[2] = "да" if imp_d else "нет"
            row[3] = "да" if exp_c else "нет"
            row[4] = "да" if others_ok else "нет"
            
            # Итог: искажение обнаружено (cmp_d, imp_d), перенесено (exp_c), посторонние не изменились (others_ok)
            if cmp_d and imp_d and exp_c and others_ok:
                row[5] = "ok"
            else:
                row[5] = "FAIL"
                all_ok = False
                
        except Exception as e:
            row[5] = f"FAIL: {str(e)}"
            all_ok = False
            
        rows.append(row)
        
    D.print_table("Чувствительность проверок к искажению (FWHM, масса, объём)", headers, rows)
    return all_ok
