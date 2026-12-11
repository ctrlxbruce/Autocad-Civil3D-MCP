using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Civil3DMcp.Handlers
{
    /// <summary>One short list of everything Claude can run besides the dedicated tools: LISP routines, Dynamo graphs, ENCivil commands.</summary>
    public static class AutomationHandler
    {
        static JsonNode Node(object o) => JsonSerializer.SerializeToNode(o);

        [Tool("automation.list", ReadOnly = true)]
        public static object List(Args a, Ctx c)
        {
            var lisp = Node(LispHandler.List(a, c));
            var dyn = Node(DynamoHandler.List(a, c));
            object enc;
            try
            {
                var info = Node(EncivilHandler.Info(a, c));
                enc = new
                {
                    installed = true,
                    version = info?["version"]?.ToString(),
                    commands = (info?["commands"] as JsonArray)?.OfType<JsonObject>()
                        .Select(x => x["command"]?.ToString() + ((x["changes_drawing"]?.GetValue<bool>() ?? true) ? "" : " (read-only)")).ToList()
                };
            }
            catch { enc = new { installed = false }; }

            List<object> Names(JsonNode n) => (n?["files"] as JsonArray)?.OfType<JsonObject>()
                .Select(f => (object)new { name = f["name"]?.ToString(), scope = f["scope"]?.ToString(), refused = f["refused"]?.ToString() }).ToList()
                ?? new List<object>();
            return new
            {
                lisp = Names(lisp),
                dynamo = new { runner_available = dyn?["runner_available"]?.GetValue<bool>() ?? false, graphs = Names(dyn) },
                encivil = enc,
                note = "lisp_read / dynamo_read show what a file does before you run it (lisp_run, dynamo_run); encivil_info has the full command list."
            };
        }
    }
}
