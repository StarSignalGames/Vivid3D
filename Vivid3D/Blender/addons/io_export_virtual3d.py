bl_info = {
    "name": "Virtual3D Scene Exporter",
    "author": "Anthony Wells",
    "version": (1, 2),
    "blender": (5, 1, 0),
    "location": "File > Export",
    "description": "Exports scenes to Virtual3D Engine (.v3d)",
    "category": "Import-Export",
}

import bpy
import math
import os
import struct
from bpy_extras.io_utils import ExportHelper
from bpy.props import BoolProperty, StringProperty
from mathutils import Matrix, Vector

# ---------------------------------------------------------------------------
# Virtual3D binary scene format (V3D1)
#
# Header:
#   magic           char[4]  "V3D1"
#   version         uint32   2
#   texture_count   uint32
#   material_count  uint32
#   mesh_count      uint32
#   node_count      uint32
#
# Texture block (repeated texture_count times):
#   path_len   uint16
#   path       utf-8    relative to .v3d when possible, else absolute
#
# Material block (repeated material_count times):
#   name_len   uint16
#   name       utf-8
#   base_color float32[4]   RGBA multiplier
#   metallic   float32
#   roughness  float32
#   color_tex      int32   texture index, -1 if none
#   normal_tex     int32
#   roughness_tex  int32
#   metallic_tex   int32
#
# Mesh block (repeated mesh_count times):
#   name_len        uint16
#   name            utf-8
#   material_index  uint32   one material per mesh block
#   vert_count      uint32
#   index_count     uint32
#   positions       float32[vert_count * 3]   (object-local, engine coords)
#   normals         float32[vert_count * 3]
#   uvs             float32[vert_count * 2]   (V flipped for OpenGL)
#   indices         uint32[index_count]       (triangle list)
#
# Node block (repeated node_count times, depth-first scene order):
#   type       uint8     0=Empty, 1=Mesh, 2=Light, 3=Camera
#   name_len   uint16
#   name       utf-8
#   parent     int32     index into node list, -1 for root
#   position   float32[3]   OpenTK Vector3 (engine space)
#   rotation   float32[3]   Euler degrees XYZ (pitch, yaw, roll) matching GraphNode
#   scale      float32[3]   OpenTK Vector3
#   payload:
#     Mesh:   mesh_count uint32, mesh_indices uint32[mesh_count]
#     Light:  light_type uint8 (0=Point, 1=Directional, 2=Spot)
#             color float32[3], intensity float32, range float32
#             inner_angle float32, outer_angle float32 (degrees, spot only)
#     Camera: fov float32 (vertical degrees), near float32, far float32
#     Empty:  (no payload)
# ---------------------------------------------------------------------------

V3D_MAGIC = b"V3D1"
V3D_VERSION = 2

NODE_EMPTY = 0
NODE_MESH = 1
NODE_LIGHT = 2
NODE_CAMERA = 3

LIGHT_POINT = 0
LIGHT_DIRECTIONAL = 1
LIGHT_SPOT = 2

# Blender (X right, Y forward, Z up) -> engine/OpenGL-style (X right, Y up, -Z forward)
_BASIS = Matrix((
    (1.0, 0.0, 0.0, 0.0),
    (0.0, 0.0, 1.0, 0.0),
    (0.0, -1.0, 0.0, 0.0),
    (0.0, 0.0, 0.0, 1.0),
))
_BASIS_INV = _BASIS.inverted()


def _to_engine_vec3(vec):
    converted = _BASIS @ vec.to_4d()
    return (converted.x, converted.y, converted.z)


def _to_engine_normal(vec):
    converted = (_BASIS.to_3x3() @ vec).normalized()
    return (converted.x, converted.y, converted.z)


def _decompose_transform(matrix_local):
    """Decompose a Blender local matrix into engine-space TRS."""
    engine_matrix = _BASIS @ matrix_local @ _BASIS_INV
    loc, rot, scale = engine_matrix.decompose()
    euler = rot.to_euler("XYZ")
    return (
        (loc.x, loc.y, loc.z),
        (math.degrees(euler.x), math.degrees(euler.y), math.degrees(euler.z)),
        (scale.x, scale.y, scale.z),
    )


def _light_emit_direction_world_engine(obj):
    """World-space emission direction for a Blender lamp in engine coordinates."""
    rot = obj.matrix_world.to_3x3()
    emit_blender = rot @ Vector((0.0, 0.0, -1.0))
    return _to_engine_normal(emit_blender)


def _rotation_matrix_from_forward(forward, up_hint=Vector((0.0, 1.0, 0.0))):
    """
    Build a 3x3 rotation where -Row2 matches forward (OpenTK row-vector convention).
    Virtual3D Forward = -WorldMatrix.Row2.
    """
    forward = Vector(forward).normalized()
    row2 = -forward

    right = up_hint.cross(row2)
    if right.length_squared < 1e-12:
        alt_up = Vector((1.0, 0.0, 0.0)) if abs(forward.y) > 0.99 else Vector((0.0, 0.0, 1.0))
        right = alt_up.cross(row2)
    right.normalize()

    row1 = row2.cross(right).normalized()
    row0 = right

    return Matrix((
        (row0.x, row1.x, row2.x),
        (row0.y, row1.y, row2.y),
        (row0.z, row1.z, row2.z),
    ))


def _decompose_light_transform(obj):
    """
    TRS for light nodes: position/scale from the usual basis conversion, but rotation
    is derived from the lamp emission axis (-Z in Blender) so Virtual3D Forward matches.
    """
    position, _, scale = _decompose_transform(obj.matrix_local)

    emit_dir = _light_emit_direction_world_engine(obj)
    world_rot = _rotation_matrix_from_forward(emit_dir)

    if obj.parent is not None:
        parent_world = (_BASIS @ obj.parent.matrix_world @ _BASIS_INV).to_3x3()
        local_rot = parent_world.inverted() @ world_rot
    else:
        local_rot = world_rot

    euler = local_rot.to_euler("XYZ")
    rotation = (math.degrees(euler.x), math.degrees(euler.y), math.degrees(euler.z))
    return position, rotation, scale


def _write_string(file_obj, text):
    data = text.encode("utf-8")
    file_obj.write(struct.pack("<H", len(data)))
    file_obj.write(data)


def _write_vec3(file_obj, vec):
    file_obj.write(struct.pack("<3f", vec[0], vec[1], vec[2]))


def _default_material():
    return {
        "name": "Default",
        "base_color": (1.0, 1.0, 1.0, 1.0),
        "metallic": 0.0,
        "roughness": 0.5,
        "color_tex": -1,
        "normal_tex": -1,
        "roughness_tex": -1,
        "metallic_tex": -1,
    }


class _TextureRegistry:
    def __init__(self, blend_dir, export_dir):
        self._blend_dir = blend_dir
        self._export_dir = export_dir
        self.paths = []
        self._lookup = {}

    def get_id(self, image):
        path = _resolve_texture_path(image, self._blend_dir, self._export_dir)
        if not path:
            return -1
        if path not in self._lookup:
            self._lookup[path] = len(self.paths)
            self.paths.append(path)
        return self._lookup[path]


class _MaterialRegistry:
    def __init__(self, texture_registry):
        self._textures = texture_registry
        self.materials = [_default_material()]
        self._lookup = {None: 0}

    def get_index(self, blender_material):
        if blender_material is None:
            return 0
        if blender_material.name in self._lookup:
            return self._lookup[blender_material.name]

        material_data = _extract_material(blender_material, self._textures)
        index = len(self.materials)
        self._lookup[blender_material.name] = index
        self.materials.append(material_data)
        return index


def _resolve_texture_path(image, blend_dir, export_dir):
    if image is None:
        return None

    if image.filepath:
        abs_path = bpy.path.abspath(image.filepath, start=blend_dir or export_dir)
        if abs_path and os.path.isfile(abs_path):
            try:
                rel_path = os.path.relpath(abs_path, export_dir)
                if not rel_path.startswith(".."):
                    return rel_path.replace("\\", "/")
            except ValueError:
                pass
            return abs_path.replace("\\", "/")

    return None


def _find_principled_bsdf(material):
    if material is None or not material.use_nodes or material.node_tree is None:
        return None
    for node in material.node_tree.nodes:
        if node.type == "BSDF_PRINCIPLED":
            return node
    return None


def _trace_image_from_socket(socket):
    if socket is None or not socket.is_linked:
        return None

    node = socket.links[0].from_node
    visited = set()

    while node and node not in visited:
        visited.add(node)

        if node.type == "TEX_IMAGE":
            return node.image

        if node.type == "NORMAL_MAP":
            color_input = node.inputs.get("Color")
            if color_input is not None and color_input.is_linked:
                return _trace_image_from_socket(color_input)

        for input_socket in node.inputs:
            if input_socket.is_linked:
                image = _trace_image_from_socket(input_socket)
                if image is not None:
                    return image

        break

    return None


def _socket_scalar(socket, default=0.0):
    if socket is None:
        return default
    try:
        return float(socket.default_value)
    except (TypeError, AttributeError):
        return default


def _socket_color(socket, default=(1.0, 1.0, 1.0, 1.0)):
    if socket is None:
        return default
    try:
        value = socket.default_value
        return (float(value[0]), float(value[1]), float(value[2]), float(value[3]))
    except (TypeError, AttributeError, IndexError):
        return default


def _extract_material(material, texture_registry):
    principled = _find_principled_bsdf(material)

    if principled is None:
        color = getattr(material, "diffuse_color", (0.8, 0.8, 0.8, 1.0))
        return {
            "name": material.name,
            "base_color": (float(color[0]), float(color[1]), float(color[2]), float(color[3])),
            "metallic": float(getattr(material, "metallic", 0.0)),
            "roughness": float(getattr(material, "roughness", 0.5)),
            "color_tex": -1,
            "normal_tex": -1,
            "roughness_tex": -1,
            "metallic_tex": -1,
        }

    base_color_input = principled.inputs.get("Base Color")
    metallic_input = principled.inputs.get("Metallic")
    roughness_input = principled.inputs.get("Roughness")
    normal_input = principled.inputs.get("Normal")

    return {
        "name": material.name,
        "base_color": _socket_color(base_color_input),
        "metallic": _socket_scalar(metallic_input, 0.0),
        "roughness": _socket_scalar(roughness_input, 0.5),
        "color_tex": texture_registry.get_id(_trace_image_from_socket(base_color_input)),
        "normal_tex": texture_registry.get_id(_trace_image_from_socket(normal_input)),
        "roughness_tex": texture_registry.get_id(_trace_image_from_socket(roughness_input)),
        "metallic_tex": texture_registry.get_id(_trace_image_from_socket(metallic_input)),
    }


def _pack_mesh_surface(name, material_index, positions, normals, uvs, indices):
    return {
        "name": name,
        "material_index": material_index,
        "positions": positions,
        "normals": normals,
        "uvs": uvs,
        "indices": indices,
    }


def _prepare_mesh_normals(mesh):
    """Ensure loop/corner normals are available for export."""
    if not mesh.loop_triangles:
        mesh.calc_loop_triangles()
    # Removed in Blender 4.1+; corner_normals updates automatically there.
    if hasattr(mesh, "calc_normals_split"):
        mesh.calc_normals_split()


def _loop_normal(mesh, loop_index, vert):
    """Read a face-corner normal across Blender 3.x through 5.x APIs."""
    corner_normals = getattr(mesh, "corner_normals", None)
    if corner_normals is not None and loop_index < len(corner_normals):
        vector = corner_normals[loop_index].vector
        if vector.length_squared > 0.0:
            return _to_engine_normal(vector)

    loop = mesh.loops[loop_index]
    if loop.normal.length_squared > 0.0:
        return _to_engine_normal(loop.normal)

    if vert.normal.length_squared > 0.0:
        return _to_engine_normal(vert.normal)

    return (0.0, 1.0, 0.0)


def _extract_mesh_surfaces(obj, mesh, material_registry):
    """Split evaluated mesh into one block per material slot (one material per mesh)."""
    _prepare_mesh_normals(mesh)

    mat_count = max(1, len(obj.material_slots))
    buckets = {i: {"positions": [], "normals": [], "uvs": [], "indices": []} for i in range(mat_count)}
    uv_layer = mesh.uv_layers.active.data if mesh.uv_layers.active else None

    for tri in mesh.loop_triangles:
        mat_index = tri.material_index if tri.material_index < mat_count else 0
        bucket = buckets[mat_index]
        tri_indices = []

        for loop_index in tri.loops:
            loop = mesh.loops[loop_index]
            vertex_index = loop.vertex_index
            vert = mesh.vertices[vertex_index]

            pos = _to_engine_vec3(vert.co)
            normal = _loop_normal(mesh, loop_index, vert)

            if uv_layer is not None:
                uv = uv_layer[loop_index].uv
                uv_tuple = (uv.x, 1.0 - uv.y)
            else:
                uv_tuple = (0.0, 0.0)

            key = (pos, normal, uv_tuple)
            vertex_map = bucket.setdefault("_map", {})
            if key not in vertex_map:
                vertex_map[key] = len(bucket["positions"])
                bucket["positions"].append(pos)
                bucket["normals"].append(normal)
                bucket["uvs"].append(uv_tuple)

            tri_indices.append(vertex_map[key])

        if len(tri_indices) == 3:
            bucket["indices"].extend(tri_indices)

    surfaces = []
    for mat_index, bucket in buckets.items():
        if not bucket["indices"]:
            continue

        slot_material = None
        if len(obj.material_slots) > mat_index:
            slot_material = obj.material_slots[mat_index].material

        material_index = material_registry.get_index(slot_material)

        if slot_material is not None:
            surface_name = f"{obj.name}_{slot_material.name}"
        elif mat_count > 1:
            surface_name = f"{obj.name}_mat{mat_index}"
        else:
            surface_name = obj.name

        surfaces.append(_pack_mesh_surface(
            surface_name,
            material_index,
            bucket["positions"],
            bucket["normals"],
            bucket["uvs"],
            bucket["indices"],
        ))

    return surfaces


def _blender_spot_angles_deg(light):
    """
    Convert Blender spot cone to Virtual3D half-angles in degrees.

    Matches Khronos glTF-Blender-IO / KHR_lights_punctual:
      - Blender spot_size = full cone aperture (radians)
      - Blender spot_blend = edge softness [0, 1]
      - Engine InnerAngle/OuterAngle = half-angles in degrees
    """
    spot_size = float(getattr(light, "spot_size", math.radians(45.0)))
    spot_blend = float(getattr(light, "spot_blend", 0.0))
    spot_blend = max(0.0, min(1.0, spot_blend))

    outer_half_rad = spot_size * 0.5
    inner_half_rad = outer_half_rad * (1.0 - spot_blend)
    if inner_half_rad >= outer_half_rad:
        inner_half_rad = outer_half_rad * 0.99

    return math.degrees(inner_half_rad), math.degrees(outer_half_rad)


def _blender_light_type(light):
    mapping = {
        "POINT": LIGHT_POINT,
        "SUN": LIGHT_DIRECTIONAL,
        "SPOT": LIGHT_SPOT,
    }
    return mapping.get(light.type, LIGHT_POINT)


def _get_light_radiant_power(light, scene=None):
    """Return Blender radiant power (watts) including per-light and view exposure."""
    power = float(getattr(light, "energy", 1.0))
    power *= 2.0 ** float(getattr(light, "exposure", 0.0))

    if scene is not None:
        view_settings = getattr(scene, "view_settings", None)
        if view_settings is not None:
            power *= 2.0 ** (-float(getattr(view_settings, "exposure", 0.0)))

    return max(power, 0.0)


def _blender_light_intensity(light, scene=None):
    """
    Convert Blender light power to Virtual3D intensity.

    Follows the Khronos glTF-Blender-IO "Unitless" punctual-light mapping, which
    converts Blender's total radiant flux (W) to steradian-normalized intensity
    without the 683 lm/W photometric boost that over-brightens game engines.

      Point / Spot : sqrt(power / (4 * pi))
      Sun          : power   (already W/m^2 in Blender)

    The square-root step approximates Blender viewport/Filmic perception so
    linear Virtual3D shading stays visually close to Blender for typical watt
    values (e.g. 1000 W default point -> ~9, 250 W studio -> ~4.5).
    """
    power = _get_light_radiant_power(light, scene)

    if light.type == "SUN":
        return power

    unitless = power / (4.0 * math.pi)
    return math.sqrt(unitless)


def _compute_light_influence_range(scene, light_object):
    """Range needed to reach all mesh geometry from this light (world space)."""
    if scene is None or light_object is None:
        return 100.0

    light_pos = light_object.matrix_world.translation
    max_dist = 0.0

    for obj in scene.objects:
        if obj.type != "MESH":
            continue
        for corner in obj.bound_box:
            world_corner = obj.matrix_world @ Vector(corner)
            dist = (world_corner - light_pos).length
            if dist > max_dist:
                max_dist = dist

    if max_dist <= 0.0:
        return 100.0

    return max(max_dist * 1.2, 50.0)


def _blender_light_range(light, scene=None, light_object=None):
    if light.type == "SUN":
        return 0.0

    scene_range = _compute_light_influence_range(scene, light_object)

    if getattr(light, "use_custom_distance", False):
        blender_cutoff = float(getattr(light, "cutoff_distance", 40.0))
        # Blender's cutoff is for inverse-square falloff; Virtual3D uses smooth
        # (1 - (d/r)^2)^2 attenuation and clustered culling at Range.
        return max(scene_range, blender_cutoff * 4.0, 100.0)

    return max(scene_range, 100.0)


def _blender_camera_fov_y(camera):
    if hasattr(camera, "angle_y") and camera.angle_y > 0.0:
        return math.degrees(camera.angle_y)
    if camera.angle > 0.0:
        aspect = 1.0
        if camera.sensor_width > 0.0 and camera.sensor_height > 0.0:
            aspect = camera.sensor_width / camera.sensor_height
        return math.degrees(2.0 * math.atan(math.tan(camera.angle * 0.5) / aspect))
    return 60.0


def _scene_root_objects(scene):
    objects = [obj for obj in scene.objects if obj.parent is None and obj.type != "ARMATURE"]
    objects.sort(key=lambda item: item.name)
    return objects


def _iter_scene_objects(scene):
    ordered = []

    def visit(obj):
        ordered.append(obj)
        children = [child for child in scene.objects if child.parent == obj]
        children.sort(key=lambda item: item.name)
        for child in children:
            visit(child)

    for root in _scene_root_objects(scene):
        visit(root)

    return ordered


def _node_type_for_object(obj):
    if obj.type == "MESH":
        return NODE_MESH
    if obj.type == "LIGHT":
        return NODE_LIGHT
    if obj.type == "CAMERA":
        return NODE_CAMERA
    return NODE_EMPTY


def _build_scene_data(scene, context, export_dir, apply_modifiers):
    depsgraph = context.evaluated_depsgraph_get() if apply_modifiers else None
    blend_dir = os.path.dirname(bpy.path.abspath(bpy.data.filepath)) if bpy.data.filepath else export_dir

    texture_registry = _TextureRegistry(blend_dir, export_dir)
    material_registry = _MaterialRegistry(texture_registry)

    mesh_blocks = []
    mesh_lookup = {}
    nodes = []
    node_index_by_name = {}

    for obj in _iter_scene_objects(scene):
        parent_name = obj.parent.name if obj.parent else None
        node_type = _node_type_for_object(obj)
        if obj.type == "LIGHT":
            position, rotation, scale = _decompose_light_transform(obj)
        else:
            position, rotation, scale = _decompose_transform(obj.matrix_local)

        mesh_indices = []
        if obj.type == "MESH":
            if depsgraph is not None:
                source_obj = obj.evaluated_get(depsgraph)
                mesh = source_obj.to_mesh(preserve_all_data_layers=True, depsgraph=depsgraph)
                try:
                    surfaces = _extract_mesh_surfaces(obj, mesh, material_registry)
                finally:
                    source_obj.to_mesh_clear()
            else:
                mesh = obj.data
                surfaces = _extract_mesh_surfaces(obj, mesh, material_registry)

            for surface in surfaces:
                mesh_key = (
                    surface["name"],
                    surface["material_index"],
                    len(surface["positions"]),
                    len(surface["indices"]),
                    tuple(surface["indices"][:12]),
                )
                if mesh_key in mesh_lookup:
                    mesh_indices.append(mesh_lookup[mesh_key])
                else:
                    mesh_lookup[mesh_key] = len(mesh_blocks)
                    mesh_blocks.append(surface)
                    mesh_indices.append(mesh_lookup[mesh_key])

        light_payload = None
        if obj.type == "LIGHT" and obj.data is not None:
            light = obj.data
            inner_angle = 25.0
            outer_angle = 45.0
            if light.type == "SPOT":
                inner_angle, outer_angle = _blender_spot_angles_deg(light)
            light_payload = {
                "type": _blender_light_type(light),
                "color": tuple(channel for channel in light.color),
                "intensity": _blender_light_intensity(light, scene),
                "range": _blender_light_range(light, scene, obj),
                "inner_angle": inner_angle,
                "outer_angle": outer_angle,
            }

        camera_payload = None
        if obj.type == "CAMERA" and obj.data is not None:
            camera = obj.data
            camera_payload = {
                "fov": _blender_camera_fov_y(camera),
                "near": max(camera.clip_start, 0.001),
                "far": max(camera.clip_end, camera.clip_start + 0.01),
            }

        node_index_by_name[obj.name] = len(nodes)
        nodes.append({
            "name": obj.name,
            "type": node_type,
            "parent_name": parent_name,
            "position": position,
            "rotation": rotation,
            "scale": scale,
            "mesh_indices": mesh_indices,
            "light": light_payload,
            "camera": camera_payload,
        })

    return texture_registry.paths, material_registry.materials, mesh_blocks, nodes, node_index_by_name


def _write_texture_block(file_obj, path):
    _write_string(file_obj, path)


def _write_material_block(file_obj, material):
    _write_string(file_obj, material["name"])
    file_obj.write(struct.pack(
        "<4f2f4i",
        material["base_color"][0],
        material["base_color"][1],
        material["base_color"][2],
        material["base_color"][3],
        material["metallic"],
        material["roughness"],
        material["color_tex"],
        material["normal_tex"],
        material["roughness_tex"],
        material["metallic_tex"],
    ))


def _write_mesh_block(file_obj, mesh):
    _write_string(file_obj, mesh["name"])
    file_obj.write(struct.pack("<I", mesh["material_index"]))
    vert_count = len(mesh["positions"])
    index_count = len(mesh["indices"])
    file_obj.write(struct.pack("<II", vert_count, index_count))

    for pos in mesh["positions"]:
        file_obj.write(struct.pack("<3f", pos[0], pos[1], pos[2]))
    for normal in mesh["normals"]:
        file_obj.write(struct.pack("<3f", normal[0], normal[1], normal[2]))
    for uv in mesh["uvs"]:
        file_obj.write(struct.pack("<2f", uv[0], uv[1]))
    for index in mesh["indices"]:
        file_obj.write(struct.pack("<I", index))


def _write_node_block(file_obj, node, node_index_by_name):
    file_obj.write(struct.pack("<B", node["type"]))
    _write_string(file_obj, node["name"])

    parent_index = -1
    if node["parent_name"] is not None:
        parent_index = node_index_by_name.get(node["parent_name"], -1)

    file_obj.write(struct.pack("<i", parent_index))
    _write_vec3(file_obj, node["position"])
    _write_vec3(file_obj, node["rotation"])
    _write_vec3(file_obj, node["scale"])

    if node["type"] == NODE_MESH:
        mesh_indices = node["mesh_indices"]
        file_obj.write(struct.pack("<I", len(mesh_indices)))
        for mesh_index in mesh_indices:
            file_obj.write(struct.pack("<I", mesh_index))
    elif node["type"] == NODE_LIGHT and node["light"] is not None:
        light = node["light"]
        file_obj.write(struct.pack("<B", light["type"]))
        _write_vec3(file_obj, light["color"])
        file_obj.write(struct.pack("<3f", light["intensity"], light["range"], light["inner_angle"]))
        file_obj.write(struct.pack("<f", light["outer_angle"]))
    elif node["type"] == NODE_CAMERA and node["camera"] is not None:
        camera = node["camera"]
        file_obj.write(struct.pack("<3f", camera["fov"], camera["near"], camera["far"]))


def export_scene_v3d(filepath, scene, context, apply_modifiers=True):
    export_dir = os.path.dirname(os.path.abspath(filepath)) or "."
    textures, materials, mesh_blocks, nodes, node_index_by_name = _build_scene_data(
        scene,
        context,
        export_dir,
        apply_modifiers,
    )

    with open(filepath, "wb") as file_obj:
        file_obj.write(V3D_MAGIC)
        file_obj.write(struct.pack(
            "<IIIII",
            V3D_VERSION,
            len(textures),
            len(materials),
            len(mesh_blocks),
            len(nodes),
        ))

        for texture_path in textures:
            _write_texture_block(file_obj, texture_path)

        for material in materials:
            _write_material_block(file_obj, material)

        for mesh in mesh_blocks:
            _write_mesh_block(file_obj, mesh)

        for node in nodes:
            _write_node_block(file_obj, node, node_index_by_name)

    return len(textures), len(materials), len(mesh_blocks), len(nodes)


class ExportVirtual3DScene(bpy.types.Operator, ExportHelper):
    """Export scene to Virtual3D"""
    bl_idname = "export_scene.virtual3d_engine_format"
    bl_label = "Export Virtual3D Scene (.v3d)"

    filename_ext = ".v3d"

    filter_glob: StringProperty(
        default="*.v3d",
        options={"HIDDEN"},
        maxlen=255,
    )

    apply_modifiers: BoolProperty(
        name="Apply Modifiers",
        description="Evaluate mesh modifiers before export",
        default=True,
    )

    def execute(self, context):
        scene = context.scene
        try:
            texture_count, material_count, mesh_count, node_count = export_scene_v3d(
                self.filepath,
                scene,
                context,
                self.apply_modifiers,
            )
        except Exception as exc:
            self.report({"ERROR"}, f"Export failed: {exc}")
            return {"CANCELLED"}

        self.report(
            {"INFO"},
            (
                f"Exported {texture_count} texture(s), {material_count} material(s), "
                f"{mesh_count} mesh block(s), and {node_count} node(s) to {self.filepath}"
            ),
        )
        return {"FINISHED"}


def menu_func_export(self, context):
    self.layout.operator(ExportVirtual3DScene.bl_idname, text="Virtual3D Scene (.v3d)")


def register():
    bpy.utils.register_class(ExportVirtual3DScene)
    bpy.types.TOPBAR_MT_file_export.append(menu_func_export)


def unregister():
    bpy.utils.unregister_class(ExportVirtual3DScene)
    bpy.types.TOPBAR_MT_file_export.remove(menu_func_export)


if __name__ == "__main__":
    register()
