using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Civil3DMcp.Scan
{
    /// <summary>
    /// The safety scan for Dynamo graphs (.dyn JSON). No Civil 3D code in here, so the tests can run it.
    /// It looks only at what a node runs (its function signature and its code), never at the names people give nodes,
    /// so a node called "Process alignments" is fine while a node calling Process.Start is not.
    /// </summary>
    public static class DynamoScan
    {
        // Case-insensitive. Each pattern is something that can leave the drawing: Python, writing or deleting files,
        // starting programs, the web, e-mail, the registry, loading code.
        static readonly Regex Deny = new(
            @"\bpython\w*|\bironpython\b|\bcpython\b|\bDSCore\.IO\b|\bFileSystem\.\w+|\bFile\.(Write|Delete|Move|Copy|Append|Create|Replace|Open)\w*"
            + @"|\bDirectory\.(Create|Delete|Move)\w*|\bProcess\.\w+|\bProcessStart\w*|\bDiagnostics\b|\bEnvironment\.\w+"
            + @"|\bWebRequest\b|\bWebClient\b|\bHttp\w*|\bDownload(File|String|Data)?\w*|\bUpload\w*|\bUrl\.\w+|\bWeb\.\w+"
            + @"|\bEmail\b|\bSmtp\w*|\bRegistry\b|\bAssembly\.\w+|\bActivator\b|\bReflection\b|\bShellExecute\w*"
            + @"|\bExport(Excel|CSV|Text|File)\w*|\bExcel\.(Write|Save|Export)\w*|\bWriteText\b|\bWriteLine\b|\bWriteToFile\b"
            + @"|\bRunScript\b|\bRunCommand\b|\bSaveAs\w*|\bLoadAssembly\w*|\bImportLibrary\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static string S(JsonNode n)
        {
            try { return n == null ? "" : (n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToString()); }
            catch { return ""; }
        }

        /// <summary>Why this graph may not be kept or run, or null when the scan finds nothing. root is the parsed graph (null if it isn't one).</summary>
        public static string Check(string text, out JsonObject root)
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
                foreach (var t in new[] { S(node["FunctionSignature"]), S(node["Code"]), kind })
                    if (t.Length > 0)
                        foreach (Match m in Deny.Matches(t)) hits.Add(m.Value);
            }
            return hits.Count == 0 ? null
                : "uses " + string.Join(", ", hits.Distinct().Take(8)) + " (can run Python, change or delete files, start programs, "
                  + "use the web, or load code that can't be checked)";
        }
    }
}
