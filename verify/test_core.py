import json,math,os,pytest
from core import *
V=json.load(open(os.path.join(os.path.dirname(__file__),'vectors.json'),encoding='utf8'))
@pytest.mark.parametrize('v,d,s',V['round'])
def test_F19_round(v,d,s): assert fmt(v,d)==s
@pytest.mark.parametrize('x,y,z,is3d,exp',V['auto_axis'])
def test_auto_axis(x,y,z,is3d,exp): assert auto_axis(x,y,z,is3d)==exp
def test_auto_axis_zero(): assert auto_axis(0,0,0,True) is None
@pytest.mark.parametrize('a,b,st,exp',V['grid'])
def test_F16_grid(a,b,st,exp): assert [round(x,9) for x in grid(a,b,st)]==exp
@pytest.mark.parametrize('v,d,exp',V['odd'])
def test_F20_odd(v,d,exp): assert is_odd_label(v,d)==exp
@pytest.mark.parametrize('dh,m,exp',V['even_skip'])
def test_F21(dh,m,exp): assert all_even_skip(dh,m)==exp
def test_F01_F18_roundtrip():
    for E in (-3,0,25,31.5): assert abs(elev(coord(E,100,25,2),100,25,2)-E)<1e-12
@pytest.mark.parametrize('i,s',V['seq'])
def test_T2_EXEC_07_seq(i,s): assert seq_str(i)==s and seq_index(s)==i
def test_T2_EXEC_07_no_reuse():
    assert next_instance_name(1,'1m','AA05',{'T1_1m_AA06'})[0]=='T1_1m_AA07'
    assert next_instance_name(1,'1m',None,set())[0]=='T1_1m_AA00'
@pytest.mark.parametrize('b,ex,exp',V['derive'])
def test_IE12_derive(b,ex,exp): assert derive_name(b,ex)==exp
def test_IE12_capacity():
    assert len(SUFFIXES)==250 and not any('I' in s for s in SUFFIXES)
    assert derive_name('x',[f'x{s}' for s in SUFFIXES]) is None and len(derive_name('n'*64,[]))==64
def test_IE_NAME(): assert valid_name('高程_1m-A') and not valid_name('a b') and not valid_name('x'*65)
def test_IE34C():
    assert pick_guid(['{B0000000-0000-0000-0000-000000000001}','a0000000-0000-0000-0000-000000000001','bad'],['a0000000-0000-0000-0000-000000000001'])=='b0000000-0000-0000-0000-000000000001'
def roles(m): return [r for r,_,_ in m]
def test_SG10(): assert roles(build_members(1,.05,.05,0,3,1))==['outline','center','leftBlock','rightBlock','leftBlock']
def test_SG21():
    assert [(r,e) for r,e,_ in build_members(1,.05,.05,-0.5,1.2,1) if 'Block' in r]==[('rightBlock',(-0.5,0)),('leftBlock',(0,1)),('rightBlock',(1,1.2))]
def test_SG24():
    assert roles(build_members(1,0,0,0,2,1))==['center']
    with pytest.raises(ValueError): build_members(2,0,0,0,2,1)
    assert 'leftBlock' not in roles(build_members(1,0,.05,0,2,1))
def test_SG11_14():
    assert roles(build_members(2,.04,.06,0,2,1))==['outline','leftLine','rightLine']
    assert roles(build_members(3,.05,.05,0,3,1))==['outline','fullBlock']
    assert roles(build_members(4,.05,.05,0,3,1))==['outline','midLine','midLine']
    assert roles(build_members(5,.05,.05,0,1,1))==['outline','leftBox','rightBox']
def test_labels_case():
    es=grid(0,9,1.5)
    assert [fmt(e,0) for e in es]==['0','2','3','5','6','8','9']
    assert [not is_odd_label(e,0) for e in es]==[True,True,False,False,True,True,False]
    assert grid(0,9,3)==[0,3,6,9]
def test_F10():
    r=shorten_extend(0,10,delta=2); assert r['new_move']==12 and r['L']==12
    r=shorten_extend(0,10,c_mouse=7); assert r['new_move']==7 and r['L']==7
    r=shorten_extend(10,0,delta=-13); assert r['flipped'] and r['new_move']==13 and r['L']==3
    assert not shorten_extend(0,10,delta=-9.95)['ok']
def test_F12():
    assert break_ruler(0,10,6,4)=={'L1':4,'L2':4,'seg1':(0,4),'seg2':(6,10)}
    assert break_ruler(0,10,0.05,5)['err']=='V-85' and break_ruler(0,10,-1,5)['err']=='V-84'
def test_ortho_R02():
    r=ortho([[[10,0],[2,1]]],'auto'); assert r['axis']=='X' and r['sign']==-1 and abs(r['result'][0][1][0]-(10-math.hypot(8,1)))<1e-12
    assert ortho([[[10,0],[2,1]]],'auto',switch=True)['sign']==1 and ortho([[[10,0],[2,1]]],'X')['sign']==1
def test_ortho_anchor():
    r=ortho([[[0,0],[3,4],[6,8]]],'X',anchor='mid'); assert abs(r['length']-10)<1e-12 and r['result'][0]==[[-2,4],[3,4],[8,4]]
    assert ortho([[[0,0],[0,5]]],'X',anchor='end')['result'][0]==[[-5,5],[0,5]]
def test_ortho_validity():
    assert ortho([[[0,0],[5,0.006],[10,0]]],'X')['err']=='V-21-2'
    assert ortho([[[0,0],[5,0.005],[10,0]]],'X').get('err') is None
    assert ortho([[[0,0],[0.0005,0],[10,0]]],'X')['err']=='V-21-3'
    assert ortho([[[0,0],[6,0],[4,0],[10,0]]],'X')['err']=='V-21-5'
    assert ortho([[[0,0],[5,0]],[[5.002,0],[10,0]]],'X')['err']=='V-21-4'
def test_template_tree():
    root,u=build_template_tree(['Road\\Cut\\Main','Road\\Fill\\Main','Road\\Cut\\Main',''])
    assert u==['Road\\Cut\\Main','Road\\Fill\\Main']
    rd=root[('grp','Road')]
    assert rd[('grp','Cut')][('leaf','Main')]['__path__']=='Road\\Cut\\Main' and rd[('grp','Fill')][('leaf','Main')]['__path__']=='Road\\Fill\\Main'
def test_TPL01_empty_meaning():
    assert empty_template_meaning(7)=='inherit_source' and all(empty_template_meaning(t)=='active_style' for t in (1,4,6))
