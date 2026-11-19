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
