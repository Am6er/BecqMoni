import sys
import lsrm_scen

# Только проверки 6 и 7 (сценарии, модель ширины): run_scen_only.py <exeDir> <workDir>
import lsrm_model
import run_lsrm_spe
run_lsrm_spe.compile_doc_harness(sys.argv[1])  # проверке 6 (случай 12) нужна оснастка слоя документа
ok6 = lsrm_scen.run_all(sys.argv[1], sys.argv[2])
ok7 = lsrm_model.run_model(sys.argv[1], sys.argv[2])
sys.exit(0 if ok6 and ok7 else 1)
