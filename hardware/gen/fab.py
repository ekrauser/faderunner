"""JLCPCB files: runs make_fab.py, whose Windows path is in MAKE_FAB, on the project, then corrects its output.

- CPL: adds the rotation offsets in out/rot.json (python3 rot.py), keyed by LCSC number.
- BOM: drops the parts the owner solders (Assembly is not JLCPCB) and merges lines that share an LCSC number.
Run with no arguments, from WSL. Stops if make_fab.py stops on an ERC or DRC error."""
import csv, json, os, subprocess, sys
G = os.path.dirname(os.path.abspath(__file__)); HW = os.path.dirname(G); FAB = HW + '/fab'
PY = '/mnt/c/Program Files/KiCad/10.0/bin/python.exe'
r = subprocess.run([PY, os.environ['MAKE_FAB'], '//wsl.localhost/Ubuntu-22.04' + HW + '/faderunner.kicad_pro', *sys.argv[1:]],
                   cwd='/mnt/c', stdin=subprocess.DEVNULL)
if r.returncode: sys.exit(r.returncode)
rot = json.load(open(G + '/out/rot.json')); parts = {p['ref']: p for p in json.load(open(G + '/out/parts.json'))}
def read(f):
    with open(f, newline='', encoding='utf-8') as h: return list(csv.DictReader(h))
def write(f, rows, keys):
    with open(f, 'w', newline='', encoding='utf-8') as h: w = csv.DictWriter(h, keys); w.writeheader(); w.writerows(rows)
f = FAB + '/faderunner-cpl.csv'; rows = read(f); n = 0; placed = set()
for x in rows:
    p = parts[x['Designator']]
    if p['asm'] != 'JLC': sys.exit(f"{x['Designator']} is in the CPL but JLCPCB does not place it")
    placed.add(x['Designator']); o = rot.get(p['lcsc'], 0)
    if o: x['Rotation'] = f"{(float(x['Rotation']) + o) % 360:g}"; n += 1
write(f, rows, list(rows[0]))
f = FAB + '/faderunner-bom.csv'; keep = []; refs = set()
for x in read(f):
    d = [q for q in x['Designator'].split(',') if parts[q.strip()]['asm'] == 'JLC']
    if d: keep.append({**x, 'Designator': ','.join(d)}); refs |= {q.strip() for q in d}
# one line per LCSC number: JLCPCB leaves parts unticked when two lines share one
one = {}
for x in keep:
    k = x['LCSC Part #']
    if k in one: one[k]['Comment'] += ' / ' + x['Comment']; one[k]['Designator'] += ',' + x['Designator']
    else: one[k] = x
keep = list(one.values()); write(f, keep, list(keep[0]))
want = {k for k, p in parts.items() if p['asm'] == 'JLC'}
assert placed == refs == want, (placed ^ want, refs ^ want)
assert all(x['LCSC Part #'] for x in keep)
print(f'CPL: {len(rows)} parts, {n} rotations corrected. BOM: {len(keep)} lines, {len(refs)} parts.')
