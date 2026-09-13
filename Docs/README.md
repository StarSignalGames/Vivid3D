# Virtual3D documentation

HTML under this folder (`index.html` in a browser) and a packaged MX book for VirtualReader:

`Virtual3D.mx`

Open that file in VirtualReader (File → Open). Rebuild after HTML generators:

```text
powershell -NoProfile -File C:\GameProjects\docs\_generate_mx.ps1
```

## Updates Info (feature log)

Cumulative changelog: `updates/index.html`. Source of truth: `_feature_log.json`.

Each dated section is the **day the change landed**, split into **Engine** and **Editor**. Every entry has `date` (`yyyy-MM-dd`) plus `product`: `engine`, `editor`, or `both`.

```text
powershell -NoProfile -File C:\GameProjects\docs\_generate_updates.ps1
powershell -NoProfile -File C:\GameProjects\docs\_generate_mx.ps1
```

Workflow (do this in the same turn as an engine/editor change — do not wait for a later “docs refresh”):

1. Append an entry to `_feature_log.json` with `date` = the day the work landed (not the day you are writing docs), plus `product`, `area`, `title`, `summary`, `docsPaths`.
2. If that date is not already in `docsUpdates`, **prepend** a new object (`id` / `generatedDate` as `yyyy-MM-dd`, `label` as `dd/MM/yyyy`) and set `lastDocsUpdate` to the newest landing date. Never delete old dates.
3. Run `_generate_updates.ps1` then `_generate_mx.ps1`.

The Updates page keeps every dated section (newest first). Regenerating does not remove previous batches.

## Virtual3D Gems

Short standalone tips for the editor and C# scripts (not a tutorial sequence): `gems/index.html`.

```text
powershell -NoProfile -File C:\GameProjects\docs\_generate_gems.ps1
```

## Tutorials

Lessons covering editor basics, GameNode scripts, presentation, and the Orb Arena capstone: `tutorials/index.html`.

```text
powershell -NoProfile -File C:\GameProjects\docs\_generate_tutorials.ps1
```

### Custom meshes (JSON -> V3D)

Edit `docs/assets/tutorials/tutorial-meshes.json`, then run Tutorials docs capture (compiles V3D and unique shots):

```text
cd <VirtualEditor.exe directory>
VirtualEditor.exe --docs-capture tutorials --out C:\GameProjects\docs\assets\tutorials\shots --project C:\GameProjects\YProject --settle-frames 90
powershell -File C:\GameProjects\docs\_generate_tutorials.ps1
```

Writes `crystal.v3d` / `prism.v3d` / `hazard_spike.v3d` / `beam.v3d` under `docs/assets/tutorials/models/` and `YProject/assets/tutorials/models/`, plus per-lesson PNGs listed in `tutorial-shots.json`.

## General Guide

End-to-end workflow: `guide/index.html`.

```text
powershell -NoProfile -File C:\GameProjects\docs\_generate_guide.ps1
```

## C# API (cheat sheets + member reference)

Cheat sheets: `api/index.html`. Full per-type member reference: `api/ref/index.html`. Primary GameNode page: `api/gamenode.html`.

```text
powershell -NoProfile -File C:\GameProjects\docs\_build_api_ref_data.ps1
powershell -NoProfile -File C:\GameProjects\docs\_generate.ps1
powershell -NoProfile -File C:\GameProjects\docs\_generate_api_ref.ps1
powershell -NoProfile -File C:\GameProjects\docs\_hotlink_docs.ps1
```

- `_api_ref_dump.txt` + `_build_api_ref_data.ps1` -- rebuild `_api_ref_data.ps1` (`$ApiTypes`) when the inventory changes.
- `_generate_api_ref.ps1` -- writes `api/ref/*.html` and the primary **`api/gamenode.html`** full member page (run this **after** `_generate.ps1`).
- `_generate.ps1` -- API cheat sheets, GUI docs, editor hub stubs.
- `_hotlink_docs.ps1` -- wraps common type names with links into `api/ref/`.

Skip `_build_api_ref_data.ps1` if `_api_ref_data.ps1` is already current.

## S3DEditor docs

Open `editor/s3d-editor/index.html`.

```text
powershell -NoProfile -File C:\GameProjects\docs\_generate_s3d_docs.ps1
```

## Material Editor docs

Open `editor/material-editor/index.html`.

## Regenerate Tutorials screenshots (per-lesson shots)

From a built editor (`VirtualEditor.csproj`, x64 Debug):

```text
cd <VirtualEditor.exe directory>
VirtualEditor.exe --docs-capture tutorials --out C:\GameProjects\docs\assets\tutorials\shots --project C:\GameProjects\YProject --settle-frames 90
powershell -File C:\GameProjects\docs\_generate_tutorials.ps1
```

Reads `tutorial-meshes.json` / `tutorial-shots.json`, compiles V3D props, stages each lesson scene, frames the camera, and writes unique PNGs under `docs/assets/tutorials/shots/`.

## Regenerate Editor Hub screenshots (General Guide)

```text
cd <VirtualEditor.exe directory>
VirtualEditor.exe --docs-capture editor-hub --out C:\GameProjects\docs\assets\editor\editor-hub --project C:\GameProjects\YProject --settle-frames 180
powershell -File C:\GameProjects\docs\_generate_guide.ps1
```

## Regenerate S3DEditor screenshots

```text
cd <VirtualEditor.exe directory>
VirtualEditor.exe --docs-capture s3d-editor --out C:\GameProjects\docs\assets\editor\s3d-editor --project C:\GameProjects\YProject --settle-frames 60
powershell -File C:\GameProjects\docs\_generate_s3d_docs.ps1
```

## Regenerate Material Editor screenshots

```text
cd <VirtualEditor.exe directory>
VirtualEditor.exe --docs-capture material-editor --out C:\GameProjects\docs\assets\editor\material-editor --project C:\GameProjects\YProject --settle-frames 60
powershell -File C:\GameProjects\docs\_generate_material_docs.ps1
```

Node UI captures and `nodes-catalog.json` are produced during capture; `_generate_material_docs.ps1` calls `_generate_material_node_pages.ps1` for per-category node reference pages.
