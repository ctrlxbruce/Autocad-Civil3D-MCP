using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.GraphicsSystem;

namespace Civil3DMcp.Handlers
{
    /// <summary>
    /// doc.image: a PNG of what the active drawing window shows right now, so Claude can look at its work.
    /// Uses the graphics system's own snapshot of the current viewport (not a screen capture, so other windows on
    /// top don't matter). System.Drawing is used through reflection because the plugin doesn't reference it; it is
    /// always loaded in Civil 3D.
    /// </summary>
    public static class ImageHandler
    {
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hWnd, out RECT r);

        [Tool("doc.image", ReadOnly = true)]
        public static object Image(Args a, Ctx c)
        {
            int maxWidth = Math.Max(200, Math.Min(a.Int("width", 1024), 2000));
            short cvport = Convert.ToInt16(Application.GetSystemVariable("CVPORT"));
            if (!GetClientRect(c.Doc.Window.Handle, out var rc) || rc.Right - rc.Left < 10 || rc.Bottom - rc.Top < 10)
                throw new InvalidOperationException("The drawing window is too small or minimised to take a picture.");
            int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
            var gsm = c.Doc.GraphicsManager;
            // Outside a command Civil 3D 2025 has no "current" view (GetCurrentAcGsView returns null, tested), so
            // ask the graphics system for one of the current viewport.
            var view = gsm.GetCurrentAcGsView(cvport);
            View obtained = null;
            if (view == null)
            {
                var kd = new KernelDescriptor();
                kd.addRequirement(Autodesk.AutoCAD.UniqueString.Intern("3D Drawing"));
                view = obtained = gsm.ObtainAcGsView(cvport, kd);
            }
            if (view == null)
                throw new InvalidOperationException("Civil 3D has no graphics view to capture (is the drawing window minimised?).");
            object snapshot;
            try
            {
                snapshot = typeof(View).GetMethod("GetSnapshot")
                    .Invoke(view, new object[] { new System.Drawing.Rectangle(0, 0, w, h) });
            }
            finally { obtained?.Dispose(); }
            if (snapshot == null) throw new InvalidOperationException("Civil 3D returned no picture.");
            object image = snapshot;
            int outW = w, outH = h;
            var drawing = snapshot.GetType().Assembly;                          // System.Drawing.Common
            try
            {
                if (w > maxWidth)
                {
                    outW = maxWidth;
                    outH = (int)Math.Round(h * (double)maxWidth / w);
                    var imageType = drawing.GetType("System.Drawing.Image");
                    var bitmapType = drawing.GetType("System.Drawing.Bitmap");
                    image = Activator.CreateInstance(bitmapType, new object[] { snapshot, new System.Drawing.Size(outW, outH) });
                }
                var formatType = drawing.GetType("System.Drawing.Imaging.ImageFormat");
                var png = formatType.GetProperty("Png", BindingFlags.Public | BindingFlags.Static).GetValue(null);
                using var ms = new MemoryStream();
                image.GetType().GetMethod("Save", new[] { typeof(Stream), formatType }).Invoke(image, new[] { ms, png });
                return new
                {
                    png_base64 = Convert.ToBase64String(ms.ToArray()),
                    width = outW,
                    height = outH,
                    drawing = DocIds.Name(c.Doc),
                    view = Convert.ToInt32(Application.GetSystemVariable("TILEMODE")) == 1 ? "model space" : "layout",
                    note = "This is the current view. Call doc_zoom_extents first to see the whole drawing."
                };
            }
            finally
            {
                (image as IDisposable)?.Dispose();
                if (!ReferenceEquals(image, snapshot)) (snapshot as IDisposable)?.Dispose();
            }
        }
    }
}
