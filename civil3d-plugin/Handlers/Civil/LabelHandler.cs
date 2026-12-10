using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.Civil.DatabaseServices;
using Label = Autodesk.Civil.DatabaseServices.Label;

namespace Civil3DMcp.Handlers
{
    /// <summary>
    /// Civil 3D labels: surface spot elevations and slopes, alignment station/offset, notes, and segment labels on
    /// lines, arcs and polylines. Without a style name the drawing's first style of that kind is used.
    /// </summary>
    public static class LabelHandler
    {
        static ObjectId Style(Ctx c, Args a, string category) => c.StyleId(category, a.Str("style"));
        static ObjectId Marker(Ctx c, Args a) => c.StyleId("MarkerStyles", a.Str("marker_style"));

        static List<object> Report(Ctx c, IEnumerable<ObjectId> ids, Args a)
        {
            var list = new List<object>();
            foreach (var id in ids)
            {
                var e = c.Open(id, true) as Autodesk.AutoCAD.DatabaseServices.Entity;
                if (e != null && a.Has("layer")) e.Layer = c.Open<LayerTableRecord>(c.EnsureLayer(a.Str("layer"))).Name;
                list.Add(Ctx.H(id));
            }
            return list;
        }

        [Tool("labels.surface_spot")]
        public static object SurfaceSpot(Args a, Ctx c)
        {
            var surfaceId = c.Find(a.NeedStr("surface"));
            var style = Style(c, a, "LabelStyles.SurfaceLabelStyles.SpotElevationLabelStyles");
            var marker = Marker(c, a);
            var ids = a.Pts("points").Select(p => SurfaceElevationLabel.Create(surfaceId, new Point2d(p.X, p.Y), style, marker)).ToList();
            return new { labels = Report(c, ids, a), count = ids.Count };
        }

        [Tool("labels.surface_slope")]
        public static object SurfaceSlope(Args a, Ctx c)
        {
            var surfaceId = c.Find(a.NeedStr("surface"));
            var style = Style(c, a, "LabelStyles.SurfaceLabelStyles.SlopeLabelStyles");
            var p1 = a.Pt("point");
            ObjectId id = a.Has("point2")
                ? SurfaceSlopeLabel.Create(surfaceId, new Point2d(p1.X, p1.Y), new Point2d(a.Pt("point2").X, a.Pt("point2").Y), style)
                : SurfaceSlopeLabel.Create(surfaceId, new Point2d(p1.X, p1.Y), style);
            return new { label = Report(c, new[] { id }, a)[0], kind = a.Has("point2") ? "two-point" : "one-point" };
        }

        [Tool("labels.station_offset")]
        public static object StationOffset(Args a, Ctx c)
        {
            var alId = c.Find(a.NeedStr("alignment"));
            var style = Style(c, a, "LabelStyles.AlignmentLabelStyles.StationOffsetLabelStyles");
            var marker = Marker(c, a);
            var ids = a.Pts("points").Select(p => StationOffsetLabel.Create(alId, style, marker, new Point2d(p.X, p.Y))).ToList();
            return new { labels = Report(c, ids, a), count = ids.Count };
        }

        [Tool("labels.note")]
        public static object Note(Args a, Ctx c)
        {
            var style = Style(c, a, "LabelStyles.GeneralNoteLabelStyles");
            var marker = Marker(c, a);
            var id = NoteLabel.Create(a.Pt("point"), style, marker);
            var warnings = new List<string>();
            if (a.Has("text"))
            {
                // Replace the style's text with the given text in every text part of the label.
                try
                {
                    var label = (Label)c.Open(id, true);
                    var parts = label.GetTextComponentIds();
                    if (parts.Count == 0) warnings.Add("The note style has no text part to replace; pick another style.");
                    foreach (ObjectId part in parts) label.SetTextComponentOverride(part, a.Str("text"));
                }
                catch (Exception ex) { warnings.Add("Text not set: " + ex.Message); }
            }
            return new { label = Report(c, new[] { id }, a)[0], warnings };
        }

        [Tool("labels.segment")]
        public static object Segment(Args a, Ctx c)
        {
            var curveId = c.Find(a.NeedStr("handle"));
            bool arc = c.Open(curveId) is Arc;
            double ratio = Math.Max(0, Math.Min(1, a.Dbl("ratio", 0.5)));
            ObjectId id;
            if (a.Has("style"))
            {
                // The style name applies to the kind of segment labelled; the other kind keeps the default.
                var lineStyle = c.StyleId("LabelStyles.GeneralLineLabelStyles", arc ? null : a.Str("style"));
                var curveStyle = c.StyleId("LabelStyles.GeneralCurveLabelStyles", arc ? a.Str("style") : null);
                id = GeneralSegmentLabel.Create(curveId, ratio, lineStyle, curveStyle);
            }
            else id = GeneralSegmentLabel.Create(curveId, ratio);
            return new { label = Report(c, new[] { id }, a)[0], at = ratio };
        }
    }
}
