# -*- coding: utf-8 -*-
# П106: слово outbrem в --ret-kill= (G4RawProbe.cs, BOM+CRLF) и поле LayerBornBremsstrahlung в реестре check_matrix_keys.py (CRLF).
from pathlib import Path
import sys

p = r'D:\BqMoni_Claude\p106\wt\tools\effmaker\probes\G4RawProbe.cs'
probe_path = Path(p)
d = probe_path.read_bytes()
if not d.startswith(b'\xef\xbb\xbf'):
    sys.exit(f'{probe_path}: нет UTF-8 BOM')
s = d[3:].decode('utf-8')
n = 0
def rep(old, new):
    global s, n
    if s.count(old) != 1:
        sys.exit(f'{probe_path}: отсутствует или повторяется строка {old[:60]!r}')
    s = s.replace(old, new); n += 1
rep('    ///                [--elmix=0|1] [--ret-kill=own,carry,brem,ret,same,other]\r\n',
    '    ///                [--elmix=0|1] [--ret-kill=own,carry,brem,ret,same,other,outbrem]\r\n')
rep('    /// `killretother`; `ret`, `same`, `other` взаимно исключают друг друга).\r\n',
    '    /// `killretother`; `ret`, `same`, `other` взаимно исключают друг друга);\r\n'
    '    /// `outbrem` — тормозное электронов, РОЖДЁННЫХ в обвязке/пробе, не\r\n'
    '    /// разыгрывать (`OutsideBremsstrahlung`; = `killoutbrem`).\r\n')
rep('            bool retOwn = true, retCarry = true, retBrem = true;\r\n',
    '            bool retOwn = true, retCarry = true, retBrem = true, retOutBrem = true;\r\n')
rep('                            case "other": retKill = 3; break;\r\n',
    '                            case "other": retKill = 3; break;\r\n                            case "outbrem": retOutBrem = false; break;\r\n')
rep('                                Console.Error.WriteLine("--ret-kill= принимает own, carry, brem, ret, same, other через запятую: " + a);\r\n',
    '                                Console.Error.WriteLine("--ret-kill= принимает own, carry, brem, ret, same, other, outbrem через запятую: " + a);\r\n')
rep('            simulator.LayerReturnKill = retKill;\r\n',
    '            simulator.LayerReturnKill = retKill;\r\n            simulator.LayerBornBremsstrahlung = retOutBrem;\r\n')
rep('                                + ", тормозное выхода " + (retBrem ? "есть" : "НЕТ")\r\n',
    '                                + ", тормозное выхода " + (retBrem ? "есть" : "НЕТ")\r\n                                + ", тормозное рождённых в обвязке " + (retOutBrem ? "есть" : "НЕТ")\r\n')
probe_data = b'\xef\xbb\xbf' + s.encode('utf-8')

p = r'D:\BqMoni_Claude\p106\wt\tools\check_matrix_keys.py'
registry_path = Path(p)
d = registry_path.read_bytes()
s = d.decode('utf-8')
old = ("    (u'LayerReturnKill', False, False, u'неприменимо',\r\n"
       "     u'M13, П106: рычаг замера — списать вернувшегося своего электрона на входе: 1 всех, 2 через ту же грань, 3 через другую (= killret/killretsame/killretother); двигает G4RawProbe --ret-kill=ret|same|other'),\r\n")
new = old + ("    (u'LayerBornBremsstrahlung', False, False, u'неприменимо',\r\n"
             "     u'M13, П106: рычаг замера — тормозное электронов, рождённых в обвязке/пробе (OutsideBremsstrahlung), не разыгрывать (= killoutbrem); двигает G4RawProbe --ret-kill=outbrem'),\r\n")
if s.count(old) != 1:
    sys.exit(f'{registry_path}: отсутствует или повторяется запись LayerReturnKill')
s = s.replace(old, new)
sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'tools' / 'CORPUS' / 'scripts'))
from matrix_install import install_matrices

install_matrices([(probe_data, probe_path), (s.encode('utf-8'), registry_path)],
                 copy=lambda data, path: Path(path).write_bytes(data))
print('probe patched', n)
print('keys patched')
