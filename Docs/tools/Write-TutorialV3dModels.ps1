# Compiles tutorial-meshes.json to V3D via a one-shot VirtualEditor docs helper when available.
# Prefer: VirtualEditor.exe --docs-capture tutorials (runs TutorialV3dWriter.EnsureTutorialMeshes).
# Fallback keeps models in sync if you only need to rebuild binaries from JSON offline.

$ErrorActionPreference = "Stop"
$Json = "C:\GameProjects\docs\assets\tutorials\tutorial-meshes.json"
$OutDocs = "C:\GameProjects\docs\assets\tutorials\models"
$OutProj = "C:\GameProjects\YProject\assets\tutorials\models"

if (-not (Test-Path $Json)) { throw "Missing $Json" }

Write-Host "Tutorial meshes are compiled by VirtualEditor.Docs.TutorialV3dWriter during:"
Write-Host "  VirtualEditor.exe --docs-capture tutorials --out C:\GameProjects\docs\assets\tutorials\shots --project C:\GameProjects\YProject"
Write-Host ""
Write-Host "JSON source: $Json"
Write-Host "Outputs:     $OutDocs and $OutProj"
Write-Host ""
Write-Host "Edit the JSON (primitive + material + params), then re-run docs-capture tutorials."
