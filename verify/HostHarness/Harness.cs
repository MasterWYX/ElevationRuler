using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using Bentley.GeometryNET;
using Bentley.MstnPlatformNET;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Tools;
using ElevationScale.UI;
using Mstn = Bentley.Interop.MicroStationDGN;

namespace ERHarness
{
    /// <summary>
    /// 在隔离 DGN 副本中按脚本驱动真实宿主：键入、画线、点选、拖框、按键、缩放、读取状态与截图。
    /// 只有进程带 ER_HARNESS_SCRIPT 且活动文件名以 ERTest 开头时才运行，避免误操作用户图纸。
    /// </summary>
    [AddIn(MdlTaskID = "ERHarness")]
    public sealed class HarnessAddin : AddIn
    {
        readonly Queue<string> _script = new Queue<string>();
        readonly Timer _timer = new Timer { Interval = 60 };
        readonly Stopwatch _clock = Stopwatch.StartNew();
        // 下拉弹出后 Process.MainWindowHandle 会变成弹出窗口，由 front 命令固定。
        static IntPtr Main = Process.GetCurrentProcess().MainWindowHandle;
        string _log;
        long _resumeAt;
        Mstn.Application _com;
        string _seedRulerId;

        public HarnessAddin(IntPtr p) : base(p) { }

        public static void Start(string args) { }

        protected override int Run(string[] args)
        {
            // 加载诊断：无论是否带脚本，都在自身目录留一行记录，用于区分“未被宿主加载”与“已加载但未运行”。
            try
            {
                Func<string, string> cfg = n => ConfigurationManager.IsVariableDefined(n) ? ConfigurationManager.GetVariable(n) : "(undefined)";
                File.AppendAllText(Path.Combine(Path.GetDirectoryName(typeof(HarnessAddin).Assembly.Location), "harness-loaded.txt"),
                    $"{DateTime.Now:HH:mm:ss} pid={Process.GetCurrentProcess().Id} script={Environment.GetEnvironmentVariable("ER_HARNESS_SCRIPT") ?? "(unset)"}" +
                    $" homeprefs={cfg("_USTN_HOMEPREFS")} staged={cfg("ER_ROUTE_DFLTDB")} library={cfg("CIMROADS_ELEVATION_SCALEBAR_DEFFILE")}{Environment.NewLine}");
            }
            catch (Exception) { }
            // 验收器自身的任何异常只写日志，不向宿主抛出错误窗口。
            try { return Begin(); }
            catch (Exception ex) { if (_log != null) Log("FATAL " + ex); return 0; }
        }

        int Begin()
        {
            _scriptPath = Environment.GetEnvironmentVariable("ER_HARNESS_SCRIPT");
            if (string.IsNullOrEmpty(_scriptPath) || !File.Exists(_scriptPath)) return 0;
            _log = _scriptPath + ".log";
            // 经 MS_DGNAPPS 加载时图纸可能尚未打开（例如宿主正在等待“没有工作集”确认），待图纸与视图就绪后再开始。
            _timer.Tick += WaitForDrawing;
            _timer.Start();
            return 0;
        }

        string _scriptPath;

        void WaitForDrawing(object sender, EventArgs e)
        {
            bool ready;
            try
            {
                ready = Session.Instance.GetActiveDgnFile() != null && Session.Instance.GetActiveDgnModel() != null &&
                        Session.GetActiveViewport() != null;
            }
            catch (Exception) { ready = false; }
            if (!ready) return;
            try
            {
                var dgn = Session.Instance.GetActiveDgnFile();
                _timer.Tick -= WaitForDrawing;
                string file = dgn.GetFileName();
                if (!Path.GetFileName(file).StartsWith("ERTest", StringComparison.OrdinalIgnoreCase))
                {
                    _timer.Stop();
                    Log("REFUSED " + file);
                    return;
                }
                foreach (var line in File.ReadAllLines(_scriptPath))
                    if (line.Trim().Length > 0 && !line.TrimStart().StartsWith("#")) _script.Enqueue(line.Trim());
                var util = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => a.GetType("Bentley.MstnPlatformNET.InteropServices.Utilities", false)).First(t => t != null);
                _com = (Mstn.Application)util.GetProperty("ComApp").GetValue(null, null);
                Func<string, string> cfg = n => ConfigurationManager.IsVariableDefined(n) ? ConfigurationManager.GetVariable(n) : "(undefined)";
                Log($"START pid={Process.GetCurrentProcess().Id} file={file} uor/m={Model.GetModelInfo().UorPerMeter}");
                Log($"  isolation prefs={cfg("_USTN_HOMEPREFS")} library={cfg("CIMROADS_ELEVATION_SCALEBAR_DEFFILE")}");
                _resumeAt = _clock.ElapsedMilliseconds + 2000;
                _timer.Tick += Step;
            }
            catch (Exception ex)
            {
                _timer.Stop();
                Log("FATAL " + ex);
            }
        }

        void Log(string s) => File.AppendAllText(_log, $"{_clock.ElapsedMilliseconds,7} {s}{Environment.NewLine}");

        void Step(object sender, EventArgs e)
        {
            if (_clock.ElapsedMilliseconds < _resumeAt) return;
            if (_script.Count == 0) { _timer.Stop(); Log("DONE"); return; }
            string line = _script.Dequeue();
            // 模态对话框打开时命令内部会嵌套消息循环，定时器须继续运行才能操作对话框。
            Log("> " + line);
            var sw = Stopwatch.StartNew();
            try { Exec(line); }
            catch (Exception ex)
            {
                var inner = ex.GetBaseException();
                Log("ERROR " + inner.GetType().Name + ": " + inner.Message);
                foreach (string frame in (inner.StackTrace ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Take(8)) Log("    " + frame.Trim());
            }
            if (line.StartsWith("dp") || line.StartsWith("drag") || line.StartsWith("reset")) Log($"  took {sw.Elapsed.TotalMilliseconds:F0} ms");
        }

        static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);

        Mstn.Point3d Pt(string[] a, int i) => _com.Point3dFromXYZ(D(a[i]), D(a[i + 1]), D(a[i + 2]));

        void Exec(string line)
        {
            var a = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string rest = line.Length > a[0].Length ? line.Substring(a[0].Length + 1) : "";
            switch (a[0])
            {
                case "keyin": _com.CadInputQueue.SendKeyin(rest); break;
                case "wait": _resumeAt = _clock.ElapsedMilliseconds + long.Parse(a[1]); break;
                case "dp": { var p = Pt(a, 1); _com.CadInputQueue.SendDataPoint(ref p, ActiveViewIndex); break; }
                case "drag": { var p = Pt(a, 1); var q = Pt(a, 4); _com.CadInputQueue.SendDragPoints(ref p, ref q, ActiveViewIndex); break; }
                case "reset": _com.CadInputQueue.SendReset(); break;
                case "line": AddLine(a); break;
                case "chain": AddChain(a); break;
                case "grid": AddGrid(int.Parse(a[1])); break;
                case "zoom": Zoom(D(a[1])); break;
                case "window": SetWindow(a); break;
                case "key": SendKey((Keys)Enum.Parse(typeof(Keys), a[1])); break;
                case "move": MoveMouse(a); break;
                case "frames": Frames(int.Parse(a[1])); break;
                case "zooms": Zooms(int.Parse(a[1])); break;
                case "sweep": Sweep(a); break;
                case "stats": Stats(); break;
                case "state": State(); break;
                case "hud": Hud(); break;
                case "front": Main = FindMain(); Front(); break;
                case "sdrag": ShiftDrag(a); break;
                case "forms": Forms(); break;
                case "rulers": Rulers(); break;
                case "ruler-data":
                    foreach (var record in RulerHost().EnumerateRulers(Model.ModelName).Where(r => r.Instance != null))
                    {
                        var r = record.Instance;
                        Log(FormattableString.Invariant($"  ruler-data {record.GroupName} axis={r.Axis} start={string.Join(",", r.Start)} end={string.Join(",", r.End)} c0={r.C0:R} e0={r.E0:R} k={r.K:R} smallEnd={Formulas.Elevation(r.CMin, r.C0, r.E0, r.K):R}"));
                    }
                    break;
                case "seedruler": SeedRuler(a.Length > 2 ? D(a[1]) : 10000, a.Length > 2 ? D(a[2]) : 100); break;
                case "mkruler": MakeRuler(a[1], D(a[2]), D(a[3]), D(a[4])); break;
                case "try-create": TryCreate(D(a[1]), D(a[2]), D(a[3])); break;
                case "layer": LayerDump(a[1]); break;
                case "assert-layer": AssertLayer(a); break;
                case "assert-centerline": AssertCenterline(uint.Parse(a[1]), int.Parse(a[2]), uint.Parse(a[3])); break;
                case "screen-if-front": if (GetForegroundWindow() == Main) ScreenShot(a[1]); else Log("  skipped: test window is not foreground"); break;
                case "assert-np": AssertNp(D(a[1])); break;
                case "np-set": NpSet(a[1], D(a[2])); break;
                case "assert-seed": AssertSeed(D(a[1]), D(a[2]), D(a[3])); break;
                case "assert-seed-deleted":
                    if (_seedRulerId == null || RulerHost().EnumerateRulers(Model.ModelName).Any(r => r.Instance?.InstanceId == _seedRulerId))
                        throw new InvalidOperationException("seed ruler was not deleted");
                    Log("PASS seed ruler deleted");
                    break;
                case "assert-exited":
                    if (Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.FlowToolBase").IsInstanceOfType(Tool()))
                    {
                        State();
                        throw new InvalidOperationException("plugin tool is still active");
                    }
                    Log("PASS plugin tool exited");
                    break;
                case "assert-tool":
                    if (Tool()?.GetType().Name != rest)
                    {
                        State();
                        throw new InvalidOperationException("unexpected active tool, expected " + rest);
                    }
                    Log("PASS active tool " + rest);
                    break;
                case "assert-manager-open":
                    if (!Mine().OfType<ManagerForm>().Any(f => f.Visible))
                        throw new InvalidOperationException("manager is not open");
                    Log("PASS manager open");
                    break;
                case "close-manager": Mine().OfType<ManagerForm>().Single().Close(); break;
                case "view-rightclick":
                    var view = ViewHandle();
                    GetClientRect(view, out var rect);
                    var xy = (IntPtr)(((rect.Bottom / 2) << 16) | ((rect.Right / 2) & 0xffff));
                    PostMessage(view, 0x0204, (IntPtr)2, xy);
                    PostMessage(view, 0x0205, IntPtr.Zero, xy);
                    break;
                case "click": ClickButton(rest); break;
                case "combo": SetCombo(rest); break;
                case "pick": ClickPicker(rest); break;
                case "pick-definition":
                {
                    var picker = Mine().SelectMany(All).OfType<DefinitionTreePicker>().Single();
                    var provider = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.LibraryProvider");
                    var library = (ElevationScale.Core.Library.DefinitionLibrary)provider
                        .GetProperty("Current", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                    var selected = library.Definitions.Single(d => d.Name == rest);
                    typeof(DefinitionTreePicker).GetMethod("Commit", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(picker, new object[] { selected });
                    var actual = (RulerDefinition)Member(Controller(), "Definition");
                    Log($"  {(actual.DefinitionId == selected.DefinitionId ? "PASS" : "FAIL")} pick-definition '{actual.Name}' template='{actual.ElementTemplate}'");
                    break;
                }
                case "type": TypeText(rest); break;
                case "picker": PickerState(); break;
                case "lines": Lines(int.Parse(a[1])); break;
                case "layerbench": LayerBench(); break;
                case "level-scan": LevelScan(); break;
                case "assert-stage-plugin":
                    foreach (var name in new[] { "ElevationScale.Ord", "ElevationScale.Core", "ElevationScale.UI" })
                    {
                        var assembly = AppDomain.CurrentDomain.GetAssemblies().LastOrDefault(x => x.GetName().Name == name);
                        if (assembly == null && name == "ElevationScale.UI") { Log("  assert-stage-plugin ElevationScale.UI not loaded by this script"); continue; }
                        string loaded = assembly?.Location ?? "(not loaded)";
                        bool here = assembly != null && string.Equals(Path.GetDirectoryName(loaded), Path.GetDirectoryName(typeof(HarnessAddin).Assembly.Location), StringComparison.OrdinalIgnoreCase);
                        Log($"  {(here ? "PASS" : "FAIL")} assert-stage-plugin {loaded}");
                    }
                    break;
                case "assert-layers": AssertLayers(int.Parse(a[1])); break;
                case "assert-layers-all": AssertLayersAll(); break;
                case "arc": AddArc(D(a[1]), D(a[2]), D(a[3])); break;
                case "assert-geometryless": AssertGeometryless(int.Parse(a[1])); break;
                case "assert-excluded":
                {
                    int excluded = ((Tool2Controller)Controller()).Candidates.Count(c => c.ManuallyExcluded);
                    Log($"  {(excluded == int.Parse(a[1]) ? "PASS" : "FAIL")} assert-excluded expected={a[1]} actual={excluded}");
                    break;
                }
                case "click-geometryless": ClickGeometryless(a[1]); break;
                case "pick-layer": PickLayer(rest); break;
                case "assert-on-layer":
                {
                    // assert-on-layer 图层 图元类型 数量：活动 Model 中位于该图层的该类型图元数量（转换前后对照，确认未被改动）。
                    var cache = Model.GetLevelCache();
                    int n = Graphics().Count(el =>
                    {
                        if (el.ElementType.ToString() != a[2]) return false;
                        var lh = cache.GetLevel(el.LevelId);
                        return lh != null && lh.IsValid && string.Equals(lh.Name, a[1], StringComparison.OrdinalIgnoreCase);
                    });
                    Log($"  {(n == int.Parse(a[3]) ? "PASS" : "FAIL")} assert-on-layer layer={a[1]} type={a[2]} expected={a[3]} actual={n}");
                    break;
                }
                case "find-layer":
                {
                    // 只读：列出各 Model 中位于该图层的图元数量与类型，用于确定回放用户操作时应激活的 Model。
                    var ordHost = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Host.OrdHost");
                    object hostObj = ordHost.GetProperty("Instance").GetValue(null);
                    var resolveModel = ordHost.GetMethod("ResolveModel", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    foreach (ModelDescriptor m in (System.Collections.IEnumerable)hostObj.GetType().GetMethod("EnumerateModelDescriptors").Invoke(hostObj, null))
                    {
                        var dm = (DgnModel)resolveModel.Invoke(null, new object[] { m.Name });
                        if (dm == null) continue;
                        var cache = dm.GetLevelCache();
                        var types = new SortedDictionary<string, int>(StringComparer.Ordinal);
                        foreach (Element el in dm.GetGraphicElements())
                        {
                            if (el == null || el.IsDeleted) continue;
                            var lh = cache.GetLevel(el.LevelId);
                            if (lh == null || !lh.IsValid || !string.Equals(lh.Name, rest, StringComparison.OrdinalIgnoreCase)) continue;
                            string type = el.ElementType.ToString();
                            types[type] = types.TryGetValue(type, out int n) ? n + 1 : 1;
                        }
                        Log($"  find-layer '{rest}' model='{m.Name}' 3d={m.Is3D} active={(m.Name == Model.ModelName)} elements=[{string.Join(", ", types.Select(kv => kv.Key + ":" + kv.Value))}]");
                    }
                    break;
                }
                case "break-tool":
                {
                    // 故障注入：把当前工具的控制器置空，下一次回调必然抛出空引用异常，用于验证工具的异常边界。
                    var tool = Tool() ?? throw new InvalidOperationException("no active tool");
                    var field = tool.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic).First(x => x.FieldType.Name.EndsWith("Controller") && x.GetValue(tool) != null);
                    field.SetValue(tool, null);
                    Log($"  break-tool {tool.GetType().Name}.{field.Name} = null");
                    break;
                }
                case "assert-status":
                {
                    string status = _com.MessageCenter.StatusMessage ?? "";
                    Log($"  {(status.Contains(rest) ? "PASS" : "FAIL")} assert-status contains '{rest}' actual='{status}'");
                    break;
                }
                case "mkmodel": MakeModel(a[1], a[2] == "3d"); break;
                case "assert-model":
                    bool modelOk = Model.ModelName == a[1] && Model.Is3d == (a[2] == "3d");
                    Log($"  {(modelOk ? "PASS" : "FAIL")} assert-model expected={a[1]}/{a[2]} actual={Model.ModelName}/{(Model.Is3d ? "3d" : "2d")}");
                    if (!modelOk) { _script.Clear(); Log("FATAL the dedicated test model is not active; remaining commands skipped"); }
                    break;
                case "assert-candidates":
                    int candidateCount = ((ElevationScale.Core.Tools.Tool2Controller)Controller()).Candidates.Count;
                    Log($"  {(candidateCount >= int.Parse(a[1]) ? "PASS" : "FAIL")} assert-candidates count={candidateCount} atLeast={a[1]}");
                    break;
                case "usercfg-redirect": RedirectUserConfig(a[1]); break;
                case "cfg-set":
                    Log($"  cfg-set {a[1]}={a[2]} status={ConfigurationManager.DefineVariable(a[1], a[2], ConfigurationVariableLevel.User)}");
                    break;
                case "mklib": MakeLibraries(a[1]); break;
                case "manager-apply": ManagerApply(a[1], bool.Parse(a[2])); break;
                case "assert-library": AssertLibrary(a[1], int.Parse(a[2])); break;
                case "assert-manager-library": AssertManagerLibrary(a[1], int.Parse(a[2])); break;
                case "assert-manager-layout": AssertManagerLayout(); break;
                case "assert-usercfg": AssertUserConfig(a[1], a[2]); break;
                case "pickbench": PickBench(rest); break;
                case "text": SetText(a[1], a[2]); break;
                case "number":
                    SetText(a[1], a[2]);
                    typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(Find(x => x is TextBox && LabelOf(x) == a[1]), new object[] { new KeyEventArgs(Keys.Enter) });
                    break;
                case "shot": Shot(a[1], a[2]); break;
                case "screen": ScreenShot(a[1]); break;
                case "select": SelectAll(); break;
                case "count": Log("elements=" + Graphics().Count() + " selected=" + SelectionSetManager.NumSelected()); break;
                case "civil": Civil(); break;
                case "civilmark": CivilMark(); break;
                case "civil-at": CivilAt(D(a[1]), D(a[2])); break;
                case "assert-civil": AssertCivil(D(a[1]), D(a[2]), bool.Parse(a[3])); break;
                case "assert-civil-type": AssertCivilType((MSElementType)Enum.Parse(typeof(MSElementType), a[1]), bool.Parse(a[2])); break;
                case "source": RememberSource(a[1], D(a[2]), D(a[3])); break;
                case "assert-source": AssertSource(a[1], bool.Parse(a[2])); break;
                case "forget-civil":
                    var candidates = ((ElevationScale.Core.Tools.Tool2Controller)Controller()).Candidates;
                    int ruled = candidates.Count(c => c.IsCivil);
                    foreach (var candidate in candidates) candidate.IsCivil = false;
                    Log($"  {(ruled > 0 ? "PASS" : "FAIL")} cleared Civil snapshot for deletion-boundary test; ruledBefore={ruled}");
                    break;
                case "ruler-count": _rulerCount = RulerHost().EnumerateRulers(Model.ModelName).Count(); break;
                case "assert-created":
                    int created = RulerHost().EnumerateRulers(Model.ModelName).Count() - _rulerCount;
                    Log($"  {(created == int.Parse(a[1]) ? "PASS" : "FAIL")} assert-created expected={a[1]} actual={created}");
                    break;
                case "assert-stage":
                    string stage = (string)Member(Controller(), "Stage");
                    Log($"  {(stage == a[1] ? "PASS" : "FAIL")} assert-stage expected={a[1]} actual={stage}");
                    break;
                case "colors": Colors(); break;
                default: Log("UNKNOWN"); break;
            }
        }

        static DgnModel Model => Session.Instance.GetActiveDgnModel();
        static IEnumerable<Element> Graphics() => Model.GetGraphicElements().Cast<Element>().Where(x => !x.IsDeleted);

        long _civilMark;
        int _rulerCount;
        readonly Dictionary<string, (long Id, string Geometry, string Classes)> _sources =
            new Dictionary<string, (long, string, string)>();

        static string EcClasses(Element el)
        {
            var names = new List<string>();
            using (var instances = Bentley.DgnPlatformNET.DgnEC.DgnECManager.Manager.GetElementProperties(
                el, Bentley.DgnPlatformNET.DgnEC.ECQueryProcessFlags.SearchAllClasses))
                foreach (var instance in instances)
                    names.Add(instance.ClassDefinition.Schema.Name + ":" + instance.ClassDefinition.Name);
            return string.Join("|", names.OrderBy(n => n, StringComparer.Ordinal));
        }

        void RememberSource(string name, double x, double y)
        {
            var info = Model.GetModelInfo();
            var hits = Graphics().Where(el =>
            {
                if (el.ElementType != MSElementType.Line && el.ElementType != MSElementType.LineString && el.ElementType != MSElementType.ComplexString) return false;
                var cv = CurvePathQuery.ElementToCurveVector(el);
                if (cv == null || !cv.GetStartEnd(out DPoint3d s, out DPoint3d e)) return false;
                return s.Distance(e) / info.UorPerMeter > 1 &&
                    Math.Abs(((s.X + e.X) / 2 - info.GlobalOrigin.X) / info.UorPerMeter - x) < 0.05 &&
                    Math.Abs(((s.Y + e.Y) / 2 - info.GlobalOrigin.Y) / info.UorPerMeter - y) < 0.05;
            }).ToList();
            var hit = hits.Single();
            var source = (long.Parse(hit.ElementId.ToString(), CultureInfo.InvariantCulture), Describe(hit), EcClasses(hit));
            _sources.Add(name, source);
            Log($"  source {name} id={source.Item1} geometry={source.Item2} ec=[{source.Item3}]");
        }

        void AssertSource(string name, bool preserved)
        {
            var source = _sources[name];
            ulong id = (ulong)source.Id;
            var hit = Model.FindElementById(new ElementId(ref id));
            bool exists = hit != null && !hit.IsDeleted;
            bool unchanged = exists && Describe(hit) == source.Geometry && EcClasses(hit) == source.Classes;
            Log($"  {((preserved ? unchanged : !exists) ? "PASS" : "FAIL")} assert-source {name} id={source.Id} expectedPreserved={preserved} exists={exists} unchanged={unchanged}");
            if (exists && !unchanged) Log($"    actual geometry={Describe(hit)} ec=[{EcClasses(hit)}]");
        }

        /// <summary>
        /// 记录 civilmark 之后新增图元上的 Civil 数据：SDK 实体类型、图元上的 EC 实例与关系，以及插件的 Civil 判定结果。
        /// </summary>
        void Civil()
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies().Last(x => x.GetName().Name == "ElevationScale.Ord");
            var isCivil = asm.GetType("ElevationScale.Ord.Tools.OrthoGeometry", true).GetMethod("IsCivilElement");
            var mgr = Bentley.DgnPlatformNET.DgnEC.DgnECManager.Manager;
            using (var con = new Bentley.CifNET.SDK.ConsensusConnection(Model))
            {
                foreach (var el in Graphics().ToList())
                {
                    long id = long.Parse(el.ElementId.ToString(), CultureInfo.InvariantCulture);
                    if (id <= _civilMark) continue;
                    string sdk, ec;
                    try
                    {
                        var ent = Bentley.CifNET.GeometryModel.SDK.FeaturizedModelEntity.CreateFromElement(con, el);
                        var inst = ent?.DgnECInstance;
                        sdk = ent == null ? "sdk=null" : $"sdk={ent.GetType().Name} feature={(string.IsNullOrEmpty(ent.FeatureName) ? "-" : ent.FeatureName)} ecInstance={(inst == null ? "null" : inst.ClassDefinition.Schema.Name + ":" + inst.ClassDefinition.Name)} domain={(ent.DomainObject == null ? "null" : ent.DomainObject.GetType().FullName)}";
                    }
                    catch (Exception ex) { sdk = "sdk-error " + ex.GetBaseException().Message; }
                    try
                    {
                        var parts = new List<string>();
                        using (var col = mgr.GetElementProperties(el, Bentley.DgnPlatformNET.DgnEC.ECQueryProcessFlags.SearchAllClasses))
                        {
                            foreach (var inst in col)
                            {
                                string rel = "";
                                try
                                {
                                    var rs = inst.GetRelationshipInstances();
                                    if (rs != null) rel = "{" + string.Join(",", rs.Cast<object>().Select(r => ((Bentley.ECObjects.Instance.IECInstance)r).ClassDefinition.Name)) + "}";
                                }
                                catch (Exception ex) { rel = "{rel-error " + ex.GetBaseException().GetType().Name + "}"; }
                                parts.Add(inst.ClassDefinition.Schema.Name + ":" + inst.ClassDefinition.Name + rel);
                            }
                        }
                        ec = "ec=[" + string.Join(" | ", parts) + "]";
                    }
                    catch (Exception ex) { ec = "ec-error " + ex.GetBaseException().Message; }
                    Log($"  civil id={id} type={el.ElementType} plugin.IsCivil={isCivil.Invoke(null, new object[] { el })} {sdk} {ec}");
                }
            }
        }

        /// <summary>civil-at x y：列出起终点连线中点位于 (x, y) 的全部线性图元的 EC 类与插件 Civil 判定。坐标单位为米。</summary>
        void CivilAt(double x, double y)
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies().Last(a => a.GetName().Name == "ElevationScale.Ord");
            var isCivil = asm.GetType("ElevationScale.Ord.Tools.OrthoGeometry", true).GetMethod("IsCivilElement");
            var mgr = Bentley.DgnPlatformNET.DgnEC.DgnECManager.Manager;
            var info = Model.GetModelInfo();
            int n = 0;
            foreach (var el in Graphics().ToList())
            {
                if (el.ElementType != MSElementType.Line && el.ElementType != MSElementType.LineString && el.ElementType != MSElementType.ComplexString) continue;
                var cv = CurvePathQuery.ElementToCurveVector(el);
                if (cv == null || !cv.GetStartEnd(out DPoint3d s, out DPoint3d e)) continue;
                double cx = ((s.X + e.X) / 2 - info.GlobalOrigin.X) / info.UorPerMeter, cy = ((s.Y + e.Y) / 2 - info.GlobalOrigin.Y) / info.UorPerMeter;
                if (s.Distance(e) / info.UorPerMeter <= 1 || Math.Abs(cx - x) > 0.05 || Math.Abs(cy - y) > 0.05) continue;
                var parts = new List<string>();
                using (var col = mgr.GetElementProperties(el, Bentley.DgnPlatformNET.DgnEC.ECQueryProcessFlags.SearchAllClasses))
                    foreach (var inst in col) parts.Add(inst.ClassDefinition.Schema.Name + ":" + inst.ClassDefinition.Name);
                Log($"  civil-at ({x},{y}) id={el.ElementId} type={el.ElementType} plugin.IsCivil={isCivil.Invoke(null, new object[] { el })} ec=[{string.Join(" | ", parts)}]");
                n++;
            }
            if (n == 0) Log($"  civil-at ({x},{y}): no line element");
        }

        void CivilMark()
        {
            _civilMark = Graphics().Select(x => long.Parse(x.ElementId.ToString(), CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();
            Log("  civilmark=" + _civilMark);
            var names = typeof(Bentley.DgnPlatformNET.DgnEC.DgnECManager).GetMethods().Where(m => m.Name.IndexOf("Relat", StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(m => m.Name + "(" + string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)) + ")").Distinct();
            Log("  DgnECManager relationship API: " + string.Join("; ", names));
        }

        /// <summary>断言中点位于 (x, y) 的线元的 Civil 判定结果。坐标单位为米。</summary>
        void AssertCivil(double x, double y, bool expected)
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies().Last(a => a.GetName().Name == "ElevationScale.Ord");
            var isCivil = asm.GetType("ElevationScale.Ord.Tools.OrthoGeometry", true).GetMethod("IsCivilElement");
            var info = Model.GetModelInfo();
            Element hit = null;
            foreach (var el in Graphics())
            {
                if (el.ElementType != MSElementType.Line && el.ElementType != MSElementType.LineString && el.ElementType != MSElementType.ComplexString) continue;
                var cv = CurvePathQuery.ElementToCurveVector(el);
                if (cv == null || !cv.GetStartEnd(out DPoint3d s, out DPoint3d e)) continue;
                double cx = ((s.X + e.X) / 2 - info.GlobalOrigin.X) / info.UorPerMeter, cy = ((s.Y + e.Y) / 2 - info.GlobalOrigin.Y) / info.UorPerMeter;
                double len = s.Distance(e) / info.UorPerMeter;
                if (len > 1 && Math.Abs(cx - x) < 0.05 && Math.Abs(cy - y) < 0.05 && (hit == null || el.ElementType == MSElementType.ComplexString)) hit = el;
            }
            if (hit == null) { Log($"  FAIL assert-civil ({x},{y}): no line element found"); return; }
            bool actual = (bool)isCivil.Invoke(null, new object[] { hit });
            Log($"  {(actual == expected ? "PASS" : "FAIL")} assert-civil id={hit.ElementId} type={hit.ElementType} expected={expected} actual={actual}");
        }

        /// <summary>
        /// assert-civil-type 图元类型 true|false：civilmark 之后新建的该类型图元的 Civil 判定都应为给定值。
        /// 交互放置的土木元素端点受捕捉与时序影响，不按坐标定位。
        /// </summary>
        void AssertCivilType(MSElementType type, bool expected)
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies().Last(a => a.GetName().Name == "ElevationScale.Ord");
            var isCivil = asm.GetType("ElevationScale.Ord.Tools.OrthoGeometry", true).GetMethod("IsCivilElement");
            var hits = Graphics().Where(el => el.ElementType == type && long.Parse(el.ElementId.ToString(), CultureInfo.InvariantCulture) > _civilMark).ToList();
            if (hits.Count == 0) { Log($"  FAIL assert-civil-type {type}: no new element of this type"); return; }
            foreach (var el in hits)
            {
                bool actual = (bool)isCivil.Invoke(null, new object[] { el });
                Log($"  {(actual == expected ? "PASS" : "FAIL")} assert-civil-type id={el.ElementId} type={type} expected={expected} actual={actual}");
            }
        }

        /// <summary>记录活动文件色表中 0～7 号色的实际 RGB。</summary>
        void Colors()
        {
            var map = DgnColorMap.GetForFile(Session.Instance.GetActiveDgnFile());
            var ms = typeof(DgnColorMap).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
            Func<object, string> show = v => v is System.Drawing.Color c ? $"({c.R},{c.G},{c.B})" : v is uint u ? "0x" + u.ToString("X8") : v is int n ? "0x" + n.ToString("X8") : Convert.ToString(v);
            Log("  DgnColorMap API: " + string.Join("; ", ms.Select(m => m.ReturnType.Name + " " + m.Name + "(" + string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)) + ")")));
            foreach (var m in ms.Where(m => m.ReturnType != typeof(void) && m.GetParameters().Length == 1 && (m.GetParameters()[0].ParameterType == typeof(int) || m.GetParameters()[0].ParameterType == typeof(uint))))
                Log($"  colors via {m.Name}: " + string.Join("  ", Enumerable.Range(0, 8).Select(i => i + "=" + show(m.Invoke(map, new[] { Convert.ChangeType(i, m.GetParameters()[0].ParameterType) })))));
            foreach (var m in ms.Where(m => m.GetParameters().Length == 0 && m.ReturnType.IsArray))
                Log($"  colors via {m.Name}: " + string.Join("  ", ((Array)m.Invoke(map, null)).Cast<object>().Take(8).Select((v, i) => i + "=" + show(v))));
        }
        static DPoint3d Uor(double x, double y, double z)
        {
            var i = Model.GetModelInfo();
            return new DPoint3d(x * i.UorPerMeter + i.GlobalOrigin.X, y * i.UorPerMeter + i.GlobalOrigin.Y, z * i.UorPerMeter + i.GlobalOrigin.Z);
        }

        static void AddLine(string[] a) =>
            new LineElement(Model, null, new DSegment3d(Uor(D(a[1]), D(a[2]), D(a[3])), Uor(D(a[4]), D(a[5]), D(a[6])))).AddToModel();

        /// <summary>chain x1 y1 x2 y2 x3 y3：创建普通 MicroStation 复合链（两段直线，不带土木规则）。</summary>
        void AddChain(string[] a)
        {
            DPoint3d p1 = Uor(D(a[1]), D(a[2]), 0), p2 = Uor(D(a[3]), D(a[4]), 0), p3 = Uor(D(a[5]), D(a[6]), 0);
            var cv = new CurveVector(CurveVector.BoundaryType.Open);
            cv.Add(CurvePrimitive.CreateLine(new DSegment3d(p1, p2)));
            cv.Add(CurvePrimitive.CreateLine(new DSegment3d(p2, p3)));
            var el = DraftingElementSchema.ToElement(Model, cv, null);
            el.AddToModel();
            Log($"  chain id={el.ElementId} type={el.ElementType}");
        }

        void AddGrid(int n)
        {
            for (int i = 0; i < n; i++)
                new LineElement(Model, null, new DSegment3d(Uor(i * 3, 0, 0), Uor(i * 3, 20, 0))).AddToModel();
            Log("lines=" + n);
        }

        static Viewport View => Session.GetActiveViewport();

        IntPtr ViewHandle()
        {
            Main = FindMain();
            var found = IntPtr.Zero;
            EnumChildWindows(Main, (h, l) =>
            {
                var sb = new System.Text.StringBuilder(64);
                GetClassName(h, sb, 64);
                var title = new System.Text.StringBuilder(64);
                GetWindowTextW(h, title, 64);
                GetWindowThreadProcessId(h, out int pid);
                if (pid == Process.GetCurrentProcess().Id && IsWindowVisible(h) &&
                    (sb.ToString() == "MStnViewport" || title.ToString() == "VpWindow 1"))
                { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            if (found == IntPtr.Zero) throw new InvalidOperationException("test viewport window was not found");
            return found;
        }

        static Type Plugin(string assembly, string type) =>
            AppDomain.CurrentDomain.GetAssemblies().Last(x => x.GetName().Name == assembly).GetType(type, true);

        /// <summary>读取光标提示全文，并核对视图窗口能否被识别为可显示提示的区域。</summary>
        void Hud()
        {
            var hud = Plugin("ElevationScale.UI", "ElevationScale.UI.CursorHud");
            var h = ViewHandle();
            Log($"  hud view={hud.GetMethod("IsViewportWindow").Invoke(null, new object[] { h })} {hud.GetMethod("Describe").Invoke(null, null)}");
        }
        void MoveMouse(string[] a)
        {
            var p = View.RootToView(new[] { Uor(D(a[1]), D(a[2]), D(a[3])) })[0];
            var h = ViewHandle();
            GetClientRect(h, out var client);
            if (p.X < 0 || p.Y < 0 || p.X > client.Right || p.Y > client.Bottom)
                throw new InvalidOperationException($"mouse position ({p.X:F0},{p.Y:F0}) is outside the test viewport {client.Right}x{client.Bottom}");
            if (!PostMessage(h, 0x0200, IntPtr.Zero, (IntPtr)(((int)p.Y << 16) | ((int)p.X & 0xffff))))
                throw new InvalidOperationException("posting mouse movement to the test viewport failed");
            Log($"  posted WM_MOUSEMOVE view=0x{h.ToInt64():X} px=({p.X:F0},{p.Y:F0}); system cursor unchanged");
        }

        /// <summary>真实移动鼠标，由宿主产生动态帧；随后用 stats 读取插件记录的每帧耗时。</summary>
        void Sweep(string[] a)
        {
            var tool = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.FlowToolBase");
            tool.GetField("FrameCount").SetValue(null, 0);
            tool.GetField("FrameTotalMs").SetValue(null, 0.0);
            tool.GetField("FrameMaxMs").SetValue(null, 0.0);
            int n = int.Parse(a[7]);
            var steps = new List<string>();
            for (int i = 0; i <= n; i++)
            {
                double k = (double)i / n;
                steps.Add(string.Format(CultureInfo.InvariantCulture, "move {0} {1} 0", D(a[1]) + (D(a[4]) - D(a[1])) * k, D(a[2]) + (D(a[5]) - D(a[2])) * k));
            }
            var rest = _script.ToList();
            _script.Clear();
            foreach (var s in steps.Concat(rest)) _script.Enqueue(s);
        }

        void Stats()
        {
            var tool = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.FlowToolBase");
            int n = (int)tool.GetField("FrameCount").GetValue(null);
            Log($"  frames={n} avg={(double)tool.GetField("FrameTotalMs").GetValue(null) / Math.Max(1, n):F1} max={tool.GetField("FrameMaxMs").GetValue(null):F1} ms");
        }

        static void Front()
        {
            var h = Main;
            ShowWindow(h, 6); ShowWindow(h, 3); // 最小化再还原，使后台启动的测试窗口可获得前台
            SetForegroundWindow(h);
        }

        void ShiftDrag(string[] a)
        {
            var p = Pt(a, 1); var q = Pt(a, 4);
            keybd_event(0x10, 0, 0, IntPtr.Zero);
            try { Application.DoEvents(); _com.CadInputQueue.SendDataPoint(ref p, ActiveViewIndex); }
            finally { keybd_event(0x10, 0, 2, IntPtr.Zero); }
            if (a.Length > 7) return; // 只落第一角，便于截取框选过程
            _com.CadInputQueue.SendDataPoint(ref q, ActiveViewIndex);
        }

        void SendKey(Keys k)
        {
            var h = ViewHandle();
            // 键盘钩子只响应真实输入；仅在本测试窗口处于前台时发送，避免按键落到其他程序。
            var main = Main;
            if (GetForegroundWindow() != main) { Front(); }
            if (GetForegroundWindow() != main) throw new InvalidOperationException("test window is not foreground");
            SetFocus(h);
            uint ext = k == Keys.Enter || k == Keys.Escape ? 0u : 1u;
            keybd_event((byte)k, 0, ext, IntPtr.Zero);
            keybd_event((byte)k, 0, ext | 2, IntPtr.Zero);
        }

        /// <summary>当前活动视口对应的 COM 视图。图纸保存的视图组不一定只开 1 号视图。</summary>
        Mstn.View ActiveComView() => _com.ActiveDesignFile.Views[ActiveViewIndex];

        /// <summary>数据点、拖框与视图范围都发给同一个视图：当前活动视口（COM 编号从 1 起）。</summary>
        static int ActiveViewIndex => View.ViewNumber + 1;

        void Zoom(double f)
        {
            ActiveComView().Zoom(f);
            ActiveComView().Redraw();
        }

        void SetWindow(string[] a)
        {
            var v = ActiveComView();
            var rot = _com.Matrix3dIdentity(); v.set_Rotation(ref rot);
            var org = _com.Point3dFromXYZ(D(a[1]), D(a[2]), -500); v.set_Origin(ref org);
            var ext = _com.Point3dFromXYZ(D(a[3]) - D(a[1]), D(a[4]) - D(a[2]), 1000); v.set_Extents(ref ext);
            v.Redraw();
            // 核对请求范围的两个角确实落在视口内；否则之后的鼠标位置换算没有意义，直接判失败而不是带着错误坐标继续。
            var px = View.RootToView(new[] { Uor(D(a[1]), D(a[2]), 0), Uor(D(a[3]), D(a[4]), 0) });
            GetClientRect(ViewHandle(), out var client);
            bool applied = px.All(p => p.X >= -2 && p.Y >= -2 && p.X <= client.Right + 2 && p.Y <= client.Bottom + 2);
            Log($"  window view={View.ViewNumber + 1} model={Model.ModelName} 3d={Model.Is3d} client={client.Right}x{client.Bottom} corners=({px[0].X:F0},{px[0].Y:F0})-({px[1].X:F0},{px[1].Y:F0})");
            if (!applied) Log("  FAIL window: the active view does not show the requested area");
        }

        /// <summary>模拟预览中连续缩放：每次缩放后让工具重绘动态预览，记录每次总耗时。</summary>
        void Zooms(int n)
        {
            var ms = new List<double>();
            for (int i = 0; i < n; i++)
            {
                var sw = Stopwatch.StartNew();
                Zoom(i % 2 == 0 ? 0.8 : 1.25);
                CallDynamics(i);
                ms.Add(sw.Elapsed.TotalMilliseconds);
            }
            Report("zoom", ms);
        }

        void Frames(int n)
        {
            var ms = new List<double>();
            for (int i = 0; i < n; i++)
            {
                var sw = Stopwatch.StartNew();
                CallDynamics(i);
                ms.Add(sw.Elapsed.TotalMilliseconds);
            }
            Report("frame", ms);
        }

        void Report(string what, List<double> ms)
        {
            ms.Sort();
            Log($"  {what} n={ms.Count} median={ms[ms.Count / 2]:F2} p95={ms[(int)(ms.Count * 0.95)]:F2} max={ms.Last():F2} ms");
        }

        static object Tool()
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                foreach (var n in new[] { "Bentley.DgnPlatformNET.DgnPrimitiveTool", "Bentley.DgnPlatformNET.DgnTool" })
                {
                    var m = asm.GetType(n, false)?.GetMethod("GetActivePrimitiveTool", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                    if (m != null) return m.Invoke(null, null);
                }
            return null;
        }

        void CallDynamics(int i)
        {
            var t = Tool() ?? throw new InvalidOperationException("no active tool");
            const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;
            MethodInfo mi = null;
            for (var type = t.GetType(); type != null && mi == null; type = type.BaseType)
                mi = type.GetMethods(F).FirstOrDefault(m => m.Name == "OnDynamicFrame");
            // 宿主事件对象不可构造；线转标尺等不依赖鼠标坐标的预览可直接以空事件计时。
            mi.Invoke(t, new object[] { null });
        }

        static object Member(object x, string n) =>
            x == null ? null : x.GetType().GetProperty(n)?.GetValue(x, null) ?? x.GetType().GetField(n)?.GetValue(x);

        void State()
        {
            var t = Tool();
            Log($"  tool={t?.GetType().Name ?? "null"} status='{_com.MessageCenter.StatusMessage}' prompt='{_com.MessageCenter.StatusPrompt}'");
            if (t == null) return;
            foreach (var f in t.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Where(x => x.FieldType.Name.EndsWith("Controller")))
            {
                object c = f.GetValue(t);
                if (c == null) continue;
                string Get(string p) { var v = Member(c, p); return v is System.Collections.ICollection l ? l.Count.ToString() : v?.ToString(); }
                Log($"  {c.GetType().Name} stage={Get("Stage")} mode={Get("Mode")} axis={Get("LockedAxis") ?? Get("AxisMode")} cand={Get("Candidates")} sel={Get("SelectedRulers") ?? Get("Selected")} scope={Get("Scope")}");
            }
        }

        static IEnumerable<Control> All(Control c) => new[] { c }.Concat(c.Controls.Cast<Control>().SelectMany(All));
        static List<Form> Mine() => Application.OpenForms.Cast<Form>().Where(f => f.GetType().FullName.StartsWith("ElevationScale")).Reverse().ToList();

        void Forms()
        {
            foreach (var f in Mine())
            {
                Log($"  FORM {f.GetType().Name} '{f.Text}' visible={f.Visible} client={f.ClientSize.Width}x{f.ClientSize.Height} parent={f.Parent?.GetType().Name} {f.Parent?.ClientSize}");
                foreach (var c in All(f).Skip(1).Where(x => x.Controls.Count == 0 || x is DataGridView || x is ComboBox))
                    Log($"    {c.GetType().Name}:'{(c is ComboBox ? "[" + c.Text + "]" : c.Text)}' {c.Bounds.X},{c.Bounds.Y} {c.Width}x{c.Height}{(c.Enabled ? "" : " disabled")}{(c.Visible ? "" : " hidden")}");
            }
        }

        static Control Find(Func<Control, bool> match) =>
            Mine().SelectMany(All).FirstOrDefault(match) ?? throw new InvalidOperationException("control not found");

        void ClickButton(string text)
        {
            var c = Find(x => x is ButtonBase && x.Visible && (x.Text.Contains(text) || x.AccessibleName == text));
            if (c is CheckBox ck) ck.Checked = !ck.Checked;
            else c.BeginInvoke((Action)(() => ((Button)c).PerformClick())); // 可能打开模态窗口，延后触发让脚本继续
        }

        void SetCombo(string text)
        {
            var c = (ComboBox)Find(x => x is ComboBox cb && cb.Items.Cast<object>().Any(o => o.ToString() == text));
            c.SelectedItem = c.Items.Cast<object>().First(o => o.ToString() == text);
        }

        // ---- 搜索下拉：真实鼠标单击展开，真实键盘输入，用于验证焦点与按键在宿主消息循环中是否正常 ----
        SearchPicker _picker;

        void ClickPicker(string label)
        {
            _picker = Mine().SelectMany(All).OfType<SearchPicker>().First(x => x.Visible && LabelOf(x) == label);
            if (GetForegroundWindow() != Main && !OwnForeground()) Front();
            var at = _picker.PointToScreen(new Point(_picker.Width / 2, _picker.Height / 2));
            Cursor.Position = at;
            mouse_event(2, 0, 0, 0, IntPtr.Zero);
            mouse_event(4, 0, 0, 0, IntPtr.Zero);
        }

        static string LabelOf(Control c)
        {
            if (!(c.Parent is TableLayoutPanel t)) return null;
            return t.Controls.OfType<Label>().LastOrDefault(l => t.GetRow(l) == t.GetRow(c) && l.Text.Length > 0)?.Text;
        }

        static bool OwnForeground()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
            return pid == Process.GetCurrentProcess().Id;
        }

        /// <summary>{Enter}、{Down} 等为按键，其余按 Unicode 字符发送，不经过输入法。焦点保持在当前控件。</summary>
        static void TypeText(string text)
        {
            if (!OwnForeground()) throw new InvalidOperationException("test process is not foreground");
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"\{(\w+)\}|."))
            {
                if (m.Groups[1].Success)
                {
                    var k = (Keys)Enum.Parse(typeof(Keys), m.Groups[1].Value);
                    uint ext = k == Keys.Enter || k == Keys.Escape ? 0u : 1u;
                    keybd_event((byte)k, 0, ext, IntPtr.Zero);
                    keybd_event((byte)k, 0, ext | 2, IntPtr.Zero);
                    continue;
                }
                var input = new INPUT[2];
                for (int i = 0; i < 2; i++) input[i] = new INPUT { Type = 1, Scan = m.Value[0], Flags = i == 0 ? 4u : 6u };
                SendInput(2, input, Marshal.SizeOf(typeof(INPUT)));
            }
        }

        void PickerState()
        {
            var list = new List<string>();
            for (var n = _picker.Tree.Nodes.Count > 0 ? _picker.Tree.Nodes[0] : null; n != null && list.Count < 12; n = n.NextVisibleNode)
                list.Add((n == _picker.Tree.SelectedNode ? "*" : "") + n.Text);
            Log($"  picker {LabelOf(_picker)} open={_picker.IsDropDownOpen} value='{_picker.DisplayText}' search='{_picker.SearchBox.Text}' focus={_picker.SearchBox.Focused} total={_picker.Tree.GetNodeCount(true)} [{string.Join(" | ", list)}]");
        }

        /// <summary>最后写入的若干直线的图层、颜色、线宽，用于核对样式来源。</summary>
        void Lines(int count)
        {
            foreach (var el in Graphics().Where(x => x is LineElement).Reverse().Take(count).Reverse())
                using (var g = new ElementPropertiesGetter(el))
                {
                    var level = Session.Instance.GetActiveDgnModel().GetLevelCache().GetLevel(g.Level);
                    Log($"  LINE {(long)el.ElementId} level={(level != null && level.IsValid ? level.Name : "(invalid)")} color={g.Color} weight={g.Weight}");
                }
        }
        void LayerBench()
        {
            var type = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.DgnLineCollector");
            var host = Member(Plugin("ElevationScale.Ord", "ElevationScale.Ord.Host.OrdHost").GetProperty("Instance").GetValue(null), "ActiveModel");
            var w = Stopwatch.StartNew();
            var layers = ((System.Collections.IEnumerable)type.GetMethod("GetUsedLayersWithRefs").Invoke(null, new[] { host })).Cast<string>().ToList();
            Log($"  used layers {layers.Count}: {w.ElapsedMilliseconds} ms");
            var hostObj = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Host.OrdHost").GetProperty("Instance").GetValue(null);
            w.Restart();
            var models = hostObj.GetType().GetMethod("EnumerateModelDescriptors").Invoke(hostObj, null);
            Log($"  models: {w.ElapsedMilliseconds} ms");
            w.Restart();
            var lines = (System.Collections.ICollection)type.GetMethod("CollectInModels").Invoke(null, new[] { new[] { (string)host }, models, new HashSet<string>(new[] { "Default" }) });
            Log($"  collect {lines.Count}: {w.ElapsedMilliseconds} ms");
        }
        /// <summary>
        /// level-scan：只读统计全部 Model 及其已显示参考中图元的图层句柄状态。
        /// 不在无效句柄上读取名称，因此可在会使插件崩溃的图纸上安全运行。
        /// </summary>
        void LevelScan()
        {
            var ord = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Host.OrdHost");
            object host = ord.GetProperty("Instance").GetValue(null);
            var resolve = ord.GetMethod("ResolveModel", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            int invalid = 0;
            _invalidLevelTypes.Clear();
            foreach (ModelDescriptor m in (System.Collections.IEnumerable)host.GetType().GetMethod("EnumerateModelDescriptors").Invoke(host, null))
                ScanLevels((DgnModel)resolve.Invoke(null, new object[] { m.Name }), m.Name, new HashSet<IntPtr>(), ref invalid);
            Log($"  level-scan active={Model.ModelName} invalidHandles={invalid} byElementType=[{string.Join(", ", _invalidLevelTypes.Select(kv => kv.Key + ":" + kv.Value))}]");
        }

        readonly SortedDictionary<string, int> _invalidLevelTypes = new SortedDictionary<string, int>(StringComparer.Ordinal);

        void ScanLevels(DgnModelRef mr, string label, HashSet<IntPtr> visited, ref int total)
        {
            if (mr == null || !visited.Add(mr.GetNative())) return;
            var dm = mr.GetDgnModel();
            if (dm != null)
            {
                var cache = dm.GetLevelCache();
                int count = 0, missing = 0, invalid = 0;
                var samples = new List<string>();
                var invalidTypes = new SortedDictionary<string, int>(StringComparer.Ordinal);
                foreach (Element el in dm.GetGraphicElements())
                {
                    if (el == null || el.IsDeleted) continue;
                    count++;
                    var lh = cache.GetLevel(el.LevelId);
                    if (lh == null) missing++;
                    else if (!lh.IsValid)
                    {
                        invalid++;
                        string type = el.ElementType.ToString();
                        invalidTypes[type] = invalidTypes.TryGetValue(type, out int seen) ? seen + 1 : 1;
                        if (samples.Count < 3) samples.Add($"{(long)el.ElementId}:{el.ElementType}");
                    }
                }
                total += invalid;
                foreach (var kv in invalidTypes) _invalidLevelTypes[kv.Key] = (_invalidLevelTypes.TryGetValue(kv.Key, out int all) ? all : 0) + kv.Value;
                Log($"  levels [{label}] elements={count} nullHandle={missing} invalidHandle={invalid}{(samples.Count > 0 ? " e.g. " + string.Join(", ", samples) : "")}");
            }
            var atts = mr.GetDgnAttachments();
            if (atts == null) return;
            foreach (DgnAttachment att in atts)
                if (att != null && att.IsDisplayed && !att.IsMissingFile && !att.IsMissingModel)
                    ScanLevels(att, label + " > " + (att.LogicalName ?? att.AttachFileName ?? "ref"), visited, ref total);
        }

        /// <summary>assert-layers 最少数量：图层下拉框已填充且宿主仍在运行。</summary>
        void AssertLayers(int atLeast)
        {
            var type = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.DgnLineCollector");
            var layers = ((IEnumerable<string>)type.GetMethod("GetUsedLayersWithRefs").Invoke(null, new object[] { Model.ModelName })).ToList();
            Log($"  {(layers.Count >= atLeast ? "PASS" : "FAIL")} assert-layers model={Model.ModelName} count={layers.Count} atLeast={atLeast}");
        }

        string _testUserCfg;
        string[] _userCfgBefore;

        static string StageDir => Path.GetDirectoryName(typeof(HarnessAddin).Assembly.Location);

        static bool InsideStage(string path) =>
            !string.IsNullOrWhiteSpace(path) &&
            Path.GetFullPath(path).StartsWith(Path.GetFullPath(StageDir).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        static bool SameFile(string a, string b) =>
            !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        static FieldInfo UserConfigOverride =>
            Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.LibraryProvider")
                .GetField("UserConfigFileOverride", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        /// <summary>
        /// usercfg-redirect 文件：宿主的用户配置文件位置无法改向，这里让插件把“写入用户配置”改写到暂存目录中的文件。
        /// 改向不成立时立即中止脚本，保证测试不会写入用户真实的 Personal.ucf。
        /// </summary>
        void RedirectUserConfig(string file)
        {
            var field = UserConfigOverride;
            if (field == null || !InsideStage(file))
            {
                _script.Clear();
                Log("FATAL this plugin build cannot redirect its user-configuration write; script aborted before anything is written");
                return;
            }
            File.WriteAllText(file, "_USTN_USERDESCR = User\r\nMS_DGNAPPS > keep-this-line.dll\r\nCIMROADS_ELEVATION_SCALEBAR_DEFFILE = C:\\old\\library.xml\r\n",
                new System.Text.UTF8Encoding(true));
            field.SetValue(null, file);
            _testUserCfg = file;
            _userCfgBefore = File.ReadAllLines(file);
            Log($"  PASS usercfg-redirect plugin writes {field.GetValue(null)} instead of {ConfigurationManager.GetVariable("_USTN_USERCFG")}");
        }

        /// <summary>mklib 目录：完整库（2 个定义）、按“样式01”导出的文件（1 个分类）、无法解析的文件。</summary>
        void MakeLibraries(string dir)
        {
            Directory.CreateDirectory(dir);
            var utf8 = new System.Text.UTF8Encoding(false);
            var defs = new[]
            {
                new RulerDefinition { DefinitionId = "e0000000-0000-0000-0000-000000000001", StyleNo = 1, Name = "ERTestA" },
                new RulerDefinition { DefinitionId = "e0000000-0000-0000-0000-000000000002", StyleNo = 2, Name = "ERTestB", ElevationStep = 2 },
            };
            string full = Path.Combine(dir, "full.xml");
            File.WriteAllText(full, ElevationScale.Core.Library.DefinitionLibrary.BuildDocument(defs).ToString(), utf8);
            string subset = ElevationScale.Core.Library.DefinitionLibrary.Open(full).Export(null, 1);
            File.WriteAllText(Path.Combine(dir, "subset.xml"), subset, utf8);
            File.WriteAllText(Path.Combine(dir, "broken.xml"), "<Broken><Unclosed>", utf8);
            int categories = System.Xml.Linq.XDocument.Parse(subset).Root.Elements("Category").Count();
            Log($"  {(categories == 1 ? "PASS" : "FAIL")} mklib subset export has {categories} category");
        }

        ManagerForm OpenManager() => Mine().OfType<ManagerForm>().SingleOrDefault(f => f.Visible && !f.IsDisposed);

        void ManagerApply(string file, bool expected)
        {
            if (!InsideStage(UserConfigOverride?.GetValue(null) as string) || !InsideStage(file))
            {
                _script.Clear();
                Log("FATAL manager-apply refused: the plugin's user-configuration write is not redirected to the staging folder");
                return;
            }
            var form = OpenManager() ?? throw new InvalidOperationException("manager is not open");
            var apply = form.GetType().GetMethod("TryApplyLibraryPath");
            if (apply == null) { Log("  FAIL manager-apply: this plugin build has no way to apply a chosen library path"); return; }
            bool actual = (bool)apply.Invoke(form, new object[] { file });
            string notice = form.IsDisposed ? "(manager closed)"
                : ((Label)typeof(ManagerForm).GetField("_notice", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form)).Text;
            Log($"  {(actual == expected ? "PASS" : "FAIL")} manager-apply {Path.GetFileName(file)} expected={expected} actual={actual} notice='{notice}'");
        }

        void AssertLibrary(string file, int count)
        {
            var provider = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.LibraryProvider");
            var lib = (ElevationScale.Core.Library.DefinitionLibrary)provider
                .GetProperty("Current", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            bool ok = SameFile(lib.Path, file) && lib.Definitions.Count == count && lib.State == ElevationScale.Core.Library.LibraryState.Writable;
            Log($"  {(ok ? "PASS" : "FAIL")} assert-library expected={Path.GetFileName(file)}/{count} actual={lib.Path} state={lib.State} definitions={lib.Definitions.Count}");
        }

        void AssertManagerLibrary(string file, int count)
        {
            var form = OpenManager();
            if (form == null) { Log("  FAIL assert-manager-library: manager is not open"); return; }
            var lib = (ElevationScale.Core.Library.DefinitionLibrary)typeof(ManagerForm)
                .GetField("_lib", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
            bool ok = SameFile(lib.Path, file) && lib.Definitions.Count == count;
            Log($"  {(ok ? "PASS" : "FAIL")} assert-manager-library expected={Path.GetFileName(file)}/{count} actual={lib.Path} definitions={lib.Definitions.Count} title='{form.Text}'");
        }

        /// <summary>
        /// assert-manager-layout：右栏每个输入框都在自己的单元格内（否则右侧边框被裁掉并压住分组框线），
        /// 末组框线在面板内，没有水平滚动条。同时记录宿主实际使用的 DPI 与界面字体。
        /// </summary>
        void AssertManagerLayout()
        {
            var form = OpenManager();
            if (form == null) { Log("  FAIL assert-manager-layout: manager is not open"); return; }
            var pane = form.Parameters;
            int[] columns = pane.GetColumnWidths();
            int cellLeft = pane.Padding.Left + columns[0], cellRight = cellLeft + columns[1];
            var outside = pane.AllEditors
                .Where(e => e.Left < cellLeft || e.Right > cellRight || e.Width < e.MinimumSize.Width)
                .Select(e => $"{e.GetType().Name} {e.Left}..{e.Right}").ToList();
            bool lastFrame = pane.VerticalScroll.Visible || pane.JustificationCombo.Bottom + 4 <= pane.ClientSize.Height - 1;
            bool ok = outside.Count == 0 && lastFrame && !pane.HorizontalScroll.Visible
                && cellRight <= pane.ClientSize.Width - pane.Padding.Right;
            Log($"  {(ok ? "PASS" : "FAIL")} assert-manager-layout dpi={form.DeviceDpi} font='{form.Font.Name}' {form.Font.SizeInPoints}pt"
                + $" form={form.Width}x{form.Height} pane={pane.ClientSize.Width}x{pane.ClientSize.Height} columns={columns[0]},{columns[1]}"
                + $" editorCell={cellLeft}..{cellRight} editors={pane.AllEditors.Count} outside=[{string.Join(", ", outside)}]"
                + $" lastFrameInside={lastFrame} vscroll={pane.VerticalScroll.Visible} hscroll={pane.HorizontalScroll.Visible}");
        }

        /// <summary>assert-usercfg 变量 值：暂存的用户配置文件中该变量恰有一行且取值正确，其余各行原样保留，编码不变。</summary>
        void AssertUserConfig(string name, string value)
        {
            var bytes = File.ReadAllBytes(_testUserCfg);
            var lines = File.ReadAllLines(_testUserCfg);
            Func<string, bool> defines = l => l.TrimStart().StartsWith(name, StringComparison.OrdinalIgnoreCase);
            int defined = lines.Count(defines);
            Log($"  {(defined == 1 && lines.Contains(name + " = " + value) ? "PASS" : "FAIL")} assert-usercfg {name} lines={defined} file={_testUserCfg}");
            bool kept = _userCfgBefore != null && _userCfgBefore.Where(l => !defines(l)).SequenceEqual(lines.Where(l => !defines(l))) &&
                        bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            Log($"  {(kept ? "PASS" : "FAIL")} assert-usercfg other {lines.Count(l => !defines(l))} lines unchanged, UTF-8 BOM kept");
        }

        /// <summary>
        /// assert-layers-all：对图纸中每个 Model 调用插件的“已使用图层”收集（含其已显示参考），
        /// 覆盖活动 Model 之外、无效图层句柄更多的 Model。
        /// </summary>
        void AssertLayersAll()
        {
            var ord = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Host.OrdHost");
            object host = ord.GetProperty("Instance").GetValue(null);
            var collect = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.DgnLineCollector").GetMethod("GetUsedLayersWithRefs");
            int models = 0, layers = 0;
            foreach (ModelDescriptor m in (System.Collections.IEnumerable)host.GetType().GetMethod("EnumerateModelDescriptors").Invoke(host, null))
            {
                int n = ((IEnumerable<string>)collect.Invoke(null, new object[] { m.Name })).Count();
                Log($"  layers [{m.Name}] used={n}");
                models++;
                layers += n;
            }
            Log($"  {(models > 1 && layers > 0 ? "PASS" : "FAIL")} assert-layers-all models={models} layerNames={layers}");
        }

        /// <summary>
        /// mkmodel 名称 2d|3d：在图纸副本中新建专用的设计 Model（随后用 MODEL ACTIVE 激活）。
        /// 回归不依赖用户图纸当前活动的是 2D 还是 3D Model。
        /// </summary>
        void MakeModel(string name, bool is3d)
        {
            var dgn = Session.Instance.GetActiveDgnFile();
            var created = dgn.CreateNewModel(out DgnModelStatus status, name, DgnModelType.Normal, is3d, Session.Instance.GetActiveDgnModel());
            Log($"  mkmodel {name} {(is3d ? "3d" : "2d")} status={status} created={(created != null)}");
            if (created == null) { _script.Clear(); Log("FATAL the dedicated test model could not be created; remaining commands skipped"); }
        }

        /// <summary>arc x y r：创建一个圆弧（线转标尺不支持的图元类型，没有直线几何）。</summary>
        void AddArc(double x, double y, double r)
        {
            var info = Model.GetModelInfo();
            var cv = new CurveVector(CurveVector.BoundaryType.Open);
            cv.Add(CurvePrimitive.CreateArc(new DEllipse3d(Uor(x, y, 0), new DVector3d(r * info.UorPerMeter, 0, 0), new DVector3d(0, r * info.UorPerMeter, 0), Angle.FromDegrees(0), Angle.FromDegrees(270))));
            var el = DraftingElementSchema.ToElement(Model, cv, null);
            el.AddToModel();
            Log($"  arc id={el.ElementId} type={el.ElementType}");
        }

        static Element ElementById(long id) => Graphics().FirstOrDefault(x => long.Parse(x.ElementId.ToString(), CultureInfo.InvariantCulture) == id);

        LineCandidate PickedCandidate(Element el)
        {
            var ord = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Host.OrdHost");
            object host = ord.GetProperty("Instance").GetValue(null);
            object models = host.GetType().GetMethod("EnumerateModelDescriptors").Invoke(host, null);
            return (LineCandidate)Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.DgnLineCollector").GetMethod("FromPickedElement")
                .Invoke(null, new object[] { el, Model, models, null, true });
        }

        /// <summary>assert-geometryless 最少数量：当前候选集合中没有直线几何的对象数量及其图元类型。</summary>
        void AssertGeometryless(int atLeast)
        {
            var all = ((Tool2Controller)Controller()).Candidates;
            var bare = all.Where(c => c.SubElements == null || c.SubElements.Count == 0).ToList();   // 不引用新版本才有的成员，便于在旧版本上复现
            var types = bare.Select(c => ElementById(c.SourceElementId)?.ElementType.ToString() ?? "(not in active model)")
                .GroupBy(x => x).Select(g => g.Key + ":" + g.Count());
            Log($"  {(bare.Count >= atLeast ? "PASS" : "FAIL")} assert-geometryless candidates={all.Count} withoutLinearGeometry={bare.Count} atLeast={atLeast} types=[{string.Join(", ", types)}]");
        }

        /// <summary>
        /// click-geometryless 预期返回值：对候选集合中第一个没有直线几何且未被排除的对象再做一次点选。
        /// 用插件自己的点选转换得到命中对象，再走控制器的点选入口，即“再次点击已在候选集中的对象”。
        /// </summary>
        void ClickGeometryless(string expected)
        {
            var ctrl = (Tool2Controller)Controller();
            var target = ctrl.Candidates.FirstOrDefault(c => (c.SubElements == null || c.SubElements.Count == 0) && !c.ManuallyExcluded);
            var el = target == null ? null : ElementById(target.SourceElementId);
            if (el == null) { Log("  FAIL click-geometryless: no such candidate in the active model"); return; }
            var ord = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Host.OrdHost");
            object host = ord.GetProperty("Instance").GetValue(null);
            var models = (IReadOnlyList<ModelDescriptor>)host.GetType().GetMethod("EnumerateModelDescriptors").Invoke(host, null);
            string result = ctrl.ClickLineInSelectionStage(PickedCandidate(el), models);
            Log($"  {(result == expected && target.ManuallyExcluded ? "PASS" : "FAIL")} click-geometryless id={el.ElementId} type={el.ElementType} expected={expected} actual={result} excluded={target.ManuallyExcluded}");
        }

        /// <summary>layer 名称：在工具设置面板的“图层”下拉中选定该图层（与用户选定后提交相同）。</summary>
        void PickLayer(string name)
        {
            var picker = Mine().SelectMany(All).OfType<ListPicker>().First(x => LabelOf(x) == "图层");
            string item = picker.Items.FirstOrDefault(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
            bool listed = item != null;
            if (listed) picker.SelectedItem = item;
            Log($"  {(listed ? "PASS" : "FAIL")} layer '{name}' listed={listed} selected='{picker.SelectedItem}' items=[{string.Join(" | ", picker.Items.Take(20))}]");
        }
        static IntPtr FindMain()
        {
            var found = Main;
            EnumChildWindows(IntPtr.Zero, (h, l) =>
            {
                GetWindowThreadProcessId(h, out int pid);
                var title = new System.Text.StringBuilder(200);
                if (pid != Process.GetCurrentProcess().Id || GetWindowTextW(h, title, 200) == 0 || !title.ToString().StartsWith("ERTest")) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, System.Text.StringBuilder s, int n);
        void PickBench(string query)
        {
            var w = Stopwatch.StartNew();
            _picker.CancelDropDown();
            _picker.OpenDropDown();
            _picker.Tree.Update();
            long open = w.ElapsedMilliseconds;
            var times = new List<string>();
            for (int i = 1; i <= query.Length; i++)
            {
                w.Restart();
                _picker.SearchBox.Text = query.Substring(0, i);
                _picker.Tree.Update();
                times.Add(w.ElapsedMilliseconds.ToString());
            }
            Log($"  bench {LabelOf(_picker)} open={open} ms, per key [{string.Join(",", times)}] ms");
        }
        void SetText(string label, string value)
        {
            var c = Find(x => x is TextBox && LabelOf(x) == label);
            c.Text = value;
        }

        [StructLayout(LayoutKind.Explicit, Size = 40)]
        struct INPUT
        {
            [FieldOffset(0)] public int Type;
            [FieldOffset(10)] public ushort Scan;
            [FieldOffset(12)] public uint Flags;
        }
        [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] i, int size);
        [DllImport("user32.dll")] static extern void mouse_event(uint f, int x, int y, int d, IntPtr e);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        void Shot(string formType, string file)
        {
            var f = Mine().First(x => x.GetType().Name.Contains(formType));
            using (var b = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(b, new Rectangle(Point.Empty, f.Size));
                b.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
            Log($"  saved {f.Width}x{f.Height}");
        }

        void ScreenShot(string file)
        {
            // 宿主按 DPI 虚拟化运行，须临时切换为物理坐标才能截到完整画面。
            var old = SetThreadDpiAwarenessContext((IntPtr)(-4));
            try
            {
                GetWindowRect(ViewHandle(), out var r);
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                if (w <= 0 || h <= 0) throw new InvalidOperationException($"view {ViewHandle()} rect {w}x{h} main {Main}");
                using (var b = new Bitmap(w, h))
                using (var g = System.Drawing.Graphics.FromImage(b))
                using (var small = new Bitmap(1400, 1400 * h / w))
                using (var gs = System.Drawing.Graphics.FromImage(small))
                {
                    g.CopyFromScreen(r.Left, r.Top, 0, 0, b.Size);
                    gs.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    gs.DrawImage(b, 0, 0, small.Width, small.Height);
                    small.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            finally { SetThreadDpiAwarenessContext(old); }
        }

        void SelectAll()
        {
            SelectionSetManager.EmptyAll();
            foreach (var e in Graphics().ToList()) SelectionSetManager.AddElement(e, Model);
            Log("  selected=" + SelectionSetManager.NumSelected());
        }

        static IDgnHost RulerHost() =>
            (IDgnHost)Plugin("ElevationScale.Ord", "ElevationScale.Ord.Host.OrdHost")
                .GetProperty("Instance").GetValue(null, null);

        readonly Dictionary<string, RulerDefinition> _defs = new Dictionary<string, RulerDefinition>();

        /// <summary>
        /// try-create x y0 y1：用线转标尺工具当前选定的标尺定义，经插件的创建服务在活动 Model 中建一条标尺，
        /// 并写出失败原因。转换失败的原因只进消息中心，脚本读不到；此命令用于取得同一原因。
        /// </summary>
        void TryCreate(double x, double y0, double y1)
        {
            var definition = ((Tool2Controller)Controller()).Definition;
            var report = new RulerService(RulerHost()).Create(new[]
            {
                new RulerService.CreateRequest
                {
                    Model = Model.ModelName, Definition = definition, Axis = Axis.Y,
                    Start = new[] { x, y0, 0 }, End = new[] { x, y1, 0 }, C0 = y0, E0 = 0, K = 1, Source = SourceTool.Tool2, Mode = BaseMode.MinPerLine,
                },
            }, out var created);
            Log($"  try-create definition='{definition?.Name}' style={definition?.StyleNo} created={created.Count} details=[{string.Join(" || ", report.Details)}]");
        }

        /// <summary>mkruler 定义键 x y0 y1：创建一条 Y 轴回归标尺；相同定义键的标尺共用同一个 DefinitionID。</summary>
        void MakeRuler(string defKey, double x, double y0, double y1)
        {
            if (!_defs.TryGetValue(defKey, out var definition))
                _defs[defKey] = definition = new RulerDefinition { DefinitionId = Guid.NewGuid().ToString(), Name = "Mark" + defKey, StyleNo = 1 };
            var report = new RulerService(RulerHost()).Create(new[]
            {
                new RulerService.CreateRequest
                {
                    Model = Model.ModelName, Definition = definition, Axis = Axis.Y,
                    Start = new[] { x, y0, 0 }, End = new[] { x, y1, 0 }, C0 = y0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw,
                },
            }, out var created);
            if (created.Count != 1) throw new InvalidOperationException("could not create ruler: " + string.Join("; ", report.Details));
            Log($"  ruler def={defKey} x={x} id={created.Single().InstanceId}");
        }

        static IEnumerable<Element> Leaves(Element el)
        {
            if (el == null) yield break;
            if (el is CellHeaderElement)
            {
                foreach (Element child in el.GetChildren())
                    foreach (var leaf in Leaves(child)) yield return leaf;
            }
            else yield return el;
        }

        /// <summary>读取当前工具某个临时图形层最近一次建立的图元（PreviewLayer / SelectionFrames / ScopeCenterlines 字段）。</summary>
        static List<Element> LayerElements(string field)
        {
            const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var tool = Tool() ?? throw new InvalidOperationException("no active tool");
            object layer = tool.GetType().GetField(field, F)?.GetValue(tool) ?? throw new InvalidOperationException("no layer field " + field);
            // 图元并入预览单元后归单元所有，只能从合并后的单元读取子图元。
            if (layer.GetType().Name == "ScopeCenterlines" &&
                ((System.Collections.ICollection)layer.GetType().GetProperty("Instances").GetValue(layer, null)).Count == 0)
                return new List<Element>();
            if (layer.GetType().Name != "PreviewLayer") layer = layer.GetType().GetField("_layer", F).GetValue(layer);
            return Leaves((Element)layer.GetType().GetField("_merged", F).GetValue(layer)).ToList();
        }

        string Describe(Element el)
        {
            var info = Model.GetModelInfo();
            string pts = "";
            var cv = CurvePathQuery.ElementToCurveVector(el);
            if (cv != null && cv.GetStartEnd(out DPoint3d s, out DPoint3d e))
                pts = string.Format(CultureInfo.InvariantCulture, " {0:0.###},{1:0.###},{2:0.###},{3:0.###}",
                    (s.X - info.GlobalOrigin.X) / info.UorPerMeter, (s.Y - info.GlobalOrigin.Y) / info.UorPerMeter,
                    (e.X - info.GlobalOrigin.X) / info.UorPerMeter, (e.Y - info.GlobalOrigin.Y) / info.UorPerMeter);
            using (var g = new ElementPropertiesGetter(el))
                return $"{el.ElementType} color={g.Color} style={g.LineStyleId} weight={g.Weight}{pts}";
        }

        void LayerDump(string field)
        {
            var list = LayerElements(field);
            Log($"  layer {field}: {list.Count} element(s)");
            foreach (var el in list) Log("    " + Describe(el));
        }

        /// <summary>assert-layer 字段 数量 [颜色 线型 线宽 [x1,y1,x2,y2 ...]]：核对临时图元的数量、样式与端点（米，顺序不限）。</summary>
        void AssertLayer(string[] a)
        {
            var list = LayerElements(a[1]);
            var problems = new List<string>();
            // 数量写作 n+ 表示至少 n 条（测试图中原有标尺也会计入“所有高程标尺”）
            int count = int.Parse(a[2].TrimEnd('+'));
            if (a[2].EndsWith("+") ? list.Count < count : list.Count != count) problems.Add($"count={list.Count}");
            if (a.Length > 5)
            {
                uint color = uint.Parse(a[3]), weight = uint.Parse(a[5]);
                int style = int.Parse(a[4]);
                foreach (var el in list)
                    using (var g = new ElementPropertiesGetter(el))
                        if (g.Color != color || g.LineStyleId != style || g.Weight != weight) problems.Add(Describe(el));
                var actual = list.Select(Describe).Select(d => d.Substring(d.LastIndexOf(' ') + 1)).ToList();
                foreach (var want in a.Skip(6))
                {
                    var w = want.Split(',').Select(D).ToArray();
                    bool found = actual.Any(s =>
                    {
                        var v = s.Split(',').Select(D).ToArray();
                        return v.Length == 4 && (Enumerable.Range(0, 4).All(i => Math.Abs(v[i] - w[i]) < 1e-3) ||
                            (Math.Abs(v[0] - w[2]) < 1e-3 && Math.Abs(v[1] - w[3]) < 1e-3 && Math.Abs(v[2] - w[0]) < 1e-3 && Math.Abs(v[3] - w[1]) < 1e-3));
                    });
                    if (!found) problems.Add("missing " + want);
                }
            }
            Log($"  {(problems.Count == 0 ? "PASS" : "FAIL")} assert-layer {string.Join(" ", a.Skip(1))}" + (problems.Count == 0 ? "" : " -> " + string.Join("; ", problems)));
            if (problems.Count > 0) foreach (var el in list.Take(12)) Log("    " + Describe(el));
        }

        /// <summary>assert-centerline 颜色 线型 线宽：核对 Preview.Centerline 生成的逻辑中心线样式（跟随线、非构造参数高亮与范围标记共用）。</summary>
        void AssertCenterline(uint color, int style, uint weight)
        {
            var inst = RulerHost().EnumerateRulers(Model.ModelName).First(r => r.Instance != null).Instance;
            var el = (Element)Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.Preview")
                .GetMethod("Centerline", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { inst });
            using (var g = new ElementPropertiesGetter(el))
                Log($"  {(g.Color == color && g.LineStyleId == style && g.Weight == weight ? "PASS" : "FAIL")} assert-centerline expected={color}/{style}/{weight} actual={Describe(el)}");
        }

        static object Controller() =>
            Tool()?.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                .Where(x => x.FieldType.Name.EndsWith("Controller")).Select(x => x.GetValue(Tool())).FirstOrDefault(x => x != null)
            ?? throw new InvalidOperationException("no active tool controller");

        /// <summary>assert-np v：非构造参数调整拾取后，控制器与 Tool Settings 的“基准高程”均应为小坐标端的实际高程 v。</summary>
        void AssertNp(double expected)
        {
            double ctrl = Convert.ToDouble(Member(Controller(), "NpBaseElevation"), CultureInfo.InvariantCulture);
            string box = Find(x => x is TextBox && LabelOf(x) == "基准高程(m)").Text;
            string hud = CursorHud.Describe();
            double rounded = double.Parse(expected.ToString("0.000", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            bool ok = Math.Abs(ctrl - expected) < 1e-9 &&
                double.TryParse(box, NumberStyles.Float, CultureInfo.InvariantCulture, out double shown) && Math.Abs(shown - rounded) < 1e-9 &&
                hud.Contains("基准高程=" + expected.ToString("0.000", CultureInfo.InvariantCulture));
            Log($"  {(ok ? "PASS" : "FAIL")} assert-np expected={expected} controller={ctrl.ToString(CultureInfo.InvariantCulture)} toolSettings='{box}' hud='{hud}'");
        }

        /// <summary>np-set 属性 值：直接设置控制器的非构造参数（等同于在 Tool Settings 中提交数值）。</summary>
        void NpSet(string property, double value)
        {
            var c = Controller();
            var pi = c.GetType().GetProperty(property);
            pi.SetValue(c, pi.PropertyType.IsEnum ? Enum.ToObject(pi.PropertyType, (int)value) : Convert.ChangeType(value, pi.PropertyType, CultureInfo.InvariantCulture), null);
            Log($"  np-set {property}={value.ToString(CultureInfo.InvariantCulture)}");
        }

        /// <summary>assert-seed c0 小坐标端高程 K：从 DGN 重新读取回归标尺，核对基准坐标、小坐标端高程与竖向放大倍数。</summary>
        void AssertSeed(double c0, double smallEnd, double k)
        {
            var inst = RulerHost().EnumerateRulers(Model.ModelName).Single(r => r.Instance?.InstanceId == _seedRulerId).Instance;
            double actual = inst.E0 + (inst.CMin - inst.C0) / inst.K;
            bool ok = Math.Abs(inst.C0 - c0) < 1e-9 && Math.Abs(actual - smallEnd) < 1e-9 && Math.Abs(inst.K - k) < 1e-9 && Math.Abs(inst.Length - 5) < 1e-9;
            Log(string.Format(CultureInfo.InvariantCulture, "  {0} assert-seed expected c0={1} smallEnd={2} k={3}; actual c0={4} e0={5} smallEnd={6} k={7} length={8}",
                ok ? "PASS" : "FAIL", c0, smallEnd, k, inst.C0, inst.E0, actual, inst.K, inst.Length));
        }

        void SeedRuler(double c0, double e0)
        {
            var host = RulerHost();
            var definition = new RulerDefinition { DefinitionId = Guid.NewGuid().ToString(), Name = "ResetTest", StyleNo = 1 };
            var issues = DefinitionValidator.Validate(definition);
            if (issues.Count > 0) throw new InvalidOperationException(string.Join("; ", issues));
            var report = new RulerService(host).Create(new[]
            {
                new RulerService.CreateRequest
                {
                    Model = Model.ModelName,
                    Definition = definition,
                    Axis = Axis.Y, Start = new[] { 10000.0, 10000, 0 }, End = new[] { 10000.0, 10005, 0 },
                    C0 = c0, E0 = e0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw,
                },
            }, out var created);
            if (created.Count != 1) throw new InvalidOperationException("could not create regression ruler: " + string.Join("; ", report.Details));
            _seedRulerId = created.Single().InstanceId;
            var seed = host.EnumerateRulers(Model.ModelName).Single(r => r.Instance?.InstanceId == _seedRulerId);
            if (!seed.Assessment.DeleteEligible) throw new InvalidOperationException("seed ruler is not deletable: " + seed.Assessment.Reason);
            Log("  seed ruler=" + _seedRulerId);
        }

        void Rulers()
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies().Last(x => x.GetName().Name == "ElevationScale.Ord");
            Log("  ord=" + asm.Location + " " + asm.ManifestModule.ModuleVersionId);
            object host = asm.GetType("ElevationScale.Ord.Host.OrdHost").GetProperty("Instance").GetValue(null, null);
            var list = (System.Collections.IEnumerable)host.GetType().GetMethod("EnumerateRulers").Invoke(host, new object[] { Model.ModelName });
            foreach (object o in list)
            {
                var facts = Member(o, "Facts"); var ass = Member(o, "Assessment");
                Log($"  RULER {Member(o, "GroupName")} status={Member(ass, "Status")} editable={Member(ass, "Editable")} reason={Member(ass, "Reason")} " +
                    $"members={((ICollection<long>)Member(facts, "CurrentGroupMembers")).Count} refs={((ICollection<long>)Member(facts, "ReferenceMembers")).Count} visible={Member(o, "Visible")}");
            }
        }

        struct RECT { public int Left, Top, Right, Bottom; }
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr SetFocus(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int n);
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
        [DllImport("user32.dll")] static extern void keybd_event(byte k, byte s, uint f, IntPtr x);
    }
}
