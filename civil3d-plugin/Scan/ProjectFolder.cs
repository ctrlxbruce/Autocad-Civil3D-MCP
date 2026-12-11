using System;
using System.IO;

namespace Civil3DMcp.Scan
{
    /// <summary>Where a project's .civil3d-mcp folder is. No Civil 3D code in here, so the tests can run it.</summary>
    public static class ProjectFolder
    {
        /// <summary>
        /// The .civil3d-mcp folder of the project that holds this drawing file, walking up from its folder, or null.
        /// Only an existing .dwg file counts: a new drawing reports its template as its file name.
        /// </summary>
        public static string FindRoot(string dwgFile)
        {
            try
            {
                if (string.IsNullOrEmpty(dwgFile) || !File.Exists(dwgFile)
                    || !dwgFile.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)) return null;
                var dir = Path.GetDirectoryName(dwgFile);
                while (!string.IsNullOrEmpty(dir))
                {
                    var p = Path.Combine(dir, ".civil3d-mcp");
                    if (Directory.Exists(p)) return p;
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch { }
            return null;
        }

        /// <summary>The trusted folders for one kind ("lisp" or "dynamo"), the project's first (it wins on equal names).</summary>
        public static (string scope, string dir)[] Folders(string projectRoot, string userRoot, string kind) =>
            projectRoot == null
                ? new[] { ("my", Path.Combine(userRoot, kind)) }
                : new[] { ("project", Path.Combine(projectRoot, kind)), ("my", Path.Combine(userRoot, kind)) };
    }
}
