# Builds _api_ref_data.ps1 from _api_ref_dump.txt + embedded META
$ErrorActionPreference = "Stop"
$Root = "C:\GameProjects\docs"
$DumpPath = Join-Path $Root "_api_ref_dump.txt"
$OutPath = Join-Path $Root "_api_ref_data.ps1"

$Meta = @(
  @{ Id='idynamicproperties'; TypeName='IDynamicProperties'; Namespace='Virtual3D.UI'; Inherits=$null; InheritsHref=$null; Lead='Interface for editor property visibility.' }
  @{ Id='gameobject'; TypeName='GameObject'; Namespace='Virtual3D.World'; Inherits='IDynamicProperties'; InheritsHref='idynamicproperties.html'; Lead='Abstract base for scene and UI objects with 2D transforms, hierarchy, and lifecycle hooks.' }
  @{ Id='graphnode'; TypeName='GraphNode'; Namespace='Virtual3D.World'; Inherits='GameObject'; InheritsHref='gameobject.html'; Lead='3D scene node with transforms, components, tags, physics setup, and play/render lifecycle.' }
  @{ Id='gamenode'; TypeName='GameNode'; Namespace='Virtual3D.World'; Inherits='GraphNode'; InheritsHref='graphnode.html'; Lead='Gameplay entity base: mesh helpers, orientation, raycasts, motion, and physics impulses.' }
  @{ Id='renderkind'; TypeName='RenderKind'; Namespace='Virtual3D.World'; Inherits=$null; InheritsHref=$null; Lead='Per-node render path selection.' }
  @{ Id='transformspace'; TypeName='TransformSpace'; Namespace='Virtual3D.World'; Inherits=$null; InheritsHref=$null; Lead='Local vs world space for transform helpers.' }
  @{ Id='physicstype'; TypeName='PhysicsType'; Namespace='Virtual3D.World'; Inherits=$null; InheritsHref=$null; Lead='Collision shape kind for GraphNode physics.' }
  @{ Id='cameracomponent'; TypeName='CameraComponent'; Namespace='Virtual3D.World'; Inherits='NodeComponent'; InheritsHref='nodecomponent.html'; Lead='Perspective camera component with optional depth of field.' }
  @{ Id='gamelight3d'; TypeName='GameLight3D'; Namespace='Virtual3D.World'; Inherits='NodeComponent'; InheritsHref='nodecomponent.html'; Lead='Point, directional, or spot light with shadows and volumetric options.' }
  @{ Id='light3dtype'; TypeName='Light3DType'; Namespace='Virtual3D.World'; Inherits=$null; InheritsHref=$null; Lead='Light kinds for GameLight3D.' }
  @{ Id='prefabgen'; TypeName='PrefabGen'; Namespace='Virtual3D.World'; Inherits=$null; InheritsHref=$null; Lead='Static factories for primitive mesh GraphNodes.' }
  @{ Id='nodecomponent'; TypeName='NodeComponent'; Namespace='Virtual3D.World'; Inherits='GameObject'; InheritsHref='gameobject.html'; Lead='Attachable component base with update/render hooks and render queue.' }
  @{ Id='renderqueue'; TypeName='RenderQueue'; Namespace='Virtual3D.World'; Inherits=$null; InheritsHref=$null; Lead='Opaque vs transparent draw queue.' }
  @{ Id='staticmeshcomponent'; TypeName='StaticMeshComponent'; Namespace='Virtual3D.World'; Inherits='NodeComponent'; InheritsHref='nodecomponent.html'; Lead='Static mesh and material on a GraphNode.' }
  @{ Id='skeletalmeshcomponent'; TypeName='SkeletalMeshComponent'; Namespace='Virtual3D.World'; Inherits='NodeComponent'; InheritsHref='nodecomponent.html'; Lead='Skinned mesh with bone matrices.' }
  @{ Id='animatorcomponent'; TypeName='AnimatorComponent'; Namespace='Virtual3D.World'; Inherits='NodeComponent'; InheritsHref='nodecomponent.html'; Lead='Named clip playback onto skeletal bone nodes.' }
  @{ Id='blendspacecomponent'; TypeName='BlendSpaceComponent'; Namespace='Virtual3D.World'; Inherits='NodeComponent'; InheritsHref='nodecomponent.html'; Lead='2D blend-space sampler for skeletal animation.' }
  @{ Id='channel'; TypeName='Channel'; Namespace='Virtual3D.Audio'; Inherits=$null; InheritsHref=$null; Lead='OpenAL playback channel returned by CurrentScene sound APIs.' }
  @{ Id='currentscene'; TypeName='CurrentScene'; Namespace='Virtual3D.World'; Inherits=$null; InheritsHref=$null; Lead='Static facade for the bound GameGraph, camera, queries, spawn, FX, and audio.' }
  @{ Id='gameinput'; TypeName='GameInput'; Namespace='Virtual3D.Input'; Inherits=$null; InheritsHref=$null; Lead='Low-level keys, buttons, axes, actions, and frame time.' }
  @{ Id='inputtype'; TypeName='InputType'; Namespace='Virtual3D.Input'; Inherits=$null; InheritsHref=$null; Lead='Nested GameInput device type.' }
  @{ Id='currentinput'; TypeName='CurrentInput'; Namespace='Virtual3D.Input'; Inherits=$null; InheritsHref=$null; Lead='Thin preferred input facade over GameInput and CurrentScene picking.' }
  @{ Id='raycasthit'; TypeName='RayCastHit'; Namespace='Virtual3D.World'; Inherits=$null; InheritsHref=$null; Lead='Result of scene and GameNode raycasts.' }
  @{ Id='particlefxnode'; TypeName='ParticleFXNode'; Namespace='Virtual3D.World'; Inherits='GameNode'; InheritsHref='gamenode.html'; Lead='Hosts a *.particlefx.json asset in the scene graph.' }
  @{ Id='particleeffectinstance'; TypeName='ParticleEffectInstance'; Namespace='Virtual3D.Draw.Particles'; Inherits='GameNode'; InheritsHref='gamenode.html'; Lead='Runtime particle FX instance with playback and graph helpers.' }
  @{ Id='particlefxplaybackmode'; TypeName='ParticleFxPlaybackMode'; Namespace='Virtual3D.Draw'; Inherits=$null; InheritsHref=$null; Lead='Once vs loop playback for ParticleEffectInstance.' }
  @{ Id='particlefxscenebeginmode'; TypeName='ParticleFxSceneBeginMode'; Namespace='Virtual3D.Draw'; Inherits=$null; InheritsHref=$null; Lead='Auto-begin vs wait on scene play.' }
  @{ Id='resourcemanager'; TypeName='ResourceManager'; Namespace='Virtual3D.Core'; Inherits=$null; InheritsHref=$null; Lead='Script-facing load and path helpers for models, materials, textures, scenes, and FX.' }
  @{ Id='usermaterial'; TypeName='UserMaterial'; Namespace='Virtual3D.Draw'; Inherits='Material'; InheritsHref='material.html'; Lead='Graph-exported / Vulkan user material.' }
  @{ Id='material'; TypeName='Material'; Namespace='Virtual3D.Draw'; Inherits=$null; InheritsHref=$null; Lead='Abstract material base with apply/bind hooks.' }
  @{ Id='materialpbr'; TypeName='MaterialPBR'; Namespace='Virtual3D.Draw'; Inherits='Material'; InheritsHref='material.html'; Lead='Standard PBR material with maps and skeletal bones.' }
  @{ Id='scenescheduler'; TypeName='SceneScheduler'; Namespace='Virtual3D.World'; Inherits=$null; InheritsHref=$null; Lead='Delayed invokes, tweens, and named cooldowns.' }
  @{ Id='debugdraw'; TypeName='DebugDraw'; Namespace='Virtual3D.World'; Inherits=$null; InheritsHref=$null; Lead='Temporary world overlay primitives for debugging.' }
  @{ Id='gamemaths'; TypeName='GameMaths'; Namespace='Virtual3D.Core'; Inherits=$null; InheritsHref=$null; Lead='Remap, damp, angles, and intersection helpers.' }
  @{ Id='gamerandom'; TypeName='GameRandom'; Namespace='Virtual3D.Core'; Inherits=$null; InheritsHref=$null; Lead='Seeded gameplay random helpers.' }
  @{ Id='showineditorattribute'; TypeName='ShowInEditorAttribute'; Namespace='Virtual3D.UI'; Inherits=$null; InheritsHref=$null; Lead='Expose a property in the inspector.' }
  @{ Id='userpropertyattribute'; TypeName='UserPropertyAttribute'; Namespace='Virtual3D.UI'; Inherits=$null; InheritsHref=$null; Lead='Mark a property as user-facing.' }
  @{ Id='hideineditorattribute'; TypeName='HideInEditorAttribute'; Namespace='Virtual3D.UI'; Inherits=$null; InheritsHref=$null; Lead='Hide a property from the inspector.' }
  @{ Id='rangeattribute'; TypeName='RangeAttribute'; Namespace='Virtual3D.UI'; Inherits=$null; InheritsHref=$null; Lead='Numeric min/max range for editor widgets.' }
  @{ Id='ieditorwindow'; TypeName='IEditorWindow'; Namespace='Virtual3D.UI'; Inherits='IWindow'; InheritsHref='iwindow.html'; Lead='Editor plugin window base (concrete class; I prefix is historical).' }
  @{ Id='iwindow'; TypeName='IWindow'; Namespace='Virtual3D.UI'; Inherits='UIControl'; InheritsHref=$null; Lead='Tool window chrome, docking, and content root for editor and game UI.' }
  @{ Id='dialogs'; TypeName='Dialogs'; Namespace='Virtual3D.UI'; Inherits=$null; InheritsHref=$null; Lead='FileBrowser, FolderBrowser, and IMessageBox show APIs.' }
)

function Esc([string]$s) { if ($null -eq $s) { return '' }; return ($s -replace "'","''") }

function KindNorm([string]$k) {
  switch ($k.ToLower()) {
    'prop' { 'property' }
    'property' { 'property' }
    'method' { 'method' }
    'enum' { 'enum' }
    'enumval' { 'enum' }
    'ctor' { 'ctor' }
    'constructor' { 'ctor' }
    'field' { 'field' }
    'const' { 'const' }
    'protected' { 'protected' }
    default { $k.ToLower() }
  }
}

function DescribeParam([string]$name, [string]$typ, $default) {
  $n = $name.TrimStart('@')
  $map = @{
    'dt' = 'Frame delta time in seconds.'
    'deltaTime' = 'Frame delta time in seconds.'
    'seconds' = 'Delay or duration in seconds.'
    'duration' = 'Duration in seconds.'
    'durationSeconds' = 'Duration in seconds.'
    'space' = 'TransformSpace.Local treats input in local axes; World uses world axes.'
    'target' = 'Target GraphNode / actor.'
    'newParent' = 'New parent node to attach under.'
    'child' = 'Child object to reparent or remove.'
    'childNode' = 'Child GraphNode.'
    'component' = 'Component instance.'
    'tag' = 'Gameplay tag string (trimmed; compared case-insensitively).'
    'name' = 'Object, clip, action, cooldown, or asset name.'
    'path' = 'Asset path (project-relative or absolute).'
    'relativePath' = 'Project-relative asset path.'
    'modelPath' = 'Path to an imported model asset.'
    'fxAssetPath' = 'Path to a *.particlefx.json document.'
    'blendSpacePath' = 'Path to a blend-space JSON asset.'
    'scenePath' = 'Path to a .scene file.'
    'propertyName' = 'Property name used by the inspector filter.'
    'direction' = 'Direction vector (normalized when used as a facing).'
    'worldTarget' = 'World-space target position.'
    'worldPosition' = 'World-space position.'
    'worldEnd' = 'World-space end point of the cast segment.'
    'worldAxis' = 'World-space rotation axis.'
    'worldDirection' = 'World-space direction.'
    'worldRotation' = 'World-space rotation.'
    'worldUp' = 'World up hint for roll when looking at a target.'
    'localOffset' = 'Offset in the target node local space, transformed to world.'
    'localAxis' = 'Axis expressed in this node local space.'
    'twistReference' = 'Optional vector that resolves roll around the aligned axis.'
    'position' = 'Position (local or world depending on the API).'
    'vector' = 'Free vector (scaled; no translation).'
    'normal' = 'Surface normal (uses inverse-transpose when transforming).'
    'maxDistance' = 'Maximum cast, travel, or audio attenuation distance.'
    'maxDistanceThisFrame' = 'Maximum distance to move this frame.'
    'maxRadiansThisFrame' = 'Maximum rotation angle this frame (radians).'
    'yawRadiansDelta' = 'Yaw delta this frame in radians.'
    'distance' = 'Distance along the ray, orbit radius, or translation length.'
    'height' = 'Height offset (often along world +Y).'
    'offset' = 'Extra offset applied after a hit (often along +Y).'
    'probeDistance' = 'Short downward probe distance for grounding checks.'
    'smoothing' = 'Exponential damp factor; higher settles faster.'
    'impulse' = 'Linear impulse to apply.'
    'force' = 'Continuous force to apply.'
    'torque' = 'Torque to apply.'
    'angularImpulse' = 'Angular impulse to apply.'
    'action' = 'Callback invoked when the timer or tween completes / fires.'
    'onComplete' = 'Optional completion callback (tween finished, or file path / null when cancelled).'
    'onStep' = 'Per-frame callback receiving eased 0..1 progress.'
    'ease' = 'Optional easing function mapping 0..1 to 0..1.'
    'from' = 'Segment / ray start.'
    'to' = 'Segment end.'
    'origin' = 'Ray or probe origin.'
    'ends' = 'Parallel array of segment end points.'
    'starts' = 'Parallel array of segment start points.'
    'ignoreNodes' = 'Nodes excluded from the query (and optionally their subtrees).'
    'ignoreSubtrees' = 'When true, also ignore descendants of ignoreNodes.'
    'screenPosition' = 'Viewport / screen pixel position.'
    'radius' = 'Sphere or search radius.'
    'halfExtents' = 'Axis-aligned box half-size.'
    'center' = 'World-space center.'
    'graph' = 'Target GameGraph to bind or load into.'
    'camera' = 'CameraComponent to bind as ActiveCamera.'
    'volume' = 'Playback volume (typically 0..1+).'
    'amplitude' = 'Shake strength.'
    'keepWorld' = 'When true, preserve world transform across reparent.'
    'addAsSceneRoot' = 'When true, Detach adds the node as a scene root.'
    'preserveWorldTransform' = 'When true, keep world transform after reparent.'
    'recursive' = 'Search nested children when true.'
    'autoBegin' = 'When true, begin FX playback immediately after spawn.'
    'particles' = 'ParticleSystemManager used to register GPU emitters.'
    'material' = 'Material applied recursively to mesh components.'
    'parentMatrix' = 'Parent world matrix used to recompute this node WorldMatrix.'
    'delta' = 'Translation delta this call.'
    'radians' = 'Rotation angle in radians.'
    'size' = 'Primitive size (edge length or plane extent).'
    'segments' = 'Longitude / radial segment count.'
    'rings' = 'Latitude / height ring count.'
    'rMajor' = 'Torus major radius.'
    'rMinor' = 'Torus minor radius.'
    'radialSegments' = 'Segments around the torus major circle.'
    'tubularSegments' = 'Segments around the torus tube.'
    'width' = 'Width dimension.'
    'baseName' = 'Preferred name before uniqueness suffixes.'
    'existingNames' = 'Names already in use.'
    'args' = 'Frame event arguments from the host loop.'
    'renderer' = 'Draw2D or game renderer used for the call.'
    'viewCenter' = 'Editor view center in world/UI space.'
    'iconSize' = 'Editor icon size in pixels.'
    'isSelected' = 'True when the object is the editor selection.'
    'hit' = 'Out parameter receiving the RayCastHit.'
    'jobId' = 'Scheduler job id returned by InvokeAfter / Tween.'
    'axisName' = 'Named axis such as Horizontal, Vertical, LookX.'
    'actionName' = 'Named action such as Jump, Fire, Interact.'
    'button' = 'Mouse button index.'
    'key' = 'Keyboard key.'
    'color' = 'RGBA color; null uses DebugDraw default.'
    'length' = 'Ray draw length.'
    'ui' = 'GameUI that hosts the floating dialog.'
    'options' = 'Browser options (title, filter, MemoryKey, initial path).'
    'message' = 'Body text for the message box.'
    'title' = 'Window or dialog title.'
    'menuPath' = 'Main-menu path for IEditorWindow registration.'
    'pluginType' = 'Concrete IEditorWindow subclass Type.'
    'min' = 'Inclusive lower bound.'
    'max' = 'Inclusive upper bound.'
    'value' = 'Input value to remap or ease.'
    'inMin' = 'Input range minimum.'
    'inMax' = 'Input range maximum.'
    'outMin' = 'Output range minimum.'
    'outMax' = 'Output range maximum.'
    'current' = 'Current value before damping.'
    'probability01' = 'Probability in [0,1].'
    'halfAngleRadians' = 'Cone half-angle in radians.'
    'list' = 'In-place shuffle target.'
    'shader' = 'Optional GL shader; null uses built-in defaults where applicable.'
    'shaderBound' = 'Optional shader bound while importing a model.'
    'context' = 'Log context string when asserting the scene is bound.'
  }
  if ($map.ContainsKey($n)) { return $map[$n] }
  # Type-based fallbacks
  if ($typ -match 'TransformSpace') { return 'Local vs world space for this call.' }
  if ($typ -match 'Action<') { return 'Callback invoked by this API.' }
  if ($typ -match 'Action$' -and $n -notmatch 'raction') { return 'Callback with no arguments.' }
  if ($typ -match 'IEnumerable') { return "Sequence of $($typ -replace 'IEnumerable<|>','') values." }
  if ($default) { return "Optional; defaults to $default." }
  # Readable name fallback
  $words = [regex]::Replace($n, '([a-z])([A-Z])', '$1 $2').ToLower()
  return "The $words."
}

function ParseParams([string]$sig) {
  $m = [regex]::Match($sig, '\((.*)\)\s*(?:where\b.*)?$')
  if (-not $m.Success) { return @() }
  $inner = $m.Groups[1].Value.Trim()
  if (-not $inner) { return @() }
  $parts = New-Object System.Collections.Generic.List[string]
  $depth = 0; $cur = New-Object System.Text.StringBuilder
  foreach ($ch in $inner.ToCharArray()) {
    if ($ch -eq '<') { $depth++; [void]$cur.Append($ch) }
    elseif ($ch -eq '>') { $depth--; [void]$cur.Append($ch) }
    elseif ($ch -eq ',' -and $depth -eq 0) { $parts.Add($cur.ToString().Trim()); $cur.Clear() | Out-Null }
    else { [void]$cur.Append($ch) }
  }
  if ($cur.Length -gt 0) { $parts.Add($cur.ToString().Trim()) }
  $params = @()
  foreach ($p in $parts) {
    if (-not $p) { continue }
    $default = $null; $body = $p
    if ($p -match '=') {
      $idx = $p.LastIndexOf('=')
      $body = $p.Substring(0, $idx).Trim()
      $default = $p.Substring($idx + 1).Trim()
    }
    $mod = ''
    if ($body -match '^(out|ref|in|params)\s+') {
      $mod = $Matches[1]
      $body = $body -replace '^(out|ref|in|params)\s+',''
    }
    $tokens = $body -split '\s+'
    if ($tokens.Count -lt 2) { continue }
    $name = $tokens[-1].Trim(',')
    $typ = ($tokens[0..($tokens.Count-2)] -join ' ')
    if ($mod) { $typ = "$mod $typ" }
    $desc = DescribeParam $name $typ $default
    $params += @{ Name=$name; Type=$typ; Default=$default; Desc=$desc }
  }
  return $params
}

$byType = @{}
Get-Content $DumpPath | ForEach-Object {
  $line = $_.Trim()
  if (-not $line -or $line.StartsWith('#')) { return }
  $parts = $line.Split('|', 5)
  if ($parts.Count -lt 5) { return }
  $typ = $parts[0]; $kind = KindNorm $parts[1]; $name = $parts[2]; $sig = $parts[3]; $summary = $parts[4]
  if ($typ -eq 'Dialogs') { } # keep dotted names
  $prefix = ''
  if ($kind -eq 'protected') { $prefix = 'protected ' }
  elseif ($sig -notmatch '^(public|protected|static|abstract)\b') { $prefix = 'public ' }
  $entry = @{
    Kind = $kind
    Name = $name
    Sig = ($prefix + $sig)
    Summary = $summary
    Params = @(if ($kind -in @('method','ctor','protected')) { ParseParams $sig } else { @() })
  }
  if (-not $byType.ContainsKey($typ)) { $byType[$typ] = New-Object System.Collections.Generic.List[object] }
  $byType[$typ].Add($entry)
}

$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine('# Auto-generated API reference data. Dot-sourced by _generate_api_ref.ps1')
[void]$sb.AppendLine('# ASCII-only. Rebuild via _build_api_ref_data.ps1')
[void]$sb.AppendLine('$ApiTypes = @(')

foreach ($t in $Meta) {
  $ms = if ($byType.ContainsKey($t.TypeName)) { $byType[$t.TypeName] } else { @() }
  [void]$sb.AppendLine('  @{')
  [void]$sb.AppendLine("    Id = '$($t.Id)'")
  [void]$sb.AppendLine("    TypeName = '$($t.TypeName)'")
  [void]$sb.AppendLine("    Namespace = '$($t.Namespace)'")
  if ($t.Inherits) {
    [void]$sb.AppendLine("    Inherits = '$($t.Inherits)'")
    if ($t.InheritsHref) { [void]$sb.AppendLine("    InheritsHref = '$($t.InheritsHref)'") }
    else { [void]$sb.AppendLine('    InheritsHref = $null') }
  } else {
    [void]$sb.AppendLine('    Inherits = $null')
    [void]$sb.AppendLine('    InheritsHref = $null')
  }
  [void]$sb.AppendLine("    Lead = '$(Esc $t.Lead)'")
  [void]$sb.AppendLine('    Members = @(')
  foreach ($m in $ms) {
    [void]$sb.AppendLine('    @{')
    [void]$sb.AppendLine("      Kind = '$($m.Kind)'")
    [void]$sb.AppendLine("      Name = '$(Esc $m.Name)'")
    [void]$sb.AppendLine("      Sig = '$(Esc $m.Sig)'")
    [void]$sb.AppendLine("      Summary = '$(Esc $m.Summary)'")
    if ($m.Params -and $m.Params.Count -gt 0) {
      [void]$sb.AppendLine('      Params = @(')
      foreach ($p in $m.Params) {
        $d = if ($null -eq $p.Default) { '$null' } else { "'$(Esc $p.Default)'" }
        [void]$sb.AppendLine("        @{ Name = '$(Esc $p.Name)'; Type = '$(Esc $p.Type)'; Default = $d; Desc = '$(Esc $p.Desc)' }")
      }
      [void]$sb.AppendLine('      )')
    } else {
      [void]$sb.AppendLine('      Params = @()')
    }
    [void]$sb.AppendLine('    }')
  }
  [void]$sb.AppendLine('    )')
  [void]$sb.AppendLine('  }')
  Write-Output ("{0,4} {1}" -f $ms.Count, $t.TypeName)
}

[void]$sb.AppendLine(')')
$utf8 = New-Object System.Text.UTF8Encoding $true
[System.IO.File]::WriteAllText($OutPath, $sb.ToString(), $utf8)
Write-Output "wrote $OutPath"
