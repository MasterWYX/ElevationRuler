using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using Bentley.GeometryNET;
using Bentley.MstnPlatformNET;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;
using ElevationScale.Ord.Templates;
using ElevationScale.UI;

namespace ElevationScale.Ord.Host
{
    public sealed class OrdHost : IDgnHost
    {
        public static OrdHost Instance { get; } = new OrdHost();

        sealed class TxnMark { public int Pos; public bool Outer; }
        readonly Stack<TxnMark> _marks = new Stack<TxnMark>();
        public volatile bool CancelFlag;

        /// <summary>图形内容版本：任何写入、撤销、切换或显示变化后递增，用于让拾取索引失效。</summary>
        public static int ContentVersion { get; private set; }
        public static void Touch() => ContentVersion++;

        static DgnFile ActiveFile => Session.Instance.GetActiveDgnFile();
        public string DgnKey => ActiveFile?.GetFileName() ?? "";
        public string ActiveModel => Session.Instance.GetActiveDgnModel()?.ModelName ?? "Default";

        internal static DgnModel ResolveModel(string name)
        {
            var active = Session.Instance.GetActiveDgnModel();
            if (string.IsNullOrEmpty(name) || (active != null && string.Equals(name, active.ModelName, StringComparison.Ordinal)))
                return active;
            var file = ActiveFile ?? throw new HostException("当前未打开 DGN 文件");
            var id = file.FindModelIdByName(name);
            var loaded = file.FindLoadedModelById(id);
            if (loaded != null)
            {
                loaded.FillSections(DgnModelSections.GraphicElements | DgnModelSections.ControlElements);
                return loaded;
            }
            var m = file.LoadRootModelById(out StatusInt _, id, true, true, true);
            return m ?? throw new HostException("无法打开 Model：" + name);
        }

        public List<ModelDescriptor> EnumerateModelDescriptors()
        {
            var list = new List<ModelDescriptor>();
            var file = ActiveFile;
            if (file == null) return list;
            int idx = 0;
            foreach (ModelIndex mi in file.GetModelIndexCollection())
            {
                if (mi == null || mi.IsHidden || mi.ScheduledForDeletion) continue;
                if (mi.ModelType == DgnModelType.DgnComponentDefinition) continue;
                idx++;
                var kind = mi.ModelType == DgnModelType.Drawing ? DgnModelKind.Drawing
                         : mi.ModelType == DgnModelType.Sheet ? DgnModelKind.Sheet
                         : DgnModelKind.Design;
                list.Add(new ModelDescriptor
                {
                    InternalId = mi.Id,
                    DisplayIndex = idx,
                    Name = mi.Name,
                    Kind = kind,
                    Is3D = mi.Is3D,
                });
            }
            return list;
        }

        public bool Is3D(string model) => ResolveModel(model).Is3d;
        public double UorMeters(string model) => 1.0 / ResolveModel(model).GetModelInfo().UorPerMeter;

        public bool CanWrite(string model, out string messageId)
        {
            messageId = null;
            if (ActiveFile == null || ActiveFile.IsReadOnly) { messageId = "V-53"; return false; }
            var dm = ResolveModel(model);
            if (dm == null || dm.IsReadOnly) { messageId = "V-54"; return false; }
            return true;
        }

        public void BeginTransaction(string label)
        {
            Touch();
            bool outer = _marks.Count == 0;
            if (outer)
            {
                CancelFlag = false;
                NativeTxn.BeginOuterGroup(label, out int startPos);
                _marks.Push(new TxnMark { Pos = startPos, Outer = true });
            }
            else
            {
                _marks.Push(new TxnMark { Pos = NativeTxn.GetCurrentPos(), Outer = false });
            }
        }

        public void Commit()
        {
            if (_marks.Count == 0) return;
            Touch();
            var m = _marks.Peek();
            if (m.Outer) NativeTxn.CommitOuterGroup();
            _marks.Pop();
        }

        public void Rollback()
        {
            if (_marks.Count == 0) return;
            Touch();
            var m = _marks.Pop();
            if (m.Outer) NativeTxn.RollbackOuterGroup(m.Pos);
            else NativeTxn.CancelToSavepoint(m.Pos);
        }

        public RulerInstance CreateRuler(string model, RulerInstance inst, IList<Member> members, string groupName, IList<string> warnings)
        {
            var dm = ResolveModel(model);
            var n = inst.Clone();
            n.GroupName = groupName;
            n.Members.Clear();
            var builder = new RulerElementBuilder(dm, n);
            var createdElements = new List<Element>();

            try
            {
                foreach (var m in members)
                {
                    var el = builder.Build(m, warnings);
                    string w;
                    if (m.Role == MemberRole.LeftLabel || m.Role == MemberRole.RightLabel)
                        w = RulerElementBuilder.ApplyTemplateSymbologyForLabel(dm, el, n.Snapshot.ElementTemplate, ActiveSettingsApplier.Apply);
                    else
                        w = ElementTemplateService.ApplyForRulerMember(ref el, n.Snapshot.ElementTemplate, model, ActiveSettingsApplier.Apply);

                    if (!string.IsNullOrEmpty(w) && warnings != null && !warnings.Contains(w))
                        warnings.Add(w);
                    if (m.Filled) RulerElementBuilder.ApplyFill(el);
                    // 仅“仅标注奇数高程”可显式隐藏；其余成员强制可见，避免模板/活动设置将成员意外写成不可见。
                    el.IsInvisible = m.OddHidden;
                    if (el.AddToModel() != StatusInt.Success)
                        throw new HostException("图元写入失败：" + m.Role);
                    createdElements.Add(el);
                    n.Members.Add(new MemberRecord(ElementIdUtil.ToLong(el.ElementId), m.Role));
                }

                var g = NamedGroupStore.Create(dm, groupName, n.Members.Select(x => x.ElementId));
                InstanceStore.Write(g, n);
                return n;
            }
            catch
            {
                foreach (var el in createdElements)
                {
                    try { if (!el.IsDeleted) el.DeleteFromModel(); } catch (Exception) { }
                }
                throw;
            }
        }

        public RulerInstance RebuildRuler(string model, RulerInstance inst, IList<Member> members, IList<string> warnings)
        {
            var dm = ResolveModel(model);
            var oldGroup = NamedGroupStore.FindByInstanceId(dm, inst.InstanceId) ?? throw new HostException("找不到标尺 Named Group");
            string targetName = inst.GroupName ?? oldGroup.Name;
            var oldDecoded = InstanceStore.Read(oldGroup).Instance;
            var oldIds = oldDecoded?.Members.Select(m => m.ElementId).ToList() ?? new List<long>();

            DeleteElements(model, oldIds);
            NamedGroupStore.Delete(oldGroup);
            return CreateRuler(model, inst, members, targetName, warnings);
        }

        public void UpdateInstanceData(string model, RulerInstance inst, string newGroupName = null)
        {
            var dm = ResolveModel(model);
            var g = NamedGroupStore.FindByInstanceId(dm, inst.InstanceId) ?? throw new HostException("找不到标尺 Named Group");
            var cur = InstanceStore.Read(g).Instance;
            var n = inst.Clone();
            if (cur != null && n.Members.Count == 0) n.Members = cur.Members;
            if (!string.IsNullOrEmpty(newGroupName) && !string.Equals(g.Name, newGroupName, StringComparison.Ordinal))
            {
                NamedGroupStore.Rename(g, newGroupName);
                n.GroupName = newGroupName;
            }
            InstanceStore.Write(g, n);
        }

        public void SetLabelVisibility(string model, RulerInstance inst, ISet<long> hidden)
        {
            var dm = ResolveModel(model);
            foreach (var m in inst.Members.Where(x => x.Role == MemberRole.LeftLabel || x.Role == MemberRole.RightLabel))
            {
                var el = dm.FindElementById(ElementIdUtil.FromLong(m.ElementId));
                if (el != null && !el.IsDeleted)
                    RulerElementBuilder.SetHidden(el, hidden.Contains(m.ElementId));
            }
            UpdateInstanceData(model, inst);
        }

        public void DeleteElements(string model, IEnumerable<long> ids)
        {
            var dm = ResolveModel(model);
            foreach (var id in (ids ?? Enumerable.Empty<long>()).Distinct().ToList())
            {
                var el = dm.FindElementById(ElementIdUtil.FromLong(id));
                if (el != null && !el.IsDeleted && el.DeleteFromModel() != StatusInt.Success)
                    throw new HostException("删除图元失败：" + id);
            }
        }

        public void RemoveFromModuleGroup(string model, RulerInstance inst, IEnumerable<long> ids)
        {
            var dm = ResolveModel(model);
            var g = NamedGroupStore.FindByInstanceId(dm, inst.InstanceId);
            if (g == null) return;
            foreach (var id in (ids ?? Enumerable.Empty<long>()).ToList())
                NamedGroupStore.RemoveMember(g, dm, id);
        }

        public void DeleteGroupAndData(string model, RulerInstance inst)
        {
            var g = NamedGroupStore.FindByInstanceId(ResolveModel(model), inst.InstanceId);
            if (g != null) NamedGroupStore.Delete(g);
        }

        public void DrawLine(string model, double[] s, double[] e, string template)
        {
            var dm = ResolveModel(model);
            Element line = new LineElement(dm, null, new DSegment3d(RulerElementBuilder.Pt(dm, s), RulerElementBuilder.Pt(dm, e)));
            if (!string.IsNullOrEmpty(template))
                ElementTemplateService.ApplyForPlacement(ref line, template);
            else
                ActiveSettingsApplier.Apply(line);
            if (line.AddToModel() != StatusInt.Success)
                throw new HostException("中心线写入失败");
        }

        public IEnumerable<RulerRecord> EnumerateRulers(string model)
        {
            var dm = ResolveModel(model);
            if (dm == null) yield break;
            var records = new List<RulerRecord>();
            var local = NamedGroupStore.ModuleGroups(dm).Select(g => (Group: g, Data: InstanceStore.Read(g))).ToList();
            var duplicates = new HashSet<string>(local.Where(x => x.Data.Instance != null)
                .GroupBy(x => x.Data.Instance.InstanceId).Where(x => x.Count() > 1).Select(x => x.Key));

            foreach (var item in local)
            {
                var g = item.Group;
                var decoded = item.Data;
                var memberDetails = NamedGroupStore.GetMemberDetails(g, dm);
                if (decoded.Instance != null && duplicates.Contains(decoded.Instance.InstanceId))
                {
                    decoded = new InstanceCodec.DecodeResult
                    {
                        Status = InstanceCodec.DecodeStatus.SnapshotOnly,
                        Snapshot = decoded.Snapshot,
                        Reason = "重复 InstanceID，无法区分原件与复制件，禁止自动修改：" + decoded.Instance.InstanceId,
                    };
                }

                if (decoded.Status == InstanceCodec.DecodeStatus.Ok && decoded.Instance != null)
                    TryReconcileRigidMove(dm, decoded.Instance);

                var facts = BuildFacts(dm, decoded, memberDetails, inRefFile: false);
                var assess = Completeness.Assess(facts);
                var rec = new RulerRecord
                {
                    Model = model,
                    GroupName = g.Name,
                    Facts = facts,
                    Assessment = assess,
                    Visible = EvaluateRulerVisibility(dm, assess),
                };
                if (facts.Data.Instance != null)
                {
                    rec.OddHiddenLabels = new HashSet<long>(
                        facts.Data.Instance.Members
                            .Where(m => (m.Role == MemberRole.LeftLabel || m.Role == MemberRole.RightLabel)
                                     && RulerElementBuilder.IsHidden(dm.FindElementById(ElementIdUtil.FromLong(m.ElementId))))
                            .Select(m => m.ElementId));
                }
                records.Add(rec);
            }

            try
            {
                foreach (DgnAttachment att in dm.GetDgnAttachments())
                {
                    var refModel = att?.GetDgnModel();
                    if (refModel == null) continue;
                    foreach (var rg in NamedGroupStore.ModuleGroups(refModel))
                    {
                        var decoded = InstanceStore.Read(rg);
                        var memberDetails = NamedGroupStore.GetMemberDetails(rg, refModel);
                        var facts = BuildFacts(refModel, decoded, memberDetails, inRefFile: true);
                        var assess = Completeness.Assess(facts);
                        records.Add(new RulerRecord
                        {
                            Model = model,
                            GroupName = rg.Name,
                            Facts = facts,
                            Assessment = assess,
                            Visible = att.IsDisplayed,
                        });
                    }
                }
            }
            catch (Exception) { }

            foreach (var r in records) yield return r;
        }

        static GroupFacts BuildFacts(DgnModel dm, InstanceCodec.DecodeResult decoded, List<(long ElementId, bool IsReference)> memberDetails, bool inRefFile)
        {
            var curSet = new HashSet<long>(memberDetails.Select(x => x.ElementId));
            var refSet = new HashSet<long>(memberDetails.Where(x => x.IsReference).Select(x => x.ElementId));
            var listed = decoded.Instance?.Members.Select(m => m.ElementId) ?? Enumerable.Empty<long>();
            var existing = new HashSet<long>();
            foreach (var id in listed)
            {
                var el = dm.FindElementById(ElementIdUtil.FromLong(id));
                if (el != null && !el.IsDeleted) existing.Add(id);
            }
            var locked = new HashSet<long>();
            foreach (var id in curSet)
            {
                var el = dm.FindElementById(ElementIdUtil.FromLong(id));
                if (el != null && !el.IsDeleted && el.IsEffectivelyLocked(true, true))
                    locked.Add(id);
            }
            return new GroupFacts
            {
                Data = decoded,
                CurrentGroupMembers = curSet,
                ExistingElements = existing,
                ReferenceMembers = refSet,
                LockedElements = locked,
                InReferenceFile = inRefFile,
            };
        }

        static void TryReconcileRigidMove(DgnModel dm, RulerInstance inst)
        {
            try
            {
                var expected = RulerGeometry.Build(inst.Snapshot, inst.Placement);
                if (inst.Members.Count != expected.Count) return;
                var samples = new List<double[]>();
                for (int i = 0; i < inst.Members.Count; i++)
                {
                    var m = expected[i];
                    if (m.Role != MemberRole.Outline && m.Role != MemberRole.Center && m.Role != MemberRole.LeftTick && m.Role != MemberRole.RightTick)
                        continue;
                    var el = dm.FindElementById(ElementIdUtil.FromLong(inst.Members[i].ElementId));
                    if (!(el is DisplayableElement disp) || disp.CalcElementRange(out DRange3d rng) != StatusInt.Success)
                        return;
                    var actualLow = RulerElementBuilder.Meters(dm, rng.Low);
                    var w0 = AxisFrame.ToWorld(inst.Axis, inst.Start, m.C0, m.V0);
                    var w1 = AxisFrame.ToWorld(inst.Axis, inst.Start, m.Role == MemberRole.LeftTick || m.Role == MemberRole.RightTick ? m.C0 : m.C1, m.V1);
                    var expLow = new[] { Math.Min(w0[0], w1[0]), Math.Min(w0[1], w1[1]), Math.Min(w0[2], w1[2]) };
                    samples.Add(new[] { actualLow[0] - expLow[0], actualLow[1] - expLow[1], actualLow[2] - expLow[2] });
                }
                NativeTransformReconciler.TryApplyUniformTranslation(inst, samples, 1e-3);
            }
            catch (Exception) { }
        }

        static bool EvaluateRulerVisibility(DgnModel dm, Assessment assess)
        {
            if (assess.SafeMembers.Count == 0) return false;
            var openViews = new List<ViewportMemberVisibility>();
            ViewGroup activeVg = null;
            try { ViewGroup.FindActiveViewGroup(out activeVg, dm.GetDgnFile()); } catch (Exception) { }

            IntPtr modelPtr = dm.GetNative();
            for (int v = 0; v < 8; v++)
            {
                try
                {
                    if (!NativeTxn.mdlView_isActive(v)) continue;
                    if (NativeTxn.mdlView_getRootModel(v) != modelPtr) continue;
                    var vInfo = activeVg?.GetViewInformation(v);
                    bool anyVisible = false;
                    foreach (var id in assess.SafeMembers)
                    {
                        var el = dm.FindElementById(ElementIdUtil.FromLong(id));
                        if (el == null || el.IsDeleted || el.IsInvisible) continue;
                        var lvl = Levels.Find(dm.GetLevelCache(), el.LevelId);
                        if (lvl != null && (!lvl.Display || lvl.Frozen)) continue;
                        if (vInfo != null && vInfo.GetEffectiveLevelDisplay(out bool effOn, dm, el.LevelId) == ViewInfoStatus.Success && !effOn)
                            continue;
                        anyVisible = true;
                        break;
                    }
                    openViews.Add(new ViewportMemberVisibility { HasAnyDisplayableMember = anyVisible });
                }
                catch (Exception) { }
            }
            return RulerVisibilityEvaluator.IsVisible(assess, openViews);
        }

        public ISet<string> GroupNames(string model) => NamedGroupStore.AllGroupNames(ResolveModel(model));
        public SequenceRegistry LoadSequences() => SequenceStore.Load(ActiveFile);
        public void SaveSequences(SequenceRegistry r) => SequenceStore.Save(ActiveFile, r);

        public void Status(string t)
        {
            if (string.IsNullOrEmpty(t)) return;
            try
            {
                NotificationManager.OutputMessage(new NotifyMessageDetails(
                    OutputMessagePriority.Information, t, t, NotifyTextAttributes.None, OutputMessageAlert.None));
            }
            catch (Exception) { }
        }

        public void Prompt(string t)
        {
            NotificationManager.OutputPrompt(t ?? "");
            CursorHud.SetPrompt(t);
        }

        public void Message(string t)
        {
            if (string.IsNullOrEmpty(t)) return;
            try { MessageCenter.Instance.ShowInfoMessage(t, t, false); }
            catch (Exception) { Status(t); }
        }

        public bool CancelRequested()
        {
            Application.DoEvents();
            return CancelFlag;
        }

        public void Progress(int done, int total) =>
            Status(Messages.Format("V-50a", new Dictionary<string, object> { ["i"] = done, ["总数"] = total }));
    }

    internal static class ActiveSettingsApplier
    {
        /// <summary>批量应用活动样式：同一批图元只读取一次活动设置。</summary>
        internal sealed class Batch : IDisposable
        {
            readonly ElementPropertiesSetter _setter = new ElementPropertiesSetter();

            public Batch()
            {
                _setter.SetLevel(Settings.ActiveLevelId);
                _setter.SetColor((uint)Settings.GetActiveColor().Index);
                _setter.SetLinestyle(Settings.LineStyle, null);
                _setter.SetWeight((uint)Settings.LineWeight);
            }

            public void Apply(Element el) => _setter.Apply(el);
            public void Dispose() => _setter.Dispose();
        }

        public static void Apply(Element el) => Apply(el, false);

        /// <param name="entireElement">复合图元须同时作用于全部子图元。</param>
        public static void Apply(Element el, bool entireElement)
        {
            if (el == null) return;
            using (var setter = new ElementPropertiesSetter())
            {
                if (entireElement) setter.SetChangeEntireElement(true);
                setter.SetLevel(Settings.ActiveLevelId);
                setter.SetColor((uint)Settings.GetActiveColor().Index);
                setter.SetLinestyle(Settings.LineStyle, null);
                setter.SetWeight((uint)Settings.LineWeight);
                setter.Apply(el);
            }
        }
    }

    internal sealed class HostToolSettingsAdapter : Bentley.MstnPlatformNET.WinForms.Adapter
    {
        static HostToolSettingsAdapter _current;
        readonly ToolSettingsPanel _panel;

        HostToolSettingsAdapter(string title, ToolSettingsPanel panel)
        {
            Name = "ElevationScale_ToolSettings";
            Text = title;
            AutoScaleMode = AutoScaleMode.Dpi;
            UseHostSize = false;
            panel.Dock = DockStyle.Fill;
            Controls.Add(panel);
            CreateControl();
            _panel = panel;
            FitContent();
        }

        /// <summary>窗口高度严格等于参数行总高；宿主会保留上一个工具的窗口尺寸，附着后须再次收缩。</summary>
        void FitContent()
        {
            var size = _panel.CompactSize(LogicalToDeviceUnits(270));
            MinimumSize = Size.Empty;
            if (ClientSize != size) ClientSize = size;
        }

        public static void Open(string title, ToolSettingsPanel panel)
        {
            CloseCurrent();
            _current = new HostToolSettingsAdapter(title, panel);
            try
            {
                _current.AttachToToolSettings(ElevationScaleAddin.Instance);
                _current.Show();
                _current.FitContent();
            }
            catch (Exception)
            {
                _current.Show();
            }
        }

        public static void CloseCurrent()
        {
            if (_current == null) return;
            try { _current.DetachFromMicroStation(); } catch (Exception) { }
            try { _current.Close(); _current.Dispose(); } catch (Exception) { }
            _current = null;
        }
    }
}
