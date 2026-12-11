using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Civil3DMcp.Scan
{
    /// <summary>The safety scan for AutoLISP text. No Civil 3D code in here, so the tests in civil3d-plugin.Tests can run it.</summary>
    public static class LispScan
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

        /// <summary>Why this text may not be kept or run, or null when the scan finds nothing.</summary>
        public static string Check(string text)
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
    }
}
