using System;
using System.Collections.Generic;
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
        internal static DefinitionLibrary ReadConfigured()
        {
            var name = DefinitionLibrary.ConfigVariable;
            return DefinitionLibrary.Open(ConfigurationManager.IsVariableDefined(name)
                ? ConfigurationManager.GetVariable(name) : null);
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
