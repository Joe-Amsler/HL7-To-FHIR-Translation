# Regenerates the synthetic ADT fixtures. All names, ids and addresses are invented.
# Usage: python3 -I tools/mkfixtures.py testdata/adt_a01
import sys, os
out = sys.argv[1]
def seg(name, f, sep="|"):
    n = max(f) if f else 0
    vals = [f.get(i, "") for i in range(1, n + 1)]
    return "MSH" + sep + sep.join(vals[1:]) if name == "MSH" else name + sep + sep.join(vals)
def msg(*segs, term="\r"): return term.join(segs) + term
def w(name, text, binary=False):
    mode = "wb" if binary else "w"
    with open(os.path.join(out, name), mode, **({} if binary else {"newline": ""})) as fh: fh.write(text)

def MSH(ctrl, typ="ADT^A01^ADT_A01", ts="20260115083000-0500", extra=None):
    f = {1:"|",2:"^~\\&",3:"EXADT",4:"EXFAC",5:"EXRECV",6:"EXRECVFAC",7:ts,9:typ,10:ctrl,11:"P",12:"2.5.1"}
    f.update(extra or {}); return seg("MSH", {k:v for k,v in f.items() if v is not None})
EVN = seg("EVN", {1:"A01",2:"20260115082900-0500"})
def PID(extra=None):
    f = {1:"1",3:"MRN20001^^^EXHOSP^MR",5:"TESTPATIENT^BETA",7:"19900101",8:"M"}; f.update(extra or {})
    return seg("PID", {k:v for k,v in f.items() if v is not None})
def PV1(extra=None):
    f = {1:"1",2:"O",19:"VN2001^^^EXVISIT^VN"}; f.update(extra or {})
    return seg("PV1", {k:v for k,v in f.items() if v is not None})

# minimal: the smallest useful A01
w("minimal.hl7", msg(MSH("MIN0001"), EVN, PID(), PV1()))

# repetitions: repeating identifiers, names, addresses (county ambiguous), telecoms, attending doctors
w("repetitions.hl7", msg(MSH("REP0001"), EVN,
  PID({3:"MRN30001^^^EXHOSP^MR~ALT777^^^OTHERHOSP^PI~LAB55^^^&2.16.840.1.113883.19.999&ISO^PI",
         5:"TESTPATIENT^GAMMA^^^MS^^L~TESTPATIENT^GAMMA^^^^^M~SMITH-TEST^G^^^^^B",
         11:"1 MAIN ST^^BOSTON^MA^02101^USA^H~PO BOX 9^^BOSTON^MA^02102^USA^M",
         12:"SUFFOLK",
         13:"^PRN^PH^^^617^5550111~^PRN^CP^^^617^5550112~^NET^Internet^gamma.test@example.org",
         9:"TESTALIAS^G"}),
  PV1({2:"I",7:"EXDOC10^ALPHADOC^ANNA^^^DR^^^EXDOC~EXDOC11^BETADOC^BEN^^^DR^^^EXDOC",
         17:"EXDOC10^ALPHADOC^ANNA^^^DR^^^EXDOC"})))

# custom delimiters: built with the normal ones, then | -> #, ^ -> $, ~ -> *, \ -> !, & -> @
std = msg(MSH("DLM0001"), EVN,
  PID({3:"MRN40001^^^EXHOSP^MR~ALT1^^^&2.16.840.1.113883.19.998&ISO^PI", 5:"TEST\\S\\PATIENT^DELTA", 7:"19750505", 8:"F"}),
  PV1({2:"E", 3:"ER^1^A^EXFAC", 7:"EXDOC20^ERDOC^ED^^^DR^^^EXDOC", 19:"VN4001^^^EXVISIT^VN"}))
w("custom_delimiters.hl7", std.translate(str.maketrans({"|":"#", "^":"$", "~":"*", "\\":"!", "&":"@"})))

# escapes: every sequence type in names / address / free text
w("escapes.hl7", msg(MSH("ESC0001"), EVN,
  PID({5:"O\\X27\\BRIEN-TEST^EP\\S\\SILON^^^^^L",
         11:"10 \\F\\ PIPE ST\\.br\\REAR^UNIT \\T\\ 2^AMP\\E\\TOWN^MA^01000^USA^H",
         23:"SPRING\\H\\FIELD\\N\\ GENERAL \\Zfoo\\ \\R\\ ANNEX"}),
  PV1()))

# explicit nulls vs empty
w("explicit_null.hl7", msg(MSH("NUL0001"), EVN,
  PID({7:'""', 8:'""', 11:'""', 13:'""', 16:'""'}),
  PV1({2:'""', 3:'""', 44:'""'})))

# partial timestamps and time zones
w("partial_timestamps.hl7", msg(MSH("TSP0001", ts="202601150830-0500"),
  seg("EVN", {1:"A01",2:"20260115082959.1234-0500",6:"2026011508"}),
  PID({7:"1980", 29:"202312"}),
  PV1({44:"20260115080000", 45:"20260116143000+0530"})))

# DST edge cases in the site zone (America/New_York)
w("dst_edges.hl7", msg(MSH("DST0001"), EVN, PID(),
  PV1({44:"20261101013000", 45:"20270314023000"})))  # 2026-11-01 01:30 ambiguous; 2027-03-14 02:30 does not exist

# sender's discharge (PV1-45) is before admit (PV1-44): invalid as a FHIR Period
w("inverted_period.hl7", msg(MSH("INV0001"), EVN, PID(), PV1({44:"20260115080000-0500", 45:"20260114080000-0500"})))

# unknown / unmapped codes
w("unknown_codes.hl7", msg(MSH("UNK0001"), EVN,
  PID({8:"X", 15:"tlh^Klingon^99LANG", 16:"Q^Quantum^HL70002", 10:"2106-3^White^CDCREC"}),
  PV1({2:"Z", 10:"CARD^Cardiology^99EXSVC", 14:"9"})))

# missing required sources: no EVN-2, no MSH-4, no PV1-2
w("missing_required.hl7", msg(MSH("MRQ0001", extra={4:None}),
  seg("EVN", {1:"A01"}),
  PID(),
  PV1({2:None})))

# Z-segments: one configured (mapped + ignored), one unknown
w("zsegments.hl7", msg(MSH("ZSG0001"), EVN, PID(), PV1(),
  seg("ZPI", {1:"1",2:"CORNER PHARMACY",3:"EXTRA"}),
  seg("ZXX", {1:"SOMETHING",2:"ELSE"})))

# unhandled standard segments: reported, not dropped
w("unhandled_segments.hl7", msg(MSH("UHS0001"), EVN, PID(),
  seg("NK1", {1:"1",2:"TESTKIN^OMEGA",3:"SPO^Spouse^HL70063"}),
  PV1(),
  seg("AL1", {1:"1",2:"DA",3:"PCN^Penicillin^99ALG"}),
  seg("DG1", {1:"1",3:"I10^Hypertension^I10C"})))

# MLLP framed, two messages, LF line endings in the second
m1 = msg(MSH("MLP0001"), EVN, PID(), PV1())
m2 = msg(MSH("MLP0002"), EVN, PID({3:"MRN20002^^^EXHOSP^MR"}), PV1(), term="\n")
w("mllp_framed.hl7", b"\x0b" + m1.encode() + b"\x1c\x0d" + b"\x0b" + m2.encode() + b"\x1c\x0d", binary=True)

# LF-only file
w("lf_endings.hl7", msg(MSH("LFE0001"), EVN, PID(), PV1(), term="\n"))

# repeat: the same message twice -> identical resources and conditional requests (idempotency)
r = msg(MSH("RPT0001"), EVN, PID(), PV1())
w("repeat_message.hl7", r + r)

# batch with bad messages: good, bad segment name, unsupported type, bad MSH-2, good
w("batch_with_bad.hl7",
  "FHS|^~\\&|EXADT\rBHS|^~\\&|EXADT\r"
  + msg(MSH("BAT0001"), EVN, PID(), PV1())
  + msg(MSH("BAT0002"), EVN, "PIDX|1||BAD", PV1())
  + msg(MSH("BAT0003", typ="ORU^R01^ORU_R01"), PID())
  + "MSH|^~^&|EXADT|EXFAC|||20260115||ADT^A01|BAT0004|P|2.5.1\r"
  + msg(MSH("BAT0005"), EVN, PID({3:"MRN20005^^^EXHOSP^MR"}), PV1())
  + "BTS|5\rFTS|1\r")

# malformed single messages
w("no_msh.hl7", msg(EVN, PID(), PV1()))
w("bad_date.hl7", msg(MSH("BDT0001"), EVN, PID({7:"19801345"}), PV1({44:"2026-01-15"})))
w("missing_pid.hl7", msg(MSH("MPD0001"), EVN, PV1()))
w("truncated.hl7", (msg(MSH("TRN0001"), EVN) + "PID|1||MRN2")[:-1])
print("ok")

# no site time zone configured (uses the sidecar profile no_site_timezone.profile.json)
w("no_site_timezone.hl7", msg(MSH("NTZ0001"), EVN, PID(), PV1({44:"20260115080000"})))

# comprehensive: exercises every IG row implemented in M1 that the other fixtures do not (see IgCoverageTests)
w("comprehensive.hl7", msg(
  MSH("CMP0001", extra={4:"EXFAC", 12:"2.8", 17:"USA", 22:"EXAMPLE HOSPITAL^^EXORG01^^^EXFAC^XX"}),
  seg("EVN", {1:"A01", 2:"20260115082900-0500", 4:"01^Patient request^HL70062", 5:"EXDOC1^TESTCLERK^CARL^^^^^^EXDOC", 7:"EXFAC"}),
  PID({2:"EXT9001^^^EXHOSP^PI", 3:"MRN50001^^^EXHOSP^MR", 4:"ALT5001^^^EXHOSP^PI",
       5:"TESTPATIENT^EPSILON^^^^^L", 6:"TESTMAIDEN^E", 7:"19850607", 8:"F",
       11:"5 ELM ST^^SALEM^MA^01970^USA^H", 12:"ESSEX",
       14:"^WPN^PH^^^978^5550133", 17:"CAT^Roman Catholic^HL70006", 20:"S99954321^MA^20300606",
       23:"SALEM GENERAL", 24:"Y", 25:"2", 26:"USA^United States^ISO3166_1", 28:"USA^United States^ISO3166_1",
       40:"^PRS^CP^^^978^5550144"}),
  PV1({2:"I", 3:"5EAST^501^B^EXFAC", 5:"PRE6001^^^EXVISIT^VN", 6:"ED^1^A^EXFAC", 7:"EXDOC2^TESTDOCTOR^DANA^^^DR^^^EXDOC",
       9:"EXDOC4^CONSULT^CORA^^^DR^^^EXDOC", 11:"XRAY^1^^EXFAC", 13:"R^Readmission^HL70092",
       15:"A6^Ambulatory^HL70009", 16:"VIP^Very important^99VIP", 19:"VN6001^^^EXVISIT^VN",
       36:"01^Discharged home^99DISP", 38:"H^Halal^99DIET", 40:"O^Occupied^HL70116",
       42:"6WEST^601^A^EXFAC", 44:"20260115080000-0500", 45:"20260118120000-0500",
       50:"ALTVN6001^^^EXVISIT^VN", 52:"EXDOC5^PART^PAT^^^DR^^^EXDOC"})))
