import json, glob, re, sys
pkg, out = sys.argv[1], sys.argv[2]
tables = {}
for f in glob.glob(pkg + "/CodeSystem-v2-*.json"):
    d = json.load(open(f)); u = d.get("url", "")
    m = re.match(r"^http://terminology.hl7.org/CodeSystem/v2-(\d{4})$", u)
    if not m: continue
    codes = []
    def walk(cs):
        for c in cs:
            codes.append(c["code"]); walk(c.get("concept", []))
    walk(d.get("concept", []))
    tables[m.group(1)] = {"content": d.get("content"), "codes": codes}
doc = {"source": "hl7.terminology.r4#6.5.0 (dependency of hl7.fhir.uv.v2mappings#1.0.0); generated, do not edit",
       "tables": dict(sorted(tables.items()))}
json.dump(doc, open(out, "w"), separators=(",", ":"), sort_keys=False)
open(out, "a").write("\n")
