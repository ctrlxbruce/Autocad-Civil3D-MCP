using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Civil3DMcp.Handlers
{
    /// <summary>
    /// Runs the commands of the ENCivil plugin, when its bundle is installed (%APPDATA%\Autodesk\ApplicationPlugins\
    /// ENCivil.bundle). The command list is read from the bundle's PackageContents.xml, so a command Claude names
    /// must exist there; nothing else is ever sent. The commands are Civil 3D commands (they ask their questions on the
    /// command line), so the optional "inputs" are typed to them one line each, the same checks as doc_run_command.
    /// </summary>
    public static class EncivilHandler
    {
        // Opens another drawing or changes which drawing is current: Claude would lose track of the drawing it works on.
        static readonly HashSet<string> NotThroughClaude = new(StringComparer.OrdinalIgnoreCase)
            { "ENC_TESTDATA", "ENC_TESTDATA_BUILD" };

        // Only show or check; they never change a drawing. The rest may.
        static readonly HashSet<string> LooksOnly = new(StringComparer.OrdinalIgnoreCase)
            { "ENC_ABOUT", "ENC_LOGS", "ENC_CONFIG_CHECK", "ENC_RELOAD" };

        static string Bundle => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk", "ApplicationPlugins", "ENCivil.bundle");

        static XElement Manifest()
        {
            var f = Path.Combine(Bundle, "PackageContents.xml");
            if (!File.Exists(f))
                throw new FileNotFoundException("The ENCivil plugin is not installed on this PC (no ENCivil.bundle in the ApplicationPlugins folder).");
            return XDocument.Load(f).Root;
        }

        static List<string> Commands() =>
            Manifest().Descendants("Command").Select(x => (string)x.Attribute("Global")).Where(x => !string.IsNullOrEmpty(x)).ToList();

        // Method summaries from the plugin's XML docs, matched by name (ENC_LAYER_STD -> LayerStd).
        static Dictionary<string, string> Summaries()
        {
            var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var f = Directory.GetFiles(Bundle, "ENCivil.Commands.xml", SearchOption.AllDirectories).FirstOrDefault();
                if (f == null) return res;
                foreach (var m in XDocument.Load(f).Descendants("member"))
                {
                    var n = (string)m.Attribute("name") ?? "";
                    if (!n.StartsWith("M:ENCivil.Commands.")) continue;
                    var method = n.Substring(n.LastIndexOf('.') + 1);
                    var s = Regex.Replace(((string)m.Element("summary")) ?? "", @"\s+", " ").Trim();
                    if (s.Length > 0 && !res.ContainsKey(method)) res[method] = s;
                }
            }
            catch { }
            return res;
        }

        [Tool("encivil.info", ReadOnly = true)]
        public static object Info(Args a, Ctx c)
        {
            var root = Manifest();
            var sum = Summaries();
            var cmds = Commands().Select(cmd =>
            {
                var key = cmd.Substring(4).Replace("_", "");
                var desc = sum.Where(kv => kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Value).FirstOrDefault();
                return new
                {
                    command = cmd,
                    does = desc,
                    changes_drawing = !LooksOnly.Contains(cmd),
                    through_claude = !NotThroughClaude.Contains(cmd),
                };
            }).ToList();
            var config = new Dictionary<string, string>();
            var cfg = Path.Combine(Bundle, "Contents", "config");
            if (Directory.Exists(cfg))
                foreach (var f in Directory.GetFiles(cfg, "*.json"))
                {
                    var t = File.ReadAllText(f);
                    config[Path.GetFileName(f)] = t.Length > 8000 ? t.Substring(0, 8000) + "..." : t;
                }
            return new
            {
                installed = true,
                version = (string)root.Attribute("AppVersion"),
                series = ((string)root.Descendants("RuntimeRequirements").FirstOrDefault()?.Attribute("SeriesMin")) + " to "
                         + ((string)root.Descendants("RuntimeRequirements").FirstOrDefault()?.Attribute("SeriesMax")),
                commands = cmds,
                config_files = config,
                note = "Run a command with encivil_run. The commands ask their questions on the command line: pass the answers in 'inputs', "
                       + "one per line (an empty string is Enter). Most start with a dry run or a report; read what Civil 3D prints and say it to the user."
            };
        }

        [Tool("encivil.run", NoPreview = "sends an ENCivil command to the command line, which would run after the preview")]
        public static object Run(Args a, Ctx c)
        {
            var cmd = a.NeedStr("command").Trim().ToUpperInvariant();
            if (!Commands().Contains(cmd, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException($"{cmd} is not an ENCivil command. Use encivil_info to see the list.");
            if (NotThroughClaude.Contains(cmd))
                throw new InvalidOperationException($"{cmd} opens a new drawing, so it is not run through Claude (the MCP stays on the drawing you chose). Type it in Civil 3D yourself.");
            var sb = new System.Text.StringBuilder(cmd).Append('\n');
            if (a.Has("inputs"))
                foreach (var line in a.Strs("inputs"))
                {
                    if (line.Any(ch => char.IsControl(ch)) || line.Contains('('))
                        throw new ArgumentException("An input line may not contain brackets or control characters.");
                    Security.CheckCommand(line);
                    sb.Append(line).Append('\n');
                }
            c.Send(sb.ToString(), true, false, true);
            return new { queued = cmd, inputs = a.Has("inputs") ? a.Strs("inputs").Count : 0,
                         note = "Civil 3D runs it right after this reply. Read the command line or check the drawing (query_list, doc_summary, doc_image). "
                                + "If it waits for another answer the drawing is busy until the user finishes or presses Esc." };
        }
    }
}
