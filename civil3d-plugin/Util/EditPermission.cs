using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices;

namespace Civil3DMcp
{
    /// <summary>
    /// Asks the user once per open drawing, in Civil 3D itself, before Claude's first change to it. Reading never
    /// asks. A Yes lasts until the drawing closes or MCPREVOKE; a No refuses edits for 30 seconds so a retry can't
    /// nag. Set CIVIL3D_MCP_ASK=0 for Civil 3D (not the MCP server) to turn the question off. Main thread only.
    /// </summary>
    internal static class EditPermission
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
        private const uint MB_YESNO = 0x4, MB_ICONQUESTION = 0x20, MB_DEFBUTTON2 = 0x100, MB_SETFOREGROUND = 0x10000;
        private const int IDYES = 6;

        // Keyed by the drawing id (DocIds), so a closed and reopened drawing asks again.
        private static readonly HashSet<string> Granted = new();
        private static readonly Dictionary<string, DateTime> DeniedUntil = new();

        /// <summary>Tools that only change the view or only write a file you name, so they never ask.</summary>
        private static readonly HashSet<string> Harmless = new(StringComparer.OrdinalIgnoreCase) { "doc.zoom_extents", "landxml.export", "lisp.save", "dynamo.save" };

        public static bool Enabled =>
            !string.Equals(Environment.GetEnvironmentVariable("CIVIL3D_MCP_ASK"), "0", StringComparison.Ordinal);

        public static bool IsGranted(Document d) => !Enabled || Granted.Contains(DocIds.Of(d));

        public static void Grant(Document d) { Granted.Add(DocIds.Of(d)); DeniedUntil.Remove(DocIds.Of(d)); }

        public static int RevokeAll() { int n = Granted.Count; Granted.Clear(); return n; }

        /// <summary>Null when the tool may change the drawing; otherwise the refusal message.</summary>
        public static string Check(Document d, string tool)
        {
            if (!Enabled || Harmless.Contains(tool)) return null;
            var id = DocIds.Of(d);
            if (Granted.Contains(id)) return null;
            if (DeniedUntil.TryGetValue(id, out var until) && DateTime.UtcNow < until)
                return Refusal(d, "a moment ago");
            IntPtr owner = IntPtr.Zero;
            try { owner = Application.MainWindow.Handle; } catch { }
            var answer = MessageBoxW(owner,
                $"Claude wants to change the drawing '{DocIds.Name(d)}' (first change: {tool}).\n\n"
                + "Allow Claude to edit this drawing until you close it?\n\n"
                + "Reading the drawing never asks. Type MCPREVOKE to take the permission back.",
                "Civil 3D MCP", MB_YESNO | MB_ICONQUESTION | MB_DEFBUTTON2 | MB_SETFOREGROUND);
            bool yes = answer == IDYES;
            Audit.Permission(d, tool, yes);
            if (yes) { Grant(d); return null; }
            DeniedUntil[id] = DateTime.UtcNow.AddSeconds(30);
            return Refusal(d, "just now");
        }

        static string Refusal(Document d, string when) =>
            $"Editing not allowed: the user said No in Civil 3D {when} to changes in '{DocIds.Name(d)}'. Nothing was "
            + "changed. Ask the user whether to go ahead; they can allow it by typing MCPALLOW in Civil 3D.";
    }
}
