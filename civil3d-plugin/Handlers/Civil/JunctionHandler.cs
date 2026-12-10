using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Civil3DMcp.Handlers
{
    /// <summary>
    /// Junction geometry: kerb returns (simple or three-centred) between two kerb lines, tapers (straight or
    /// reverse curve), and a simplified turning check of a vehicle path. Plain geometry from the inputs: the design
    /// values (radii, taper lengths, design vehicle) come from the user's standard. turn_check is not a swept-path
    /// simulation like Vehicle Tracking or AutoTURN.
    /// </summary>
    public static class JunctionHandler
    {
        static double Cross(Vector2d a, Vector2d b) => a.X * b.Y - a.Y * b.X;
        static Vector2d Rot(Vector2d v, double ang) => new Vector2d(v.X * Math.Cos(ang) - v.Y * Math.Sin(ang), v.X * Math.Sin(ang) + v.Y * Math.Cos(ang));
        static Point2d P2(Point3d p) => new Point2d(p.X, p.Y);

        /// <summary>The two ends of a straight kerb line: a Line, or a polyline with two vertices.</summary>
        static (Point2d a, Point2d b) Ends(Ctx c, string handle)
        {
            var o = c.Open(handle);
            if (o is Line l) return (P2(l.StartPoint), P2(l.EndPoint));
            if (o is Polyline pl && pl.NumberOfVertices == 2 && pl.GetBulgeAt(0) == 0) return (pl.GetPoint2dAt(0), pl.GetPoint2dAt(1));
            throw new ArgumentException($"{handle} must be a straight line (a Line, or a two-point polyline).");
        }

        static Point2d Intersect(Point2d p, Vector2d d, Point2d q, Vector2d e)
        {
            double den = Cross(d, e);
            if (Math.Abs(den) < 1e-12) throw new ArgumentException("The two kerb lines are parallel.");
            double t = Cross(q - p, e) / den;
            return p + d * t;
        }

        [Tool("road.kerb_return")]
        public static object KerbReturn(Args a, Ctx c)
        {
            var (a1, b1) = Ends(c, a.NeedStr("line1"));
            var (a2, b2) = Ends(c, a.NeedStr("line2"));
            var I = Intersect(a1, (b1 - a1).GetNormal(), a2, (b2 - a2).GetNormal());
            // Travel along line 1 towards the corner, then away from it along line 2.
            var far1 = a1.GetDistanceTo(I) > b1.GetDistanceTo(I) ? a1 : b1;
            var far2 = a2.GetDistanceTo(I) > b2.GetDistanceTo(I) ? a2 : b2;
            var d1 = (I - far1).GetNormal();
            var d2 = (far2 - I).GetNormal();
            double turn = Math.Sign(Cross(d1, d2));                     // +1 left, -1 right
            double delta = Math.Acos(Math.Max(-1, Math.Min(1, d1.DotProduct(d2))));
            if (delta < 1e-6 || turn == 0) throw new ArgumentException("The kerb lines are in line; there is no corner to round.");

            var radii = a.Has("radii") ? a.Dbls("radii") : new List<double> { a.Dbl("radius") };
            if (radii.Count != 1 && radii.Count != 3) throw new ArgumentException("Give radius, or radii [R1, R2, R3] for a three-centred return.");
            if (radii.Any(r => r <= 0)) throw new ArgumentException("Radii must be positive.");
            var angles = new List<double>();
            if (radii.Count == 1) angles.Add(delta);
            else
            {
                var ends = a.Has("end_angles") ? a.Dbls("end_angles").Select(x => x * Math.PI / 180).ToList()
                                               : new List<double> { delta * 0.25, delta * 0.25 };
                if (ends.Count != 2) throw new ArgumentException("end_angles needs two values in degrees (first and last arc).");
                double mid = delta - ends[0] - ends[1];
                if (mid <= 0) throw new ArgumentException($"end_angles add up to more than the corner's turn ({delta * 180 / Math.PI:F2} degrees).");
                angles.AddRange(new[] { ends[0], mid, ends[1] });
            }

            // Build the curve from the origin heading d1, then slide it along line 1 until its end lies on line 2.
            var pts = new List<Point2d> { Point2d.Origin };
            var heading = d1;
            for (int i = 0; i < radii.Count; i++)
            {
                var normal = Rot(heading, turn * Math.PI / 2);
                var centre = pts[^1] + normal * radii[i];
                var end = centre + Rot(pts[^1] - centre, turn * angles[i]);
                pts.Add(end);
                heading = Rot(heading, turn * angles[i]);
            }
            var V = pts[^1] - pts[0];
            double t = Cross(V, d2) / Cross(d1, d2);                    // start = I - d1 * t
            var start = I - d1 * t;
            var shift = start - Point2d.Origin;
            var verts = pts.Select(p => p + shift).ToList();
            var warnings = new List<string>();
            if (t <= 0 || (verts[^1] - I).DotProduct(d2) <= 0) warnings.Add("The return doesn't fit before the corner; use smaller radii.");
            double len1 = far1.GetDistanceTo(I), len2 = far2.GetDistanceTo(I);
            if (verts[0].GetDistanceTo(I) > len1 + 1e-6) warnings.Add("The return starts beyond the end of line1.");
            if (verts[^1].GetDistanceTo(I) > len2 + 1e-6) warnings.Add("The return ends beyond the end of line2.");

            var pl = new Polyline();
            for (int i = 0; i < verts.Count; i++)
                pl.AddVertexAt(i, verts[i], i < radii.Count ? turn * Math.Tan(angles[i] / 4) : 0, 0, 0);
            pl.Elevation = 0;
            var id = c.Add(pl, a);
            if (a.Bool("trim"))
            {
                // Shorten each kerb line to its tangent point.
                void Trim(string h, Point2d keepFar, Point2d tp)
                {
                    var o = c.Open(h, true);
                    if (o is Line l)
                    {
                        if (P2(l.StartPoint).GetDistanceTo(keepFar) < 1e-9) l.EndPoint = new Point3d(tp.X, tp.Y, l.EndPoint.Z);
                        else l.StartPoint = new Point3d(tp.X, tp.Y, l.StartPoint.Z);
                    }
                    else if (o is Polyline p2)
                    {
                        int idx = p2.GetPoint2dAt(0).GetDistanceTo(keepFar) < 1e-9 ? 1 : 0;
                        p2.SetPointAt(idx, tp);
                    }
                }
                Trim(a.NeedStr("line1"), far1, verts[0]);
                Trim(a.NeedStr("line2"), far2, verts[^1]);
            }
            return new
            {
                handle = Ctx.H(id),
                kind = radii.Count == 1 ? "simple" : "three-centred",
                corner = Conv.Plain(new Point3d(I.X, I.Y, 0)),
                turn = turn > 0 ? "left" : "right",
                deflection_deg = Math.Round(delta * 180 / Math.PI, 4),
                tangent_point_1 = Conv.Plain(new Point3d(verts[0].X, verts[0].Y, 0)),
                tangent_point_2 = Conv.Plain(new Point3d(verts[^1].X, verts[^1].Y, 0)),
                arcs = radii.Select((r, i) => new { radius = r, angle_deg = Math.Round(angles[i] * 180 / Math.PI, 4), length = Math.Round(r * angles[i], 4) }),
                length = Math.Round(pl.Length, 4),
                trimmed = a.Bool("trim"),
                warnings
            };
        }

        [Tool("road.taper")]
        public static object Taper(Args a, Ctx c)
        {
            var start = a.Pt("start");
            double L = a.Dbl("length"), W = a.Dbl("offset");
            if (L <= 0 || W == 0) throw new ArgumentException("length must be positive and offset non-zero (positive = to the left).");
            Vector2d dir;
            if (a.Has("along"))
            {
                var (p, q) = Ends(c, a.Str("along"));
                dir = (q - p).GetNormal();
                if (P2(start).GetDistanceTo(q) < P2(start).GetDistanceTo(p)) dir = -dir;  // run away from the near end
            }
            else dir = new Vector2d(Math.Cos(a.Deg("direction")), Math.Sin(a.Deg("direction")));
            var nrm = Rot(dir, Math.PI / 2);
            Point2d At(double x, double y) => new Point2d(start.X, start.Y) + dir * x + nrm * y;
            var type = a.Str("type", "straight").ToLowerInvariant();
            var pl = new Polyline();
            double? radius = null;
            if (type == "straight")
            {
                pl.AddVertexAt(0, At(0, 0), 0, 0, 0);
                pl.AddVertexAt(1, At(L, W), 0, 0, 0);
            }
            else if (type == "reverse_curve")
            {
                // Two equal arcs, tangent to the direction at both ends: R = (L^2 + W^2) / (4|W|).
                double R = (L * L + W * W) / (4 * Math.Abs(W));
                double theta = Math.Asin(Math.Min(1, (L / 2) / R));
                double s = Math.Sign(W), b = Math.Tan(theta / 4);
                pl.AddVertexAt(0, At(0, 0), s * b, 0, 0);
                pl.AddVertexAt(1, At(L / 2, W / 2), -s * b, 0, 0);
                pl.AddVertexAt(2, At(L, W), 0, 0, 0);
                radius = R;
            }
            else throw new ArgumentException("type must be 'straight' or 'reverse_curve'.");
            var id = c.Add(pl, a);
            return new
            {
                handle = Ctx.H(id), type, length = L, offset = W,
                ratio = $"1:{Math.Round(L / Math.Abs(W), 2)}",
                radius = radius.HasValue ? Math.Round(radius.Value, 4) : (double?)null,
                end = Conv.Plain(new Point3d(At(L, W).X, At(L, W).Y, start.Z))
            };
        }

        [Tool("road.turn_check", ReadOnly = true)]
        public static object TurnCheck(Args a, Ctx c)
        {
            var pl = c.Open(a.NeedStr("path")) as Polyline ?? throw new ArgumentException("path must be a polyline (the vehicle's path, centre of the front axle).");
            double minR = a.Dbl("min_radius"), L = a.Dbl("wheelbase"), B = a.Dbl("width");
            if (minR <= 0 || L <= 0 || B <= 0) throw new ArgumentException("Give the design vehicle: min_radius, wheelbase and width (drawing units).");
            var arcs = new List<object>();
            double tightest = double.MaxValue, maxOff = 0;
            int fails = 0;
            for (int i = 0; i < pl.NumberOfVertices - 1 || (pl.Closed && i < pl.NumberOfVertices); i++)
            {
                double bulge = pl.GetBulgeAt(i);
                if (Math.Abs(bulge) < 1e-12) continue;
                var seg = pl.GetArcSegment2dAt(i);
                double R = seg.Radius;
                tightest = Math.Min(tightest, R);
                double off = R > L ? R - Math.Sqrt(R * R - L * L) : double.NaN;      // rear axle runs inside the front
                bool ok = R >= minR && !double.IsNaN(off);
                if (!ok) fails++;
                if (!double.IsNaN(off)) maxOff = Math.Max(maxOff, off);
                arcs.Add(new
                {
                    segment = i, radius = Math.Round(R, 4), turn = bulge > 0 ? "left" : "right",
                    off_tracking = double.IsNaN(off) ? (double?)null : Math.Round(off, 4),
                    swept_width = double.IsNaN(off) ? (double?)null : Math.Round(B + off, 4),
                    ok
                });
            }
            return new
            {
                path_length = Math.Round(pl.Length, 4),
                arcs,
                tightest_radius = arcs.Count == 0 ? (double?)null : Math.Round(tightest, 4),
                max_off_tracking = Math.Round(maxOff, 4),
                max_swept_width = Math.Round(B + maxOff, 4),
                passes = fails == 0,
                note = "Simplified: steady-state off-tracking R - sqrt(R^2 - wheelbase^2) on each arc of the path. Not a "
                       + "swept-path simulation; check critical turns in Vehicle Tracking or AutoTURN."
            };
        }
    }
}
