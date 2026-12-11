using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;

namespace Civil3DMcp.Handlers
{
    /// <summary>
    /// Dynamo graphs (.dyn), kept in two trusted folders like the AutoLISP routines: %APPDATA%\Civil3DMcp\dynamo (yours,
    /// every project) and .civil3d-mcp\dynamo next to the project's drawings. A graph is run with Civil 3D's own
    /// AeccRunDynamoScript command (the "Run Dynamo script" feature: no Dynamo window), on a private copy under
    /// %LOCALAPPDATA%\Civil3DMcp\run: the copy is what was scanned and what runs, and it is where the values given as
    /// "inputs" are written. (The command reports "does not exist" for files under AppData\Roaming, tested, hence the copy.)
    ///
    /// The scan reads the graph's JSON and refuses Python nodes, custom nodes and packages (which can't be checked), and
    /// nodes that write, move or delete files, start programs or use the web. It is a second line of defence, not a
    /// sandbox. What Civil 3D printed while the graph ran (warnings, "does not exist", "Dynamo is open") is collected
    /// from Civil 3D's own command-line log, switched on only for the run and put back as it was.
    /// </summary>
    public static class DynamoHandler
    {
        const string RunCommand = "AeccRunDynamoScript";

        // Whole-word, case-insensitive. Each can leave the drawing: Python, files written or deleted, programs, web, e-mail.
        static readonly Regex Deny = new(
            @"\b(python\w*|ironpython|cpython|FileSystem\.\w+|File\.(Write|Delete|Move|Copy|Append|Create|Replace)\w*|Directory\.\w+|"
            + @"Process\w*|Environment\.\w+|Web\w*\.\w+|Http\w*|Url\w*|Download\w*|Upload\w*|Email|Registry|Assembly|Reflection|"
            + @"Activator|Shell|Export(Excel|CSV)\w*|Excel\.(Write|Save|Export)\w*|WriteText|WriteLine|RunScript|RunCommand|"
            + @"DSCore\.IO\.\w+|SaveAs\w*)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex NamePattern = new(@"^[A-Za-z0-9_][A-Za-z0-9_\-. ]*\.dyn$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string UserDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Civil3DMcp", "dynamo");

        static string RunDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Civil3DMcp", "run");

        static string ProjectDir(Document d)
        {
            var root = LispHandler.ProjectRoot(d);
            return root == null ? null : Path.Combine(root, "dynamo");
        }

        static IEnumerable<(string scope, string dir)> Folders(Document d)
        {
            var p = ProjectDir(d);
            if (p != null) yield return ("project", p);
            yield return ("my", UserDir);
        }

        static string CheckName(string name)
        {
            name = (name ?? "").Trim();
            if (name.IndexOfAny(new[] { '\\', '/', ':', '"' }) >= 0 || name.Contains("..") || !NamePattern.IsMatch(name))
                throw new ArgumentException("name must be a plain file name such as 'levels.dyn' (letters, digits, _ - . and spaces), without a folder.");
            return name;
        }

        static (string scope, string path) Find(Document d, string name)
        {
            foreach (var (scope, dir) in Folders(d))
            {
                var f = Path.Combine(dir, name);
                if (File.Exists(f)) return (scope, f);
            }
            throw new FileNotFoundException($"No Dynamo graph '{name}' in your dynamo folder or the project's. Use dynamo_list to see what exists.");
        }

        static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).Substring(0, 16).ToLowerInvariant();

        static string S(JsonNode n)
        {
            try { return n == null ? "" : (n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToString()); }
            catch { return ""; }
        }

        static bool RunnerAvailable() =>
            Autodesk.AutoCAD.Internal.Utils.IsCommandNameInUse(RunCommand).ToString() != "NoneCmd";

        /// <summary>Why this graph may not be kept or run, or null when the scan finds nothing.</summary>
        public static string Scan(string text, out JsonObject root)
        {
            root = null;
            JsonNode parsed;
            try { parsed = JsonNode.Parse(text.TrimStart('﻿')); }
            catch { return "is not valid JSON (Dynamo 2 and later save graphs as JSON)"; }
            root = parsed as JsonObject;
            if (root == null || root["Nodes"] is not JsonArray nodes) return "is not a Dynamo graph (no Nodes list)";
            var hits = new List<string>();
            if (root["Dependencies"] is JsonArray deps && deps.Count > 0) hits.Add("custom nodes (Dependencies)");
            if (root["NodeLibraryDependencies"] is JsonArray libs && libs.Count > 0) hits.Add("packages or external libraries");
            foreach (var node in nodes.OfType<JsonObject>())
            {
                var kind = S(node["ConcreteType"]) + " " + S(node["NodeType"]);
                if (Regex.IsMatch(kind, "Python", RegexOptions.IgnoreCase)) hits.Add("a Python node");
                foreach (var t in new[] { S(node["FunctionSignature"]), S(node["Code"]), S(node["Name"]), kind })
                    if (t.Length > 0)
                    {
                        var m = Deny.Match(t);
                        if (m.Success) hits.Add(m.Value);
                    }
            }
            return hits.Count == 0 ? null
                : "uses " + string.Join(", ", hits.Distinct().Take(8)) + " (can run Python, change or delete files, start programs, "
                  + "use the web, or load code that can't be checked)";
        }

        // ---------------------------------------------------------------- list / read

        [Tool("dynamo.list", ReadOnly = true)]
        public static object List(Args a, Ctx c)
        {
            var files = new List<object>();
            var folders = new List<object>();
            foreach (var (scope, dir) in Folders(c.Doc))
            {
                folders.Add(new { scope, folder = dir, exists = Directory.Exists(dir) });
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir, "*.dyn").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var bytes = File.ReadAllBytes(f);
                    files.Add(new { name = Path.GetFileName(f), scope, size = bytes.Length, sha256 = Sha(bytes),
                                    refused = Scan(Encoding.UTF8.GetString(bytes), out _) });
                }
            }
            return new
            {
                runner_available = RunnerAvailable(), files, folders,
                note = "A 'refused' graph will not run. Run one with dynamo_run, then call dynamo_result to see what Dynamo printed."
            };
        }

        [Tool("dynamo.read", ReadOnly = true)]
        public static object Read(Args a, Ctx c)
        {
            var name = CheckName(a.NeedStr("name"));
            var (scope, path) = Find(c.Doc, name);
            var bytes = File.ReadAllBytes(path);
            var refused = Scan(Encoding.UTF8.GetString(bytes), out var root);
            if (root == null) return new { name, scope, size = bytes.Length, sha256 = Sha(bytes), refused };
            var nodes = (root["Nodes"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
            string Short(string t) { var i = t.IndexOf(','); t = i > 0 ? t.Substring(0, i) : t; return t.Substring(t.LastIndexOf('.') + 1); }
            var byType = nodes.GroupBy(n => string.IsNullOrEmpty(S(n["NodeType"])) ? Short(S(n["ConcreteType"])) : S(n["NodeType"]))
                              .ToDictionary(g => g.Key, g => g.Count());
            var inputs = (root["Inputs"] as JsonArray)?.OfType<JsonObject>()
                .Select(i => new { name = S(i["Name"]), type = S(i["Type"]), value = S(i["Value"]), description = S(i["Description"]) }).ToList();
            var outputs = (root["Outputs"] as JsonArray)?.OfType<JsonObject>().Select(o => S(o["Name"])).ToList();
            var code = nodes.Where(n => S(n["NodeType"]) == "CodeBlockNode").Select(n => S(n["Code"]))
                            .Select(t => t.Length > 700 ? t.Substring(0, 700) + "..." : t).Take(15).ToList();
            var functions = nodes.Select(n => S(n["FunctionSignature"])).Where(t => t.Length > 0).Distinct().Take(40).ToList();
            return new { name, scope, size = bytes.Length, sha256 = Sha(bytes), refused, graph_name = S(root["Name"]),
                         description = S(root["Description"]), dynamo_version = S(root["View"]?["Dynamo"]?["Version"]),
                         inputs, outputs, node_count = nodes.Count, nodes_by_type = byType, code_blocks = code, functions };
        }

        // ---------------------------------------------------------------- save

        [Tool("dynamo.save", NoPreview = "writes a file in your dynamo folder")]
        public static object Save(Args a, Ctx c)
        {
            var name = CheckName(a.NeedStr("name"));
            string text;
            if (a.Has("code"))
                text = CodeGraph(Path.GetFileNameWithoutExtension(name), a.Str("description") ?? "", a.NeedStr("code"));
            else
                text = a.NeedStr("graph");
            if (text.Length > 1_000_000) throw new ArgumentException("The graph is longer than 1,000,000 characters.");
            var why = Scan(text, out _);
            if (why != null) throw new InvalidOperationException($"Not saved: the graph {why}.");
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

        /// <summary>A graph with one Code Block node: DesignScript code, run once.</summary>
        static string CodeGraph(string title, string description, string code)
        {
            string Id() => Guid.NewGuid().ToString("N");
            var nodeId = Id();
            var g = new JsonObject
            {
                ["Uuid"] = Guid.NewGuid().ToString(), ["IsCustomNode"] = false, ["Description"] = description, ["Name"] = title,
                ["ElementResolver"] = new JsonObject { ["ResolutionMap"] = new JsonObject() },
                ["Inputs"] = new JsonArray(), ["Outputs"] = new JsonArray(),
                ["Nodes"] = new JsonArray(new JsonObject
                {
                    ["ConcreteType"] = "Dynamo.Graph.Nodes.CodeBlockNodeModel, DynamoCore", ["Code"] = code, ["Id"] = nodeId,
                    ["NodeType"] = "CodeBlockNode", ["Inputs"] = new JsonArray(),
                    ["Outputs"] = new JsonArray(new JsonObject
                    {
                        ["Id"] = Id(), ["Name"] = "", ["Description"] = "Value of expression at line 1", ["UsingDefaultValue"] = false,
                        ["Level"] = 2, ["UseLevels"] = false, ["KeepListStructure"] = false
                    }),
                    ["Replication"] = "Disabled", ["Description"] = "Allows for DesignScript code to be authored directly"
                }),
                ["Connectors"] = new JsonArray(), ["Dependencies"] = new JsonArray(), ["NodeLibraryDependencies"] = new JsonArray(),
                ["EnableLegacyPolyCurveBehavior"] = true, ["Thumbnail"] = "", ["GraphDocumentationURL"] = null,
                ["ExtensionWorkspaceData"] = new JsonArray(), ["Author"] = "None",
                ["Linting"] = new JsonObject { ["activeLinter"] = "None", ["activeLinterId"] = "7b75fb44-43fd-4631-a878-29f4d5d8399a",
                                               ["warningCount"] = 0, ["errorCount"] = 0 },
                ["Bindings"] = new JsonArray(),
                ["View"] = new JsonObject
                {
                    ["Dynamo"] = new JsonObject { ["ScaleFactor"] = 1.0, ["HasRunWithoutCrash"] = true, ["IsVisibleInDynamoLibrary"] = true,
                                                  ["Version"] = "3.0.3.7597", ["RunType"] = "Manual", ["RunPeriod"] = "1000" },
                    ["Camera"] = new JsonObject { ["Name"] = "_Background Preview", ["EyeX"] = -17.0, ["EyeY"] = 24.0, ["EyeZ"] = 50.0,
                                                  ["LookX"] = 12.0, ["LookY"] = -13.0, ["LookZ"] = -58.0, ["UpX"] = 0.0, ["UpY"] = 1.0, ["UpZ"] = 0.0 },
                    ["ConnectorPins"] = new JsonArray(),
                    ["NodeViews"] = new JsonArray(new JsonObject
                    {
                        ["Id"] = nodeId, ["Name"] = "Code Block", ["IsSetAsInput"] = false, ["IsSetAsOutput"] = false, ["Excluded"] = false,
                        ["ShowGeometry"] = true, ["X"] = 0.0, ["Y"] = 0.0
                    }),
                    ["Annotations"] = new JsonArray(), ["X"] = 0.0, ["Y"] = 0.0, ["Zoom"] = 1.0
                }
            };
            return g.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        // ---------------------------------------------------------------- run

        sealed class RunInfo
        {
            public string Name, Scope, Sha, RunFile, LogPath, DocId, DocName;
            public long LogStart = -1, HandseedBefore;
            public bool LogToggled;
            public DateTime At = DateTime.UtcNow;
            public object Cached;           // the finished result, kept because the log is put back afterwards
        }
        static RunInfo Last;

        [Tool("dynamo.run", NoPreview = "runs a Dynamo graph through the command line, which would run after the preview")]
        public static object Run(Args a, Ctx c)
        {
            if (!RunnerAvailable())
                throw new InvalidOperationException($"This Civil 3D has no Dynamo script runner (the {RunCommand} command).");
            var name = CheckName(a.NeedStr("name"));
            var (scope, path) = Find(c.Doc, name);
            var bytes = File.ReadAllBytes(path);
            var why = Scan(Encoding.UTF8.GetString(bytes), out var root);
            if (why != null) throw new InvalidOperationException($"Not run: {name} {why}.");
            var want = a.Str("sha256");
            if (!string.IsNullOrEmpty(want) && !Sha(bytes).Equals(want.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The file changed since you read it (the checksum differs). Read it again with dynamo_read first.");

            var applied = new List<string>();
            var given = a.Obj("inputs");
            if (given != null && given.Count > 0)
            {
                ApplyInputs(root, given, applied);
                // Only values changed, but check what will really run.
                var again = Scan(root.ToJsonString(), out _);
                if (again != null) throw new InvalidOperationException($"Not run: {name} {again}.");
            }

            Directory.CreateDirectory(RunDir);
            foreach (var old in Directory.GetFiles(RunDir, "*.dyn"))
                try { if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(old)).TotalHours > 24) File.Delete(old); } catch { }
            var runFile = Path.Combine(RunDir, Guid.NewGuid().ToString("N").Substring(0, 12) + ".dyn");
            File.WriteAllText(runFile, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

            var info = new RunInfo { Name = name, Scope = scope, Sha = Sha(bytes), RunFile = runFile, DocId = DocIds.Of(c.Doc),
                                     DocName = DocIds.Name(c.Doc), HandseedBefore = c.Db.Handseed.Value };

            // Civil 3D prints what Dynamo reports to its command line; record that part of its own log for dynamo_result.
            try
            {
                var logPath = Convert.ToString(Application.GetSystemVariable("LOGFILENAME"));
                if (!string.IsNullOrEmpty(logPath))
                {
                    info.LogPath = logPath;
                    info.LogStart = File.Exists(logPath) ? new FileInfo(logPath).Length : -1;
                    if (Convert.ToInt32(Application.GetSystemVariable("LOGFILEMODE")) == 0)
                    {
                        Application.SetSystemVariable("LOGFILEMODE", 1);
                        info.LogToggled = true;
                    }
                }
            }
            catch { info.LogPath = null; info.LogToggled = false; }

            // The command asks for the file: with FILEDIA on that is a dialog, so it is answered on the command line instead.
            int filedia = 1;
            try { filedia = Convert.ToInt32(Application.GetSystemVariable("FILEDIA")); } catch { }

            var sb = new StringBuilder();
            if (filedia != 0) sb.Append("_.FILEDIA 0\n");
            sb.Append('_').Append(RunCommand).Append('\n').Append(runFile).Append('\n');
            if (info.LogToggled) sb.Append("_.LOGFILEOFF\n");
            if (filedia != 0) sb.Append("_.FILEDIA ").Append(filedia).Append('\n');
            Last = info;
            c.Send(sb.ToString(), true, false, true);
            return new
            {
                queued = name, scope, sha256 = info.Sha, inputs_applied = applied,
                note = "Civil 3D runs the graph right after this reply (a graph can take a while). Call dynamo_result to see what Dynamo "
                       + "printed, then check the drawing (query_list, doc_image). doc_undo can't reach behind it: Ctrl+Z in Civil 3D undoes it."
            };
        }

        static void ApplyInputs(JsonObject root, JsonObject given, List<string> applied)
        {
            var list = (root["Inputs"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
            var nodes = (root["Nodes"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
            string Key(string id) => (id ?? "").Replace("-", "").ToLowerInvariant();
            foreach (var kv in given)
            {
                var def = list.FirstOrDefault(i => string.Equals(S(i["Name"]), kv.Key, StringComparison.OrdinalIgnoreCase));
                if (def == null)
                    throw new ArgumentException($"The graph has no input named '{kv.Key}'. Its inputs: "
                        + (list.Count == 0 ? "none (in Dynamo, mark a node 'Is Input')" : string.Join(", ", list.Select(i => S(i["Name"])))) + ".");
                var node = nodes.FirstOrDefault(n => Key(S(n["Id"])) == Key(S(def["Id"])));
                var current = node?["InputValue"];
                var kind = current is JsonValue ? current.GetValueKind() : JsonValueKind.Undefined;
                var type = S(def["Type"]).ToLowerInvariant();
                JsonNode value;
                string text;
                string raw = kv.Value == null ? "" : S(kv.Value);
                if (kind == JsonValueKind.True || kind == JsonValueKind.False || type.Contains("bool"))
                {
                    if (!bool.TryParse(raw, out var b)) throw new ArgumentException($"Input '{kv.Key}' is true or false.");
                    value = JsonValue.Create(b); text = b ? "true" : "false";
                }
                else if (kind == JsonValueKind.Number || type.Contains("number") || type.Contains("int") || type.Contains("double"))
                {
                    if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                        throw new ArgumentException($"Input '{kv.Key}' is a number.");
                    value = JsonValue.Create(d); text = d.ToString("R", CultureInfo.InvariantCulture);
                }
                else { value = JsonValue.Create(raw); text = raw; }
                if (node != null) node["InputValue"] = value;
                def["Value"] = text;
                applied.Add($"{S(def["Name"])} = {text}");
            }
        }

        // ---------------------------------------------------------------- result

        [Tool("dynamo.result", ReadOnly = true)]
        public static object Result(Args a, Ctx c)
        {
            var r = Last;
            if (r == null) throw new InvalidOperationException("No Dynamo graph has been run since Civil 3D started. Run one with dynamo_run.");
            if (r.Cached != null) return r.Cached;

            string text = "";
            bool logOk = false;
            if (r.LogPath != null && File.Exists(r.LogPath))
                try
                {
                    using var fs = new FileStream(r.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    long from = Math.Max(0, Math.Min(r.LogStart, fs.Length));
                    fs.Seek(from, SeekOrigin.Begin);
                    using var sr = new StreamReader(fs, Encoding.UTF8);
                    text = sr.ReadToEnd();
                    logOk = true;
                }
                catch { }

            string section = null;
            int at = text.LastIndexOf(Path.GetFileName(r.RunFile), StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
            {
                int nl = text.IndexOf('\n', at);
                var rest = nl >= 0 ? text.Substring(nl + 1) : "";
                int next = rest.IndexOf("Command:", StringComparison.Ordinal);
                section = (next >= 0 ? rest.Substring(0, next) : rest).Trim();
            }
            bool ended = at >= 0 && text.IndexOf("Command:", at, StringComparison.Ordinal) >= 0;
            var lines = (section ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            string state;
            if (!logOk) state = "unknown";
            else if (at < 0) state = (DateTime.UtcNow - r.At).TotalSeconds > 90 ? "not_started" : "running";
            else if (lines.Any(x => x.IndexOf("does not exist", StringComparison.OrdinalIgnoreCase) >= 0
                                    || x.IndexOf("currently open", StringComparison.OrdinalIgnoreCase) >= 0
                                    || x.StartsWith("Failed to run", StringComparison.OrdinalIgnoreCase))) state = "failed";
            else if (lines.Any(x => x.StartsWith("Running finished", StringComparison.OrdinalIgnoreCase))) state = "finished";
            else state = ended ? "ended" : "running";

            int? warnings = null;
            var wm = Regex.Match(section ?? "", @"executed with (\d+) warning", RegexOptions.IgnoreCase);
            if (wm.Success) warnings = int.Parse(wm.Groups[1].Value);

            long? newHandles = null;
            if (DocIds.Of(c.Doc) == r.DocId) newHandles = c.Db.Handseed.Value - r.HandseedBefore;

            var result = new
            {
                state, graph = r.Name, scope = r.Scope, drawing = r.DocName,
                warnings, messages = lines,
                new_handles = newHandles,
                note = state switch
                {
                    "running" => "Not finished (or not started) yet: call dynamo_result again in a moment.",
                    "finished" => "Dynamo finished. Read the messages for warnings and check the drawing (query_list, doc_image)."
                                  + (warnings > 0 ? " Warnings usually mean a node failed: the messages say which." : ""),
                    "failed" => "Dynamo did not run the graph: see the messages.",
                    "unknown" => "Civil 3D's log couldn't be read, so what Dynamo printed is unknown: check the drawing.",
                    "not_started" => "The command never started (Civil 3D may be busy or the command was cancelled).",
                    _ => "The command ended; check the drawing."
                }
            };

            if (state != "running" && state != "unknown")
            {
                bool offSeen = !r.LogToggled || text.IndexOf("LOGFILEOFF", StringComparison.OrdinalIgnoreCase) >= 0 || state == "not_started";
                try { File.Delete(r.RunFile); } catch { }
                if (offSeen && !File.Exists(r.RunFile))
                {
                    if (r.LogToggled && logOk)
                        try
                        {
                            if (r.LogStart >= 0)
                            {
                                using var fs = new FileStream(r.LogPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                                fs.SetLength(r.LogStart);
                            }
                            else File.Delete(r.LogPath);
                        }
                        catch { }
                    r.Cached = result;
                }
            }
            return result;
        }
    }
}
