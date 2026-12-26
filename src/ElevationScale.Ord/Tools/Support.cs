using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using Bentley.GeometryNET;
using Bentley.MstnPlatformNET;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Library;
using ElevationScale.Core.Tools;
using ElevationScale.Ord.Host;

namespace ElevationScale.Ord.Tools
{
    /// <summary>T2-INPUT-11：读取 TextElement、TextNodeElement 或 Cell（含嵌套 Cell）内的全部显示文字。</summary>
    internal static class TextReader
    {
        public static IEnumerable<string> Read(Element el)
        {
            if (el == null) yield break;
            var tq = TextQuery.GetAsTextQuery(el);
            if (tq != null)
            {
                var ids = tq.GetTextPartIds(new TextQueryOptions());
                if (ids != null)
                {
                    foreach (TextPartId partId in ids)
                    {
                        var block = tq.GetTextPart(partId);
                        if (block != null)
                        {
                            string s = block.ToString();
                            if (!string.IsNullOrEmpty(s)) yield return s;
                        }
                    }
                    yield break;
                }
            }
            foreach (Element child in el.GetChildren())
                foreach (var s in Read(child))
                    yield return s;
        }
    }

    internal static class SelectionSetReader
    {
        public static List<(Element Element, DgnModelRef ModelRef)> RawElements()
        {
            var list = new List<(Element, DgnModelRef)>();
            if (!SelectionSetManager.IsActive()) return list;
            uint n = SelectionSetManager.NumSelected();
            for (uint i = 0; i < n; i++)
            {
                Element el = null;
                DgnModelRef mr = null;
                if (SelectionSetManager.GetElement(i, ref el, ref mr) == StatusInt.Success && el != null)
                    list.Add((el, mr));
            }
            return list;
        }

        public static List<RulerRecord> Rulers(OrdHost host)
        {
            var list = new List<RulerRecord>();
            var seen = new HashSet<RulerRecord>();
            foreach (var (el, mr) in RawElements())
            {
                if (mr is DgnAttachment) continue;
                var r = RulerIndex.Find(host, el);
                if (r != null && seen.Add(r)) list.Add(r);
            }
            return list;
        }
    }

    /// <summary>EL-02：读取配置变量 CIMROADS_ELEVATION_SCALEBAR_DEFFILE 指向的唯一 XML 定义库。</summary>
    internal static class LibraryProvider
    {
        static string EnsureDefaultLibraryPath()
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var folder = Path.Combine(docs, "ElevationRuler");
            var path = Path.Combine(folder, "ElevationScaleLibrary.xml");
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(path, DefinitionLibrary.NewLibraryXml(), new System.Text.UTF8Encoding(false));
            }
            return path;
        }

        internal static DefinitionLibrary ReadConfigured()
        {
            var name = DefinitionLibrary.ConfigVariable;
            var configured = ConfigurationManager.IsVariableDefined(name) ? ConfigurationManager.GetVariable(name) : null;
            if (!string.IsNullOrWhiteSpace(configured))
            {
                var configuredLib = DefinitionLibrary.Open(configured);
                if (configuredLib.State != LibraryState.Missing) return configuredLib;
                var fallback = DefinitionLibrary.Open(EnsureDefaultLibraryPath());
                if (fallback.State != LibraryState.Missing && fallback.State != LibraryState.Corrupt)
                    OrdHost.Instance?.Message($"配置变量 {name} 无效，已回退默认定义库：{fallback.Path}");
                return fallback;
            }
            return DefinitionLibrary.Open(EnsureDefaultLibraryPath());
        }

        /// <summary>
        /// 仅供宿主回归使用：非空时“写入用户配置文件”改写到该文件。宿主的用户配置文件位置由产品预定义且被锁定，
        /// 测试进程无法另指，不改向就会写入用户真实的配置文件。
        /// </summary>
        internal static string UserConfigFileOverride = null;

        /// <summary>
        /// T1-17 / TECH-23：把所选文件设为定义库。写入用户级配置变量（本次会话全部工具立即生效），
        /// 并写入宿主的用户配置文件（重启后仍生效）。返回 (错误, 提醒)：错误非空表示未采用。
        /// </summary>
        internal static (string Error, string Warning) ApplyUserPath(string path)
        {
            var name = DefinitionLibrary.ConfigVariable;
            var lib = DefinitionLibrary.Open(path);
            if (lib.State == LibraryState.Missing || lib.State == LibraryState.Corrupt) return (Messages.Format(lib.StateMessageId), null);

            string previous = ConfigurationManager.IsVariableDefined(name) ? ConfigurationManager.GetVariable(name) : null;
            if (ConfigurationManager.DefineVariable(name, path, ConfigurationVariableLevel.User) != BentleyStatus.Success)
                return ($"无法设置配置变量 {name}，定义库路径未更改", null);
            string effective = ConfigurationManager.GetVariable(name);
            if (!SamePath(effective, path))
            {
                // 变量被锁定或在宿主中另有取值时用户级设置不起作用，恢复原值并说明。
                if (previous != null) ConfigurationManager.DefineVariable(name, previous, ConfigurationVariableLevel.User);
                return ($"配置变量 {name} 的生效值仍为 {effective}，所选路径未被采用；请检查该变量是否被锁定", null);
            }

            string userCfg = UserConfigFileOverride ??
                (ConfigurationManager.IsVariableDefined("_USTN_USERCFG") ? ConfigurationManager.GetVariable("_USTN_USERCFG") : null);
            try
            {
                if (string.IsNullOrWhiteSpace(userCfg)) throw new InvalidOperationException("未取得用户配置文件位置（_USTN_USERCFG）");
                UserConfigFile.SetVariable(userCfg, name, path);
                return (null, null);
            }
            catch (Exception ex)
            {
                return (null, $"定义库已在本次会话切换为 {path}，但未能写入用户配置文件（{ex.Message}）；重新启动后将恢复为原路径。");
            }
        }

        static bool SamePath(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; }
        }

        public static DefinitionLibrary Current
        {
            get
            {
                try { return ReadConfigured(); }
                catch (Exception ex)
                {
                    OrdHost.Instance.Message($"读取 {DefinitionLibrary.ConfigVariable} 失败：{ex.Message}");
                    return DefinitionLibrary.Open(null);
                }
            }
        }
    }
}
