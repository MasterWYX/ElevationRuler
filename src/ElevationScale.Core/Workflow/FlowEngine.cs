using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace ElevationScale.Core.Workflow
{
    public sealed class FlowStep { public string To, Do, Status, Prompt; public bool Exit => To == "EXIT"; }

    /// <summary>
    /// 表驱动阶段状态机：flows.json（嵌入资源）为唯一状态定义，Python 校验脚本读取同一文件。
    /// 宿主在每个 CIF 事件（OnDataButton / OnResetButton / Esc / 对话框结果）调用 Fire，按返回值执行动作、切换提示。
    /// </summary>
    public sealed class FlowEngine
    {
        readonly Dictionary<string, Dictionary<string, List<Rule>>> _on = new Dictionary<string, Dictionary<string, List<Rule>>>();
        readonly Dictionary<string, string> _prompt = new Dictionary<string, string>();
        public string Initial { get; }
        public string Stage { get; private set; }
        public bool Executing { get; set; }

        sealed class Rule { public string If, To, Do, Status; }

        public FlowEngine(string flowName, string json = null)
        {
            var root = MiniJson.Parse(json ?? LoadResource()) as Dictionary<string, object>;
            var f = (Dictionary<string, object>)root[flowName];
            Initial = Stage = (string)f["initial"];
            foreach (var st in (Dictionary<string, object>)f["stages"])
            {
                var sd = (Dictionary<string, object>)st.Value;
                _prompt[st.Key] = (string)sd["prompt"];
                var ev = new Dictionary<string, List<Rule>>();
                foreach (var e in (Dictionary<string, object>)sd["on"])
                    ev[e.Key] = ((List<object>)e.Value).Cast<Dictionary<string, object>>().Select(r => new Rule
                    { If = G(r, "if"), To = G(r, "to"), Do = G(r, "do"), Status = G(r, "status") }).ToList();
                _on[st.Key] = ev;
            }
        }
        static string G(Dictionary<string, object> d, string k) => d.TryGetValue(k, out var v) ? (string)v : null;

        public string Prompt => _prompt[Stage];
        public void Reset() { Stage = Initial; Executing = false; }

        /// <summary>Esc（T2-UI-03）：执行中 → 中断回滚后退出；否则退出。输入框未提交值的取消由宿主先处理。</summary>
        public FlowStep Escape() => new FlowStep { To = "EXIT", Do = Executing ? "abort_rollback" : "clear" };

        public FlowStep Fire(string evt, IDictionary<string, bool> cond = null)
        {
            cond = cond ?? new Dictionary<string, bool>();
            if (evt == "esc") return Escape();
            if (!_on[Stage].TryGetValue(evt, out var rules)) return new FlowStep { Prompt = Prompt };   // 未定义事件无效果（如 Enter，ENTER-01）
            foreach (var r in rules)
            {
                if (r.If != null && !Eval(r.If, cond)) continue;
                if (r.To != null && r.To != "EXIT") Stage = r.To;
                return new FlowStep { To = r.To, Do = r.Do, Status = r.Status, Prompt = r.To == "EXIT" ? null : Prompt };
            }
            return new FlowStep { Prompt = Prompt };
        }

        /// <summary>条件表达式：标识符、!、&amp;、|（| 优先级低于 &amp;），无括号。</summary>
        public static bool Eval(string expr, IDictionary<string, bool> c) =>
            expr.Split('|').Any(or => or.Split('&').All(t =>
            {
                var s = t.Trim(); bool neg = s.StartsWith("!"); if (neg) s = s.Substring(1).Trim();
                bool v = c.TryGetValue(s, out var b) && b; return neg ? !v : v;
            }));

        static string LoadResource()
        {
            var asm = typeof(FlowEngine).GetTypeInfo().Assembly;
            var name = asm.GetManifestResourceNames().First(n => n.EndsWith("flows.json"));
            using (var s = asm.GetManifestResourceStream(name)) using (var r = new StreamReader(s)) return r.ReadToEnd();
        }
    }

    /// <summary>最小 JSON 解析（对象、数组、字符串、数字、布尔、null），避免 netstandard2.0 额外依赖。</summary>
    public static class MiniJson
    {
        public static object Parse(string s) { int i = 0; var v = Val(s, ref i); return v; }
        static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
        static object Val(string s, ref int i)
        {
            Ws(s, ref i);
            char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>(); i++; Ws(s, ref i);
                if (s[i] == '}') { i++; return d; }
                while (true) { Ws(s, ref i); var k = Str(s, ref i); Ws(s, ref i); i++; d[k] = Val(s, ref i); Ws(s, ref i); if (s[i++] == '}') return d; }
            }
            if (c == '[')
            {
                var l = new List<object>(); i++; Ws(s, ref i);
                if (s[i] == ']') { i++; return l; }
                while (true) { l.Add(Val(s, ref i)); Ws(s, ref i); if (s[i++] == ']') return l; }
            }
            if (c == '"') return Str(s, ref i);
            if (s.Substring(i).StartsWith("true")) { i += 4; return true; }
            if (s.Substring(i).StartsWith("false")) { i += 5; return false; }
            if (s.Substring(i).StartsWith("null")) { i += 4; return null; }
            var m = Regex.Match(s.Substring(i), @"^-?\d+(\.\d+)?([eE][+-]?\d+)?"); i += m.Length;
            return double.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        static string Str(string s, ref int i)
        {
            var sb = new System.Text.StringBuilder(); i++;
            while (s[i] != '"')
            {
                if (s[i] == '\\') { i++; char e = s[i]; sb.Append(e == 'n' ? '\n' : e == 't' ? '\t' : e == 'u' ? (char)Convert.ToInt32(s.Substring(i + 1, 4), 16) : e); if (e == 'u') i += 4; }
                else sb.Append(s[i]);
                i++;
            }
            i++; return sb.ToString();
        }
    }
}

namespace ElevationScale.Core.Workflow
{
    /// <summary>范围类工具的符号提示映射（flows.json → scope_prompts）。</summary>
    public static class ScopePrompts
    {
        public static string Resolve(string toolKey, string symbol, string json = null)
        {
            if (symbol == null || symbol.StartsWith("V-") || symbol.StartsWith("T")) return symbol;
            var root = (System.Collections.Generic.Dictionary<string, object>)MiniJson.Parse(json ?? FlowEngineResource.Text);
            var map = (System.Collections.Generic.Dictionary<string, object>)((System.Collections.Generic.Dictionary<string, object>)root["scope_prompts"])[toolKey];
            return map.TryGetValue(symbol, out var v) ? (string)v : symbol;
        }
    }

    static class FlowEngineResource
    {
        static string _t;
        public static string Text
        {
            get
            {
                if (_t != null) return _t;
                var asm = System.Reflection.IntrospectionExtensions.GetTypeInfo(typeof(FlowEngine)).Assembly;
                foreach (var n in asm.GetManifestResourceNames())
                    if (n.EndsWith("flows.json")) using (var r = new System.IO.StreamReader(asm.GetManifestResourceStream(n))) return _t = r.ReadToEnd();
                throw new System.IO.FileNotFoundException("flows.json");
            }
        }
    }
}
