import sys; sys.stdout.reconfigure(encoding='utf-8')
import os
import run_lsrm_spe as D
import lsrm_scen as S

def main():
    if len(sys.argv) != 4:
        print("Использование: python lsrm_catalog.py <exeDir> <workDir> <catalogDir>")
        sys.exit(1)

    exe_dir = sys.argv[1]
    work_dir = sys.argv[2]
    catalog_dir = sys.argv[3]

    # Компиляция сценариев
    S.compile_scen(exe_dir)

    # Сбор файлов .spe
    spe_files = []
    for root, dirs, files in os.walk(catalog_dir):
        for f in files:
            if f.lower().endswith('.spe'):
                full_path = os.path.join(root, f)
                spe_files.append(full_path)
    spe_files.sort()

    if not spe_files:
        print("Файлы .spe не найдены в каталоге: " + catalog_dir)
        sys.exit(2)

    rows = []
    count_files = 0
    count_key_fwhm = 0
    count_model_lsrm = 0
    count_discrepancy = 0
    count_specutils_with = 0
    count_specutils_without = 0

    for i, path in enumerate(spe_files):
        tag = "cat" + str(i)
        count_files += 1

        # Чтение заголовка
        key_fwhm = False
        header_error = None
        try:
            header = S.header(path)
            key_fwhm = bool(header.get("FWHM"))
        except Exception as e:
            header_error = str(e)

        # Запуск сценариев
        res_lsrm, _, err_lsrm = S.run_scen(exe_dir, work_dir, "attach", path, "lsrm", tag + "a")
        res_spec, _, err_spec = S.run_scen(exe_dir, work_dir, "attach", path, "specutils", tag + "b")

        # Извлечение данных
        type_lsrm = "none"
        note_lsrm = ""
        error_lsrm = ""
        if res_lsrm:
            type_lsrm = res_lsrm.get("type", "none")
            note_lsrm = res_lsrm.get("note", "")
            error_lsrm = res_lsrm.get("error", "")
        elif err_lsrm:
            type_lsrm = err_lsrm

        type_spec = "none"
        if res_spec:
            type_spec = res_spec.get("type", "none")
        elif err_spec:
            type_spec = err_spec

        # Определение наличия модели
        model_lsrm_attached = (type_lsrm == "LsrmSqrtPolyFwhmCalibration")
        model_spec_attached = (type_spec == "LsrmSqrtPolyFwhmCalibration")

        if key_fwhm:
            count_key_fwhm += 1
        if model_lsrm_attached:
            count_model_lsrm += 1
        if model_spec_attached:
            count_specutils_with += 1
        else:
            count_specutils_without += 1

        # Определение расхождения
        is_discrepancy = False
        reason = ""
        if key_fwhm and not model_lsrm_attached:
            is_discrepancy = True
            count_discrepancy += 1

            # Поиск причины
            reason = "причина не названа"
            if note_lsrm:
                lines = note_lsrm.splitlines()
                for line in lines:
                    if line.strip() and "FWHM" in line:
                        reason = line.strip()
                        break
            if reason == "причина не названа" and error_lsrm:
                reason = error_lsrm

            # Обрезка до 80 символов
            if len(reason) > 80:
                reason = reason[:80]

        # Формирование строки таблицы
        rel_path = os.path.relpath(path, catalog_dir)
        key_str = "да" if key_fwhm else "нет"
        model_str = "да" if model_lsrm_attached else "нет"

        rows.append([
            rel_path,
            key_str,
            model_str,
            type_lsrm,
            type_spec,
            reason
        ])

    # Вывод таблицы
    D.print_table(
        "Каталог .spe: кривая ширины после импорта",
        ["файл", "ключ FWHM", "LSRM .spe: модель", "LSRM .spe: тип", "SpecUtils: тип", "причина"],
        rows
    )

    # Вывод статистики
    print("файлов: " + str(count_files))
    print("с ключом FWHM: " + str(count_key_fwhm))
    print("модель построена (LSRM .spe): " + str(count_model_lsrm))
    print("расхождений (ключ есть, модели нет): " + str(count_discrepancy))
    print("SpecUtils: с кривой LSRM: " + str(count_specutils_with) + ", без кривой: " + str(count_specutils_without))

    if count_discrepancy > 0:
        sys.exit(1)
    else:
        sys.exit(0)

if __name__ == "__main__":
    main()
