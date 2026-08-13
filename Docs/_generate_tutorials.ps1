# Generates the Virtual3D Tutorials section under docs/tutorials (ASCII-only).
$ErrorActionPreference = "Stop"
$Root = "C:\GameProjects\docs"
$Out = Join-Path $Root "tutorials"
$Utf8 = New-Object System.Text.UTF8Encoding $true
$Hub = "../assets/editor/editor-hub"
$S3d = "../assets/editor/s3d-editor"
$Mat = "../assets/editor/material-editor"
$Shot = "../assets/tutorials/shots"
$Model = "../assets/tutorials/models"

New-Item -ItemType Directory -Force -Path $Out | Out-Null

$Lessons = @(
  @("01-hub-and-project.html","Hub and project","hub"),
  @("02-create-primitives.html","Create primitives","primitives"),
  @("03-properties-tags-attributes.html","Properties, tags, attributes","properties"),
  @("04-play-vs-stop.html","Play versus Stop","play"),
  @("05-content-browser-and-scenes.html","Content Browser and scenes","content"),
  @("06-minimal-gamenode.html","Minimal GameNode","node"),
  @("07-input-actions.html","Input actions","input"),
  @("08-transforms-lookat.html","Transforms and LookAt","transforms"),
  @("09-hierarchy-get-vs-find.html","Hierarchy: Get versus Find","hierarchy"),
  @("10-tags-and-queries.html","Tags and queries","tags"),
  @("11-raycast-aiming.html","Raycast aiming","raycast"),
  @("12-physics-jump.html","Physics jump","physics"),
  @("13-spawn-destroy-fx.html","Spawn, destroy, FX","spawn"),
  @("14-scheduling-cooldowns.html","Scheduling and cooldowns","timing"),
  @("15-lights-and-camera.html","Lights and camera","lights"),
  @("16-assign-materials.html","Assign materials","materials"),
  @("17-custom-v3d-models.html","Custom V3D models","models"),
  @("18-particle-fx.html","Particle FX","particles"),
  @("19-menu-state-ui.html","Menu, State, and UI","ui"),
  @("20-debugdraw.html","DebugDraw","debug"),
  @("21-package-checklist.html","Package checklist","package"),
  @("22-orb-arena-minigame.html","Orb Arena minigame","capstone")
)

function NavLink([object[]]$item, [string]$active, [int]$number) {
  $label = "$number. $($item[1])"
  $class = if ($active -eq $item[2]) { ' class="active"' } else { '' }
  return "  <a href=`"$($item[0])`" data-search=`"$label`"$class>$label</a>"
}

function Nav([string]$active) {
  $editor = for ($i = 0; $i -lt 5; $i++) { NavLink $Lessons[$i] $active ($i + 1) }
  $craft = for ($i = 5; $i -lt 14; $i++) { NavLink $Lessons[$i] $active ($i + 1) }
  $presentation = for ($i = 14; $i -lt 21; $i++) { NavLink $Lessons[$i] $active ($i + 1) }
  $capstone = NavLink $Lessons[21] $active 22
  $overviewClass = if ($active -eq "index") { ' class="active"' } else { '' }
@"
<nav class="nav-section">
  <h3>Start</h3>
  <a href="../index.html" data-search="home">Home</a>
  <a href="index.html" data-search="tutorials overview"$overviewClass>Tutorials overview</a>
</nav>
<nav class="nav-section">
  <h3>Editor basics</h3>
$($editor -join "`n")
</nav>
<nav class="nav-section">
  <h3>GameNode craft</h3>
$($craft -join "`n")
</nav>
<nav class="nav-section">
  <h3>Presentation</h3>
$($presentation -join "`n")
</nav>
<nav class="nav-section">
  <h3>Capstone</h3>
$capstone
</nav>
<nav class="nav-section">
  <h3>Also</h3>
  <a href="../gems/index.html" data-search="gems">Gems</a>
  <a href="../guide/index.html" data-search="guide">Guide</a>
  <a href="../api/gamenode.html" data-search="gamenode api">GameNode API</a>
  <a href="../editor/index.html" data-search="editor">Editor</a>
  <a href="../api/index.html" data-search="csharp api">C# API</a>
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
  <link href="https://fonts.googleapis.com/css2?family=JetBrains+Mono:wght@400;500&amp;family=Outfit:wght@400;500;600;700&amp;display=swap" rel="stylesheet" />
  <link rel="stylesheet" href="../assets/site.css" />
</head>
<body>
  <button class="mobile-toggle" id="nav-toggle" type="button">Menu</button>
  <div class="shell">
    <aside class="sidebar">
      <a class="brand" href="../index.html">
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
  <script src="../assets/site.js"></script>
</body>
</html>
"@
}

$B = '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Tutorials</a>'
$pages = [ordered]@{}

function Downloads([object[]]$files) {
  if (-not $files -or $files.Count -eq 0) { return "" }
  $items = foreach ($entry in $files) {
    if ($entry -is [hashtable]) {
      $file = [string]$entry.File
      $label = if ($entry.Label) { [string]$entry.Label } else { $file }
    } else {
      $file = [string]$entry
      $label = $file
    }
    "    <li><a class=`"download-btn`" href=`"../assets/tutorials/code/$file`" download>$label</a></li>"
  }
@"
<div class="code-downloads">
  <h2>Download complete code</h2>
  <p>Drop these into your project <code class="inline">scripts/</code> folder (one lesson set at a time if types collide).</p>
  <ul class="download-list">
$($items -join "`n")
  </ul>
</div>
"@
}

function Lesson(
  [int]$number, [string]$title, [string]$active, [string]$lead,
  [string[]]$steps, [string]$extra, [string]$pitfall,
  [string]$apiHref, [string]$apiText, [string]$guideHref, [string]$guideText,
  [string[]]$downloads = @()
) {
  $items = ($steps | ForEach-Object { "  <li>$_</li>" }) -join "`n"
  if ($number -lt 22) {
    $next = $Lessons[$number]
    $nextText = "$($number + 1). $($next[1])"
    $nextHtml = "<p>Next: <a href=`"$($next[0])`">$nextText</a>.</p>"
  } else {
    $nextHtml = '<p>Next: return to the <a href="index.html">Tutorials overview</a>, then extend the arena with your own rules.</p>'
  }
  $downloadHtml = if ($downloads -and $downloads.Count -gt 0) { Downloads $downloads } else { "" }
@"
<h1>$number. $title</h1>
<p class="lead">$lead</p>
<h2>Build it</h2>
<ol>
$items
</ol>
$extra
$downloadHtml
<div class="callout"><strong>Pitfall:</strong> $pitfall</div>
<p>References: <a href="$apiHref">$apiText</a> and <a href="$guideHref">$guideText</a>.</p>
$nextHtml
"@
}

$pages["index.html"] = Page "Tutorials" $B "index" @"
<h1>Tutorials</h1>
<p class="lead">Build one small arena from an empty project to a packaged game. Every lesson leaves behind a concrete editor change or a reusable C# behavior; the capstone combines them into Orb Arena.</p>
<figure class="doc-figure">
  <img src="$Shot/22-arena-overview.png" alt="Orb Arena open in the complete 3D Scene Editor" />
  <figcaption>The full editor chrome around Orb Arena: Scene Graph, Scene View, Properties, Content Browser, and Console work as one loop.</figcaption>
</figure>
<div class="card-grid">
  <a class="card" href="01-hub-and-project.html"><h3>Editor basics</h3><p>Create the project, block out a scene, inspect it, and test safely.</p><div class="meta">lessons 01-05</div></a>
  <a class="card" href="06-minimal-gamenode.html"><h3>GameNode craft</h3><p>Input, transforms, hierarchy, sensing, physics, spawning, and timing.</p><div class="meta">lessons 06-14</div></a>
  <a class="card" href="15-lights-and-camera.html"><h3>Presentation</h3><p>Lighting, materials, V3D models, particles, UI, debugging, and delivery.</p><div class="meta">lessons 15-21</div></a>
  <a class="card" href="22-orb-arena-minigame.html"><h3>Orb Arena</h3><p>Combine the complete tutorial stack into a scored win-or-lose minigame.</p><div class="meta">lesson 22</div></a>
</div>
<h2>How to use this series</h2>
<ol>
  <li>Keep one tutorial project and save after every lesson.</li>
  <li>Type the C# examples, compile, and resolve the first Console error before continuing.</li>
  <li>Use project-relative paths. Tutorial models live under <code class="inline">$Model</code> in these docs and under <code class="inline">models/</code> in your game project.</li>
  <li>Finish each lesson's test before adding the next system.</li>
</ol>
<div class="callout"><strong>Start small.</strong> The final arena is assembled from tested pieces, not written as one large script.</div>
<p>Begin with <a href="01-hub-and-project.html">1. Hub and project</a>. Keep the <a href="../guide/index.html">Guide</a> and <a href="../api/index.html">C# API</a> open for deeper reference.</p>
"@

$pages["01-hub-and-project.html"] = Page "Hub and project" "$B<span class='sep'>/</span><span>Hub and project</span>" "hub" (Lesson 1 "Hub and project" "hub" `
  "Create a clean project root and learn to launch each editor from the Hub. Correct roots make every later scene and resource path portable." `
  @(
    "Open VirtualEditor and choose <strong>Select Project</strong>.",
    "Create or select a folder whose top level contains <code class=`"inline`">project.info</code>; do not select its assets subfolder.",
    "Open <strong>3D Scene Editor</strong> from the Scene category, then return to the Hub and pin it.",
    "Open the project folder in the Code Editor and create folders named <code class=`"inline`">scenes</code>, <code class=`"inline`">scripts</code>, <code class=`"inline`">models</code>, <code class=`"inline`">materials</code>, <code class=`"inline`">fx</code>, and <code class=`"inline`">ui</code>.",
    "Close and reopen the Hub once; verify that the same project path and tools are available."
  ) @"
<figure class="doc-figure"><img src="$Hub/overview.png" alt="Virtual3D Editor Hub overview" /><figcaption>The Hub is the project-aware launcher for scene, shading, UI, code, and packaging tools.</figcaption></figure>
<h2>Path rule</h2>
<p>Code should load <code class="inline">models/crystal.v3d</code>, never a drive-qualified authoring path. The selected project root gives that relative name meaning in both Play and a packaged build.</p>
"@ `
  "Selecting <code class=`"inline`">scenes</code> instead of the folder containing <code class=`"inline`">project.info</code> makes valid resources appear missing." `
  "../api/ref/resourcemanager.html" "ResourceManager" "../guide/01-project-and-hub.html" "Project and Hub")

$pages["02-create-primitives.html"] = Page "Create primitives" "$B<span class='sep'>/</span><span>Create primitives</span>" "primitives" (Lesson 2 "Create primitives" "primitives" `
  "Block out an arena with simple shapes. Primitives establish scale, collision surfaces, and composition before custom art hides structural mistakes." `
  @(
    "In 3D Scene Editor choose <strong>Create - Cube</strong>, rename it <code class=`"inline`">Floor</code>, and set position to (0, -0.5, 0) and scale to (12, 0.5, 12).",
    "Create four Cubes named <code class=`"inline`">WallNorth</code>, <code class=`"inline`">WallSouth</code>, <code class=`"inline`">WallEast</code>, and <code class=`"inline`">WallWest</code>.",
    "Use numeric transforms for matching wall lengths, then use the translate gizmo to place each wall at an arena edge.",
    "Create a Sphere named <code class=`"inline`">PlayerMarker</code> at (0, 0.6, 0) and a Cube named <code class=`"inline`">OrbSpawnA</code> near one corner.",
    "Frame the arena from several angles and confirm the player-sized sphere is small relative to the floor."
  ) @"
<figure class="doc-figure"><img src="$Shot/02-primitives.png" alt="Grounded cube and sphere blockout in Scene View" /><figcaption>Scene View blockout: floor, cube, and sphere establishing scale before custom art.</figcaption></figure>
<h2>Editor procedure</h2>
<p>Switch explicitly between translate, rotate, and scale. Use the gizmo for composition and Properties for exact repeated values. Rename every primitive as soon as its job is known.</p>
"@ `
  "Non-uniformly scaling a future dynamic physics object can produce surprising collision. Keep gameplay actors near uniform scale and use child meshes for visual proportions." `
  "../api/transforms.html" "Transforms" "../guide/02-first-scene.html" "First scene")

$pages["03-properties-tags-attributes.html"] = Page "Properties, tags, attributes" "$B<span class='sep'>/</span><span>Properties, tags, attributes</span>" "properties" (Lesson 3 "Properties, tags, attributes" "properties" `
  "Treat Properties as the contract between authored scene data and runtime code. Names identify one object; tags classify roles; attributes expose safe tuning controls." `
  @(
    "Select <code class=`"inline`">Floor</code> in the Scene Graph and inspect Transform, General, Physics, and Rendering sections.",
    "Set the floor physics type to static and add the tag <code class=`"inline`">arena</code>.",
    "Tag each wall <code class=`"inline`">boundary</code> and tag the player marker <code class=`"inline`">player</code>.",
    "Create the <code class=`"inline`">ArenaTuning</code> GameNode below, compile it, and assign it to a temporary node.",
    "Change Move Speed and Arena Radius in Properties, press Play briefly, then Stop and verify the authored values remain."
  ) @"
<figure class="doc-figure"><img src="$Shot/03-properties.png" alt="Properties panel for selected Cube" /><figcaption>Properties for a selected Cube: Transform, General, Physics, Rendering, and materials.</figcaption></figure>
<pre><code><span class="kw">public class</span> <span class="ty">ArenaTuning</span> : <span class="ty">GameNode</span>
{
    [<span class="ty">ShowInEditor</span>, <span class="ty">Range</span>(1f, 20f)]
    <span class="kw">public float</span> MoveSpeed { <span class="kw">get</span>; <span class="kw">set</span>; } = 6f;

    [<span class="ty">UserProperty</span>]
    <span class="kw">public float</span> ArenaRadius { <span class="kw">get</span>; <span class="kw">set</span>; } = 10f;

    [<span class="ty">HideInEditor</span>]
    <span class="kw">public int</span> RuntimeScore { <span class="kw">get</span>; <span class="kw">private set</span>; }
}</code></pre>
"@ `
  "Do not use a unique object name as a category. Query <code class=`"inline`">boundary</code> tags for all walls; reserve names for individual authored nodes." `
  "../api/ref/showineditorattribute.html" "editor attributes" "../guide/03-gameplay-scripts.html" "Gameplay scripts" `
  @("03-ArenaTuning.cs"))

$pages["04-play-vs-stop.html"] = Page "Play versus Stop" "$B<span class='sep'>/</span><span>Play versus Stop</span>" "play" (Lesson 4 "Play versus Stop" "play" `
  "Play creates runtime behavior; Stop ends that simulation and returns to authored scene work. Learn which changes are durable before scripts begin moving objects." `
  @(
    "Save the scene as <code class=`"inline`">scenes/orb-arena.scene</code> before entering Play.",
    "Record the PlayerMarker position shown in Properties.",
    "Press Play, move or let a test script move PlayerMarker, and watch Console for initialization output.",
    "Press Stop and confirm the scene returns to the saved or authored position.",
    "Change the position while stopped, save again, and repeat the test to prove the edit is durable."
  ) @"
<figure class="doc-figure tight"><img src="$S3d/toolbar-playback.png" alt="Play and Stop toolbar" /><figcaption>Play starts scene runtime; Stop returns control to the editor workflow.</figcaption></figure>
<pre><code><span class="kw">public override void</span> <span class="fn">OnInit</span>()
{
    <span class="fn">AddTag</span>(<span class="st">"runtime-active"</span>);
}

<span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
{
    <span class="fn">MoveAlong</span>(Right, 2f * dt, <span class="ty">TransformSpace</span>.World);
}</code></pre>
"@ `
  "Runtime movement is not scene authoring. If you need a Play result permanently, Stop and reproduce the intended value in editor Properties." `
  "../api/ref/gamenode.html" "GameNode lifecycle" "../guide/09-play-debug-iterate.html" "Play, debug, iterate" `
  @("04-PlayLifecycleDemo.cs"))

$pages["05-content-browser-and-scenes.html"] = Page "Content Browser and scenes" "$B<span class='sep'>/</span><span>Content Browser and scenes</span>" "content" (Lesson 5 "Content Browser and scenes" "content" `
  "Use the Content Browser as the project-relative view of shipping resources, and use scenes as deliberate integration checkpoints." `
  @(
    "Open the Content Browser and locate <code class=`"inline`">scenes/orb-arena.scene</code> under the selected project root.",
    "Create a second scene named <code class=`"inline`">scenes/sandbox.scene</code> for isolated experiments.",
    "Drag one compatible model or material asset from Content Browser into the scene or onto a selected property.",
    "Save, close, and reopen <code class=`"inline`">orb-arena.scene</code>; verify hierarchy names, tags, and transforms.",
    "Remove any absolute paths from script fields and replace them with project-relative names."
  ) @"
<figure class="doc-figure"><img src="$S3d/panel-content.png" alt="Content Browser showing project resources" /><figcaption>Content Browser exposes files as the engine will resolve them from the project root.</figcaption></figure>
<h2>Scene discipline</h2>
<p>Keep <code class="inline">sandbox.scene</code> disposable and keep <code class="inline">orb-arena.scene</code> playable. Integrate only a tested asset or behavior at a time, then save a known-good scene.</p>
"@ `
  "A file visible in Explorer is not necessarily under the active project root. If Content Browser cannot see it, packaging usually cannot include it." `
  "../api/ref/resourcemanager.html" "ResourceManager paths" "../guide/02-first-scene.html" "First scene")

$pages["06-minimal-gamenode.html"] = Page "Minimal GameNode" "$B<span class='sep'>/</span><span>Minimal GameNode</span>" "node" (Lesson 6 "Minimal GameNode" "node" `
  "Build the smallest useful actor: initialize once, update with frame time, and expose only designer-facing values." `
  @(
    "Create <code class=`"inline`">scripts/ArenaPlayer.cs</code> and add the class below.",
    "Compile and fix the first Console error before assigning the class.",
    "Select PlayerMarker and assign <code class=`"inline`">ArenaPlayer</code> as its gameplay class.",
    "Set Speed to 6 in Properties and save the scene.",
    "Press Play and confirm the node receives OnInit and Update without exceptions."
  ) @"
<pre><code><span class="kw">using</span> Virtual3D.World;

<span class="kw">public class</span> <span class="ty">ArenaPlayer</span> : <span class="ty">GameNode</span>
{
    [<span class="ty">ShowInEditor</span>, <span class="ty">Range</span>(1f, 12f)]
    <span class="kw">public float</span> Speed { <span class="kw">get</span>; <span class="kw">set</span>; } = 6f;

    <span class="kw">public override void</span> <span class="fn">OnInit</span>()
    {
        <span class="fn">AddTag</span>(<span class="st">"player"</span>);
    }

    <span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
    {
        <span class="comment">// Frame behavior arrives in the next lessons.</span>
    }
}</code></pre>
"@ `
  "Do not load stable resources or search the hierarchy every frame. Cache those results in <code class=`"inline`">OnInit</code>." `
  "../api/gamenode.html" "GameNode API" "../guide/03-gameplay-scripts.html" "Gameplay scripts" `
  @("06-ArenaPlayer.cs"))

$pages["07-input-actions.html"] = Page "Input actions" "$B<span class='sep'>/</span><span>Input actions</span>" "input" (Lesson 7 "Input actions" "input" `
  "Read semantic actions instead of physical keys. The actor asks to Move, Jump, or Restart while project bindings decide which device produces that intent." `
  @(
    "Open project input settings and bind a two-axis movement action plus <code class=`"inline`">Jump</code> and <code class=`"inline`">Restart</code>.",
    "Add the Update implementation below to ArenaPlayer.",
    "Multiply movement speed by <code class=`"inline`">dt</code> so motion is independent of frame rate.",
    "Press Play and test keyboard and, if available, controller input.",
    "Temporarily change a binding without changing C#; verify the action still drives the actor."
  ) @"
<pre><code><span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
{
    <span class="kw">var</span> move = CurrentInput.Move;
    <span class="kw">var</span> direction = <span class="kw">new</span> <span class="ty">Vector3</span>(move.X, 0f, -move.Y);
    <span class="fn">MoveAlong</span>(direction, Speed * dt, <span class="ty">TransformSpace</span>.World);

    <span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Restart"</span>))
        <span class="fn">RequestRestart</span>();
}</code></pre>
<p><code class="inline">IsActionPressed</code> is an edge: one event when the action begins. Use a held query only for behavior that must continue every frame.</p>
"@ `
  "Calling a pressed-edge action as if it were held can make movement stutter; treating a held action as an edge can trigger restart every frame." `
  "../api/input.html" "Input" "../guide/03-gameplay-scripts.html" "Gameplay scripts" `
  @("07-ArenaPlayer.cs"))

$pages["08-transforms-lookat.html"] = Page "Transforms and LookAt" "$B<span class='sep'>/</span><span>Transforms and LookAt</span>" "transforms" (Lesson 8 "Transforms and LookAt" "transforms" `
  "Make coordinate space explicit. Movement uses a direction and distance; facing uses a world target; child offsets stay local to their parent." `
  @(
    "Add a small child Cube named <code class=`"inline`">FacingMarker</code> under PlayerMarker and place it on local -Z.",
    "Convert the input vector to world movement and skip facing when its length is near zero.",
    "Use <code class=`"inline`">SmoothLookAt</code> on a point ahead in the movement direction.",
    "Move the parent and verify the child marker retains its local offset.",
    "Test at high and low frame rates and confirm distance remains based on Speed times dt."
  ) @"
<figure class="doc-figure"><img src="$Shot/08-transforms-lookat.png" alt="Player facing a crystal LookAt target" /><figcaption>Player with a local FacingMarker aimed toward a crystal target in world space.</figcaption></figure>
<pre><code><span class="kw">var</span> move = CurrentInput.Move;
<span class="kw">var</span> direction = <span class="kw">new</span> <span class="ty">Vector3</span>(move.X, 0f, -move.Y);
<span class="kw">if</span> (direction.LengthSquared &gt; 0.001f)
{
    <span class="fn">MoveAlong</span>(direction, Speed * dt, <span class="ty">TransformSpace</span>.World);
    <span class="fn">SmoothLookAt</span>(WorldPosition + direction, 8f * dt);
}</code></pre>
<p>Use <code class="inline">LocalPosition</code> for a child offset. Use <code class="inline">SetWorldPosition</code> when the target location is stated in scene coordinates.</p>
"@ `
  "Passing a world-space direction to a local-space overload rotates it again. Label vectors by meaning and choose <code class=`"inline`">TransformSpace</code> deliberately." `
  "../api/transforms.html" "Transforms" "../guide/04-transforms-and-motion.html" "Transforms and motion" `
  @("08-ArenaPlayer.cs"))

$pages["09-hierarchy-get-vs-find.html"] = Page "Hierarchy: Get versus Find" "$B<span class='sep'>/</span><span>Hierarchy</span>" "hierarchy" (Lesson 9 "Hierarchy: Get versus Find" "hierarchy" `
  "Use Get for direct actor structure and Find for intentionally flexible nesting. Cache both when the hierarchy is stable." `
  @(
    "Under PlayerMarker create a child named <code class=`"inline`">VisualRoot</code>, then place FacingMarker beneath VisualRoot.",
    "Add a direct component or child that represents the player's collider.",
    "In OnInit use <code class=`"inline`">GetChild</code> for the direct VisualRoot contract.",
    "Use <code class=`"inline`">FindComponent</code> for a render component that may be nested below VisualRoot.",
    "Rename or reparent one nested visual and verify the recursive Find still succeeds."
  ) @"
<figure class="doc-figure"><img src="$Shot/09-hierarchy.png" alt="Player hierarchy in Scene Graph" /><figcaption>Scene Graph: Player with Body and WeaponSocket children.</figcaption></figure>
<pre><code><span class="kw">private</span> <span class="ty">GameNode</span>? _visualRoot;
<span class="kw">private</span> <span class="ty">StaticMeshComponent</span>? _visual;

<span class="kw">public override void</span> <span class="fn">OnInit</span>()
{
    _visualRoot = <span class="fn">GetChild</span>&lt;<span class="ty">GameNode</span>&gt;();
    _visual = <span class="fn">FindComponent</span>&lt;<span class="ty">StaticMeshComponent</span>&gt;();
}</code></pre>
"@ `
  "Using a recursive Find to hide an accidental hierarchy change weakens the actor contract. Use Get when direct ownership is required and fail clearly if it is missing." `
  "../api/gamenode.html#sec-hierarchy" "GameNode hierarchy" "../guide/06-hierarchy-tags-spawn.html" "Hierarchy, tags, spawn" `
  @("09-ArenaPlayer.cs"))

$pages["10-tags-and-queries.html"] = Page "Tags and queries" "$B<span class='sep'>/</span><span>Tags and queries</span>" "tags" (Lesson 10 "Tags and queries" "tags" `
  "Tags describe gameplay roles across the scene. Queries connect independent actors without hard-wiring every reference in the editor." `
  @(
    "Tag PlayerMarker <code class=`"inline`">player</code>, orb spawn markers <code class=`"inline`">orb-spawn</code>, and walls <code class=`"inline`">boundary</code>.",
    "Create three more orb spawn markers and place them around the arena.",
    "Query all <code class=`"inline`">orb-spawn</code> nodes once during arena initialization.",
    "Use <code class=`"inline`">FindNearest</code> to identify the closest orb from the player.",
    "Disable one marker and confirm your game handles an empty or reduced result set."
  ) @"
<pre><code><span class="kw">var</span> spawnPoints = CurrentScene.<span class="fn">FindNodesWithTag</span>(<span class="st">"orb-spawn"</span>);
<span class="kw">var</span> nearestOrb = CurrentScene.<span class="fn">FindNearest</span>&lt;<span class="ty">Orb</span>&gt;(
    WorldPosition, 30f);

<span class="kw">if</span> (nearestOrb != <span class="kw">null</span>)
    DebugDraw.<span class="fn">Line</span>(WorldPosition, nearestOrb.WorldPosition);</code></pre>
"@ `
  "A query can legitimately return no match. Check null and empty collections instead of assuming the authored scene is complete." `
  "../api/current-scene.html" "CurrentScene queries" "../guide/06-hierarchy-tags-spawn.html" "Hierarchy, tags, spawn" `
  @("10-ArenaQueries.cs"))

$pages["11-raycast-aiming.html"] = Page "Raycast aiming" "$B<span class='sep'>/</span><span>Raycast aiming</span>" "raycast" (Lesson 11 "Raycast aiming" "raycast" `
  "Turn facing into perception. A raycast gives a hit point, normal, distance, and node that gameplay can validate before acting." `
  @(
    "Add an <code class=`"inline`">Aim</code> action and bind it to a button.",
    "Cast forward from ArenaPlayer for 20 world units.",
    "Draw the ray and hit point while Play is active.",
    "Accept a target only when <code class=`"inline`">HitGameNode</code> has the tag <code class=`"inline`">orb</code>.",
    "Aim at a wall, an orb, and empty space; verify all three outcomes are distinct."
  ) @"
<figure class="doc-figure"><img src="$Shot/11-raycast.png" alt="Player aiming toward an orb with a beam marker" /><figcaption>Aim visualization: player, beam along facing, and an orb tagged for HitGameNode checks.</figcaption></figure>
<pre><code><span class="kw">var</span> hit = <span class="fn">RayCastForward</span>(20f);
<span class="kw">var</span> end = hit.Hit ? hit.Position : WorldPosition + Forward * 20f;
DebugDraw.<span class="fn">Line</span>(WorldPosition, end);

<span class="kw">if</span> (hit.Hit)
{
    DebugDraw.<span class="fn">Sphere</span>(hit.Position, 0.12f, duration: 0.1f);
    <span class="kw">bool</span> aimedAtOrb = hit.HitGameNode?.<span class="fn">HasTag</span>(<span class="st">"orb"</span>) == <span class="kw">true</span>;
}</code></pre>
<p>A GameNode ray helper ignores its owning subtree, preventing the player's child visual from immediately blocking its own aim.</p>
"@ `
  "Never read hit position or node as meaningful unless <code class=`"inline`">Hit</code> is true. Empty-space aiming needs an explicit fallback endpoint." `
  "../api/raycasting.html" "Raycasting" "../guide/05-raycasts-and-queries.html" "Raycasts and queries" `
  @("11-ArenaPlayer.cs"))

$pages["12-physics-jump.html"] = Page "Physics jump" "$B<span class='sep'>/</span><span>Physics jump</span>" "physics" (Lesson 12 "Physics jump" "physics" `
  "Use authored physics for contact and impulses for jumps. Ground tests gate the action so repeated presses cannot create mid-air thrust." `
  @(
    "Set Floor and walls to static physics with appropriate collision shapes.",
    "Set PlayerMarker to a dynamic body and choose a compact collider.",
    "Bind the semantic <code class=`"inline`">Jump</code> action.",
    "Apply the impulse below only on the pressed edge and only while grounded.",
    "Test on the floor, while rising, while falling, and immediately after landing."
  ) @"
<figure class="doc-figure"><img src="$Shot/12-physics.png" alt="Player cube suspended above the floor for a jump test" /><figcaption>Physics lesson staging: player above a static floor ready for jump / IsGrounded tests.</figcaption></figure>
<pre><code><span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Jump"</span>) &amp;&amp;
    <span class="fn">IsGrounded</span>(0.2f))
{
    <span class="fn">AddImpulse</span>(<span class="ty">Vector3</span>.UnitY * 6.5f,
        <span class="ty">TransformSpace</span>.World);
}</code></pre>
<p>Use transform movement for intentional horizontal control and physics velocity or impulses for dynamic vertical motion. Tune body mass, damping, and jump impulse together.</p>
"@ `
  "A static body cannot respond to an impulse. Also avoid applying jump every held frame; that turns one jump into continuous flight." `
  "../api/physics-motion.html" "Physics and motion" "../guide/04-transforms-and-motion.html" "Transforms and motion" `
  @("12-ArenaPlayer.cs"))

$pages["13-spawn-destroy-fx.html"] = Page "Spawn, destroy, FX" "$B<span class='sep'>/</span><span>Spawn and destroy</span>" "spawn" (Lesson 13 "Spawn, destroy, FX" "spawn" `
  "Create runtime actors at tagged spawn points, remove them at a clear lifecycle boundary, and leave a short visual confirmation." `
  @(
    "Create an <code class=`"inline`">Orb</code> GameNode that adds the tag <code class=`"inline`">orb</code> in OnInit.",
    "Choose one cached <code class=`"inline`">orb-spawn</code> marker and spawn an Orb at its world position.",
    "When the player reaches the orb, increment score before requesting destruction.",
    "Play a collection effect at the saved position.",
    "Spawn a replacement orb at a different marker and verify the old node is no longer queried."
  ) @"
<pre><code><span class="kw">var</span> orb = CurrentScene.<span class="fn">Spawn</span>&lt;<span class="ty">Orb</span>&gt;(
    spawnPoint.WorldPosition, <span class="st">"RuntimeOrb"</span>);

<span class="kw">var</span> collectedAt = orb.WorldPosition;
CurrentScene.<span class="fn">PlayFX</span>(<span class="st">"fx/orb-collect.particlefx.json"</span>, collectedAt);
CurrentScene.<span class="fn">Destroy</span>(orb);</code></pre>
<p>Capture needed data before Destroy and stop using that node afterward. Let the spawned type establish its own tags and cached references in OnInit.</p>
"@ `
  "Continuing to move, query, or read an actor after requesting Destroy creates timing-dependent bugs. Treat it as unavailable immediately." `
  "../api/ref/currentscene.html" "CurrentScene" "../guide/06-hierarchy-tags-spawn.html" "Hierarchy, tags, spawn" `
  @("13-Orb.cs", "13-OrbSpawner.cs"))

$pages["14-scheduling-cooldowns.html"] = Page "Scheduling and cooldowns" "$B<span class='sep'>/</span><span>Scheduling</span>" "timing" (Lesson 14 "Scheduling and cooldowns" "timing" `
  "Use a numeric cooldown for repeated frame-tested actions and the scene scheduler for one-shot future work." `
  @(
    "Add a float <code class=`"inline`">_dashCooldown</code> to ArenaPlayer.",
    "Reduce it by dt without allowing values below zero.",
    "Permit Dash only when the timer is zero, then reset it to 0.75 seconds.",
    "Use <code class=`"inline`">InvokeAfter</code> to respawn an orb after a collection delay.",
    "Stop the scene before the callback fires and confirm teardown does not leak work into the editor."
  ) @"
<pre><code>_dashCooldown = MathF.<span class="fn">Max</span>(0f, _dashCooldown - dt);
<span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Dash"</span>) &amp;&amp;
    _dashCooldown == 0f)
{
    <span class="fn">MoveAlong</span>(Forward, 2.5f, <span class="ty">TransformSpace</span>.World);
    _dashCooldown = 0.75f;
}

<span class="fn">InvokeAfter</span>(1.0f, () =&gt; <span class="fn">SpawnNextOrb</span>());</code></pre>
<p>Timers are best when Update continuously needs the remaining value. Scheduler jobs are best when only the future event matters.</p>
"@ `
  "Calling <code class=`"inline`">InvokeAfter</code> every frame schedules hundreds of callbacks. Schedule once at the event boundary." `
  "../api/timing-debug.html" "Timing and debug" "../guide/09-play-debug-iterate.html" "Play, debug, iterate" `
  @("14-ArenaPlayer.cs"))

$pages["15-lights-and-camera.html"] = Page "Lights and camera" "$B<span class='sep'>/</span><span>Lights and camera</span>" "lights" (Lesson 15 "Lights and camera" "lights" `
  "Light the play space for navigation and frame it with a camera that communicates boundaries, threats, and collectible locations." `
  @(
    "Create a directional light for broad arena illumination and rotate it to produce readable wall and player shadows.",
    "Add two colored point lights near opposite orb spawn corners; keep their ranges inside the arena.",
    "Create or select the game camera and place it above and behind the player start.",
    "Attach the follow behavior below and assign PlayerMarker as Target.",
    "Test the entire arena path and adjust offset, smoothing, and clipping so walls never hide the player for long."
  ) @"
<figure class="doc-figure"><img src="$Shot/15-lights.png" alt="Crystal and prism lit by a point light" /><figcaption>Readable lighting on custom V3D props before camera follow is attached.</figcaption></figure>
<pre><code><span class="kw">public class</span> <span class="ty">ArenaCamera</span> : <span class="ty">GameNode</span>
{
    [<span class="ty">ShowInEditor</span>] <span class="kw">public GameNode</span>? Target { <span class="kw">get</span>; <span class="kw">set</span>; }

    <span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
    {
        <span class="kw">if</span> (Target == <span class="kw">null</span>) <span class="kw">return</span>;
        <span class="fn">Follow</span>(Target, <span class="kw">new</span> <span class="ty">Vector3</span>(0f, 8f, 10f), 7f, dt);
        <span class="fn">SmoothLookAt</span>(Target.WorldPosition, 6f * dt);
    }
}</code></pre>
"@ `
  "Do not compensate for poor light placement with extreme intensity. Check range, direction, shadow cost, and camera exposure first." `
  "../api/ref/gamelight3d.html" "GameLight3D" "../guide/07-materials-and-fx.html" "Materials and FX" `
  @("15-ArenaCamera.cs"))

$pages["16-assign-materials.html"] = Page "Assign materials" "$B<span class='sep'>/</span><span>Assign materials</span>" "materials" (Lesson 16 "Assign materials" "materials" `
  "Give each gameplay role a surface language: neutral floor, dangerous hazards, bright collectibles, and calm boundaries." `
  @(
    "Open Material Editor from the Hub and create <code class=`"inline`">materials/arena-floor</code> with moderate roughness.",
    "Create an emissive <code class=`"inline`">materials/orb</code> and a high-contrast <code class=`"inline`">materials/hazard</code>.",
    "Compile and save each material below the project root.",
    "Drag the floor material from Content Browser onto Floor and assign hazard material to hazard previews.",
    "Load and apply the orb material in code for runtime-spawned visuals."
  ) @"
<figure class="doc-figure"><img src="$Mat/overview.png" alt="Material Editor overview" /><figcaption>Use the graph and preview together, then save a reusable project-relative material.</figcaption></figure>
<pre><code><span class="kw">var</span> orbMaterial = ResourceManager.<span class="fn">LoadMaterial</span>(
    <span class="st">"materials/orb.cs"</span>);
<span class="kw">if</span> (orbMaterial != <span class="kw">null</span>)
    <span class="fn">SetMaterial</span>(orbMaterial);</code></pre>
"@ `
  "A material editor preview is not the final lighting environment. Validate roughness, emissive, transparency, and scale again in the arena." `
  "../api/ref/material.html" "Material" "../guide/07-materials-and-fx.html" "Materials and FX" `
  @("16-OrbVisual.cs"))

$pages["17-custom-v3d-models.html"] = Page "Custom V3D models" "$B<span class='sep'>/</span><span>Custom V3D models</span>" "models" (Lesson 17 "Custom V3D models" "models" `
  "Author tutorial props as JSON mesh defs, compile them to little-endian V3D1 files, inspect them in Content Browser, and load the same project-relative paths from gameplay code." `
  @(
    "Open <code class=`"inline`">docs/assets/tutorials/tutorial-meshes.json</code> and inspect each prop: material rgba, primitive type, and params (height, radius, segments).",
    "Run Tutorials docs capture (or the in-editor converter) so <code class=`"inline`">TutorialV3dWriter</code> expands primitives and writes <code class=`"inline`">crystal.v3d</code>, <code class=`"inline`">prism.v3d</code>, <code class=`"inline`">hazard_spike.v3d</code>, and <code class=`"inline`">beam.v3d</code>.",
    "Confirm the same files exist under <code class=`"inline`">YProject/assets/tutorials/models/</code> and <code class=`"inline`">docs/assets/tutorials/models/</code>.",
    "Refresh Content Browser and drag each model into <code class=`"inline`">sandbox.scene</code> to check orientation, normals, scale, and bounds.",
    "Load <code class=`"inline`">assets/tutorials/models/crystal.v3d</code> with ResourceManager for the orb visual, and use the spike model for hazards."
  ) @"
<figure class="doc-figure"><img src="$Shot/17-v3d-closeup.png" alt="Crystal, prism, and hazard spike V3D props lined up" /><figcaption>JSON-authored V3D props: crystal, prism, and hazard spike on a grounded floor.</figcaption></figure>
<h2>JSON to V3D</h2>
<p>Edit <code class="inline">tutorial-meshes.json</code> (primitives like <code class="inline">octahedron</code>, <code class="inline">cone</code>, <code class="inline">tri_prism</code>, <code class="inline">box</code>). <code class="inline">TutorialV3dWriter</code> expands geometry and writes V3D1 v2 matching the engine reader. Prefer changing JSON over hand-editing binary.</p>
<pre><code><span class="kw">var</span> crystal = ResourceManager.<span class="fn">LoadV3d</span>(
    <span class="st">"assets/tutorials/models/crystal.v3d"</span>);
<span class="kw">if</span> (crystal == <span class="kw">null</span>)
    <span class="kw">throw new</span> <span class="ty">InvalidOperationException</span>(
        <span class="st">"Missing crystal.v3d"</span>);</code></pre>
"@ `
  "Do not invent a second binary layout. The reader in <code class=`"inline`">V3dSceneLoader</code> and <code class=`"inline`">TutorialV3dWriter</code> define the contract; a wrong count shifts every later field." `
  "../api/ref/resourcemanager.html" "ResourceManager.LoadV3d" "../guide/07-materials-and-fx.html" "Materials and FX" `
  @("17-LoadCrystal.cs"))

$pages["18-particle-fx.html"] = Page "Particle FX" "$B<span class='sep'>/</span><span>Particle FX</span>" "particles" (Lesson 18 "Particle FX" "particles" `
  "Use short effects as event punctuation: a burst confirms collection, a warning telegraphs danger, and a trail shows motion." `
  @(
    "Open Particle FX from the Hub and create <code class=`"inline`">fx/orb-collect.particlefx.json</code>.",
    "Use a short lifetime, outward velocity, a bright-to-transparent color curve, and bounded particle count.",
    "Create a distinct <code class=`"inline`">fx/hazard-hit.particlefx.json</code> with warmer color and sharper motion.",
    "Trigger the collection effect at the orb's saved world position before destruction.",
    "Test repeated collections and watch performance and visual overlap."
  ) @"
<pre><code>CurrentScene.<span class="fn">PlayFX</span>(
    <span class="st">"fx/orb-collect.particlefx.json"</span>,
    collectedAt,
    autoBegin: <span class="kw">true</span>);

<span class="kw">var</span> warning = CurrentScene.<span class="fn">PlayFX</span>(
    <span class="st">"fx/hazard-warning.particlefx.json"</span>, hazard.WorldPosition);</code></pre>
<p>Use <code class="inline">PlayFX</code> for one-shots. Keep a ParticleFXNode reference only when gameplay needs to reposition, pause, or stop a persistent emitter.</p>
"@ `
  "Unbounded emission, long lifetimes, and stacking one-shots can multiply particle count quickly. Test the worst repeated gameplay case." `
  "../api/particle-fx.html" "Particle FX API" "../guide/07-materials-and-fx.html" "Materials and FX" `
  @("18-OrbFx.cs"))

$pages["19-menu-state-ui.html"] = Page "Menu, State, and UI" "$B<span class='sep'>/</span><span>Menu and UI</span>" "ui" (Lesson 19 "Menu, State, and UI" "ui" `
  "Let State own screen lifetime and let saved UI layouts own visual structure. Named controls provide the narrow bridge between them." `
  @(
    "In GUI Designer create <code class=`"inline`">ui/orb-arena.ui</code> with labels named <code class=`"inline`">Score Label</code>, <code class=`"inline`">Time Label</code>, and <code class=`"inline`">Result Label</code>.",
    "Create <code class=`"inline`">ui/main-menu.ui</code> with buttons named <code class=`"inline`">Play</code> and <code class=`"inline`">Quit</code>.",
    "Create an <code class=`"inline`">OrbArenaState</code>, load the HUD in InitState, and cache controls by exact name.",
    "Bind the menu Play button once and transition to the gameplay State.",
    "Update score and time labels only when their displayed values change."
  ) @"
<pre><code><span class="kw">public class</span> <span class="ty">OrbArenaState</span> : <span class="ty">State</span>
{
    <span class="kw">private</span> <span class="ty">TextLabel</span>? _score;

    <span class="kw">public override void</span> <span class="fn">InitState</span>()
    {
        <span class="kw">base</span>.<span class="fn">InitState</span>();
        <span class="kw">var</span> hud = ResourceManager.<span class="fn">LoadUI</span>(
            <span class="st">"ui/orb-arena.ui"</span>, Window.ClientSize);
        UI.<span class="fn">AddCollection</span>(hud);
        _score = hud.<span class="fn">FindControl</span>&lt;<span class="ty">TextLabel</span>&gt;(<span class="st">"Score Label"</span>);
    }

    <span class="kw">public void</span> <span class="fn">SetScore</span>(<span class="kw">int</span> value)
    {
        <span class="kw">if</span> (_score != <span class="kw">null</span>) _score.Text = <span class="st">"Orbs: "</span> + value;
    }
}</code></pre>
"@ `
  "A renamed control makes <code class=`"inline`">FindControl</code> return null. Check every loaded layout and control, and bind events once rather than every frame." `
  "../api/gui/game.html" "Game UI" "../guide/08-menus-and-ui.html" "Menus and UI" `
  @("19-OrbArenaState.cs"))

$pages["20-debugdraw.html"] = Page "DebugDraw" "$B<span class='sep'>/</span><span>DebugDraw</span>" "debug" (Lesson 20 "DebugDraw" "debug" `
  "Draw invisible assumptions in world space. Rays, ranges, spawn points, and normals become inspectable evidence instead of guesses." `
  @(
    "Add a <code class=`"inline`">Debug</code> action that toggles a private visualization flag.",
    "Draw the player's aim ray and a sphere at every orb spawn point.",
    "Draw a circle or line that communicates hazard activation range.",
    "On ray hits, draw a short line from hit position along the surface normal.",
    "Disable the toggle and confirm normal gameplay has no persistent debug clutter."
  ) @"
<pre><code><span class="kw">if</span> (_showDebug)
{
    <span class="kw">foreach</span> (<span class="kw">var</span> point <span class="kw">in</span> _orbSpawns)
        DebugDraw.<span class="fn">Sphere</span>(point.WorldPosition, 0.2f);

    <span class="kw">var</span> hit = <span class="fn">RayCastForward</span>(20f);
    <span class="kw">var</span> end = hit.Hit ? hit.Position : WorldPosition + Forward * 20f;
    DebugDraw.<span class="fn">Line</span>(WorldPosition, end);
    <span class="kw">if</span> (hit.Hit)
        DebugDraw.<span class="fn">Line</span>(hit.Position, hit.Position + hit.Normal);
}</code></pre>
"@ `
  "Debug geometry is only useful when its space and lifetime match the question. A world point drawn as a local offset can confidently display the wrong answer." `
  "../api/ref/debugdraw.html" "DebugDraw" "../guide/09-play-debug-iterate.html" "Play, debug, iterate" `
  @("20-ArenaPlayer.cs"))

$pages["21-package-checklist.html"] = Page "Package checklist" "$B<span class='sep'>/</span><span>Package checklist</span>" "package" (Lesson 21 "Package checklist" "package" `
  "Prove that the project works without editor conveniences. Packaging is a resource, startup, and lifecycle test, not merely a build button." `
  @(
    "Stop Play, save all scripts, UI layouts, materials, FX, models, and <code class=`"inline`">orb-arena.scene</code>.",
    "Resolve every compile error and inspect the first runtime exception in Console.",
    "Search code and serialized properties for drive-qualified paths; replace them with project-relative paths.",
    "Open Project Manager, set the startup State or scene, review metadata, and produce a clean package.",
    "Launch the packaged output separately and test menu, movement, jump, collection, hazard loss, win, restart, and exit.",
    "Move or archive the source project temporarily and repeat a smoke test so accidental source-tree dependencies are exposed."
  ) @"
<h2>Shipping inventory</h2>
<ul>
  <li><code class="inline">scenes/orb-arena.scene</code> and the startup State registration.</li>
  <li><code class="inline">assets/tutorials/models/crystal.v3d</code>, <code class="inline">prism.v3d</code>, and <code class="inline">hazard_spike.v3d</code>.</li>
  <li>Referenced materials, particle FX, UI layouts, input bindings, scripts, and fonts.</li>
</ul>
<pre><code><span class="comment">// Good: package-relative resource lookup.</span>
<span class="kw">var</span> crystal = ResourceManager.<span class="fn">LoadV3d</span>(
    <span class="st">"assets/tutorials/models/crystal.v3d"</span>);</code></pre>
"@ `
  "A successful editor Play session does not prove that a packaged build contains an asset. Run the produced game from its output folder." `
  "../api/ref/resourcemanager.html" "ResourceManager" "../guide/09-play-debug-iterate.html" "Play, debug, iterate" `
  @("17-LoadCrystal.cs"))

$pages["22-orb-arena-minigame.html"] = Page "Orb Arena minigame" "$B<span class='sep'>/</span><span>Orb Arena</span>" "capstone" (Lesson 22 "Orb Arena minigame" "capstone" `
  "Combine input, movement, hierarchy, tags, raycasts, physics, spawning, scheduling, custom V3D models, and State-owned UI into a complete timed arena." `
  @(
    "Create <code class=`"inline`">OrbArenaState</code> as the session owner. Give it score, target score, remaining time, phase, HUD controls, and references to the arena root and player.",
    "Build the arena scene hierarchy: static floor and walls, tagged orb spawn markers, tagged hazard spawn markers, a camera, lights, and a Player root with collider and visual children.",
    "Attach <code class=`"inline`">ArenaPlayer</code>. Reuse semantic Move, Jump, Dash, and Restart actions; keep movement frame-rate independent and gate jump with IsGrounded.",
    "Generate tutorial models from <code class=`"inline`">tutorial-meshes.json</code> via docs capture / <code class=`"inline`">TutorialV3dWriter</code>. Use <code class=`"inline`">crystal.v3d</code> for orbs, <code class=`"inline`">prism.v3d</code> for score props, and <code class=`"inline`">hazard_spike.v3d</code> for hazards.",
    "Cache <code class=`"inline`">orb-spawn</code> and <code class=`"inline`">hazard-spawn</code> queries when the State begins. Spawn one collectible and several hazards from those authored positions.",
    "When the player overlaps or intentionally aims at a crystal, capture its position, destroy it, play collection FX, increment score, update HUD, and schedule the next orb.",
    "Make hazards telegraph with particles, then damage or end the run on contact. Use tags to distinguish hazards, orbs, player, and arena boundaries.",
    "Win when score reaches the target. Lose when time reaches zero or a lethal hazard is touched. Freeze scoring and input after either terminal result.",
    "Show the result in <code class=`"inline`">Result Label</code>. On Restart, tear down runtime actors, reset score and time, reposition the player, and begin a fresh round without stacking another gameplay State.",
    "Run the full package checklist and test two wins, two losses, rapid restart, and exit from a fresh packaged launch."
  ) @"
<figure class="doc-figure"><img src="$Shot/22-arena-overview.png" alt="Orb Arena in the full 3D Scene Editor" /><figcaption>Full editor chrome around the Orb Arena layout.</figcaption></figure>
<figure class="doc-figure"><img src="$Shot/22-arena-view.png" alt="Orb Arena viewport" /><figcaption>Scene View: player, crystals, spikes, and floor framed for the minigame.</figcaption></figure>

<h2>State owns the round</h2>
<pre><code><span class="kw">public enum</span> <span class="ty">ArenaPhase</span> { Playing, Won, Lost }

<span class="kw">public class</span> <span class="ty">OrbArenaState</span> : <span class="ty">State</span>
{
    <span class="kw">private const int</span> TargetScore = 8;
    <span class="kw">private int</span> _score;
    <span class="kw">private float</span> _timeLeft = 60f;
    <span class="kw">private</span> <span class="ty">ArenaPhase</span> _phase;
    <span class="kw">private</span> <span class="ty">TextLabel</span>? _scoreLabel;
    <span class="kw">private</span> <span class="ty">TextLabel</span>? _timeLabel;
    <span class="kw">private</span> <span class="ty">TextLabel</span>? _resultLabel;

    <span class="kw">public override void</span> <span class="fn">InitState</span>()
    {
        <span class="kw">base</span>.<span class="fn">InitState</span>();
        <span class="fn">LoadHud</span>();
        <span class="fn">BeginRound</span>();
    }

    <span class="kw">private void</span> <span class="fn">BeginRound</span>()
    {
        _score = 0;
        _timeLeft = 60f;
        _phase = <span class="ty">ArenaPhase</span>.Playing;
        <span class="fn">ResetPlayer</span>();
        <span class="fn">DestroyRuntimeActors</span>();
        <span class="fn">SpawnNextOrb</span>();
        <span class="fn">SpawnHazards</span>();
        <span class="fn">RefreshHud</span>();
    }
}</code></pre>
<p>The State owns round-level truth. The player owns movement and local sensing. Orbs and hazards own their visual and contact behavior. This boundary makes restart deterministic.</p>

<h2>Player actor</h2>
<pre><code><span class="kw">public class</span> <span class="ty">ArenaPlayer</span> : <span class="ty">GameNode</span>
{
    [<span class="ty">ShowInEditor</span>, <span class="ty">Range</span>(1f, 12f)]
    <span class="kw">public float</span> Speed { <span class="kw">get</span>; <span class="kw">set</span>; } = 6f;
    <span class="kw">private float</span> _dashCooldown;

    <span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
    {
        <span class="kw">if</span> (!RoundIsPlaying) <span class="kw">return</span>;
        <span class="kw">var</span> input = CurrentInput.Move;
        <span class="kw">var</span> direction = <span class="kw">new</span> <span class="ty">Vector3</span>(input.X, 0f, -input.Y);
        <span class="kw">if</span> (direction.LengthSquared &gt; 0.001f)
        {
            <span class="fn">MoveAlong</span>(direction, Speed * dt, <span class="ty">TransformSpace</span>.World);
            <span class="fn">SmoothLookAt</span>(WorldPosition + direction, 8f * dt);
        }

        <span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Jump"</span>) &amp;&amp; <span class="fn">IsGrounded</span>())
            <span class="fn">AddImpulse</span>(<span class="ty">Vector3</span>.UnitY * 6.5f, <span class="ty">TransformSpace</span>.World);

        _dashCooldown = MathF.<span class="fn">Max</span>(0f, _dashCooldown - dt);
    }
}</code></pre>

<h2>Spawn crystals and hazards</h2>
<pre><code><span class="kw">private void</span> <span class="fn">SpawnNextOrb</span>()
{
    <span class="kw">if</span> (_phase != <span class="ty">ArenaPhase</span>.Playing || _orbSpawns.Count == 0)
        <span class="kw">return</span>;

    <span class="kw">var</span> point = _orbSpawns[GameRandom.<span class="fn">Range</span>(0, _orbSpawns.Count)];
    <span class="kw">var</span> orb = CurrentScene.<span class="fn">Spawn</span>&lt;<span class="ty">Orb</span>&gt;(
        point.WorldPosition, <span class="st">"RuntimeCrystal"</span>);
    orb.<span class="fn">SetVisual</span>(ResourceManager.<span class="fn">LoadV3d</span>(
        <span class="st">"assets/tutorials/models/crystal.v3d"</span>));
}

<span class="kw">private void</span> <span class="fn">SpawnHazard</span>(<span class="ty">GameNode</span> point)
{
    <span class="kw">var</span> hazard = CurrentScene.<span class="fn">Spawn</span>&lt;<span class="ty">ArenaHazard</span>&gt;(
        point.WorldPosition, <span class="st">"RuntimeHazard"</span>);
    hazard.<span class="fn">SetVisual</span>(ResourceManager.<span class="fn">LoadV3d</span>(
        <span class="st">"assets/tutorials/models/hazard_spike.v3d"</span>));
}</code></pre>
<p>Keep marker selection separate from actor construction. The scene says where things may appear; each type says what a spawned thing is.</p>

<h2>Collect, score, and respawn</h2>
<pre><code><span class="kw">public void</span> <span class="fn">Collect</span>(<span class="ty">Orb</span> orb)
{
    <span class="kw">if</span> (_phase != <span class="ty">ArenaPhase</span>.Playing) <span class="kw">return</span>;
    <span class="kw">var</span> position = orb.WorldPosition;
    CurrentScene.<span class="fn">Destroy</span>(orb);
    CurrentScene.<span class="fn">PlayFX</span>(
        <span class="st">"fx/orb-collect.particlefx.json"</span>, position);

    _score++;
    <span class="fn">RefreshHud</span>();
    <span class="kw">if</span> (_score &gt;= TargetScore)
        <span class="fn">Finish</span>(<span class="ty">ArenaPhase</span>.Won, <span class="st">"Arena cleared!"</span>);
    <span class="kw">else</span>
        SceneScheduler.<span class="fn">InvokeAfter</span>(1f, <span class="fn">SpawnNextOrb</span>);
}</code></pre>

<h2>Time, loss, and restart</h2>
<pre><code><span class="kw">public override void</span> <span class="fn">UpdateState</span>(<span class="kw">float</span> dt)
{
    <span class="kw">if</span> (_phase == <span class="ty">ArenaPhase</span>.Playing)
    {
        _timeLeft = MathF.<span class="fn">Max</span>(0f, _timeLeft - dt);
        <span class="fn">RefreshTime</span>();
        <span class="kw">if</span> (_timeLeft == 0f)
            <span class="fn">Finish</span>(<span class="ty">ArenaPhase</span>.Lost, <span class="st">"Time expired"</span>);
    }

    <span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Restart"</span>) &amp;&amp;
        _phase != <span class="ty">ArenaPhase</span>.Playing)
        <span class="fn">BeginRound</span>();
}

<span class="kw">private void</span> <span class="fn">Finish</span>(<span class="ty">ArenaPhase</span> phase, <span class="kw">string</span> message)
{
    _phase = phase;
    <span class="kw">if</span> (_resultLabel != <span class="kw">null</span>)
        _resultLabel.Text = message + <span class="st">" Press Restart."</span>;
}</code></pre>

<h2>Acceptance test</h2>
<ol>
  <li>The menu starts exactly one fresh OrbArenaState.</li>
  <li>Move, facing, jump, and dash remain stable at different frame rates.</li>
  <li>Every crystal uses <code class="inline">crystal.v3d</code>, scores once, plays FX once, and is replaced after the intended delay.</li>
  <li>Hazards use <code class="inline">hazard_spike.v3d</code>, communicate danger, and cannot trigger multiple terminal transitions.</li>
  <li>HUD score and time remain correct through win, loss, and restart.</li>
  <li>Restart clears old runtime nodes and scheduler effects instead of stacking a second round.</li>
  <li>The packaged build starts from the menu and resolves all models, UI, materials, scenes, and FX without source-tree paths.</li>
</ol>
"@ `
  "Restart is teardown plus initialization, not just setting score to zero. Cancel or invalidate pending callbacks and destroy old runtime actors before spawning the next round." `
  "../api/gamenode.html" "GameNode API" "../guide/index.html" "General Guide" `
  @("22-ArenaPlayer.cs", "22-Orb.cs", "22-OrbArenaState.cs"))

foreach ($kv in $pages.GetEnumerator()) {
  $path = Join-Path $Out $kv.Key
  [System.IO.File]::WriteAllText($path, $kv.Value, $Utf8)
  Write-Output "wrote tutorials\$($kv.Key)"
}
Write-Output "done $($pages.Count) tutorial pages"
