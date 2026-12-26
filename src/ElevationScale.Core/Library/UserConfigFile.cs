using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ElevationScale.Core.Library
{
    /// <summary>
    /// TECH-23：把用户级配置变量写入宿主的用户配置文件（*.ucf），使所选定义库路径在重启后仍然生效。
    /// 只改动目标变量所在的行，其余内容、换行与编码保持不变；写入经临时文件原子替换。
    /// </summary>
    public static class UserConfigFile
    {
        static readonly UTF8Encoding Utf8Bom = new UTF8Encoding(true);

        /// <summary>设置 <paramref name="name"/> = <paramref name="value"/>：已有定义则原位替换并去掉重复行，否则追加在末尾。</summary>
        public static void SetVariable(string file, string name, string value)
        {
            if (string.IsNullOrWhiteSpace(file)) throw new ArgumentException("用户配置文件路径为空", nameof(file));
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("变量名为空", nameof(name));
            if (value == null || value.IndexOfAny(new[] { '\r', '\n' }) >= 0) throw new ArgumentException("变量值不能为空或含换行", nameof(value));

            Encoding encoding = Utf8Bom;
            string text = "";
            if (File.Exists(file))
            {
                var bytes = File.ReadAllBytes(file);
                encoding = Detect(bytes);
                text = encoding.GetString(bytes, encoding.GetPreamble().Length, bytes.Length - encoding.GetPreamble().Length);
                // 无 BOM 的文件按系统代码页读取；含非 ASCII 字符时改用带 BOM 的 UTF-8 写回，避免路径中的中文被误读。
                if (encoding.GetPreamble().Length == 0 && (text.Any(c => c > 127) || value.Any(c => c > 127))) encoding = Utf8Bom;
            }

            string newline = text.Contains("\r\n") || !text.Contains("\n") ? "\r\n" : "\n";
            var lines = text.Length == 0 ? new List<string>() : text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();
            if (lines.Count > 0 && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);

            var definition = new Regex(@"^\s*" + Regex.Escape(name) + @"\s*[=<>:]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            string line = name + " = " + value;
            int first = lines.FindIndex(l => definition.IsMatch(l));
            if (first < 0) lines.Add(line);
            else
            {
                lines[first] = line;
                for (int i = lines.Count - 1; i > first; i--)
                    if (definition.IsMatch(lines[i])) lines.RemoveAt(i);
            }

            string tmp = file + ".tmp";
            File.WriteAllText(tmp, string.Join(newline, lines) + newline, encoding);
            if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
        }

        /// <summary>读取文件中该变量最后一次以 = 定义的值；未定义返回 null。</summary>
        public static string GetVariable(string file, string name)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return null;
            var bytes = File.ReadAllBytes(file);
            var encoding = Detect(bytes);
            string text = encoding.GetString(bytes, encoding.GetPreamble().Length, bytes.Length - encoding.GetPreamble().Length);
            var definition = new Regex(@"^\s*" + Regex.Escape(name) + @"\s*=\s*(.*?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            string found = null;
            foreach (var l in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                var m = definition.Match(l);
                if (m.Success) found = m.Groups[1].Value;
            }
            return found;
        }

        static Encoding Detect(byte[] b)
        {
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Utf8Bom;
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode;
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode;
            return Encoding.Default;
        }
    }
}
