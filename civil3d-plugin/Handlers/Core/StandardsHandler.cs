using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;

namespace Civil3DMcp.Handlers
{
    /// <summary>
    /// Project standards. standards.learn_from_dwg reads an approved drawing (opened as a side database, never the
    /// active one, read only) and returns what it uses: text styles and fonts, dimension and multileader styles, layers,
    /// layouts, blocks, plus how much each is actually used. standards.check compares the ACTIVE drawing with a
    /// standards object (the MCP server fills it in from the global and project standards files).
    /// </summary>
    public static class StandardsHandler
    {
        const int MaxExamples = 8;

        static object Try(Func<object> f) { try { return f(); } catch { return null; } }
        static double R(double v) => Math.Round(v, 6);

        static string Name(Transaction tr, ObjectId id)
        {
            if (id.IsNull) return null;
            try
            {
                var o = tr.GetObject(id, OpenMode.ForRead, false, true);
                if (o is SymbolTableRecord s) return s.Name;
                return o.GetType().GetProperty("Name")?.GetValue(o) as string;
            }
            catch { return null; }
        }

        static string Col(Color c)
        {
            if (c == null) return null;
            if (c.IsByLayer) return "ByLayer";
            if (c.IsByBlock) return "ByBlock";
            if (c.IsByColor) return $"{c.Red},{c.Green},{c.Blue}";
            return c.ColorIndex.ToString(CultureInfo.InvariantCulture);
        }

        static string Weight(LineWeight w) => w switch
        {
            LineWeight.ByLayer => "ByLayer", LineWeight.ByBlock => "ByBlock", LineWeight.ByLineWeightDefault => "Default",
            _ => ((int)w / 100.0).ToString("0.##", CultureInfo.InvariantCulture)
        };

        // ---------------------------------------------------------------- what a drawing defines

        static List<Dictionary<string, object>> TextStyles(Database db, Transaction tr)
        {
            var list = new List<Dictionary<string, object>>();
            foreach (ObjectId id in (SymbolTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead))
            {
                var t = (TextStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (t.IsDependent) continue;
                string font = null;
                try { font = !string.IsNullOrEmpty(t.Font.TypeFace) ? t.Font.TypeFace : null; } catch { }
                var file = t.FileName;
                var row = new Dictionary<string, object>
                {
                    ["name"] = t.Name,
                    ["font"] = font ?? (string.IsNullOrEmpty(file) ? null : Path.GetFileName(file)),
                    ["height"] = R(t.TextSize),
                    ["width_factor"] = R(t.XScale),
                    ["oblique_deg"] = R(t.ObliquingAngle * 180 / Math.PI),
                };
                try { if (t.Font.Bold) row["bold"] = true; if (t.Font.Italic) row["italic"] = true; } catch { }
                list.Add(row);
            }
            return list;
        }

        static readonly string[] DimNumbers = { "dimtxt", "dimasz", "dimscale", "dimdec", "dimtad", "dimgap", "dimexe", "dimexo", "dimdle", "dimlfac" };

        static double DimNumber(DimStyleTableRecord d, string key) => key switch
        {
            "dimtxt" => d.Dimtxt, "dimasz" => d.Dimasz, "dimscale" => d.Dimscale, "dimdec" => d.Dimdec, "dimtad" => d.Dimtad,
            "dimgap" => d.Dimgap, "dimexe" => d.Dimexe, "dimexo" => d.Dimexo, "dimdle" => d.Dimdle, "dimlfac" => d.Dimlfac,
            _ => double.NaN
        };

        static List<Dictionary<string, object>> DimStyles(Database db, Transaction tr)
        {
            var list = new List<Dictionary<string, object>>();
            foreach (ObjectId id in (SymbolTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead))
            {
                var d = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (d.IsDependent) continue;
                var row = new Dictionary<string, object> { ["name"] = d.Name };
                foreach (var k in DimNumbers) row[k] = R(DimNumber(d, k));
                row["text_style"] = Name(tr, d.Dimtxsty);
                row["arrow"] = d.Dimblk.IsNull ? "ClosedFilled" : Name(tr, d.Dimblk);
                row["text_color"] = Col(d.Dimclrt);
                row["dim_line_color"] = Col(d.Dimclrd);
                list.Add(row);
            }
            return list;
        }

        static List<Dictionary<string, object>> MLeaderStyles(Database db, Transaction tr)
        {
            var list = new List<Dictionary<string, object>>();
            var dict = (DBDictionary)tr.GetObject(db.MLeaderStyleDictionaryId, OpenMode.ForRead);
            foreach (DBDictionaryEntry e in dict)
            {
                var s = tr.GetObject(e.Value, OpenMode.ForRead) as MLeaderStyle;
                if (s == null) continue;
                var row = new Dictionary<string, object> { ["name"] = e.Key };
                row["content"] = Try(() => s.ContentType.ToString());
                row["text_style"] = Try(() => Name(tr, s.TextStyleId));
                row["text_height"] = Try(() => (object)R(s.TextHeight));
                row["text_color"] = Try(() => Col(s.TextColor));
                row["arrow"] = Try(() => s.ArrowSymbolId.IsNull ? "ClosedFilled" : Name(tr, s.ArrowSymbolId));
                row["arrow_size"] = Try(() => (object)R(s.ArrowSize));
                row["leader_line_color"] = Try(() => Col(s.LeaderLineColor));
                row["leader_line_type"] = Try(() => s.LeaderLineType.ToString());
                row["landing"] = Try(() => (object)s.EnableLanding);
                row["landing_distance"] = Try(() => (object)R(s.LandingGap));
                row["dogleg_length"] = Try(() => (object)R(s.DoglegLength));
                list.Add(row.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value));
            }
            return list;
        }

        static List<Dictionary<string, object>> Layers(Database db, Transaction tr)
        {
            var list = new List<Dictionary<string, object>>();
            foreach (ObjectId id in (SymbolTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead))
            {
                var l = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (l.IsDependent) continue;                        // xref layers
                list.Add(new Dictionary<string, object>
                {
                    ["name"] = l.Name, ["color"] = Col(l.Color), ["linetype"] = Name(tr, l.LinetypeObjectId),
                    ["lineweight"] = Weight(l.LineWeight), ["plot"] = l.IsPlottable
                });
            }
            return list;
        }

        static List<Dictionary<string, object>> Layouts(Database db, Transaction tr)
        {
            var list = new List<Dictionary<string, object>>();
            var dict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
            foreach (DBDictionaryEntry e in dict)
            {
                var lay = (Layout)tr.GetObject(e.Value, OpenMode.ForRead);
                if (lay.ModelType) continue;
                var row = new Dictionary<string, object> { ["name"] = lay.LayoutName, ["paper"] = lay.CanonicalMediaName };
                row["plot_device"] = lay.PlotConfigurationName;
                row["plot_style_table"] = lay.CurrentStyleSheet;
                row["paper_units"] = lay.PlotPaperUnits.ToString();
                try { row["paper_size_mm"] = $"{R(lay.PlotPaperSize.X)} x {R(lay.PlotPaperSize.Y)}"; } catch { }
                var scales = new List<double>(); var blocks = new Dictionary<string, int>();
                var btr = (BlockTableRecord)tr.GetObject(lay.BlockTableRecordId, OpenMode.ForRead);
                foreach (ObjectId eid in btr)
                {
                    var ent = tr.GetObject(eid, OpenMode.ForRead) as Entity;
                    if (ent is Viewport vp && vp.Number > 1) scales.Add(R(vp.CustomScale));
                    else if (ent is BlockReference br) { var bn = Name(tr, br.DynamicBlockTableRecord); if (bn != null) blocks[bn] = blocks.TryGetValue(bn, out var n) ? n + 1 : 1; }
                }
                if (scales.Count > 0) row["viewport_scales"] = scales.Distinct().ToList();
                if (blocks.Count > 0) row["blocks"] = blocks.OrderByDescending(b => b.Value).Take(10).Select(b => b.Key).ToList();
                list.Add(row);
            }
            return list;
        }

        // ---------------------------------------------------------------- how it is used

        static Dictionary<string, object> Usage(Database db, Transaction tr, int maxEntities)
        {
            var textStyle = new Dictionary<string, int>(); var layer = new Dictionary<string, int>();
            var dim = new Dictionary<string, int>(); var mleader = new Dictionary<string, int>();
            var blocks = new Dictionary<string, int>(); var types = new Dictionary<string, int>();
            int scanned = 0, notByLayer = 0;
            void Add(Dictionary<string, int> d, string k) { if (k != null) d[k] = d.TryGetValue(k, out var n) ? n + 1 : 1; }
            var spaces = new List<ObjectId> { SymbolUtilityServices.GetBlockModelSpaceId(db) };
            var ld = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
            foreach (DBDictionaryEntry e in ld)
            {
                var lay = (Layout)tr.GetObject(e.Value, OpenMode.ForRead);
                if (!lay.ModelType) spaces.Add(lay.BlockTableRecordId);
            }
            foreach (var space in spaces)
            {
                var btr = (BlockTableRecord)tr.GetObject(space, OpenMode.ForRead);
                foreach (ObjectId id in btr)
                {
                    if (++scanned > maxEntities) goto done;
                    var ent = tr.GetObject(id, OpenMode.ForRead, false, true) as Entity;
                    if (ent == null || ent.IsErased) continue;
                    Add(types, ent.GetType().Name); Add(layer, ent.Layer);
                    try { if (!ent.Color.IsByLayer || !ent.Linetype.Equals("ByLayer", StringComparison.OrdinalIgnoreCase)
                              || ent.LineWeight != LineWeight.ByLayer) notByLayer++; } catch { }
                    switch (ent)
                    {
                        case DBText t: Add(textStyle, Name(tr, t.TextStyleId)); break;
                        case MText m: Add(textStyle, Name(tr, m.TextStyleId)); break;
                        case Dimension d: Add(dim, d.DimensionStyleName); break;
                        case MLeader ml: Add(mleader, Name(tr, ml.MLeaderStyle)); break;
                        case BlockReference br: Add(blocks, Name(tr, br.DynamicBlockTableRecord)); break;
                    }
                }
            }
        done:
            List<object> Top(Dictionary<string, int> d, int n) => d.OrderByDescending(kv => kv.Value).Take(n)
                .Select(kv => (object)new { name = kv.Key, count = kv.Value }).ToList();
            return new Dictionary<string, object>
            {
                ["entities_scanned"] = Math.Min(scanned, maxEntities), ["truncated"] = scanned > maxEntities,
                ["not_bylayer"] = notByLayer, ["text_styles_used"] = Top(textStyle, 15), ["dim_styles_used"] = Top(dim, 15),
                ["mleader_styles_used"] = Top(mleader, 15), ["layers_used"] = Top(layer, 40), ["blocks_used"] = Top(blocks, 25),
                ["object_types"] = Top(types, 20)
            };
        }

        static List<Dictionary<string, object>> Blocks(Database db, Transaction tr)
        {
            var list = new List<Dictionary<string, object>>();
            foreach (ObjectId id in (SymbolTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead))
            {
                var b = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (b.IsLayout || b.IsAnonymous || b.IsFromExternalReference || b.IsDependent || b.Name.StartsWith("*")) continue;
                var tags = new List<string>();
                foreach (ObjectId eid in b) if (tr.GetObject(eid, OpenMode.ForRead) is AttributeDefinition ad) tags.Add(ad.Tag);
                var row = new Dictionary<string, object> { ["name"] = b.Name };
                if (tags.Count > 0) row["attributes"] = tags;
                list.Add(row);
                if (list.Count >= 150) break;
            }
            return list;
        }

        static List<string> Names(Database db, Transaction tr, ObjectId dictId) =>
            ((DBDictionary)tr.GetObject(dictId, OpenMode.ForRead)).Cast<DBDictionaryEntry>().Select(e => e.Key).ToList();

        static Dictionary<string, object> Extract(Database db, Transaction tr)
        {
            var linetypes = new List<string>();
            foreach (ObjectId id in (SymbolTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead))
            { var n = Name(tr, id); if (n != null && n != "ByLayer" && n != "ByBlock") linetypes.Add(n); }
            var std = new Dictionary<string, object>
            {
                ["units"] = new { insunits = db.Insunits.ToString(), ltscale = R(db.Ltscale), dimscale = R(db.Dimscale) },
                ["text_styles"] = TextStyles(db, tr), ["dim_styles"] = DimStyles(db, tr), ["mleader_styles"] = MLeaderStyles(db, tr),
                ["layers"] = Layers(db, tr), ["linetypes"] = linetypes, ["layouts"] = Layouts(db, tr), ["blocks"] = Blocks(db, tr),
            };
            try { std["table_styles"] = Names(db, tr, db.TableStyleDictionaryId); } catch { }
            return std;
        }

        static string FullDwg(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)
                || !(path.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".dwt", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("path must be the full path of a .dwg (or .dwt template) file.");
            if (!File.Exists(path)) throw new ArgumentException($"No file at {path}.");
            return Path.GetFullPath(path);
        }

        [Tool("standards.learn_from_dwg", ReadOnly = true)]
        public static object Learn(Args a, Ctx c)
        {
            var path = FullDwg(a.NeedStr("path"));
            using var side = new Database(false, true);
            try { side.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, ""); }
            catch (Exception ex) { throw new InvalidOperationException($"Couldn't read {path}: {ex.Message}"); }
            using var tr = side.TransactionManager.StartTransaction();
            var standards = Extract(side, tr);
            var usage = Usage(side, tr, Math.Max(1000, Math.Min(a.Int("max_entities", 60000), 500000)));
            return new
            {
                source = path, standards, usage,
                note = "Read from the file, which was not opened or changed. These are what the drawing defines (standards) and "
                       + "how much each is used (usage). Civil 3D object styles aren't read here."
            };
        }

        // ---------------------------------------------------------------- check the active drawing

        sealed class Findings
        {
            public int Count; public readonly List<string> Examples = new();
            public void Add(string s) { Count++; if (Examples.Count < MaxExamples) Examples.Add(s); }
            public object Out() => new { count = Count, examples = Examples };
        }

        static string Str(object o) => Convert.ToString(o, CultureInfo.InvariantCulture);

        static bool Same(object want, object have)
        {
            if (want == null) return true;
            if (have == null) return false;
            if (double.TryParse(Str(want), NumberStyles.Float, CultureInfo.InvariantCulture, out var w)
                && double.TryParse(Str(have), NumberStyles.Float, CultureInfo.InvariantCulture, out var h))
                return Math.Abs(w - h) < 1e-6;
            return string.Equals(Str(want), Str(have), StringComparison.OrdinalIgnoreCase);
        }

        static Dictionary<string, object> Obj(System.Text.Json.Nodes.JsonNode n)
        {
            var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (n is System.Text.Json.Nodes.JsonObject o)
                foreach (var kv in o) d[kv.Key] = kv.Value is System.Text.Json.Nodes.JsonValue v ? Conv.Plain(v) : kv.Value?.ToJsonString();
            return d;
        }

        /// <summary>Compare the entries of one section (a list of objects with a "name") with what the drawing defines.</summary>
        static void CompareSection(System.Text.Json.Nodes.JsonNode wanted, List<Dictionary<string, object>> have, Findings f,
                                   string what, string[] keys)
        {
            if (!(wanted is System.Text.Json.Nodes.JsonArray arr)) return;
            var byName = have.ToDictionary(h => Str(h["name"]), h => h, StringComparer.OrdinalIgnoreCase);
            foreach (var item in arr)
            {
                var w = Obj(item);
                if (!w.TryGetValue("name", out var nm)) continue;
                if (!byName.TryGetValue(Str(nm), out var h)) { f.Add($"{what} '{nm}' is missing"); continue; }
                foreach (var k in keys)
                    if (w.TryGetValue(k, out var wv) && wv != null && !Same(wv, h.TryGetValue(k, out var hv) ? hv : null))
                        f.Add($"{what} '{nm}': {k} is {Str(h.TryGetValue(k, out var hv2) ? hv2 : null)}, standard says {Str(wv)}");
            }
        }

        [Tool("standards.check", ReadOnly = true)]
        public static object Check(Args a, Ctx c)
        {
            var std = a.Obj("standards") ?? throw new ArgumentException("standards is required (the MCP server fills it from your standards files).");
            var db = c.Db; var tr = c.Tr;
            var report = new Dictionary<string, object>();
            int problems = 0;
            object Done(string section, Findings f) { problems += f.Count; return f.Out(); }

            var texts = TextStyles(db, tr);
            var fText = new Findings();
            CompareSection(std["text_styles"], texts, fText, "text style", new[] { "font", "height", "width_factor", "oblique_deg" });
            if (std["rules"] is System.Text.Json.Nodes.JsonObject rules && rules["allowed_fonts"] is System.Text.Json.Nodes.JsonArray fonts && fonts.Count > 0)
            {
                var ok = new HashSet<string>(fonts.Select(f => Str(Conv.Plain(f))), StringComparer.OrdinalIgnoreCase);
                foreach (var t in texts)
                {
                    var font = Str(t["font"]);
                    var bare = font != null && font.Contains('.') ? Path.GetFileNameWithoutExtension(font) : font;
                    if (font != null && !ok.Contains(font) && !ok.Contains(bare ?? ""))
                        fText.Add($"text style '{t["name"]}' uses font {font}, which is not an allowed font");
                }
            }
            report["text_styles"] = Done("text_styles", fText);

            var fDim = new Findings();
            CompareSection(std["dim_styles"], DimStyles(db, tr), fDim, "dimension style",
                           DimNumbers.Concat(new[] { "text_style", "arrow", "text_color", "dim_line_color" }).ToArray());
            report["dim_styles"] = Done("dim_styles", fDim);

            var fMl = new Findings();
            CompareSection(std["mleader_styles"], MLeaderStyles(db, tr), fMl, "leader style",
                           new[] { "content", "text_style", "text_height", "text_color", "arrow", "arrow_size", "leader_line_color",
                                   "leader_line_type", "landing", "landing_distance", "dogleg_length" });
            report["mleader_styles"] = Done("mleader_styles", fMl);

            var layers = Layers(db, tr);
            var fLay = new Findings(); var fMissing = new Findings();
            if (std["layers"] is System.Text.Json.Nodes.JsonArray la)
            {
                var have = layers.ToDictionary(h => Str(h["name"]), h => h, StringComparer.OrdinalIgnoreCase);
                foreach (var item in la)
                {
                    var w = Obj(item);
                    if (!w.TryGetValue("name", out var nm)) continue;
                    if (!have.TryGetValue(Str(nm), out var h)) { fMissing.Add($"layer '{nm}'"); continue; }
                    foreach (var k in new[] { "color", "linetype", "lineweight", "plot" })
                        if (w.TryGetValue(k, out var wv) && wv != null && !Same(wv, h[k]))
                            fLay.Add($"layer '{nm}': {k} is {Str(h[k])}, standard says {Str(wv)}");
                }
                if (std["rules"] is System.Text.Json.Nodes.JsonObject r2 && r2["layer_pattern"] != null)
                {
                    var rx = new System.Text.RegularExpressions.Regex(Str(Conv.Plain(r2["layer_pattern"])), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    foreach (var l in layers) if (Str(l["name"]) != "0" && !Str(l["name"]).Equals("Defpoints", StringComparison.OrdinalIgnoreCase) && !rx.IsMatch(Str(l["name"])))
                        fLay.Add($"layer '{l["name"]}' doesn't match the naming pattern");
                }
            }
            report["layers"] = Done("layers", fLay);
            report["standard_layers_not_in_drawing"] = new { note = "Not a problem until Claude needs them; they can be created from the standard.",
                                                              count = fMissing.Count, examples = fMissing.Examples };

            var fLayout = new Findings();
            if (std["layout"] is System.Text.Json.Nodes.JsonObject lw)
                foreach (var lay in Layouts(db, tr))
                    foreach (var k in new[] { "paper", "plot_style_table", "plot_device" })
                        if (lw[k] != null && !Same(Str(Conv.Plain(lw[k])), lay.TryGetValue(k, out var hv) ? hv : null))
                            fLayout.Add($"layout '{lay["name"]}': {k} is {Str(lay.TryGetValue(k, out var hv3) ? hv3 : null)}, standard says {Str(Conv.Plain(lw[k]))}");
            report["layouts"] = Done("layouts", fLayout);

            if (std["rules"] is System.Text.Json.Nodes.JsonObject rr && rr["bylayer"] != null && Convert.ToBoolean(Conv.Plain(rr["bylayer"])))
            {
                var u = Usage(db, tr, 100000);
                int n = Convert.ToInt32(u["not_bylayer"]);
                var f = new Findings();
                for (int i = 0; i < n; i++) f.Count++;
                if (n > 0) f.Examples.Add($"{n} objects have a colour, linetype or lineweight that is not ByLayer");
                report["bylayer"] = Done("bylayer", f);
            }

            var used = Usage(db, tr, 100000);
            var fUse = new Findings();
            if (std["text_styles"] is System.Text.Json.Nodes.JsonArray ts && ts.Count > 0)
            {
                var allowed = new HashSet<string>(ts.Select(t => Str(Obj(t)["name"])), StringComparer.OrdinalIgnoreCase);
                foreach (dynamic u in (List<object>)used["text_styles_used"])
                    if (!allowed.Contains((string)u.name)) fUse.Add($"{u.count} text objects use style '{u.name}', which is not in the standard");
            }
            report["text_used_outside_standard"] = Done("text_used", fUse);

            return new
            {
                ok = problems == 0, problems, report,
                note = problems == 0 ? "The drawing follows the standard for everything checked." : "Report only; nothing was changed."
            };
        }

        // ---------------------------------------------------------------- make the active drawing follow the standard

        static Color ParseColor(string s)
        {
            if (string.IsNullOrWhiteSpace(s) || s.Equals("ByLayer", StringComparison.OrdinalIgnoreCase)) return Color.FromColorIndex(ColorMethod.ByLayer, 256);
            if (s.Equals("ByBlock", StringComparison.OrdinalIgnoreCase)) return Color.FromColorIndex(ColorMethod.ByBlock, 0);
            var p = s.Split(',');
            if (p.Length == 3) return Color.FromRgb(byte.Parse(p[0]), byte.Parse(p[1]), byte.Parse(p[2]));
            return Color.FromColorIndex(ColorMethod.ByAci, short.Parse(s));
        }

        static LineWeight ParseWeight(string s)
        {
            if (s.Equals("ByLayer", StringComparison.OrdinalIgnoreCase)) return LineWeight.ByLayer;
            if (s.Equals("ByBlock", StringComparison.OrdinalIgnoreCase)) return LineWeight.ByBlock;
            if (s.Equals("Default", StringComparison.OrdinalIgnoreCase)) return LineWeight.ByLineWeightDefault;
            var mm100 = (int)Math.Round(double.Parse(s, CultureInfo.InvariantCulture) * 100);
            var all = Enum.GetValues(typeof(LineWeight)).Cast<LineWeight>().Where(w => (int)w >= 0).ToList();
            return all.OrderBy(w => Math.Abs((int)w - mm100)).First();          // nearest standard lineweight
        }

        [Tool("standards.apply")]
        public static object Apply(Args a, Ctx c)
        {
            var std = a.Obj("standards") ?? throw new ArgumentException("standards is required (the MCP server fills it from your standards files).");
            var sections = new HashSet<string>(a.Has("sections") ? a.Strs("sections") : new List<string> { "text_styles", "layers", "dim_styles", "mleader_styles" },
                                               StringComparer.OrdinalIgnoreCase);
            var names = a.Has("names") ? new HashSet<string>(a.Strs("names"), StringComparer.OrdinalIgnoreCase) : null;
            bool create = a.Bool("create_missing", true), fix = a.Bool("fix_existing", true);
            var db = c.Db; var tr = c.Tr;
            var created = new List<string>(); var changed = new List<string>(); var skipped = new List<string>();
            bool Wanted(Dictionary<string, object> w) => w.TryGetValue("name", out var n) && (names == null || names.Contains(Str(n)));
            bool Has(Dictionary<string, object> w, string k) => w.TryGetValue(k, out var v) && v != null;

            if (sections.Contains("text_styles") && std["text_styles"] is System.Text.Json.Nodes.JsonArray tsa)
            {
                var table = (TextStyleTable)c.Open(db.TextStyleTableId, true);
                foreach (var item in tsa)
                {
                    var w = Obj(item); if (!Wanted(w)) continue;
                    var name = Str(w["name"]); bool isNew = !table.Has(name);
                    if (isNew && !create) { skipped.Add($"text style '{name}' (missing)"); continue; }
                    if (!isNew && !fix) continue;
                    TextStyleTableRecord rec;
                    if (isNew) { rec = new TextStyleTableRecord { Name = name }; table.Add(rec); tr.AddNewlyCreatedDBObject(rec, true); }
                    else rec = c.Open<TextStyleTableRecord>(table[name], true);
                    if (Has(w, "font"))
                    {
                        var f = Str(w["font"]);
                        if (f.Contains('.')) rec.FileName = f;
                        else rec.Font = new Autodesk.AutoCAD.GraphicsInterface.FontDescriptor(f, w.TryGetValue("bold", out var b) && Convert.ToBoolean(b),
                                                                                                 w.TryGetValue("italic", out var i) && Convert.ToBoolean(i), 0, 0);
                    }
                    if (Has(w, "height")) rec.TextSize = Convert.ToDouble(w["height"], CultureInfo.InvariantCulture);
                    if (Has(w, "width_factor")) rec.XScale = Convert.ToDouble(w["width_factor"], CultureInfo.InvariantCulture);
                    if (Has(w, "oblique_deg")) rec.ObliquingAngle = Convert.ToDouble(w["oblique_deg"], CultureInfo.InvariantCulture) * Math.PI / 180;
                    (isNew ? created : changed).Add($"text style '{name}'");
                }
            }

            if (sections.Contains("layers") && std["layers"] is System.Text.Json.Nodes.JsonArray la)
            {
                var table = (LayerTable)c.Open(db.LayerTableId, true);
                var lts = (LinetypeTable)c.Open(db.LinetypeTableId);
                foreach (var item in la)
                {
                    var w = Obj(item); if (!Wanted(w)) continue;
                    var name = Str(w["name"]); bool isNew = !table.Has(name);
                    if (isNew && !create) { skipped.Add($"layer '{name}' (missing)"); continue; }
                    if (!isNew && !fix) continue;
                    LayerTableRecord rec;
                    if (isNew) { rec = new LayerTableRecord { Name = name }; table.Add(rec); tr.AddNewlyCreatedDBObject(rec, true); }
                    else rec = c.Open<LayerTableRecord>(table[name], true);
                    if (Has(w, "color")) rec.Color = ParseColor(Str(w["color"]));
                    if (Has(w, "linetype"))
                    {
                        var lt = Str(w["linetype"]);
                        if (lts.Has(lt)) rec.LinetypeObjectId = lts[lt];
                        else skipped.Add($"layer '{name}': linetype '{lt}' isn't loaded in this drawing (load it with linetypes_load)");
                    }
                    if (Has(w, "lineweight")) rec.LineWeight = ParseWeight(Str(w["lineweight"]));
                    if (Has(w, "plot")) rec.IsPlottable = Convert.ToBoolean(w["plot"]);
                    (isNew ? created : changed).Add($"layer '{name}'");
                }
            }

            if (sections.Contains("dim_styles") && std["dim_styles"] is System.Text.Json.Nodes.JsonArray da)
            {
                var table = (DimStyleTable)c.Open(db.DimStyleTableId, true);
                var texts = (TextStyleTable)c.Open(db.TextStyleTableId);
                foreach (var item in da)
                {
                    var w = Obj(item); if (!Wanted(w)) continue;
                    var name = Str(w["name"]); bool isNew = !table.Has(name);
                    if (isNew && !create) { skipped.Add($"dimension style '{name}' (missing)"); continue; }
                    if (!isNew && !fix) continue;
                    DimStyleTableRecord rec;
                    if (isNew) { rec = new DimStyleTableRecord { Name = name }; table.Add(rec); tr.AddNewlyCreatedDBObject(rec, true); }
                    else rec = c.Open<DimStyleTableRecord>(table[name], true);
                    double N(string k) => Convert.ToDouble(w[k], CultureInfo.InvariantCulture);
                    if (Has(w, "dimtxt")) rec.Dimtxt = N("dimtxt");
                    if (Has(w, "dimasz")) rec.Dimasz = N("dimasz");
                    if (Has(w, "dimscale")) rec.Dimscale = N("dimscale");
                    if (Has(w, "dimdec")) rec.Dimdec = (int)N("dimdec");
                    if (Has(w, "dimtad")) rec.Dimtad = (int)N("dimtad");
                    if (Has(w, "dimgap")) rec.Dimgap = N("dimgap");
                    if (Has(w, "dimexe")) rec.Dimexe = N("dimexe");
                    if (Has(w, "dimexo")) rec.Dimexo = N("dimexo");
                    if (Has(w, "dimdle")) rec.Dimdle = N("dimdle");
                    if (Has(w, "dimlfac")) rec.Dimlfac = N("dimlfac");
                    if (Has(w, "text_color")) rec.Dimclrt = ParseColor(Str(w["text_color"]));
                    if (Has(w, "dim_line_color")) rec.Dimclrd = ParseColor(Str(w["dim_line_color"]));
                    if (Has(w, "text_style"))
                    {
                        var ts = Str(w["text_style"]);
                        if (texts.Has(ts)) rec.Dimtxsty = texts[ts]; else skipped.Add($"dimension style '{name}': text style '{ts}' doesn't exist (apply text_styles first)");
                    }
                    if (Has(w, "arrow")) skipped.Add($"dimension style '{name}': the arrow ({Str(w["arrow"])}) isn't set by standards_apply; set it in Civil 3D");
                    (isNew ? created : changed).Add($"dimension style '{name}'");
                }
            }

            if (sections.Contains("mleader_styles") && std["mleader_styles"] is System.Text.Json.Nodes.JsonArray ma)
            {
                var dict = c.Open<DBDictionary>(db.MLeaderStyleDictionaryId);
                var texts = (TextStyleTable)c.Open(db.TextStyleTableId);
                foreach (var item in ma)
                {
                    var w = Obj(item); if (!Wanted(w)) continue;
                    var name = Str(w["name"]);
                    if (!dict.Contains(name)) { skipped.Add($"leader style '{name}' isn't in this drawing (create it in Civil 3D; standards_apply only fixes existing leader styles)"); continue; }
                    if (!fix) continue;
                    var rec = c.Open<MLeaderStyle>(dict.GetAt(name), true);
                    double N(string k) => Convert.ToDouble(w[k], CultureInfo.InvariantCulture);
                    if (Has(w, "text_height")) rec.TextHeight = N("text_height");
                    if (Has(w, "arrow_size")) rec.ArrowSize = N("arrow_size");
                    if (Has(w, "landing_distance")) rec.LandingGap = N("landing_distance");
                    if (Has(w, "dogleg_length")) rec.DoglegLength = N("dogleg_length");
                    if (Has(w, "landing")) rec.EnableLanding = Convert.ToBoolean(w["landing"]);
                    if (Has(w, "text_color")) rec.TextColor = ParseColor(Str(w["text_color"]));
                    if (Has(w, "leader_line_color")) rec.LeaderLineColor = ParseColor(Str(w["leader_line_color"]));
                    if (Has(w, "text_style"))
                    {
                        var ts = Str(w["text_style"]);
                        if (texts.Has(ts)) rec.TextStyleId = texts[ts]; else skipped.Add($"leader style '{name}': text style '{ts}' doesn't exist");
                    }
                    changed.Add($"leader style '{name}'");
                }
            }
            return new { created, changed, skipped, note = "Run standards_check to see what is still different." };
        }
    }
}
