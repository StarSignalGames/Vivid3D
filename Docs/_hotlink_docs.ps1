# Hotlink common type names in already-generated HTML under api/ and editor/.
# Avoid lookbehind (catastrophic on large HTML). Skip already-linked code.
$ErrorActionPreference = "Stop"
$Root = "C:\GameProjects\docs"

$TypeMap = [ordered]@{
  'SkeletalMeshComponent' = 'skeletalmeshcomponent.html'
  'StaticMeshComponent'   = 'staticmeshcomponent.html'
  'CameraComponent'       = 'cameracomponent.html'
  'ParticleFXNode'        = 'particlefxnode.html'
  'ResourceManager'       = 'resourcemanager.html'
  'IEditorWindow'         = 'ieditorwindow.html'
  'TransformSpace'        = 'transformspace.html'
  'SceneScheduler'        = 'scenescheduler.html'
  'NodeComponent'         = 'nodecomponent.html'
  'CurrentScene'          = 'currentscene.html'
  'CurrentInput'          = 'currentinput.html'
  'UserMaterial'          = 'usermaterial.html'
  'MaterialPBR'           = 'materialpbr.html'
  'GameLight3D'           = 'gamelight3d.html'
  'PhysicsType'           = 'physicstype.html'
  'RayCastHit'            = 'raycasthit.html'
  'GameObject'            = 'gameobject.html'
  'GraphNode'             = 'graphnode.html'
  'GameNode'              = 'gamenode.html'
  'PrefabGen'             = 'prefabgen.html'
  'GameInput'             = 'gameinput.html'
  'GameMaths'             = 'gamemaths.html'
  'GameRandom'            = 'gamerandom.html'
  'DebugDraw'             = 'debugdraw.html'
  'IWindow'               = 'iwindow.html'
}

function Get-RefHref([string]$filePath, [string]$htmlName) {
  $rel = $filePath.Substring($Root.Length).TrimStart('\','/')
  if ($rel -match '(?i)^api[\\/]ref[\\/]') { return $htmlName }
  if ($rel -match '(?i)^api[\\/]gui[\\/]') { return "../ref/$htmlName" }
  if ($rel -match '(?i)^api[\\/]') { return "ref/$htmlName" }
  if ($rel -match '(?i)^editor[\\/].+[\\/]') { return "../../api/ref/$htmlName" }
  if ($rel -match '(?i)^editor[\\/]') { return "../api/ref/$htmlName" }
  return "api/ref/$htmlName"
}

function Hotlink-File([string]$path) {
  $html = [System.IO.File]::ReadAllText($path)
  $orig = $html
  foreach ($typeName in $TypeMap.Keys) {
    $href = Get-RefHref $path $TypeMap[$typeName]
    $needle = "<code class=`"inline`">$typeName</code>"
    $replacement = "<a href=`"$href`"><code class=`"inline`">$typeName</code></a>"
    $sb = New-Object System.Text.StringBuilder
    $i = 0
    while ($i -lt $html.Length) {
      $idx = $html.IndexOf($needle, $i, [StringComparison]::Ordinal)
      if ($idx -lt 0) {
        [void]$sb.Append($html.Substring($i))
        break
      }
      [void]$sb.Append($html.Substring($i, $idx - $i))
      # Skip if immediately preceded by closing of <a ...> wrapper: look for '<a href="' within 80 chars before, without '</a>'
      $start = [Math]::Max(0, $idx - 80)
      $before = $html.Substring($start, $idx - $start)
      $already = ($before -match '<a\s[^>]*>\s*$')
      if ($already) {
        [void]$sb.Append($needle)
      } else {
        [void]$sb.Append($replacement)
      }
      $i = $idx + $needle.Length
    }
    $html = $sb.ToString()
  }
  if ($html -ne $orig) {
    $utf8 = New-Object System.Text.UTF8Encoding $true
    [System.IO.File]::WriteAllText($path, $html, $utf8)
    return $true
  }
  return $false
}

# Prefer api cheat sheets + editor hubs; skip huge material node catalogs if present
$files = @()
$files += Get-ChildItem -Path (Join-Path $Root "api") -Filter "*.html" -Recurse -File
$files += Get-ChildItem -Path (Join-Path $Root "editor") -Filter "*.html" -File
$files += Get-ChildItem -Path (Join-Path $Root "editor\s3d-editor") -Filter "*.html" -File -ErrorAction SilentlyContinue
$files += Get-ChildItem -Path (Join-Path $Root "editor\material-editor") -Filter "*.html" -File -ErrorAction SilentlyContinue |
  Where-Object { $_.Name -notlike 'nodes-*.html' }

$n = 0
foreach ($f in $files) {
  if (Hotlink-File $f.FullName) {
    Write-Output ("hotlinked " + $f.FullName.Substring($Root.Length))
    $n++
  }
}
Write-Output "done ($n files updated)"
