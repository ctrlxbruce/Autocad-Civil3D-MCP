using System;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Autodesk.AutoCAD.ApplicationServices;

namespace Civil3DMcp
{
    /// <summary>
    /// A plain-text record of every change Claude makes, every refusal and every permission answer, in
    /// %LOCALAPPDATA%\Civil3DMcp\audit.log (only this Windows user can read it). One line per event:
    /// time | drawing | tool | outcome | what changed | arguments (shortened). Rolled over at 5 MB.
    /// </summary>
    internal static class Audit
    {
        const long MaxBytes = 5 * 1024 * 1024;
        static readonly object Gate = new();

        public static string LogFile => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Civil3DMcp", "audit.log");

        public static void Tool(Document d, string tool, JsonObject args, JsonObject reply)
        {
            bool ok = reply?["ok"]?.GetValue<bool>() == true;
            string outcome = ok ? "ok" : "refused/failed: " + Short(reply?["error"]?.ToString(), 160);
            string changes = reply?["changes"] is JsonObject ch ? Short(ch.ToJsonString(), 300) : "";
            Write(d, tool, outcome, changes, ArgsText(args));
        }

        public static void Permission(Document d, string tool, bool yes) =>
            Write(d, tool, yes ? "permission: user said Yes" : "permission: user said No", "", "");

        static string ArgsText(JsonObject args)
        {
            if (args == null) return "";
            var copy = (JsonObject)args.DeepClone();
            if (copy["code"] != null) copy["code"] = Short(copy["code"].ToString(), 120);   // scripts can be long
            return Short(copy.ToJsonString(), 300);
        }

        static string Short(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Replace("|", "/");
            return s.Length <= max ? s : s.Substring(0, max) + "...";
        }

        static void Write(Document d, string tool, string outcome, string changes, string args)
        {
            try
            {
                string name = d != null ? DocIds.Name(d) : "-";
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | {name} | {tool} | {outcome} | {changes} | {args}{Environment.NewLine}";
                lock (Gate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LogFile));
                    var fi = new FileInfo(LogFile);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        var old = Path.ChangeExtension(LogFile, ".1.log");
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(LogFile, old);
                    }
                    File.AppendAllText(LogFile, line, new UTF8Encoding(false));
                }
            }
            catch { }   // the log must never break a tool call
        }
    }
}
