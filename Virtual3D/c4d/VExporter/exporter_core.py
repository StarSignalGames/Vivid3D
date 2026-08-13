"""
exporter_core.py  –  Virtual3D Scene Exporter (Cinema 4D)

Produces byte-for-byte identical .v3d files to the Blender addon
io_export_virtual3d.py.  Binary layout (V3D1 version 2):

  Header        magic[4] "V3D1" | version u32 | tex_count u32 |
                mat_count u32   | mesh_count u32 | node_count u32

  Texture[]     path_len u16 | path utf-8

  Material[]    name_len u16 | name utf-8 |
                base_color f32[4] | metallic f32 | roughness f32 |
                color_tex i32 | normal_tex i32 |
                roughness_tex i32 | metallic_tex i32

  Mesh[]        name_len u16 | name utf-8 | material_index u32 |
                vert_count u32 | index_count u32 |
                positions  f32[vert_count*3]  (object-local, engine coords)
                normals    f32[vert_count*3]
                uvs        f32[vert_count*2]  (V flipped)
                indices    u32[index_count]

  Node[]        type u8 | name_len u16 | name utf-8 | parent i32 |
                position f32[3] | rotation f32[3] (Euler deg XYZ) |
                scale    f32[3]
                payload varies by type

Coordinate system (matches Blender addon _BASIS matrix):
  C4D   : X right, Y up, +Z toward viewer  (left-handed)
  Engine: X right, Y up, -Z toward viewer  (right-handed / OpenGL)
  Convert: negate Z component on positions and normals.
"""

import os
import struct
import math
import c4d

# ---------------------------------------------------------------------------
# Log helper (writes to debug_loader.log next to this file)
# ---------------------------------------------------------------------------
_log_path = os.path.join(os.path.dirname(__file__), "debug_loader.log")

def _log(msg):
    try:
        with open(_log_path, "a") as f:
            f.write(msg + "\n")
    except Exception:
        pass

# ---------------------------------------------------------------------------
# Constants
# ---------------------------------------------------------------------------
V3D_MAGIC   = b"V3D1"
V3D_VERSION = 2

NODE_EMPTY  = 0
NODE_MESH   = 1
NODE_LIGHT  = 2
NODE_CAMERA = 3

LIGHT_POINT       = 0
LIGHT_DIRECTIONAL = 1
LIGHT_SPOT        = 2

# ---------------------------------------------------------------------------
# Unit scale: C4D uses centimetres by default, Virtual3D uses metres (like
# Blender). Multiply every position value by 0.01 to match engine scale.
# Change this if your C4D project is set to a different working unit.
# ---------------------------------------------------------------------------
UNIT_SCALE = 0.01


# ---------------------------------------------------------------------------
# Binary helpers
# ---------------------------------------------------------------------------
def _write_string(f, text):
    data = text.encode("utf-8")
    f.write(struct.pack("<H", len(data)))
    f.write(data)


def _write_vec3(f, v):
    f.write(struct.pack("<3f", float(v[0]), float(v[1]), float(v[2])))


# ---------------------------------------------------------------------------
# Coordinate conversion  C4D → engine (negate Z)
# ---------------------------------------------------------------------------
def _to_engine_pos(v):
    s = UNIT_SCALE
    return (float(v.x) * s, float(v.y) * s, float(-v.z) * s)


def _normalize3(x, y, z):
    length = math.sqrt(x*x + y*y + z*z)
    if length < 1e-8:
        return (0.0, 1.0, 0.0)
    return (x / length, y / length, z / length)


def _to_engine_normal(v):
    return _normalize3(float(v.x), float(v.y), float(-v.z))


def _face_normal_engine(a, b, c):
    """Compute a flat face normal from three c4d.Vector points, in engine coords."""
    ab = b - a
    ac = c - a
    nx = ab.y * ac.z - ab.z * ac.y
    ny = ab.z * ac.x - ab.x * ac.z
    nz = ab.x * ac.y - ab.y * ac.x
    # Negate Z for engine coord conversion
    return _normalize3(nx, ny, -nz)


# ---------------------------------------------------------------------------
# Transform decomposition  C4D local matrix → engine TRS
# ---------------------------------------------------------------------------
def _decompose_transform(ml):
    """
    Decompose a c4d.Matrix (local) into engine-space TRS tuples.
    Returns (position, rotation_euler_degrees_xyz, scale).
    """
    pos = ml.off

    ax = ml.v1
    ay = ml.v2
    az = ml.v3

    sx = ax.GetLength()
    sy = ay.GetLength()
    sz = az.GetLength()

    # Convert using C4D HPB helper then remap to engine handedness
    hpb = c4d.utils.MatrixToHPB(ml, c4d.ROTATIONORDER_HPB)
    h = float(hpb.x)  # heading  (Y axis)
    p = float(hpb.y)  # pitch    (X axis)
    b = float(hpb.z)  # bank     (Z axis)

    # Negate H and B to convert left-handed → right-handed
    engine_rot = (math.degrees(p), -math.degrees(h), -math.degrees(b))
    engine_pos = _to_engine_pos(pos)
    engine_scale = (float(sx), float(sy), float(sz))

    return engine_pos, engine_rot, engine_scale


# ---------------------------------------------------------------------------
# Default material
# ---------------------------------------------------------------------------
def _default_material():
    return {
        "name":          "Default",
        "base_color":    (1.0, 1.0, 1.0, 1.0),
        "metallic":      0.0,
        "roughness":     0.5,
        "color_tex":     -1,
        "normal_tex":    -1,
        "roughness_tex": -1,
        "metallic_tex":  -1,
    }


# ---------------------------------------------------------------------------
# Material extraction
# ---------------------------------------------------------------------------
def _extract_c4d_material(mat):
    name = mat.GetName() if mat else "Default"
    base_color = (1.0, 1.0, 1.0, 1.0)
    metallic   = 0.0
    roughness  = 0.5

    try:
        if mat and mat.CheckType(c4d.Mmaterial):
            color = mat[c4d.MATERIAL_COLOR_COLOR]
            brightness = float(mat[c4d.MATERIAL_COLOR_BRIGHTNESS])
            base_color = (
                float(color.x) * brightness,
                float(color.y) * brightness,
                float(color.z) * brightness,
                1.0,
            )
    except Exception:
        pass

    return {
        "name":          name,
        "base_color":    base_color,
        "metallic":      metallic,
        "roughness":     roughness,
        "color_tex":     -1,
        "normal_tex":    -1,
        "roughness_tex": -1,
        "metallic_tex":  -1,
    }


class _MaterialRegistry:
    def __init__(self):
        self.materials = [_default_material()]
        self._lookup   = {}

    def get_index(self, mat):
        if mat is None:
            return 0
        key = mat.GetName()
        if key in self._lookup:
            return self._lookup[key]
        idx = len(self.materials)
        self._lookup[key] = idx
        self.materials.append(_extract_c4d_material(mat))
        return idx


# ---------------------------------------------------------------------------
# Geometry extraction
# ---------------------------------------------------------------------------
def _get_triangulated_clone(obj, doc):
    """
    Returns a triangulated PolygonObject clone.
    Inserts clone into a temp document for SendModelingCommand to work
    correctly, then immediately removes it after triangulation.
    """
    # Bake generators/procedurals first
    if not obj.CheckType(c4d.Opolygon):
        res = c4d.utils.SendModelingCommand(
            command=c4d.MCOMMAND_CURRENTSTATETOOBJECT,
            list=[obj],
            mode=c4d.MODELINGCOMMANDMODE_ALL,
            doc=doc,
        )
        if not res or not isinstance(res, list) or not res[0]:
            return None
        source = res[0]
    else:
        source = obj

    # Clone to avoid mutating the scene object
    clone = source.GetClone()

    # SendModelingCommand needs the object inside a document
    tmp_doc = c4d.documents.BaseDocument()
    tmp_doc.InsertObject(clone)

    c4d.utils.SendModelingCommand(
        command=c4d.MCOMMAND_TRIANGULATE,
        list=[clone],
        mode=c4d.MODELINGCOMMANDMODE_ALL,
        doc=tmp_doc,
    )

    # Detach from tmp_doc before it goes out of scope
    clone.Remove()
    return clone


def _extract_mesh_surface(obj, doc, mat_registry):
    """
    Extract and triangulate geometry from obj, splitting by material.
    Returns a list of mesh-block dicts.
    """
    clone = _get_triangulated_clone(obj, doc)
    if clone is None:
        return []

    points   = clone.GetAllPoints()
    polygons = clone.GetAllPolygons()

    if not polygons:
        return []

    # UVW tag
    uv_tag = clone.GetTag(c4d.Tuvw)

    # Build polygon → material slot index map
    poly_count = clone.GetPolygonCount()
    poly_mat_slot = [0] * poly_count  # default slot 0

    tag = clone.GetFirstTag()
    while tag:
        if tag.CheckType(c4d.Ttexture):
            c4d_mat  = tag[c4d.TEXTURETAG_MATERIAL]
            mat_idx  = mat_registry.get_index(c4d_mat)
            sel_name = tag[c4d.TEXTURETAG_RESTRICTION]
            if sel_name:
                # Find matching polygon-selection tag
                stag = clone.GetFirstTag()
                while stag:
                    if stag.CheckType(c4d.Tpolygonselection) and stag.GetName() == sel_name:
                        bs = stag.GetBaseSelect()
                        for pi in range(poly_count):
                            if bs.IsSelected(pi):
                                poly_mat_slot[pi] = mat_idx
                        break
                    stag = stag.GetNext()
            else:
                for pi in range(poly_count):
                    poly_mat_slot[pi] = mat_idx
        tag = tag.GetNext()

    # Bucket vertices/indices per material slot
    buckets = {}  # slot_id -> {positions, normals, uvs, indices, _map}

    for pi, poly in enumerate(polygons):
        slot = poly_mat_slot[pi]
        if slot not in buckets:
            buckets[slot] = {
                "positions": [], "normals": [], "uvs": [],
                "indices": [], "_map": {},
            }
        bucket = buckets[slot]

        # After triangulation c==d, only abc is used
        tri = [poly.a, poly.b, poly.c]

        # Flat face normal from vertex positions (engine coords)
        pa, pb, pc = points[poly.a], points[poly.b], points[poly.c]
        face_normal = _face_normal_engine(pa, pb, pc)

        # UV data per corner
        uv_abc = [(0.0, 0.0), (0.0, 0.0), (0.0, 0.0)]
        if uv_tag:
            try:
                uvw = uv_tag.GetSlow(pi)
                for ci, key in enumerate(("a", "b", "c")):
                    uv = uvw.get(key)
                    if uv:
                        uv_abc[ci] = (float(uv.x), 1.0 - float(uv.y))
            except Exception:
                pass

        for corner, vi in enumerate(tri):
            pos  = _to_engine_pos(points[vi])
            uv   = uv_abc[corner]
            norm = face_normal

            key = (pos, norm, uv)
            vmap = bucket["_map"]
            if key not in vmap:
                vmap[key] = len(bucket["positions"])
                bucket["positions"].append(pos)
                bucket["normals"].append(norm)
                bucket["uvs"].append(uv)
            bucket["indices"].append(vmap[key])

    # Build surface list from buckets
    surfaces = []
    mat_count = len(buckets)
    for slot, bucket in buckets.items():
        if not bucket["indices"]:
            continue
        if slot < len(mat_registry.materials):
            mat_name = mat_registry.materials[slot]["name"]
        else:
            mat_name = f"mat{slot}"

        surf_name = (
            f"{obj.GetName()}_{mat_name}" if mat_count > 1
            else obj.GetName()
        )
        surfaces.append({
            "name":           surf_name,
            "material_index": slot,
            "positions":      bucket["positions"],
            "normals":        bucket["normals"],
            "uvs":            bucket["uvs"],
            "indices":        bucket["indices"],
        })

    return surfaces


# ---------------------------------------------------------------------------
# Light helpers
# ---------------------------------------------------------------------------
def _c4d_light_type(obj):
    ltype = obj[c4d.LIGHT_TYPE]
    if ltype == c4d.LIGHT_TYPE_OMNI:
        return LIGHT_POINT
    if ltype == c4d.LIGHT_TYPE_DISTANT:
        return LIGHT_DIRECTIONAL
    if ltype == c4d.LIGHT_TYPE_SPOT:
        return LIGHT_SPOT
    return LIGHT_POINT


def _c4d_light_color(obj):
    try:
        col = obj[c4d.LIGHT_COLOR]
        return (float(col.x), float(col.y), float(col.z))
    except Exception:
        return (1.0, 1.0, 1.0)


def _c4d_light_intensity(obj):
    try:
        brightness = float(obj[c4d.LIGHT_BRIGHTNESS])
    except Exception:
        brightness = 1.0
    power = brightness * 100.0
    if obj[c4d.LIGHT_TYPE] == c4d.LIGHT_TYPE_DISTANT:
        return power
    return math.sqrt(max(power / (4.0 * math.pi), 0.0))


def _c4d_light_range(obj):
    if obj[c4d.LIGHT_TYPE] == c4d.LIGHT_TYPE_DISTANT:
        return 0.0
    return 100.0


def _c4d_spot_angles(obj):
    try:
        outer = math.degrees(float(obj[c4d.LIGHT_OUTERANGLE]))
    except Exception:
        outer = 45.0
    try:
        inner = math.degrees(float(obj[c4d.LIGHT_INNERANGLE]))
    except Exception:
        inner = outer * 0.8
    return float(inner), float(outer)


# ---------------------------------------------------------------------------
# Camera helpers
# ---------------------------------------------------------------------------
def _c4d_camera_fov_y(obj):
    try:
        return math.degrees(float(obj[c4d.CAMERA_FOV]))
    except Exception:
        return 60.0


def _c4d_camera_near(obj):
    try:
        return float(obj[c4d.CAMERA_NEAR_CLIPPING])
    except Exception:
        return 0.1


def _c4d_camera_far(obj):
    try:
        return float(obj[c4d.CAMERA_FAR_CLIPPING])
    except Exception:
        return 10000.0


# ---------------------------------------------------------------------------
# Node type detection
# ---------------------------------------------------------------------------
def _node_type_for(obj):
    t = obj.GetType()
    if t == c4d.Olight:
        return NODE_LIGHT
    if t == c4d.Ocamera:
        return NODE_CAMERA
    if obj.CheckType(c4d.Opolygon):
        return NODE_MESH
    # Try to bake — if it yields geometry, treat as mesh
    return NODE_EMPTY


# ---------------------------------------------------------------------------
# Scene traversal
# ---------------------------------------------------------------------------
def _build_scene_data(doc):
    mat_registry = _MaterialRegistry()
    mesh_blocks  = []
    mesh_lookup  = {}
    nodes        = []
    node_index_by_name = {}

    visited = set()

    def visit(obj):
        uid = id(obj)
        if uid in visited:
            return
        visited.add(uid)

        parent = obj.GetUp()
        parent_name = parent.GetName() if parent else None

        ntype  = _node_type_for(obj)
        pos, rot, scale = _decompose_transform(obj.GetMl())

        mesh_indices   = []
        light_payload  = None
        camera_payload = None

        if ntype == NODE_MESH:
            try:
                surfaces = _extract_mesh_surface(obj, doc, mat_registry)
                for surface in surfaces:
                    key = (
                        surface["name"],
                        surface["material_index"],
                        len(surface["positions"]),
                        len(surface["indices"]),
                        tuple(surface["indices"][:12]),
                    )
                    if key in mesh_lookup:
                        mesh_indices.append(mesh_lookup[key])
                    else:
                        mesh_lookup[key] = len(mesh_blocks)
                        mesh_blocks.append(surface)
                        mesh_indices.append(mesh_lookup[key])
            except Exception as e:
                import traceback
                _log(f"  Mesh extraction error on '{obj.GetName()}':\n{traceback.format_exc()}")

        elif ntype == NODE_LIGHT:
            try:
                ltype = _c4d_light_type(obj)
                inner, outer = _c4d_spot_angles(obj) if ltype == LIGHT_SPOT else (25.0, 45.0)
                light_payload = {
                    "type":        ltype,
                    "color":       _c4d_light_color(obj),
                    "intensity":   _c4d_light_intensity(obj),
                    "range":       _c4d_light_range(obj),
                    "inner_angle": inner,
                    "outer_angle": outer,
                }
            except Exception:
                import traceback
                _log(f"  Light extraction error on '{obj.GetName()}':\n{traceback.format_exc()}")

        elif ntype == NODE_CAMERA:
            try:
                camera_payload = {
                    "fov":  _c4d_camera_fov_y(obj),
                    "near": _c4d_camera_near(obj),
                    "far":  _c4d_camera_far(obj),
                }
            except Exception:
                import traceback
                _log(f"  Camera extraction error on '{obj.GetName()}':\n{traceback.format_exc()}")

        node_index_by_name[obj.GetName()] = len(nodes)
        nodes.append({
            "name":         obj.GetName(),
            "type":         ntype,
            "parent_name":  parent_name,
            "position":     pos,
            "rotation":     rot,
            "scale":        scale,
            "mesh_indices": mesh_indices,
            "light":        light_payload,
            "camera":       camera_payload,
        })

        # Recurse children
        child = obj.GetDown()
        while child:
            visit(child)
            child = child.GetNext()

    # Walk top-level objects
    obj = doc.GetFirstObject()
    while obj:
        visit(obj)
        obj = obj.GetNext()

    return [], mat_registry.materials, mesh_blocks, nodes, node_index_by_name


# ---------------------------------------------------------------------------
# Binary write (identical layout to Blender addon)
# ---------------------------------------------------------------------------
def _write_material_block(f, mat):
    _write_string(f, mat["name"])
    f.write(struct.pack(
        "<4f2f4i",
        mat["base_color"][0], mat["base_color"][1],
        mat["base_color"][2], mat["base_color"][3],
        mat["metallic"],
        mat["roughness"],
        mat["color_tex"],
        mat["normal_tex"],
        mat["roughness_tex"],
        mat["metallic_tex"],
    ))


def _write_mesh_block(f, mesh):
    _write_string(f, mesh["name"])
    f.write(struct.pack("<I", mesh["material_index"]))
    vert_count  = len(mesh["positions"])
    index_count = len(mesh["indices"])
    f.write(struct.pack("<II", vert_count, index_count))
    for pos in mesh["positions"]:
        f.write(struct.pack("<3f", pos[0], pos[1], pos[2]))
    for n in mesh["normals"]:
        f.write(struct.pack("<3f", n[0], n[1], n[2]))
    for uv in mesh["uvs"]:
        f.write(struct.pack("<2f", uv[0], uv[1]))
    for idx in mesh["indices"]:
        f.write(struct.pack("<I", idx))


def _write_node_block(f, node, node_index_by_name):
    f.write(struct.pack("<B", node["type"]))
    _write_string(f, node["name"])

    parent_index = -1
    if node["parent_name"] is not None:
        parent_index = node_index_by_name.get(node["parent_name"], -1)

    f.write(struct.pack("<i", parent_index))
    _write_vec3(f, node["position"])
    _write_vec3(f, node["rotation"])
    _write_vec3(f, node["scale"])

    if node["type"] == NODE_MESH:
        mi = node["mesh_indices"]
        f.write(struct.pack("<I", len(mi)))
        for m in mi:
            f.write(struct.pack("<I", m))

    elif node["type"] == NODE_LIGHT and node["light"] is not None:
        lt = node["light"]
        f.write(struct.pack("<B", lt["type"]))
        _write_vec3(f, lt["color"])
        f.write(struct.pack("<3f", lt["intensity"], lt["range"], lt["inner_angle"]))
        f.write(struct.pack("<f",  lt["outer_angle"]))

    elif node["type"] == NODE_CAMERA and node["camera"] is not None:
        cam = node["camera"]
        f.write(struct.pack("<3f", cam["fov"], cam["near"], cam["far"]))


# ---------------------------------------------------------------------------
# Public entry point
# ---------------------------------------------------------------------------
def export_scene(doc, filepath, settings):
    """
    Export the Cinema 4D document to filepath in V3D binary format.

    We write to a sibling temp file first, then atomically rename it to
    filepath. This avoids C4D deleting/overwriting our data because it
    holds its own write handle on filepath during the Save() call.
    """
    import tempfile

    out_dir  = os.path.dirname(os.path.abspath(filepath))
    os.makedirs(out_dir, exist_ok=True)

    # Build scene data before touching the filesystem
    textures, materials, mesh_blocks, nodes, node_index_by_name = _build_scene_data(doc)

    # Write to a temp file in the same directory (same drive = rename is atomic)
    tmp_fd, tmp_path = tempfile.mkstemp(dir=out_dir, suffix=".v3dtmp")
    try:
        with os.fdopen(tmp_fd, "wb") as f:
            tmp_fd = None           # fdopen owns the fd now
            f.write(V3D_MAGIC)
            f.write(struct.pack(
                "<IIIII",
                V3D_VERSION,
                len(textures),
                len(materials),
                len(mesh_blocks),
                len(nodes),
            ))
            for tex in textures:
                _write_string(f, tex)
            for mat in materials:
                _write_material_block(f, mat)
            for mesh in mesh_blocks:
                _write_mesh_block(f, mesh)
            for node in nodes:
                _write_node_block(f, node, node_index_by_name)
            f.flush()
            os.fsync(f.fileno())

        # Atomically replace the target path — on Windows this is
        # MoveFileExW(MOVEFILE_REPLACE_EXISTING) which can succeed
        # even when C4D holds filepath open with share-write access.
        os.replace(tmp_path, filepath)
        tmp_path = None  # ownership transferred, don't delete in finally

    finally:
        # Clean up temp file if something went wrong
        if tmp_fd is not None:
            try:
                os.close(tmp_fd)
            except OSError:
                pass
        if tmp_path is not None and os.path.exists(tmp_path):
            try:
                os.unlink(tmp_path)
            except OSError:
                pass
