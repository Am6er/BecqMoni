# -*- coding: utf-8 -*-
# П106: перенос правленых файлов из worktree в главное дерево по sha256 — файл копируется, ТОЛЬКО если в главном дереве он
# равен основе (чистый worktree `wt_base` коммита a7ad8933; `git show` отдаёт LF-форму индекса, рабочее дерево — CRLF).
# Печатает sha до/после. Образец — handover/p100-m13/transfer.py.
import hashlib
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'tools' / 'CORPUS' / 'scripts'))
from matrix_install import install_matrices

sys.stdout.reconfigure(encoding='utf-8')
MAIN = r'C:\Users\moroz\source\repos\BQ Eng res .NET 4.8'
WT = r'D:\BqMoni_Claude\p106\wt'
BASEWT = r'D:\BqMoni_Claude\p106\wt_base'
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
    'tools/g4cf/g4cf.cc',
    'tools/effmaker/handover-response-matrix.md',
]

def sha(b):
    return hashlib.sha256(b).hexdigest()

def main():
    pairs = []
    expected = {}
    messages = []

    def verify():
        for path, digest in expected.items():
            if sha(path.read_bytes()) != digest:
                raise OSError('Расхождение SHA-256 после переноса ' + str(path))
        return True

    try:
        for rel in FILES:
            base = sha((Path(BASEWT) / rel).read_bytes())
            target = Path(MAIN) / rel
            source = Path(WT) / rel
            previous = sha(target.read_bytes())
            if previous != base:
                raise OSError('%s в главном дереве отличается от основы (sha %s… против %s…)' % (rel, previous[:12], base[:12]))
            digest = sha(source.read_bytes())
            if digest == previous:
                messages.append('= %s: без изменений' % rel)
                continue
            pairs.append((source, target))
            expected[target] = digest
            messages.append('✅ %s: %s… → %s… (worktree %s…) OK' % (rel, previous[:12], digest[:12], digest[:12]))

        install_matrices(pairs, verify=verify)
    except OSError as error:
        path = error.filename2 or error.filename
        detail = '%s — %s' % (Path(path).as_posix(), error.strerror) if path else str(error)
        print('⛔ ' + detail, file=sys.stderr)
        print('ЕСТЬ ОТКАЗЫ')
        return 1
    for message in messages:
        print(message)
    print('all ok')
    return 0


if __name__ == '__main__':
    sys.exit(main())
