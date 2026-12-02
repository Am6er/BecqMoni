# store30: пишет curves_run.cmd (ASCII, CRLF), обратные слэши через chr(92).
B = chr(92)
S = 'D:' + B + 'BqMoni_Claude' + B + 'store30'
def p(*parts):
    return B.join(parts)

# curves_run.cmd: кривые корпуса ПАРАЛЛЕЛЬНО складу на ЦП (низкий приоритет), каталог сцен без матриц —
# проба печатает «МАТРИЦЫ НЕТ» и кончает кодом 1 по этой причине; response склада кладёт mx_swap.py --into.
cl = [
    '@echo off',
    'rem store30: corpus efficiency curves (physics 30) on CPU, below-normal priority, in parallel with the GPU store count.',
    'rem The scene dir has no matrices on purpose: the probe prints MATRIX MISSING and exits 1 for that reason; store response is filled by mx_swap.py --into.',
    "rem Return the probe's status unchanged, including the expected 1 for missing matrices.",
    'setlocal EnableExtensions DisableDelayedExpansion',
    'set "ERRORLEVEL="',
    'set S=' + S,
    'set PR=' + p(S, 'wt', 'tools', 'effmaker', 'probes', 'build_s30'),
    'set "RC=1"',
    'call :run_curves > "' + p('%S%', 'logs', 'curves_par.log') + '" 2> "' + p('%S%', 'logs', 'curves_par.err') + '"',
    'set "MARKED="',
    'call :write_marker > "' + p('%S%', 'logs', 'curves_par_done.txt') + '"',
    'if "%RC%"=="0" if not defined MARKED set "RC=1"',
    'endlocal & exit /b %RC%',
    '',
    ':run_curves',
    'cd /d "%S%" || exit /b 1',
    'start "" /b /wait /belownormal "%PR%' + B + 'CorpusEffProbe.exe" --dir=%S%' + B + 'curvesdir --spectra=' + p(S, 'wt', 'tools', 'CORPUS', 'corpus', 'spectra') + ' --n=400000',
    'set "RC=%ERRORLEVEL%"',
    'exit /b',
    '',
    ':write_marker',
    'echo curves_par exit %RC% %DATE% %TIME% || exit /b 1',
    'set "MARKED=1"',
    'exit /b',
]
with open(S + B + 'curves_run.cmd', 'w', encoding='ascii', newline='\r\n') as f:
    f.write('\n'.join(cl) + '\n')
print('ok curves')
