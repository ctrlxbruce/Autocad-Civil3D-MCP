using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;

namespace Civil3DMcp.Handlers
{
    /// <summary>
    /// AutoLISP routines, kept in two trusted folders: %APPDATA%\Civil3DMcp\lisp (yours, every project) and
    /// .civil3d-mcp\lisp next to the project's drawings. Only a .lsp file that sits in one of these folders is ever
    /// loaded (never a path Claude makes up), and a file that uses a function able to start programs, delete or
    /// write files, reach the registry or network, or load more code is refused when it is saved and again when it
    /// is run. The scan is a second line of defence, not a sandbox: it reads the text, so LISP that builds a
    /// function name at run time could get past it. Review what lisp.read shows before you let it run.
    /// </summary>
    public static class LispHandler
    {
        // Whole-word, case-insensitive. Each one can leave the drawing (programs, files, registry, network, other code).
        static readonly string[] Blocked =
        {
            "startapp", "vl-file-delete", "vl-file-rename", "vl-file-copy", "vl-mkdir", "vl-registry-write",
            "vl-registry-delete", "vlax-create-object", "vlax-get-or-create-object", "vlax-import-type-library",
            "vl-vbarun", "vl-vbaload", "vl-load-all", "load", "autoload", "arxload", "arxunload", "setenv",
            "vlax-add-cmd",
            "wscript", "scripting.filesystemobject", "powershell", "cmd.exe", "http", "https", "ftp",
            "secureload", "trustedpaths", "trusteddomains", "legacycodesearch", "acadlspasdoc",
            "netload", "appload", "vbarun", "vbaload", "script", "shell",
        };

        static readonly Regex WriteOpen = new(@"\(\s*open\s+[^()]*""\s*[wWaA]\s*""", RegexOptions.Compiled);
        static readonly Regex NamePattern = new(@"^[A-Za-z0-9_][A-Za-z0-9_\-. ]*\.lsp$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string UserDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Civil3DMcp", "lisp");

        /// <summary>.civil3d-mcp\lisp of the project that holds this drawing (walking up from its folder), or null.</summary>
        public static string ProjectDir(Document d)
        {
            var root = ProjectRoot(d);
            return root == null ? null : Path.Combine(root, "lisp");
        }

        /// <summary>The .civil3d-mcp folder of the project that holds this drawing (walking up from its folder), or null.</summary>
        public static string ProjectRoot(Document d)
        {
            try
            {
                // A new drawing reports its template as its file name, so only a saved .dwg has a project.
                var file = d.Database.Filename;
                if (!d.IsNamedDrawing || !File.Exists(file) || !file.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)) return null;
                var dir = Path.GetDirectoryName(file);
                while (!string.IsNullOrEmpty(dir))
                {
                    var p = Path.Combine(dir, ".civil3d-mcp");
                    if (Directory.Exists(p)) return p;
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch { }
            return null;
        }

        /// <summary>Why this text may not be kept or run, or null when the scan finds nothing.</summary>
        public static string Scan(string text)
        {
            var low = text.ToLowerInvariant();
            var hits = new List<string>();
            foreach (var w in Blocked)
                if (Regex.IsMatch(low, @"(?<![a-z0-9\-*:!])" + Regex.Escape(w) + @"(?![a-z0-9_\-*:!])")) hits.Add(w);
            if (WriteOpen.IsMatch(text)) hits.Add("open for writing");
            // Commands sent from LISP: (command "_.QUIT") and the like. Only the command name right after command /
            // command-s / vl-cmdf is checked, so prompt text such as "Exit" or "Type" doesn't count. (exit) and (quit)
            // as functions only end the routine.
            foreach (Match m in Regex.Matches(text, @"\(\s*(?:command|command-s|vl-cmdf)\s+""([^""]*)""", RegexOptions.IgnoreCase))
                foreach (var raw in m.Groups[1].Value.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var word = raw.TrimStart('_', '.', '-', '+', '\'');
                    if (Security.IsBlockedCommand(word)) hits.Add("the " + word.ToUpperInvariant() + " command");
                }
            return hits.Count == 0 ? null
                : "uses " + string.Join(", ", hits.Distinct().Take(8)) + " (can start programs, change files, the registry or "
                  + "security settings, or load more code)";
        }

        static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).Substring(0, 16).ToLowerInvariant();

        static string CheckName(string name)
        {
            name = (name ?? "").Trim();
            if (name.IndexOfAny(new[] { '\\', '/', ':', '"' }) >= 0 || name.Contains("..") || !NamePattern.IsMatch(name))
                throw new ArgumentException("name must be a plain file name such as 'renum.lsp' (letters, digits, _ - . and spaces), without a folder.");
            return name;
        }

        static IEnumerable<(string scope, string dir)> Folders(Document d)
        {
            var p = ProjectDir(d);
            if (p != null) yield return ("project", p);
            yield return ("my", UserDir);
        }

        static (string scope, string path) Find(Document d, string name)
        {
            foreach (var (scope, dir) in Folders(d))
            {
                var f = Path.Combine(dir, name);
                if (File.Exists(f)) return (scope, f);
            }
            throw new FileNotFoundException($"No LISP file '{name}' in your lisp folder or the project's. Use lisp_list to see what exists.");
        }

        static object Trust(string dir)
        {
            string tp = null, sl = null;
            try { tp = Convert.ToString(Application.GetSystemVariable("TRUSTEDPATHS")); } catch { }
            try { sl = Convert.ToString(Application.GetSystemVariable("SECURELOAD")); } catch { }
            bool inTrusted = tp != null && tp.Split(';').Any(x => x.Trim().TrimEnd('\\', '*', '.').Equals(dir, StringComparison.OrdinalIgnoreCase)
                                                                    || dir.StartsWith(x.Trim().TrimEnd('\\', '*', '.') + "\\", StringComparison.OrdinalIgnoreCase));
            return new { secureload = sl, in_trusted_paths = inTrusted };
        }

        [Tool("lisp.list", ReadOnly = true)]
        public static object List(Args a, Ctx c)
        {
            var files = new List<object>();
            var folders = new List<object>();
            foreach (var (scope, dir) in Folders(c.Doc))
            {
                folders.Add(new { scope, folder = dir, exists = Directory.Exists(dir), trust = Trust(dir) });
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir, "*.lsp").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var bytes = File.ReadAllBytes(f);
                    files.Add(new { name = Path.GetFileName(f), scope, size = bytes.Length, sha256 = Sha(bytes),
                                    refused = Scan(Encoding.UTF8.GetString(bytes)) });
                }
            }
            return new
            {
                files, folders,
                note = "A 'refused' file will not run. If in_trusted_paths is false and SECURELOAD is on, Civil 3D asks you "
                       + "before loading from that folder; add the folder to Options > Files > Trusted Locations yourself."
            };
        }

        [Tool("lisp.read", ReadOnly = true)]
        public static object Read(Args a, Ctx c)
        {
            var name = CheckName(a.NeedStr("name"));
            var (scope, path) = Find(c.Doc, name);
            var bytes = File.ReadAllBytes(path);
            var text = Encoding.UTF8.GetString(bytes);
            const int Max = 60000;
            return new { name, scope, size = bytes.Length, sha256 = Sha(bytes), refused = Scan(text),
                         truncated = text.Length > Max, source = text.Length > Max ? text.Substring(0, Max) : text };
        }

        [Tool("lisp.save", NoPreview = "writes a file in your lisp folder")]
        public static object Save(Args a, Ctx c)
        {
            var name = CheckName(a.NeedStr("name"));
            var text = a.NeedStr("source");
            if (text.Length > 200000) throw new ArgumentException("source is longer than 200,000 characters.");
            var why = Scan(text);
            if (why != null) throw new InvalidOperationException($"Not saved: the routine {why}.");
            var scope = (a.Str("scope", "my") ?? "my").ToLowerInvariant();
            string dir;
            if (scope == "project")
            {
                dir = ProjectDir(c.Doc);
                if (dir == null)
                    throw new InvalidOperationException("This drawing has no .civil3d-mcp folder above it, so there is no project to save to. "
                        + "Use scope 'my', or create the project folder with standards_save first.");
            }
            else if (scope == "my") dir = UserDir;
            else throw new ArgumentException("scope must be 'my' or 'project'.");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, name);
            bool existed = File.Exists(path);
            if (existed && !a.Bool("overwrite"))
                throw new InvalidOperationException($"'{name}' already exists in the {scope} folder. Pass overwrite: true to replace it.");
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return new { saved = name, scope, folder = dir, replaced = existed, size = new FileInfo(path).Length,
                         sha256 = Sha(File.ReadAllBytes(path)) };
        }

        [Tool("lisp.run", NoPreview = "queues AutoLISP for the command line, which would run after the preview")]
        public static object Run(Args a, Ctx c)
        {
            var name = CheckName(a.NeedStr("name"));
            var (scope, path) = Find(c.Doc, name);
            var bytes = File.ReadAllBytes(path);
            var why = Scan(Encoding.UTF8.GetString(bytes));
            if (why != null) throw new InvalidOperationException($"Not run: {name} {why}.");
            var want = a.Str("sha256");
            if (!string.IsNullOrEmpty(want) && !Sha(bytes).Equals(want.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The file changed since you read it (the checksum differs). Read it again with lisp_read first.");
            var lispPath = path.Replace('\\', '/');
            if (lispPath.IndexOfAny(new[] { '"', '\r', '\n', '\t' }) >= 0 || lispPath.Any(char.IsControl))
                throw new InvalidOperationException("The file's folder has a character that can't be sent to the command line.");

            var sb = new StringBuilder();
            sb.Append("(load \"").Append(lispPath).Append("\")\n");
            var cmd = a.Str("command");
            if (!string.IsNullOrWhiteSpace(cmd))
            {
                cmd = cmd.Trim();
                if (!Regex.IsMatch(cmd, @"^[A-Za-z_][A-Za-z0-9_\-]*$"))
                    throw new ArgumentException("command must be the name of a command the file defines, for example 'MYCMD' (no spaces or brackets).");
                Security.CheckCommand(cmd);
                sb.Append(cmd).Append('\n');
                if (a.Has("inputs"))
                    foreach (var line in a.Strs("inputs"))
                    {
                        if (line.Any(ch => char.IsControl(ch)) || line.Contains('(') || line.Contains('"'))
                            throw new ArgumentException("An input line may not contain brackets, quotes or control characters.");
                        Security.CheckCommand(line);
                        sb.Append(line).Append('\n');
                    }
            }
            c.Send(sb.ToString(), true, false, true);
            return new { queued = name, scope, sha256 = Sha(bytes), command = string.IsNullOrWhiteSpace(cmd) ? null : cmd,
                         note = "Civil 3D runs it right after this reply and a LISP routine's result is not returned: "
                                + "check the drawing (query_list, doc_summary or doc_image). The undo steps are unknown, so doc_undo can't reach "
                                + "behind it; use Ctrl+Z in Civil 3D." };
        }
    }
}
