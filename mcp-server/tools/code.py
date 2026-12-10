_CODE_DESC = (
    "C# runs INSIDE Civil 3D with the full AutoCAD + Civil 3D .NET API (Roslyn). Globals: Document, CivilDoc, "
    "Database, Transaction (already open), Editor, Ctx (helpers: Ctx.Find(\"EG\") → ObjectId by name/handle, "
    "Ctx.Add(entity) → adds to current space, Ctx.StyleId(category,name), Ctx.EnsureLayer(name), Ctx.ModelSpace()), "
    "Inputs (dict of your inputs), Print(x) for notes. Imported: System, System.Linq, Autodesk.AutoCAD.DatabaseServices/"
    "Geometry/ApplicationServices/EditorInput/Colors, Autodesk.Civil, Autodesk.Civil.ApplicationServices, "
    "Autodesk.Civil.DatabaseServices, Civil3DMcp (Conv.ToPoint3d, Conv.ToColor...). 'Entity' = AutoCAD Entity, "
    "'Surface' = Civil Surface; use full names for styles (Autodesk.Civil.DatabaseServices.Styles.SurfaceStyle). "
    "Do NOT start/commit transactions yourself. End with `return <value>;` to get data back as JSON. "
    "Check skills_search first for a ready template, and code_api_lookup when unsure of a class or method."
)
_PARAMS = {"code": ("string", "C# script body", True), "inputs": ("object", "Values available as Inputs[\"key\"]")}

TOOLS = {
    "code.execute": ("Run C# that CHANGES the drawing (transaction is committed). " + _CODE_DESC, _PARAMS),
    "code.query": ("Run C# READ-ONLY (transaction always rolled back, nothing changes). Use for questions/reports. " + _CODE_DESC, _PARAMS),
    "code.api_lookup": ("Look up the AutoCAD / Civil 3D .NET API loaded in Civil 3D before writing C#: signatures of "
                        "classes, methods, properties (marked static where they are). query: words, e.g. 'ImportPoints' "
                        "or 'surface elevation'; or type: every member of one class, e.g. 'CogoPointCollection'.",
                        {"query": ("string", "Words to find in type or member names"),
                         "type": ("string", "A class name (short or full) to list all its members"),
                         "limit": ("integer", "Max results (default 25)")}),
    "standards.learn_from_dwg": ("Learn the standards of an APPROVED drawing: reads the .dwg (opened in the background, read only, "
                                 "never changed) and returns the text styles and fonts, dimension and leader styles, layers, layouts, "
                                 "blocks it defines, how much each is used, and a draft rules.md. Show the draft to the user, "
                                 "let them correct it, then save it with standards_save.",
                                 {"path": ("string", "Full path of the approved .dwg", True),
                                  "max_entities": ("integer", "Most objects to scan for usage (default 60000)")}),
    "standards.apply": ("Make the ACTIVE drawing follow the project standards: create the standard's text styles, layers and "
                        "dimension styles that are missing and correct the ones that differ (font, height, colour, linetype, "
                        "lineweight, dimension values); existing leader styles are corrected, not created. Preview it first with "
                        "doc_preview and tell the user what changes. Arrows and unloaded linetypes are reported, not set.",
                        {"sections": ("strings", "text_styles, layers, dim_styles, mleader_styles (default all)"),
                         "names": ("strings", "Only these style or layer names"),
                         "create_missing": ("boolean", "Create what is missing (default true)"),
                         "fix_existing": ("boolean", "Correct what exists but differs (default true)")}),
    "standards.check": ("Check the ACTIVE drawing against the project standards (global + project): fonts and text styles, "
                        "dimension and leader styles, layer colour/linetype/lineweight and naming, layout paper and plot style, "
                        "ByLayer, text outside the standard. Changes nothing.", {}),
}

# Handled by the Python server itself (no Civil 3D call)
LOCAL_TOOLS = {
    "skills.list": ("List the C# skill templates (by category: surfaces, points, alignments, drawing, geometry, pipes, workflows).",
                    {"category": ("string", "Optional category")}),
    "skills.search": ("Search skill templates by words, e.g. 'contour smoothing', 'import csv', 'volume'.",
                      {"query": ("string", "Search words", True)}),
    "skills.read": ("Read a skill template (code + example inputs) to adapt and run with code_execute / code_query.",
                    {"name": ("string", "Skill name, e.g. 'contour_style' or 'surfaces/contour_style'", True)}),
    "skills.save": ("Save a C# script that worked as the user's own skill (category 'my'), so it can be found with "
                    "skills_search and run again later. Ask the user first. Doesn't touch the drawing.",
                    {"name": ("string", "Short name, letters/digits/underscores, e.g. 'label_manholes'", True),
                     "description": ("string", "What it does, one sentence", True),
                     "code": ("string", "The C# script body that worked", True),
                     "example_inputs": ("object", "Example Inputs for it"),
                     "mode": ("string", "'execute' (changes the drawing, default) or 'query' (read-only)"),
                     "tags": ("strings", "Search words"),
                     "overwrite": ("boolean", "Replace the user's own skill with this name"),
                     "scope": ("string", "my (all the user's projects, default) or project (only this drawing's project)")}),
    "skills.delete": ("Delete one of the user's own saved skills (category 'my'). Built-in skills can't be deleted.",
                      {"name": ("string", "Skill name", True)}),
}
