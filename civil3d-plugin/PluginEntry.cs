using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;

[assembly: ExtensionApplication(typeof(Civil3DMcp.PluginEntry))]
[assembly: CommandClass(typeof(Civil3DMcp.Commands))]

namespace Civil3DMcp
{
    /// <summary>Runs when Civil 3D loads the DLL (NETLOAD or autoloader bundle).</summary>
    public class PluginEntry : IExtensionApplication
    {
        /// <summary>The first free port from 8765 up: a second Civil 3D running at the same time gets the next one,
        /// and the MCP server finds every running instance from their token files.</summary>
        public const int BasePort = 8765, PortCount = 10;
        internal static int Port = BasePort;
        internal static Listener Server;

        public void Initialize()
        {
            MainThread.Init();          // must run on Civil 3D's main thread
            Router.Init();
            DocIds.Init();
            UndoTracker.Init();
            if (StartListener())
                Say($"\n[Civil3D MCP] Ready. Listening on 127.0.0.1:{Port}. {Router.Count} tools loaded. Commands: MCPSTATUS, MCPALLOW, MCPREVOKE, MCPSTOP, MCPSTART\n");
        }

        internal static bool StartListener()
        {
            for (int p = BasePort; p < BasePort + PortCount; p++)
            {
                try
                {
                    var l = new Listener(p);
                    l.Start();
                    Server = l; Port = p;
                    return true;
                }
                catch (System.Net.Sockets.SocketException) { }      // taken, e.g. by another Civil 3D: try the next
            }
            Say($"\n[Civil3D MCP] Could not listen: ports {BasePort}-{BasePort + PortCount - 1} are all in use.\n");
            return false;
        }

        public void Terminate() => Server?.Stop();

        internal static void Say(string msg)
        {
            try { Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage(msg); } catch { }
        }
    }

    public class Commands
    {
        [CommandMethod("MCPSTATUS")]
        public void Status()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            string edit = !EditPermission.Enabled ? "editing never asks (CIVIL3D_MCP_ASK=0)"
                : doc != null && EditPermission.IsGranted(doc) ? "Claude may edit this drawing"
                : "Claude asks before its first change to this drawing";
            PluginEntry.Say($"\n[Civil3D MCP] {(PluginEntry.Server?.Running == true ? "RUNNING" : "STOPPED")} on port "
                            + $"{PluginEntry.Port}, {Router.Count} tools. {edit}. Audit log: {Audit.LogFile}\n");
        }

        /// <summary>Let Claude edit the active drawing without asking (until it closes or MCPREVOKE).</summary>
        [CommandMethod("MCPALLOW")]
        public void Allow()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            EditPermission.Grant(doc);
            Audit.Permission(doc, "MCPALLOW", true);
            PluginEntry.Say($"\n[Civil3D MCP] Claude may now edit '{DocIds.Name(doc)}' until you close it or type MCPREVOKE.\n");
        }

        /// <summary>Take back every edit permission given in this Civil 3D session.</summary>
        [CommandMethod("MCPREVOKE")]
        public void Revoke()
        {
            int n = EditPermission.RevokeAll();
            Audit.Permission(Application.DocumentManager.MdiActiveDocument, "MCPREVOKE", false);
            PluginEntry.Say($"\n[Civil3D MCP] Edit permission taken back ({n} drawing(s)). Claude will ask again before changing anything.\n");
        }

        [CommandMethod("MCPSTOP")]
        public void Stop() { PluginEntry.Server?.Stop(); Status(); }

        [CommandMethod("MCPSTART")]
        public void Start()
        {
            if (PluginEntry.Server?.Running != true) PluginEntry.StartListener();
            Status();
        }
    }
}
