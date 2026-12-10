using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.Civil.DatabaseServices;
using Surface = Autodesk.Civil.DatabaseServices.Surface;

namespace Civil3DMcp.Handlers
{
    /// <summary>
    /// QA comparisons, read only: surface against surveyed check points (RMSE), surface against surface on a grid,
    /// and one profile against another along an alignment (as-built against design). Differences are reported
    /// without pass/fail limits unless a tolerance is given.
    /// </summary>
    public static class CompareHandler
    {
        sealed class Stats
        {
            public int N; public double Sum, SumSq, Min = double.MaxValue, Max = double.MinValue;
            public void Add(double d) { N++; Sum += d; SumSq += d * d; Min = Math.Min(Min, d); Max = Math.Max(Max, d); }
            public object Result(double? tolerance, int within) => N == 0 ? (object)new { count = 0 } : new
            {
                count = N,
                mean = Math.Round(Sum / N, 4),
                rmse = Math.Round(Math.Sqrt(SumSq / N), 4),
                std_dev = Math.Round(Math.Sqrt(Math.Max(0, SumSq / N - (Sum / N) * (Sum / N))), 4),
                min = Math.Round(Min, 4),
                max = Math.Round(Max, 4),
                max_abs = Math.Round(Math.Max(Math.Abs(Min), Math.Abs(Max)), 4),
                within_tolerance = tolerance.HasValue ? (object)new { tolerance, count = within, percent = Math.Round(100.0 * within / N, 1) } : null
            };
        }

        static double? Z(Surface s, double x, double y)
        {
            try { var z = s.FindElevationAtXY(x, y); return double.IsNaN(z) ? null : z; } catch { return null; }
        }

        [Tool("surface.compare_points", ReadOnly = true)]
        public static object ComparePoints(Args a, Ctx c)
        {
            var s = c.Open(a.NeedStr("surface")) as Surface ?? throw new ArgumentException("surface must be a Civil 3D surface.");
            double? tol = a.Has("tolerance") ? a.Dbl("tolerance") : null;
            var samples = new List<(string id, double x, double y, double z)>();
            if (a.Has("points"))
            {
                int i = 0;
                foreach (var p in a.Pts("points")) samples.Add(($"#{++i}", p.X, p.Y, p.Z));
            }
            else
            {
                HashSet<uint> only = null;
                if (a.Has("point_group"))
                {
                    var pg = c.Open(a.NeedStr("point_group")) as PointGroup ?? throw new ArgumentException("point_group not found.");
                    only = new HashSet<uint>(pg.GetPointNumbers());
                }
                foreach (ObjectId id in c.Civ.CogoPoints)
                {
                    var cp = (CogoPoint)c.Open(id);
                    if (only != null && !only.Contains(cp.PointNumber)) continue;
                    samples.Add((cp.PointNumber.ToString(), cp.Easting, cp.Northing, cp.Elevation));
                }
            }
            if (samples.Count == 0) throw new ArgumentException("No check points: give points [[x,y,z],...], a point_group, or add COGO points.");
            var st = new Stats();
            int within = 0, outside = 0;
            var rows = new List<(string id, double x, double y, double z, double sz, double dz)>();
            foreach (var (id, x, y, z) in samples)
            {
                var sz = Z(s, x, y);
                if (sz == null) { outside++; continue; }
                double dz = z - sz.Value;                          // + = point above the surface
                st.Add(dz);
                if (tol.HasValue && Math.Abs(dz) <= tol.Value) within++;
                rows.Add((id, x, y, z, sz.Value, dz));
            }
            return new
            {
                surface = s.Name,
                stats = st.Result(tol, within),
                outside_surface = outside,
                worst = rows.OrderByDescending(r => Math.Abs(r.dz)).Take(a.Int("worst", 10))
                            .Select(r => new { point = r.id, r.x, r.y, point_z = Math.Round(r.z, 4), surface_z = Math.Round(r.sz, 4), dz = Math.Round(r.dz, 4) }),
                note = "dz = point elevation - surface elevation (positive: point above the surface)."
            };
        }

        [Tool("surface.compare_surfaces", ReadOnly = true)]
        public static object CompareSurfaces(Args a, Ctx c)
        {
            var b = c.Open(a.NeedStr("base")) as Surface ?? throw new ArgumentException("base must be a surface.");
            var o = c.Open(a.NeedStr("comparison")) as Surface ?? throw new ArgumentException("comparison must be a surface.");
            var gb = b.GetGeneralProperties(); var go = o.GetGeneralProperties();
            double x0 = Math.Max(gb.MinimumCoordinateX, go.MinimumCoordinateX), x1 = Math.Min(gb.MaximumCoordinateX, go.MaximumCoordinateX);
            double y0 = Math.Max(gb.MinimumCoordinateY, go.MinimumCoordinateY), y1 = Math.Min(gb.MaximumCoordinateY, go.MaximumCoordinateY);
            if (x1 <= x0 || y1 <= y0) throw new ArgumentException("The two surfaces don't overlap.");
            double spacing = a.Has("spacing") ? a.Dbl("spacing") : Math.Max((x1 - x0), (y1 - y0)) / 100.0;
            if (spacing <= 0) throw new ArgumentException("spacing must be positive.");
            if ((x1 - x0) / spacing * (y1 - y0) / spacing > 250000)
                throw new ArgumentException($"spacing {spacing} gives too many samples; use a larger spacing.");
            double? tol = a.Has("tolerance") ? a.Dbl("tolerance") : null;
            var st = new Stats();
            int within = 0, samples = 0;
            var worst = new List<(double x, double y, double dz)>();
            var bins = new SortedDictionary<double, int>();
            double binSize = a.Has("bin_size") ? a.Dbl("bin_size") : 0.1;
            for (double x = x0 + spacing / 2; x < x1; x += spacing)
                for (double y = y0 + spacing / 2; y < y1; y += spacing)
                {
                    samples++;
                    var zb = Z(b, x, y); if (zb == null) continue;
                    var zo = Z(o, x, y); if (zo == null) continue;
                    double dz = zo.Value - zb.Value;               // + = comparison above base (fill)
                    st.Add(dz);
                    if (tol.HasValue && Math.Abs(dz) <= tol.Value) within++;
                    worst.Add((x, y, dz));
                    double bin = Math.Floor(dz / binSize) * binSize;
                    bins[bin] = bins.TryGetValue(bin, out var n) ? n + 1 : 1;
                }
            return new
            {
                @base = b.Name, comparison = o.Name, spacing, grid_points = samples,
                stats = st.Result(tol, within),
                histogram = bins.Count <= 60 ? bins.Select(kv => new { from = Math.Round(kv.Key, 4), to = Math.Round(kv.Key + binSize, 4), count = kv.Value }) : null,
                worst = worst.OrderByDescending(w => Math.Abs(w.dz)).Take(a.Int("worst", 10)).Select(w => new { x = Math.Round(w.x, 3), y = Math.Round(w.y, 3), dz = Math.Round(w.dz, 4) }),
                note = "dz = comparison - base on a grid over the overlap (positive: comparison is higher). For volumes use surface_volume."
            };
        }

        [Tool("profile.compare", ReadOnly = true)]
        public static object CompareProfiles(Args a, Ctx c)
        {
            var al = c.Open(a.NeedStr("alignment")) as Alignment ?? throw new ArgumentException("alignment not found.");
            Profile Find(string name)
            {
                foreach (ObjectId id in al.GetProfileIds())
                {
                    var p = (Profile)c.Open(id);
                    if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || Ctx.H(id).Equals(name, StringComparison.OrdinalIgnoreCase)) return p;
                }
                throw new ArgumentException($"Alignment '{al.Name}' has no profile '{name}'.");
            }
            var design = Find(a.NeedStr("profile"));
            var other = Find(a.NeedStr("other_profile"));
            double s0 = Math.Max(design.StartingStation, other.StartingStation), s1 = Math.Min(design.EndingStation, other.EndingStation);
            if (s1 <= s0) throw new ArgumentException("The two profiles don't cover common stations.");
            double step = a.Has("interval") ? a.Dbl("interval") : Math.Max(1, (s1 - s0) / 100.0);
            double? tol = a.Has("tolerance") ? a.Dbl("tolerance") : null;
            var st = new Stats();
            int within = 0;
            var rows = new List<object>();
            var all = new List<(double st, double dz)>();
            for (double s = s0; s <= s1 + 1e-9; s += step)
            {
                double zd, zo;
                try { zd = design.ElevationAt(s); zo = other.ElevationAt(s); } catch { continue; }
                double dz = zo - zd;                               // + = other (as-built) above design
                st.Add(dz);
                if (tol.HasValue && Math.Abs(dz) <= tol.Value) within++;
                all.Add((s, dz));
                if (rows.Count < 200) rows.Add(new { station = Math.Round(s, 3), design = Math.Round(zd, 4), other = Math.Round(zo, 4), dz = Math.Round(dz, 4) });
            }
            return new
            {
                alignment = al.Name, profile = design.Name, other_profile = other.Name, from_station = s0, to_station = s1, interval = step,
                stats = st.Result(tol, within),
                worst = all.OrderByDescending(x => Math.Abs(x.dz)).Take(a.Int("worst", 10)).Select(x => new { station = Math.Round(x.st, 3), dz = Math.Round(x.dz, 4) }),
                table = rows,
                note = "dz = other_profile - profile at each station (positive: other is higher)."
            };
        }
    }
}
