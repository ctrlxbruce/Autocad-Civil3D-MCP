using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.Civil.DatabaseServices;
using Entity = Autodesk.AutoCAD.DatabaseServices.Entity;
using Surface = Autodesk.Civil.DatabaseServices.Surface;

namespace Civil3DMcp.Handlers
{
    /// <summary>Drawing health: an audit report, purge of unused definitions, and a check against simple standards.</summary>
    public static class AuditHandler
    {
        const int MaxHandles = 20;

        [Tool("doc.audit", ReadOnly = true)]
        public static object Audit(Args a, Ctx c)
        {
            var db = c.Db;
            var r = new Dictionary<string, object>();

            // Units and coordinate system
            var units = new Dictionary<string, object> { ["insunits"] = db.Insunits.ToString() };
            try
            {
                var cs = Reflect.GetPath(c.Civ.Settings.DrawingSettings, "UnitZoneSettings.CoordinateSystemCode") as string;
                units["coordinate_system"] = string.IsNullOrWhiteSpace(cs) || cs.Trim() == "." ? "none set" : cs;
            }
            catch { }
            try { units["civil_drawing_units"] = Reflect.GetPath(c.Civ.Settings.DrawingSettings, "UnitZoneSettings.DrawingUnits")?.ToString(); } catch { }
            r["units"] = units;

            // Xrefs
            var xrefs = new List<object>();
            int xrefProblems = 0;
            try
            {
                var graph = db.GetHostDwgXrefGraph(true);
                for (int i = 1; i < graph.NumNodes; i++)            // node 0 is this drawing
                {
                    var n = graph.GetXrefNode(i);
                    var status = n.XrefStatus.ToString();
                    if (status != "Resolved") xrefProblems++;
                    xrefs.Add(new { name = n.Name, status, nested = n.IsNested });
                }
            }
            catch { }
            r["xrefs"] = new { count = xrefs.Count, problems = xrefProblems, items = xrefs };

            // Civil objects that need a rebuild
            var stale = new List<object>();
            foreach (ObjectId id in c.ModelSpace(false))
            {
                try
                {
                    var o = c.Open(id);
                    if (o is Surface s && s.IsOutOfDate) stale.Add(new { type = "surface", name = s.Name, handle = Ctx.H(id) });
                    else if (o is Corridor cr && cr.IsOutOfDate) stale.Add(new { type = "corridor", name = cr.Name, handle = Ctx.H(id) });
                }
                catch { }
            }
            r["out_of_date"] = stale;

            // Model space content problems
            int proxies = 0, zeroLength = 0, onLayer0 = 0, onOff = 0, onFrozen = 0, explicitColor = 0, total = 0, dupes = 0;
            var zeroHandles = new List<string>(); var dupeHandles = new List<string>();
            var lineKeys = new HashSet<string>();
            var layerInfo = new Dictionary<ObjectId, LayerTableRecord>();
            foreach (ObjectId id in c.ModelSpace(false))
            {
                Entity e;
                try { e = c.Open(id) as Entity; } catch { continue; }
                if (e == null) continue;
                total++;
                if (e is ProxyEntity) proxies++;
                if (e.Layer == "0" && !(e is BlockReference)) onLayer0++;
                if (!layerInfo.TryGetValue(e.LayerId, out var ltr)) layerInfo[e.LayerId] = ltr = c.Open<LayerTableRecord>(e.LayerId);
                if (ltr.IsOff) onOff++;
                if (ltr.IsFrozen) onFrozen++;
                try { if (!e.Color.IsByLayer && !e.Color.IsByBlock) explicitColor++; } catch { }
                if (e is Curve cv && !(e is Autodesk.Civil.DatabaseServices.Entity))
                {
                    try
                    {
                        double len = cv.GetDistanceAtParameter(cv.EndParam) - cv.GetDistanceAtParameter(cv.StartParam);
                        if (len < 1e-9 && !(cv is Circle) && !(cv is Ellipse)) { zeroLength++; if (zeroHandles.Count < MaxHandles) zeroHandles.Add(Ctx.H(id)); }
                    }
                    catch { }
                }
                if (e is Line ln)
                {
                    // An exact duplicate line (same ends, either direction, same layer) is drawn twice.
                    string P(Point3d p) => $"{Math.Round(p.X, 6)},{Math.Round(p.Y, 6)},{Math.Round(p.Z, 6)}";
                    var ends = new[] { P(ln.StartPoint), P(ln.EndPoint) }.OrderBy(x => x, StringComparer.Ordinal);
                    var key = ln.Layer + "|" + string.Join("|", ends);
                    if (!lineKeys.Add(key)) { dupes++; if (dupeHandles.Count < MaxHandles) dupeHandles.Add(Ctx.H(id)); }
                }
            }
            r["content"] = new
            {
                entities = total, proxy_entities = proxies, zero_length = zeroLength, zero_length_handles = zeroHandles,
                duplicate_lines = dupes, duplicate_line_handles = dupeHandles, on_layer_0 = onLayer0,
                on_layers_off = onOff, on_layers_frozen = onFrozen, explicit_color = explicitColor
            };
            r["purgeable"] = Purgeable(c, AllKinds).ToDictionary(k => k.Key, k => (object)k.Value.Count);
            r["note"] = "Report only; nothing was changed. doc_purge removes unused definitions; rebuild stale objects with corridor_rebuild or surface tools.";
            return r;
        }

        static readonly string[] AllKinds = { "blocks", "layers", "linetypes", "text_styles", "dim_styles", "mleader_styles" };

        /// <summary>Unused definitions per kind (what Civil 3D's PURGE would remove), by name.</summary>
        static Dictionary<string, List<(ObjectId id, string name)>> Purgeable(Ctx c, IEnumerable<string> kinds)
        {
            var db = c.Db;
            var res = new Dictionary<string, List<(ObjectId, string)>>();
            foreach (var kind in kinds)
            {
                var ids = new ObjectIdCollection();
                void AddTable(ObjectId tableId, Func<SymbolTableRecord, bool> keep)
                {
                    var t = c.Open<SymbolTable>(tableId);
                    foreach (ObjectId id in t)
                    {
                        var rec = c.Open<SymbolTableRecord>(id);
                        if (keep(rec)) ids.Add(id);
                    }
                }
                switch (kind)
                {
                    case "blocks":
                        AddTable(db.BlockTableId, r => r is BlockTableRecord b && !b.IsLayout && !b.IsAnonymous && !b.IsFromExternalReference && !b.IsDependent);
                        break;
                    case "layers":
                        AddTable(db.LayerTableId, r => r.Name != "0" && !r.Name.Equals("Defpoints", StringComparison.OrdinalIgnoreCase) && !r.IsDependent && r.ObjectId != db.Clayer);
                        break;
                    case "linetypes":
                        AddTable(db.LinetypeTableId, r => !new[] { "ByLayer", "ByBlock", "Continuous" }.Contains(r.Name, StringComparer.OrdinalIgnoreCase) && !r.IsDependent);
                        break;
                    case "text_styles":
                        AddTable(db.TextStyleTableId, r => r.Name != "Standard" && !r.IsDependent && r.ObjectId != db.Textstyle && !(r is TextStyleTableRecord ts && ts.IsShapeFile));
                        break;
                    case "dim_styles":
                        AddTable(db.DimStyleTableId, r => r.Name != "Standard" && !r.IsDependent && r.ObjectId != db.Dimstyle);
                        break;
                    case "mleader_styles":
                        var dict = c.Open<DBDictionary>(db.MLeaderStyleDictionaryId);
                        foreach (DBDictionaryEntry de in dict) if (de.Key != "Standard" && de.Value != db.MLeaderstyle) ids.Add(de.Value);
                        break;
                    default:
                        throw new ArgumentException($"Unknown kind '{kind}'. Use: {string.Join(", ", AllKinds)}.");
                }
                db.Purge(ids);                                         // keeps only what nothing uses
                var list = new List<(ObjectId, string)>();
                foreach (ObjectId id in ids)
                {
                    var o = c.Open(id);
                    list.Add((id, o is SymbolTableRecord s ? s.Name : Reflect.Get(o, "Name")?.ToString() ?? Ctx.H(id)));
                }
                res[kind] = list;
            }
            return res;
        }

        [Tool("doc.purge")]
        public static object Purge(Args a, Ctx c)
        {
            var kinds = a.Has("kinds") ? a.Strs("kinds") : AllKinds.ToList();
            var removed = new Dictionary<string, List<string>>();
            // Removing a block can leave its layers or linetypes unused, so repeat a few rounds.
            for (int round = 0; round < 5; round++)
            {
                var found = Purgeable(c, kinds);
                int n = 0;
                foreach (var kv in found)
                    foreach (var (id, name) in kv.Value)
                    {
                        c.Open(id, true).Erase();
                        if (!removed.TryGetValue(kv.Key, out var l)) removed[kv.Key] = l = new List<string>();
                        l.Add(name);
                        n++;
                    }
                if (n == 0) break;
            }
            return new { removed, total = removed.Values.Sum(l => l.Count) };
        }

        [Tool("doc.standards_check", ReadOnly = true)]
        public static object Standards(Args a, Ctx c)
        {
            Regex layerRx = a.Has("layer_pattern") ? new Regex(a.Str("layer_pattern"), RegexOptions.IgnoreCase) : null;
            var allowedLayers = a.Has("allowed_layers") ? new HashSet<string>(a.Strs("allowed_layers"), StringComparer.OrdinalIgnoreCase) : null;
            var allowedText = a.Has("text_styles") ? new HashSet<string>(a.Strs("text_styles"), StringComparer.OrdinalIgnoreCase) : null;
            bool byLayer = a.Bool("bylayer_properties", false);
            if (layerRx == null && allowedLayers == null && allowedText == null && !byLayer)
                throw new ArgumentException("Give at least one rule: layer_pattern, allowed_layers, text_styles or bylayer_properties.");

            var badLayers = new Dictionary<string, List<string>>();
            var badText = new Dictionary<string, List<string>>();
            var notByLayer = new List<string>();
            int checkedCount = 0, notByLayerCount = 0;
            foreach (ObjectId id in c.ModelSpace(false))
            {
                Entity e;
                try { e = c.Open(id) as Entity; } catch { continue; }
                if (e == null) continue;
                checkedCount++;
                bool layerOk = (layerRx == null || layerRx.IsMatch(e.Layer)) && (allowedLayers == null || allowedLayers.Contains(e.Layer));
                if (!layerOk)
                {
                    if (!badLayers.TryGetValue(e.Layer, out var l)) badLayers[e.Layer] = l = new List<string>();
                    l.Add(Ctx.H(id));
                }
                if (allowedText != null && (e is DBText || e is MText))
                {
                    var styleId = e is DBText t ? t.TextStyleId : ((MText)e).TextStyleId;
                    var style = c.Open<TextStyleTableRecord>(styleId).Name;
                    if (!allowedText.Contains(style))
                    {
                        if (!badText.TryGetValue(style, out var l)) badText[style] = l = new List<string>();
                        l.Add(Ctx.H(id));
                    }
                }
                if (byLayer)
                {
                    bool off = false;
                    try { off = !e.Color.IsByLayer || !e.Linetype.Equals("ByLayer", StringComparison.OrdinalIgnoreCase) || e.LineWeight != LineWeight.ByLayer; } catch { }
                    if (off) { notByLayerCount++; if (notByLayer.Count < MaxHandles) notByLayer.Add(Ctx.H(id)); }
                }
            }
            object Group(Dictionary<string, List<string>> d) => d.OrderByDescending(kv => kv.Value.Count)
                .Select(kv => new { name = kv.Key, count = kv.Value.Count, handles = kv.Value.Take(MaxHandles).ToList() }).ToList();
            int problems = badLayers.Values.Sum(l => l.Count) + badText.Values.Sum(l => l.Count) + notByLayerCount;
            return new
            {
                checked_entities = checkedCount,
                problems,
                wrong_layers = Group(badLayers),
                wrong_text_styles = Group(badText),
                not_bylayer = new { count = notByLayerCount, handles = notByLayer },
                note = problems == 0 ? "Everything checked follows the rules given." : "Report only; nothing was changed."
            };
        }
    }
}
