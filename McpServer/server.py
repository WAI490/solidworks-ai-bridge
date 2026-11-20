"""
SolidWorks MCP Server
---------------------
Exposes SolidWorks as tools for any MCP-compatible AI assistant
(Muse, Claude Desktop, Cursor, ...).

Flow:  AI  --MCP-->  this server  --HTTP localhost:8765-->  SolidWorks Add-in  -->  SolidWorks

Requirements: SolidWorks running with the "SolidWorks AI Bridge" add-in enabled.
Run:  python server.py
"""

import json
import os
import time
import urllib.request
import urllib.error

from mcp.server.fastmcp import FastMCP

# Actions that change the model. After each one we pause briefly:
# rapid-fire modelling calls can crash SolidWorks (a lesson documented
# by hjbaard/solidworks-mcp, MIT - see NOTICE.md in the project root).
WRITE_ACTIONS = {
    "create_box", "create_cylinder", "new_part", "new_assembly", "rebuild",
    # batch-1 ported tools (ported from hjbaard/solidworks-mcp, MIT)
    "add_disc", "add_cone", "add_extruded_profile_on_plane",
    "cut_profile_through_plane", "add_revolved_profile", "add_hole",
    "add_counterbore_hole", "add_fillet", "add_chamfer", "add_shell",
    "add_mirror", "add_linear_pattern", "add_circular_pattern", "add_plane",
    "set_material", "set_appearance", "delete_feature", "suppress_feature",
    "unsuppress_feature",
    # batch-2A ported tools (ported from hjbaard/solidworks-mcp, MIT)
    "activate_document", "add_sketch", "extrude_sketch", "cut_sketch",
    "add_extruded_profile", "cut_profile", "add_extruded_spline",
    "add_hole_on_face", "add_boss_on_face", "add_extruded_profile_on_face",
    "cut_profile_on_face", "cut_offset_pocket", "add_extruded_slot",
    "cut_slot",
    # batch-2B ported tools (ported from hjbaard/solidworks-mcp, MIT)
    "add_swept_pipe", "add_swept_profile", "add_lofted_solid",
    "loft_sketches", "add_rib", "add_full_round",
    # batch-2C ported tools (ported from hjbaard/solidworks-mcp, MIT)
    "add_hole_wizard", "add_thread", "add_text_on_face",
    # batch-2D ported tools (ported from hjbaard/solidworks-mcp, MIT)
    "set_dimension", "set_equation", "set_equations", "delete_equation",
    "combine_bodies", "split_body", "reorder_feature",
}
PACE_SECONDS = 0.25

BRIDGE_URL = "http://localhost:8765"

mcp = FastMCP("solidworks", host="127.0.0.1", port=8000)


def _get(path: str) -> dict:
    try:
        with urllib.request.urlopen(BRIDGE_URL + path, timeout=15) as r:
            return json.loads(r.read().decode("utf-8"))
    except urllib.error.URLError:
        return {
            "ok": False,
            "error": (
                "Cannot reach the SolidWorks AI Bridge at localhost:8765. "
                "Make sure SolidWorks is running and the 'SolidWorks AI Bridge' "
                "add-in is enabled (Tools > Add-ins)."
            ),
        }


def _command(action: str, params: dict | None = None) -> dict:
    body = json.dumps({"action": action, "params": params or {}}).encode("utf-8")
    req = urllib.request.Request(
        BRIDGE_URL + "/command",
        data=body,
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            result = json.loads(r.read().decode("utf-8"))
    except urllib.error.URLError:
        return {
            "ok": False,
            "error": (
                "Cannot reach the SolidWorks AI Bridge at localhost:8765. "
                "Make sure SolidWorks is running and the 'SolidWorks AI Bridge' "
                "add-in is enabled (Tools > Add-ins)."
            ),
        }
    if action in WRITE_ACTIONS:
        time.sleep(PACE_SECONDS)
    return result


def _check_overwrite(path: str, overwrite: bool) -> dict | None:
    """Overwrite protection: refuse to silently replace an existing file.
    (General idea seen in other SolidWorks MCP projects; implemented here.)"""
    if os.path.exists(path) and not overwrite:
        return {
            "ok": False,
            "error": (
                f"File already exists: {path}. "
                "Call again with overwrite=true if replacing it is intended."
            ),
        }
    return None


# ---------------- Tools the AI can call ----------------

@mcp.tool()
def solidworks_ping() -> dict:
    """Check that SolidWorks and the AI Bridge add-in are reachable."""
    return _get("/ping")


@mcp.tool()
def solidworks_get_info() -> dict:
    """Get info about the currently active SolidWorks document (title, path, type)."""
    return _command("get_info")


@mcp.tool()
def solidworks_new_part() -> dict:
    """Create a new empty Part document using the default SolidWorks template."""
    return _command("new_part")


@mcp.tool()
def solidworks_new_assembly() -> dict:
    """Create a new empty Assembly document using the default SolidWorks template."""
    return _command("new_assembly")


@mcp.tool()
def solidworks_create_box(length_mm: float, width_mm: float, height_mm: float) -> dict:
    """Create a rectangular box (block) in the active part.
    Creates a new part first if none is open.
    Args are in millimetres: length (X), width (Y), height = extrude depth (Z)."""
    return _command("create_box", {"length": length_mm, "width": width_mm, "height": height_mm})


@mcp.tool()
def solidworks_create_cylinder(radius_mm: float, height_mm: float) -> dict:
    """Create a cylinder in the active part.
    Creates a new part first if none is open. Args are in millimetres."""
    return _command("create_cylinder", {"radius": radius_mm, "height": height_mm})


@mcp.tool()
def solidworks_list_features() -> dict:
    """List all features in the active document's feature tree, in order."""
    return _command("list_features")


@mcp.tool()
def solidworks_save_as(path: str, overwrite: bool = False) -> dict:
    """Save the active document to a full file path, e.g. C:\\Parts\\bracket.SLDPRT.
    Refuses to overwrite an existing file unless overwrite=true."""
    blocked = _check_overwrite(path, overwrite)
    if blocked:
        return blocked
    return _command("save_as", {"path": path})


@mcp.tool()
def solidworks_export_file(path: str, overwrite: bool = False) -> dict:
    """Export the active document to a file; the extension decides the format,
    e.g. C:\\Parts\\bracket.STEP, .STL, .IGES, .DXF. Refuses to overwrite an
    existing file unless overwrite=true."""
    blocked = _check_overwrite(path, overwrite)
    if blocked:
        return blocked
    return _command("export_file", {"path": path})


@mcp.tool()
def solidworks_get_mass_properties() -> dict:
    """Measured volume (mm3), mass (g), centre of mass and bounding box of the
    active part. Use this to verify a model against the requested dimensions."""
    return _command("get_mass_properties")


@mcp.tool()
def solidworks_save_screenshot(path: str, overwrite: bool = False) -> dict:
    """Save a BMP screenshot of the active document (isometric view) to a full
    path, e.g. C:\\Parts\\preview.bmp, so the result can be looked at."""
    blocked = _check_overwrite(path, overwrite)
    if blocked:
        return blocked
    return _command("save_screenshot", {"path": path})


@mcp.tool()
def solidworks_selftest() -> dict:
    """Health check: builds a 10x10x10 mm cube in a throwaway part, verifies its
    measured volume is 1000 mm3 (within 1%), closes it unsaved, and reports the
    SolidWorks version. Run this first on an untested SolidWorks version."""
    return _command("selftest")


@mcp.tool()
def solidworks_open_file(path: str) -> dict:
    """Open an existing SolidWorks file (.SLDPRT / .SLDASM / .SLDDRW) by full path."""
    return _command("open", {"path": path})


@mcp.tool()
def solidworks_rebuild() -> dict:
    """Force-rebuild the active document."""
    return _command("rebuild")


@mcp.tool()
def solidworks_close_active() -> dict:
    """Close the active document (does not save)."""
    return _command("close_active")


# ---------------- Batch-1 tools ported from hjbaard/solidworks-mcp (MIT) ----------------
# Same names and semantics as the originals where practical, re-implemented
# in the C# add-in. Frame: parts are centred on the origin in X/Y and grow
# towards +Z; holes are drilled on the +Z (top) face at global (x, y).

@mcp.tool()
def solidworks_add_disc(radius_mm: float, thickness_mm: float) -> dict:
    """Create a disc (short cylinder) in the active part. Args in millimetres."""
    return _command("add_disc", {"radius": radius_mm, "thickness": thickness_mm})


@mcp.tool()
def solidworks_add_cone(bottom_radius_mm: float, height_mm: float, top_radius_mm: float = 0.0) -> dict:
    """Create a cone (top_radius 0) or frustum by revolving a profile. Millimetres."""
    return _command("add_cone", {"bottom_radius": bottom_radius_mm,
                                 "top_radius": top_radius_mm, "height": height_mm})


@mcp.tool()
def solidworks_add_extruded_profile_on_plane(points_mm: list, depth_mm: float,
                                             plane: str = "front", reverse: bool = False) -> dict:
    """Extrude a closed polygon profile on a datum plane ('front', 'top' or
    'right'). points_mm is a list of [x, y] pairs in mm; the polygon is
    auto-closed. Unlocks arbitrary prismatic shapes (brackets, polygons...)."""
    return _command("add_extruded_profile_on_plane",
                    {"points": points_mm, "depth": depth_mm, "plane": plane, "reverse": reverse})


@mcp.tool()
def solidworks_cut_profile_through_plane(points_mm: list, plane: str = "front",
                                         reverse: bool = False) -> dict:
    """Cut a closed polygon profile through the whole part, sketched on a datum
    plane ('front', 'top' or 'right'). points_mm: list of [x, y] pairs in mm."""
    return _command("cut_profile_through_plane",
                    {"points": points_mm, "plane": plane, "reverse": reverse})


@mcp.tool()
def solidworks_add_revolved_profile(points_mm: list, angle_deg: float = 360.0,
                                    axis: str = "y") -> dict:
    """Revolve a closed polygon profile around an axis. Points are [x, y] in
    mm; with axis 'y' (default) x is the radial distance (>= 0) and y the
    height along the axis; with axis 'x' they swap."""
    return _command("add_revolved_profile",
                    {"points": points_mm, "angle": angle_deg, "axis": axis})


@mcp.tool()
def solidworks_add_hole(diameter_mm: float, x_mm: float, y_mm: float,
                        depth_mm: float | None = None) -> dict:
    """Drill a hole on the top (+Z) face at global (x, y) in mm. Through-all
    unless depth_mm is given."""
    params = {"diameter": diameter_mm, "x": x_mm, "y": y_mm}
    if depth_mm is not None:
        params["depth"] = depth_mm
    return _command("add_hole", params)


@mcp.tool()
def solidworks_add_counterbore_hole(clearance_diameter_mm: float, cbore_diameter_mm: float,
                                    cbore_depth_mm: float, x_mm: float, y_mm: float) -> dict:
    """Counterbore hole on the top (+Z) face at (x, y): a flat-bottomed pocket
    of cbore_diameter x cbore_depth, then the clearance hole through. Millimetres."""
    return _command("add_counterbore_hole",
                    {"clearance_diameter": clearance_diameter_mm,
                     "cbore_diameter": cbore_diameter_mm,
                     "cbore_depth": cbore_depth_mm, "x": x_mm, "y": y_mm})


@mcp.tool()
def solidworks_add_fillet(radius_mm: float, edges: str = "all") -> dict:
    """Round edges of the part. edges: 'all', 'x'/'y'/'z' (straight edges
    parallel to that axis; 'z' = vertical edges), 'top'/'bottom' (straight
    edges at the highest/lowest Z), or indices like '2,5' from list_edges."""
    return _command("add_fillet", {"radius": radius_mm, "edges": edges})


@mcp.tool()
def solidworks_add_chamfer(distance_mm: float, edges: str = "all", angle_deg: float = 45.0) -> dict:
    """Chamfer edges (distance back along the face, at angle_deg). Edge
    selectors are the same as add_fillet."""
    return _command("add_chamfer", {"distance": distance_mm, "edges": edges, "angle": angle_deg})


@mcp.tool()
def solidworks_add_shell(thickness_mm: float, open_face: str = "+z") -> dict:
    """Hollow the part to a uniform wall thickness, opening the given face
    ('+z', '-z', '+x', '-x', '+y' or '-y')."""
    return _command("add_shell", {"thickness": thickness_mm, "open_face": open_face})


@mcp.tool()
def solidworks_add_mirror(plane: str = "front", offset_mm: float = 0.0,
                          features: list | None = None) -> dict:
    """Mirror the whole body (features omitted) or named features about a
    datum plane ('front', 'top', 'right' or an existing plane name), moved
    offset_mm along its normal."""
    params = {"plane": plane, "offset": offset_mm}
    if features:
        params["features"] = features
    return _command("add_mirror", params)


@mcp.tool()
def solidworks_add_linear_pattern(count: int, spacing_mm: float, direction: str = "+x",
                                  feature_name: str | None = None) -> dict:
    """Repeat a feature count times, spacing_mm apart, along '+x'/'-x'/'+y'/
    '-y'/'+z'/'-z'. feature_name defaults to the most recent feature."""
    params = {"count": count, "spacing": spacing_mm, "direction": direction}
    if feature_name:
        params["feature_name"] = feature_name
    return _command("add_linear_pattern", params)


@mcp.tool()
def solidworks_add_circular_pattern(count: int, center_x_mm: float, center_y_mm: float,
                                    feature_name: str | None = None) -> dict:
    """Repeat a feature count times evenly around 360 deg. The axis is the
    cylindrical face nearest (center_x_mm, center_y_mm) - e.g. a centre hole
    drilled there first. Bolt circles: centre hole + one bolt hole, then this."""
    params = {"count": count, "center_x": center_x_mm, "center_y": center_y_mm}
    if feature_name:
        params["feature_name"] = feature_name
    return _command("add_circular_pattern", params)


@mcp.tool()
def solidworks_add_plane(offset_mm: float, base: str = "front", name: str | None = None) -> dict:
    """Create a datum plane parallel to a base plane ('front', 'top', 'right')
    at the given offset in mm."""
    params = {"offset": offset_mm, "base": base}
    if name:
        params["name"] = name
    return _command("add_plane", params)


@mcp.tool()
def solidworks_set_material(name: str, database: str = "") -> dict:
    """Set the part material by name from a SolidWorks material database,
    e.g. 'AISI 304' or '1060 Alloy'. database is optional (default library)."""
    return _command("set_material", {"name": name, "database": database})


@mcp.tool()
def solidworks_set_appearance(color_hex: str | None = None, red: float | None = None,
                              green: float | None = None, blue: float | None = None,
                              transparency: float = 0.0) -> dict:
    """Set the document appearance: a '#RRGGBB' hex colour, or red/green/blue
    in 0..1, plus optional transparency 0..1."""
    params = {"transparency": transparency}
    if color_hex:
        params["color"] = color_hex
    if red is not None:
        params["red"] = red
    if green is not None:
        params["green"] = green
    if blue is not None:
        params["blue"] = blue
    return _command("set_appearance", params)


@mcp.tool()
def solidworks_list_bodies() -> dict:
    """List the solid bodies in the active part with face/edge counts."""
    return _command("list_bodies")


@mcp.tool()
def solidworks_list_faces() -> dict:
    """List faces of the first solid body: index, type, area, centre, and for
    planes the normal / for cylinders the radius and axis."""
    return _command("list_faces")


@mcp.tool()
def solidworks_list_edges() -> dict:
    """List edges of the first solid body: index, type, length, endpoints, and
    direction (lines) or radius/centre (circles). Indices feed add_fillet's
    edge selector."""
    return _command("list_edges")


@mcp.tool()
def solidworks_get_bounding_box() -> dict:
    """Bounding box of the active part: min/max corners and size, in mm."""
    return _command("get_bounding_box")


@mcp.tool()
def solidworks_measure_distance(point1_mm: list, point2_mm: list) -> dict:
    """Distance between two [x, y, z] points in mm, with the delta vector."""
    return _command("measure_distance", {"point1": point1_mm, "point2": point2_mm})


@mcp.tool()
def solidworks_delete_feature(name: str) -> dict:
    """Delete a feature (and its absorbed sketch) by name."""
    return _command("delete_feature", {"name": name})


@mcp.tool()
def solidworks_suppress_feature(name: str) -> dict:
    """Suppress a feature by name in the current configuration."""
    return _command("suppress_feature", {"name": name})


@mcp.tool()
def solidworks_unsuppress_feature(name: str) -> dict:
    """Unsuppress a feature by name in the current configuration."""
    return _command("unsuppress_feature", {"name": name})


# ---------------- Batch-2A tools (ported from hjbaard/solidworks-mcp, MIT) ----------------

@mcp.tool()
def solidworks_list_documents() -> dict:
    """List the documents open in SolidWorks: title, path, type, unsaved
    changes, and which one is active."""
    return _command("list_documents")


@mcp.tool()
def solidworks_activate_document(title: str) -> dict:
    """Make an open document the active one, by its title (list_documents)."""
    return _command("activate_document", {"title": title})


@mcp.tool()
def solidworks_add_sketch(start_mm: list, segments: list, plane: str = "front",
                          name: str | None = None) -> dict:
    """Draw a chain of segments as a new sketch on a datum plane and return
    its name for extrude_sketch / cut_sketch. Starts at start_mm [x, y]; each
    segment runs on from the last: {"line": [x, y]}, {"arc": [x, y],
    "through": [x, y]}, {"arc": [x, y], "center": [x, y]}, {"arc"/"line":
    [x, y], "tangent": true}, or {"spline": [[x, y], ...]}. Ending on the
    start point closes the chain. Drawn at the exact coordinates but NOT
    dimensioned (fully_defined=false)."""
    params = {"start": start_mm, "segments": segments, "plane": plane}
    if name:
        params["name"] = name
    return _command("add_sketch", params)


@mcp.tool()
def solidworks_read_sketch(name: str) -> dict:
    """Read a sketch of the active part back in model coordinates (mm): its
    lines, arcs, circles and splines, its dimensions, and whether it is
    fully defined."""
    return _command("read_sketch", {"name": name})


@mcp.tool()
def solidworks_extrude_sketch(name: str, depth_mm: float | None = None,
                              reverse: bool = False, up_to: str | None = None) -> dict:
    """Extrude an existing sketch of the active part by name: depth_mm along
    its normal (reverse=True the other way), or up_to='next' to end on the
    next face of the part."""
    params = {"name": name, "reverse": reverse}
    if depth_mm is not None:
        params["depth"] = depth_mm
    if up_to:
        params["up_to"] = up_to
    return _command("extrude_sketch", params)


@mcp.tool()
def solidworks_cut_sketch(name: str, depth_mm: float | None = None,
                          reverse: bool = False) -> dict:
    """Cut an existing sketch of the active part by name into the body:
    depth_mm deep, or through all when depth_mm is None."""
    params = {"name": name, "reverse": reverse}
    if depth_mm is not None:
        params["depth"] = depth_mm
    return _command("cut_sketch", params)


@mcp.tool()
def solidworks_add_extruded_profile(points_mm: list, depth_mm: float,
                                    rotate_deg: float = 0.0, about_mm: list | None = None,
                                    draft_deg: float = 0.0, merge: bool = True,
                                    corner_radii_mm=None, name: str | None = None) -> dict:
    """Extrude a closed polygon profile on the Front Plane. Points are
    [x, y] in mm, auto-closed. rotate_deg turns the profile about about_mm
    first; draft_deg tapers the walls; merge=False keeps a separate body;
    corner_radii_mm rounds corners (one radius, or one per vertex; convex
    corners only)."""
    params = {"points": points_mm, "depth": depth_mm, "rotate": rotate_deg,
              "draft": draft_deg, "merge": merge}
    if about_mm:
        params["about"] = about_mm
    if corner_radii_mm is not None:
        params["corner_radii"] = corner_radii_mm
    if name:
        params["name"] = name
    return _command("add_extruded_profile", params)


@mcp.tool()
def solidworks_cut_profile(points_mm: list, depth_mm: float | None = None,
                           rotate_deg: float = 0.0, about_mm: list | None = None,
                           corner_radii_mm=None, name: str | None = None) -> dict:
    """Cut a polygonal pocket from the +Z (top) face: blind by depth_mm, or
    through all when depth_mm is None. Points are global [x, y] in mm;
    rotate_deg and corner_radii_mm work as in add_extruded_profile."""
    params = {"points": points_mm, "rotate": rotate_deg}
    if depth_mm is not None:
        params["depth"] = depth_mm
    if about_mm:
        params["about"] = about_mm
    if corner_radii_mm is not None:
        params["corner_radii"] = corner_radii_mm
    if name:
        params["name"] = name
    return _command("cut_profile", params)


@mcp.tool()
def solidworks_add_extruded_spline(points_mm: list, depth_mm: float,
                                   name: str | None = None) -> dict:
    """Extrude a smooth CLOSED spline through the given [x, y] points on the
    Front Plane (organic shapes: cams, free-form bosses). The measured
    volume is the truth - a spline's area is not analytic."""
    params = {"points": points_mm, "depth": depth_mm}
    if name:
        params["name"] = name
    return _command("add_extruded_spline", params)


@mcp.tool()
def solidworks_add_hole_on_face(diameter_mm: float, x_mm: float, y_mm: float, z_mm: float,
                                face: str = "+z", depth_mm: float | None = None,
                                name: str | None = None) -> dict:
    """Drill a hole on any planar face, centred at the 3D point (x, y, z)
    which must lie on that face. face is a direction '+x'/'-x'/'+y'/'-y'/
    '+z'/'-z' (add ':inner' for the cavity-side face); the face through the
    point is used, so a pocket floor or step works. Through all, or blind
    by depth_mm."""
    params = {"diameter": diameter_mm, "face": face,
              "x": x_mm, "y": y_mm, "z": z_mm}
    if depth_mm is not None:
        params["depth"] = depth_mm
    if name:
        params["name"] = name
    return _command("add_hole_on_face", params)


@mcp.tool()
def solidworks_add_boss_on_face(diameter_mm: float, x_mm: float, y_mm: float, z_mm: float,
                                height_mm: float, face: str = "+z",
                                name: str | None = None) -> dict:
    """Grow a round boss (standoff, peg) height_mm out of any planar face,
    centred at the 3D point (x, y, z) on that face. Face selection as in
    add_hole_on_face."""
    params = {"diameter": diameter_mm, "face": face, "x": x_mm, "y": y_mm,
              "z": z_mm, "height": height_mm}
    if name:
        params["name"] = name
    return _command("add_boss_on_face", params)


@mcp.tool()
def solidworks_add_extruded_profile_on_face(points_mm: list, depth_mm: float,
                                            face: str = "+z", corner_radii_mm=None,
                                            name: str | None = None) -> dict:
    """Grow a polygon boss depth_mm out of any planar face. Points are 3D
    [x, y, z] vertices lying on the face; corner_radii_mm as in
    add_extruded_profile."""
    params = {"points": points_mm, "face": face, "depth": depth_mm}
    if corner_radii_mm is not None:
        params["corner_radii"] = corner_radii_mm
    if name:
        params["name"] = name
    return _command("add_extruded_profile_on_face", params)


@mcp.tool()
def solidworks_cut_profile_on_face(points_mm: list, face: str = "+z",
                                   depth_mm: float | None = None, corner_radii_mm=None,
                                   name: str | None = None) -> dict:
    """Cut a polygon pocket on any planar face: blind by depth_mm, or
    through all when depth_mm is None. Points are 3D [x, y, z] vertices
    lying on the face."""
    params = {"points": points_mm, "face": face}
    if depth_mm is not None:
        params["depth"] = depth_mm
    if corner_radii_mm is not None:
        params["corner_radii"] = corner_radii_mm
    if name:
        params["name"] = name
    return _command("cut_profile_on_face", params)


@mcp.tool()
def solidworks_cut_offset_pocket(x_mm: float, y_mm: float, z_mm: float, rim_mm: float,
                                 face: str = "+z", depth_mm: float | None = None,
                                 name: str | None = None) -> dict:
    """Pocket a planar face leaving a rim of rim_mm along its outline (the
    outline is offset inwards, curves included; holes in the face stay
    holes). The face is the one facing `face` through (x, y, z). Blind by
    depth_mm, or through all when None."""
    params = {"face": face, "x": x_mm, "y": y_mm, "z": z_mm, "rim": rim_mm}
    if depth_mm is not None:
        params["depth"] = depth_mm
    if name:
        params["name"] = name
    return _command("cut_offset_pocket", params)


@mcp.tool()
def solidworks_add_extruded_slot(start_mm: list, end_mm: list, width_mm: float,
                                 depth_mm: float, name: str | None = None) -> dict:
    """Extrude a slot (stadium) on the Front Plane: half circles of diameter
    width_mm centred on start_mm and end_mm ([x, y] in mm), joined by
    straight sides. For rounded tabs, lugs and links."""
    params = {"start": start_mm, "end": end_mm, "width": width_mm, "depth": depth_mm}
    if name:
        params["name"] = name
    return _command("add_extruded_slot", params)


@mcp.tool()
def solidworks_cut_slot(length_mm: float, width_mm: float, x_mm: float, y_mm: float,
                        angle_deg: float = 0.0, depth_mm: float | None = None,
                        name: str | None = None) -> dict:
    """Cut a straight slotted hole (obround) on the +Z face, centred at
    global (x_mm, y_mm): length_mm is centre-to-centre of the end arcs,
    angle_deg rotates it in the face plane. Blind by depth_mm, or through
    all when None."""
    params = {"length": length_mm, "width": width_mm, "x": x_mm, "y": y_mm,
              "angle": angle_deg}
    if depth_mm is not None:
        params["depth"] = depth_mm
    if name:
        params["name"] = name
    return _command("cut_slot", params)


# ---------------- Batch-2B tools (ported from hjbaard/solidworks-mcp, MIT) ----------------

@mcp.tool()
def solidworks_add_swept_pipe(path_mm: list, diameter_mm: float,
                              bend_radius_mm: float = 0.0, smooth: bool = False,
                              name: str | None = None) -> dict:
    """Sweep a round pipe/tube/rod along a 2D path on the Front Plane.
    path_mm is the centreline [[x, y], ...] in mm; interior corners need
    bend_radius_mm (the elbow radius); smooth=True runs a spline through
    the points instead. Volume = pi*(d/2)^2 * path length."""
    params = {"path": path_mm, "diameter": diameter_mm,
              "bend_radius": bend_radius_mm, "smooth": smooth}
    if name:
        params["name"] = name
    return _command("add_swept_pipe", params)


@mcp.tool()
def solidworks_add_swept_profile(profile_mm: list, path_mm: list,
                                 bend_radius_mm: float = 0.0, corner_radii_mm=None,
                                 name: str | None = None) -> dict:
    """Sweep a closed cross-section profile along a 2D path. profile_mm is
    [[u, v], ...] in mm, drawn on the Right plane (u along world -Z, v
    along world +Y), centred near the origin. path_mm [[x, y], ...] on the
    Front Plane MUST start at the origin (0, 0) heading +X.
    bend_radius_mm rounds path corners; corner_radii_mm rounds profile
    corners."""
    params = {"profile": profile_mm, "path": path_mm, "bend_radius": bend_radius_mm}
    if corner_radii_mm is not None:
        params["corner_radii"] = corner_radii_mm
    if name:
        params["name"] = name
    return _command("add_swept_profile", params)


@mcp.tool()
def solidworks_add_lofted_solid(profiles: list, heights_mm: list,
                                name: str | None = None) -> dict:
    """Loft (blend) 2+ closed profiles stacked along +Z. Each profile is
    either {"points": [[x, y], ...]} (a polygon) or {"center": [x, y],
    "diameter": d} (a circle), in Front-plane coordinates. heights_mm are
    the +Z offsets: same length as profiles, strictly increasing, first
    one 0. Give polygons in a consistent vertex order/orientation to
    avoid a twisted blend."""
    params = {"profiles": profiles, "heights": heights_mm}
    if name:
        params["name"] = name
    return _command("add_lofted_solid", params)


@mcp.tool()
def solidworks_loft_sketches(sketches: list, name: str | None = None) -> dict:
    """Loft through 2+ existing closed sketches of the part, by name, in
    order (on any planes, so a loft can run in any direction). Each sketch
    is picked at its first segment's start: start the sketches at
    matching corners to keep the loft from twisting."""
    params = {"sketches": sketches}
    if name:
        params["name"] = name
    return _command("loft_sketches", params)


@mcp.tool()
def solidworks_add_rib(start_mm: list, end_mm: list, toward_mm: list,
                       thickness_mm: float, z_mm: float = 0.0,
                       name: str | None = None) -> dict:
    """Add a straight rib (gusset) in a plane parallel to the Front plane
    at z_mm. The rib's free edge runs start_mm -> end_mm ([x, y],
    Front-plane coordinates); it grows toward toward_mm (any point on
    the side to fill, e.g. an L-bracket's inner corner) until it meets
    the part, thickness_mm thick and centred on the plane. A triangular
    gusset with legs a and b adds a*b/2 * thickness."""
    params = {"start": start_mm, "end": end_mm, "toward": toward_mm,
              "thickness": thickness_mm, "z": z_mm}
    if name:
        params["name"] = name
    return _command("add_rib", params)


@mcp.tool()
def solidworks_add_full_round(x_mm: float, y_mm: float, z_mm: float,
                              face: str = "+z", name: str | None = None) -> dict:
    """Round a face off completely: a fillet tangent to the planar face
    facing `face` through (x, y, z) and to the two opposite flat side
    faces along it that lie closest together (e.g. the top of a rib).
    Its radius is half their distance apart (returned as width_mm);
    there is no radius parameter."""
    params = {"face": face, "x": x_mm, "y": y_mm, "z": z_mm}
    if name:
        params["name"] = name
    return _command("add_full_round", params)



@mcp.tool()
def solidworks_add_hole_wizard(kind: str, size: str, x_mm: float, y_mm: float,
                               z_mm: float, face: str = "+z",
                               depth_mm: float | None = None, fit: str = "normal",
                               thread: str = "cosmetic",
                               name: str | None = None) -> dict:
    """An ISO hole from SolidWorks' Hole Wizard, sized by its standard
    tables. kind: clearance (ISO 273), counterbore (socket head cap screw,
    ISO 4762), countersink (socket countersunk, ISO 10642) or tapped.
    size is ISO metric like 'M6' (tapped may add pitch: 'M6x1'). Centred
    at (x_mm, y_mm, z_mm) on the face named by `face`; through all, or
    blind by depth_mm. fit: close/normal/loose. thread (tapped only):
    cosmetic (default) or modeled (a real cut thread). The result's
    'hole' gives the standard's actual sizes."""
    params = {"kind": kind, "size": size, "face": face, "x": x_mm, "y": y_mm,
              "z": z_mm, "fit": fit, "thread": thread}
    if depth_mm is not None:
        params["depth"] = depth_mm
    if name:
        params["name"] = name
    return _command("add_hole_wizard", params)


@mcp.tool()
def solidworks_add_thread(size: str, x_mm: float, y_mm: float, z_mm: float,
                          length_mm: float, internal: bool = False,
                          left_handed: bool = False,
                          name: str | None = None) -> dict:
    """Cut a real (printable) ISO metric thread with SolidWorks' Thread
    feature. size like 'M10x1.5'. (x_mm, y_mm, z_mm) is the centre of the
    circular edge where the thread starts: a rod's end (external; the rod
    must have the nominal diameter) or a hole's mouth (internal; the hole
    must have the ISO basic minor diameter D - 1.0825*P). The thread runs
    length_mm into the material, right-handed unless left_handed."""
    params = {"size": size, "x": x_mm, "y": y_mm, "z": z_mm,
              "length": length_mm, "internal": internal,
              "left_handed": left_handed}
    if name:
        params["name"] = name
    return _command("add_thread", params)


@mcp.tool()
def solidworks_add_text_on_face(text: str, x_mm: float, y_mm: float,
                                z_mm: float, height_mm: float, depth_mm: float,
                                face: str = "+z", emboss: bool = False,
                                font: str | None = None,
                                name: str | None = None) -> dict:
    """Engrave text into a planar face, or emboss it (emboss=True).
    (x_mm, y_mm, z_mm) is the text's lower-left corner on the face named
    by `face`; height_mm is the character height, depth_mm how deep the
    letters go or how high they stand. The result gives text_area_mm2 =
    volume change / depth."""
    params = {"text": text, "face": face, "x": x_mm, "y": y_mm, "z": z_mm,
              "height": height_mm, "depth": depth_mm, "emboss": emboss}
    if font:
        params["font"] = font
    if name:
        params["name"] = name
    return _command("add_text_on_face", params)


@mcp.tool()
def solidworks_list_dimensions(contains: str | None = None) -> dict:
    """List every dimension in the part, feature by feature, in the
    'D1@Feature' form set_dimension takes. Values are mm (angles in
    degrees); driving=False marks a reference (driven) dimension, which
    cannot be set. `contains` keeps only names/features holding that text."""
    params = {}
    if contains:
        params["contains"] = contains
    return _command("list_dimensions", params)


@mcp.tool()
def solidworks_set_dimension(name: str, value_mm: float) -> dict:
    """Set a named driving dimension (e.g. 'D1@Boss-Extrude1'), rebuild
    and remeasure. value_mm is in degrees for an angle dimension. A value
    SolidWorks refuses is rolled back and the result says why."""
    return _command("set_dimension", {"name": name, "value_mm": value_mm})


@mcp.tool()
def solidworks_list_equations() -> dict:
    """List the part's equations and global variables in order: index,
    equation text, the name it sets, its evaluated value, whether it is a
    global variable, and whether it is broken."""
    return _command("list_equations", {})


@mcp.tool()
def solidworks_set_equation(equation: str) -> dict:
    """Add one equation, or replace the one that sets the same name, then
    rebuild and remeasure. A SolidWorks equation string with the set name
    in double quotes, e.g. '"D1@Boss-Extrude1" = 25' or '"L" = 85'."""
    return _command("set_equation", {"equation": equation})


@mcp.tool()
def solidworks_set_equations(equations: list) -> dict:
    """Add or replace several equations at once, then rebuild once. Each
    is a SolidWorks equation string ('"name" = expression'). If any one
    is refused, the whole list is undone."""
    return _command("set_equations", {"equations": equations})


@mcp.tool()
def solidworks_delete_equation(equation: str) -> dict:
    """Delete an equation by the name it sets (e.g. 'L' or
    'D1@Boss-Extrude1') or by its list_equations index, then rebuild
    and remeasure."""
    return _command("delete_equation", {"equation": equation})


@mcp.tool()
def solidworks_combine_bodies(operation: str, main: str,
                              tools: list | None = None,
                              name: str | None = None) -> dict:
    """Combine the part's solid bodies (names from list_bodies):
    operation 'add' joins the tool bodies into the main body, 'subtract'
    cuts them out of it, 'common' keeps only the overlap. tools defaults
    to every body except main."""
    params = {"operation": operation, "main": main}
    if tools:
        params["tools"] = tools
    if name:
        params["name"] = name
    return _command("combine_bodies", params)


@mcp.tool()
def solidworks_split_body(plane: str, name: str | None = None) -> dict:
    """Split the part's body into two bodies along a plane: 'front',
    'top', 'right', or the name of a plane made by add_plane. Both
    pieces stay in the part; the result lists the body names."""
    params = {"plane": plane}
    if name:
        params["name"] = name
    return _command("split_body", params)


@mcp.tool()
def solidworks_reorder_feature(name: str, before: str) -> dict:
    """Move a history feature (with its sketch) to just before another
    feature in the tree, then rebuild and remeasure. Refused - with the
    part left as it was - when the feature is built on something at or
    after that place."""
    return _command("reorder_feature", {"name": name, "before": before})


if __name__ == "__main__":
    import sys

    if "--http" in sys.argv:
        # Link mode: the server stays up and gives a CONNECTION LINK that
        # remote-MCP clients can paste, instead of being launched by a client.
        #   Local link:  http://localhost:8000/mcp
        #   Public link: run cloudflared (see start_public_link.bat) and use
        #                https://<random>.trycloudflare.com/mcp
        print("SolidWorks MCP server (HTTP mode)")
        print("Connection link: http://localhost:8000/mcp")
        mcp.run(transport="streamable-http")
    else:
        mcp.run()  # stdio transport - the standard way AI clients launch MCP servers
