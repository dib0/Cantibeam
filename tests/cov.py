import sys, xml.etree.ElementTree as ET, collections
path = sys.argv[1]
detail = sys.argv[2] if len(sys.argv) > 2 else None
root = ET.parse(path).getroot()
for pkg in root.iter('package'):
    name = pkg.get('name')
    files = collections.defaultdict(lambda: [set(), set()])
    for cls in pkg.iter('class'):
        fn = cls.get('filename')
        for line in cls.iter('line'):
            n = int(line.get('number'))
            if int(line.get('hits')) > 0: files[fn][0].add(n)
            else: files[fn][1].add(n)
    cov = sum(len(c) for c, u in files.values()); unc = 0
    for fn,(c,u) in files.items():
        unc += len(u - c)
    tot = cov + unc
    print(f"{name}: {cov}/{tot} = {100*cov/max(tot,1):.1f}%")
    if detail and detail.lower() in name.lower():
        rows = []
        for fn,(c,u) in files.items():
            u = sorted(u - c)
            rows.append((len(u), fn, len(c), u))
        for n, fn, c, u in sorted(rows, reverse=True):
            if n == 0: continue
            # compress ranges
            rs=[]; 
            for x in u:
                if rs and x == rs[-1][1]+1: rs[-1][1]=x
                else: rs.append([x,x])
            print(f"  {n:4d} uncovered / {n+c:4d}  {fn.split('Cantibeam.App')[-1]}  {','.join(str(a) if a==b else f'{a}-{b}' for a,b in rs)}")
