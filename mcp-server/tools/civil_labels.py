_LABEL = {"style": ("string", "Label style name (default: the drawing's first one)"),
          "layer": ("string", "Layer for the labels")}

TOOLS = {
    "labels.surface_spot": ("Spot elevation labels on a surface at the given points.",
                            {"surface": ("string", "Surface name or handle", True),
                             "points": ("points", "Where to place the labels", True),
                             "marker_style": ("string", "Marker style name"), **_LABEL}),
    "labels.surface_slope": ("A slope label on a surface: one-point at point, or two-point from point to point2.",
                             {"surface": ("string", "Surface name or handle", True),
                              "point": ("point", "Label point (start for two-point)", True),
                              "point2": ("point", "End point for a two-point slope label"), **_LABEL}),
    "labels.station_offset": ("Station and offset labels from an alignment at the given points.",
                              {"alignment": ("string", "Alignment name or handle", True),
                               "points": ("points", "Where to place the labels", True),
                               "marker_style": ("string", "Marker style name"), **_LABEL}),
    "labels.note": ("A Civil 3D note label at a point, optionally with your own text instead of the style's.",
                    {"point": ("point", "Where to place it", True), "text": ("string", "Text to show"),
                     "marker_style": ("string", "Marker style name"), **_LABEL}),
    "labels.segment": ("A general segment label (length, bearing...) on a line, arc or polyline, at a ratio along it.",
                       {"handle": ("string", "Line, arc or polyline handle", True),
                        "ratio": ("number", "Where along it, 0-1 (default 0.5)"), **_LABEL}),
}
