"""C# 静态检查（无编译器环境下的替代证据）：括号配对、文案编号存在性、状态机名称、scope 键、命名空间与类型引用。"""
import re, json, glob, os, sys
ROOT=os.path.join(os.path.dirname(__file__),'..')
msgs={m['id'] for m in json.load(open(os.path.join(ROOT,'verify','messages.json'),encoding='utf8'))}
flows=json.load(open(os.path.join(ROOT,'src','ElevationScale.Core','Workflow','flows.json'),encoding='utf8'))
def strip(src):
    out=[];i=0;n=len(src)
    while i<n:
        c=src[i]
        if src.startswith('//',i): j=src.find('\n',i); i=n if j<0 else j; continue
        if src.startswith('/*',i): i=src.find('*/',i)+2; continue
        if c=='@' and i+1<n and src[i+1]=='"':
            i+=2
            while i<n:
                if src[i]=='"' and i+1<n and src[i+1]=='"': i+=2; continue
                if src[i]=='"': break
                i+=1
            i+=1; out.append('""'); continue
        if c=='$' and i+1<n and src[i+1]=='"': c='"'; i+=1
        if c=='"':
            i+=1
            while i<n and src[i]!='"':
                if src[i]=='\\': i+=1
                i+=1
            i+=1; out.append('""'); continue
        if c=="'":
            j=i+1
            while j<n and src[j]!="'":
                if src[j]=='\\': j+=1
                j+=1
            i=j+1; out.append("''"); continue
        out.append(c); i+=1
    return ''.join(out)
problems=[]
raw_files=sorted(glob.glob(os.path.join(ROOT,'src','**','*.cs'),recursive=True)+glob.glob(os.path.join(ROOT,'tests','**','*.cs'),recursive=True))
files=[f for f in raw_files if f'{os.sep}obj{os.sep}' not in f and f'{os.sep}bin{os.sep}' not in f]
defined=set()
for f in files:
    s=open(f,encoding='utf8').read(); t=strip(s)
    if '[TECH-API]' in s: problems.append(f'{os.path.relpath(f,ROOT)}: 残留未核对 [TECH-API] 标记')
    for a,b in ['{}','()','[]']:
        if t.count(a)!=t.count(b): problems.append(f'{os.path.relpath(f,ROOT)}: {a}{b} 不配对 {t.count(a)}/{t.count(b)}')
    defined|=set(re.findall(r'\b(?:class|enum|interface|struct)\s+(\w+)',t))
    for m in re.findall(r'(?:Messages\.Format|M)\(\s*"(V-[0-9A-Za-z\-]+)"',s):
        if m not in msgs: problems.append(f'{os.path.relpath(f,ROOT)}: 文案 {m} 不存在')
    for m in re.findall(r'new FlowEngine\("(\w+)"',s)+re.findall(r'base\("(\w+)"',s):
        if m not in flows: problems.append(f'{os.path.relpath(f,ROOT)}: 状态机 {m} 不存在')
    for m in re.findall(r'new ScopeTool\("(\w+)"\)',s):
        if m not in flows['scope_prompts']: problems.append(f'{os.path.relpath(f,ROOT)}: scope 键 {m} 不存在')
# 项目内类型引用检查：new X( / : X / <X> 中以大写开头且非 Bentley/BCL 的类型
bcl=set('Args ArgumentNullException Dictionary List HashSet Stack Exception Func Action Form Panel Button Label TextBox ComboBox CheckBox ListBox ListView TreeView TreeNode ToolTip TableLayoutPanel FlowLayoutPanel SplitContainer ContextMenuStrip ToolStripDropDown ToolStripControlHost SaveFileDialog OpenFileDialog NumericUpDown CheckedListBox ListViewItem DataGridView DataGridViewTextBoxColumn RowStyle ColumnStyle Timer KeyEventArgs MouseEventArgs IntPtr AssemblyName Pen SolidBrush Font FontFamily GraphicsPath Matrix PrivateFontCollection Bitmap Rectangle Region Size Padding PointF RectangleF Regex XElement XAttribute XDocument XDeclaration StringBuilder StreamReader FormatException ArgumentException InvalidOperationException ArgumentOutOfRangeException FileNotFoundException UnauthorizedAccessException IOException UTF8Encoding DirectoryInfo Random EventHandler Point Color'.split())
bentley=set('LineElement ShapeElement TextElement TextBlock TextBlockProperties ParagraphProperties RunProperties LineStringElement ComplexStringElement CellHeaderElement NamedGroup NamedGroupFlags NamedGroupMemberFlags NamedGroupCollection XAttributeHandlerId ElementId DSegment3d DPoint3d DPoint2d GPArray RedrawElems NotifyMessageDetails ChildElementCollection DgnButtonEvent DgnElementSetTool AddIn Transform DMatrix3d DVector3d SimpleDataTreeNode ElementPropertiesSetter ElementPropertiesGetter CustomItemHost DgnLibIterator TextQueryOptions'.split())
for f in files:
    t=strip(open(f,encoding='utf8').read())
    for m in re.findall(r'new\s+([A-Z]\w+)\s*[({]',t):
        if m not in defined and m not in bcl and m not in bentley: problems.append(f'{os.path.relpath(f,ROOT)}: 未定义类型 {m}')
print('检查文件',len(files),'个；问题',len(problems)); print('\n'.join(sorted(set(problems))))
sys.exit(1 if problems else 0)
