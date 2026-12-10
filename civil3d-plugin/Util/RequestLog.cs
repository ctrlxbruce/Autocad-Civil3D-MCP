using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Civil3DMcp
{
    /// <summary>
    /// Each request may carry a "request_id". The same id never runs twice: a repeat gets the stored reply, or "still
    /// running". After a timeout the MCP server asks system.request_status, so a change whose reply was lost is
    /// reported instead of being sent again. Keeps the last 200 requests. Any thread.
    /// </summary>
    internal static class RequestLog
    {
        const int Keep = 200;
        static readonly object Gate = new();
        static readonly Dictionary<string, JsonObject> Done = new();
        static readonly HashSet<string> Running = new();
        static readonly Queue<string> Order = new();

        /// <summary>Null if the request should run now (it is then marked running); otherwise the reply to send.</summary>
        public static JsonObject Begin(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            lock (Gate)
            {
                if (Done.TryGetValue(id, out var r))
                {
                    var copy = (JsonObject)r.DeepClone();
                    copy["replayed"] = true;
                    return copy;
                }
                if (Running.Contains(id))
                    return new JsonObject
                    {
                        ["ok"] = false,
                        ["error"] = "This request is still running in Civil 3D. Don't send it again; it will finish on its own."
                    };
                Running.Add(id);
                return null;
            }
        }

        public static void End(string id, JsonObject reply)
        {
            if (string.IsNullOrEmpty(id)) return;
            lock (Gate)
            {
                Running.Remove(id);
                var stored = (JsonObject)reply.DeepClone();
                stored.Remove("id");
                // Pictures are big and harmless to take again; keep only that one was sent.
                if (stored["result"] is JsonObject res && res.ContainsKey("png_base64")) res["png_base64"] = "(not kept)";
                Done[id] = stored;
                Order.Enqueue(id);
                while (Order.Count > Keep) Done.Remove(Order.Dequeue());
            }
        }

        public static JsonObject Status(string id)
        {
            lock (Gate)
            {
                if (!string.IsNullOrEmpty(id) && Done.TryGetValue(id, out var r))
                    return new JsonObject { ["status"] = "done", ["reply"] = r.DeepClone() };
                if (!string.IsNullOrEmpty(id) && Running.Contains(id))
                    return new JsonObject { ["status"] = "running" };
                return new JsonObject { ["status"] = "unknown" };
            }
        }
    }
}
