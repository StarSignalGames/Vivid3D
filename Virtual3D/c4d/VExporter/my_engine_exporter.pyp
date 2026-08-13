import os
import sys
import c4d

# Add current directory to path to import exporter_core
plugin_dir = os.path.dirname(__file__)
if plugin_dir not in sys.path:
    sys.path.insert(0, plugin_dir)

import exporter_core

# Unique Plugin ID - for development/testing
# Register a unique ID at plugincafe.maxon.net for production
PLUGIN_ID = 1050001

# Log file path
log_path = os.path.join(plugin_dir, "debug_loader.log")

def log(msg):
    try:
        with open(log_path, "a") as f:
            f.write(f"{msg}\n")
    except Exception:
        pass

log("my_engine_exporter.pyp: file loaded.")

# -----------------------------------------------------------------------
# __res__ is REQUIRED. GeResource.Init() looks for:
#   res/c4d_symbols.h
#   res/strings_us/c4d_strings.str
# in the plugin_dir. Both files must exist.
# -----------------------------------------------------------------------
__res__ = c4d.plugins.GeResource()
res_ok = __res__.Init(plugin_dir)
log(f"GeResource.Init({'OK' if res_ok else 'FAILED'}) from: {plugin_dir}")


class Virtual3DSceneExporter(c4d.plugins.SceneSaverData):

    def Init(self, node):
        log("Virtual3DSceneExporter.Init called.")
        data = node.GetDataInstance()
        data.SetBool(1000, True)   # MYEXPORTER_EXPORT_GEOMETRY
        data.SetBool(1001, True)   # MYEXPORTER_EXPORT_MATERIALS
        data.SetBool(1002, False)  # MYEXPORTER_EXPORT_ANIMATION
        return True

    def Save(self, node, name, doc, filterflags):
        log(f"Virtual3DSceneExporter.Save called for file: {name}")
        try:
            settings = {
                "geometry":  True,
                "materials": True,
                "animation": False,
            }

            # Ensure the target directory exists
            out_dir = os.path.dirname(name)
            if out_dir and not os.path.isdir(out_dir):
                os.makedirs(out_dir, exist_ok=True)

            exporter_core.export_scene(doc, name, settings)

            # Check main file
            if os.path.isfile(name):
                log(f"Export OK -> {name}  ({os.path.getsize(name)} bytes)")
            else:
                log(f"WARNING: file missing at: {name}")

            # Write a sidecar copy to a path C4D doesn't manage.
            # If this file survives but 'name' doesn't, C4D is
            # specifically deleting the file it was given.
            import shutil
            sidecar = os.path.join(out_dir, "_c4d_export_backup.v3d")
            shutil.copy2(name, sidecar)
            log(f"Sidecar written to: {sidecar}  ({os.path.getsize(sidecar)} bytes)")

            return True
        except Exception:
            import traceback
            log(f"Export EXCEPTION:\n{traceback.format_exc()}")
            return False


if __name__ == '__main__':
    try:
        log("Registering Virtual3D Scene Exporter...")
        success = c4d.plugins.RegisterSceneSaverPlugin(
            id=PLUGIN_ID,
            str="Virtual3D Scene Exporter",
            g=Virtual3DSceneExporter,
            info=0,
            description="fmyexporter",
            suffix="v3d",
            res=__res__
        )
        if success:
            log("Successfully registered Virtual3D Scene Exporter.")
        else:
            log("RegisterSceneSaverPlugin returned False.")
    except Exception as e:
        import traceback
        log(f"Registration failed with exception:\n{traceback.format_exc()}")
