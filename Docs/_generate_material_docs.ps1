# Generates Material Editor docs from code-verified feature inventory (ASCII only).
$ErrorActionPreference = "Stop"
$Root = "C:\GameProjects\docs"
$Utf8 = New-Object System.Text.UTF8Encoding $true
$Img = "../../assets/editor/material-editor"

function Nav([string]$active) {
@"
<nav class="nav-section">
  <h3>Start</h3>
  <a href="../../index.html" data-search="home">Home</a>
  <a href="../index.html" data-search="editor">Editor overview</a>
  <a href="../hub.html" data-search="hub">Editor Hub</a>
</nav>
<nav class="nav-section">
  <h3>Material Editor</h3>
  <a href="index.html" data-search="overview"$(if($active -eq 'index'){' class="active"'})>Overview</a>
  <a href="toolbar.html" data-search="compile clean export"$(if($active -eq 'toolbar'){' class="active"'})>Toolbar</a>
  <a href="menus.html" data-search="file edit new material"$(if($active -eq 'menus'){' class="active"'})>Menus</a>
</nav>
<nav class="nav-section">
  <h3>Workspace</h3>
  <a href="graph.html" data-search="graph wires pan"$(if($active -eq 'graph'){' class="active"'})>Material Graph</a>
  <a href="nodes.html" data-search="node palette categories"$(if($active -eq 'nodes' -or $active.StartsWith('nodes-')){' class="active"'})>Nodes</a>
  <a href="preview.html" data-search="preview sphere cube"$(if($active -eq 'preview'){' class="active"'})>Preview</a>
  <a href="properties.html" data-search="properties inspector"$(if($active -eq 'props'){' class="active"'})>Properties</a>
  <a href="variables.html" data-search="variables uniforms"$(if($active -eq 'vars'){' class="active"'})>Variables</a>
  <a href="content-browser.html" data-search="content browser"$(if($active -eq 'content'){' class="active"'})>Content Browser</a>
</nav>
<nav class="nav-section">
  <h3>Pipeline</h3>
  <a href="compile-export.html" data-search="compile export shader"$(if($active -eq 'compile'){' class="active"'})>Compile and Export</a>
</nav>
<nav class="nav-section">
  <h3>Also</h3>
  <a href="../../tutorials/index.html" data-search="tutorials">Tutorials</a>
  <a href="../../gems/index.html" data-search="gems">Gems</a>
  <a href="../s3d-editor/index.html" data-search="s3d">3D Scene Editor</a>
  <a href="../../api/index.html" data-search="api">C# API</a>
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

$B = '<a href="../../index.html">Docs</a><span class="sep">/</span><a href="../index.html">Editor</a><span class="sep">/</span><a href="index.html">Material Editor</a>'
$pages = @{}

$pages["index.html"] = Page "Material Editor" $B "index" @"
<h1>Material Editor</h1>
<p class="lead"><code class="inline">SMaterialEditor</code> authors shader graphs: docked preview, properties/variables, node graph, and content browser. Open from the Editor Hub card or command palette <strong>Workspace: Go to Material Editor</strong>.</p>
<figure class="doc-figure">
  <img src="$Img/overview.png" alt="Material Editor overview" width="1600" height="900" />
  <figcaption>Default dock layout (preview + properties/variables, graph, content browser).</figcaption>
</figure>
<h2>Layout</h2>
<div class="layout-map">
  <div><strong>Menu</strong> -- File, Edit (24px)</div>
  <div><strong>Toolbar</strong> -- Compile, Auto-Clean, Export (36px)</div>
  <div><strong>Left top</strong> -- Material Preview (~40% of sidebar height)</div>
  <div><strong>Left bottom</strong> -- Properties | Variables tabs</div>
  <div><strong>Center</strong> -- Material Graph</div>
  <div><strong>Bottom</strong> -- Content Browser (~250px)</div>
</div>
<h2>Material types (File - New)</h2>
<p>Each type seeds a graph with one output node at (400, 300):</p>
<table class="api-table">
  <tr><th>Dialog option</th><th>Output node</th></tr>
  <tr><td>Simple (Unlit)</td><td><code>MaterialOutputSimple</code></td></tr>
  <tr><td>Complex (PBR)</td><td><code>MaterialOutputNode</code></td></tr>
  <tr><td>Post-Process Pass</td><td><code>MaterialOutputPostProcess</code></td></tr>
  <tr><td>PBR (Raytracer)</td><td><code>MaterialOutputRaytracer</code></td></tr>
</table>
<h2>Pages</h2>
<div class="card-grid">
  <a class="card" href="toolbar.html"><h3>Toolbar</h3><p>Compile, clean, export.</p><div class="meta">chrome</div></a>
  <a class="card" href="menus.html"><h3>Menus</h3><p>New, load, save, back.</p><div class="meta">chrome</div></a>
  <a class="card" href="graph.html"><h3>Material Graph</h3><p>Wire, pan, select, delete.</p><div class="meta">panel</div></a>
  <a class="card" href="nodes.html"><h3>Nodes</h3><p>Palette categories.</p><div class="meta">palette</div></a>
  <a class="card" href="preview.html"><h3>Preview</h3><p>Orbit, model, apply.</p><div class="meta">panel</div></a>
  <a class="card" href="properties.html"><h3>Properties</h3><p>Selected node fields.</p><div class="meta">panel</div></a>
  <a class="card" href="variables.html"><h3>Variables</h3><p>Graph uniforms.</p><div class="meta">panel</div></a>
  <a class="card" href="content-browser.html"><h3>Content Browser</h3><p>Assets and PNG drop.</p><div class="meta">panel</div></a>
  <a class="card" href="compile-export.html"><h3>Compile and Export</h3><p>Shaders and UserMaterial.</p><div class="meta">pipeline</div></a>
</div>
"@

$pages["toolbar.html"] = Page "Toolbar" "$B<span class='sep'>/</span><span>Toolbar</span>" "toolbar" @"
<h1>Toolbar</h1>
<p class="lead">Built in <code class="inline">SMaterialEditor.InitState</code>. Height 36px under the menu.</p>
<figure class="doc-figure"><img src="$Img/toolbar.png" alt="Toolbar" /><figcaption>Compile, Auto-Clean, Export.</figcaption></figure>
<ul class="feature-list">
  <li><img class="icon" src="$Img/icon-compile.png" alt="" /><div><strong>Compile</strong><span><code class="inline">CompileGraph()</code> -- generate preview shaders, compile SPIR-V + C#, apply to preview.</span></div></li>
  <li><img class="icon" src="$Img/icon-clean.png" alt="" /><div><strong>Auto-Clean</strong><span><code class="inline">AutoCleanGraph()</code> -- layered layout toward the output node (ignores isolated nodes; score-gated).</span></div></li>
  <li><img class="icon" src="$Img/icon-export.png" alt="" /><div><strong>Export</strong><span><code class="inline">ExportMaterial()</code> -- FileBrowser save <code>*.cs</code> + shaders + <code>.preview.dat</code> thumb.</span></div></li>
</ul>
<p>Buttons are icon-only (no tooltips in code).</p>
"@

$pages["menus.html"] = Page "Menus" "$B<span class='sep'>/</span><span>Menus</span>" "menus" @"
<h1>Menus</h1>
<figure class="doc-figure"><img src="$Img/menu-bar.png" alt="Menu bar" /></figure>

<h2>File</h2>
<table class="api-table">
  <tr><th>Item</th><th>Method</th><th>Behavior</th></tr>
  <tr><td>New Material</td><td><code>ShowNewMaterialDialog</code></td><td>Modal type picker (Escape / click outside closes).</td></tr>
  <tr><td>Load Material...</td><td><code>LoadMaterial</code></td><td>FileBrowser <code>*.json</code> under Assets/Materials; <code>GraphSerializer.Deserialize</code>.</td></tr>
  <tr><td>Save Material</td><td><code>SaveMaterial</code></td><td>FileBrowser save <code>*.json</code>; <code>GraphSerializer.Serialize</code>.</td></tr>
  <tr><td>Back To Main Editor</td><td>inline</td><td><code>PopState</code> then <code>PushState(SEditorMain)</code>.</td></tr>
</table>

<figure class="doc-figure"><img src="$Img/dialog-new-material.png" alt="New Material dialog" /><figcaption>New Material type picker (<code class="inline">INewMaterialDialog</code>, 300x260).</figcaption></figure>

<h2>Edit</h2>
<p>Cut / Copy / Paste show Ctrl+X / C / V shortcuts but are <strong>TODO stubs</strong> (no-ops) in <code class="inline">SMaterialEditor</code>.</p>
"@

$pages["graph.html"] = Page "Material Graph" "$B<span class='sep'>/</span><span>Material Graph</span>" "graph" @"
<h1>Material Graph</h1>
<p class="lead">Window title <strong>Material Graph</strong> (<code class="inline">IMaterialGraph</code> hosting <code class="inline">MaterialGraphEditor : IGraphEditor</code>). Center dock.</p>
<figure class="doc-figure"><img src="$Img/panel-graph.png" alt="Material Graph" /></figure>

<h2>Navigation and selection</h2>
<table class="api-table">
  <tr><th>Input</th><th>Action</th></tr>
  <tr><td>RMB drag</td><td>Pan the graph</td></tr>
  <tr><td>RMB click (drag &lt; 10px)</td><td>Open node palette</td></tr>
  <tr><td>LMB on node</td><td>Select (Shift = multi)</td></tr>
  <tr><td>LMB drag empty</td><td>Marquee select</td></tr>
  <tr><td>LMB drag node</td><td>Move selection</td></tr>
  <tr><td>LMB drag pin</td><td>Create link (<code>EditorGraph.Connect</code>)</td></tr>
  <tr><td>Delete / Backspace</td><td>Delete selection, hovered pin links, or hovered link</td></tr>
  <tr><td>F</td><td><code>ZoomToFitOrSelection</code> (pan only; zoom scale is unused)</td></tr>
  <tr><td>Space / Shift+A</td><td>Open node palette (when graph/node focused)</td></tr>
</table>

<h2>Links</h2>
<p>Opposite pin directions, different nodes, matching types or Wildcard. Each input accepts one wire. Helpers may offer Vec4&lt;-&gt;Vec3 split/make and float component auto-complete after a wire attempt.</p>

<h2>Texture drop</h2>
<p>Dropping a <code class="inline">.png</code> onto the graph spawns a <code class="inline">Texture2DNode</code>. Albedo-named images may prompt smart import of sibling maps via <code class="inline">HelperActions.ImportFullMaterial</code>.</p>

<h2>Selection to Properties</h2>
<p><code class="inline">OnSelectionChanged</code> / <code class="inline">INodeControl.OnNodeFocused</code> set <code class="inline">EditorGlobals.PropertyTarget</code> when exactly one node is selected.</p>
"@

$pages["nodes.html"] = "PLACEHOLDER_NODES"
# nodes.html and category pages are generated from nodes-catalog.json below

$pages["preview.html"] = Page "Preview" "$B<span class='sep'>/</span><span>Preview</span>" "preview" @"
<h1>Material Preview</h1>
<p class="lead">Window title <strong>Material Preview</strong> (<code class="inline">IMaterialPreview</code> + <code class="inline">IPreviewView</code> / <code class="inline">I3DPreview</code>). Left sidebar top.</p>
<figure class="doc-figure"><img src="$Img/panel-preview.png" alt="Material Preview" /></figure>

<h2>Camera</h2>
<ul>
  <li>LMB drag -- orbit (yaw/pitch)</li>
  <li>Mouse wheel -- dolly radius (min 0.5)</li>
</ul>

<h2>Model menu</h2>
<p>Button <strong>Model</strong> opens:</p>
<ul>
  <li>Sphere -- <code>PrefabGen.CreateSphere(1)</code> (default on setup)</li>
  <li>Cube -- <code>PrefabGen.CreateCube(2)</code></li>
  <li>Import (FBX/OBJ)... -- FileBrowser then <code>ModelImporter.Load</code></li>
</ul>

<h2>After compile</h2>
<p><code class="inline">ApplyMaterial(userMat)</code> updates the preview mesh. Post-process graphs use a fullscreen quad; raytracer outputs use <code class="inline">RenderKind.Raytraced</code>.</p>
"@

$pages["properties.html"] = Page "Properties" "$B<span class='sep'>/</span><span>Properties</span>" "props" @"
<h1>Properties</h1>
<p class="lead">Shared <code class="inline">IProperties</code> / <code class="inline">IPropertiesEditor</code>. Target is the single selected graph node (<code class="inline">EditorGlobals.PropertyTarget</code>).</p>
<figure class="doc-figure"><img src="$Img/panel-properties.png" alt="Properties" /></figure>

<h2>What appears</h2>
<ul>
  <li>Public readable instance properties except <code>Browsable(false)</code> / <code>HideInEditor</code></li>
  <li>Grouped by <code>[Category]</code> (e.g. Value, Sampling, Mask)</li>
  <li>Search bar filters property names</li>
</ul>

<h2>Also edited on the node</h2>
<p>Many nodes expose inline controls (constant values, texture thumbnails, unconnected pin literals) via <code class="inline">CreateInlineControls</code> on <code class="inline">INodeControl</code>.</p>

<h2>Examples</h2>
<table class="api-table">
  <tr><th>Node</th><th>Notable properties</th></tr>
  <tr><td><code>Texture2DNode</code></td><td><code>IsSRGB</code>, texture path</td></tr>
  <tr><td><code>NormalMapNode</code></td><td><code>FlipY</code></td></tr>
  <tr><td><code>MaterialOutputNode</code></td><td><code>DiscardThreshold</code>, <code>FlipNormalY</code></td></tr>
  <tr><td><code>ComponentMaskNode</code></td><td>R / G / B / A toggles</td></tr>
</table>
"@

$pages["variables.html"] = Page "Variables" "$B<span class='sep'>/</span><span>Variables</span>" "vars" @"
<h1>Variables</h1>
<p class="lead">Window title <strong>Variables</strong> (<code class="inline">IMaterialVars</code>). Tab beside Properties. Bound via <code class="inline">SetGraph</code>.</p>
<figure class="doc-figure"><img src="$Img/panel-variables.png" alt="Variables" /></figure>

<h2>Toolbar</h2>
<p><strong>+ Create Var</strong> adds <code class="inline">uNewVar</code> (with numeric suffix if needed), type Float, default 0.</p>

<h2>Per-variable row</h2>
<ul>
  <li>Name editor</li>
  <li>Type selector: <code class="inline">GraphVarType</code> (Float, Int, Vec2-4, Matrix, String, GraphNode, GameGraph, Tex2D)</li>
  <li>Typed default value editors; Tex2D accepts drag-drop</li>
  <li>Delete control</li>
</ul>

<h2>Using in the graph</h2>
<p>Open the node palette -- Variables category lists graph vars and spawns <code class="inline">MaterialGetVariableNode</code>.</p>
"@

$pages["content-browser.html"] = Page "Content Browser" "$B<span class='sep'>/</span><span>Content Browser</span>" "content" @"
<h1>Content Browser</h1>
<p class="lead">Same <code class="inline">IContent</code> panel as the 3D Scene Editor, docked at the bottom of the Material Editor.</p>
<figure class="doc-figure"><img src="$Img/panel-content.png" alt="Content Browser" /></figure>
<figure class="doc-figure tight"><img src="$Img/panel-content-toolbar.png" alt="Content toolbar" /></figure>

<h2>Material-editor-specific use</h2>
<ul>
  <li>Browse project textures and assets while authoring.</li>
  <li>Drag <code>.png</code> onto the Material Graph to create a <code>Texture2DNode</code>.</li>
  <li>Full browser behavior (filters, search, double-click, prefab drop) matches the Scene Editor Content Browser docs.</li>
</ul>
<p>See also: <a href="../s3d-editor/content-browser.html">3D Scene Editor - Content Browser</a>.</p>
"@

$pages["compile-export.html"] = Page "Compile and Export" "$B<span class='sep'>/</span><span>Compile and Export</span>" "compile" @"
<h1>Compile and Export</h1>
<p class="lead">Toolbar Compile / Export drive <code class="inline">MaterialCompiler</code> and Vulkan / script compile paths.</p>

<h2>Compile (<code>CompileGraph</code>)</h2>
<ol>
  <li><code>MaterialCompiler.Compile(..., "MaterialEditorPreview", temp/material_preview, inlineShaders: true)</code></li>
  <li>Writes preview <code>.cs</code> and fragment/rchit (+ vert for non-RT)</li>
  <li><code>VulkanShaderCompiler.CompileShader</code> -&gt; <code>.spv</code> (errors via <code>IMessageBox</code>)</li>
  <li><code>ScriptManager.CompilePreviewSource</code> for the C# class</li>
  <li>Instantiate <code>UserMaterial</code>; prepare textures / custom resolve</li>
  <li><code>ApplyMaterial</code> on the preview; brief on-screen success status</li>
</ol>
<p>Templates: Full PBR resolve, Simple, Post-Process (+ fullscreen vert), Raytracer chit.</p>

<h2>Export (<code>ExportMaterial</code>)</h2>
<ol>
  <li>FileBrowser save as <code>*.cs</code></li>
  <li>Compile with the chosen class name into the target folder</li>
  <li>SPIR-V compile; write <code>.cs</code></li>
  <li>Write <code>{name}.preview.dat</code> (128x128 PNG thumb via <code>SavePreviewImage</code>)</li>
  <li><code>ResourceManager.LoadMaterial</code> on the exported class</li>
</ol>

<h2>Auto-Clean</h2>
<p>Layouts connected nodes toward the primary output (<code>MaterialOutputNode</code> / Simple / PostProcess search). Animated via <code class="inline">BeginLayoutAnimation</code>. Discarded if the new layout score is worse.</p>
"@

$dir = Join-Path $Root "editor\material-editor"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
foreach ($kv in $pages.GetEnumerator()) {
  if ($kv.Value -eq "PLACEHOLDER_NODES") { continue }
  [IO.File]::WriteAllText((Join-Path $dir $kv.Key), $kv.Value, $Utf8)
  Write-Output "wrote $($kv.Key)"
}

# Node reference pages (per category, every MaterialNode type)
& powershell -NoProfile -File (Join-Path $Root "_generate_material_node_pages.ps1")

# Redirect old single-page stub
$redirect = @"
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta http-equiv="refresh" content="0; url=material-editor/index.html" />
  <link rel="canonical" href="material-editor/index.html" />
  <title>Material Editor - Virtual3D</title>
</head>
<body>
  <p><a href="material-editor/index.html">Material Editor documentation</a></p>
</body>
</html>
"@
[IO.File]::WriteAllText((Join-Path $Root "editor\material-editor.html"), $redirect, $Utf8)
Write-Output "wrote material-editor.html redirect"
Write-Output "done core pages + node reference"
