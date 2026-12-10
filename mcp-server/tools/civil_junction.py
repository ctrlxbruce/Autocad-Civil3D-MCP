TOOLS = {
    "road.kerb_return": ("Round a junction corner between two straight kerb lines with a kerb return: one radius, or a "
                         "three-centred return with radii [R1, R2, R3] (R1 and R3 the end arcs). Draws the return as a "
                         "polyline; trim: true shortens the kerb lines to the tangent points. Radii come from your standard.",
                         {"line1": ("string", "Handle of the first kerb line (line or two-point polyline)", True),
                          "line2": ("string", "Handle of the second kerb line", True),
                          "radius": ("number", "Radius of a simple return"),
                          "radii": ("numbers", "[R1, R2, R3] for a three-centred return"),
                          "end_angles": ("numbers", "Angles of the first and last arc in degrees (default a quarter of the turn each)"),
                          "trim": ("boolean", "Trim the kerb lines to the return"),
                          "layer": ("string", "Layer")}),
    "road.taper": ("Draw a taper (lane gain, flare): straight, or a reverse curve of two equal arcs tangent at both ends, "
                   "shifting sideways by offset over length.",
                   {"start": ("point", "Where the taper starts", True),
                    "length": ("number", "Taper length along the road", True),
                    "offset": ("number", "Sideways shift; positive = to the left of the direction", True),
                    "direction": ("number", "Road direction in degrees (0 = east)"),
                    "along": ("string", "Or: handle of a straight line giving the direction"),
                    "type": ("string", "straight (default) or reverse_curve"),
                    "layer": ("string", "Layer")}),
    "road.turn_check": ("Simplified turning check of a vehicle path (polyline = centre of the front axle): each arc's "
                        "radius against the vehicle's minimum, off-tracking R - sqrt(R^2 - wheelbase^2) and swept width. "
                        "Not a swept-path simulation (Vehicle Tracking / AutoTURN).",
                        {"path": ("string", "Polyline handle", True),
                         "min_radius": ("number", "Design vehicle's minimum turning radius", True),
                         "wheelbase": ("number", "Design vehicle's wheelbase", True),
                         "width": ("number", "Design vehicle's width", True)}),
}
