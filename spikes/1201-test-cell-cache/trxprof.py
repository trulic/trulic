# usage: python3 trxprof.py run.trx
# Per-class wall span and summed test time from a TRX file: shows which class forms the serial tail.
import xml.etree.ElementTree as ET, collections, datetime as dt, sys
ns={'t':'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}
r=ET.parse(sys.argv[1]).getroot()
defs={ut.get('id'):ut.find('t:TestMethod',ns).get('className').split('.')[-1] for ut in r.iterfind('.//t:UnitTest',ns)}
def p(s): return dt.datetime.fromisoformat(s[:26]+s[-6:]) if '.' in s else dt.datetime.fromisoformat(s)
def dur(s):
    h,m,sec=s.split(':'); return int(h)*3600+int(m)*60+float(sec)
span=collections.defaultdict(lambda:[None,None]); sums=collections.Counter(); tot=0; n=0
allmin=allmax=None
for res in r.iterfind('.//t:UnitTestResult',ns):
    c=defs[res.get('testId')]; s=p(res.get('startTime')); e=p(res.get('endTime')); a=span[c]
    a[0]=s if a[0] is None or s<a[0] else a[0]; a[1]=e if a[1] is None or e>a[1] else a[1]
    allmin=s if allmin is None or s<allmin else allmin; allmax=e if allmax is None or e>allmax else allmax
    d=dur(res.get('duration')); sums[c]+=d; tot+=d; n+=1
print(f"tests={n} sum={tot:.0f}s span={(allmax-allmin).total_seconds():.0f}s")
for c,d in sums.most_common(8): print(f"  {d:7.1f}s {c}")
b=collections.Counter()
for c,(s,e) in span.items():
    for k in range(int((s-allmin).total_seconds()//30), int((e-allmin).total_seconds()//30)+1): b[k]+=1
print("classes active per 30s:", [b[k] for k in range(int((allmax-allmin).total_seconds()//30)+1)])
