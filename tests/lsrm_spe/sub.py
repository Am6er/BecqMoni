import sys
# Замена ровно одного вхождения текста в файле: sub.py <файл> <старое> <новое>
path, old, new = sys.argv[1], sys.argv[2], sys.argv[3]
with open(path, encoding='utf-8-sig', newline='') as f:
    text = f.read()
if text.count(old) != 1 and '\r\n' in text:
    old = old.replace('\n', '\r\n')
    new = new.replace('\n', '\r\n')
if text.count(old) != 1:
    sys.exit("вхождений: %d (нужно 1): %s" % (text.count(old), old))
with open(path, 'w', encoding='utf-8-sig', newline='') as f:
    f.write(text.replace(old, new))
