"""ManagerModel 参照实现与测试（T1-01～T1-05-D）。"""
import copy, itertools
from core import derive_name, valid_name
from core2 import default_def, validate, Library, param_key, norm_guid

class Manager:
    def __init__(self,lib,gen):
        self.lib=lib; self.gen=gen; self.work=[copy.deepcopy(d) for d in lib.defs]; self.dirty=set(); self.deleted=set()
        self.secondary={s:default_def(style=s,name='') for s in range(1,6)}
    ro=property(lambda s:s.lib.state=='ReadOnly')
    unsaved=property(lambda s:bool(s.dirty or s.deleted))
    def in_(self,s): return sorted([d for d in self.work if d['style']==s],key=lambda d:d['name'].lower())
    def check(self,s,n,ex=None):
        if not valid_name(n): return 'V-102'
        return 'V-101' if any(d['style']==s and d['id']!=ex and d['name'].lower()==n.lower() for d in self.work) else None
    def nid(self):
        occ={d['id'] for d in self.work}|{d['id'] for d in self.lib.defs}|self.deleted
        while True:
            g=norm_guid(self.gen())
            if g and g not in occ: return g
    def new(self,s,n):
        if self.ro: return None,'V-65'
        e=self.check(s,n)
        if e: return None,e
        d=copy.deepcopy(self.secondary[s]); d.update(style=s,name=n,derived=False,base='')
        v=validate(d)
        if v: return None,v[0]
        d['id']=self.nid(); self.work.append(d); self.dirty.add(d['id']); return d,None
    def copy(self,i):
        s=next(d for d in self.work if d['id']==i); base=s['base'] if s['derived'] and s['base'] else s['name']
        n=derive_name(base,[d['name'] for d in self.in_(s['style'])])
        if n is None: return None,'V-95'
        c=copy.deepcopy(s); c.update(name=n,derived=True,base=base,id=self.nid()); self.work.append(c); self.dirty.add(c['id']); return c,None
    def rename(self,i,n):
        d=next(x for x in self.work if x['id']==i)
        if d['name']==n: return None
        e=self.check(d['style'],n,i)
        if e: return e
        d.update(name=n,derived=False,base=''); self.dirty.add(i)
    def delete(self,ids):
        k=0
        for i in list(ids):
            d=next((x for x in self.work if x['id']==i),None)
            if not d: continue
            self.work.remove(d); self.dirty.discard(i)
            if self.lib.by_id(i): self.deleted.add(i)
            k+=1
        return k
    def save(self,write_ok=True):
        if self.ro: return 'V-65'
        for d in self.work:
            if d['id'] in self.dirty:
                v=validate(d)
                if v: return v[0]
        if not write_ok: return 'V-63'
        self.lib.defs=[copy.deepcopy(d) for d in self.work]; self.dirty.clear(); self.deleted.clear()
    def filter(self,t):
        r={}
        for s in range(1,6):
            l=[d for d in self.in_(s) if not t or t.lower() in d['name'].lower()]
            if not t or l: r[s]=l
        return r

def gen():
    c=itertools.count(1); return lambda: f"e0000000-0000-0000-0000-{next(c):012d}"
G1='a0000000-0000-0000-0000-000000000001'
def mk(): return Manager(Library(defs=[default_def(id=G1,name='1m')]),gen())

def test_T1_02_new_inherits_secondary_only():
    m=mk(); m.secondary[2]['lw']=0.2; d,e=m.new(2,'A'); assert e is None and d['lw']==0.2 and d['style']==2 and d['id'] in m.dirty
    d3,_=m.new(3,'B'); assert d3['lw']==0.05                          # 不跨样式继承
    m.secondary[2]['lw']=0.3; assert d['lw']==0.2                     # 修改二级不影响已有三级
def test_T1_02_new_default_params_allowed(): assert mk().new(1,'2m')[1] is None
def test_T1_02_name_checks():
    m=mk(); assert m.new(1,'1M')[1]=='V-101' and m.new(1,'a b')[1]=='V-102' and m.new(2,'1m')[1] is None
def test_T1_02_style2_zero_width_blocks_new():
    m=mk(); m.secondary[2].update(lw=0,rw=0); assert m.new(2,'z')[1]=='V-160'
def test_copy_rename_delete_save():
    m=mk(); c,_=m.copy(G1); assert c['name']=='1m_A0' and c['derived']
    c2,_=m.copy(c['id']); assert c2['name']=='1m_A1'                  # 不叠加后缀
    assert m.rename(c['id'],'手动')is None and not c['derived']
    assert m.rename(c['id'],'1M')=='V-101'
    assert m.delete([G1,c2['id']])==2 and m.unsaved
    assert m.save() is None and [d['name'] for d in m.lib.defs]==['手动'] and not m.unsaved
def test_save_failure_keeps_changes():
    m=mk(); m.new(1,'x'); assert m.save(write_ok=False)=='V-63' and m.unsaved and len(m.lib.defs)==1
def test_readonly():
    m=Manager(Library('ReadOnly',[default_def(id=G1)]),gen()); assert m.new(1,'x')[1]=='V-65' and m.save()=='V-65'
def test_T1_05D_search():
    m=mk(); m.new(2,'Road_1m'); m.new(3,'abc'); f=m.filter('1M')
    assert sorted(f)==[1,2] and [d['name'] for d in f[2]]==['Road_1m']
    assert len(m.filter(''))==5
def test_secondary_not_dirty():
    m=mk(); m.secondary[1]['lw']=0.9; assert not m.unsaved           # T1-04 二级修改不触发保存提示
