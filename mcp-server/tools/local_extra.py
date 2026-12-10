# Handled by the Python server itself: the offline Autodesk help, and choosing between several running Civil 3D.
TOOLS: dict = {}
LOCAL_TOOLS = {
    "help.search": ("Search the Autodesk Civil 3D help installed on this PC (offline help) for how to do something "
                    "in Civil 3D. Returns matching topics with a snippet; read one with help_read.",
                    {"query": ("string", "What the user wants to do, e.g. 'grading criteria' or 'publish data shortcuts'", True),
                     "limit": ("integer", "Max topics (default 5)")}),
    "help.read": ("Read one topic of the Autodesk Civil 3D offline help found with help_search.",
                  {"topic": ("string", "topic from help_search", True)}),
    "pkt.inspect": ("Read a Subassembly Composer .pkt file (no Civil 3D needed): is the package sound, what is it, and which "
                    "parameters it takes with defaults. Use it before adding a custom subassembly to an assembly.",
                    {"path": ("string", "Full path of the .pkt file", True)}),
    "standards.get": ("The project's drawing standards: global rules plus the project's own (project wins), as rules text and "
                      "values (fonts, text, dimension and leader styles, layers, layouts). Read them before drawing; they "
                      "are also shown when you call doc_info.",
                      {"project_folder": ("string", "Full path of a project folder (default: the active drawing's project)")}),
    "standards.save": ("Save drawing standards the user approved: rules_md (text) and/or standards (values), at scope 'global' "
                       "or 'project' (the .civil3d-mcp folder of the drawing's project). Merged by name into what exists unless "
                       "replace. Show the user the draft first and save only after they agree.",
                       {"scope": ("string", "global or project", True),
                        "rules_md": ("string", "The rules as Markdown text"),
                        "standards": ("object", "Values: text_styles, dim_styles, mleader_styles, layers, layout, rules..."),
                        "project_folder": ("string", "Full path of the project folder when the drawing isn't saved yet"),
                        "replace": ("boolean", "Replace the saved values instead of merging")}),
    "standards.learn_from_pdf": ("Learn what an approved PDF shows (no Civil 3D needed): page size, fonts (embedded or not), text sizes, "
                                 "line weights and colours, and layer names if the PDF has layers, plus a draft rules.md. A PDF has "
                                 "no styles: learn dimension and leader styles from the DWG. Show the draft to the user before saving.",
                                 {"path": ("string", "Full path of the .pdf", True),
                                  "max_pages": ("integer", "Pages to read (default 3)")}),
    "system.instances": ("List every running Civil 3D the plugin answers in: port, version and active drawing.", {}),
    "system.use_instance": ("Work in the Civil 3D on this port from now on (when several are open). Ask the user which.",
                            {"port": ("integer", "Port from system_instances", True)}),
}
