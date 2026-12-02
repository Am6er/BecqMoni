# -*- coding: utf-8 -*-
# П111: перенос правок из worktree в главное дерево файлами кода. Перед копированием каждый файл главного дерева обязан быть
# = HEAD (git hash-object == git rev-parse HEAD:путь) — иначе отказ (чужая правка). Журнал перенос_log.txt.
import hashlib
import io
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'tools' / 'CORPUS' / 'scripts'))
from matrix_install import install_matrices

WT = r'D:\BqMoni_Claude\p111\wt'
MAIN = r'C:\Users\moroz\source\repos\BQ Eng res .NET 4.8'
FILES = [
    'BecquerelMonitor/EfficiencyMaker/ElectronTransport.cs',
    'BecquerelMonitor/EfficiencyMaker/EfficiencySimulator.cs',
    'BecquerelMonitor/EfficiencyMaker/ResponseMatrix.cs',
    'BecquerelMonitor/EfficiencyMaker/ResponseMatrixBuilder.cs',
    'BecquerelMonitor/EfficiencyMaker/EfficiencyCalculation.cs',
    'tools/effmaker/probes/CorpusMatrixProbe.cs',
    'tools/effmaker/probes/G4RawProbe.cs',
    'tools/effmaker/probes/LayerReturnProbe.cs',
    'tools/check_matrix_keys.py',
]
def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()


def main(log):
    pairs = []
    expected = {}
    messages = []

    def write(message):
        print(message)
        log.write(message + '\n')

    def verify():
        for path, digest in expected.items():
            if sha(path) != digest:
                raise OSError('Расхождение SHA-256 после переноса ' + path.as_posix())
        return True

    try:
        for rel in FILES:
            target = Path(MAIN) / rel
            source = Path(WT) / rel
            head_blob = subprocess.check_output(['git', '-C', MAIN, 'rev-parse', 'HEAD:' + rel], stderr=subprocess.PIPE).strip()
            main_blob = subprocess.check_output(['git', '-C', MAIN, 'hash-object', str(target)], stderr=subprocess.PIPE).strip()
            if head_blob != main_blob:
                raise OSError('%s в главном дереве отличается от HEAD (чужая правка)' % rel)
            digest = sha(source)
            pairs.append((source, target))
            expected[target] = digest
            messages.append('перенесён %s  sha256 %s' % (rel, digest[:16]))

        install_matrices(pairs, verify=verify)
    except subprocess.CalledProcessError as error:
        detail = error.stderr.decode('utf-8', errors='replace').strip() if error.stderr else ''
        write('ОТКАЗ: %s — код git %d%s' % (rel, error.returncode, ' — ' + detail if detail else ''))
        return error.returncode
    except OSError as error:
        path = error.filename2 or error.filename
        detail = '%s — %s' % (Path(path).as_posix(), error.strerror) if path else str(error)
        write('ОТКАЗ: ' + detail)
        return 1

    for message in messages:
        write(message)
    return 0


if __name__ == '__main__':
    with io.open(r'D:\BqMoni_Claude\p111\transfer_log.txt', 'a', encoding='utf-8') as log:
        sys.exit(main(log))
