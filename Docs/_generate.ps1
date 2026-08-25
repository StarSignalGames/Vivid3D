# Generates Virtual3D documentation under GameProjects/docs
# ASCII-only content (avoid smart dashes / arrows).
$ErrorActionPreference = "Stop"
$Root = "C:\GameProjects\docs"
$Utf8 = New-Object System.Text.UTF8Encoding $true

function NavApi([string]$active) {
@"
<nav class="nav-section">
  <h3>Start</h3>
  <a href="../index.html" data-search="home">Home</a>
  <a href="index.html" data-search="api overview"$(if($active -eq 'overview'){' class="active"'})>API overview</a>
</nav>
<nav class="nav-section">
  <h3>Gameplay</h3>
  <a href="gamenode.html" data-search="gamenode"$(if($active -eq 'gamenode'){' class="active"'})>GameNode</a>
  <a href="transforms.html" data-search="transform lookat"$(if($active -eq 'transforms'){' class="active"'})>Transforms</a>
  <a href="raycasting.html" data-search="raycast pick"$(if($active -eq 'raycasting'){' class="active"'})>Raycasting</a>
  <a href="physics-motion.html" data-search="physics impulse motion"$(if($active -eq 'physics'){' class="active"'})>Physics and motion</a>
  <a href="current-scene.html" data-search="currentscene spawn"$(if($active -eq 'scene'){' class="active"'})>CurrentScene</a>
  <a href="input.html" data-search="input action"$(if($active -eq 'input'){' class="active"'})>Input</a>
  <a href="particle-fx.html" data-search="particle fx"$(if($active -eq 'pfx'){' class="active"'})>ParticleFXNode</a>
</nav>
<nav class="nav-section">
  <h3>GUI</h3>
  <a href="gui/index.html" data-search="gui ui overview"$(if($active -eq 'gui'){' class="active"'})>GUI overview</a>
  <a href="gui/core.html" data-search="uicontrol gameui"$(if($active -eq 'gui-core'){' class="active"'})>UIControl and GameUI</a>
  <a href="gui/widgets.html" data-search="button label input slider"$(if($active -eq 'gui-widgets'){' class="active"'})>Widgets</a>
  <a href="gui/layout.html" data-search="vbox hbox splitter dock"$(if($active -eq 'gui-layout'){' class="active"'})>Layout and docking</a>
  <a href="gui/theming.html" data-search="theme font icon draw2d"$(if($active -eq 'gui-theme'){' class="active"'})>Theming and drawing</a>
  <a href="gui/game.html" data-search="hud menu game ui"$(if($active -eq 'gui-game'){' class="active"'})>In-game UI</a>
  <a href="gui/editor.html" data-search="ieditorwindow tool window"$(if($active -eq 'gui-editor'){' class="active"'})>Editor windows</a>
</nav>
<nav class="nav-section">
  <h3>Utilities</h3>
  <a href="math-random.html" data-search="gamemaths gamerandom"$(if($active -eq 'math'){' class="active"'})>Math and random</a>
  <a href="timing-debug.html" data-search="scheduler debugdraw"$(if($active -eq 'timing'){' class="active"'})>Timing and debug</a>
</nav>
<nav class="nav-section">
  <h3>Reference</h3>
  <a href="ref/index.html" data-search="member reference">All types</a>
  <a href="gamenode.html" data-search="gamenode members"$(if($active -eq 'gamenode'){' class="active"'})>GameNode</a>
  <a href="ref/graphnode.html" data-search="graphnode members">GraphNode</a>
  <a href="ref/gameobject.html" data-search="gameobject members">GameObject</a>
  <a href="ref/currentscene.html" data-search="currentscene members">CurrentScene</a>
  <a href="ref/gameinput.html" data-search="gameinput members">GameInput</a>
  <a href="ref/iwindow.html" data-search="iwindow members">IWindow</a>
  <a href="ref/index.html" data-search="more reference">More...</a>
</nav>
<nav class="nav-section">
  <h3>Also</h3>
  <a href="../tutorials/index.html" data-search="tutorials">Tutorials</a>
  <a href="../gems/index.html" data-search="gems">Gems</a>
  <a href="../guide/index.html" data-search="general guide">General Guide</a>
  <a href="../editor/index.html" data-search="editor tools">Editor tools</a>
</nav>
"@
}

function NavGui([string]$active) {
@"
<nav class="nav-section">
  <h3>Start</h3>
  <a href="../../index.html" data-search="home">Home</a>
  <a href="../index.html" data-search="api overview">API overview</a>
</nav>
<nav class="nav-section">
  <h3>GUI</h3>
  <a href="index.html" data-search="gui ui overview"$(if($active -eq 'gui'){' class="active"'})>GUI overview</a>
  <a href="core.html" data-search="uicontrol gameui"$(if($active -eq 'gui-core'){' class="active"'})>UIControl and GameUI</a>
  <a href="widgets.html" data-search="button label input slider"$(if($active -eq 'gui-widgets'){' class="active"'})>Widgets</a>
  <a href="layout.html" data-search="vbox hbox splitter dock"$(if($active -eq 'gui-layout'){' class="active"'})>Layout and docking</a>
  <a href="theming.html" data-search="theme font icon draw2d"$(if($active -eq 'gui-theme'){' class="active"'})>Theming and drawing</a>
  <a href="game.html" data-search="hud menu game ui"$(if($active -eq 'gui-game'){' class="active"'})>In-game UI</a>
  <a href="editor.html" data-search="ieditorwindow tool window"$(if($active -eq 'gui-editor'){' class="active"'})>Editor windows</a>
</nav>
<nav class="nav-section">
  <h3>Gameplay API</h3>
  <a href="../gamenode.html" data-search="gamenode">GameNode</a>
  <a href="../current-scene.html" data-search="currentscene">CurrentScene</a>
  <a href="../ref/index.html" data-search="member reference">Member reference</a>
  <a href="../gamenode.html" data-search="gamenode ref">GameNode ref</a>
  <a href="../ref/graphnode.html" data-search="graphnode ref">GraphNode ref</a>
  <a href="../ref/ieditorwindow.html" data-search="ieditorwindow">IEditorWindow ref</a>
</nav>
<nav class="nav-section">
  <h3>Also</h3>
  <a href="../../tutorials/index.html" data-search="tutorials">Tutorials</a>
  <a href="../../gems/index.html" data-search="gems">Gems</a>
  <a href="../../guide/index.html" data-search="general guide">General Guide</a>
  <a href="../../editor/gui-designer.html" data-search="gui designer">GUI Designer</a>
  <a href="../../editor/index.html" data-search="editor tools">Editor tools</a>
</nav>
"@
}

function NavEditor([string]$active) {
@"
<nav class="nav-section">
  <h3>Start</h3>
  <a href="../index.html" data-search="home">Home</a>
  <a href="../updates/index.html" data-search="updates changelog whats new">Updates Info</a>
  <a href="index.html" data-search="editor overview"$(if($active -eq 'overview'){' class="active"'})>Editor overview</a>
  <a href="hub.html" data-search="hub"$(if($active -eq 'hub'){' class="active"'})>Editor Hub</a>
</nav>
<nav class="nav-section">
  <h3>Scene</h3>
  <a href="s3d-editor/index.html" data-search="s3deditor"$(if($active -eq 's3d'){' class="active"'})>3D Scene Editor</a>
  <a href="s3d-editor/cinematic-editor.html" data-search="cinematic">Cinematic Editor</a>
  <a href="s3d-editor/dialogs.html" data-search="tools editors catalog">S3D Tools catalog</a>
</nav>
<nav class="nav-section">
  <h3>Shading and FX</h3>
  <a href="material-editor/index.html" data-search="material"$(if($active -eq 'material'){' class="active"'})>Material Editor</a>
  <a href="s3d-particle-fx.html" data-search="particle"$(if($active -eq 's3dpfx'){' class="active"'})>S3D Particle FX</a>
</nav>
<nav class="nav-section">
  <h3>UI and logic</h3>
  <a href="gui-designer.html" data-search="gui designer"$(if($active -eq 'gui'){' class="active"'})>GUI Designer</a>
  <a href="logic-graph.html" data-search="logic"$(if($active -eq 'logic'){' class="active"'})>Logic Graph</a>
  <a href="code-editor.html" data-search="code"$(if($active -eq 'code'){' class="active"'})>Code Editor</a>
</nav>
<nav class="nav-section">
  <h3>Project</h3>
  <a href="project-manager.html" data-search="project"$(if($active -eq 'project'){' class="active"'})>Project Manager</a>
</nav>
<nav class="nav-section">
  <h3>Legacy</h3>
  <a href="map-editor.html" data-search="map"$(if($active -eq 'map'){' class="active"'})>Map Editor</a>
  <a href="fx-designer.html" data-search="fx"$(if($active -eq 'fx'){' class="active"'})>FX Designer</a>
  <a href="postprocess.html" data-search="post"$(if($active -eq 'post'){' class="active"'})>Post Process</a>
</nav>
<nav class="nav-section">
  <h3>Also</h3>
  <a href="../tutorials/index.html" data-search="tutorials">Tutorials</a>
  <a href="../gems/index.html" data-search="gems">Gems</a>
  <a href="../guide/index.html" data-search="general guide">General Guide</a>
  <a href="../api/index.html" data-search="api">C# API</a>
  <a href="../api/gui/index.html" data-search="gui code">GUI API</a>
</nav>
"@
}

function Page([string]$title, [string]$crumb, [string]$nav, [string]$body, [string]$prefix) {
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
  <link rel="stylesheet" href="$prefix/assets/site.css" />
</head>
<body>
  <button class="mobile-toggle" id="nav-toggle" type="button">Menu</button>
  <div class="shell">
    <aside class="sidebar">
      <a class="brand" href="$prefix/index.html">
        <div class="brand-mark" aria-hidden="true"></div>
        <div class="brand-text">
          <strong>Virtual3D</strong>
          <span>Documentation</span>
        </div>
      </a>
      <input class="search" id="doc-search" type="search" placeholder="Filter pages..." autocomplete="off" />
      $nav
    </aside>
    <main class="main">
      <div class="topbar">
        <div class="crumbs">$crumb</div>
      </div>
      $body
    </main>
  </div>
  <script src="$prefix/assets/site.js"></script>
</body>
</html>
"@
}

# ---- API ----
$apiOverview = Page "API" '<a href="../index.html">Docs</a><span class="sep">/</span><span>API</span>' (NavApi 'overview') @"
<h1>C# API</h1>
<p class="lead">Reference for gameplay scripting (<code class="inline">Virtual3D.World</code>, <code class="inline">Virtual3D.Core</code>) and the UI system (<code class="inline">Virtual3D.UI</code>).</p>

<div class="card-grid">
  <a class="card" href="ref/index.html"><h3>Full member reference</h3><p>Per-type properties and methods with signatures.</p><div class="meta">api/ref</div></a>
  <a class="card" href="gamenode.html"><h3>GameNode</h3><p>Full member reference: lifecycle, Get/Find, transforms, physics, FX helpers.</p><div class="meta">~140 members</div></a>
  <a class="card" href="transforms.html"><h3>Transforms</h3><p>Local/world space, LookAt, distances.</p><div class="meta">TransformSpace</div></a>
  <a class="card" href="raycasting.html"><h3>Raycasting</h3><p>Node and scene casts, mouse pick.</p><div class="meta">RayCastHit</div></a>
  <a class="card" href="physics-motion.html"><h3>Physics and motion</h3><p>Movement helpers, impulses, forces.</p><div class="meta">Gameplay</div></a>
  <a class="card" href="current-scene.html"><h3>CurrentScene</h3><p>Queries, spawn, FX, audio.</p><div class="meta">static</div></a>
  <a class="card" href="gui/index.html"><h3>GUI</h3><p>Widgets, layouts, game HUD, editor windows.</p><div class="meta">Virtual3D.UI</div></a>
  <a class="card" href="input.html"><h3>Input</h3><p>Actions, axes, cursor pick.</p><div class="meta">CurrentInput</div></a>
  <a class="card" href="particle-fx.html"><h3>ParticleFXNode</h3><p>Host and play particle FX assets.</p><div class="meta">FX</div></a>
  <a class="card" href="math-random.html"><h3>Math and random</h3><p>Remap, damp, cones, shuffle.</p><div class="meta">GameMaths</div></a>
  <a class="card" href="timing-debug.html"><h3>Timing and debug</h3><p>Timers, tweens, DebugDraw.</p><div class="meta">SceneScheduler</div></a>
</div>

<div class="callout">
  <strong>Naming:</strong> <code class="inline">Get*</code> = direct children/components. <code class="inline">Find*</code> = recursive (node subtree or scene-wide on CurrentScene).
  Types such as <code class="inline">IWindow</code> and <code class="inline">IButton</code> are concrete classes (the <code class="inline">I</code> prefix is historical).
</div>
"@ ".."

# GameNode full member page is written by _generate_api_ref.ps1 -> api/gamenode.html

$transforms = Page "Transforms" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">API</a><span class="sep">/</span><span>Transforms</span>' (NavApi 'transforms') @"
<h1>Transforms and orientation</h1>
<p class="lead"><a href="ref/transformspace.html"><code class="inline">TransformSpace</code></a>.Local: treat input as local, return world (or the reverse for World). Same semantics as <a href="gamenode.html#GraphNode.Move"><code class="inline">Move</code></a>. Full member docs: <a href="gamenode.html#sec-transforms">GameNode Transforms section</a>.</p>

<h2>TRS properties (GraphNode)</h2>
<table class="api-table">
  <tr><th>Member</th><th>Description</th></tr>
  <tr><td><a href="gamenode.html#GraphNode.LocalPosition"><code>LocalPosition</code></a></td><td>Local translation.</td></tr>
  <tr><td><a href="gamenode.html#GraphNode.LocalRotation"><code>LocalRotation</code></a> / <a href="gamenode.html#GraphNode.EulerRotation"><code>EulerRotation</code></a></td><td>Local rotation matrix / degrees.</td></tr>
  <tr><td><a href="gamenode.html#GraphNode.LocalScale"><code>LocalScale</code></a></td><td>Local scale.</td></tr>
  <tr><td><a href="gamenode.html#GraphNode.WorldPosition"><code>WorldPosition</code></a> / <a href="gamenode.html#GraphNode.WorldRotation"><code>WorldRotation</code></a></td><td>World translation / rotation matrix.</td></tr>
  <tr><td><a href="gamenode.html#GraphNode.Forward"><code>Forward</code></a> / <a href="gamenode.html#GraphNode.Right"><code>Right</code></a> / <a href="gamenode.html#GameNode.Up"><code>Up</code></a></td><td>World axes.</td></tr>
  <tr><td><a href="gamenode.html#GraphNode.Move"><code>Move(delta, space)</code></a></td><td>Translate in local or world space.</td></tr>
</table>

<h2>Space conversion</h2>
<table class="api-table">
  <tr><th>Method</th><th>Description</th></tr>
  <tr><td><a href="gamenode.html#GameNode.TransformPosition"><code>TransformPosition</code></a></td><td>Point including translation.</td></tr>
  <tr><td><a href="gamenode.html#GameNode.TransformVector"><code>TransformVector</code></a></td><td>Vector without translation.</td></tr>
  <tr><td><a href="gamenode.html#GameNode.TransformNormal"><code>TransformNormal</code></a></td><td>Normal (inverse-transpose aware).</td></tr>
  <tr><td><a href="gamenode.html#GameNode.TransformDirection"><code>TransformDirection</code></a></td><td>Unit direction.</td></tr>
  <tr><td><a href="gamenode.html#GameNode.InverseTransformPosition"><code>InverseTransformPosition</code></a> (+ Vector/Normal/Direction)</td><td>World to local counterparts.</td></tr>
</table>

<h2>Relative helpers</h2>
<span class="sig"><a href="gamenode.html#GameNode.GetRelativePosition">Vector3 GetRelativePosition(Vector3 worldPosition, TransformSpace space = Local)</a>
<a href="gamenode.html#GameNode.GetDirectionTo">Vector3 GetDirectionTo(Vector3 worldTarget, TransformSpace space = World)</a>
<a href="gamenode.html#GameNode.GetDistanceTo">float GetDistanceTo(Vector3 worldPosition)</a>
<a href="gamenode.html#GameNode.GetDistanceSquaredTo">float GetDistanceSquaredTo(Vector3 worldPosition)</a>
<a href="gamenode.html#GameNode.Up">Vector3 Up</a></span>

<h2>Orientation</h2>
<table class="api-table">
  <tr><th>API</th><th>Description</th></tr>
  <tr><td><a href="gamenode.html#GameNode.AlignToVector"><code>AlignToVector(dir, space)</code></a></td><td>Align along direction (Y-up style).</td></tr>
  <tr><td><a href="gamenode.html#GameNode.AlignToVector-2"><code>AlignToVector(dir, twistRef, space)</code></a></td><td>Align with twist reference.</td></tr>
  <tr><td><a href="gamenode.html#GameNode.AlignToPoint"><code>AlignToPoint(worldTarget)</code></a></td><td>Face a world point.</td></tr>
  <tr><td><a href="gamenode.html#GameNode.FaceDirection"><code>FaceDirection</code></a> / <a href="gamenode.html#GameNode.LookAt"><code>LookAt</code></a></td><td>Face a direction or target (optional up).</td></tr>
  <tr><td><a href="gamenode.html#GameNode.AlignAxisToVector"><code>AlignAxisToVector</code></a></td><td>Map a local axis onto a world direction.</td></tr>
  <tr><td><a href="gamenode.html#GameNode.RotateAround"><code>RotateAround(worldAxis, rad)</code></a></td><td>Rotate about a world axis.</td></tr>
  <tr><td><a href="gamenode.html#GameNode.SetWorldRotation"><code>SetWorldRotation</code></a></td><td>Quaternion or Matrix4.</td></tr>
</table>

<pre><code><span class="fn">LookAt</span>(enemy.WorldPosition);
<span class="fn">AlignToVector</span>(velocity, <span class="ty">TransformSpace</span>.World);
<span class="kw">var</span> localPt = <span class="fn">InverseTransformPosition</span>(worldHit);</code></pre>
"@ ".."

$raycasting = Page "Raycasting" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">API</a><span class="sep">/</span><span>Raycasting</span>' (NavApi 'raycasting') @"
<h1>Raycasting</h1>
<p class="lead">Results are <a href="ref/raycasthit.html"><code class="inline">RayCastHit</code></a>. <a href="gamenode.html"><code class="inline">GameNode</code></a> casts ignore the owning subtree. Optional GPU picking: <a href="ref/currentscene.html#CurrentScene.PreferGpuPicking"><code class="inline">CurrentScene.PreferGpuPicking()</code></a>.</p>

<h2>RayCastHit</h2>
<table class="api-table">
  <tr><th>Field</th><th>Description</th></tr>
  <tr><td><a href="ref/raycasthit.html#RayCastHit.Hit"><code>Hit</code></a></td><td>True if something was hit.</td></tr>
  <tr><td><code>Distance</code> / <code>Fraction</code></td><td>Length and 0-1 along the cast segment.</td></tr>
  <tr><td><code>Position</code> / <code>Normal</code></td><td>World hit point and surface normal.</td></tr>
  <tr><td><code>RayOrigin</code> / <code>RayDirection</code></td><td>Cast geometry.</td></tr>
  <tr><td><code>HitNode</code> / <code>HitComponent</code></td><td>What was hit.</td></tr>
  <tr><td><code>HitGameNode</code></td><td>Nearest owning GameNode walking parents.</td></tr>
  <tr><td><code>RayCastHit.Miss</code></td><td>Static miss value.</td></tr>
</table>

<h2>GameNode</h2>
<span class="sig">RayCastHit RayCast(Vector3 direction, float maxDistance, TransformSpace space = Local)
RayCastHit RayCastTo(Vector3 worldEnd)
RayCastHit RayCastTo(GraphNode target)
RayCastHit RayCastForward / Up / Down / WorldUp(float maxDistance)
bool RayCast(..., out RayCastHit hit, ...)</span>

<h2>CurrentScene</h2>
<span class="sig">RayCastHit RayCast(Vector3 from, Vector3 to)
RayCastHit[] RayCastBatch(...)
RayCastHit MousePick() / MousePick(screenPos)
RayCastHit CameraPick(screenPos)
RayCastHit CameraRayCast(float maxDistance = 10000)
RayCastHit GroundCast(Vector3 origin, float maxDistance)
bool HasLineOfSight(...)</span>

<pre><code><span class="kw">var</span> hit = <span class="fn">RayCastForward</span>(50f);
<span class="kw">if</span> (hit.Hit)
    DebugDraw.<span class="fn">Sphere</span>(hit.Position, 0.15f, duration: 0.5f);</code></pre>
"@ ".."

$physics = Page "Physics and motion" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">API</a><span class="sep">/</span><span>Physics</span>' (NavApi 'physics') @"
<h1>Physics and motion</h1>
<p class="lead">Movement helpers and rigid-body velocity / impulse APIs on <a href="gamenode.html"><code class="inline">GameNode</code></a>. Physics setup: <a href="ref/physicstype.html"><code class="inline">PhysicsType</code></a>. Space overloads transform the vector into the correct frame before apply.</p>

<h2>Motion</h2>
<table class="api-table">
  <tr><th>API</th><th>Description</th></tr>
  <tr><td><a href="gamenode.html#GameNode.MoveToward"><code>MoveToward(worldTarget, maxDist)</code></a></td><td>Step toward a point this frame.</td></tr>
  <tr><td><a href="gamenode.html#GameNode.MoveAlong"><code>MoveAlong(dir, distance, space)</code></a></td><td>Translate along a direction.</td></tr>
  <tr><td><a href="gamenode.html#GameNode.RotateToward"><code>RotateToward</code></a> / <a href="gamenode.html#GameNode.SmoothLookAt"><code>SmoothLookAt</code></a></td><td>Angular step toward a facing.</td></tr>
  <tr><td><a href="gamenode.html#GameNode.Orbit"><code>Orbit(target, yaw, distance, height)</code></a></td><td>Orbit a node.</td></tr>
  <tr><td><a href="gamenode.html#GameNode.Follow"><code>Follow(target, localOffset, smoothing, dt)</code></a></td><td>Smoothed follow.</td></tr>
  <tr><td><a href="gamenode.html#GameNode.SetWorldPosition"><code>SetWorldPosition</code></a></td><td>Set world position.</td></tr>
  <tr><td><a href="gamenode.html#GameNode.SnapToGround"><code>SnapToGround</code></a> / <a href="gamenode.html#GameNode.IsGrounded"><code>IsGrounded</code></a></td><td>Ground probe helpers.</td></tr>
</table>

<h2>Physics</h2>
<span class="sig">Vector3 LinearVelocity { get; set; }
Vector3 AngularVelocity { get; set; }
void AddImpulse(Vector3 impulse) / (impulse, TransformSpace space)
void AddForce(Vector3 force) / (force, TransformSpace space)
void AddTorque(...) / AddAngularImpulse(...)</span>
"@ ".."

$scene = Page "CurrentScene" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">API</a><span class="sep">/</span><span>CurrentScene</span>' (NavApi 'scene') @"
<h1>CurrentScene</h1>
<p class="lead">Static access to the bound <code class="inline">GameGraph</code> and active <a href="ref/cameracomponent.html"><code class="inline">CameraComponent</code></a>. Full members: <a href="ref/currentscene.html"><code class="inline">CurrentScene</code></a>. Bind from the play host before gameplay code runs.</p>

<h2>Binding</h2>
<span class="sig">GameGraph? Graph
CameraComponent? ActiveCamera
Vector2 ViewportSize
bool HasScene
void Bind(GameGraph? graph, CameraComponent? camera = null)
void SetActiveCamera(CameraComponent? camera)
void Clear()
void PreferGpuPicking()
void Tick(float dt)
void AssertBound(string context = "CurrentScene")</span>

<h2>Queries</h2>
<table class="api-table">
  <tr><th>API</th><th>Description</th></tr>
  <tr><td><code>FindNode&lt;T&gt;()</code> / <code>FindNodes&lt;T&gt;()</code></td><td>By type.</td></tr>
  <tr><td><code>FindNodeByName(name, recursive)</code></td><td>By name.</td></tr>
  <tr><td><code>FindNodesWithTag(tag)</code></td><td>By tag.</td></tr>
  <tr><td><code>FindNearest&lt;T&gt;(pos, maxDist)</code></td><td>Nearest match.</td></tr>
  <tr><td><code>FindInRadius&lt;T&gt;(pos, radius)</code></td><td>Within radius.</td></tr>
  <tr><td><code>OverlapSphere</code> / <code>OverlapBox</code></td><td>Volume overlap (optional ignore list).</td></tr>
</table>

<h2>Spawn, destroy, content</h2>
<span class="sig">T Spawn&lt;T&gt;(Vector3? position = null, string? name = null)
GraphNode? SpawnModel(string modelPath, Vector3 position, string? name = null)
ParticleFXNode? PlayFX(string fxAssetPath, Vector3 worldPosition, bool autoBegin = true)
void Destroy(GraphNode? node)
bool Load(string scenePath)
Channel? PlaySound(...) / PlaySoundAt(...)
void Shake(float amplitude, float durationSeconds)</span>
"@ ".."

$input = Page "Input" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">API</a><span class="sep">/</span><span>Input</span>' (NavApi 'input') @"
<h1>Input</h1>
<p class="lead">Action-map wrappers. Prefer <a href="ref/currentinput.html"><code class="inline">CurrentInput</code></a>; fuller surface is <a href="ref/gameinput.html"><code class="inline">GameInput</code></a>. <a href="ref/currentscene.html"><code class="inline">CurrentScene</code></a> exposes mirrors for convenience.</p>

<span class="sig">// CurrentInput
bool IsActionDown / Pressed / Released(string action)
Vector2 Move
Vector2 Look
Vector2 MousePosition
RayCastHit CursorPick()

// CurrentScene
bool IsActionDown / IsActionPressed(string action)
Vector2 GetMoveAxes() / GetLookAxes()
RayCastHit CursorRayCast()</span>

<pre><code><span class="kw">var</span> move = <span class="ty">CurrentInput</span>.Move;
<span class="kw">if</span> (<span class="ty">CurrentInput</span>.<span class="fn">IsActionPressed</span>(<span class="st">"Jump"</span>))
    <span class="fn">AddImpulse</span>(<span class="ty">Vector3</span>.UnitY * 8f);</code></pre>
"@ ".."

$pfx = Page "ParticleFXNode" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">API</a><span class="sep">/</span><span>ParticleFX</span>' (NavApi 'pfx') @"
<h1>ParticleFXNode</h1>
<p class="lead">Scene node that hosts a <code class="inline">*.particlefx.json</code> asset. Full members: <a href="ref/particlefxnode.html"><code class="inline">ParticleFXNode</code></a>. Assign the path, then call <a href="ref/particlefxnode.html#ParticleFXNode.Begin"><code class="inline">Begin()</code></a> from script or use scene begin mode.</p>

<table class="api-table">
  <tr><th>Member</th><th>Description</th></tr>
  <tr><td><a href="ref/particlefxnode.html#ParticleFXNode.FxAssetPath"><code>FxAssetPath</code></a></td><td>Path to the FX asset.</td></tr>
  <tr><td><a href="ref/particlefxnode.html#ParticleFXNode.Effects"><code>Effects</code></a></td><td>Live effect instances (<a href="ref/particleeffectinstance.html"><code class="inline">ParticleEffectInstance</code></a>).</td></tr>
  <tr><td><a href="ref/particlefxnode.html#ParticleFXNode.Begin"><code>Begin()</code></a> / <a href="ref/particlefxnode.html#ParticleFXNode.Stop"><code>Stop()</code></a></td><td>Start or stop playback.</td></tr>
  <tr><td><code>BindParticleSystem(...)</code></td><td>Bind to the particle manager (editor play rebinds).</td></tr>
  <tr><td><code>PrepareForScenePlay()</code></td><td>Editor play preparation.</td></tr>
  <tr><td><code>IsParticleFxPath</code> / <code>SuggestNodeName</code></td><td>Static helpers.</td></tr>
</table>

<div class="callout">
  <strong>Begin modes:</strong> Begin starts on play. Wait leaves FX stopped until script calls <code class="inline">Begin()</code>. Bind particles before graph Play so Wait does not clear an early Begin.
</div>

<pre><code>[ShowInEditor] <span class="ty">ParticleFXNode</span>? TestFX;

<span class="kw">public override void</span> <span class="fn">OnInit</span>()
{
    TestFX?.<span class="fn">Begin</span>();
}

<span class="ty">CurrentScene</span>.<span class="fn">PlayFX</span>(<span class="st">"fx/sparks.particlefx.json"</span>, WorldPosition);</code></pre>
"@ ".."

$math = Page "Math and random" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">API</a><span class="sep">/</span><span>Math</span>' (NavApi 'math') @"
<h1>GameMaths and GameRandom</h1>
<p class="lead">Helpers in <code class="inline">Virtual3D.Core</code>. Full lists: <a href="ref/gamemaths.html"><code class="inline">GameMaths</code></a>, <a href="ref/gamerandom.html"><code class="inline">GameRandom</code></a>.</p>

<h2>GameMaths</h2>
<table class="api-table">
  <tr><th>Group</th><th>APIs</th></tr>
  <tr><td>Curves</td><td><code>Remap</code>, <code>RemapClamped</code>, <code>SmoothStep</code>, <code>Damp</code></td></tr>
  <tr><td>Angles</td><td><code>LerpAngle</code>, <code>DeltaAngle</code>, <code>AngleBetween</code>, <code>SignedAngle</code></td></tr>
  <tr><td>2D</td><td><code>RotateVec2</code>, <code>DistanceToLineSegment</code>, <code>PointInRotatedRect</code></td></tr>
  <tr><td>3D tests</td><td><code>RayTriangleIntersect*</code>, <code>RayAABBIntersect</code>, AABB distance / overlap</td></tr>
</table>

<h2>GameRandom</h2>
<span class="sig">float Value
float Range(min, max) / int Range(min, maxExclusive)
bool Chance(probability01)
Vector3 InsideUnitSphere() / OnUnitSphere()
Vector2 InsideUnitCircle()
Vector3 InsideBox(halfExtents)
Vector3 DirectionInCone(axis, halfAngleRadians)
void Shuffle&lt;T&gt;(IList&lt;T&gt; list)</span>
"@ ".."

$timing = Page "Timing and debug" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">API</a><span class="sep">/</span><span>Timing</span>' (NavApi 'timing') @"
<h1>Timing and debug draw</h1>
<p class="lead"><a href="ref/scenescheduler.html"><code class="inline">SceneScheduler</code></a> for delayed work and tweens; <a href="ref/debugdraw.html"><code class="inline">DebugDraw</code></a> for overlays. <a href="gamenode.html"><code class="inline">GameNode</code></a> mirrors timers and cooldowns.</p>

<h2>SceneScheduler</h2>
<span class="sig">int InvokeAfter(float seconds, Action action)
int Tween(float duration, Action&lt;float&gt; onStep, Action? onComplete = null, Func&lt;float,float&gt;? ease = null)
bool Cancel(int jobId)
void CancelAll()
void SetCooldown / IsOnCooldown / GetCooldownRemaining / TryUseCooldown
EaseLinear / EaseInQuad / EaseOutQuad / EaseInOutQuad</span>

<h2>GameNode timers</h2>
<span class="sig">int InvokeAfter(float seconds, Action action)
int TweenTo(Vector3 worldTarget, float duration, Action? onComplete = null)
bool TryUseCooldown(string name, float seconds)
bool IsOnCooldown(string name)</span>

<h2>DebugDraw</h2>
<span class="sig">void Line(from, to, color?, duration = 0)
void Ray(origin, direction, length, color?, duration = 0)
void Sphere(center, radius, color?, duration = 0)
void Box(center, halfExtents, color?, duration = 0)
void Axes(origin, size = 1, duration = 0)
void Clear()</span>
<p>Duration <code class="inline">0</code> draws for one frame. The host calls <code class="inline">Tick</code> and <code class="inline">RenderOverlay</code>.</p>
"@ ".."

# ---- GUI pages (under api/gui) ----
$guiOverview = Page "GUI" '<a href="../../index.html">Docs</a><span class="sep">/</span><a href="../index.html">API</a><span class="sep">/</span><span>GUI</span>' (NavGui 'gui') @"
<h1>GUI system</h1>
<p class="lead">Immediate retained UI under <code class="inline">Virtual3D.UI</code>. The same control tree runs in-game HUDs/menus and VirtualEditor tool windows.</p>

<pre><code>State
  GameUI   (Roots / EditorRoots / Overlays / Dock / MainMenu / ToolBar)
    UIControl hierarchy
      IWindow / widgets / layouts
        Draw2D + Font (OnRender)</code></pre>

<div class="card-grid">
  <a class="card" href="core.html"><h3>UIControl and GameUI</h3><p>Base control, layers, input, focus, drag.</p><div class="meta">core</div></a>
  <a class="card" href="widgets.html"><h3>Widgets</h3><p>Buttons, inputs, lists, menus, dialogs.</p><div class="meta">controls</div></a>
  <a class="card" href="layout.html"><h3>Layout and docking</h3><p>VBox, HBox, scroll, splitter, dock manager.</p><div class="meta">layout</div></a>
  <a class="card" href="theming.html"><h3>Theming and drawing</h3><p>UITheme, fonts, icons, Draw2D.</p><div class="meta">theme</div></a>
  <a class="card" href="game.html"><h3>In-game UI</h3><p>HUD and menus from GameState.</p><div class="meta">game</div></a>
  <a class="card" href="editor.html"><h3>Editor windows</h3><p>IWindow, IEditorWindow, S3DEditor panels.</p><div class="meta">editor</div></a>
</div>

<div class="callout">
  <strong>Note:</strong> Classes named <code class="inline">IWindow</code>, <code class="inline">IButton</code>, <code class="inline">IVBox</code>, etc. are concrete types, not C# interfaces.
</div>
"@ "../.."

$guiCore = Page "UIControl and GameUI" '<a href="../../index.html">Docs</a><span class="sep">/</span><a href="../index.html">API</a><span class="sep">/</span><a href="index.html">GUI</a><span class="sep">/</span><span>Core</span>' (NavGui 'gui-core') @"
<h1>UIControl and GameUI</h1>
<p class="lead">Every widget inherits <code class="inline">UIControl</code> (<code class="inline">GameObject</code>). Each <code class="inline">State</code> owns a <code class="inline">GameUI</code> that owns the control layers.</p>

<h2>UIControl</h2>
<p>File: <code class="inline">VirtualEngine/UI/UIControl.cs</code></p>

<h3>Layout and size</h3>
<table class="api-table">
  <tr><th>Member</th><th>Description</th></tr>
  <tr><td><code>HorizontalAnchor</code> / <code>VerticalAnchor</code></td><td><code>UIAnchorX</code> / <code>UIAnchorY</code> (Left/Center/Right/Stretch, Top/Middle/Bottom/Stretch).</td></tr>
  <tr><td><code>Size</code>, <code>DefaultSize</code>, <code>GetPreferredSize()</code></td><td>Size and preferred size.</td></tr>
  <tr><td><code>OnResized</code></td><td><code>Action&lt;Vector2, Vector2&gt;?</code> old/new size.</td></tr>
  <tr><td><code>WorldPosition</code></td><td>Absolute screen position.</td></tr>
  <tr><td><code>ClipsContent</code></td><td>Enable scissor clipping.</td></tr>
  <tr><td><code>TDRotation</code></td><td>3D panel rotation (degrees).</td></tr>
</table>

<h3>Visibility and designer</h3>
<table class="api-table">
  <tr><th>Member</th><th>Description</th></tr>
  <tr><td><code>IsVisible</code> / <code>IsEnabled</code></td><td>Show and enable input.</td></tr>
  <tr><td><code>IsInternal</code></td><td>Skipped by GUI Designer hit-test.</td></tr>
  <tr><td><code>CanBeEdited</code> / <code>AcceptsChildren</code></td><td>Designer flags.</td></tr>
  <tr><td><code>IsFlexible</code></td><td>Toolbar flex spacer.</td></tr>
</table>

<h3>Text and chrome</h3>
<span class="sig">string Text
Vector4 TextColor
float TextScale
Vector4 BackgroundColor   // drawn when alpha &gt; 0
string? Tooltip / TooltipIcon / TooltipShortcut
UICursorKind? CursorKind</span>

<h3>Hierarchy</h3>
<span class="sig">UIControl? Parent
Children collection
GameUI? OwnerUI
void AddChild(UIControl child, bool preserveWorldTransform = true)
void RemoveChild(UIControl child)
void ClearChildren() / ReplaceChildren(...)</span>

<h3>Events</h3>
<table class="api-table">
  <tr><th>Member</th><th>Description</th></tr>
  <tr><td><code>OnClick</code></td><td>LMB release while pressed and hovered.</td></tr>
  <tr><td><code>OnUpdateAction</code></td><td>Per-frame callback.</td></tr>
  <tr><td><code>OnMouseEnter/Leave/Down/Up/Move</code></td><td>Override or use via subclass.</td></tr>
  <tr><td><code>OnDoubleClick</code> / <code>OnMouseWheel</code></td><td>Wheel returns true if consumed.</td></tr>
  <tr><td><code>OnDragEnter/Leave/Drop</code></td><td>Bubbles to parent by default.</td></tr>
  <tr><td><code>ContextMenu</code></td><td><code>IVerticalMenu?</code> on RMB.</td></tr>
  <tr><td><code>CanFocus</code> / <code>Focus()</code> / <code>ConsumesTab</code></td><td>Keyboard focus.</td></tr>
</table>

<pre><code><span class="kw">var</span> btn = <span class="kw">new</span> <span class="ty">IButton</span> { Text = <span class="st">"Save"</span>, Size = <span class="kw">new</span> <span class="ty">Vector2</span>(96, 28) };
btn.OnClick += () => Save();
parent.<span class="fn">AddChild</span>(btn);</code></pre>

<h2>GameUI</h2>
<p>File: <code class="inline">VirtualEngine/UI/GameUI.cs</code>. Owned by <code class="inline">State.UI</code>.</p>

<table class="api-table">
  <tr><th>Layer</th><th>API</th><th>Use</th></tr>
  <tr><td>Game roots</td><td><code>AddControl</code> / <code>RemoveControl</code></td><td>HUD, menus, game windows.</td></tr>
  <tr><td>Editor roots</td><td><code>AddEditorControl</code> / <code>RemoveEditorControl</code></td><td>Editor chrome above game UI.</td></tr>
  <tr><td>Overlays</td><td><code>AddOverlay</code> / <code>RemoveOverlay</code></td><td>Dropdowns, popups, context menus.</td></tr>
  <tr><td>Dock</td><td><code>Dock</code> (<code>WindowDockManager</code>)</td><td>Docked editor panels.</td></tr>
  <tr><td>Chrome</td><td><code>MainMenu</code>, <code>ToolBar</code></td><td>Top-level menu and toolbar.</td></tr>
</table>

<span class="sig">IStateHost Host
Vector2 Size
Vector2 LocalMousePosition
bool IsEditorMode
void Post(Action action)
void ProcessInput / Update / Render(Draw2D)
void FadeIn / FadeOut
void AddCollection(UICollection)</span>

<p>Statics: <code class="inline">CurrentFont</code>, <code class="inline">CurrentTheme</code>, <code class="inline">HoveredControl</code>, <code class="inline">FocusedControl</code>, <code class="inline">MouseLockedControl</code>, <code class="inline">StartDrag</code> / <code class="inline">EndDrag</code>.</p>

<h2>Input order</h2>
<ol>
  <li>Overlays</li>
  <li>Mouse-locked control root</li>
  <li>MainMenu, ToolBar</li>
  <li>EditorRoots, then Roots</li>
  <li>Dock</li>
</ol>
<p>Within a control, children are tested top-first, then the control itself. Click = press + release while still hovered.</p>
"@ "../.."

$guiWidgets = Page "Widgets" '<a href="../../index.html">Docs</a><span class="sep">/</span><a href="../index.html">API</a><span class="sep">/</span><a href="index.html">GUI</a><span class="sep">/</span><span>Widgets</span>' (NavGui 'gui-widgets') @"
<h1>Widgets</h1>
<p class="lead">Common controls in <code class="inline">Virtual3D.UI</code>. All inherit <code class="inline">UIControl</code>.</p>

<table class="api-table">
  <tr><th>Type</th><th>Key members</th></tr>
  <tr><td><code>IButton</code></td><td><code>OnClick</code>, <code>OnRightClick</code>, <code>Icon</code>, <code>IconOnly</code>, <code>IsSelected</code>, hover colors.</td></tr>
  <tr><td><code>TextButton</code></td><td>Lighter text button; <code>ShowBody</code>, <code>NormalColor</code>/<code>HoverColor</code>.</td></tr>
  <tr><td><code>ILabel</code> / <code>TextLabel</code></td><td>Labels; <code>Muted</code>, <code>WordWrap</code>, alignment.</td></tr>
  <tr><td><code>TextInput</code></td><td><code>Placeholder</code>, <code>OnTextChanged</code>, <code>OnEnter</code>, selection, clipboard, path drop.</td></tr>
  <tr><td><code>NumberInput</code></td><td><code>Value</code>, <code>Min</code>/<code>Max</code>/<code>Increment</code>, <code>IntegerMode</code>, <code>DecimalPlaces</code>.</td></tr>
  <tr><td><code>ISlider</code></td><td><code>Value</code> 0-1, <code>OnValueChanged</code>, <code>OnDragEnd</code>.</td></tr>
  <tr><td><code>ICheckbox</code></td><td><code>IsChecked</code>, <code>OnValueChanged</code>, label via <code>Text</code>.</td></tr>
  <tr><td><code>IToggleSwitch</code></td><td><code>IsOn</code>, <code>SetIsOn(value, animate)</code>, <code>OnValueChanged</code>.</td></tr>
  <tr><td><code>IRadioButton</code></td><td><code>GroupName</code>, <code>IsChecked</code> (mutual exclusion in parent).</td></tr>
  <tr><td><code>ISelector</code></td><td>String list + dropdown; <code>Items</code>, <code>SelectedIndex</code>.</td></tr>
  <tr><td><code>EnumSelector</code></td><td><code>EnumType</code>, <code>SelectedValue</code>, <code>OnValueChanged</code>.</td></tr>
  <tr><td><code>Dropdown</code></td><td>Overlay list; <code>OnItemSelected</code>, <code>Close()</code>, <code>MaxHeight</code>.</td></tr>
  <tr><td><code>IListView</code></td><td><code>AddItem</code>/<code>ClearItems</code>, <code>SelectedIndex</code>, double-click.</td></tr>
  <tr><td><code>IImage</code></td><td><code>Image</code>/<code>TexturePath</code>, <code>Tint</code>, <code>KeepAspectRatio</code>.</td></tr>
  <tr><td><code>IProgressBar</code></td><td><code>Progress</code> 0-1, <code>ShowPercentage</code>.</td></tr>
  <tr><td><code>IThrobber</code></td><td>Busy spinner.</td></tr>
  <tr><td><code>IMainMenu</code> / <code>IMenuItem</code> / <code>IVerticalMenu</code></td><td>Menus, shortcuts, checkable items.</td></tr>
  <tr><td><code>IMessageBox</code></td><td>Dialog window.</td></tr>
  <tr><td><code>IColorPicker</code></td><td><code>Color</code>, <code>OnColorChanged</code>.</td></tr>
  <tr><td><code>IPropertiesEditor</code></td><td>Reflection property grid.</td></tr>
  <tr><td><code>IReferenceField</code></td><td>Drop target for node/script refs.</td></tr>
  <tr><td><code>ITextEditor</code> / <code>ICodeView</code></td><td>Multi-line / code views.</td></tr>
  <tr><td><code>ICommandPalette</code></td><td>Command palette overlay.</td></tr>
</table>

<pre><code><span class="kw">var</span> row = <span class="kw">new</span> <span class="ty">IHBox</span> { Size = <span class="kw">new</span> <span class="ty">Vector2</span>(400, 28), Interval = 8 };
<span class="kw">var</span> label = <span class="kw">new</span> <span class="ty">ILabel</span> { Text = <span class="st">"Name"</span>, Size = <span class="kw">new</span> <span class="ty">Vector2</span>(80, 28) };
<span class="kw">var</span> input = <span class="kw">new</span> <span class="ty">TextInput</span> { Size = <span class="kw">new</span> <span class="ty">Vector2</span>(300, 28), Placeholder = <span class="st">"Entity"</span> };
input.OnTextChanged += t => ApplyName(t);
row.<span class="fn">AddChild</span>(label);
row.<span class="fn">AddChild</span>(input);</code></pre>
"@ "../.."

$guiLayout = Page "Layout and docking" '<a href="../../index.html">Docs</a><span class="sep">/</span><a href="../index.html">API</a><span class="sep">/</span><a href="index.html">GUI</a><span class="sep">/</span><span>Layout</span>' (NavGui 'gui-layout') @"
<h1>Layout and docking</h1>
<p class="lead">Containers for arranging controls. Docking is used heavily by editor states.</p>

<h2>IVBox / IHBox</h2>
<table class="api-table">
  <tr><th>Member</th><th>Description</th></tr>
  <tr><td><code>Padding</code></td><td>Left, top, right, bottom.</td></tr>
  <tr><td><code>Interval</code> / <code>Spacing</code></td><td>Gap between children.</td></tr>
  <tr><td><code>AutoSizeChildren</code></td><td>Size children from preferred size.</td></tr>
  <tr><td><code>StretchWidth</code> (VBox) / <code>StretchLastChild</code> (HBox)</td><td>Stretch behavior.</td></tr>
  <tr><td><code>RecalculateLayout()</code></td><td>Force layout pass.</td></tr>
</table>

<h2>Scroll and splitter</h2>
<table class="api-table">
  <tr><th>Type</th><th>Description</th></tr>
  <tr><td><code>IScrollContainer</code></td><td><code>SetContent</code>, <code>AllowScrolling</code>, wheel scroll, optional forced scrollbar off.</td></tr>
  <tr><td><code>IVerticalScroller</code></td><td>Thumb scrollbar used by lists and scroll containers.</td></tr>
  <tr><td><code>ISplitter</code></td><td><code>Orientation</code>, <code>SplitPoint</code>, <code>Control1</code>/<code>Control2</code>, <code>MinChildSize</code>, collapse.</td></tr>
  <tr><td><code>IInsetPanel</code></td><td>Themed inset group panel.</td></tr>
  <tr><td><code>IToolBar</code></td><td><code>AddTool</code>, <code>AddFlexibleSpace</code>, <code>Relayout</code>.</td></tr>
</table>

<h2>Docking</h2>
<table class="api-table">
  <tr><th>Type</th><th>Description</th></tr>
  <tr><td><code>WindowDockManager</code></td><td>Dock areas, drop targets, layout persist/restore. Exposed as <code>GameUI.Dock</code>.</td></tr>
  <tr><td><code>EditorTabGroup</code></td><td>Tab strip of windows.</td></tr>
  <tr><td><code>IWindow</code> dock APIs</td><td><code>Dock</code>, <code>AddDocked</code>, <code>UndockTab</code>, <code>IsDocked</code>, <code>PersistInLayout</code>.</td></tr>
</table>

<pre><code><span class="kw">var</span> split = <span class="kw">new</span> <span class="ty">ISplitter</span>
{
    Orientation = <span class="ty">SplitterOrientation</span>.Horizontal,
    Size = <span class="kw">new</span> <span class="ty">Vector2</span>(1200, 800),
    SplitPoint = 280
};
split.Control1 = sidebar;
split.Control2 = main;
UI.<span class="fn">AddControl</span>(split);</code></pre>
"@ "../.."

$guiTheme = Page "Theming and drawing" '<a href="../../index.html">Docs</a><span class="sep">/</span><a href="../index.html">API</a><span class="sep">/</span><a href="index.html">GUI</a><span class="sep">/</span><span>Theming</span>' (NavGui 'gui-theme') @"
<h1>Theming and drawing</h1>
<p class="lead">Colors and metrics come from <code class="inline">UITheme</code>. Drawing uses <code class="inline">Draw2D</code> and <code class="inline">Font</code>.</p>

<h2>Themes</h2>
<p>Assign globally:</p>
<pre><code><span class="ty">GameUI</span>.CurrentTheme = <span class="kw">new</span> <span class="ty">ThemeDark</span>();</code></pre>
<p>Built-in themes: <code class="inline">ThemeDark</code>, <code class="inline">ThemeArcade</code>, <code class="inline">ThemeSky</code>, <code class="inline">ThemeLight</code>, <code class="inline">ThemeBeauty</code>, <code class="inline">ThemeStation</code>, <code class="inline">ThemeOne</code> (<code class="inline">ThemeKind</code>).</p>
<p><code class="inline">UITheme</code> defines palettes for buttons, windows, tabs, splitters, toolbars, menus, inputs, toggles, sliders, scrollbars, content browser, hub, and property editor.</p>

<h2>Fonts</h2>
<span class="sig">GameUI.CurrentFont
GameUI.NarrationFont
UITheme.Font</span>
<p><code class="inline">Font</code> loads from TTF path or bytes. <code class="inline">DrawString</code> / <code class="inline">MeasureString</code> on <code class="inline">Draw2D</code>.</p>

<h2>Icons</h2>
<table class="api-table">
  <tr><th>Source</th><th>Description</th></tr>
  <tr><td><code>ProceduralIcons</code></td><td>Generated <code>Tex2D</code> icons (New, Save, Play, Folder, ...).</td></tr>
  <tr><td><code>WindowIcons</code></td><td>Window chrome icons.</td></tr>
  <tr><td>Textures</td><td><code>ResourceManager.LoadTexture</code> / <code>IImage.TexturePath</code>.</td></tr>
</table>

<h2>Draw2D</h2>
<p>Used in <code class="inline">UIControl.OnRender</code>: <code class="inline">Begin</code>/<code class="inline">End</code>, transforms, scissors, rects, gradients, rounded rects, lines, circles, blur/glass helpers.</p>

<pre><code><span class="kw">public override void</span> <span class="fn">OnRender</span>(<span class="ty">Draw2D</span> renderer, <span class="ty">Font</span>? font)
{
    renderer.<span class="fn">DrawRect</span>(<span class="ty">Vector2</span>.Zero, Size, BackgroundColor);
    <span class="kw">base</span>.<span class="fn">OnRender</span>(renderer, font);
}</code></pre>

<h2>Cursors</h2>
<p><code class="inline">UICursorKind</code>: Arrow, IBeam, Hand, resize cursors. Applied from the hovered or mouse-locked control.</p>
"@ "../.."

$guiGame = Page "In-game UI" '<a href="../../index.html">Docs</a><span class="sep">/</span><a href="../index.html">API</a><span class="sep">/</span><a href="index.html">GUI</a><span class="sep">/</span><span>In-game</span>' (NavGui 'gui-game') @"
<h1>In-game UI</h1>
<p class="lead">Build HUDs and menus from a <code class="inline">GameState</code> (or any <code class="inline">State</code>). The state already updates and renders <code class="inline">UI</code> after the 3D scene.</p>

<h2>Setup</h2>
<ol>
  <li>Subclass <code class="inline">GameState</code>.</li>
  <li>In <code class="inline">InitState</code>, construct controls and call <code class="inline">UI.AddControl(...)</code>.</li>
  <li>Toggle visibility for menus; update labels from gameplay code.</li>
</ol>

<pre><code><span class="kw">public class</span> <span class="ty">MyGameState</span> : <span class="ty">GameState</span>
{
    <span class="ty">TextLabel</span>? _score;

    <span class="kw">public override void</span> <span class="fn">InitState</span>()
    {
        <span class="kw">base</span>.<span class="fn">InitState</span>();

        _score = <span class="kw">new</span> <span class="ty">TextLabel</span>
        {
            Text = <span class="st">"Score: 0"</span>,
            Position = <span class="kw">new</span> <span class="ty">Vector2</span>(20, 20),
            Size = <span class="kw">new</span> <span class="ty">Vector2</span>(220, 32)
        };
        UI.<span class="fn">AddControl</span>(_score);

        <span class="kw">var</span> pause = <span class="kw">new</span> <span class="ty">IWindow</span>
        {
            Title = <span class="st">"Paused"</span>,
            Size = <span class="kw">new</span> <span class="ty">Vector2</span>(400, 280),
            IsVisible = <span class="kw">false</span>
        };
        <span class="kw">var</span> resume = <span class="kw">new</span> <span class="ty">IButton</span> { Text = <span class="st">"Resume"</span>, Size = <span class="kw">new</span> <span class="ty">Vector2</span>(120, 32) };
        resume.OnClick += () => pause.IsVisible = <span class="kw">false</span>;
        pause.<span class="fn">AddChild</span>(resume);
        UI.<span class="fn">AddControl</span>(pause);
    }
}</code></pre>

<h2>Serialized UI</h2>
<p>Author layouts in the <a href="../../editor/gui-designer.html">GUI Designer</a>, save with <code class="inline">UISerializer</code>, load and <code class="inline">UI.AddCollection(...)</code>.</p>

<h2>Designer mode</h2>
<p><code class="inline">UI.IsEditorMode = true</code> enables click-to-select via <code class="inline">OnControlSelected</code> (used by the GUI Designer).</p>
"@ "../.."

$guiEditor = Page "Editor windows" '<a href="../../index.html">Docs</a><span class="sep">/</span><a href="../index.html">API</a><span class="sep">/</span><a href="index.html">GUI</a><span class="sep">/</span><span>Editor</span>' (NavGui 'gui-editor') @"
<h1>Editor windows</h1>
<p class="lead">Tool panels for S3DEditor and other VirtualEditor states. Use <code class="inline">IWindow</code> for panels, or <code class="inline">IEditorWindow</code> for project-script plugins discovered by the editor.</p>

<h2>IWindow</h2>
<p>File: <code class="inline">VirtualEngine/UI/IWindow.cs</code>. Draggable/resizable chrome with optional docking.</p>
<span class="sig">string Title
Tex2D? Icon
bool ShowTitleBar / ShowCloseButton / ShowMaximize / ShowMinimize / ShowShadow
bool IsDraggable / IsResizable / NoDockingAllowed
bool GlassTitleBar / GlassContent
Action? OnClose
IMainMenu? MainMenu
IToolBar? ToolBar</span>
<p>Content children are placed in an internal content root (often inside a scroll container). Helpers in <code class="inline">IWindow.UIHelpers.cs</code>:</p>
<span class="sig">ApplyStandardChrome(Vector2 size, string title)
CreateToolbar / AddToolbarButton / AddToolbarIconButton
CreateVBox / CreateHBox / CreateInset / CreateLabel / CreateSectionHeader
AddSliderRow / AddCheckboxRow
CreateSplitLayout / MountSplitLayout / LayoutSplit</span>

<h2>IEditorWindow (plugins)</h2>
<p>File: <code class="inline">VirtualEngine/UI/IEditorWindow.cs</code>. Subclass in project scripts. <code class="inline">EditorPluginManager</code> discovers concrete types when S3DEditor starts and registers <code class="inline">MenuPath</code>.</p>

<pre><code><span class="kw">using</span> Virtual3D.UI;
<span class="kw">using</span> OpenTK.Mathematics;

<span class="kw">public class</span> <span class="ty">MyToolsWindow</span> : <span class="ty">IEditorWindow</span>
{
    <span class="kw">protected override void</span> <span class="fn">InitEditorWindow</span>()
    {
        <span class="fn">SetMenuPath</span>(<span class="st">"Tools/My Tools"</span>);
        Singleton = <span class="kw">true</span>;
        <span class="fn">ApplyStandardChrome</span>(<span class="kw">new</span> <span class="ty">Vector2</span>(520, 420), <span class="st">"My Tools"</span>);

        <span class="kw">var</span> root = <span class="fn">CreateVBox</span>(<span class="kw">new</span> <span class="ty">Vector2</span>(500, 380), pad: 12, interval: 10);
        <span class="fn">AddCheckboxRow</span>(root, <span class="st">"Enable feature"</span>, on => { });
        <span class="fn">AddSliderRow</span>(root, <span class="st">"Intensity"</span>, 0.5f, v => { });
        <span class="fn">AddChild</span>(root);
    }
}</code></pre>

<table class="api-table">
  <tr><th>Member</th><th>Description</th></tr>
  <tr><td><code>SetMenuPath("Tools/My Tool")</code></td><td>Menu registration path.</td></tr>
  <tr><td><code>Singleton</code></td><td>Default true; one instance reopened on menu click.</td></tr>
  <tr><td><code>InitEditorWindow()</code></td><td>Override to build UI (called from ctor).</td></tr>
  <tr><td><code>IEditorWindow.Open(Type)</code></td><td>Open or reuse singleton.</td></tr>
  <tr><td><code>ClearSingletons()</code></td><td>Clear cached plugin instances.</td></tr>
</table>

<h2>Built-in panel pattern</h2>
<pre><code><span class="kw">public class</span> <span class="ty">MyPanel</span> : <span class="ty">IWindow</span>
{
    <span class="kw">public</span> <span class="fn">MyPanel</span>()
    {
        Title = <span class="st">"My Panel"</span>;
        Size = <span class="kw">new</span> <span class="ty">Vector2</span>(320, 480);
    }
}

UI.<span class="fn">AddControl</span>(myPanel);</code></pre>

<div class="callout">
  <strong>Related:</strong> Hub workspaces are documented under <a href="../../editor/index.html">Editor tools</a>. Visual layout authoring: <a href="../../editor/gui-designer.html">GUI Designer</a>.
</div>
"@ "../.."

# ---- Editor tools ----
$edOverview = Page "Editor tools" '<a href="../index.html">Docs</a><span class="sep">/</span><span>Editor</span>' (NavEditor 'overview') @"
<h1>Editor tools</h1>
<p class="lead">Workspaces shown on the Editor Hub. Each card opens a state (for example <code class="inline">S3DEditor</code>).</p>
<div class="card-grid">
  <a class="card" href="hub.html"><h3>Editor Hub</h3><p>Launcher, categories, search, pins.</p><div class="meta">home</div></a>
  <a class="card" href="s3d-editor/index.html"><h3>3D Scene Editor</h3><p>Levels, Tools, Editors, play preview.</p><div class="meta">S3DEditor</div></a>
  <a class="card" href="material-editor/index.html"><h3>Material Editor</h3><p>Shaders and surfaces.</p><div class="meta">SMaterialEditor</div></a>
  <a class="card" href="s3d-particle-fx.html"><h3>S3D Particle FX</h3><p>3D FX with scene preview.</p><div class="meta">S3DParticleFX</div></a>
  <a class="card" href="gui-designer.html"><h3>GUI Designer</h3><p>Visual UI layouts.</p><div class="meta">SGUIDesigner</div></a>
  <a class="card" href="logic-graph.html"><h3>Logic Graph Editor</h3><p>Visual gameplay logic graphs.</p><div class="meta">SLogicGraphEditor</div></a>
  <a class="card" href="code-editor.html"><h3>Code Editor</h3><p>C# gameplay and UI scripts.</p><div class="meta">SCodeEditor</div></a>
  <a class="card" href="project-manager.html"><h3>Project Manager</h3><p>Settings and packaging.</p><div class="meta">SProjectManager</div></a>
</div>
<h2>S3DEditor tools and windows</h2>
<p>Inside the 3D Scene Editor: settings dialogs, Tools windows, and the Editors menu. Full list: <a href="s3d-editor/dialogs.html">Tools and Editors catalog</a>.</p>
<div class="card-grid">
  <a class="card" href="s3d-editor/cinematic-editor.html"><h3>Cinematic Editor</h3><p>Timeline and camera shots.</p><div class="meta">Editors</div></a>
  <a class="card" href="s3d-editor/conversation-editor.html"><h3>Conversation Editor</h3><p>Dialog trees (.conv).</p><div class="meta">Editors</div></a>
  <a class="card" href="s3d-editor/event-editor.html"><h3>Event Editor</h3><p>Action sequences (.event).</p><div class="meta">Editors</div></a>
  <a class="card" href="s3d-editor/render-settings.html"><h3>Render Settings</h3><p>VSM, bloom, environment.</p><div class="meta">Tools</div></a>
  <a class="card" href="s3d-editor/global-settings.html"><h3>Global Settings</h3><p>Display HDR.</p><div class="meta">Tools</div></a>
  <a class="card" href="s3d-editor/post-processes.html"><h3>Post Processes</h3><p>Effect stack.</p><div class="meta">Tools</div></a>
</div>
<p>Code UI for custom panels: <a href="../api/gui/index.html">GUI API</a>. Changelog: <a href="../updates/index.html">Updates Info</a>.</p>
"@ ".."

$hub = Page "Editor Hub" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Editor</a><span class="sep">/</span><span>Hub</span>' (NavEditor 'hub') @"
<h1>Editor Hub</h1>
<p class="lead">Workspace launcher. Filter by category, pin favorites, search by title or tags.</p>
<table class="api-table">
  <tr><th>Category</th><th>Workspaces</th></tr>
  <tr><td>Scene</td><td>3D Scene Editor (pinned)</td></tr>
  <tr><td>Shading</td><td>Material Editor (pinned), S3D Particle FX</td></tr>
  <tr><td>UI</td><td>GUI Designer, Logic Graph Editor, Code Editor</td></tr>
  <tr><td>Project</td><td>Project Manager (pinned)</td></tr>
</table>
<p>Default pins: 3D Scene Editor, Material Editor, Project Manager.</p>
<p>Map Editor, FX Designer, and Post Process Designer exist as editor states but are hidden from Hub cards.</p>
"@ ".."

$s3d = Page "3D Scene Editor" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Editor</a><span class="sep">/</span><span>S3D</span>' (NavEditor 's3d') @"
<h1>3D Scene Editor</h1>
<p class="lead"><code class="inline">S3DEditor</code> -- author levels, place entities, edit properties, preview play.</p>
<ul>
  <li>Scene graph: roots, GameNodes, components, lights, cameras.</li>
  <li>Drag content from the browser into the viewport or graph.</li>
  <li>Properties panel for exposed fields; GraphNode refs support drag-drop.</li>
  <li>Play runs <code class="inline">OnInit</code> / <code class="inline">Update</code>; particle systems rebind for FX nodes.</li>
  <li>Tools and Editors menus: Render / Global / Post / Scene / GUI settings, Lightmapper, CSG, Blend Space, Navigation, Terrain, Cinematic, Conversation, Event.</li>
  <li>Custom tool windows: subclass <code class="inline">IEditorWindow</code> (see <a href="../api/gui/editor.html">Editor windows</a>).</li>
</ul>
<p><strong>Full reference:</strong> <a href="s3d-editor/index.html">3D Scene Editor docs</a> (panels, every Tools / Editors page). Catalog: <a href="s3d-editor/dialogs.html">Tools and Editors</a>.</p>
"@ ".."

$mapEd = Page "Map Editor" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Editor</a><span class="sep">/</span><span>Map</span>' (NavEditor 'map') @"
<h1>Map Editor</h1>
<p class="lead"><code class="inline">SMapEditor</code> -- 2D maps, tiles, and layout data.</p>
<p>This workspace is not currently shown on the Editor Hub (legacy/advanced).</p>
"@ ".."

$rayEd = Page "Raycast Editor" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Editor</a><span class="sep">/</span><span>Raycast</span>' (NavEditor 'raycast') @"
<h1>Raycast Editor</h1>
<p class="lead"><code class="inline">SRaycastEditor</code> -- debug physics queries and traces.</p>
<p>This tool is not a Hub workspace. Runtime APIs: <a href="../api/raycasting.html">Raycasting</a>, <a href="../api/timing-debug.html">DebugDraw</a>.</p>
"@ ".."

$mat = Page "Material Editor" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Editor</a><span class="sep">/</span><span>Material</span>' (NavEditor 'material') @"
<h1>Material Editor</h1>
<p class="lead"><code class="inline">SMaterialEditor</code> -- node-based shaders with live preview.</p>
<p>Full reference (panels, nodes, compile/export): <a href="material-editor/index.html">Material Editor docs</a>.</p>
"@ ".."

$fx = Page "FX Designer" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Editor</a><span class="sep">/</span><span>FX</span>' (NavEditor 'fx') @"
<h1>FX Designer</h1>
<p class="lead"><code class="inline">SFXDesigner</code> -- particle systems and emitters.</p>
<p>This workspace is not currently shown on the Editor Hub (legacy/advanced). For 3D docked authoring with scene preview, use <a href="s3d-particle-fx.html">S3D Particle FX</a>.</p>
"@ ".."

$s3dpfx = Page "S3D Particle FX" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Editor</a><span class="sep">/</span><span>Particle FX</span>' (NavEditor 's3dpfx') @"
<h1>S3D Particle FX</h1>
<p class="lead"><code class="inline">S3DParticleFX</code> -- 3D particle effects with scene preview and docking layout.</p>
<ul>
  <li>Edit <code class="inline">*.particlefx.json</code> with viewport feedback.</li>
  <li>Place results on <code class="inline">ParticleFXNode</code> in the Scene Editor.</li>
  <li>Playback: <code class="inline">Begin()</code> / <code class="inline">CurrentScene.PlayFX</code> (<a href="../api/particle-fx.html">API</a>).</li>
</ul>
"@ ".."

$post = Page "Post Process" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Editor</a><span class="sep">/</span><span>Post</span>' (NavEditor 'post') @"
<h1>Post Process Designer</h1>
<p class="lead"><code class="inline">SPostProcessDesigner</code> -- bloom, color grading, and screen-space effects.</p>
<p>This workspace is not currently shown on the Editor Hub (legacy/advanced).</p>
"@ ".."

$guiDes = Page "GUI Designer" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Editor</a><span class="sep">/</span><span>GUI Designer</span>' (NavEditor 'gui') @"
<h1>GUI Designer</h1>
<p class="lead"><code class="inline">SGUIDesigner</code> -- visual authoring of UI control trees (menus, HUD layouts, screens).</p>
<ul>
  <li>Palette of editable <code class="inline">UIControl</code> types; drag to create.</li>
  <li>Tree view, properties, and viewport with <code class="inline">IsEditorMode</code>.</li>
  <li>Serialize with <code class="inline">UISerializer</code>; load at runtime via <code class="inline">UI.AddCollection</code>.</li>
</ul>
<p>Build UI in code (game or editor panels): <a href="../api/gui/index.html">GUI API</a>.</p>
"@ ".."

$logic = Page "Logic Graph" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Editor</a><span class="sep">/</span><span>Logic</span>' (NavEditor 'logic') @"
<h1>Logic Graph Editor</h1>
<p class="lead"><code class="inline">SLogicGraphEditor</code> -- visual gameplay logic graphs.</p>
<p>C# scripts: <a href="code-editor.html">Code Editor</a> and <a href="../api/index.html">API</a>.</p>
"@ ".."

$code = Page "Code Editor" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Editor</a><span class="sep">/</span><span>Code</span>' (NavEditor 'code') @"
<h1>Code Editor</h1>
<p class="lead"><code class="inline">SCodeEditor</code> -- edit C# gameplay and UI scripts. Open it from the Hub UI category.</p>
<p>Typical bases: <a href="../api/gamenode.html">GameNode</a>, <a href="../api/gui/editor.html">IEditorWindow</a>.</p>
"@ ".."

$proj = Page "Project Manager" '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Editor</a><span class="sep">/</span><span>Project</span>' (NavEditor 'project') @"
<h1>Project Manager</h1>
<p class="lead"><code class="inline">SProjectManager</code> -- project settings, builds, and content packaging.</p>
"@ ".."

$pages = @{
  "$Root\api\index.html" = $apiOverview
  # gamenode.html is written by _generate_api_ref.ps1 (full member reference)
  "$Root\api\transforms.html" = $transforms
  "$Root\api\raycasting.html" = $raycasting
  "$Root\api\physics-motion.html" = $physics
  "$Root\api\current-scene.html" = $scene
  "$Root\api\input.html" = $input
  "$Root\api\particle-fx.html" = $pfx
  "$Root\api\math-random.html" = $math
  "$Root\api\timing-debug.html" = $timing
  "$Root\api\gui\index.html" = $guiOverview
  "$Root\api\gui\core.html" = $guiCore
  "$Root\api\gui\widgets.html" = $guiWidgets
  "$Root\api\gui\layout.html" = $guiLayout
  "$Root\api\gui\theming.html" = $guiTheme
  "$Root\api\gui\game.html" = $guiGame
  "$Root\api\gui\editor.html" = $guiEditor
  "$Root\editor\index.html" = $edOverview
  "$Root\editor\hub.html" = $hub
  "$Root\editor\s3d-editor.html" = $s3d
  "$Root\editor\map-editor.html" = $mapEd
  "$Root\editor\raycast-editor.html" = $rayEd
  "$Root\editor\fx-designer.html" = $fx
  "$Root\editor\s3d-particle-fx.html" = $s3dpfx
  "$Root\editor\postprocess.html" = $post
  "$Root\editor\gui-designer.html" = $guiDes
  "$Root\editor\logic-graph.html" = $logic
  "$Root\editor\code-editor.html" = $code
  "$Root\editor\project-manager.html" = $proj
}

New-Item -ItemType Directory -Force -Path "$Root\api","$Root\api\gui","$Root\editor" | Out-Null
foreach ($kv in $pages.GetEnumerator()) {
  [System.IO.File]::WriteAllText($kv.Key, $kv.Value, $Utf8)
  Write-Output "wrote $($kv.Key)"
}
Write-Output "done $($pages.Count) pages"
