"""Python 参照实现：与 C# ElevationScale.Core 一一对应，用于在无 .NET 环境下验证算法与 PRD 条款。"""
import math, re
TOL_AXIS=0.001; MIN_LEN=0.1; T_COL=0.005
def round_away(v,d):
    f=10**d; r=math.floor(abs(v)*f+0.5+1e-9)/f; r=math.copysign(r,v)
    return 0.0 if r==0 else r
def fmt(v,d):
    s=f"{round_away(v,d):.{d}f}"
    return s[1:] if s.startswith('-') and float(s)==0 else s
def elev(c,c0,E0,K): return E0+(c-c0)/K
def coord(E,c0,E0,K): return c0+(E-E0)*K
def auto_axis(dx,dy,dz=0.0,is3d=False):
    p={'X':abs(dx),'Y':abs(dy)}
    if is3d: p['Z']=abs(dz)
    m=max(p.values())
    if m<=1e-12: return None
    cand={a for a,v in p.items() if m-v<=TOL_AXIS+1e-12}
    if len(cand)==1: return cand.pop()
    if {'X','Y'}<=cand: return 'Y'
    return 'Z'
def grid(Emin,Emax,step,eps=1e-9):
    return [n*step for n in range(math.ceil(Emin/step-eps),math.floor(Emax/step+eps)+1)]
def is_odd_label(v,d):
    r=round_away(v,d); return abs(r-round(r))<1e-9 and int(round(r))%2!=0
def all_even_skip(dh,m):
    s=dh*m; return abs(s-round(s))<1e-9 and int(round(s))%2==0
def segments(Emin,Emax,dh,eps=1e-9):
    out=[]; n=math.floor(Emin/dh+eps)
    while n*dh<Emax-eps:
        a=max(n*dh,Emin); b=min((n+1)*dh,Emax)
        if b-a>eps: out.append((n,a,b))
        n+=1
    return out
def build_members(style,lw,rw,Emin,Emax,dh):
    if style!=1 and lw==0 and rw==0: raise ValueError('V-160')
    m=[]
    if not(lw==0 and rw==0): m.append(('outline',(Emin,Emax),(-lw,rw)))
    if style==1: m.append(('center',(Emin,Emax),(0,0)))
    for n,a,b in segments(Emin,Emax,dh):
        ev=n%2==0
        if style==1:
            if ev and lw>0: m.append(('leftBlock',(a,b),(-lw,0)))
            if not ev and rw>0: m.append(('rightBlock',(a,b),(0,rw)))
        elif style==2:
            if ev and lw>0: m.append(('leftLine',(a,b),(-lw/2,-lw/2)))
            if not ev and rw>0: m.append(('rightLine',(a,b),(rw/2,rw/2)))
        elif style==3:
            if not ev: m.append(('fullBlock',(a,b),(-lw,rw)))
        elif style==4:
            if ev: m.append(('midLine',(a,b),(0,0)))
        elif style==5 and ev:
            if lw>0: m.append(('leftBox',(a,b),(-lw,0)))
            if rw>0: m.append(('rightBox',(a,b),(0,rw)))
    return m
LET25=[c for c in 'ABCDEFGHIJKLMNOPQRSTUVWXYZ' if c!='I']
SUFFIXES=[f'_{l}{d}' for l in LET25 for d in range(10)]
NAME_RE=re.compile(r'^[\u4e00-\u9fffA-Za-z0-9_\-]{1,64}$')
def valid_name(n): return bool(NAME_RE.match(n))
def derive_name(base,existing,max_len=64):
    ex={e.lower() for e in existing}
    for s in SUFFIXES:
        b=base[:max_len-len(s)]
        if (b+s).lower() not in ex: return b+s
    return None
def seq_str(i):
    L=2
    while i>=26**L*10**L: i-=26**L*10**L; L+=1
    dig=i%10**L; let=i//10**L; s=''
    for _ in range(L): s=chr(65+let%26)+s; let//=26
    return s+str(dig).zfill(L)
def seq_index(s):
    L=len(s)//2; base=sum(26**k*10**k for k in range(2,L)); let=0
    for ch in s[:L]: let=let*26+ord(ch)-65
    return base+let*10**L+int(s[L:])
def next_instance_name(style,defname,hist_max,occupied):
    i=0 if hist_max is None else seq_index(hist_max)+1
    while True:
        n=f'T{style}_{defname}_{seq_str(i)}'
        if n not in occupied: return n,seq_str(i)
        i+=1
def pick_guid(cands,occupied):
    norm=sorted({c.strip('{}').lower() for c in cands if re.fullmatch(r'\{?[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\}?',c)})
    occ={o.strip('{}').lower() for o in occupied}
    return next((g for g in norm if g not in occ),None)
def shorten_extend(c_fix,c_move,delta=None,c_mouse=None,uor=1e-5):
    sigma=1 if c_move>c_fix else -1; X=abs(c_move-c_fix)
    dY=(c_mouse-c_move)*sigma if delta is None else delta
    s=X+dY; return {'new_move':c_fix+sigma*s,'L':abs(s),'flipped':s<0,'ok':abs(s)>=MIN_LEN-uor}
def break_ruler(cmin,cmax,p1,p2,uor=1e-5):
    cs,ce=min(p1,p2),max(p1,p2)
    if cs<cmin-uor or ce>cmax+uor: return {'err':'V-84'}
    L1,L2=cs-cmin,cmax-ce
    if L1<MIN_LEN-uor or L2<MIN_LEN-uor: return {'err':'V-85','L1':L1,'L2':L2}
    return {'L1':L1,'L2':L2,'seg1':(cmin,cs),'seg2':(ce,cmax)}
def sub(a,b): return [x-y for x,y in zip(a,b)]
def norm(v): return math.sqrt(sum(x*x for x in v))
def ortho(subs,mode,anchor='start',switch=False,is3d=False,t_base=0.001):
    S,E=subs[0][0],subs[-1][-1]
    for se in subs:
        for a,b in zip(se,se[1:]):
            if norm(sub(b,a))<=t_base: return {'err':'V-21-3'}
    for x,y in zip(subs,subs[1:]):
        if norm(sub(y[0],x[-1]))>t_base: return {'err':'V-21-4'}
    d=sub(E,S); Ld=norm(d)
    if Ld<=t_base: return {'err':'V-21-3'}
    u=[x/Ld for x in d]
    for se in subs:
        for p in se:
            w=sub(p,S); t=sum(a*b for a,b in zip(w,u))
            if norm([w[i]-t*u[i] for i in range(len(w))])>T_COL+1e-12: return {'err':'V-21-2'}
    for se in subs:
        for a,b in zip(se,se[1:]):
            if sum(x*y for x,y in zip(sub(b,a),u))<=t_base: return {'err':'V-21-5'}
    ax={'X':0,'Y':1,'Z':2}
    if mode=='auto':
        A=auto_axis(d[0],d[1],d[2] if len(d)>2 else 0,is3d); sgn=1 if d[ax[A]]>=0 else -1
    else: A=mode; sgn=1
    if switch: sgn=-sgn
    lens=[[norm(sub(b,a)) for a,b in zip(se,se[1:])] for se in subs]; total=sum(map(sum,lens))
    dim=len(S); dv=[0.0]*dim; dv[ax[A]]=sgn
    if anchor=='start': base,off=S,0.0
    elif anchor=='end': base,off=E,total
    else: base,off=point_at(subs,lens,total/2),total/2
    org=[base[i]-dv[i]*off for i in range(dim)]; out=[]; acc=0.0
    for se,ls in zip(subs,lens):
        r=[[org[i]+dv[i]*acc for i in range(dim)]]
        for l in ls: acc+=l; r.append([org[i]+dv[i]*acc for i in range(dim)])
        out.append(r)
    return {'axis':A,'sign':sgn,'result':out,'length':total}
def point_at(subs,lens,s):
    acc=0.0
    for se,ls in zip(subs,lens):
        for (a,b),l in zip(zip(se,se[1:]),ls):
            if acc+l>=s-1e-12: t=(s-acc)/l; return [a[i]+(b[i]-a[i])*t for i in range(len(a))]
            acc+=l
    return subs[-1][-1]
def build_template_tree(paths):
    seen=set(); uniq=[]
    for p in paths:
        if p and p not in seen: seen.add(p); uniq.append(p)
    root={}
    for p in uniq:
        node=root; parts=p.split('\\')
        for i,part in enumerate(parts):
            last=i==len(parts)-1
            node=node.setdefault(('leaf' if last else 'grp',part),{'__path__':p} if last else {})
    return root,uniq
# TPL-01：空值含义
def empty_template_meaning(tool): return 'inherit_source' if tool==7 else 'active_style'
