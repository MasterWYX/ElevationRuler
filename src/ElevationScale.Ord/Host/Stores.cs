using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.DgnEC;
using Bentley.DgnPlatformNET.Elements;
using Bentley.ECObjects.Instance;
using Bentley.MstnPlatformNET;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;

namespace ElevationScale.Ord.Host
{
    internal static class ElementIdUtil
    {
        public static ElementId FromLong(long id)
        {
            ulong uid = unchecked((ulong)id);
            return new ElementId(ref uid);
        }

        public static long ToLong(ElementId id) => unchecked((long)(ulong)id);
    }

    /// <summary>本模块 Named Group 持久化：Description 写入固定标识，满足 EL-05 传播标志。</summary>
    internal static class NamedGroupStore
    {
        public const string Marker = "ElevationScale/v1";

        public static NamedGroup Create(DgnModel dm, string name, IEnumerable<long> members)
        {
            using (var existing = new NamedGroupCollection(dm))
            {
                if (existing.FindByName(name) != null)
                    throw new HostException("Named Group 名称已被占用，已保留原组：" + name);
            }

            // EL-05：Selectable（SelectMembers = true），成员 Active（Forward/Backward = ApplyIfGroupLockOn，Group = Never）
            var flags = new NamedGroupFlags
            {
                SelectMembers = true,
                AllowFarReferences = false,
                Anonymous = false,
                AllowDuplicates = false,
            };
            var group = new NamedGroup(name, Marker, flags, dm);
            var memberFlags = new NamedGroupMemberFlags
            {
                ForwardPropagate = NamedGroupPropagationFlags.GroupLock,
                BackwardPropagate = NamedGroupPropagationFlags.GroupLock,
                GroupPropagate = NamedGroupPropagationFlags.Never,
            };
            group.SetDefaultMemberFlags(memberFlags);

            var added = new HashSet<long>();
            foreach (var id in members)
            {
                if (!added.Add(id)) continue;
                var eid = ElementIdUtil.FromLong(id);
                var st = group.AddMember(eid, dm, memberFlags);
                if (st != NamedGroupStatus.Success && st != NamedGroupStatus.DuplicateMember)
                    throw new HostException("Named Group 添加成员失败：" + st);
            }
            if (group.WriteToFile(true) != NamedGroupStatus.Success)
                throw new HostException("Named Group 写入文件失败：" + name);
            return group;
        }

        public static List<NamedGroup> ModuleGroups(DgnModel dm)
        {
            var res = new List<NamedGroup>();
            if (dm == null) return res;
            using (var coll = new NamedGroupCollection(dm))
            {
                foreach (NamedGroup g in coll)
                    if (g != null && g.Description == Marker)
                        res.Add(g);
            }
            return res;
        }

        public static HashSet<string> AllGroupNames(DgnModel dm)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (dm == null) return names;
            using (var coll = new NamedGroupCollection(dm))
            {
                foreach (NamedGroup g in coll)
                    if (g != null && !string.IsNullOrEmpty(g.Name))
                        names.Add(g.Name);
            }
            return names;
        }

        public static NamedGroup FindByInstanceId(DgnModel dm, string instanceId) =>
            ModuleGroups(dm).SingleOrDefault(g => InstanceStore.Read(g).Instance?.InstanceId == instanceId);

        public static List<(long ElementId, bool IsReference)> GetMemberDetails(NamedGroup g, DgnModel rootModel)
        {
            var list = new List<(long, bool)>();
            if (g == null) return list;
            g.GetMemberCount(out uint graphicCount, out uint _);
            for (uint i = 0; i < graphicCount; i++)
            {
                var m = g.GetMember(i);
                if (m == null) continue;
                bool isRef = rootModel != null && m.IsFarReference(rootModel);
                list.Add((ElementIdUtil.ToLong(m.GetElementId()), isRef));
            }
            return list;
        }

        public static HashSet<long> Members(NamedGroup g)
        {
            var set = new HashSet<long>();
            if (g == null) return set;
            g.GetMemberCount(out uint graphicCount, out uint _);
            for (uint i = 0; i < graphicCount; i++)
            {
                var m = g.GetMember(i);
                if (m != null) set.Add(ElementIdUtil.ToLong(m.GetElementId()));
            }
            return set;
        }

        public static void RemoveMember(NamedGroup g, DgnModel dm, long elementId)
        {
            if (g == null || dm == null) return;
            var el = dm.FindElementById(ElementIdUtil.FromLong(elementId));
            if (el != null)
            {
                var found = g.FindMemberByElement(out uint idx, el, dm);
                if (found != null)
                {
                    g.RemoveMember(idx);
                    g.WriteToFile(true);
                    return;
                }
            }
            // 若图元已删除或位于参考中，按索引倒序扫描匹配 ElementId
            g.GetMemberCount(out uint graphicCount, out uint _);
            for (int i = (int)graphicCount - 1; i >= 0; i--)
            {
                var m = g.GetMember((uint)i);
                if (m != null && ElementIdUtil.ToLong(m.GetElementId()) == elementId)
                {
                    g.RemoveMember((uint)i);
                    g.WriteToFile(true);
                    break;
                }
            }
        }

        public static void Rename(NamedGroup g, string newName)
        {
            g.Name = newName;
            if (g.WriteToFile(true) != NamedGroupStatus.Success)
                throw new HostException("Named Group 重命名失败：" + newName);
        }

        public static void Delete(NamedGroup g)
        {
            if (g == null) return;
            var st = g.DeleteFromFile();
            if (st != NamedGroupStatus.Success)
            {
                var el = g.GetElement();
                if (el != null && !el.IsDeleted && el.DeleteFromModel() != StatusInt.Success)
                    throw new HostException("Named Group 删除失败：" + st);
            }
        }
    }

    /// <summary>
    /// 实例数据与 DGN 最大序号存储（TECH-11 / TECH-14）：
    /// 使用 ItemTypeLibrary（ElevationScale）挂载在 NamedGroup 头元素与 DgnFile 宿主上，原生复制时随元素一并复制；
    /// 同时提供 User Linkage 0x5E57 双备份保障，兼容纯 MicroStation 与 ORD 各版本。
    /// </summary>
    internal static class InstanceStore
    {
        public const string LibraryName = "ElevationScale";
        public const string InstanceItemName = "ES_Instance";
        public const string SequenceItemName = "ES_Sequence";
        public const string PayloadProp = "Payload";
        const ushort LinkageId = 0x5E57;

        public static ItemTypeLibrary EnsureLibrary(DgnFile file)
        {
            var lib = ItemTypeLibrary.FindByName(LibraryName, file);
            bool changed = false;
            if (lib == null)
            {
                lib = ItemTypeLibrary.Create(LibraryName, file);
                changed = true;
            }
            changed |= EnsureItem(lib, InstanceItemName);
            changed |= EnsureItem(lib, SequenceItemName);
            if (changed && !lib.Write())
                throw new HostException("无法写入 ElevationScale ItemTypeLibrary");
            return ItemTypeLibrary.FindByName(LibraryName, file) ?? lib;
        }

        static bool EnsureItem(ItemTypeLibrary lib, string itemName)
        {
            bool changed = false;
            var it = lib.GetItemTypeByName(itemName);
            if (it == null) { it = lib.AddItemType(itemName); changed = true; }
            if (it.GetPropertyByName(PayloadProp) == null)
            {
                it.AddProperty(PayloadProp).Type = CustomProperty.TypeKind.String;
                changed = true;
            }
            return changed;
        }

        public static void Write(NamedGroup g, RulerInstance inst)
        {
            var el = g?.GetElement() ?? throw new HostException("Named Group 元素为空");
            var file = el.DgnModel?.GetDgnFile() ?? Session.Instance.GetActiveDgnFile();
            string xml = InstanceCodec.Encode(inst);

            var lib = EnsureLibrary(file);
            var itemType = lib.GetItemTypeByName(InstanceItemName);
            var host = new CustomItemHost(el, false);
            var ec = host.GetCustomItem(lib.InternalName, itemType.InternalName) ?? host.ApplyCustomItem(itemType);
            if (ec == null) throw new HostException("无法挂载标尺实例数据（ES_Instance）");
            ec[PayloadProp].StringValue = xml;
            if (ec.WriteChanges() != StatusInt.Success)
                throw new HostException("标尺实例数据写入失败");
        }

        public static InstanceCodec.DecodeResult Read(NamedGroup g)
        {
            try
            {
                var el = g?.GetElement();
                if (el == null) return new InstanceCodec.DecodeResult { Status = InstanceCodec.DecodeStatus.IdentityUnreliable, Reason = "无组元素" };
                var file = el.DgnModelRef?.GetDgnFile() ?? el.DgnModel?.GetDgnFile();
                if (file != null)
                {
                    var lib = ItemTypeLibrary.FindByName(LibraryName, file);
                    var itemType = lib?.GetItemTypeByName(InstanceItemName);
                    if (itemType != null)
                    {
                        var ec = new CustomItemHost(el, false).GetCustomItem(lib.InternalName, itemType.InternalName);
                        if (ec != null && ec[PayloadProp].TryGetStringValue(out string payload) && !string.IsNullOrEmpty(payload))
                            return InstanceCodec.Decode(payload);
                    }
                }
                if (el.GetLinkageCount(LinkageId) > 0)
                {
                    using (var block = el.GetLinkage(LinkageId))
                    {
                        string payload = block?.ReadString();
                        if (!string.IsNullOrEmpty(payload))
                            return InstanceCodec.Decode(payload);
                    }
                }
                return new InstanceCodec.DecodeResult { Status = InstanceCodec.DecodeStatus.IdentityUnreliable, Reason = "无实例数据" };
            }
            catch (Exception ex)
            {
                return new InstanceCodec.DecodeResult { Status = InstanceCodec.DecodeStatus.IdentityUnreliable, Reason = ex.Message };
            }
        }
    }

    /// <summary>
    /// T2-EXEC-07 / TECH-14：DGN 级历史最大序号持久化。
    /// - 内存按 DGN 文件维护单调不减缓存（Ctrl+Z 撤销不会使已分配最大序号回退，且不在 Undo 回调中写 DGN 以保持 Redo 栈完好）；
    /// - 每次前向分配或保存文件（FileSaveEvent）时合并写回 DGN 文件级 CustomItemHost(DgnFile)。
    /// </summary>
    internal static class SequenceStore
    {
        static readonly Dictionary<string, Dictionary<string, string>> SessionMonotonicMax =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        public static SequenceRegistry Load(DgnFile file)
        {
            var reg = new SequenceRegistry();
            if (file == null) return reg;

            // 1. 读取 DGN 持久化记录
            try
            {
                var lib = ItemTypeLibrary.FindByName(InstanceStore.LibraryName, file);
                var itemType = lib?.GetItemTypeByName(InstanceStore.SequenceItemName);
                if (itemType != null)
                {
                    var ec = new CustomItemHost(file).GetCustomItem(lib.InternalName, itemType.InternalName);
                    if (ec != null && ec[InstanceStore.PayloadProp].TryGetStringValue(out string text) && !string.IsNullOrEmpty(text))
                    {
                        foreach (var line in text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            var p = line.Split('\t');
                            if (p.Length == 2) MergeMax(reg.MaxByKey, p[0], p[1]);
                        }
                    }
                }
            }
            catch (Exception) { }

            // 2. 合并当前会话内单调最大序号（保证 Ctrl+Z 撤销后绝不复用序号）
            string key = file.GetFileName() ?? "";
            if (SessionMonotonicMax.TryGetValue(key, out var mem))
            {
                foreach (var kv in mem)
                    MergeMax(reg.MaxByKey, kv.Key, kv.Value);
            }
            return reg;
        }

        public static void Save(DgnFile file, SequenceRegistry reg)
        {
            if (file == null || reg == null) return;
            string key = file.GetFileName() ?? "";
            if (!SessionMonotonicMax.TryGetValue(key, out var mem))
                SessionMonotonicMax[key] = mem = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in reg.MaxByKey)
                MergeMax(mem, kv.Key, kv.Value);

            if (file.IsReadOnly) return;
            try
            {
                var lib = InstanceStore.EnsureLibrary(file);
                var itemType = lib.GetItemTypeByName(InstanceStore.SequenceItemName);
                var host = new CustomItemHost(file);
                var ec = host.GetCustomItem(lib.InternalName, itemType.InternalName) ?? host.ApplyCustomItem(itemType);
                if (ec != null)
                {
                    string serialized = string.Join("\n", mem.OrderBy(k => k.Key, StringComparer.Ordinal).Select(kv => kv.Key + "\t" + kv.Value));
                    ec[InstanceStore.PayloadProp].StringValue = serialized;
                    ec.WriteChanges();
                }
            }
            catch (Exception) { }
        }

        public static void FlushOnFileSave(DgnFile file)
        {
            if (file == null || file.IsReadOnly) return;
            string key = file.GetFileName() ?? "";
            if (!SessionMonotonicMax.TryGetValue(key, out var mem) || mem.Count == 0) return;
            var merged = Load(file);
            Save(file, merged);
        }

        public static void ClearSessionFile(string fileName)
        {
            if (!string.IsNullOrEmpty(fileName))
                SessionMonotonicMax.Remove(fileName);
        }

        static void MergeMax(IDictionary<string, string> dict, string k, string seq)
        {
            if (string.IsNullOrEmpty(k) || string.IsNullOrEmpty(seq)) return;
            if (!dict.TryGetValue(k, out var cur) || Naming.SequenceIndex(seq) > Naming.SequenceIndex(cur))
                dict[k] = seq;
        }
    }

    /// <summary>T1-08 / IE-20：读取当前 DGN、参考文件及已加载 DGNLib 中的文字样式，并按需导入到目标 DGN。</summary>
    internal static class HostTextStyleCatalog
    {
        static Dictionary<char, System.Drawing.PointF[][]> ReadStrokes(DgnFont font)
        {
            var result = new Dictionary<char, System.Drawing.PointF[][]>();
            foreach (char c in "0123456789.-")
            {
                if (!font.IsCharacterPresent(c)) continue;
                using (var source = font.GetGlyph(c)?.GetGPA())
                using (var strokes = new GPArray())
                {
                    if (source == null || !strokes.CopyContentsOf(source)) continue;
                    strokes.Stroke(0.001);
                    var lines = new List<System.Drawing.PointF[]>();
                    for (int i = 0; i < strokes.Count;)
                    {
                        if (strokes.GetCurveType(i) != GPCurveType.LineString) { i++; continue; }
                        int next = i;
                        var points = strokes.GetLineString(ref next);
                        i = Math.Max(i + 1, next);
                        if (points != null && points.Length > 1)
                            lines.Add(points.Select(p => new System.Drawing.PointF((float)p.X, (float)-p.Y)).ToArray());
                    }
                    if (lines.Count > 0) result.Add(c, lines.ToArray());
                }
            }
            return result;
        }

        public static ElevationScale.UI.PreviewTypeface PreviewFont(string key)
        {
            var model = Session.Instance.GetActiveDgnModel();
            var style = ResolveOrFallback(key, model.GetDgnFile(), out bool missing, false);
            var run = style == null ? null : new RunProperties(style, model);
            var font = run?.Font;
            var flags = System.Drawing.FontStyle.Regular;
            if (run?.IsBold == true) flags |= System.Drawing.FontStyle.Bold;
            if (run?.IsItalic == true) flags |= System.Drawing.FontStyle.Italic;
            if (run?.IsUnderlined == true) flags |= System.Drawing.FontStyle.Underline;
            var face = new ElevationScale.UI.PreviewTypeface
            {
                Family = font?.Name ?? System.Drawing.SystemFonts.MessageBoxFont.Name,
                Style = flags,
                Overline = run?.IsOverlined == true,
                Warning = missing ? $"文字样式“{key}”缺失，预览采用当前活动文字样式。"
                    : font == null ? $"无法读取“{key}”字体，使用系统字体预览。"
                    : null
            };
            if (font != null && (font.FontType != DgnFontType.TrueType || !HasWindowsFont(font.Name)))
            {
                if (ConfigurationManager.IsVariableDefined("MS_FONTPATH"))
                    face.FontFile = ElevationScale.UI.PreviewTypeface.FindFontFile(font.Name,
                        ConfigurationManager.GetVariable("MS_FONTPATH"));
                if (face.FontFile == null)
                {
                    face.Strokes = ReadStrokes(font);
                    face.Outline = font.IsOutlineFont;
                }
            }
            return face;
        }

        static bool HasWindowsFont(string name)
        {
            try
            {
                using (var family = new System.Drawing.FontFamily(name))
                    return family.IsStyleAvailable(System.Drawing.FontStyle.Regular);
            }
            catch (ArgumentException) { return false; } // 字体仅存在于 Bentley 资源库时读取原生笔画
        }

        public static List<TextStyleOption> ReadAll()
        {
            var list = new List<TextStyleOption>();
            var visitedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var activeFile = Session.Instance.GetActiveDgnFile();
            if (activeFile != null)
            {
                string af = activeFile.GetFileName() ?? "";
                if (!string.IsNullOrEmpty(af)) visitedFiles.Add(af);
                CollectFromFile(activeFile, ResourceSourceKind.CurrentDgn, "", list);
            }

            var activeModel = Session.Instance.GetActiveDgnModel();
            if (activeModel != null)
            {
                try
                {
                    foreach (DgnAttachment att in activeModel.GetDgnAttachments())
                    {
                        var rf = att?.GetDgnFile();
                        if (rf == null) continue;
                        string rp = rf.GetFileName() ?? "";
                        if (!string.IsNullOrEmpty(rp) && !visitedFiles.Add(rp)) continue;
                        CollectFromFile(rf, ResourceSourceKind.Reference, Path.GetFileName(rp), list);
                    }
                }
                catch (Exception) { }
            }

            foreach (var sel in new[] { DgnLibSelector.TextStylesOnly, DgnLibSelector.ElementStyles })
            {
                try
                {
                    var iter = new DgnLibIterator(sel);
                    foreach (DgnFile lf in iter)
                    {
                        if (lf == null) continue;
                        string lp = lf.GetFileName() ?? "";
                        if (!string.IsNullOrEmpty(lp) && !visitedFiles.Add(lp)) continue;
                        CollectFromFile(lf, ResourceSourceKind.DgnLib, Path.GetFileName(lp), list);
                    }
                }
                catch (Exception) { }
            }

            if (list.Count == 0)
                list.Add(new TextStyleOption { SourceKind = ResourceSourceKind.CurrentDgn, StyleName = RulerDefinition.DefaultTextStyle });
            return list;
        }

        static void CollectFromFile(DgnFile file, ResourceSourceKind kind, string srcName, List<TextStyleOption> output)
        {
            try
            {
                foreach (DgnTextStyle s in file.GetTextStyles())
                {
                    if (s == null || string.IsNullOrEmpty(s.Name)) continue;
                    output.Add(new TextStyleOption { SourceKind = kind, SourceName = srcName, StyleName = s.Name });
                }
            }
            catch (Exception) { }
        }

        public static bool Exists(string storedStyleKey)
        {
            if (string.IsNullOrEmpty(storedStyleKey)) return false;
            var (srcFile, shortName) = TextStyleOption.ParseStoredKey(storedStyleKey);
            return ReadAll().Any(o =>
                string.Equals(o.StyleName, shortName, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrEmpty(srcFile) || string.Equals(o.SourceName, srcFile, StringComparison.OrdinalIgnoreCase)));
        }

        static readonly Dictionary<string, DgnTextStyle> PreviewStyles = new Dictionary<string, DgnTextStyle>(StringComparer.Ordinal);

        /// <summary>工具启动时清空，使用户新建或修改的文字样式在下次启动工具后生效。</summary>
        public static void ResetPreviewStyles() => PreviewStyles.Clear();

        /// <summary>
        /// 预览逐帧生成文字，不能每次遍历 DGNLib；样式缺失时遍历代价最大，结果同样缓存。
        /// </summary>
        public static DgnTextStyle ResolveForPreview(string storedStyleKey, DgnFile file)
        {
            string key = (file?.GetFileName() ?? "") + "|" + storedStyleKey;
            if (!PreviewStyles.TryGetValue(key, out var style))
                PreviewStyles[key] = style = ResolveOrFallback(storedStyleKey, file, out _, false);
            return style?.Copy();
        }

        public static DgnTextStyle ResolveOrFallback(string storedStyleKey, DgnFile targetFile, out bool usedFallback, bool allowImport)
        {
            usedFallback = false;
            if (targetFile == null) return null;
            var (srcFile, shortName) = TextStyleOption.ParseStoredKey(storedStyleKey);
            if (!string.IsNullOrEmpty(shortName))
            {
                if (string.IsNullOrEmpty(srcFile))
                {
                    var local = DgnTextStyle.GetByName(shortName, targetFile);
                    if (local != null) return local.Copy();
                }

                var active = Session.Instance.GetActiveDgnModel();
                if (active != null && !string.IsNullOrEmpty(srcFile))
                {
                    foreach (DgnAttachment att in active.GetDgnAttachments())
                    {
                        if (att == null || att.IsMissingFile || att.IsMissingModel) continue;
                        var file = att.GetDgnFile();
                        if (file == null || !string.Equals(Path.GetFileName(file.GetFileName()), srcFile, StringComparison.OrdinalIgnoreCase)) continue;
                        var reference = DgnTextStyle.GetByName(shortName, file);
                        if (reference != null) return reference.Copy();
                    }
                }
                foreach (var sel in new[] { DgnLibSelector.TextStylesOnly, DgnLibSelector.ElementStyles })
                {
                    try
                    {
                        foreach (DgnFile lf in new DgnLibIterator(sel))
                        {
                            if (lf == null) continue;
                            if (!string.IsNullOrEmpty(srcFile) && !string.Equals(Path.GetFileName(lf.GetFileName() ?? ""), srcFile, StringComparison.OrdinalIgnoreCase))
                                continue;
                            var found = DgnTextStyle.GetByName(shortName, lf);
                            if (found != null)
                            {
                                var copied = found.Copy();
                                if (!allowImport || DgnTextStyle.GetByName(shortName, targetFile) != null) return copied;
                                copied.Add(targetFile);
                                return (DgnTextStyle.GetByName(shortName, targetFile) ?? copied).Copy();
                            }
                        }
                    }
                    catch (Exception) { }
                }

                usedFallback = true;
            }
            return DgnTextStyle.GetSettings(targetFile)?.Copy();
        }
    }
}
