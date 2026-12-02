# -*- coding: utf-8 -*-
# П31: какие излучения Bi-212 ниже 50 кэВ несёт nucdb (только чтение, mode=ro) — к находке о 25 кэВ на корпусном диске
import sqlite3, os, sys
sys.stdout.reconfigure(encoding='utf-8')
p = os.path.abspath('BecquerelMonitor/nucdb.sqlite').replace(os.sep, '/')
con = sqlite3.connect('file:%s?mode=ro' % p, uri=True)
cur = con.cursor()
tabs = [r[0] for r in cur.execute("select name from sqlite_master where type='table'")]
print([t for t in tabs if 'radiat' in t.lower() or 'line' in t.lower()][:10])
cols = [r[1] for r in cur.execute('pragma table_info(decay_radiations)')]
print(cols)
q = "select * from decay_radiations where parent_nucid = ? and energy_num > 5 and energy_num < 50 order by energy_num"
try:
    for r in cur.execute(q, ('212BI',)):
        print(r)
except sqlite3.Error as error:
    print('Ошибка запроса излучений Bi-212 —', error, file=sys.stderr)
    sys.exit(1)
finally:
    con.close()
