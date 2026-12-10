using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.Civil.DatabaseServices;

namespace Civil3DMcp.Handlers
{
    /// <summary>
    /// landxml.export: write surfaces (TIN points and faces), alignments (lines, curves, spirals) with their profiles
    /// (PVIs and parabolic curves) and COGO points to a LandXML 1.2 file. Coordinates are written northing first,
    /// as LandXML expects. Only writes the file you name, with an .xml extension.
    /// </summary>
    public static class LandXmlHandler
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static string F(double v) => v.ToString("0.########", Inv);
        static string NE(Point2d p) => $"{F(p.Y)} {F(p.X)}";
        static string NEZ(Point3d p) => $"{F(p.Y)} {F(p.X)} {F(p.Z)}";

        static string CheckPath(string path, bool overwrite)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                throw new ArgumentException("path must be a full path ending in .xml.");
            path = Path.GetFullPath(path);
            if (!path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("path must end in .xml.");
            foreach (var bad in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                                        Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.System })
            {
                var root = Environment.GetFolderPath(bad);
                if (!string.IsNullOrEmpty(root) && path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"Won't write into {root}.");
            }
            if (File.Exists(path) && !overwrite) throw new ArgumentException($"{path} exists; pass overwrite: true to replace it.");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            return path;
        }

        static (string tag, string linear, string area, string volume) Units(Database db) => db.Insunits switch
        {
            UnitsValue.Millimeters => ("Metric", "millimeter", "squareMeter", "cubicMeter"),
            UnitsValue.Centimeters => ("Metric", "centimeter", "squareMeter", "cubicMeter"),
            UnitsValue.Feet => ("Imperial", "foot", "squareFoot", "cubicYard"),
            UnitsValue.Inches => ("Imperial", "inch", "squareFoot", "cubicYard"),
            _ => ("Metric", "meter", "squareMeter", "cubicMeter"),
        };

        [Tool("landxml.export", NoPreview = "writes a file")]
        public static object Export(Args a, Ctx c)
        {
            var path = CheckPath(a.NeedStr("path"), a.Bool("overwrite"));
            var surfaces = a.Has("surfaces") ? a.Strs("surfaces") : new List<string>();
            var alignments = a.Has("alignments") ? a.Strs("alignments") : new List<string>();
            bool points = a.Bool("points");
            if (surfaces.Count == 0 && alignments.Count == 0 && !points)
                throw new ArgumentException("Choose what to export: surfaces, alignments and/or points: true.");
            var summary = new Dictionary<string, object>();
            var warnings = new List<string>();
            var u = Units(c.Db);
            var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) };
            // Build the whole file in memory and write it at the end, so a failure leaves no half file behind.
            var buffer = new MemoryStream();
            using (var w = XmlWriter.Create(buffer, settings))
            {
                w.WriteStartDocument();
                w.WriteStartElement("LandXML", "http://www.landxml.org/schema/LandXML-1.2");
                w.WriteAttributeString("version", "1.2");
                w.WriteAttributeString("date", DateTime.Now.ToString("yyyy-MM-dd", Inv));
                w.WriteAttributeString("time", DateTime.Now.ToString("HH:mm:ss", Inv));
                w.WriteStartElement("Units");
                w.WriteStartElement(u.tag);
                w.WriteAttributeString("linearUnit", u.linear); w.WriteAttributeString("areaUnit", u.area);
                w.WriteAttributeString("volumeUnit", u.volume); w.WriteAttributeString("angularUnit", "decimal degrees");
                w.WriteAttributeString("directionUnit", "decimal degrees");
                w.WriteEndElement(); w.WriteEndElement();
                w.WriteStartElement("Application");
                w.WriteAttributeString("name", "Civil 3D MCP"); w.WriteAttributeString("manufacturer", "Civil 3D MCP");
                w.WriteEndElement();

                if (points)
                {
                    int n = 0;
                    w.WriteStartElement("CgPoints");
                    foreach (ObjectId id in c.Civ.CogoPoints)
                    {
                        var p = (CogoPoint)c.Open(id);
                        w.WriteStartElement("CgPoint");
                        w.WriteAttributeString("name", p.PointNumber.ToString(Inv));
                        if (!string.IsNullOrEmpty(p.RawDescription)) w.WriteAttributeString("desc", p.RawDescription);
                        w.WriteString(NEZ(new Point3d(p.Easting, p.Northing, p.Elevation)));
                        w.WriteEndElement();
                        n++;
                    }
                    w.WriteEndElement();
                    summary["points"] = n;
                }

                if (surfaces.Count > 0)
                {
                    w.WriteStartElement("Surfaces");
                    var done = new List<object>();
                    foreach (var name in surfaces)
                    {
                        if (!(c.Open(name) is TinSurface s)) { warnings.Add($"{name} is not a TIN surface; skipped."); continue; }
                        var ids = new Dictionary<(double, double, double), int>();
                        var faces = new List<(int, int, int)>();
                        int Id(Point3d p)
                        {
                            var k = (Math.Round(p.X, 6), Math.Round(p.Y, 6), Math.Round(p.Z, 6));
                            if (!ids.TryGetValue(k, out var i)) ids[k] = i = ids.Count + 1;
                            return i;
                        }
                        foreach (TinSurfaceTriangle t in s.GetTriangles(false))
                            faces.Add((Id(t.Vertex1.Location), Id(t.Vertex2.Location), Id(t.Vertex3.Location)));
                        w.WriteStartElement("Surface");
                        w.WriteAttributeString("name", s.Name);
                        if (!string.IsNullOrEmpty(s.Description)) w.WriteAttributeString("desc", s.Description);
                        w.WriteStartElement("Definition");
                        w.WriteAttributeString("surfType", "TIN");
                        w.WriteStartElement("Pnts");
                        foreach (var kv in ids.OrderBy(k => k.Value))
                        {
                            w.WriteStartElement("P"); w.WriteAttributeString("id", kv.Value.ToString(Inv));
                            w.WriteString(NEZ(new Point3d(kv.Key.Item1, kv.Key.Item2, kv.Key.Item3))); w.WriteEndElement();
                        }
                        w.WriteEndElement();
                        w.WriteStartElement("Faces");
                        foreach (var (p1, p2, p3) in faces) w.WriteElementString("F", $"{p1} {p2} {p3}");
                        w.WriteEndElement();
                        w.WriteEndElement(); w.WriteEndElement();
                        done.Add(new { name = s.Name, points = ids.Count, faces = faces.Count });
                    }
                    w.WriteEndElement();
                    summary["surfaces"] = done;
                }

                if (alignments.Count > 0)
                {
                    w.WriteStartElement("Alignments");
                    var done = new List<object>();
                    foreach (var name in alignments)
                    {
                        if (!(c.Open(name) is Alignment al)) { warnings.Add($"{name} is not an alignment; skipped."); continue; }
                        w.WriteStartElement("Alignment");
                        w.WriteAttributeString("name", al.Name);
                        w.WriteAttributeString("length", F(al.Length));
                        w.WriteAttributeString("staStart", F(al.StartingStation));
                        w.WriteStartElement("CoordGeom");
                        int pieces = WriteGeometry(w, al, warnings);
                        w.WriteEndElement();
                        int profiles = 0;
                        var pids = al.GetProfileIds();
                        if (pids.Count > 0)
                        {
                            w.WriteStartElement("Profile");
                            w.WriteAttributeString("name", al.Name);
                            foreach (ObjectId pid in pids)
                            {
                                var p = (Profile)c.Open(pid);
                                w.WriteStartElement("ProfAlign");
                                w.WriteAttributeString("name", p.Name);
                                foreach (ProfilePVI v in p.PVIs)
                                {
                                    double len = 0;
                                    try { if (v.VerticalCurve != null) len = (double)Reflect.Get(v.VerticalCurve, "Length"); } catch { }
                                    if (len > 1e-9)
                                    {
                                        w.WriteStartElement("ParaCurve"); w.WriteAttributeString("length", F(len));
                                        w.WriteString($"{F(v.Station)} {F(v.Elevation)}"); w.WriteEndElement();
                                    }
                                    else w.WriteElementString("PVI", $"{F(v.Station)} {F(v.Elevation)}");
                                }
                                w.WriteEndElement();
                                profiles++;
                            }
                            w.WriteEndElement();
                        }
                        w.WriteEndElement();
                        done.Add(new { name = al.Name, geometry_pieces = pieces, profiles });
                    }
                    w.WriteEndElement();
                    summary["alignments"] = done;
                }
                w.WriteEndElement();
                w.WriteEndDocument();
            }
            File.WriteAllBytes(path, buffer.ToArray());
            return new { file = path, bytes = new FileInfo(path).Length, exported = summary, warnings };
        }

        /// <summary>Lines, arcs and spirals of an alignment in station order. Returns how many were written.</summary>
        static int WriteGeometry(XmlWriter w, Alignment al, List<string> warnings)
        {
            int n = 0;
            var entities = new List<AlignmentEntity>();
            foreach (AlignmentEntity e in al.Entities) entities.Add(e);
            foreach (var e in entities.OrderBy(e => SafeStation(e)))
            {
                for (int i = 0; i < e.SubEntityCount; i++)
                {
                    var sub = e[i];
                    var start = (Point2d)Reflect.Get(sub, "StartPoint");
                    var end = (Point2d)Reflect.Get(sub, "EndPoint");
                    switch (sub.GetType().Name)
                    {
                        case "AlignmentSubEntityLine":
                            w.WriteStartElement("Line");
                            w.WriteElementString("Start", NE(start)); w.WriteElementString("End", NE(end));
                            w.WriteEndElement();
                            break;
                        case "AlignmentSubEntityArc":
                            bool cw = Convert.ToBoolean(Reflect.Get(sub, "Clockwise"));
                            w.WriteStartElement("Curve");
                            w.WriteAttributeString("rot", cw ? "cw" : "ccw");
                            w.WriteAttributeString("radius", F(Convert.ToDouble(Reflect.Get(sub, "Radius"))));
                            w.WriteElementString("Start", NE(start));
                            w.WriteElementString("Center", NE((Point2d)Reflect.Get(sub, "CenterPoint")));
                            w.WriteElementString("End", NE(end));
                            w.WriteEndElement();
                            break;
                        case "AlignmentSubEntitySpiral":
                            w.WriteStartElement("Spiral");
                            w.WriteAttributeString("length", F(Convert.ToDouble(Reflect.Get(sub, "Length"))));
                            w.WriteAttributeString("radiusStart", RadiusText(Reflect.Get(sub, "RadiusIn")));
                            w.WriteAttributeString("radiusEnd", RadiusText(Reflect.Get(sub, "RadiusOut")));
                            try { w.WriteAttributeString("rot", Convert.ToString(Reflect.Get(sub, "Direction"), Inv).Contains("Left") ? "ccw" : "cw"); } catch { }
                            w.WriteAttributeString("spiType", "clothoid");
                            w.WriteElementString("Start", NE(start)); w.WriteElementString("End", NE(end));
                            w.WriteEndElement();
                            break;
                        default:
                            warnings.Add($"{al.Name}: a {sub.GetType().Name} was skipped.");
                            continue;
                    }
                    n++;
                }
            }
            return n;
        }

        static double SafeStation(AlignmentEntity e)
        {
            try { return Convert.ToDouble(Reflect.Get(e[0], "StartStation")); } catch { return 0; }
        }

        static string RadiusText(object r)
        {
            double v = Convert.ToDouble(r);
            return double.IsInfinity(v) || v > 1e12 || v == 0 ? "INF" : F(v);
        }
    }
}
