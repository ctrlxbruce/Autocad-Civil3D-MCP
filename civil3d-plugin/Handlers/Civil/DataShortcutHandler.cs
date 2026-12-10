using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Civil.DataShortcuts;

namespace Civil3DMcp.Handlers
{
    /// <summary>
    /// Data shortcuts: see the working folder, project and published items; pick or create a project; publish
    /// objects of the active (saved) drawing; and create references to published objects in the active drawing.
    /// </summary>
    public static class DataShortcutHandler
    {
        static object Item(DataShortcuts.DataShortcutManager.PublishedItem p, int i) => new
        {
            index = i, name = p.Name, type = p.DSEntityType.ToString(), source = Path.Combine(p.SourceLocation ?? "", p.SourceFileName ?? ""),
            broken = p.IsBroken
        };

        [Tool("ds.status", ReadOnly = true)]
        public static object Status(Args a, Ctx c)
        {
            string current = null; var all = new List<string>();
            try { DataShortcuts.GetAllProjectFolders(ref current, ref all); } catch { }
            var published = new List<object>(); var exportable = new List<object>(); string problem = null;
            try
            {
                bool valid = false;
                using var mgr = DataShortcuts.CreateDataShortcutManager(ref valid);
                if (valid)
                {
                    for (int i = 0; i < mgr.GetPublishedItemsCount(); i++) published.Add(Item(mgr.GetPublishedItemAt(i), i));
                    for (int i = 0; i < mgr.GetExportableItemsCount(); i++)
                    {
                        var e = mgr.GetExportableItemAt(i);
                        exportable.Add(new { index = i, name = e.Name, type = e.DSEntityType.ToString(), published = mgr.IsItemAtIndexAlreadyPublished(i) });
                    }
                }
                else problem = "No data shortcut project is set, or it can't be read.";
            }
            catch (Exception ex) { problem = ex.Message; }
            return new
            {
                working_folder = Safe(DataShortcuts.GetWorkingFolder),
                current_project = Safe(DataShortcuts.GetCurrentProjectFolder),
                projects = all,
                published,
                this_drawing_can_publish = exportable,
                problem
            };
        }

        static string Safe(Func<string> f) { try { return f(); } catch { return null; } }

        [Tool("ds.set_project", NoPreview = "changes Civil 3D's data shortcut folders, not the drawing")]
        public static object SetProject(Args a, Ctx c)
        {
            if (a.Has("working_folder"))
            {
                var wf = a.Str("working_folder");
                if (!Path.IsPathRooted(wf)) throw new ArgumentException("working_folder must be a full path.");
                Directory.CreateDirectory(wf);
                DataShortcuts.SetWorkingFolder(wf);
            }
            var project = a.NeedStr("project");
            var working = DataShortcuts.GetWorkingFolder();
            var folder = Path.IsPathRooted(project) ? project : Path.Combine(working, project);
            if (!Directory.Exists(folder))
            {
                if (!a.Bool("create")) throw new ArgumentException($"Project folder '{folder}' doesn't exist; pass create: true to make it.");
                DataShortcuts.CreateProjectFolder(Path.GetFileName(folder), a.Str("description", ""), false);
            }
            DataShortcuts.SetCurrentProjectFolder(folder);
            return new { working_folder = DataShortcuts.GetWorkingFolder(), current_project = DataShortcuts.GetCurrentProjectFolder() };
        }

        [Tool("ds.publish", NoPreview = "writes data shortcut files to the project")]
        public static object Publish(Args a, Ctx c)
        {
            if (string.IsNullOrEmpty(c.Db.Filename) || !File.Exists(c.Db.Filename))
                throw new InvalidOperationException("Save the drawing first: data shortcuts point to a saved drawing.");
            bool valid = false;
            using var mgr = DataShortcuts.CreateDataShortcutManager(ref valid);
            if (!valid) throw new InvalidOperationException("No data shortcut project is set. Use ds_set_project first.");
            var names = a.Has("names") ? new HashSet<string>(a.Strs("names"), StringComparer.OrdinalIgnoreCase) : null;
            var chosen = new List<string>();
            for (int i = 0; i < mgr.GetExportableItemsCount(); i++)
            {
                var e = mgr.GetExportableItemAt(i);
                if (names == null || names.Contains(e.Name)) { mgr.SetSelectItemAtIndex(i, true); chosen.Add($"{e.Name} ({e.DSEntityType})"); }
            }
            if (chosen.Count == 0) throw new ArgumentException("Nothing to publish: no surface, alignment, profile, pipe network or corridor with those names.");
            var m = mgr;
            if (!DataShortcuts.SaveDataShortcutManager(ref m)) throw new InvalidOperationException("Civil 3D didn't publish the data shortcuts.");
            return new { published = chosen, project = DataShortcuts.GetCurrentProjectFolder() };
        }

        [Tool("ds.create_reference")]
        public static object CreateReference(Args a, Ctx c)
        {
            bool valid = false;
            using var mgr = DataShortcuts.CreateDataShortcutManager(ref valid);
            if (!valid) throw new InvalidOperationException("No data shortcut project is set. Use ds_set_project first.");
            var name = a.NeedStr("name");
            var type = a.Str("type");
            for (int i = 0; i < mgr.GetPublishedItemsCount(); i++)
            {
                var p = mgr.GetPublishedItemAt(i);
                if (!p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                if (type != null && !p.DSEntityType.ToString().Equals(type, StringComparison.OrdinalIgnoreCase)) continue;
                if (p.IsBroken) throw new InvalidOperationException($"The data shortcut '{p.Name}' is broken (its source drawing moved or is missing).");
                var ids = mgr.CreateReference(i, c.Db);
                return new { referenced = p.Name, type = p.DSEntityType.ToString(), handles = Ctx.H(ids) };
            }
            throw new ArgumentException($"No published data shortcut named '{name}'. ds_status lists them.");
        }
    }
}
