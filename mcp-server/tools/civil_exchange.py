TOOLS = {
    "ds.status": ("Data shortcuts: working folder, current project, all projects, the published shortcuts (and whether "
                  "any are broken), and what the active drawing could publish.", {}),
    "ds.set_project": ("Set the data shortcut working folder and/or current project (create: true makes a new project "
                       "folder). Changes Civil 3D's data shortcut setting for the user, not the drawing: ask first.",
                       {"project": ("string", "Project folder name (in the working folder) or full path", True),
                        "working_folder": ("string", "Working folder (full path)"),
                        "create": ("boolean", "Create the project if it doesn't exist"),
                        "description": ("string", "Description of a new project")}),
    "ds.publish": ("Publish data shortcuts from the active drawing (it must be saved) to the current project: the "
                   "named surfaces, alignments, profiles, pipe networks, corridors... or all.",
                   {"names": ("strings", "Object names to publish (default all)")}),
    "ds.create_reference": ("Bring a published data shortcut into the active drawing as a reference.",
                            {"name": ("string", "Published object name", True),
                             "type": ("string", "Surface, Alignment, Profile, PipeNetwork... when names repeat")}),
    "landxml.export": ("Write surfaces (TIN points and faces), alignments (lines, curves, spirals) with their profiles, "
                       "and/or COGO points to a LandXML 1.2 file for other software. Writes only the .xml file you name.",
                       {"path": ("string", "Full path of the .xml file to write", True),
                        "surfaces": ("strings", "Surface names"),
                        "alignments": ("strings", "Alignment names (their profiles are included)"),
                        "points": ("boolean", "Include all COGO points"),
                        "overwrite": ("boolean", "Replace the file if it exists")}),
}
