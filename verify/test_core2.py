import itertools, json, copy, pytest
from core2 import *

def gen():
    c=itertools.count(1); return lambda: f"00000000-0000-0000-0000-{next(c):012d}"
G1='a0000000-0000-0000-0000-000000000001'; G2='b0000000-0000-0000-0000-000000000002'

# ---------- EL-02-D/E 定义库状态与工具门控 ----------
def test_EL02D_states():
    assert open_library(None).state=='Missing' and open_library('x',exists=False).msg=='V-60'
    assert open_library('x',is_dir=True).state=='Missing'
    assert open_library('<bad').msg=='V-64'
    assert open_library('<ElevationScaleLibrary><Category name="样式01"/></ElevationScaleLibrary>').state=='Corrupt'
    ok=build_doc([]); assert open_library(ok).state=='Writable' and open_library(ok).empty
    assert open_library(ok,writable=False).msg=='V-65'
def test_EL02D_dup_id_corrupt():
    d1=default_def(id=G1,name='a'); d2=default_def(id=G1,name='b')
    assert open_library(build_doc([d1,d2])).state=='Corrupt'
def test_EL02D_gate_matrix():
    miss,cor,ro,empty=Library('Missing'),Library('Corrupt'),Library('ReadOnly',[default_def(id=G1)]),Library('Writable')
    for t in (2,3,5): assert gate(miss,t)==('Disabled','V-60') and gate(cor,t)==('Disabled','V-64') and gate(empty,t)==('Disabled','V-61') and gate(ro,t)==('Available',None)
    assert gate(empty,1)==('Available',None) and gate(ro,1)[0]=='ReadOnlyBrowse' and gate(cor,1)==('Disabled','V-64')
    assert gate(empty,4,'in')==('Available',None) and gate(empty,4,'cp')==('Available',None)        # 合法空库可入库（T4-IN-09）
    assert gate(ro,4,'in')==('Disabled','V-65') and gate(ro,4,'cp')[0]=='NoWriteOnly'
    assert gate(miss,4,'cp')==('NoWriteOnly','V-60') and gate(cor,4,'cp')==('NoWriteOnly','V-64')     # T4-CP-12
    for t,m in [(4,'se'),(4,'br'),(4,'np'),(4,'od'),(6,None),(8,None),(7,None)]: assert gate(miss,t,m)==('Available',None)
def test_xml_roundtrip():
    d=default_def(id=G1,name='高程_1m',style=3,tpl='Road\\Cut\\Main',ticks='Both',just='LeftTop')
    lib=open_library(build_doc([d])); r=lib.defs[0]
    assert param_key(r)==param_key(d) and r['style']==3 and r['name']=='高程_1m'

# ---------- 3.2 默认值 ----------
def test_T1PAR_defaults():
    d=default_def(); assert (d['step'],d['lw'],d['rw'],d['tpl'],d['ticks'],d['tm'],d['ltl'],d['labels'],d['lm'],d['ldist'],d['dec'],d['tstyle'],d['th'],d['just'])==\
        (1.0,0.05,0.05,'','Left',1,0.01,'Left',1,0.25,0,'标注',600.0,'RightMiddle')
    assert validate(d)==[]
def test_T1PAR_step_1_5_ticks_2_ok():   # 用户 drawio 场景：Δh=1.5、按倍数创建 2 合法
    assert validate(default_def(step=1.5,tm=2))==[]
def test_T1_11(): assert validate(default_def(style=1,lw=0,rw=0))==[] and 'V-160' in validate(default_def(style=2,lw=0,rw=0))
def test_T1_10_greyed_not_validated(): assert validate(default_def(ticks='None',tm=0,ltl=-1))==[]

# ---------- IE-09 / IE-12 / IE-34 导入与入库 ----------
def test_IE09_existing_and_rename():
    lib=Library(defs=[default_def(id=G1,name='1m')])
    items=merge(lib,[default_def(id=G2,name='1M'),default_def(id=G2,name='1m',lw=0.06)],gen())
    out={i['out'] for i in items}; assert out=={'Existing','Renamed'}
    ren=[i for i in items if i['out']=='Renamed'][0]['res']
    assert ren['name']=='1m_A0' and ren['derived'] and ren['base']=='1m' and ren['id']==G2   # G2 未被占用 → 继承
def test_IE34_guid_occupied_new():
    lib=Library(defs=[default_def(id=G1,name='x')])
    it=merge(lib,[default_def(id=G1,name='y')],gen())[0]
    assert it['out']=='Added' and it['res']['id']=='00000000-0000-0000-0000-000000000001'
def test_IE34_dedupe_and_min_guid():
    lib=Library(); srcs=[default_def(id='{B0000000-0000-0000-0000-000000000009}',name='a'),default_def(id=G1.upper(),name='A')]
    items=merge(lib,srcs,gen()); assert len(items)==2 and items[1]['out']=='Existing' or len(lib.defs)==1
    assert lib.defs[0]['id']==G1      # 同业务键（名称忽略大小写）合并，按字符序取最小
def test_IE34H_order_deterministic():
    a=[default_def(name='b',style=2),default_def(name='a',style=2),default_def(name='z',style=1)]
    l1,l2=Library(),Library(); merge(l1,a,gen()); merge(l2,list(reversed(a)),gen())
    assert [(d['style'],d['name'],d['id']) for d in l1.defs]==[(d['style'],d['name'],d['id']) for d in l2.defs]
    assert [d['name'] for d in l1.defs]==['z','a','b']
def test_IE_NAME_no_suffix_stacking():
    lib=Library(defs=[default_def(id=G1,name='1m'),default_def(id=G2,name='1m_A0',lw=0.07,derived=True,base='1m')])
    it=merge(lib,[default_def(name='1m_A0',lw=0.09,derived=True,base='1m')],gen())[0]
    assert it['out']=='Renamed' and it['res']['name']=='1m_A1'
def test_T1IE03_unknown_category(): assert merge(Library(),[default_def(style=0)],gen())[0]['out']=='UnknownCategory'
def test_IE12_exhausted():
    from core import SUFFIXES
    lib=Library(defs=[default_def(name='x',id=G1)]+[default_def(name='x'+s,lw=0.2) for s in SUFFIXES])
    assert merge(lib,[default_def(name='x',lw=0.3)],gen())[0]['out']=='SuffixExhausted'

# ---------- 几何：刻度、标注（F-16～F-20、T1-09、SG-24） ----------
def labels(m,side='LeftLabel'): return [x['text'] for x in m if x['role']==side]
def test_F16_F17_independent():
    d=default_def(step=1.5,tm=2,lm=1,ticks='Left'); m=build(d,0,9,0,0,1)
    assert [x['E'] for x in m if x['role']=='LeftTick']==[0,3,6,9]
    assert labels(m)==['0','2','3','5','6','8','9']
def test_F01_K_scaling():
    d=default_def(); m=build(d,100,110,100,20,2)          # K=2：10 m 轴向 = 5 m 高差
    assert labels(m)==['20','21','22','23','24','25'] and [x['c'] for x in m if x['role']=='LeftLabel'][1]==102
def test_T1_09_both_mirror():
    m=build(default_def(labels='Both',just='LeftMiddle'),0,2,0,0,1)
    assert {x['just'] for x in m if x['role']=='RightLabel'}=={'LeftMiddle'} and {x['just'] for x in m if x['role']=='LeftLabel'}=={'RightMiddle'}
def test_SG24_tick_from_center_when_zero_width():
    m=build(default_def(lw=0,rw=0),0,2,0,0,1)
    assert [x['v0'] for x in m if x['role']=='LeftTick']==[0,0,0] and 'Outline' not in [x['role'] for x in m]
def test_odd_hidden_flags():
    m=build(default_def(),0,4,0,0,1,odd=True)
    assert [(x['text'],x['hidden']) for x in m if x['role']=='LeftLabel']==[('0',True),('1',False),('2',True),('3',False),('4',True)]

# ---------- 实例与 INC ----------
def inst(**kw):
    d=default_def(id=G1); i=make_instance(d,'Y',[5,0,0],[5,10,0],0,0,1,0,'c0000000-0000-0000-0000-000000000001'); i.update(kw); return with_members(i)
def ids(i): return [e for e,_ in i['members']]
def test_INC_complete():
    i=inst(); a=assess('Ok',i,ids(i),ids(i)); assert a['status']=='Complete' and editable(a)
def test_INC_I1_I3_I4_I6_I7_I8():
    i=inst(); L=ids(i)
    assert assess('Ok',i,L[1:],L[1:])['flags']=={'I-1'}
    assert assess('Ok',i,L+[999],L+[999])['flags']=={'I-3'}
    a=assess('Ok',i,[],[]); assert 'I-4' in a['flags']
    a=assess('Ok',i,L,L,refm=[L[0]]); assert 'I-6' in a['flags'] and L[0] not in a['safe']
    a=assess('Ok',i,L[1:],L); assert a['flags']=={'I-7'} and L[0] not in a['safe']
    j=copy.deepcopy(i); j['members']=j['members'][:-1]; assert 'I-8' in assess('Ok',j,ids(j),ids(j))['flags']
def test_INC_odd_hidden_not_incomplete():
    i=inst(odd=True); i=with_members(i); assert assess('Ok',i,ids(i),ids(i))['status']=='Complete'
def test_I3_safe_intersection_and_lock():
    i=inst(); L=ids(i); a=assess('Ok',i,L+[999],L+[999],locked=[999]); assert 999 not in a['safe'] and not a['locked']   # 外部锁定图元不使整条锁定
    assert assess('Ok',i,L,L,locked=[L[2]])['locked']
def test_I5():
    assert assess('IdentityUnreliable',None,[],[])['status']=='I-5-A' and assess('SnapshotOnly',None,[],[])['status']=='I-5-B'
    assert not delete_eligible(dict(status='I-5-B',locked=False,ref=False))

# ---------- Tool 4 ----------
def test_T4SE_delta_fixed_flip():
    i=inst(); s,_,n=t4_shorten_extend(i,True,'delta',2); assert s=='Success' and rng(n)==(0,12) and n['id']==i['id']
    assert t4_shorten_extend(i,True,'delta',0)[0]=='NoChange' and t4_shorten_extend(i,True,'fixed',10)[0]=='NoChange'
    s,_,n=t4_shorten_extend(i,True,'delta',-13); assert rng(n)==(-3,0)                 # 翻转至固定端另一侧
    s,_,n=t4_shorten_extend(i,False,'fixed',4); assert rng(n)==(6,10)
    assert t4_shorten_extend(i,True,'delta',-9.95)[1]=='V-76'
def test_T4SE_labels_unchanged_after_extend():   # T4-00：原位置高程不变
    i=inst(E0=20); _,_,n=t4_shorten_extend(i,True,'delta',3)
    assert labels(expected(i))==labels(expected(n))[:len(labels(expected(i)))]
def test_T4BR():
    i=inst(); s,_,a,b=t4_break(i,6,4,'d0000000-0000-0000-0000-000000000002')
    assert rng(a)==(0,4) and rng(b)==(6,10) and a['id']==i['id'] and b['id']!=i['id'] and b['odd']==i['odd']
    assert t4_break(i,0.05,5,'x')[1]=='V-85' and t4_break(i,-1,5,'x')[1]=='V-84'
    s,_,a,b=t4_break(i,5,5,'x'); assert rng(a)==(0,5) and rng(b)==(5,10)               # T4-BR-02 重合
def test_T4OD():
    i=inst(); s,m,n=t4_toggle_odd(i); assert m=='on' and n['odd']
    s,m,n2=t4_toggle_odd(n); assert m=='restore' and not n2['odd']
    j=inst(); j['snap']['lm']=2; assert t4_toggle_odd(j)[1]=='V-88'
    k=inst(); k['snap']['labels']='None'; assert t4_toggle_odd(k)[0]=='Skipped'
def test_T4NP():
    i=inst(); assert t4_np(i,0,1,0)[1]=='V-183'
    s,m,n=t4_np(i,5,2,0.5); assert m=='V-182' and n['s'][0]==5.5 and n['c0']==i['c0'] and rng(n)==rng(i) and n['id']==i['id']
    assert labels(expected(n))[0]=='5'
    assert t4_np(i,0,0,0)[1]=='V-42'
def test_T4CP():
    i=inst(); e=copy.deepcopy(i['snap']); e['lw']=0.08; e['style']=3
    s,n=t4_cp(i,e,False,None); assert n['dirty'] and n['def_id']==G1 and n['snap']['style']==1 and n['snap']['name']=='1m'
    s,n=t4_cp(i,e,True,G2); assert n['def_id']==G2 and not n['dirty']
    assert t4_cp(i,copy.deepcopy(i['snap']),False,None)[0]=='NoChange'

# ---------- Tool 5 ----------
def test_T5_sync():
    i=inst(); lib=Library(defs=[default_def(id=G1)]); assert t5_sync(i,lib)['kind']=='NoChange'
    lib=Library(defs=[default_def(id=G1,lw=0.1)]); assert t5_sync(i,lib)['kind']=='Rebuild'
    lib=Library(defs=[default_def(id=G2,name='1M')]); r=t5_sync(i,lib); assert r['msg']=='V-124' and r['kind']=='DataOnly'
    lib=Library(defs=[default_def(id=G1,style=2)]); assert t5_sync(i,lib)['reason']=='identity_conflict'
    assert t5_sync(i,Library())['msg']=='V-118'
    j=inst(dirty=True); assert t5_sync(j,Library(defs=[default_def(id=G1)]))['kind']=='DataOnly'
    k=inst(odd=True); assert t5_sync(k,Library(defs=[default_def(id=G1)]))['kind']=='Rebuild'
def test_T5_replace():
    i=inst(); assert t5_replace(i,None)['msg']=='V-121'
    assert t5_replace(i,default_def(id=G1))['kind']=='NoChange'                  # T5-10
    assert t5_replace(i,default_def(id=G2,style=3))['kind']=='Rebuild'

# ---------- Tool 6 / 8 ----------
def test_T6_delete_keep_center():
    i=inst(); L=ids(i); a=assess('Ok',i,L+[999],L+[999])
    p=plan_delete(a,i,True,True); assert p['execute'] and 999 not in p['delete'] and p['center']==(i['s'],i['e'])
    assert not plan_delete(a,i,False,True)['execute']
    assert plan_delete(assess('Ok',i,L,L),i,True,False)['center'] is None
    assert not plan_delete(assess('Ok',i,L,L,locked=[L[0]]),i,True,True)['execute']
def test_T8_explode():
    i=inst(odd=True); i=with_members(i); L=ids(i); hidden={L[-1]}
    p=plan_explode(assess('Ok',i,L,L),True,hidden); assert p['delete']==[L[-1]] and L[-1] not in p['ungroup']
def test_F29(): assert f29([('A',True),('A',False),('B',False)])==(2,3,2)

# ---------- 拾取高程（T2-INPUT-11） ----------
@pytest.mark.parametrize('t,v',[(['12.50'],12.5),(['EL=−3.2m'],-3.2),(['1:500'],None),(['K1+200','12'],None),(['高程 8','8.0'],8.0),([],None),(['abc'],None)])
def test_pick(t,v): assert pick_elevation(t)==v

# ---------- 状态机（flows.json） ----------
def test_tool3_flow():
    f=Flow('tool3'); assert f.prompt=='V-150'
    assert f.fire('left_blank')['status']=='V-155' and f.stage=='S1'
    f.fire('left_blank',definition_selected=True); assert f.prompt=='V-151'
    f.fire('left'); assert f.prompt=='V-152'
    assert f.fire('left')['status']=='V-154'
    assert f.fire('left',length_ok=True)['do']=='create' and f.stage=='S2'          # T3-05 连续绘制
    f.fire('left'); f.fire('model_switch'); assert f.stage=='S2'                    # T3-09
    f.fire('right'); assert f.stage=='S1'; assert f.fire('right')['to']=='EXIT'
    assert f.fire('enter')['to'] is None                                            # ENTER-01
def test_tool4_flows():
    f=Flow('tool4_br'); assert f.fire('left')['status']=='V-73'; f.fire('left',editable=True); assert f.prompt=='V-80'
    assert f.fire('left')['status']=='V-84'; f.fire('left',in_range=True)
    assert f.fire('left',in_range=True)['status']=='V-85'; f.fire('left',in_range=True,segments_ok=True); assert f.prompt=='V-82'
    assert f.fire('left')['do']=='execute_clear' and f.stage=='S1'                  # 执行后回到 S1（不退出）
    f=Flow('tool4_np'); f.fire('left',editable=True); assert f.prompt=='V-181'
    assert f.fire('left_blank',unchanged=True)['status']=='V-183' and f.stage=='S1'
    f.fire('left',editable=True); assert f.fire('left_blank')['status']=='V-182'
    f=Flow('tool4_cp'); f.fire('left',editable=True); assert f.fire('left',to_library=True,name_exists=True)['status']=='V-101'
    f.fire('left',to_library=False); assert f.fire('dialog_cancel')['to']=='S1'      # 取消返回 S1，不退出
    f=Flow('tool4_se'); assert f.fire('right')['to']=='EXIT'
    f.fire('left',editable=True); f.fire('right',has_selection=True); assert f.fire('left_blank')['status']=='V-74'
def test_scope_flows():
    f=Flow('scope_all'); assert f.fire('left',exec_set_empty=True)['status']=='EMPTY' and f.stage=='RANGE'
    assert f.fire('left',exec_set_empty=True,incomplete_only=True,needs_dialog=True)['to']=='DLG'
    assert f.fire('dialog_ok')['do']=='execute_recount' and f.stage=='RANGE'        # FLOW-ALL-03
    f.fire('left',needs_dialog=True); assert f.fire('dialog_cancel')['to']=='EXIT'   # FLOW-ALL-04
    f=Flow('scope_all'); assert f.fire('left')['do']=='execute_recount'              # Tool 4/5 无弹窗
    f=Flow('scope_select'); assert f.fire('right')['to']=='EXIT'
    f.fire('left',eligible=True); assert f.fire('right',has_selection=True,exec_set_empty=True)['status']=='EMPTY'
    f.fire('right',has_selection=True); assert f.stage=='S2'; assert f.fire('left',missing_target=True)['status']=='V-121'
    assert f.fire('left')['do']=='execute_clear' and f.stage=='S1'
def test_esc():
    f=Flow('tool4_se'); assert f.fire('esc')['do']=='clear'; f.executing=True; assert f.fire('esc')['do']=='abort_rollback'
def test_flow_prompts_exist():
    msgs={m['id'] for m in json.load(open(os.path.join(HERE,'messages.json'),encoding='utf8'))}
    sp=FLOWS['scope_prompts']; syms={'SCOPE_S1','SCOPE_S2','SCOPE_DLG','SCOPE_ALL','EMPTY'}
    for name,f in FLOWS.items():
        if name.startswith('_') or name=='scope_prompts': continue
        for st in f['stages'].values():
            for p in [st['prompt']]+[r.get('status') for rs in st['on'].values() for r in rs]:
                if p and p.startswith('V-'): assert p in msgs,(name,p)
                elif p: assert p in syms or p.startswith('T'),(name,p)
    for k,v in sp.items():
        if k!='_doc': assert all(x in msgs for x in v.values()),k
def test_no_esc_exit_prompt():
    for m in json.load(open(os.path.join(HERE,'messages.json'),encoding='utf8')):
        assert '选择集为空时右键退出' not in m['text'] and 'ESC退出' not in m['text'].upper().replace(' ','')
def test_v04_text(): 
    assert any(m['id']=='V-04' and m['text'].endswith('左键确认转换') for m in json.load(open(os.path.join(HERE,'messages.json'),encoding='utf8')))

def list_filter(all_, f, sel):
    r=[x for x in all_ if x in sel or not f or f.lower() in x.lower()]
    return r+[s for s in sel if s and s not in r]
def test_LY_filter_keeps_selected():
    assert list_filter(['A1','B2','C3'],'b',['C3'])==['B2','C3']
    assert list_filter(['A1'],'zzz',['A1'])==['A1'] and list_filter(['A1'],'zzz',['Gone'])==['Gone']
