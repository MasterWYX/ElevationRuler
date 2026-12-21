using System;
using System.Collections.Generic;
using System.Linq;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Library;
using ElevationScale.Core.Tools;

namespace ElevationScale.Core.Host
{
    using Args = Dictionary<string, object>;

    /// <summary>工具控制器：组织事务、逐条执行、统计与文案（TX-01～08），不含界面。</summary>
    public sealed class RulerService
    {
        readonly IDgnHost _h;
        public RulerService(IDgnHost host) { _h = host; }
        public Func<string> NewGuid = () => Guid.NewGuid().ToString("D");

        static string M(string id, Args a = null) => Messages.Format(id, a);

        // ---------------- Tool 2 / Tool 3 创建 ----------------
        public sealed class CreateRequest
        {
            public string Model; public RulerDefinition Definition; public Axis Axis; public double[] Start, End;
            public double C0, E0, K = 1, Offset; public SourceTool Source; public BaseMode Mode;
        }

        /// <summary>T2-EXEC-01/02、T3-13：每条完整创建或不创建；一次执行一个撤销单元；Esc 整批回滚（Tool 2）。</summary>
        public BatchReport Create(IList<CreateRequest> reqs, out List<RulerInstance> created)
        {
            created = new List<RulerInstance>(); var rep = new BatchReport();
            var seq = _h.LoadSequences(); var names = new Dictionary<string, ISet<string>>();
            _h.BeginTransaction("创建高程标尺");
            try
            {
                for (int i = 0; i < reqs.Count; i++)
                {
                    if (_h.CancelRequested()) { created.Clear(); return CancelBatch(); }
                    if (reqs.Count > 500) _h.Progress(i + 1, reqs.Count);
                    var r = reqs[i];
                    _h.BeginTransaction("创建高程标尺 #" + i);
                    try
                    {
                        var inst = RulerFactory.Create(r.Definition, r.Axis, r.Start, r.End, r.C0, r.E0, r.K, r.Offset, r.Source, r.Mode, NewGuid());
                        if (!names.TryGetValue(r.Model, out var occ)) names[r.Model] = occ = new HashSet<string>(_h.GroupNames(r.Model));
                        var gname = seq.Allocate(r.Model, r.Definition.StyleNo, r.Definition.Name, occ);
                        var warn = new List<string>();
                        var done = _h.CreateRuler(r.Model, inst, RulerFactory.Members(inst), gname, warn);
                        warn.ForEach(_h.Message);
                        _h.Commit();
                        created.Add(done); rep.Add(EditOutcome.Success);
                    }
                    catch (Exception ex) { _h.Rollback(); rep.Add(EditOutcome.Failed, $"[{r.Model}] 创建失败：{ex.Message}"); }
                }
                if (created.Count > 0) _h.SaveSequences(seq);
                _h.Commit();
            }
            catch { created.Clear(); _h.Rollback(); throw; }
            rep.Details.ForEach(_h.Message);
            return rep;
        }

        // ---------------- Tool 4 ----------------
        /// <summary>批量或普通缩短/延长（T4-SE），逐条单事务语义由宿主撤销单元覆盖整批（T4-GEN-05）。</summary>
        public BatchReport ShortenExtend(IList<RulerRecord> rulers, bool movingIsMax, Tool4Ops.LengthMode mode, double value)
        {
            return Batch("缩短/延长高程标尺", rulers, r =>
            {
                var res = Tool4Ops.ShortenExtend(r.Instance, movingIsMax, mode, value, _h.UorMeters(r.Model));
                if (res.Outcome == EditOutcome.Skipped)
                    return (res.Outcome, M("V-76", new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName, ["L"] = r.Instance.Length.ToString("0.###") }));
                if (res.Outcome == EditOutcome.Success) _h.RebuildRuler(r.Model, res.Result, RulerFactory.Members(res.Result), new List<string>());
                return (res.Outcome, null);
            }, rep => M("V-78", new Args { ["a"] = rep.Success, ["b"] = rep.NoChange, ["c"] = rep.Failed, ["d"] = rep.Skipped }));
        }

        /// <summary>T4-BR：两段必须均成功（TX-01）。</summary>
        public EditOutcome Break(RulerRecord r, double p1, double p2)
        {
            var res = Tool4Ops.Break(r.Instance, p1, p2, _h.UorMeters(r.Model), NewGuid());
            if (res.Outcome != EditOutcome.Success) { _h.Status(M(res.MessageId)); return res.Outcome; }
            var seq = _h.LoadSequences();
            _h.BeginTransaction("打断高程标尺");
            try
            {
                _h.RebuildRuler(r.Model, res.Result, RulerFactory.Members(res.Result), new List<string>());
                var occ = _h.GroupNames(r.Model);
                var name = seq.Allocate(r.Model, res.Second.Snapshot.StyleNo, res.Second.Snapshot.Name, occ);
                _h.CreateRuler(r.Model, res.Second, RulerFactory.Members(res.Second), name, new List<string>());
                _h.Commit(); _h.SaveSequences(seq);
                return EditOutcome.Success;
            }
            catch (Exception ex) { _h.Rollback(); _h.Message($"[{r.Model}] {r.DisplayName} 打断失败：{ex.Message}，原标尺已恢复"); return EditOutcome.Failed; }
        }

        /// <summary>T4-OD-08：逐条切换，按“开启 / 恢复”计数（V-162）。</summary>
        public BatchReport ToggleOdd(IList<RulerRecord> rulers, out int on, out int restored)
        {
            int o = 0, rs = 0;
            var rep = Batch("仅标注奇数高程", rulers, r =>
            {
                if (!r.Assessment.Editable)
                    return (EditOutcome.Skipped, $"[{r.Model}] {r.DisplayName} 跳过：{SkipReasonOf(r.Assessment)}");
                var res = Tool4Ops.ToggleOdd(r.Instance, out bool turnedOn);
                if (res.Outcome == EditOutcome.Skipped)
                    return (res.Outcome, res.MessageId == "V-88"
                        ? $"[{r.Model}] {r.DisplayName}：{M("V-88")}"
                        : M("V-163", new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName }));
                var hidden = new HashSet<long>();
                if (turnedOn)
                {
                    var labels = RulerFactory.Members(res.Result).Where(m => m.Role == MemberRole.LeftLabel || m.Role == MemberRole.RightLabel).ToList();
                    var ids = r.Instance.Members.Where(m => m.Role == MemberRole.LeftLabel || m.Role == MemberRole.RightLabel).ToList();
                    for (int i = 0; i < labels.Count && i < ids.Count; i++) if (labels[i].OddHidden) hidden.Add(ids[i].ElementId);
                }
                _h.SetLabelVisibility(r.Model, res.Result, hidden);
                if (turnedOn) o++; else rs++;
                return (EditOutcome.Success, null);
            }, _ => null, (r, ex) => M("V-164", new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName, ["原因"] = ex.Message }));
            if (rep.Cancelled) { on = restored = 0; return rep; }
            on = o; restored = rs;
            if (rulers.Count == 1 && rep.Skipped == 1 && rep.Details.Count == 1 && rep.Details[0].Contains(M("V-88")))
                _h.Status(M("V-88"));
            else
                _h.Status(M("V-162", new Args { ["a"] = o, ["b"] = rs, ["c"] = rep.Skipped, ["d"] = rep.Failed }));
            return rep;
        }

        /// <summary>T4-NP：单条事务；V-182 / V-183。</summary>
        public EditOutcome NonConstruct(RulerRecord r, double e0, double k, double d)
        {
            var res = Tool4Ops.NonConstruct(r.Instance, e0, k, d);
            if (res.Outcome == EditOutcome.NoChange) { _h.Status(M("V-183")); return res.Outcome; }
            if (res.Outcome != EditOutcome.Success) { _h.Status(M(res.MessageId)); return res.Outcome; }
            return Single("标尺非构造参数调整", r, () => _h.RebuildRuler(r.Model, res.Result, RulerFactory.Members(res.Result), new List<string>()),
                M("V-182", new Args
                {
                    ["标尺名称"] = r.DisplayName,
                    ["E0"] = e0.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
                    ["K"] = k.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                    ["d"] = d.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
                }));
        }

        /// <summary>T4-CP + TX-04 / 04-A：DGN 准备 → XML 写入 → DGN 提交；XML 成功而 DGN 失败时保留新定义。</summary>
        public EditOutcome Construct(RulerRecord r, RulerDefinition edited, bool toLibrary, string newName, DefinitionLibrary lib)
        {
            string newId = toLibrary ? NewGuid() : null;
            if (toLibrary) { edited = edited.Clone(); edited.Name = newName; edited.IsSystemDerivedName = false; edited.OriginalBaseName = ""; }
            var res = Tool4Ops.Construct(r.Instance, edited, toLibrary, newId);
            if (res.Outcome == EditOutcome.Failed) { _h.Status(M(res.MessageId == "V-160" ? "V-160" : "V-102", new Args { ["原因"] = res.MessageId })); return res.Outcome; }
            if (res.Outcome == EditOutcome.NoChange) { _h.Status(M("V-183")); return res.Outcome; }

            var seq = toLibrary ? _h.LoadSequences() : null;
            _h.BeginTransaction("标尺构造参数调整");
            bool xmlWritten = false;
            bool committed = false;
            try
            {
                if (toLibrary)
                {
                    string groupName = seq.Allocate(r.Model, res.Result.Snapshot.StyleNo, newName, _h.GroupNames(r.Model));
                    res.Result.GroupName = groupName;
                }
                _h.RebuildRuler(r.Model, res.Result, RulerFactory.Members(res.Result), new List<string>());     // DGN 准备（未提交）
                if (toLibrary)
                {
                    lib.Definitions.Add(res.Result.Snapshot.Clone());
                    var err = lib.Save();
                    if (err != null) { lib.Definitions.RemoveAll(x => x.DefinitionId == newId); throw new HostException(M(err, new Args { ["原因"] = "文件不可写" })); }
                    xmlWritten = true;
                }
                _h.Commit();
                committed = true;
                if (toLibrary) _h.SaveSequences(seq);

                string v104 = M("V-104", new Args
                {
                    ["标尺名称"] = res.Result.GroupName ?? r.DisplayName,
                    ["分类"] = DefinitionLibrary.CategoryNames[res.Result.Snapshot.StyleNo - 1],
                    ["定义名称"] = newName
                }).Split('；')[0];
                _h.Status(toLibrary ? v104 : $"已更新标尺 {r.DisplayName}（未入库）");
                if (!toLibrary) _h.Message(M("V-105", new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName }));
                return EditOutcome.Success;
            }
            catch (Exception ex)
            {
                if (!committed) _h.Rollback();
                _h.Status(M("V-106"));
                if (xmlWritten)
                {
                    if (seq != null) _h.SaveSequences(seq); // T4-IN-08：已分配序号不复用
                    _h.Message(M("V-107", new Args
                    {
                        ["Model"] = r.Model,
                        ["标尺名称"] = r.DisplayName,
                        ["原因"] = ex.Message,
                        ["分类"] = DefinitionLibrary.CategoryNames[r.Instance.Snapshot.StyleNo - 1],
                        ["新定义名称"] = newName
                    }));
                }
                return EditOutcome.Failed;
            }
        }

        /// <summary>T4-IN / TX-05 / TX-06：先定义入库（XML），再逐条保存点更新本地实例关联；支持 Esc 中断保留已完成项。</summary>
        public (List<ImportItem> Items, BatchReport Links) Inbound(IList<RulerRecord> sources, DefinitionLibrary lib)
        {
            var validSources = sources.Where(s => s != null && (s.Facts?.Data?.Snapshot != null || s.Instance?.Snapshot != null)).ToList();
            var snaps = validSources.Select(s => (s.Facts.Data.Snapshot ?? s.Instance.Snapshot).Clone()).ToList();
            var items = DefinitionImporter.Merge(lib, snaps, NewGuid);
            var saveErr = lib.Save();
            var links = new BatchReport();
            int a = items.Count(i => i.Outcome == ImportOutcome.Added),
                b = items.Count(i => i.Outcome == ImportOutcome.Existing),
                c = items.Count(i => i.Outcome == ImportOutcome.Renamed),
                d = items.Count - a - b - c;
            if (saveErr != null)
            {
                _h.Status(saveErr == "V-63" ? M("V-63", new Args { ["原因"] = "文件不可写" }) : M(saveErr));
                return (items, links);
            }

            var seq = _h.LoadSequences();
            int recoveredOnAbort = 0, unprocessedOnAbort = 0;
            bool aborted = false;
            _h.BeginTransaction("高程标尺入库");
            try
            {
                for (int i = 0; i < validSources.Count; i++)
                {
                    if (_h.CancelRequested())
                    {
                        aborted = true;
                        unprocessedOnAbort = validSources.Count - i;
                        break;
                    }
                    if (validSources.Count > 500) _h.Progress(i + 1, validSources.Count);
                    var s = validSources[i];
                    var snap = s.Facts.Data.Snapshot ?? s.Instance?.Snapshot;
                    var hit = items.FirstOrDefault(it => it.Duplicates.Any(x => DefinitionXml.BusinessKey(x) == DefinitionXml.BusinessKey(snap)));

                    if (hit == null || hit.Result == null)
                    {
                        if (hit?.Outcome == ImportOutcome.SuffixExhausted)
                        {
                            string baseName = snap.IsSystemDerivedName && !string.IsNullOrEmpty(snap.OriginalBaseName) ? snap.OriginalBaseName : snap.Name;
                            links.Add(EditOutcome.NoChange, M("V-95", new Args
                            {
                                ["Model"] = s.Model,
                                ["标尺名称"] = s.DisplayName,
                                ["分类"] = DefinitionLibrary.CategoryNames[Math.Max(0, Math.Min(4, snap.StyleNo - 1))],
                                ["基础名称"] = baseName
                            }));
                        }
                        else
                        {
                            links.Add(EditOutcome.NoChange, M("V-109", new Args { ["Model"] = s.Model, ["标尺名称"] = s.DisplayName, ["原因"] = hit?.Reason ?? "定义未入库" }));
                        }
                        continue;
                    }

                    string outcomeDesc = hit.Outcome == ImportOutcome.Added ? "新增"
                                       : hit.Outcome == ImportOutcome.Existing ? "已存在相同定义，跳过"
                                       : "同名参数不同，已改名导入";
                    _h.Message($"[{s.Model}] {s.DisplayName} → {DefinitionLibrary.CategoryNames[hit.Result.StyleNo - 1]}/{hit.Result.Name}：{outcomeDesc}");

                    if (s.Assessment == null || !s.Assessment.Editable)
                    {
                        links.Add(EditOutcome.NoChange, s.Assessment != null && s.Assessment.IsReference
                            ? M("V-96", new Args { ["Model"] = s.Model, ["标尺名称"] = s.DisplayName })
                            : M("V-98", new Args { ["Model"] = s.Model, ["标尺名称"] = s.DisplayName, ["原因"] = SkipReasonOf(s.Assessment) }));
                        continue;
                    }

                    _h.BeginTransaction("inbound #" + i);
                    try
                    {
                        var n = s.Instance.Clone();
                        n.DefinitionId = hit.Result.DefinitionId;
                        n.Snapshot = hit.Result.Clone();
                        n.HasUnsavedEdits = false;
                        string newName = hit.Outcome == ImportOutcome.Renamed
                            ? seq.Allocate(s.Model, n.Snapshot.StyleNo, n.Snapshot.Name, _h.GroupNames(s.Model))
                            : null;
                        _h.UpdateInstanceData(s.Model, n, newName);
                        if (_h.CancelRequested())
                        {
                            _h.Rollback();
                            recoveredOnAbort++;
                            unprocessedOnAbort = validSources.Count - i - 1;
                            aborted = true;
                            break;
                        }
                        _h.Commit();
                        links.Add(EditOutcome.Success, M("V-97", new Args { ["Model"] = s.Model, ["标尺名称"] = newName ?? s.DisplayName }));
                    }
                    catch (Exception)
                    {
                        _h.Rollback();
                        links.Add(EditOutcome.Failed, M("V-99", new Args { ["Model"] = s.Model, ["标尺名称"] = s.DisplayName }));
                    }
                }
                _h.Commit();
                _h.SaveSequences(seq);
            }
            catch
            {
                _h.Rollback();
                throw;
            }

            links.Details.ForEach(_h.Message);
            if (aborted)
                _h.Message($"[{_h.ActiveModel}] 入库已中断：已更新关联 {links.Success} 条，当前已恢复 {recoveredOnAbort} 条，未处理 {unprocessedOnAbort} 条");
            _h.Status(M("V-93", new Args { ["a"] = a, ["b"] = b, ["c"] = c, ["d"] = d }));
            return (items, links);
        }

        // ---------------- Tool 5 ----------------
        public BatchReport Sync(IList<RulerRecord> rulers, DefinitionLibrary lib, RulerDefinition replaceTarget = null)
        {
            bool replace = replaceTarget != null;
            var oddClearedByModel = new Dictionary<string, int>(StringComparer.Ordinal);
            var seq = _h.LoadSequences();
            var rep = Batch(replace ? "替代高程标尺" : "同步高程标尺", rulers, r =>
            {
                if (r.Assessment == null || !r.Assessment.Editable || r.Instance == null)
                    return (EditOutcome.Skipped, M("V-119", new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName, ["原因"] = SkipReasonOf(r.Assessment) }));

                bool sameIdAndStyle = replace && replaceTarget.DefinitionId == r.Instance.DefinitionId && replaceTarget.StyleNo == r.Instance.Snapshot.StyleNo;
                var d = replace ? Tool5Sync.PlanReplace(r.Instance, replaceTarget) : Tool5Sync.PlanSync(r.Instance, lib);
                if (d.Kind == SyncKind.Skipped)
                    return (EditOutcome.Skipped, d.MessageId != null ? M(d.MessageId, new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName }) : $"[{r.Model}] {r.DisplayName} 跳过：{d.Reason}");
                if (d.Kind == SyncKind.NoChange)
                {
                    string sameNote = sameIdAndStyle ? M("V-122", new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName }) : null;
                    return (EditOutcome.NoChange, sameNote);
                }

                var n = Tool5Sync.Apply(r.Instance, d, replace && !sameIdAndStyle);
                if (replace && !sameIdAndStyle && d.Kind == SyncKind.Rebuild)
                    n.GroupName = seq.Allocate(r.Model, n.Snapshot.StyleNo, n.Snapshot.Name, _h.GroupNames(r.Model));

                var warns = new List<string>();
                if (d.Kind == SyncKind.DataOnly) _h.UpdateInstanceData(r.Model, n);
                else _h.RebuildRuler(r.Model, n, RulerFactory.Members(n), warns);
                warns.ForEach(_h.Message);

                if (d.OddCleared)
                    oddClearedByModel[r.Model] = (oddClearedByModel.TryGetValue(r.Model, out var cnt) ? cnt : 0) + 1;

                string detail = sameIdAndStyle
                    ? M("V-122", new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName })
                    : d.RecoveredByName
                    ? M("V-124", new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName, ["分类"] = DefinitionLibrary.CategoryNames[n.Snapshot.StyleNo - 1], ["定义名称"] = n.Snapshot.Name })
                    : null;
                return (EditOutcome.Success, detail);
            }, x => M(replace ? "V-117" : "V-114", new Args { ["a"] = x.Success, ["b"] = x.NoChange, ["c"] = x.Skipped, ["d"] = x.Failed }));

            if (rep.Cancelled) return rep;
            _h.SaveSequences(seq);
            foreach (var kv in oddClearedByModel)
                _h.Message(M("V-120", new Args { ["Model"] = kv.Key, ["k"] = kv.Value }));
            return rep;
        }

        // ---------------- Tool 6 / Tool 8 ----------------
        public BatchReport Delete(IList<RulerRecord> rulers, bool deleteIncomplete, bool keepCenterline, string centerTemplate, out int centerlines)
        {
            int kept = 0;
            var rep = Batch("删除高程标尺", rulers, r =>
            {
                var p = RemovalPlanner.Delete(r.Assessment, r.Instance, deleteIncomplete, keepCenterline);
                if (!p.Execute) return (EditOutcome.Skipped, M("V-133", new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName, ["原因"] = p.SkipReason }));
                _h.DeleteElements(r.Model, p.DeleteElements);
                _h.RemoveFromModuleGroup(r.Model, r.Instance, r.Facts.CurrentGroupMembers.Except(p.DeleteElements));
                _h.DeleteGroupAndData(r.Model, r.Instance);
                if (p.KeepCenterStart != null) { _h.DrawLine(r.Model, p.KeepCenterStart, p.KeepCenterEnd, centerTemplate); kept++; }
                return (EditOutcome.Success, r.Assessment.Status == RulerStatus.Incomplete ? M("V-135", new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName, ["情形"] = r.Assessment.Reason }) : null);
            }, _ => null, (r, ex) => M("V-136", new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName, ["原因"] = ex.Message }));
            if (rep.Cancelled) { centerlines = 0; return rep; }
            centerlines = kept;
            var s = M("V-132", new Args { ["a"] = rep.Success, ["c"] = rep.Skipped, ["d"] = rep.Failed, ["e"] = kept });
            _h.Status(keepCenterline ? s.Split('；')[0] : s.Split('；')[0].Replace($"，保留中心线 {kept} 条", ""));
            return rep;
        }

        public BatchReport Explode(IList<RulerRecord> rulers, bool explodeIncomplete)
        {
            return Batch("打散高程标尺", rulers, r =>
            {
                var p = RemovalPlanner.Explode(r.Assessment, explodeIncomplete, r.OddHiddenLabels);
                if (!p.Execute) return (EditOutcome.Skipped, M("V-143", new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName, ["原因"] = p.SkipReason }));
                _h.DeleteElements(r.Model, p.DeleteElements);
                _h.RemoveFromModuleGroup(r.Model, r.Instance, r.Facts.CurrentGroupMembers.Except(p.DeleteElements));
                _h.DeleteGroupAndData(r.Model, r.Instance);
                return (EditOutcome.Success, null);
            }, x => M("V-142", new Args { ["a"] = x.Success, ["c"] = x.Skipped, ["d"] = x.Failed }),
               (r, ex) => M("V-145", new Args { ["Model"] = r.Model, ["标尺名称"] = r.DisplayName, ["原因"] = ex.Message }));
        }

        static string SkipReasonOf(Assessment a)
        {
            if (a == null) return "数据损坏";
            if (a.IsReference) return "参考文件";
            if (a.Locked) return "已锁定";
            if (a.Status == RulerStatus.Incomplete) return "不完整";
            return a.Reason ?? "数据损坏";
        }

        // ---------------- 公共批处理 ----------------
        BatchReport CancelBatch()
        {
            _h.Rollback();
            var message = M("V-51");
            _h.Status(message);
            return new BatchReport { Cancelled = true, Details = { message } };
        }

        BatchReport Batch(
            string label,
            IList<RulerRecord> rulers,
            Func<RulerRecord, (EditOutcome, string)> one,
            Func<BatchReport, string> summary,
            Func<RulerRecord, Exception, string> failFormatter = null)
        {
            var rep = new BatchReport();
            _h.BeginTransaction(label);
            try
            {
                for (int i = 0; i < rulers.Count; i++)
                {
                    if (_h.CancelRequested()) return CancelBatch();
                    if (rulers.Count > 500) _h.Progress(i + 1, rulers.Count);
                    var r = rulers[i];
                    _h.BeginTransaction(label + " #" + i);
                    try { var (o, msg) = one(r); _h.Commit(); rep.Add(o, msg); }
                    catch (Exception ex)
                    {
                        _h.Rollback();
                        string fmsg = failFormatter != null ? failFormatter(r, ex) : $"[{r.Model}] {r.DisplayName} 失败：{ex.Message}，原标尺已恢复";
                        rep.Add(EditOutcome.Failed, fmsg);
                    }
                }
                _h.Commit();
            }
            catch { _h.Rollback(); throw; }
            rep.Details.ForEach(_h.Message);
            var s = summary(rep); if (s != null) _h.Status(s);
            return rep;
        }

        EditOutcome Single(string label, RulerRecord r, Action act, string okStatus)
        {
            _h.BeginTransaction(label);
            try { act(); _h.Commit(); _h.Status(okStatus); return EditOutcome.Success; }
            catch (Exception ex) { _h.Rollback(); _h.Status(M("V-106")); _h.Message($"[{r.Model}] {r.DisplayName} 失败：{ex.Message}"); return EditOutcome.Failed; }
        }
    }
}
