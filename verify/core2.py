"""Python 参照实现（第 2 批）：与 C# Library / Instances / Tools / Workflow 一一对应。"""
import json, math, re, uuid, copy, os
import xml.etree.ElementTree as ET
from core import (round_away, fmt, grid, is_odd_label, all_even_skip, derive_name, pick_guid, valid_name,
                  next_instance_name, shorten_extend, break_ruler, MIN_LEN)
HERE=os.path.dirname(__file__)
CATS=['样式01','样式02','样式03','样式04','样式05']
SIDES=['None','Left','Right','Both']; JUST=['LeftTop','LeftMiddle','LeftBottom','CenterTop','CenterMiddle','CenterBottom','RightTop','RightMiddle','RightBottom']

def default_def(**kw):
    d=dict(id=None,style=1,name='1m',step=1.0,lw=0.05,rw=0.05,tpl='',ticks='Left',tm=1,ltl=0.01,rtl=0.01,
           labels='Left',lm=1,ldist=0.25,dec=0,tstyle='标注',th=600.0,just='RightMiddle',derived=False,base='')
    d.update(kw); return d

def validate(d):
    r=[]
    if not valid_name(d['name']): r.append('V-102')
    if not 1<=d['style']<=5: r.append('SG-00')
    q=d['step']/0.5
    if d['step']<=0 or abs(q-round(q))>1e-9: r.append('step')
    if d['lw']<0 or d['rw']<0: r.append('width')
    if d['style']!=1 and d['lw']==0 and d['rw']==0: r.append('V-160')
    if d['ticks']!='None':
        if d['tm']<1: r.append('tm')
        if d['ticks']!='Right' and d['ltl']<=0: r.append('ltl')
        if d['ticks']!='Left' and d['rtl']<=0: r.append('rtl')
    if d['labels']!='None':
        if d['lm']<1: r.append('lm')
        if d['ldist']<0: r.append('ldist')
        if not 0<=d['dec']<=3: r.append('dec')
        if d['th']<=0: r.append('th')
    return r

def N(v): s=f"{round(v,6):.6f}".rstrip('0').rstrip('.'); return '0' if s in ('-0','') else s
def param_key(d):
    return '|'.join([N(d['step']),N(d['lw']),N(d['rw']),d['tpl'],str(SIDES.index(d['ticks'])),str(d['tm']),N(d['ltl']),N(d['rtl']),
        str(SIDES.index(d['labels'])),str(d['lm']),N(d['ldist']),str(d['dec']),d['tstyle'],N(d['th']),str(JUST.index(d['just']))])
def business_key(d): return f"{d['style']}\x01{d['name'].lower()}\x01{param_key(d)}"
def norm_guid(g):
    try: return str(uuid.UUID(g.strip('{}'))) if g and g.strip() else None
    except Exception: return None

class Library:
    def __init__(self,state='Writable',defs=None): self.state=state; self.defs=defs or []
    @property
    def empty(self): return not self.defs
    def by_id(self,i): return next((d for d in self.defs if d['id']==i),None)
    def by_name(self,s,n): return next((d for d in self.defs if d['style']==s and d['name'].lower()==n.lower()),None)
    def names(self,s): return [d['name'] for d in self.defs if d['style']==s]
    @property
    def msg(self): return {'Missing':'V-60','Corrupt':'V-64','ReadOnly':'V-65'}.get(self.state)

def open_library(text, exists=True, is_dir=False, writable=True):
    if text is None or not exists or is_dir: return Library('Missing')
    try:
        root=ET.fromstring(text)
        if root.tag!='ElevationScaleLibrary': raise ValueError
        cats=[c.get('name') for c in root.findall('Category')]
        if len(cats)!=5 or any(cats.count(n)!=1 for n in CATS): raise ValueError
        defs=[];ids=set()
        for c in root.findall('Category'):
            for e in c.findall('Definition'):
                d=read_def(e); d['style']=CATS.index(c.get('name'))+1
                if d['id'] and d['id'] in ids: raise ValueError
                ids.add(d['id']); defs.append(d)
    except Exception: return Library('Corrupt')
    return Library('Writable' if writable else 'ReadOnly',defs)

def write_def(d):
    e=ET.Element('Definition',id=d['id'] or '',name=d['name'],derived='1' if d['derived'] else '0',baseName=d['base'] or '')
    for tag,v in [('ElevationStep',N(d['step'])),('LeftWidth',N(d['lw'])),('RightWidth',N(d['rw'])),('ElementTemplate',d['tpl']),('Ticks',d['ticks']),
        ('TickMultiple',str(d['tm'])),('LeftTickLength',N(d['ltl'])),('RightTickLength',N(d['rtl'])),('Labels',d['labels']),('LabelMultiple',str(d['lm'])),
        ('LabelDistance',N(d['ldist'])),('Decimals',str(d['dec'])),('TextStyle',d['tstyle']),('TextHeightMm',N(d['th'])),('Justification',d['just'])]:
        ET.SubElement(e,tag).text=v
    return e
def read_def(e):
    g=lambda t: (e.find(t).text or '') if e.find(t) is not None else (_ for _ in ()).throw(ValueError(t))
    return default_def(id=norm_guid(e.get('id')),name=e.get('name'),derived=e.get('derived')=='1',base=e.get('baseName') or '',
        step=float(g('ElevationStep')),lw=float(g('LeftWidth')),rw=float(g('RightWidth')),tpl=g('ElementTemplate'),ticks=g('Ticks'),
        tm=int(g('TickMultiple')),ltl=float(g('LeftTickLength')),rtl=float(g('RightTickLength')),labels=g('Labels'),lm=int(g('LabelMultiple')),
        ldist=float(g('LabelDistance')),dec=int(g('Decimals')),tstyle=g('TextStyle'),th=float(g('TextHeightMm')),just=g('Justification'))
def build_doc(defs,cats=range(1,6)):
    r=ET.Element('ElevationScaleLibrary',version='1')
    for s in cats:
        c=ET.SubElement(r,'Category',name=CATS[s-1])
        for d in sorted([d for d in defs if d['style']==s],key=lambda d:d['name']): c.append(write_def(d))
    return ET.tostring(r,encoding='unicode')

def gate(lib,tool,mode=None):
    if tool in (6,7,8) or (tool==4 and mode not in ('in','cp')): return ('Available',None)
    s=lib.state
    if tool==4:
        w=s=='Writable'
        if mode=='in': return ('Available',None) if w else ('Disabled','V-65' if s=='ReadOnly' else lib.msg)
        return ('Available',None) if w else ('NoWriteOnly',None if s=='ReadOnly' else lib.msg)
    if tool==1:
        if s in ('Missing','Corrupt'): return ('Disabled',lib.msg)
        return ('ReadOnlyBrowse',None) if s=='ReadOnly' else ('Available',None)
    if s in ('Missing','Corrupt'): return ('Disabled',lib.msg)
    return ('Disabled','V-61') if lib.empty else ('Available',None)

def merge(lib,sources,new_guid):
    items=[];valid=[]
    for s in sources:
        if not 1<=s['style']<=5: items.append(dict(src=s,out='UnknownCategory')); continue
        if validate(s): items.append(dict(src=s,out='Invalid')); continue
        valid.append(s)
    groups={}
    for s in valid: groups.setdefault(business_key(s),[]).append(s)
    order=sorted(groups.values(),key=lambda g:(g[0]['style'],g[0]['name'].lower(),param_key(g[0])))
    occ={d['id'] for d in lib.defs if d['id']}
    for g in order:
        s=g[0]; same=lib.by_name(s['style'],s['name'])
        if same and param_key(same)==param_key(s): items.append(dict(src=s,out='Existing',res=same)); continue
        d=copy.deepcopy(s)
        if same:
            base=s['base'] if s['derived'] and s['base'] else s['name']
            n=derive_name(base,lib.names(s['style']))
            if n is None: items.append(dict(src=s,out='SuffixExhausted')); continue
            d.update(name=n,derived=True,base=base); out='Renamed'
        else: out='Added'
        gid=pick_guid([x['id'] for x in g if x['id']],occ)
        while gid is None or gid in occ: gid=norm_guid(new_guid())
        occ.add(gid); d['id']=gid; lib.defs.append(d); items.append(dict(src=s,out=out,res=d))
    return items

# ---------- 几何（含刻度、标注）与 C# RulerGeometry.Build 对应 ----------
AX={'X':0,'Y':1,'Z':2}
def elev(c,c0,E0,K): return E0+(c-c0)/K
def coord(E,c0,E0,K): return c0+(E-E0)*K
def mirror(j): return {'LeftTop':'RightTop','LeftMiddle':'RightMiddle','LeftBottom':'RightBottom','RightTop':'LeftTop','RightMiddle':'LeftMiddle','RightBottom':'LeftBottom'}.get(j,j)
def build(d,cmin,cmax,c0,E0,K,odd=False):
    lw,rw,dh=d['lw'],d['rw'],d['step']
    if cmax-cmin<=1e-9: raise ValueError('len')
    if d['style']!=1 and lw==0 and rw==0: raise ValueError('V-160')
    ea,eb=elev(cmin,c0,E0,K),elev(cmax,c0,E0,K); emin,emax=min(ea,eb),max(ea,eb); C=lambda e:coord(e,c0,E0,K)
    m=[]
    if not(lw==0 and rw==0): m.append(dict(role='Outline'))
    if d['style']==1: m.append(dict(role='Center'))
    n=math.floor(emin/dh+1e-9)
    while n*dh<emax-1e-9:
        a,b=max(n*dh,emin),min((n+1)*dh,emax)
        if b-a>1e-9:
            ev=n%2==0; st=d['style']; seg=dict(c0=min(C(a),C(b)),c1=max(C(a),C(b)))
            add=lambda r:m.append(dict(role=r,**seg))
            if st==1:
                if ev and lw>0: add('LeftBlock')
                if not ev and rw>0: add('RightBlock')
            elif st==2:
                if ev and lw>0: add('LeftLine')
                if not ev and rw>0: add('RightLine')
            elif st==3:
                if not ev: add('FullBlock')
            elif st==4:
                if ev: add('MidLine')
            elif st==5 and ev:
                if lw>0: add('LeftBox')
                if rw>0: add('RightBox')
        n+=1
    if d['ticks']!='None':
        for e in grid(emin,emax,dh*d['tm']):
            if d['ticks'] in ('Left','Both'): m.append(dict(role='LeftTick',c=C(e),v0=-lw,v1=-lw-d['ltl'],E=e))
            if d['ticks'] in ('Right','Both'): m.append(dict(role='RightTick',c=C(e),v0=rw,v1=rw+d['rtl'],E=e))
    if d['labels']!='None':
        for e in grid(emin,emax,dh*d['lm']):
            t=fmt(e,d['dec']); hide=odd and not is_odd_label(e,d['dec'])
            if d['labels'] in ('Right','Both'): m.append(dict(role='RightLabel',c=C(e),v=d['ldist'],text=t,just=d['just'],hidden=hide))
            if d['labels'] in ('Left','Both'): m.append(dict(role='LeftLabel',c=C(e),v=-d['ldist'],text=t,just=mirror(d['just']) if d['labels']=='Both' else d['just'],hidden=hide))
    return m
def right_vec(axis): return [0,-1,0] if axis=='X' else [1,0,0]

# ---------- 实例、完整性 ----------
def make_instance(d,axis,start,end,c0,E0,K,offset,iid):
    n=right_vec(axis); a=AX[axis]
    s=[start[i]+offset*n[i] for i in range(3)]; e=[end[i]+offset*n[i] for i in range(3)]
    inst=dict(id=iid,axis=axis,c0=c0,E0=E0,K=K,d=offset,s=s,e=e,def_id=d['id'],snap=copy.deepcopy(d),odd=False,dirty=False,members=[])
    if not rng(inst)[1]-rng(inst)[0]>=MIN_LEN-1e-5: raise ValueError('LEN-MIN')
    return inst
def rng(i): a=AX[i['axis']]; return (min(i['s'][a],i['e'][a]),max(i['s'][a],i['e'][a]))
def set_rng(i,lo,hi): a=AX[i['axis']]; i['s'][a]=lo; i['e'][a]=hi
def expected(i): lo,hi=rng(i); return build(i['snap'],lo,hi,i['c0'],i['E0'],i['K'],i['odd'])
def with_members(i,start_id=100):
    i['members']=[(start_id+k,m['role']) for k,m in enumerate(expected(i))]; return i

def roles_match(i):
    try: e=expected(i)
    except Exception: return False
    from collections import Counter
    return Counter(m['role'] for m in e)==Counter(r for _,r in i['members'])

def assess(status,inst,group,existing,refm=(),locked=(),in_ref=False):
    a=dict(status=None,flags=set(),locked=False,ref=in_ref,safe=set())
    if status=='IdentityUnreliable': a['status']='I-5-A'; return a
    if status in ('SnapshotOnly','SnapshotBroken'): a['status']='I-5-B'; return a
    listed={e for e,_ in inst['members']}; group=set(group); existing=set(existing); refm=set(refm)
    if not group: a['flags'].add('I-4')
    if any(x not in existing for x in listed): a['flags'].add('I-1')
    if any(x not in listed for x in group): a['flags'].add('I-3')
    if group & refm: a['flags'].add('I-6')
    if any(x in existing and x not in group for x in listed): a['flags'].add('I-7')
    if not roles_match(inst): a['flags'].add('I-8')
    a['safe']={x for x in group if x in listed and x not in refm}
    a['locked']=bool(a['safe'] & set(locked))
    a['status']='Complete' if not a['flags'] else 'Incomplete'
    return a
def editable(a): return a['status']=='Complete' and not a['locked'] and not a['ref']
def delete_eligible(a): return a['status'] in ('Complete','Incomplete') and not a['locked'] and not a['ref']

# ---------- Tool 4 ----------
def t4_shorten_extend(i,moving_max,mode,value,uor=1e-5):
    lo,hi=rng(i)
    if hi-lo<MIN_LEN-uor: return ('Skipped','V-76',None)
    cfix,cmove=(lo,hi) if moving_max else (hi,lo)
    if mode=='delta':
        if value==0: return ('NoChange',None,None)
        r=shorten_extend(cfix,cmove,delta=value)
        if not r['ok']: return ('Skipped','V-76',None)
        nm=r['new_move']
    else:
        if value<=0 or value<MIN_LEN-uor: return ('Skipped','V-76',None)
        if abs(value-(hi-lo))<=uor: return ('NoChange',None,None)
        nm=cfix+(1 if moving_max else -1)*value
    n=copy.deepcopy(i); set_rng(n,min(cfix,nm),max(cfix,nm)); return ('Success',None,n)
def t4_break(i,p1,p2,new_id,uor=1e-5):
    lo,hi=rng(i); b=break_ruler(lo,hi,p1,p2,uor)
    if 'err' in b: return ('Skipped',b['err'],None,None)
    a=copy.deepcopy(i); set_rng(a,*b['seg1']); c=copy.deepcopy(i); set_rng(c,*b['seg2']); c['id']=new_id
    return ('Success',None,a,c)
def t4_toggle_odd(i):
    n=copy.deepcopy(i)
    if i['odd']: n['odd']=False; return ('Success','restore',n)
    if i['snap']['labels']=='None' or not any('Label' in m['role'] for m in expected(i)): return ('Skipped',None,None)
    if all_even_skip(i['snap']['step'],i['snap']['lm']): return ('Skipped','V-88',None)
    n['odd']=True; return ('Success','on',n)
def t4_np(i,E0,K,d):
    if K<=0: return ('Skipped','V-42',None)
    if (E0,K,d)==(i['E0'],i['K'],i['d']): return ('NoChange','V-183',None)
    n=copy.deepcopy(i); n['E0']=E0; n['K']=K; v=right_vec(i['axis']); dd=d-i['d']
    n['s']=[i['s'][k]+dd*v[k] for k in range(3)]; n['e']=[i['e'][k]+dd*v[k] for k in range(3)]; n['d']=d
    return ('Success','V-182',n)
def t4_cp(i,edited,to_lib,new_id):
    if validate(edited): return ('Failed',None)
    e=copy.deepcopy(edited); e['style']=i['snap']['style']
    if not to_lib and param_key(e)==param_key(i['snap']): return ('NoChange',None)
    n=copy.deepcopy(i)
    if to_lib: e['id']=new_id; n['def_id']=new_id; n['dirty']=False
    else: e['id']=i['def_id']; e['name']=i['snap']['name']; n['dirty']=True
    n['snap']=e; return ('Success',n)

# ---------- Tool 5 ----------
def t5_sync(i,lib):
    d=lib.by_id(i['def_id']); by_name=False
    if d and d['style']!=i['snap']['style']: return dict(kind='Skipped',reason='identity_conflict')
    if not d: d=lib.by_name(i['snap']['style'],i['snap']['name']); by_name=d is not None
    if not d: return dict(kind='Skipped',msg='V-118')
    return _decide(i,d,by_name)
def t5_replace(i,target):
    if target is None: return dict(kind='Skipped',msg='V-121')
    if target['id']==i['def_id'] and target['style']==i['snap']['style']: return _decide(i,target,False)
    return dict(kind='Rebuild',target=target)
def _decide(i,d,by_name):
    s=i['snap']; ps=param_key(d)==param_key(s)
    meta=d['id']==i['def_id'] and d['name']==s['name'] and d['style']==s['style'] and d['derived']==s['derived'] and d['base']==s['base']
    if ps and meta and not i['odd'] and not i['dirty']: k='NoChange'
    else: k='DataOnly' if ps and not i['odd'] else 'Rebuild'
    return dict(kind=k,target=d,msg='V-124' if by_name else None)

# ---------- Tool 6 / 8 ----------
def plan_delete(a,inst,del_incomplete,keep_center):
    if not delete_eligible(a): return dict(execute=False)
    if a['status']=='Incomplete' and not del_incomplete: return dict(execute=False,reason='incomplete')
    return dict(execute=True,delete=sorted(a['safe']),center=(inst['s'],inst['e']) if keep_center else None)
def plan_explode(a,del_incomplete,odd_hidden):
    if not delete_eligible(a): return dict(execute=False)
    if a['status']=='Incomplete' and not del_incomplete: return dict(execute=False,reason='incomplete')
    return dict(execute=True,delete=sorted(x for x in a['safe'] if x in odd_hidden),ungroup=sorted(x for x in a['safe'] if x not in odd_hidden))
def f29(items):
    return (len({m for m,_ in items}),len(items),sum(1 for _,v in items if not v))

# ---------- 拾取高程 ----------
NUM=re.compile(r'(?<![\d.])[+\-−]?\d+(?:\.\d+)?(?![\d.])')
def pick_elevation(texts):
    v={float(m.replace('−','-')) for t in texts for m in NUM.findall(t or '')}
    return v.pop() if len(v)==1 else None

# ---------- 状态机（读取与 C# 相同的 flows.json） ----------
FLOWS=json.load(open(os.path.join(HERE,'..','src','ElevationScale.Core','Workflow','flows.json'),encoding='utf8'))
def ev_cond(expr,c):
    def term(t):
        t=t.strip(); neg=t.startswith('!'); t=t[1:].strip() if neg else t; v=bool(c.get(t)); return not v if neg else v
    return any(all(term(t) for t in o.split('&')) for o in expr.split('|'))
class Flow:
    def __init__(self,name): self.f=FLOWS[name]; self.stage=self.f['initial']; self.executing=False
    @property
    def prompt(self): return self.f['stages'][self.stage]['prompt']
    def fire(self,ev,**c):
        if ev=='esc': return dict(to='EXIT',do='abort_rollback' if self.executing else 'clear')
        for r in self.f['stages'][self.stage]['on'].get(ev,[]):
            if 'if' in r and not ev_cond(r['if'],c): continue
            if r.get('to') and r['to']!='EXIT': self.stage=r['to']
            return dict(to=r.get('to'),do=r.get('do'),status=r.get('status'))
        return dict(to=None,do=None,status=None)
