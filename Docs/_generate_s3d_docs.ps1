# Generates detailed S3DEditor docs from code-verified feature inventory (ASCII only).
$ErrorActionPreference = "Stop"
$Root = "C:\GameProjects\docs"
$Utf8 = New-Object System.Text.UTF8Encoding $true
$Img = "../../assets/editor/s3d-editor"

function Nav([string]$active) {
@"
<nav class="nav-section">
  <h3>Start</h3>
  <a href="../../index.html" data-search="home">Home</a>
  <a href="../../updates/index.html" data-search="updates changelog whats new">Updates Info</a>
  <a href="../index.html" data-search="editor">Editor overview</a>
  <a href="../hub.html" data-search="hub">Editor Hub</a>
</nav>
<nav class="nav-section">
  <h3>3D Scene Editor</h3>
  <a href="index.html" data-search="overview"$(if($active -eq 'index'){' class="active"'})>Overview</a>
  <a href="toolbar.html" data-search="toolbar gizmo"$(if($active -eq 'toolbar'){' class="active"'})>Toolbar</a>
  <a href="menus.html" data-search="menus file create"$(if($active -eq 'menus'){' class="active"'})>Menus</a>
</nav>
<nav class="nav-section">
  <h3>Workspace panels</h3>
  <a href="scene-view.html" data-search="viewport camera play"$(if($active -eq 'view'){' class="active"'})>Scene View</a>
  <a href="scene-graph.html" data-search="hierarchy drop"$(if($active -eq 'graph'){' class="active"'})>Scene Graph</a>
  <a href="properties.html" data-search="inspector properties"$(if($active -eq 'props'){' class="active"'})>Properties</a>
  <a href="content-browser.html" data-search="content browser assets"$(if($active -eq 'content'){' class="active"'})>Content Browser</a>
  <a href="console.html" data-search="console log"$(if($active -eq 'console'){' class="active"'})>Console</a>
</nav>
<nav class="nav-section">
  <h3>Tools - settings</h3>
  <a href="render-settings.html" data-search="render settings vsm"$(if($active -eq 'render'){' class="active"'})>Render Settings</a>
  <a href="global-settings.html" data-search="global settings hdr"$(if($active -eq 'global'){' class="active"'})>Global Settings</a>
  <a href="post-processes.html" data-search="post processes effects"$(if($active -eq 'post'){' class="active"'})>Post Processes</a>
  <a href="scene-settings.html" data-search="scene settings graph"$(if($active -eq 'scene-settings'){' class="active"'})>Scene Settings</a>
  <a href="gui-settings.html" data-search="gui settings theme font"$(if($active -eq 'gui-settings'){' class="active"'})>GUI Settings</a>
</nav>
<nav class="nav-section">
  <h3>Tools - windows</h3>
  <a href="lightmapper.html" data-search="lightmapper bake"$(if($active -eq 'light'){' class="active"'})>Lightmapper</a>
  <a href="csg-tools.html" data-search="csg boolean"$(if($active -eq 'csg'){' class="active"'})>CSG Tools</a>
  <a href="blend-space.html" data-search="blend space animation"$(if($active -eq 'blend'){' class="active"'})>Blend Space</a>
  <a href="navigation.html" data-search="navigation bake"$(if($active -eq 'nav'){' class="active"'})>Navigation</a>
  <a href="terrain-tools.html" data-search="terrain brush paint"$(if($active -eq 'terrain'){' class="active"'})>Terrain Tools</a>
</nav>
<nav class="nav-section">
  <h3>Editors</h3>
  <a href="cinematic-editor.html" data-search="cinematic timeline cine markers"$(if($active -eq 'cine'){' class="active"'})>Cinematic Editor</a>
  <a href="conversation-editor.html" data-search="conversation dialog conv"$(if($active -eq 'conv'){' class="active"'})>Conversation Editor</a>
  <a href="event-editor.html" data-search="event actions event"$(if($active -eq 'event'){' class="active"'})>Event Editor</a>
</nav>
<nav class="nav-section">
  <h3>Create / Fun</h3>
  <a href="create-terrain.html" data-search="flat heightmap noise terrain"$(if($active -eq 'create-terrain'){' class="active"'})>Create Terrain</a>
  <a href="internet-radio.html" data-search="internet radio"$(if($active -eq 'radio'){' class="active"'})>Internet Radio</a>
  <a href="nes-player.html" data-search="nes player rom"$(if($active -eq 'nes'){' class="active"'})>NES Player</a>
</nav>
<nav class="nav-section">
  <h3>Also</h3>
  <a href="../../tutorials/index.html" data-search="tutorials">Tutorials</a>
  <a href="../../gems/index.html" data-search="gems">Gems</a>
  <a href="../../guide/index.html" data-search="general guide">General Guide</a>
  <a href="../../api/index.html" data-search="api">C# API</a>
  <a href="../../api/gui/editor.html" data-search="ieditorwindow">Editor windows API</a>
</nav>
"@
}

function Page([string]$title, [string]$crumb, [string]$active, [string]$body) {
  $nav = Nav $active
@"
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <title>$title - Virtual3D</title>
  <link rel="preconnect" href="https://fonts.googleapis.com" />
  <link rel="preconnect" href="https://fonts.gstatic.com" crossorigin />
  <link href="https://fonts.googleapis.com/css2?family=JetBrains+Mono:wght@400;500&family=Outfit:wght@400;500;600;700&display=swap" rel="stylesheet" />
  <link rel="stylesheet" href="../../assets/site.css" />
</head>
<body>
  <button class="mobile-toggle" id="nav-toggle" type="button">Menu</button>
  <div class="shell">
    <aside class="sidebar">
      <a class="brand" href="../../index.html">
        <div class="brand-mark" aria-hidden="true"></div>
        <div class="brand-text"><strong>Virtual3D</strong><span>Documentation</span></div>
      </a>
      <input class="search" id="doc-search" type="search" placeholder="Filter pages..." autocomplete="off" />
      $nav
    </aside>
    <main class="main">
      <div class="topbar"><div class="crumbs">$crumb</div></div>
      $body
    </main>
  </div>
  <script src="../../assets/site.js"></script>
</body>
</html>
"@
}

$B = '<a href="../../index.html">Docs</a><span class="sep">/</span><a href="../index.html">Editor</a><span class="sep">/</span><a href="index.html">3D Scene Editor</a>'

$pages = @{}

$pages["index.html"] = Page "3D Scene Editor" $B "index" @"
<h1>3D Scene Editor</h1>
<p class="lead"><code class="inline">S3DEditor</code> authors 3D scenes: docked workspace panels, Tools settings/windows, and Editors (cinematic, conversation, events).</p>
<figure class="doc-figure">
  <img src="$Img/overview.png" alt="S3DEditor overview" width="1600" height="900" />
  <figcaption>Default dock layout (menu, toolbar, Scene Graph, Scene View, Properties, Content Browser).</figcaption>
</figure>
<h2>Layout</h2>
<div class="layout-map">
  <div><strong>Menu</strong> -- File, Create, Node, View, Windows, Tools, Editors, Fun, Plugins</div>
  <div><strong>Toolbar</strong> -- Transform, Mode, Snap, Camera, Playback</div>
  <div><strong>Left</strong> -- Scene Graph</div>
  <div><strong>Center</strong> -- 3D Scene View</div>
  <div><strong>Right</strong> -- Properties</div>
  <div><strong>Bottom tabs</strong> -- Content Browser, Console Output</div>
</div>
<h2>Chrome and panels</h2>
<div class="card-grid">
  <a class="card" href="toolbar.html"><h3>Toolbar</h3><p>Gizmos, modes, snap, camera, play.</p><div class="meta">chrome</div></a>
  <a class="card" href="menus.html"><h3>Menus</h3><p>Every menu command.</p><div class="meta">chrome</div></a>
  <a class="card" href="scene-view.html"><h3>Scene View</h3><p>Camera, pick, play, drop.</p><div class="meta">panel</div></a>
  <a class="card" href="scene-graph.html"><h3>Scene Graph</h3><p>Hierarchy, search, drop.</p><div class="meta">panel</div></a>
  <a class="card" href="properties.html"><h3>Properties</h3><p>Inspector and field types.</p><div class="meta">panel</div></a>
  <a class="card" href="content-browser.html"><h3>Content Browser</h3><p>Browse, filter, open, drag.</p><div class="meta">panel</div></a>
  <a class="card" href="console.html"><h3>Console</h3><p>Editor log output.</p><div class="meta">panel</div></a>
</div>
<h2>Tools - settings</h2>
<div class="card-grid">
  <a class="card" href="render-settings.html"><h3>Render Settings</h3><p>VSM, LOD, bloom, upscale, env.</p><div class="meta">Tools</div></a>
  <a class="card" href="global-settings.html"><h3>Global Settings</h3><p>Editor Display HDR.</p><div class="meta">Tools</div></a>
  <a class="card" href="post-processes.html"><h3>Post Processes</h3><p>Effect stack and presets.</p><div class="meta">Tools</div></a>
  <a class="card" href="scene-settings.html"><h3>Scene Settings</h3><p>Pin CurrentGraph in Properties.</p><div class="meta">Tools</div></a>
  <a class="card" href="gui-settings.html"><h3>GUI Settings</h3><p>Play theme and font.</p><div class="meta">Tools</div></a>
</div>
<h2>Tools - windows</h2>
<div class="card-grid">
  <a class="card" href="lightmapper.html"><h3>Lightmapper</h3><p>Bake quality and GI.</p><div class="meta">Tools</div></a>
  <a class="card" href="csg-tools.html"><h3>CSG Tools</h3><p>Boolean mesh ops.</p><div class="meta">Tools</div></a>
  <a class="card" href="blend-space.html"><h3>Blend Space</h3><p>2D blend animation.</p><div class="meta">Tools</div></a>
  <a class="card" href="navigation.html"><h3>Navigation</h3><p>Bake and influences.</p><div class="meta">Tools</div></a>
  <a class="card" href="terrain-tools.html"><h3>Terrain Tools</h3><p>Sculpt, paint, layers.</p><div class="meta">Tools</div></a>
</div>
<h2>Editors</h2>
<div class="card-grid">
  <a class="card" href="cinematic-editor.html"><h3>Cinematic Editor</h3><p>Timeline, cameras, audio, markers.</p><div class="meta">Editors</div></a>
  <a class="card" href="conversation-editor.html"><h3>Conversation Editor</h3><p>Dialog trees (.conv).</p><div class="meta">Editors</div></a>
  <a class="card" href="event-editor.html"><h3>Event Editor</h3><p>Action sequences (.event).</p><div class="meta">Editors</div></a>
</div>
<h2>Create / Fun</h2>
<div class="card-grid">
  <a class="card" href="create-terrain.html"><h3>Create Terrain</h3><p>Flat, height map, noise.</p><div class="meta">Create</div></a>
  <a class="card" href="internet-radio.html"><h3>Internet Radio</h3><p>Station list and playback.</p><div class="meta">Fun</div></a>
  <a class="card" href="nes-player.html"><h3>NES Player</h3><p>Load and play .nes ROMs.</p><div class="meta">Fun</div></a>
</div>
<p>Also see the index of Tools / Editors pages: <a href="dialogs.html">Tools and Editors catalog</a>.</p>
"@

$pages["toolbar.html"] = Page "Toolbar" "$B<span class='sep'>/</span><span>Toolbar</span>" "toolbar" @"
<h1>Toolbar</h1>
<p class="lead">Built in <code class="inline">S3DEditor.SetupChrome</code>. Height 36px under the menu. Groups: Transform, Mode, Snap, Camera, Playback.</p>
<figure class="doc-figure"><img src="$Img/toolbar.png" alt="Toolbar" /><figcaption>Full toolbar.</figcaption></figure>

<h2>Transform</h2>
<figure class="doc-figure tight"><img src="$Img/toolbar-transform.png" alt="Transform" /></figure>
<ul class="feature-list">
  <li><img class="icon" src="$Img/icon-omni.png" alt="" /><div><strong>Omni</strong><span>Sets <code class="inline">EditorGlobals.EditMode = ObjectEditMode.Omni</code> (combined gizmo).</span></div></li>
  <li><img class="icon" src="$Img/icon-translate.png" alt="" /><div><strong>Translate</strong><span><code class="inline">ObjectEditMode.Translate</code>.</span></div></li>
  <li><img class="icon" src="$Img/icon-rotate.png" alt="" /><div><strong>Rotate</strong><span><code class="inline">ObjectEditMode.Rotate</code>.</span></div></li>
  <li><img class="icon" src="$Img/icon-scale.png" alt="" /><div><strong>Scale</strong><span><code class="inline">ObjectEditMode.Scale</code>.</span></div></li>
</ul>

<h2>Mode</h2>
<figure class="doc-figure tight"><img src="$Img/toolbar-mode.png" alt="Mode" /></figure>
<table class="api-table">
  <tr><th>Control</th><th>Type</th><th>Writes</th></tr>
  <tr><td>Editor Mode</td><td><code>EnumSelector(EditorMode)</code></td><td>Scene / Terrain via <code>SetEditorMode</code> (Terrain shows Terrain Tools).</td></tr>
  <tr><td>Gizmo Space</td><td><code>EnumSelector(GizmoSpace)</code></td><td><code>EditorGlobals.SpaceMode</code> / <code>GizmoSpace</code> (Local / World / Camera).</td></tr>
  <tr><td>Select Mode</td><td><code>EnumSelector(SelectMode)</code></td><td><code>CurrentSelectMode</code> (Node / Mesh / Material); clears property pin.</td></tr>
</table>

<h2>Snap</h2>
<figure class="doc-figure tight"><img src="$Img/toolbar-snap.png" alt="Snap" /></figure>
<ul class="feature-list">
  <li><img class="icon" src="$Img/icon-translate-step.png" alt="" /><div><strong>Translate step</strong><span>Toggles <code class="inline">GizmoGlobals.TranslateStepMode</code>. RMB opens <code class="inline">IGizmoStepPopup</code>.</span></div></li>
  <li><img class="icon" src="$Img/icon-rotate-step.png" alt="" /><div><strong>Rotate step</strong><span>Toggles <code class="inline">GizmoGlobals.RotateStepMode</code>. RMB opens step popup.</span></div></li>
</ul>

<h2>Camera</h2>
<figure class="doc-figure tight"><img src="$Img/toolbar-camera.png" alt="Camera" /></figure>
<p><code class="inline">ISelector</code> labeled <strong>Game Cam</strong>. Items are cameras found in the scene plus None. Selection drives the active game camera used while Playing.</p>

<h2>Playback</h2>
<figure class="doc-figure tight"><img src="$Img/toolbar-playback.png" alt="Playback" /></figure>
<ul class="feature-list">
  <li><img class="icon" src="$Img/icon-play.png" alt="" /><div><strong>Play</strong><span><code class="inline">RunMode.Playing</code>, <code class="inline">BindParticleFxForPlay</code>, <code class="inline">CurrentGraph.Play()</code>, <code class="inline">OnEditorPlayStarted</code>.</span></div></li>
  <li><img class="icon" src="$Img/icon-stop.png" alt="" /><div><strong>Stop</strong><span><code class="inline">RunMode.Stopped</code>, <code class="inline">CurrentGraph.Stop()</code>, <code class="inline">OnEditorPlayStopped</code>.</span></div></li>
</ul>
"@

$pages["menus.html"] = Page "Menus" "$B<span class='sep'>/</span><span>Menus</span>" "menus" @"
<h1>Menus</h1>
<figure class="doc-figure"><img src="$Img/menu-bar.png" alt="Menu bar" /><figcaption>Menu bar (<code class="inline">IMainMenu</code>).</figcaption></figure>

<h2>File</h2>
<table class="api-table">
  <tr><th>Item</th><th>Method</th><th>Behavior</th></tr>
  <tr><td>New 3D Scene</td><td><code>NewScene</code></td><td>Clears graph roots (keeps editor camera), nav, influences, selection, history, scene path; rebakes. Also calls <code>GameRenderer.ResetSceneRenderSettingsToDefaults</code> and forces HDR/IBL reload so CubeMap, fog, bloom, PBR/cloud settings, and environment probes do not carry over from the previous scene.</td></tr>
  <tr><td>Open 3D Scene</td><td><code>LoadScene</code></td><td>FileBrowser for <code>*.scene</code> then <code>LoadSceneFromPath</code>.</td></tr>
  <tr><td>Save 3D Scene</td><td><code>SaveScene</code></td><td>FileBrowser save; <code>SceneSerializer.SaveScene</code> (includes camera pose / nav settings).</td></tr>
  <tr><td>Exit Editor</td><td><code>ExitEditor</code></td><td>Stops play if needed; returns to hub (<code>SEditorMain</code>).</td></tr>
</table>

<h2>Create</h2>
<table class="api-table">
  <tr><th>Item</th><th>Method</th><th>Behavior</th></tr>
  <tr><td>Camera</td><td><code>CreateCameraNode</code></td><td>GraphNode + CameraComponent near editor camera; unique name Camera N.</td></tr>
  <tr><td>FPS Controller</td><td><code>CreateFPSControllerNode</code></td><td>Player-style controller node near the editor camera.</td></tr>
  <tr><td>3D Sound</td><td><code>CreateSoundNode</code></td><td>Positional sound node in the scene.</td></tr>
  <tr><td>Add Light / Point, Directional, Spot</td><td><code>CreateLightNode</code></td><td>Creates <code>GameLight3D</code> with type-specific defaults; selects it.</td></tr>
  <tr><td>Add Primitive / Cube..Pyramid</td><td><code>CreatePrimitiveNode</code></td><td><code>PrefabGen</code> mesh on ground spawn position.</td></tr>
  <tr><td>Add Terrain / Flat, Height Map, Noise</td><td><code>Open*TerrainDialog</code></td><td>See <a href="create-terrain.html">Create Terrain</a>. Dialog then <code>PlaceTerrainNode(TerrainData)</code>.</td></tr>
</table>

<h2>Node</h2>
<table class="api-table">
  <tr><th>Item</th><th>Behavior</th></tr>
  <tr><td>Transform / Reset Transform</td><td><code>EditorNodeCommands.ResetSelectedNodeRotation</code></td></tr>
  <tr><td>Align Node To Camera</td><td><code>AlignSelectedNodeToEditorCamera(SceneView)</code></td></tr>
  <tr><td>Align Camera To Node</td><td><code>AlignEditorCameraToSelectedNode(SceneView)</code></td></tr>
</table>

<h2>View</h2>
<p><strong>Show Grid</strong> -- checkable; sets <code class="inline">EditorGlobals.ShowViewportGrid</code> and <code class="inline">SaveEditorConfig</code>.</p>

<h2>Windows</h2>
<p>Calls <code class="inline">ShowWindow</code> for: Scene View, Scene Graph, Properties Editor, Content Browser, Console Output (re-shows / focuses docked panels).</p>

<h2>Tools</h2>
<p>Settings (toggle dialogs or pin Properties): <a href="render-settings.html">Render Settings</a>, <a href="global-settings.html">Global Settings</a>, <a href="post-processes.html">Post Processes</a>, <a href="scene-settings.html">Scene Settings</a>, <a href="gui-settings.html">GUI Settings</a>.</p>
<p>Windows: <a href="lightmapper.html">Lightmapper</a>, <a href="csg-tools.html">CSG Tools</a>, <a href="blend-space.html">Blend Space Editor</a>, <a href="navigation.html">Navigation</a>, <a href="terrain-tools.html">Terrain Tools</a>.</p>

<h2>Editors</h2>
<p><a href="conversation-editor.html">Conversation Editor</a>, <a href="event-editor.html">Event Editor</a>, <a href="cinematic-editor.html">Cinematic Editor</a>.</p>

<h2>Fun</h2>
<p><a href="internet-radio.html">Internet Radio</a> (<code class="inline">IInternetRadioWindow</code>), <a href="nes-player.html">Nes Player</a> (<code class="inline">INesPlayerWindow</code>).</p>

<h2>Plugins</h2>
<p>Filled by <code class="inline">EditorPluginManager</code> from project <code class="inline">IEditorWindow</code> scripts (<code class="inline">SetMenuPath</code>). Script hot-reload calls <code class="inline">Refresh</code> to rebuild plugin menu items.</p>

<h2>Create defaults</h2>
<ul>
  <li>Spawn position is roughly 5m in front of the editor camera (primitives ground to Y=0).</li>
  <li>New lights start with <code class="inline">CastShadows = false</code>.</li>
  <li>Terrain nodes are named <code class="inline">Terrain</code> at origin via <code class="inline">PlaceTerrainNode</code>.</li>
</ul>
"@

$pages["scene-view.html"] = Page "Scene View" "$B<span class='sep'>/</span><span>Scene View</span>" "view" @"
<h1>Scene View</h1>
<p class="lead">Window title <strong>3D Scene View</strong> (<code class="inline">SceneView</code>). Center dock tab. Opened at init; also Windows - Scene View.</p>
<figure class="doc-figure"><img src="$Img/panel-scene-view.png" alt="Scene View" /></figure>

<h2>Camera (edit mode)</h2>
<ul>
  <li><strong>RMB hold</strong> -- look (yaw/pitch).</li>
  <li><strong>W A S D</strong> -- move; <strong>E / Q</strong> -- up / down.</li>
  <li><strong>Shift</strong> -- faster move (25 vs 10).</li>
</ul>
<p>While Playing with an active game camera, that camera is used for rendering (<code class="inline">GetActiveCamera</code>).</p>

<h2>Selection (Stopped mode)</h2>
<p>LMB pick priority: gizmo handle - light/camera icon - mesh hit - light/camera gizmo - clear.</p>
<ul>
  <li>Mesh hits respect toolbar <strong>Select Mode</strong> (Node / Mesh / Material) via <code class="inline">ApplySelectionFromSceneHit</code>.</li>
  <li>Clicking empty or Editor Camera clears selection.</li>
  <li>In <strong>Terrain</strong> editor mode, LMB drives the terrain brush instead.</li>
</ul>

<h2>Gizmos</h2>
<p><code class="inline">UpdateActiveGizmo</code>: Omni / Translate / Rotate from toolbar EditMode. Terrain mode uses <code class="inline">TerrainBrushGizmo</code>.</p>

<h2>Play</h2>
<table class="api-table">
  <tr><th>API</th><th>When</th></tr>
  <tr><td><code>BindParticleFxForPlay</code></td><td>Before graph Play (from toolbar).</td></tr>
  <tr><td><code>OnEditorPlayStarted</code></td><td>Cancel gizmo drag, clear gizmo roots, sync renderer.</td></tr>
  <tr><td><code>OnEditorPlayStopped</code></td><td>Cancel gizmo, clear gizmos, bake.</td></tr>
  <tr><td><code>UpdatePlayInputContext</code></td><td>While Playing: sets play viewport size and mouse for game input.</td></tr>
</table>

<h2>Overlays (mostly Stopped)</h2>
<ul>
  <li>Selection outline, camera/light billboards, frustums, axis probes</li>
  <li>Navigation influence / path overlays when enabled</li>
  <li>Gizmo overlay while dragging; <code class="inline">DebugDraw</code></li>
  <li>LOD/ODO HUD text; <strong>F10</strong> toggles ODO wireframe</li>
  <li>Yellow outline while a valid asset drop is hovered</li>
</ul>

<h2>Drag and drop onto viewport</h2>
<p>Accepted: <code class="inline">.fbx</code>, <code class="inline">.v3d</code>, <code class="inline">.cs</code> (GameNode scripts), particle FX, <code class="inline">.pk3</code>. Spawn uses mouse pick or camera+forward*5.</p>
"@

$pages["scene-graph.html"] = Page "Scene Graph" "$B<span class='sep'>/</span><span>Scene Graph</span>" "graph" @"
<h1>Scene Graph</h1>
<p class="lead">Window title <strong>Scene Graph</strong> (<code class="inline">ISceneGraph</code>). Left dock. Uses <code class="inline">IGenericTreeView&lt;GraphNode&gt;</code> with <code class="inline">SceneGraphProvider</code>.</p>
<figure class="doc-figure"><img src="$Img/panel-scene-graph.png" alt="Scene Graph" /></figure>

<h2>Search</h2>
<p>Toolbar <code class="inline">TextInput</code> placeholder <strong>Search scene nodes...</strong>. Filters by name (case-insensitive) including descendants; matching ancestors auto-expand.</p>

<h2>Selection</h2>
<p>Selecting a row sets <code class="inline">EditorGlobals.SelectedNode</code> / <code class="inline">SelectedObject</code> and clears <code class="inline">PropertyTargetPinned</code>. Tree syncs from editor selection each update. Root named Translation Gizmo is hidden.</p>

<h2>Row controls</h2>
<ul>
  <li>Expand / collapse chevron</li>
  <li>Right-edge toggles: <code class="inline">IsVisible</code>, <code class="inline">PhysicsEnabled</code>, <code class="inline">UpdateEnabled</code></li>
  <li>Icons: Light, Camera (<code class="inline">SceneView</code> icon), or Node</li>
</ul>

<h2>Reparent by drag</h2>
<p>Drag nodes after a 20px threshold. Drop on empty makes a root. Blocked for editor-transient nodes, Translation Gizmo, Editor Camera.</p>

<h2>Asset drop</h2>
<p>Yellow outline while a valid drop is over the panel. Accepted extensions:</p>
<table class="api-table">
  <tr><th>Type</th><th>Result</th></tr>
  <tr><td><code>.fbx</code></td><td>Load model; spawn at camera+forward*5; select; bake.</td></tr>
  <tr><td><code>.v3d</code></td><td>Load V3D; offset roots; select first; bake.</td></tr>
  <tr><td><code>.cs</code></td><td>Create GraphNode from script, or add component to hovered node (<code class="inline">GameNodeDropHelper</code>).</td></tr>
  <tr><td>Particle FX</td><td>Create <code class="inline">ParticleFXNode</code>, bind particles, select, bake.</td></tr>
  <tr><td><code>.pk3</code></td><td>Unzip first <code>.bsp</code> via <code class="inline">BSPLoader</code>; write entity dump text.</td></tr>
</table>
"@

$pages["properties.html"] = Page "Properties" "$B<span class='sep'>/</span><span>Properties</span>" "props" @"
<h1>Properties</h1>
<p class="lead">Window title <strong>Properties</strong> (<code class="inline">IProperties</code> hosting <code class="inline">IPropertiesEditor</code>). Right dock. Target is <code class="inline">EditorGlobals.PropertyTarget</code> (or global properties when none).</p>
<figure class="doc-figure"><img src="$Img/panel-properties.png" alt="Properties" /></figure>

<h2>Search</h2>
<p>Placeholder <strong>Search Properties...</strong>. Filters rows and highlights matches via <code class="inline">HighlightedTextLabel</code>.</p>

<h2>Categories</h2>
<p>Collapsible sections (<code class="inline">PropertyCategorySection</code>). LMB on header toggles; state stored per category name. Component categories use names like <code class="inline">[Component] — ...</code>.</p>

<h2>Visibility rules</h2>
<ul>
  <li><code class="inline">ShowInEditor</code> / <code class="inline">UserProperty</code> / <code class="inline">Browsable(false)</code> gate which members appear.</li>
  <li>Base component properties typically need <code class="inline">ShowInEditor</code> unless the type opts in.</li>
  <li>Tooltips come from <code class="inline">DescriptionAttribute</code> when present.</li>
</ul>

<h2>Field types</h2>
<table class="api-table">
  <tr><th>Type</th><th>Control</th></tr>
  <tr><td>string</td><td><code>TextInput</code> (commit on focus lost / Enter; undo)</td></tr>
  <tr><td>float / int</td><td><code>NumberInput</code>; optional <code>ISlider</code> (RMB opens range popup)</td></tr>
  <tr><td>bool</td><td><code>IToggleSwitch</code></td></tr>
  <tr><td>enum</td><td><code>EnumSelector</code></td></tr>
  <tr><td>Vector2/3/4</td><td>Per-component number inputs; Color/Tint names also get a color swatch -&gt; <code>IColorPicker</code></td></tr>
  <tr><td>asset path string</td><td><code>AssetPreviewControl</code> (drop image / pfx / event / mesh / material)</td></tr>
  <tr><td>Material / Tex2D</td><td>Asset preview; Material accepts dropped <code>.cs</code> material scripts</td></tr>
  <tr><td>GraphNode ref</td><td><code>INodeReferenceField</code> (drop node)</td></tr>
  <tr><td>component ref</td><td>Label; drop GraphNode that owns matching component</td></tr>
  <tr><td>List&lt;&gt;</td><td>Header with +; per-row index and remove</td></tr>
  <tr><td>read-only</td><td><code>TextLabel</code></td></tr>
</table>

<h2>Context menu (RMB on row)</h2>
<ul>
  <li>Reset to Default</li>
  <li>Copy Value / Paste Value (typed clipboard)</li>
</ul>

<h2>Pinning and history</h2>
<p>Assigning a mesh material can set <code class="inline">PropertyTargetPinned</code> so the inspector stays on that target while selection changes. Property edits record undo entries via <code class="inline">HistoryManager</code>.</p>
"@

$pages["content-browser.html"] = Page "Content Browser" "$B<span class='sep'>/</span><span>Content Browser</span>" "content" @"
<h1>Content Browser</h1>
<p class="lead">Window title <strong>Content Browser</strong> (<code class="inline">IContent</code> + <code class="inline">IContentBrowserGrid</code>). Bottom dock tab. <code class="inline">OnOpenScene</code> is wired to <code class="inline">LoadSceneFromPath</code>.</p>
<figure class="doc-figure"><img src="$Img/panel-content.png" alt="Content Browser" /><figcaption>Content Browser panel.</figcaption></figure>
<figure class="doc-figure tight"><img src="$Img/panel-content-toolbar.png" alt="Content toolbar" /><figcaption>Content Browser toolbar.</figcaption></figure>

<h2>Toolbar</h2>
<table class="api-table">
  <tr><th>Control</th><th>Tooltip / text</th><th>Action</th></tr>
  <tr><td>Up (<code>FolderBack32</code>)</td><td>Go to Parent Directory</td><td><code>GoUp()</code>; disabled at project root</td></tr>
  <tr><td>Search</td><td>Placeholder Search... / Search project files</td><td><code>OnTextChanged</code> -&gt; <code>Refresh()</code></td></tr>
  <tr><td>Filter</td><td>Filter asset types</td><td>Opens filter dropdown</td></tr>
</table>

<h2>Filter dropdown</h2>
<p>Toggle checkboxes (defaults from <code class="inline">IContent</code>):</p>
<ul>
  <li>Images -- off by default (<code>_showImages</code>)</li>
  <li>3D Models -- on (<code>_showModels</code>)</li>
  <li>CS Scripts -- on (<code>_showScripts</code>)</li>
</ul>
<p>Changing a filter calls <code class="inline">Refresh()</code>.</p>

<h2>Listed file types</h2>
<p><code class="inline">IsBrowserListedFile</code> includes:</p>
<table class="api-table">
  <tr><th>Category</th><th>Extensions</th></tr>
  <tr><td>Scripts</td><td><code>.cs</code></td></tr>
  <tr><td>Images</td><td><code>.png</code> <code>.jpg</code> <code>.jpeg</code> <code>.tga</code></td></tr>
  <tr><td>Audio</td><td><code>.mp3</code> <code>.wav</code></td></tr>
  <tr><td>FX / events</td><td><code>.pfx</code> particle FX paths; <code>.event</code> <code>.conv</code></td></tr>
  <tr><td>3D / scenes</td><td><code>.obj</code> <code>.fbx</code> <code>.v3d</code> <code>.scene</code> <code>.pk3</code></td></tr>
  <tr><td>Cinematics</td><td><code>.cine</code> (open in <a href="cinematic-editor.html">Cinematic Editor</a>)</td></tr>
</table>

<h2>Search behavior</h2>
<ul>
  <li>Empty query: current folder only.</li>
  <li>Non-empty: recursive under the current path; name contains query (case-insensitive).</li>
  <li>Image / model / script filters still apply to results.</li>
</ul>

<h2>Grid tiles</h2>
<ul>
  <li>Item size 140x100; LMB select; double-click activates.</li>
  <li>Folder tiles show stacked type icons (top categories) and hover summaries (counts).</li>
  <li>Images use thumbnails; scripts may use <code>.preview.dat</code>.</li>
  <li>Disk thumbnail cache under <code>.thumbnails/thumbs.data</code>.</li>
  <li>Per-extension icon tint colors (script green, model yellow, scene light blue, etc.).</li>
  <li>Hover: truncated names show full tooltip. Placement flips above or below the tile from the <strong>visible scroll viewport</strong> so tooltips are not clipped by the Filter bar.</li>
</ul>

<h2>Double-click actions</h2>
<table class="api-table">
  <tr><th>Target</th><th>Result</th></tr>
  <tr><td>Folder</td><td>Enter folder</td></tr>
  <tr><td><code>.scene</code></td><td><code>OnOpenScene</code> -&gt; <code>LoadSceneFromPath</code></td></tr>
  <tr><td><code>.cs</code></td><td><code>ICodeEditorWindow.OpenFile</code></td></tr>
  <tr><td>Other files</td><td>Select only (no default opener)</td></tr>
</table>

<h2>Drag out</h2>
<p>After 5px mouse move on a <strong>file</strong> (not folder): <code class="inline">GameUI.StartDrag</code> with <code class="inline">DragContent</code> (path, extension, tile preview). Particle FX uses extension <code class="inline">.particlefx.json</code>.</p>
<p>Drop targets that accept these paths include Scene View and Scene Graph (see those pages).</p>

<h2>Drop onto browser</h2>
<p>Accepts a <code class="inline">GameObject</code> drop and saves a prefab under the current folder via <code class="inline">PrefabManager.SavePrefab</code> (unique <code class="inline">_N</code> suffix), then refreshes.</p>

<h2>Refresh and navigation</h2>
<ul>
  <li>Mouse Button4: parent directory (<code>GoUp</code>).</li>
  <li>Auto-refresh every 2 seconds; also refreshes on script reload and folder modify.</li>
</ul>
"@

$pages["console.html"] = Page "Console" "$B<span class='sep'>/</span><span>Console</span>" "console" @"
<h1>Console Output</h1>
<p class="lead">Window title <strong>Console Output</strong> (<code class="inline">IConsoleWindow</code> implementing <code class="inline">IEditorConsole</code>). Bottom dock tab beside Content Browser. Registered via <code class="inline">RegisterEditorConsole</code> to <code class="inline">EngineDiagnostics.EditorConsole</code>.</p>
<figure class="doc-figure"><img src="$Img/panel-console.png" alt="Console" /></figure>

<h2>API</h2>
<table class="api-table">
  <tr><th>Method</th><th>Behavior</th></tr>
  <tr><td><code>Write</code> / <code>WriteLine</code></td><td>Enqueue colored text runs into <code>IConsoleTextEditor</code>.</td></tr>
  <tr><td><code>Clear</code></td><td>Clears the buffer.</td></tr>
  <tr><td><code>Unregister</code></td><td>Clears the global editor console pointer.</td></tr>
</table>

<h2>Editor behavior</h2>
<ul>
  <li>Read-only colored lines; scrollbar; auto-scroll to end.</li>
  <li>Buffer capped (~20000 chars, trimmed).</li>
  <li>LMB focuses; selection highlight supported.</li>
  <li>No search or clear button in the window chrome itself (clear is API-only).</li>
</ul>
"@

$pages["render-settings.html"] = Page "Render Settings" "$B<span class='sep'>/</span><span>Render Settings</span>" "render" @"
<h1>Render Settings</h1>
<p class="lead">Title <strong>Render Settings</strong> (<code class="inline">IRenderSettingsDialog</code>). Tools - Render Settings (<code class="inline">OpenRenderSettings</code>).</p>
<figure class="doc-figure"><img src="$Img/dialog-render-settings.png" alt="Render Settings" /></figure>

<h2>Shadows</h2>
<ul>
  <li>Virtual Shadow Maps (VSM)</li>
  <li>VSM Point Lights Only (directional uses traditional map)</li>
  <li>VSM Debug modes (gray/no page; atlas depth)</li>
  <li>Shadow Map Cache</li>
</ul>

<h2>Virtual Shadow Maps</h2>
<ul>
  <li>Physical Atlas size (Medium / High / Ultra)</li>
  <li>Virtual resolution for Directional / Spot / Point (<code>VSMQuality</code>)</li>
</ul>

<h2>Editor Viewport</h2>
<p>Show Floor Grid -- writes <code class="inline">EditorGlobals.ShowViewportGrid</code> and saves editor config.</p>

<h2>Performance</h2>
<p>Half-res deferred shading / G-buffer resolve / resolve tile skip / GPU-driven instance pool / editor GPU instance cull.</p>

<h2>Level of Detail</h2>
<p>Classic mesh LOD, ODO continuous LOD, disable command cache.</p>

<h2>Lighting and effects</h2>
<p>Volumetric fog; emissive bloom with intensity, blur spread, passes, boost, threshold.</p>

<h2>Upscaling and scale</h2>
<ul>
  <li>Upscaler: TSR3 / FSR3 / None</li>
  <li>Internal Render Scale (0.25-2)</li>
</ul>

<h2>Buttons</h2>
<p>Auto VSM Atlas, Reset Defaults, Close. Values sync from the renderer while visible.</p>
<p><strong>Reset Defaults</strong> uses the same <code class="inline">GameRenderer.ResetSceneRenderSettingsToDefaults</code> path as File - New 3D Scene (CubeMap, fog, bloom, PBR/cloud factory defaults, RT reset) and reloads environment HDR so a previous sky cannot imprint.</p>

<h2>Editor themes</h2>
<p>Panel labels, category sidebars, hints, tooltips, drop zones, and related chrome use shared <code class="inline">UITheme</code> tokens (including light-theme readable Environment labels). Timeline-specific tokens also drive the Cinematic Editor. See <a href="../../api/gui/theming.html">GUI theming</a>.</p>
"@

$pages["cinematic-editor.html"] = Page "Cinematic Editor" "$B<span class='sep'>/</span><span>Cinematic Editor</span>" "cine" @"
<h1>Cinematic Editor</h1>
<p class="lead">Title <strong>Cinematic Editor</strong> (<code class="inline">ICinematicEditor</code>). Editors - Cinematic Editor. Authors <code class="inline">GameCine</code> timelines (<code class="inline">*.cine</code>): camera, 3D node, sprite, FX, music, narration, and camera-shot tracks.</p>

<h2>Layout</h2>
<ul>
  <li><strong>Track list</strong> -- mute / solo / lock, folders, colors, R (record) buttons.</li>
  <li><strong>Timeline</strong> -- sticky ruler, playhead, keyframes, blocks, waveforms, markers, in/out range.</li>
  <li><strong>Properties</strong> -- selected track / keyframe fields.</li>
  <li><strong>Viewport</strong> -- preview of the active shot / camera while scrubbing or playing.</li>
</ul>

<h2>File / Edit</h2>
<table class="api-table">
  <tr><th>Command</th><th>Notes</th></tr>
  <tr><td>New / Open / Save</td><td><code>*.cine</code> via cinematic menu; assets also listed in Content Browser.</td></tr>
  <tr><td>Undo / Redo</td><td>Edit menu. Covers keyframe move, resize, add (paste/duplicate/record), mute/solo/lock, and related track edits.</td></tr>
</table>

<h2>Playback toolbar</h2>
<ul class="feature-list">
  <li><div><strong>Play / Stop</strong><span>When <strong>Range</strong> is on, Play starts at In and can loop In-Out (<code>LoopPlayRange</code>).</span></div></li>
  <li><div><strong>Range</strong><span>Toggles <code>UsePlayRange</code>. Drag In/Out grips on the ruler, or use Set In / Set Out on the ruler context menu. Outside the band is dimmed.</span></div></li>
  <li><div><strong>Snap</strong><span>Keyframe drags snap to markers and other keys. Hold <strong>Shift</strong> to temporarily disable.</span></div></li>
  <li><div><strong>Audio Scrub</strong><span>While seeking, previews Music and Narration (<code>GameMusic.Seek</code> / <code>Channel.Seek</code>). Voices stop when the seek ends unless Playing.</span></div></li>
  <li><div><strong>Record</strong><span>Toolbar Record or hotkey <strong>K</strong> (also per-track R). Captures selected camera / 3D node / sprite / FX / sound / shot pose at the playhead (undoable for new keys).</span></div></li>
</ul>

<h2>Tracks</h2>
<table class="api-table">
  <tr><th>Track</th><th>Role</th></tr>
  <tr><td>Camera / 3D Node / Sprite / FX / Sound</td><td>Keyframe animated properties for scene objects.</td></tr>
  <tr><td>Music / Narration</td><td>Timed audio blocks; waveform peaks drawn under blocks.</td></tr>
  <tr><td>Camera Shot</td><td>Director track (<code>CineCameraShotTrack</code>). Keys name a 3D Node camera track with <strong>Cut</strong> or <strong>Blend</strong> (+ duration). When audible, owns <code>ActivateCamera</code> for preview, playback, and audio listener.</td></tr>
</table>

<h2>Track list controls</h2>
<ul>
  <li><strong>M / S / L</strong> -- Mute, Solo, Lock (undoable). Solo gates playback to soloed tracks; Lock blocks drag/delete/create on that track.</li>
  <li><strong>Folders</strong> -- <code>FolderName</code> groups tracks under collapsible headers (<code>CollapsedFolders</code> on <code>GameCine</code>).</li>
  <li><strong>Color</strong> -- serialized <code>TrackColor</code>, editable in Properties.</li>
</ul>

<h2>Keyframes and selection</h2>
<ul>
  <li>Ctrl+drag marquee rebuilds selection each frame; playhead draws above the sticky ruler.</li>
  <li>Ruler and empty-track clicks seek the playhead.</li>
  <li><strong>Ctrl+C / Ctrl+V / Ctrl+D</strong> -- copy, paste (offset to playhead), duplicate. Also available from the context menu. Paste/duplicate uses <code>AddKeyframesCommand</code>.</li>
</ul>

<h2>Markers</h2>
<p>Named markers on <code class="inline">GameCine.Markers</code>. Add / Delete from the ruler. Used as snap targets when Snap is enabled.</p>

<h2>Related</h2>
<p>Content Browser lists <code class="inline">.cine</code>. Theme tokens for timeline chrome live on <code class="inline">UITheme</code> (see Render Settings - Editor themes).</p>
"@

$pages["lightmapper.html"] = Page "Lightmapper" "$B<span class='sep'>/</span><span>Lightmapper</span>" "light" @"
<h1>Lightmapper</h1>
<p class="lead">Title <strong>Lightmapper</strong> (<code class="inline">ILightmapperDialog</code>). Tools - Lightmapper.</p>
<figure class="doc-figure"><img src="$Img/dialog-lightmapper.png" alt="Lightmapper" /></figure>

<h2>Controls</h2>
<table class="api-table">
  <tr><th>Control</th><th>Notes</th></tr>
  <tr><td>Quality</td><td><code>EnumSelector(LightmapperQuality)</code> -- Low / Mid / High / Ultra (default Mid)</td></tr>
  <tr><td>Enable Shadows</td><td>Optional shadow samples</td></tr>
  <tr><td>Enable Global Illumination</td><td>Bounces, samples, intensity when on</td></tr>
  <tr><td>Enable Normal Mapping</td><td></td></tr>
  <tr><td>Status + progress</td><td>Idle label and <code>IProgressBar</code> with percentage</td></tr>
  <tr><td>Bake</td><td><code>StartBake</code> -&gt; <code>NGLightMapper.BakeSceneAsync</code></td></tr>
  <tr><td>Close</td><td>Hides the dialog</td></tr>
</table>
"@

$pages["csg-tools.html"] = Page "CSG Tools" "$B<span class='sep'>/</span><span>CSG Tools</span>" "csg" @"
<h1>CSG Tools</h1>
<p class="lead">Title <strong>CSG Tools</strong> (<code class="inline">ICSGToolsDialog</code>). Tools - CSG Tools. Applies a boolean between two mesh nodes.</p>
<figure class="doc-figure"><img src="$Img/dialog-csg-tools.png" alt="CSG Tools" /></figure>

<h2>Controls</h2>
<table class="api-table">
  <tr><th>Control</th><th>Notes</th></tr>
  <tr><td>Node to Edit / Node to Use</td><td><code>ISceneNodeSelector</code> plus Selected button (<code>TryUseEditorSelection</code>)</td></tr>
  <tr><td>Operation</td><td>Cut / Add / Intersect / Split / Carve (default Cut)</td></tr>
  <tr><td>Process</td><td><code>CsgProcessor.Process</code> then scene invalidate/bake via <code>OnProcess</code></td></tr>
  <tr><td>Close</td><td>Hides the dialog</td></tr>
</table>
"@

$pages["blend-space.html"] = Page "Blend Space" "$B<span class='sep'>/</span><span>Blend Space</span>" "blend" @"
<h1>Blend Space Editor</h1>
<p class="lead">Title <strong>Blend Space Editor</strong> (<code class="inline">IBlendSpaceEditor</code>). Tools - Blend Space Editor. Horizontal split: blend grid | 3D preview + controls.</p>
<figure class="doc-figure"><img src="$Img/dialog-blend-space.png" alt="Blend Space Editor" /></figure>

<h2>File menu</h2>
<p>Load Blend Space... / Save Blend Space... (<code class="inline">*.blendspace.json</code>, typically under Assets/BlendSpaces).</p>

<h2>Workflow</h2>
<ul>
  <li>Mesh (FBX) path + Browse, or drop <code>.fbx</code> onto the grid (<code>LoadSkeletalMesh</code>).</li>
  <li>BlendX / BlendY text inputs drive the blend cursor.</li>
  <li>Add Animation Point (enabled after mesh load).</li>
  <li>Anim list columns: ANIMATION, X, Y, DELETE, REPLACE (X/Y clamped -1..1).</li>
</ul>

<h2>Grid</h2>
<ul>
  <li>LMB on a point: select and drag the point.</li>
  <li>LMB on empty: drag blend cursor (<code>UpdateBlendParams</code>).</li>
</ul>
<p>Preview pose updates each frame via <code class="inline">ApplyBlendedAnimation</code> when points exist.</p>
"@

$pages["navigation.html"] = Page "Navigation" "$B<span class='sep'>/</span><span>Navigation</span>" "nav" @"
<h1>Navigation</h1>
<p class="lead">Title <strong>Navigation</strong> (<code class="inline">INavigationDialog</code>). Tools - Navigation.</p>
<figure class="doc-figure"><img src="$Img/dialog-navigation.png" alt="Navigation" /></figure>

<h2>Bake settings</h2>
<p>Cell Size, Agent Height, Agent Radius, Floor Offset, Max Slope, Use GPU Baker.</p>

<h2>Display</h2>
<ul>
  <li>Preview Nav / Show Influence Volumes / Show Agent Path</li>
  <li>Button: Preview Navigation Mesh</li>
</ul>

<h2>Influences</h2>
<p>Radius, Strength; Add at Selected; Clear All; count label Active influences: N.</p>

<h2>Footer</h2>
<p>Close; Clear (<code class="inline">RunClear</code>); Bake (<code class="inline">RunBake</code> -&gt; <code class="inline">NavigationEditor.Bake</code>).</p>
"@

$pages["terrain-tools.html"] = Page "Terrain Tools" "$B<span class='sep'>/</span><span>Terrain Tools</span>" "terrain" @"
<h1>Terrain Tools</h1>
<p class="lead">Title <strong>Terrain Tools</strong> (<code class="inline">ITerrainTools</code> singleton via <code class="inline">GetOrCreate</code>). Tools - Terrain Tools, or automatic when Editor Mode is Terrain.</p>
<figure class="doc-figure"><img src="$Img/dialog-terrain-tools.png" alt="Terrain Tools" /></figure>

<h2>Opening</h2>
<p><code class="inline">OpenTerrainTools</code> toggles visibility and calls <code class="inline">SetEditorMode(Terrain|Scene)</code>. Switching Mode to Terrain also shows the panel and refreshes layers.</p>

<h2>Brush</h2>
<table class="api-table">
  <tr><th>Control</th><th>Writes</th></tr>
  <tr><td>Edit Mode (Sculpt / Paint)</td><td><code>EditorGlobals.TerrainBrushMode</code></td></tr>
  <tr><td>Paint Layer (Paint only)</td><td>Active paint layer 0 (Base) .. 5</td></tr>
  <tr><td>Radius</td><td><code>TerrainBrushRadius</code> (0.1-8)</td></tr>
  <tr><td>Strength</td><td><code>TerrainBrushStrength</code></td></tr>
  <tr><td>UV Scale (L n)</td><td>Active layer <code>TileScale</code> (0.5-256)</td></tr>
</table>

<h2>Layers</h2>
<p>Up to <code class="inline">TerrainData.MaxLayers</code> (6). Each layer: expand, active paint target, name. Expanded slots: Albedo / Normal / Specular drop targets (image extensions). <code class="inline">RefreshLayers</code> syncs from <code class="inline">EditorGlobals.ActiveTerrain</code>.</p>

<h2>Viewport</h2>
<p>In Terrain mode, Scene View LMB paints/sculpts with <code class="inline">TerrainBrushGizmo</code>.</p>
"@

# dialogs.html catalog of Tools / Editors
$pages["dialogs.html"] = Page "Tools and Editors catalog" "$B<span class='sep'>/</span><span>Tools and Editors</span>" "render" @"
<h1>Tools and Editors catalog</h1>
<p class="lead">Every Tools settings dialog, Tools window, and Editors tool in <code class="inline">S3DEditor</code>:</p>
<h2>Tools - settings</h2>
<ul>
  <li><a href="render-settings.html">Render Settings</a></li>
  <li><a href="global-settings.html">Global Settings</a></li>
  <li><a href="post-processes.html">Post Processes</a></li>
  <li><a href="scene-settings.html">Scene Settings</a></li>
  <li><a href="gui-settings.html">GUI Settings</a></li>
</ul>
<h2>Tools - windows</h2>
<ul>
  <li><a href="lightmapper.html">Lightmapper</a></li>
  <li><a href="csg-tools.html">CSG Tools</a></li>
  <li><a href="blend-space.html">Blend Space Editor</a></li>
  <li><a href="navigation.html">Navigation</a></li>
  <li><a href="terrain-tools.html">Terrain Tools</a></li>
</ul>
<h2>Editors</h2>
<ul>
  <li><a href="cinematic-editor.html">Cinematic Editor</a></li>
  <li><a href="conversation-editor.html">Conversation Editor</a></li>
  <li><a href="event-editor.html">Event Editor</a></li>
</ul>
<h2>Create / Fun</h2>
<ul>
  <li><a href="create-terrain.html">Create Terrain</a> (Flat / Height Map / Noise)</li>
  <li><a href="internet-radio.html">Internet Radio</a></li>
  <li><a href="nes-player.html">NES Player</a></li>
</ul>
"@

$pages["global-settings.html"] = Page "Global Settings" "$B<span class='sep'>/</span><span>Global Settings</span>" "global" @"
<h1>Global Settings</h1>
<p class="lead">Title <strong>Global Settings</strong> (<code class="inline">IGlobalSettingsDialog</code>). Tools - Global Settings. Editor-wide options (not stored in the scene).</p>

<h2>Display HDR</h2>
<p>Applies to the whole editor window (Scene View + UI). Saved in editor config.</p>
<table class="api-table">
  <tr><th>Control</th><th>Notes</th></tr>
  <tr><td>Enable Display HDR</td><td><code>HdrDisplay.Enable</code>; recreates the swapchain when changed</td></tr>
  <tr><td>Output Mode</td><td><code>HdrOutputMode</code> via <code>HdrDisplay.PreferredMode</code></td></tr>
  <tr><td>Paper White (nits)</td><td>SDR reference brightness (default ~200)</td></tr>
  <tr><td>Max Nits</td><td>Peak luminance (default ~1000)</td></tr>
  <tr><td>UI Brightness</td><td>UI scale factor (default 1)</td></tr>
</table>
<p>Category sidebar currently lists HDR only; more global categories can be added later.</p>
"@

$pages["post-processes.html"] = Page "Post Processes" "$B<span class='sep'>/</span><span>Post Processes</span>" "post" @"
<h1>Post Processes</h1>
<p class="lead">Title <strong>Post Processes</strong> (<code class="inline">IPostProcessEditor</code>). Tools - Post Processes. Edits the active renderer effect stack.</p>

<h2>Layout</h2>
<ul>
  <li><strong>Left</strong> -- effect list (<code>ICategorySelector</code>) with per-effect enable checkboxes.</li>
  <li><strong>Right</strong> -- optional Preset dropdown, then <code>IPropertiesEditor</code> for the selected effect.</li>
</ul>

<h2>Binding</h2>
<p>Prefers <code class="inline">GameRenderer.InstancePostProcesses</code> in the 3D editor. Falls back to the map <code class="inline">PostProcessManager</code> when used from the map editor.</p>
<p>Selecting an effect with presets shows <strong>Select Preset</strong>; applying a preset refreshes the property sheet.</p>
"@

$pages["scene-settings.html"] = Page "Scene Settings" "$B<span class='sep'>/</span><span>Scene Settings</span>" "scene-settings" @"
<h1>Scene Settings</h1>
<p class="lead">Tools - Scene Settings. Does not open a separate dialog.</p>
<p>Pins <code class="inline">EditorGlobals.CurrentGraph</code> as the Properties target (<code class="inline">PropertyTargetPinned = true</code>) and focuses the Properties window so you can edit scene/graph fields without selecting a node.</p>
<p>Requires an open scene graph. Related: <a href="properties.html">Properties</a>, <a href="gui-settings.html">GUI Settings</a>.</p>
"@

$pages["gui-settings.html"] = Page "GUI Settings" "$B<span class='sep'>/</span><span>GUI Settings</span>" "gui-settings" @"
<h1>GUI Settings</h1>
<p class="lead">Tools - GUI Settings. Pins a <code class="inline">GuiSettingsSheet</code> into Properties (same pin/focus pattern as Scene Settings).</p>

<h2>Fields</h2>
<table class="api-table">
  <tr><th>Property</th><th>Writes</th></tr>
  <tr><td>Gui Theme</td><td><code>GameGraph.GuiTheme</code> (<code>ThemeKind</code>) -- theme for in-game UI while playing</td></tr>
  <tr><td>Gui Font Path</td><td><code>GameGraph.GuiFontPath</code> -- TrueType font for conversations / HUD; drag a <code>.ttf</code> from the Content Browser</td></tr>
</table>
<p>Marks the graph dirty when changed. Requires an open scene.</p>
"@

$pages["conversation-editor.html"] = Page "Conversation Editor" "$B<span class='sep'>/</span><span>Conversation Editor</span>" "conv" @"
<h1>Conversation Editor</h1>
<p class="lead">Title <strong>Conversation Editor</strong> (<code class="inline">IConversationEditor</code>). Editors - Conversation Editor. Authors dialog trees saved as <code class="inline">*.conv</code>.</p>

<h2>Layout</h2>
<ul>
  <li><strong>Left</strong> -- tree of conversation nodes / reply choices.</li>
  <li><strong>Right</strong> -- fields for the selected node.</li>
</ul>

<h2>Node fields</h2>
<table class="api-table">
  <tr><th>Field</th><th>Notes</th></tr>
  <tr><td>Short Text</td><td>Reply label / tree display name</td></tr>
  <tr><td>Long Text</td><td>Spoken / shown body text</td></tr>
  <tr><td>Audio path</td><td>Optional VO clip</td></tr>
  <tr><td>Speaker image</td><td>Optional portrait path</td></tr>
  <tr><td>Pre Event</td><td><code>.event</code> path run when the node becomes active</td></tr>
  <tr><td>Post Event</td><td><code>.event</code> path run on reply / continue / end</td></tr>
  <tr><td>Duration</td><td>Timing for the node</td></tr>
  <tr><td>Add Choice</td><td>Adds a child reply node</td></tr>
</table>

<h2>File</h2>
<p>Load Conversation... / Save Conversation... (<code class="inline">*.conv</code>). Content Browser also lists <code class="inline">.conv</code> files.</p>
"@

$pages["event-editor.html"] = Page "Event Editor" "$B<span class='sep'>/</span><span>Event Editor</span>" "event" @"
<h1>Event Editor</h1>
<p class="lead">Title <strong>Event Editor</strong> (<code class="inline">IEventEditor</code>). Editors - Event Editor. Authors action sequences saved as <code class="inline">*.event</code>.</p>

<h2>Layout</h2>
<ul>
  <li><strong>Left</strong> -- Event ID, Description, action type picker, Add Action.</li>
  <li><strong>Center</strong> -- ordered action sequence list.</li>
  <li><strong>Right</strong> -- <code>IPropertiesEditor</code> for the selected action.</li>
</ul>

<h2>Actions</h2>
<p>Choose a <code class="inline">GameActionType</code> (Play Music, Wait, Start Conversation, Play Cinematic, Branch If / Label, registers, fades, custom script events, and more), then Add Action. Custom Event shows a class selector for project script types.</p>

<h2>File</h2>
<p>Load Event... / Save Event... (<code class="inline">*.event</code>). Conversations can reference these paths as Pre/Post Event. Content Browser lists <code class="inline">.event</code> files.</p>
"@

$pages["create-terrain.html"] = Page "Create Terrain" "$B<span class='sep'>/</span><span>Create Terrain</span>" "create-terrain" @"
<h1>Create Terrain</h1>
<p class="lead">Create - Add Terrain opens one of three dialogs in <code class="inline">ITerrainDialog.cs</code>. On success, <code class="inline">PlaceTerrainNode</code> adds a <code class="inline">TerrainData</code> root named Terrain at the origin and bakes.</p>

<h2>Flat Terrain</h2>
<p>Title <strong>Flat Terrain</strong> (<code class="inline">ITerrainFlatDialog</code>). Zero-height canvas for sculpting and painting.</p>
<figure class="doc-figure"><img src="$Img/dialog-terrain-flat.png" alt="Flat Terrain" /></figure>
<table class="api-table">
  <tr><th>Control</th><th>Notes</th></tr>
  <tr><td>Presets</td><td>Compact 64m / Standard 256m / Large 512m (sets size, verts, height scale)</td></tr>
  <tr><td>World Size</td><td>Width, Depth, Height Scale (meters); Square terrain links W x D</td></tr>
  <tr><td>Mesh Detail</td><td>Verts X / Verts Z (integer)</td></tr>
  <tr><td>Summary</td><td>Live summary of resolution and world size</td></tr>
  <tr><td>Create Flat Terrain</td><td>Invokes <code>OnCreate(resX, resZ, worldW, worldD, heightScale)</code></td></tr>
</table>

<h2>Height Map Terrain</h2>
<p>Title <strong>Height Map Terrain</strong> (<code class="inline">ITerrainHeightMapDialog</code>). Brightness encodes elevation (dark = low).</p>
<figure class="doc-figure"><img src="$Img/dialog-terrain-heightmap.png" alt="Height Map Terrain" /></figure>
<table class="api-table">
  <tr><th>Control</th><th>Notes</th></tr>
  <tr><td>Import zone / Browse</td><td>FileBrowser filter <code>*.png;*.jpg;*.jpeg;*.bmp;*.tga</code></td></tr>
  <tr><td>World Width / Depth / Height Scale</td><td>Meters; optional square link</td></tr>
  <tr><td>Quality</td><td><code>TerrainHeightmapQuality</code> (sets grid resolution)</td></tr>
  <tr><td>Smooth terrain</td><td>Passed to <code>LoadHeightmapData</code></td></tr>
  <tr><td>Height Preview</td><td>Live preview after import</td></tr>
  <tr><td>Create from Height Map</td><td>Requires imported data first</td></tr>
</table>

<h2>Procedural Noise Terrain</h2>
<p>Title <strong>Procedural Noise Terrain</strong> (<code class="inline">ITerrainNoiseDialog</code>). fBm Perlin via <code class="inline">TerrainNoiseSettings</code>.</p>
<figure class="doc-figure"><img src="$Img/dialog-terrain-noise.png" alt="Noise Terrain" /></figure>
<table class="api-table">
  <tr><th>Control</th><th>Notes</th></tr>
  <tr><td>Presets</td><td>Rolling Hills / Mountains / Plains / Islands</td></tr>
  <tr><td>World and Mesh</td><td>Width, Depth, Verts X/Z, Height Scale, square link</td></tr>
  <tr><td>Seed + Randomize Seed</td><td>Integer seed</td></tr>
  <tr><td>Feature Scale / Octaves / Persistence / Lacunarity</td><td>Sliders; live preview</td></tr>
  <tr><td>Offset X / Z</td><td>Noise sampling offsets</td></tr>
  <tr><td>Create Noise Terrain</td><td><code>ApplyNoise</code> then place node</td></tr>
</table>
"@

$pages["internet-radio.html"] = Page "Internet Radio" "$B<span class='sep'>/</span><span>Internet Radio</span>" "radio" @"
<h1>Internet Radio</h1>
<p class="lead">Title <strong>Internet Radio</strong> (<code class="inline">IInternetRadioWindow</code>). Fun - Internet Radio. Size 450x500.</p>
<figure class="doc-figure"><img src="$Img/dialog-internet-radio.png" alt="Internet Radio" /></figure>

<h2>Station list</h2>
<ul>
  <li><code class="inline">RadioListView</code> loads stations (scan / saved <code>radio_stations.json</code> under VirtualEditor app data).</li>
  <li>Double-click a station to play its resolved URL.</li>
  <li>Optional favicon icons per station URL.</li>
</ul>

<h2>Controls</h2>
<table class="api-table">
  <tr><th>Control</th><th>Behavior</th></tr>
  <tr><td>Play / Pause</td><td>Toggles <code>AudioEngine</code> stream for the active URL</td></tr>
  <tr><td>Volume</td><td>Button reveals vertical volume slider</td></tr>
  <tr><td>Marquee</td><td>Shows metadata / song info while playing</td></tr>
  <tr><td>Status</td><td>Loading / scan / error text</td></tr>
</table>
"@

$pages["nes-player.html"] = Page "NES Player" "$B<span class='sep'>/</span><span>NES Player</span>" "nes" @"
<h1>NES Player</h1>
<p class="lead">Title <strong>NES Player</strong> (<code class="inline">INesPlayerWindow</code>). Fun - Nes Player. Idle size 500x300; grows to 640x(400+title) when a ROM is loaded.</p>
<figure class="doc-figure"><img src="$Img/dialog-nes-player.png" alt="NES Player" /></figure>

<h2>Loading</h2>
<p><strong>INSERT NES CARTRIDGE</strong> opens FileBrowser (<code>*.nes</code>). On success, <code class="inline">NesEmulator.LoadRom</code> starts emulation and OpenAL audio streaming.</p>

<h2>Controls (while focused / running)</h2>
<table class="api-table">
  <tr><th>NES</th><th>Keys</th></tr>
  <tr><td>A</td><td>Z or J</td></tr>
  <tr><td>B</td><td>X or K</td></tr>
  <tr><td>Select</td><td>Space or Right Shift</td></tr>
  <tr><td>Start</td><td>Enter</td></tr>
  <tr><td>D-pad</td><td>Arrows or WASD</td></tr>
</table>

<h2>Close</h2>
<p><code class="inline">OnClose</code> cleans up emulator and audio stream.</p>
"@

$dir = Join-Path $Root "editor\s3d-editor"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
foreach ($kv in $pages.GetEnumerator()) {
  [IO.File]::WriteAllText((Join-Path $dir $kv.Key), $kv.Value, $Utf8)
  Write-Output "wrote $($kv.Key)"
}
Write-Output "done $($pages.Count) pages"
