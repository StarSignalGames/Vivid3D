# Generates the Virtual3D General Guide under docs/guide (ASCII-only).
$ErrorActionPreference = "Stop"
$Root = "C:\GameProjects\docs"
$Out = Join-Path $Root "guide"
$Utf8 = New-Object System.Text.UTF8Encoding $true
$Hub = "../assets/editor/editor-hub"
$S3d = "../assets/editor/s3d-editor"
$Mat = "../assets/editor/material-editor"

New-Item -ItemType Directory -Force -Path $Out | Out-Null

function Nav([string]$active) {
@"
<nav class="nav-section">
  <h3>Start</h3>
  <a href="../index.html" data-search="home">Home</a>
  <a href="index.html" data-search="guide overview"$(if($active -eq 'index'){' class="active"'})>Guide overview</a>
</nav>
<nav class="nav-section">
  <h3>General Guide</h3>
  <a href="01-project-and-hub.html" data-search="project hub"$(if($active -eq 'hub'){' class="active"'})>1. Project and Hub</a>
  <a href="02-first-scene.html" data-search="scene editor cube"$(if($active -eq 'scene'){' class="active"'})>2. First scene</a>
  <a href="03-gameplay-scripts.html" data-search="gamenode script attributes"$(if($active -eq 'scripts'){' class="active"'})>3. Gameplay scripts</a>
  <a href="04-transforms-and-motion.html" data-search="transforms motion physics"$(if($active -eq 'motion'){' class="active"'})>4. Transforms and motion</a>
  <a href="05-raycasts-and-queries.html" data-search="raycast pick query"$(if($active -eq 'rays'){' class="active"'})>5. Raycasts and queries</a>
  <a href="06-hierarchy-tags-spawn.html" data-search="hierarchy tags spawn components"$(if($active -eq 'hierarchy'){' class="active"'})>6. Hierarchy, tags, spawn</a>
  <a href="07-materials-and-fx.html" data-search="material particle fx"$(if($active -eq 'mats'){' class="active"'})>7. Materials and FX</a>
  <a href="08-menus-and-ui.html" data-search="gui state menu"$(if($active -eq 'ui'){' class="active"'})>8. Menus and UI</a>
  <a href="09-play-debug-iterate.html" data-search="play debug package"$(if($active -eq 'play'){' class="active"'})>9. Play, debug, iterate</a>
</nav>
<nav class="nav-section">
  <h3>Also</h3>
  <a href="../tutorials/index.html" data-search="tutorials">Tutorials</a>
  <a href="../gems/index.html" data-search="gems">Gems</a>
  <a href="../api/gamenode.html" data-search="gamenode api">GameNode API</a>
  <a href="../editor/index.html" data-search="editor tools">Editor tools</a>
  <a href="../api/index.html" data-search="api">C# API</a>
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

$B = '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Guide</a>'
$pages = [ordered]@{}

$pages["index.html"] = Page "General Guide" $B "index" @"
<h1>General Guide</h1>
<p class="lead">Build a Virtual3D project from its first scene to a packaged game. The guide covers the editor workflow, practical C# gameplay, visual polish, UI, debugging, and delivery.</p>
<figure class="doc-figure">
  <img src="$Hub/overview.png" alt="Editor Hub showing the available Virtual3D workspaces" />
  <figcaption>The Editor Hub opens the workspace that matches the job: scene building, shading, UI, code, or project delivery.</figcaption>
</figure>

<h2>The complete pipeline</h2>
<ol class="feature-list">
  <li><div><strong>Project and Hub</strong><span>Choose the folder containing project.info and open the right editor.</span></div></li>
  <li><div><strong>First scene</strong><span>Create a Cube, light, and camera; inspect and save the scene.</span></div></li>
  <li><div><strong>Gameplay scripts</strong><span>Attach GameNode code, expose tuning fields, and read input actions.</span></div></li>
  <li><div><strong>Transforms and motion</strong><span>Move, orient, follow, ground, and apply physics in the correct space.</span></div></li>
  <li><div><strong>Raycasts and queries</strong><span>Turn lines of sight and screen positions into useful hits.</span></div></li>
  <li><div><strong>Hierarchy, tags, spawn</strong><span>Find related objects, compose actors, and create runtime content.</span></div></li>
  <li><div><strong>Materials and FX</strong><span>Assign authored surfaces and spawn one-shot effects.</span></div></li>
  <li><div><strong>Menus and UI</strong><span>Load layouts, bind controls, and transition between States.</span></div></li>
  <li><div><strong>Play, debug, iterate</strong><span>Test safely, visualize behavior, schedule work, and package.</span></div></li>
</ol>

<div class="callout"><strong>The craft chapters are 4-6.</strong> They bridge "a script runs" and "the game feels intentional": spatial reasoning, perception, and scene composition.</div>

<h2>Chapters</h2>
<div class="card-grid">
  <a class="card" href="01-project-and-hub.html"><h3>1. Project and Hub</h3><p>Project roots and workspace choices.</p><div class="meta">start</div></a>
  <a class="card" href="02-first-scene.html"><h3>2. First scene</h3><p>Cube, light, camera, properties, save.</p><div class="meta">editor</div></a>
  <a class="card" href="03-gameplay-scripts.html"><h3>3. Gameplay scripts</h3><p>Lifecycle, input, inspector fields.</p><div class="meta">C#</div></a>
  <a class="card" href="04-transforms-and-motion.html"><h3>4. Transforms and motion</h3><p>Spaces, orientation, following, physics.</p><div class="meta">craft</div></a>
  <a class="card" href="05-raycasts-and-queries.html"><h3>5. Raycasts and queries</h3><p>Hits, picking, aim, interaction.</p><div class="meta">craft</div></a>
  <a class="card" href="06-hierarchy-tags-spawn.html"><h3>6. Hierarchy, tags, spawn</h3><p>Composition and runtime objects.</p><div class="meta">craft</div></a>
  <a class="card" href="07-materials-and-fx.html"><h3>7. Materials and FX</h3><p>Material graphs and particles.</p><div class="meta">look</div></a>
  <a class="card" href="08-menus-and-ui.html"><h3>8. Menus and UI</h3><p>Layouts, controls, and States.</p><div class="meta">flow</div></a>
  <a class="card" href="09-play-debug-iterate.html"><h3>9. Play, debug, iterate</h3><p>Console, debug draw, packaging.</p><div class="meta">ship</div></a>
</div>
"@

$pages["01-project-and-hub.html"] = Page "Project and Hub" "$B<span class='sep'>/</span><span>Project and Hub</span>" "hub" @"
<h1>1. Project and Hub</h1>
<p class="lead">A Virtual3D project is a self-contained folder. Select its root once, then use the Hub as a task launcher instead of treating one editor as the whole engine.</p>

<h2>What project.info means</h2>
<p><code class="inline">project.info</code> marks the project root. Tools use that root to resolve relative scene, model, texture, audio, UI, script, and build paths. Select the folder containing the file, not an asset subfolder. Keeping every shipping resource below that root makes editor paths and packaged paths agree.</p>
<ol>
  <li>Start <strong>VirtualEditor</strong> and choose <strong>Select Project</strong>.</li>
  <li>Pick the project root and verify the displayed path before editing.</li>
  <li>If content appears missing, first check that the selected root is correct and that project.info is present.</li>
  <li>Use stable, project-relative paths in scripts; avoid machine-specific absolute paths.</li>
</ol>
<figure class="doc-figure">
  <img src="$Hub/overview.png" alt="Editor Hub with a project selected" />
  <figcaption>The Hub after selecting a project root. Search, category filters, and pinned cards reduce workspace switching time.</figcaption>
</figure>

<h2>Choose a workspace by job</h2>
<table class="api-table">
  <tr><th>Job</th><th>Hub category and workspace</th><th>Use it when</th></tr>
  <tr><td>Compose a level</td><td>Scene - <a href="../editor/s3d-editor/index.html">3D Scene Editor</a></td><td>You need hierarchy, transforms, lighting, physics, or play mode.</td></tr>
  <tr><td>Author a surface</td><td>Shading - <a href="../editor/material-editor/index.html">Material Editor</a></td><td>You need a reusable shader graph and live preview.</td></tr>
  <tr><td>Author particles</td><td>Shading - <a href="../editor/s3d-particle-fx.html">Particle FX</a></td><td>You need impact, smoke, trail, or ambient effects.</td></tr>
  <tr><td>Build menus or HUD</td><td>UI - <a href="../editor/gui-designer.html">GUI Designer</a></td><td>You need a saved layout and named controls.</td></tr>
  <tr><td>Write gameplay</td><td>Development - Code Editor</td><td>You need C# GameNode or State classes.</td></tr>
  <tr><td>Configure and package</td><td>Project - <a href="../editor/project-manager.html">Project Manager</a></td><td>You are setting project metadata or preparing a build.</td></tr>
</table>
<figure class="doc-figure"><img src="$Hub/category-scene.png" alt="Hub Scene category" /><figcaption>Scene category: level composition and world-oriented tools.</figcaption></figure>
<figure class="doc-figure"><img src="$Hub/category-shading.png" alt="Hub Shading category" /><figcaption>Shading category: materials, particles, and post-processing.</figcaption></figure>
<figure class="doc-figure"><img src="$Hub/category-ui.png" alt="Hub UI category" /><figcaption>UI category: visual layouts and supporting logic tools.</figcaption></figure>

<h2>Practical project habits</h2>
<ul>
  <li>Save scenes and generated assets under clear folders such as <code class="inline">scenes</code>, <code class="inline">materials</code>, <code class="inline">fx</code>, and <code class="inline">ui</code>.</li>
  <li>Use names that describe gameplay purpose: <code class="inline">door_security</code> is easier to query than <code class="inline">Cube17</code>.</li>
  <li>Pin the Scene Editor, Code Editor, and Project Manager while building a vertical slice.</li>
  <li>Switch to a dedicated authoring tool for assets; return to Scene Editor to integrate and test them.</li>
</ul>
<p>Next: <a href="02-first-scene.html">2. First scene</a>.</p>
"@

$pages["02-first-scene.html"] = Page "First scene" "$B<span class='sep'>/</span><span>First scene</span>" "scene" @"
<h1>2. First scene</h1>
<p class="lead">Build a small, readable test scene before importing a full level. A selected Cube gives every major panel something concrete to display.</p>
<figure class="doc-figure"><img src="$S3d/overview.png" alt="3D Scene Editor with Cube selected" /><figcaption>Cube is selected: its hierarchy entry, viewport outline, and editable fields refer to the same node.</figcaption></figure>

<h2>Create a useful test scene</h2>
<ol>
  <li>Open <strong>3D Scene Editor</strong> and use <strong>Create</strong> to add a Cube primitive.</li>
  <li>Add a plane or second wide Cube as a floor. Put its top near world Y = 0.</li>
  <li>Use <strong>Create</strong> to add a directional or point light, then rotate or position it until the Cube reads clearly.</li>
  <li>Add a camera if the scene does not already have one. Frame both Cube and floor.</li>
  <li>Select Cube in the Scene Graph and use translate, rotate, and scale tools. Numeric properties are best for exact values; gizmos are best for composition.</li>
  <li>Choose <strong>File - Save Scene</strong> and save a descriptive <code class="inline">.scene</code> below the project root.</li>
</ol>

<figure class="doc-figure"><img src="$S3d/panel-scene-graph.png" alt="Scene Graph with Cube selected" /><figcaption>Scene Graph: selection and parent-child structure. Rename generic primitives as soon as their role is known.</figcaption></figure>
<figure class="doc-figure"><img src="$S3d/panel-properties.png" alt="Properties panel showing Cube fields" /><figcaption>Properties for the selected Cube, including the fields used to place, classify, collide, and render it.</figcaption></figure>

<h2>Read the Properties sections</h2>
<table class="api-table">
  <tr><th>Section</th><th>What belongs there</th><th>First-scene check</th></tr>
  <tr><td>Transform</td><td>Local position, rotation, and scale relative to the parent.</td><td>Cube sits above the floor and has sensible scale.</td></tr>
  <tr><td>General</td><td>Name, visibility, tags, and script-facing identity.</td><td>Rename Cube for its role and add tags only when gameplay needs them.</td></tr>
  <tr><td>Physics</td><td>Static/dynamic behavior, collision shape or layer, and body settings.</td><td>Floor is static; movable props use an appropriate body type.</td></tr>
  <tr><td>Rendering</td><td>Mesh, material, shadows, and render options.</td><td>The mesh and material are visible from the game camera.</td></tr>
</table>

<figure class="doc-figure"><img src="$S3d/toolbar-transform.png" alt="Translate rotate and scale toolbar" /><figcaption>Transform toolbar: choose a gizmo deliberately and verify whether your edit is local or world oriented.</figcaption></figure>
<figure class="doc-figure"><img src="$S3d/panel-scene-view.png" alt="Scene View with selected Cube" /><figcaption>Scene View: navigate, frame the selected Cube, and validate lighting and scale from several angles.</figcaption></figure>
<figure class="doc-figure"><img src="$S3d/panel-content.png" alt="Content Browser panel" /><figcaption>Content Browser: drag project assets into the scene or onto compatible properties.</figcaption></figure>

<div class="callout"><strong>Save before Play.</strong> Play mode can move runtime objects; Stop returns to the editor state. A saved <code class="inline">.scene</code> is your durable source.</div>
<p>Next: <a href="03-gameplay-scripts.html">3. Gameplay scripts</a>.</p>
"@

$pages["03-gameplay-scripts.html"] = Page "Gameplay scripts" "$B<span class='sep'>/</span><span>Gameplay scripts</span>" "scripts" @"
<h1>3. Gameplay scripts</h1>
<p class="lead">A GameNode script turns an editor node into an actor. Initialize references once, update frame-dependent behavior with dt, and expose only the values designers should tune.</p>
<figure class="doc-figure"><img src="$S3d/panel-properties.png" alt="Cube Properties panel where a gameplay script is assigned" /><figcaption>Select Cube, assign the compiled GameNode class in Properties, then tune its exposed fields without changing code.</figcaption></figure>

<h2>OnInit versus Update</h2>
<ul>
  <li><code class="inline">OnInit()</code> runs when play begins. Cache children/components, add runtime tags, and establish initial state here.</li>
  <li><code class="inline">Update(float dt)</code> runs every frame. Read input and move using rates multiplied by <code class="inline">dt</code>.</li>
  <li>Do not repeat hierarchy searches or resource loads every frame when the result can be cached in OnInit.</li>
</ul>
<pre><code><span class="kw">using</span> OpenTK.Mathematics;
<span class="kw">using</span> Virtual3D.World;

<span class="kw">public class</span> <span class="ty">Mover</span> : <span class="ty">GameNode</span>
{
    [<span class="ty">ShowInEditor</span>, <span class="ty">Range</span>(0.5f, 20f)]
    <span class="kw">public float</span> Speed { <span class="kw">get</span>; <span class="kw">set</span>; } = 5f;

    <span class="kw">public override void</span> <span class="fn">OnInit</span>()
    {
        <span class="fn">AddTag</span>(<span class="st">"player"</span>);
    }

    <span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
    {
        <span class="kw">var</span> move = CurrentInput.Move;
        <span class="kw">var</span> direction = <span class="kw">new</span> <span class="ty">Vector3</span>(move.X, 0f, -move.Y);
        <span class="fn">MoveAlong</span>(direction, Speed * dt, <span class="ty">TransformSpace</span>.World);

        <span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Jump"</span>) &amp;&amp; <span class="fn">IsGrounded</span>())
            <span class="fn">AddImpulse</span>(<span class="ty">Vector3</span>.UnitY * 6f, <span class="ty">TransformSpace</span>.World);
    }
}</code></pre>

<h2>ShowInEditor and related attributes</h2>
<p><code class="inline">ShowInEditor</code> makes a public property visible to the inspector. <code class="inline">Range</code> communicates safe numeric bounds. <code class="inline">UserProperty</code> marks editable project data, while <code class="inline">HideInEditor</code> keeps an otherwise discoverable member out of the panel. Prefer properties with useful defaults and units in their names.</p>
<pre><code>[<span class="ty">ShowInEditor</span>, <span class="ty">Range</span>(0f, 100f)]
<span class="kw">public float</span> MaxHealth { <span class="kw">get</span>; <span class="kw">set</span>; } = 100f;

[<span class="ty">ShowInEditor</span>]
<span class="kw">public string</span> InteractAction { <span class="kw">get</span>; <span class="kw">set</span>; } = <span class="st">"Interact"</span>;

[<span class="ty">HideInEditor</span>]
<span class="kw">public float</span> RuntimeHealth { <span class="kw">get</span>; <span class="kw">private set</span>; }</code></pre>

<h2>Attach, compile, test</h2>
<ol>
  <li>Create the <code class="inline">.cs</code> file under the project and save it.</li>
  <li>Wait for the project assembly to recompile. Fix Console errors before looking for the class in Properties.</li>
  <li>Select the target node, assign the compiled class, and set exposed values.</li>
  <li>Save the scene, press Play, and test actions through <a href="../api/ref/currentinput.html"><code class="inline">CurrentInput</code></a>.</li>
  <li>After a code change, save and let recompilation finish before pressing Play again. A stale assembly can make a correct edit appear ineffective.</li>
</ol>
<div class="callout"><strong>Keep actions semantic.</strong> Ask for <code class="inline">"Jump"</code>, <code class="inline">"Fire"</code>, or <code class="inline">"Interact"</code>, not a particular key. Input bindings can then change without rewriting actors.</div>
<p>Next: <a href="04-transforms-and-motion.html">4. Transforms and motion</a>.</p>
"@

$pages["04-transforms-and-motion.html"] = Page "Transforms and motion" "$B<span class='sep'>/</span><span>Transforms and motion</span>" "motion" @"
<h1>4. Transforms and motion</h1>
<p class="lead">Most movement bugs are space bugs or time-step bugs. Decide whether each value is local or world data, then pass distances and angles for this frame.</p>

<h2>Local and world space</h2>
<p><code class="inline">LocalPosition</code> is relative to the parent. <code class="inline">WorldPosition</code> is the final scene position and is read-only; use <code class="inline">SetWorldPosition</code> to place a parented node globally. <code class="inline">Forward</code>, <code class="inline">Right</code>, and <code class="inline">Up</code> are world-space axes derived from current orientation.</p>
<pre><code><span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
{
    <span class="fn">Move</span>(<span class="kw">new</span> <span class="ty">Vector3</span>(0f, 0f, -3f * dt), <span class="ty">TransformSpace</span>.Local);
    <span class="fn">MoveAlong</span>(<span class="ty">Vector3</span>.UnitY, 1f * dt, <span class="ty">TransformSpace</span>.World);

    <span class="kw">var</span> muzzleWorld = WorldPosition + Forward * 0.8f + Right * 0.2f + Up * 0.1f;
    DebugDraw.<span class="fn">Line</span>(WorldPosition, muzzleWorld);
}</code></pre>
<p><code class="inline">Move(delta, Local)</code> rotates the delta with the actor; local -Z means forward. <code class="inline">Move(delta, World)</code> leaves world axes unchanged. <code class="inline">MoveAlong</code> normalizes a direction and applies a distance. <code class="inline">MoveToward</code> moves no farther than a per-frame maximum, so it does not overshoot.</p>

<h2>Facing and camera motion</h2>
<pre><code><span class="kw">var</span> enemy = CurrentScene.<span class="fn">FindNearest</span>&lt;<span class="ty">Enemy</span>&gt;(WorldPosition, 30f);
<span class="kw">if</span> (enemy != <span class="kw">null</span>)
{
    <span class="fn">MoveToward</span>(enemy.WorldPosition, 4f * dt);
    <span class="fn">SmoothLookAt</span>(enemy.WorldPosition, 2.5f * dt);
}

<span class="kw">if</span> (LinearVelocity.LengthSquared &gt; 0.01f)
    <span class="fn">AlignToVector</span>(LinearVelocity, <span class="ty">TransformSpace</span>.World);</code></pre>
<p><code class="inline">LookAt</code> snaps Forward toward a world point. <code class="inline">SmoothLookAt</code> limits rotation this frame. <code class="inline">AlignToVector</code> aligns local +Y, useful for arrows, effects, and objects whose authored long axis is Y. Choose based on the asset's authored axis.</p>
<pre><code><span class="kw">public class</span> <span class="ty">FollowCamera</span> : <span class="ty">GameNode</span>
{
    [<span class="ty">ShowInEditor</span>] <span class="kw">public GameNode</span>? Target { <span class="kw">get</span>; <span class="kw">set</span>; }

    <span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
    {
        <span class="kw">if</span> (Target == <span class="kw">null</span>) <span class="kw">return</span>;
        <span class="fn">Follow</span>(Target, <span class="kw">new</span> <span class="ty">Vector3</span>(0f, 2f, 6f), 8f, dt);
        <span class="fn">SmoothLookAt</span>(Target.WorldPosition + <span class="ty">Vector3</span>.UnitY, 5f * dt);
        <span class="comment">// For an orbit camera instead:</span>
        <span class="comment">// Orbit(Target, CurrentInput.Look.X * dt, 6f, 2f);</span>
    }
}</code></pre>

<h2>Recipe: shotgun pellets in local space</h2>
<p>Define spread around the muzzle in its local coordinates. Convert a world aim point into local space, perturb there, then transform each pellet endpoint back to world. This keeps the pattern attached to weapon orientation.</p>
<pre><code><span class="kw">var</span> aimWorld = WorldPosition + Forward * 60f;
<span class="kw">var</span> aimLocal = <span class="fn">InverseTransformPosition</span>(aimWorld);

<span class="kw">for</span> (<span class="kw">int</span> i = 0; i &lt; 8; i++)
{
    <span class="kw">var</span> spread = <span class="kw">new</span> <span class="ty">Vector3</span>(
        GameRandom.<span class="fn">Range</span>(-0.45f, 0.45f),
        GameRandom.<span class="fn">Range</span>(-0.45f, 0.45f),
        0f);
    <span class="kw">var</span> pelletEndWorld = <span class="fn">TransformPosition</span>(aimLocal + spread);
    <span class="kw">var</span> hit = <span class="fn">RayCastTo</span>(pelletEndWorld);
    DebugDraw.<span class="fn">Line</span>(WorldPosition, hit.Hit ? hit.Position : pelletEndWorld);
}</code></pre>

<h2>Grounding and physics motion</h2>
<pre><code><span class="kw">public override void</span> <span class="fn">OnInit</span>()
{
    <span class="fn">SnapToGround</span>(maxDistance: 20f, offset: 0.05f);
}

<span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
{
    <span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Jump"</span>) &amp;&amp; <span class="fn">IsGrounded</span>(0.25f))
        <span class="fn">AddImpulse</span>(<span class="ty">Vector3</span>.UnitY * 7f, <span class="ty">TransformSpace</span>.World);

    AngularVelocity = <span class="kw">new</span> <span class="ty">Vector3</span>(0f, 0.4f, 0f);
}</code></pre>
<p><code class="inline">LinearVelocity</code> and <code class="inline">AngularVelocity</code> describe ongoing rigid-body motion. <code class="inline">AddImpulse</code> changes velocity immediately; its space overload lets a local recoil vector follow the actor. Physics helpers require a suitable non-static body.</p>
<p>References: <a href="../api/transforms.html">Transforms</a>, <a href="../api/physics-motion.html">Physics and motion</a>, and <a href="../api/gamenode.html#sec-transforms">GameNode transforms</a>.</p>
<p>Next: <a href="05-raycasts-and-queries.html">5. Raycasts and queries</a>.</p>
"@

$pages["05-raycasts-and-queries.html"] = Page "Raycasts and queries" "$B<span class='sep'>/</span><span>Raycasts and queries</span>" "rays" @"
<h1>5. Raycasts and queries</h1>
<p class="lead">Raycasts answer what lies along a segment. Use GameNode casts for actor-relative sensing and CurrentScene picks for screen, camera, and world queries.</p>

<h2>Choose the cast that states intent</h2>
<table class="api-table">
  <tr><th>API</th><th>Meaning</th></tr>
  <tr><td><code>RayCastForward(distance)</code></td><td>From this node along local Forward.</td></tr>
  <tr><td><code>RayCastUp(distance)</code></td><td>From this node along local +Y.</td></tr>
  <tr><td><code>RayCastDown(distance)</code></td><td>From this node along world -Y.</td></tr>
  <tr><td><code>RayCastTo(worldEnd)</code></td><td>From this node to an exact world point.</td></tr>
  <tr><td><code>CurrentScene.MousePick(screenPos)</code></td><td>From the active viewport through a screen coordinate.</td></tr>
  <tr><td><code>CurrentScene.CameraPick(screenPos)</code></td><td>Explicit alias for camera-oriented screen picking.</td></tr>
  <tr><td><code>CurrentScene.GroundCast(origin)</code></td><td>World -Y from an arbitrary origin.</td></tr>
</table>
<pre><code><span class="kw">if</span> (<span class="fn">RayCast</span>(Forward, 25f, <span class="kw">out var</span> hit, <span class="ty">TransformSpace</span>.World))
{
    DebugDraw.<span class="fn">Line</span>(hit.RayOrigin, hit.Position);
    DebugDraw.<span class="fn">Sphere</span>(hit.Position, 0.15f, duration: 0.25f);
}</code></pre>
<p>The return-value form is convenient when you need the complete <code class="inline">RayCastHit</code>. The bool/out overload reads naturally in a conditional. Inspect <code class="inline">Hit</code>, <code class="inline">Position</code>, <code class="inline">Normal</code>, <code class="inline">Distance</code>, and <code class="inline">HitGameNode</code>. A GameNode cast ignores its owning subtree so the actor does not immediately hit its own mesh.</p>

<h2>Scene picking and explicit ignore lists</h2>
<pre><code>CurrentScene.<span class="fn">PreferGpuPicking</span>();

<span class="kw">var</span> picked = CurrentScene.<span class="fn">MousePick</span>(
    CurrentInput.MousePosition,
    <span class="kw">new</span> <span class="ty">GraphNode</span>[] { <span class="kw">this</span> },
    ignoreSubtrees: <span class="kw">true</span>);

<span class="kw">if</span> (picked.Hit)
    DebugDraw.<span class="fn">Sphere</span>(picked.Position, 0.1f, duration: 0.1f);</code></pre>
<p>GPU picking can improve viewport-style selection when supported. Keep CPU raycasts for gameplay physics questions and use an ignore list when the query originates outside a GameNode helper. Ignoring the whole self-subtree handles weapons, child meshes, and attachments together.</p>

<h2>Recipe: soft aim assist</h2>
<pre><code><span class="kw">var</span> shot = <span class="fn">RayCastForward</span>(80f);
<span class="kw">if</span> (!shot.Hit)
{
    <span class="kw">var</span> target = CurrentScene.<span class="fn">FindNearest</span>&lt;<span class="ty">Enemy</span>&gt;(
        WorldPosition + Forward * 18f, 5f);
    <span class="kw">if</span> (target != <span class="kw">null</span> &amp;&amp;
        CurrentScene.<span class="fn">HasLineOfSight</span>(<span class="kw">this</span>, target))
        shot = <span class="fn">RayCastTo</span>(target.WorldPosition);
}

<span class="kw">if</span> (shot.Hit)
    CurrentScene.<span class="fn">PlayFX</span>(<span class="st">"fx/hit.particlefx.json"</span>, shot.Position);</code></pre>
<p>Keep the assist radius small and require line of sight. Direct aim wins; assistance only fills a near miss.</p>

<h2>Recipe: prompt while looking at a tagged door</h2>
<pre><code>[<span class="ty">ShowInEditor</span>]
<span class="kw">public UIControl</span>? InteractionPrompt { <span class="kw">get</span>; <span class="kw">set</span>; }

<span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
{
    <span class="kw">var</span> hit = <span class="fn">RayCastForward</span>(3f);
    <span class="kw">var</span> door = hit.HitGameNode;
    <span class="kw">bool</span> canOpen = door != <span class="kw">null</span> &amp;&amp; door.<span class="fn">HasTag</span>(<span class="st">"door"</span>);

    <span class="kw">if</span> (InteractionPrompt != <span class="kw">null</span>)
        InteractionPrompt.IsVisible = canOpen;

    DebugDraw.<span class="fn">Line</span>(WorldPosition, hit.Hit ? hit.Position : WorldPosition + Forward * 3f);
}</code></pre>
<p>References: <a href="../api/raycasting.html">Raycasting guide</a> and <a href="../api/ref/raycasthit.html">RayCastHit</a>.</p>
<p>Next: <a href="06-hierarchy-tags-spawn.html">6. Hierarchy, tags, spawn</a>.</p>
"@

$pages["06-hierarchy-tags-spawn.html"] = Page "Hierarchy, tags, spawn" "$B<span class='sep'>/</span><span>Hierarchy, tags, spawn</span>" "hierarchy" @"
<h1>6. Hierarchy, tags, spawn</h1>
<p class="lead">Use hierarchy for ownership and relative placement, components for capabilities, tags for roles, and scene queries for relationships that cross actor boundaries.</p>

<h2>Get is direct; Find is recursive</h2>
<table class="api-table">
  <tr><th>Need</th><th>Use</th><th>Cost and intent</th></tr>
  <tr><td>Known direct child</td><td><code>GetChild&lt;T&gt;()</code></td><td>Checks the immediate actor structure.</td></tr>
  <tr><td>Nested descendant</td><td><code>FindChild&lt;T&gt;()</code></td><td>Walks deeper hierarchy.</td></tr>
  <tr><td>Component on this node</td><td><code>GetComponent&lt;T&gt;()</code></td><td>Checks direct components.</td></tr>
  <tr><td>Component below this node</td><td><code>FindComponent&lt;T&gt;()</code></td><td>Searches descendants.</td></tr>
</table>
<pre><code><span class="kw">private</span> <span class="ty">GameNode</span>? _muzzle;
<span class="kw">private</span> <span class="ty">StaticMeshComponent</span>? _mesh;

<span class="kw">public override void</span> <span class="fn">OnInit</span>()
{
    _muzzle = <span class="fn">FindChild</span>&lt;<span class="ty">GameNode</span>&gt;();
    _mesh = <span class="fn">GetComponent</span>&lt;<span class="ty">StaticMeshComponent</span>&gt;()
        ?? <span class="fn">FindComponent</span>&lt;<span class="ty">StaticMeshComponent</span>&gt;();
}</code></pre>
<p>Cache stable results in OnInit. Prefer Get when the actor contract says "this node owns it directly"; use Find only when nesting is intentionally flexible.</p>

<h2>Tags are roles, not object names</h2>
<pre><code><span class="kw">public override void</span> <span class="fn">OnInit</span>()
{
    <span class="fn">AddTag</span>(<span class="st">"enemy"</span>);
    <span class="fn">AddTag</span>(<span class="st">"damageable"</span>);
}

<span class="kw">var</span> doors = CurrentScene.<span class="fn">FindNodesWithTag</span>(<span class="st">"door"</span>);
<span class="kw">foreach</span> (<span class="kw">var</span> door <span class="kw">in</span> doors)
    <span class="kw">if</span> (door.<span class="fn">HasTag</span>(<span class="st">"locked"</span>)) <span class="fn">ShowLockMarker</span>(door);</code></pre>
<p>Names identify a particular authored object. Tags group any number of objects by gameplay meaning. Type queries express implementation type; tags express role.</p>

<h2>Spawn and find at scene scope</h2>
<pre><code><span class="kw">var</span> projectile = CurrentScene.<span class="fn">Spawn</span>&lt;<span class="ty">Projectile</span>&gt;(
    WorldPosition + Forward, <span class="st">"PlayerProjectile"</span>);
projectile.<span class="fn">AlignToVector</span>(Forward, <span class="ty">TransformSpace</span>.World);

<span class="kw">var</span> crate = CurrentScene.<span class="fn">SpawnModel</span>(
    <span class="st">"models/props/crate.fbx"</span>, WorldPosition + Right * 2f, <span class="st">"SupplyCrate"</span>);

<span class="kw">var</span> nearest = CurrentScene.<span class="fn">FindNearest</span>&lt;<span class="ty">Enemy</span>&gt;(WorldPosition, 25f);</code></pre>
<p><code class="inline">Spawn&lt;T&gt;</code> creates a typed root and is best for behavior. <code class="inline">SpawnModel</code> creates imported visual content. Give spawned roots useful names for debugging, and initialize tags or dependencies in the spawned type's OnInit.</p>

<h2>Parenting pattern: weapon on a hand</h2>
<p>Model the character as a root with skeleton/bone descendants. Place the weapon under the hand bone so the weapon's local transform becomes its grip offset. Keep gameplay behavior on a weapon GameNode and visuals/components below it. Cache the hand with a recursive child search during setup, parent the weapon once, then tune local position and rotation instead of rewriting world transforms every frame.</p>
<pre><code><span class="kw">var</span> hand = <span class="fn">FindChild</span>&lt;<span class="ty">HandSocket</span>&gt;();
<span class="kw">var</span> weapon = CurrentScene.<span class="fn">Spawn</span>&lt;<span class="ty">Rifle</span>&gt;(name: <span class="st">"EquippedRifle"</span>);
<span class="kw">if</span> (hand != <span class="kw">null</span>)
{
    hand.<span class="fn">AddChild</span>(weapon);
    weapon.LocalPosition = <span class="kw">new</span> <span class="ty">Vector3</span>(0.03f, 0.01f, -0.08f);
    weapon.EulerRotation = <span class="kw">new</span> <span class="ty">Vector3</span>(0f, 90f, 0f);
}</code></pre>

<h2>Destroy timing</h2>
<p><code class="inline">Destroy</code> removes a node from active scene life. Treat the node and its subtree as unavailable after requesting destruction: stop issuing movement, queries, or effects through it. For delayed cleanup, schedule destruction instead of maintaining a timer in Update.</p>
<pre><code><span class="fn">PlayDeathFX</span>();
<span class="fn">InvokeAfter</span>(0.15f, () =&gt; CurrentScene.<span class="fn">Destroy</span>(<span class="kw">this</span>));</code></pre>
<p>References: <a href="../api/ref/currentscene.html">CurrentScene</a> and <a href="../api/gamenode.html#sec-hierarchy">GameNode hierarchy</a>.</p>
<p>Next: <a href="07-materials-and-fx.html">7. Materials and FX</a>.</p>
"@

$pages["07-materials-and-fx.html"] = Page "Materials and FX" "$B<span class='sep'>/</span><span>Materials and FX</span>" "mats" @"
<h1>7. Materials and FX</h1>
<p class="lead">Materials explain what a surface is; particle FX explain what just happened. Author both as reusable assets and trigger them from small gameplay decisions.</p>
<figure class="doc-figure"><img src="$Mat/overview.png" alt="Material Editor with a rich connected material graph" /><figcaption>Material Editor: a connected graph drives the live surface preview and exposes reusable parameters.</figcaption></figure>

<h2>Author and assign a material</h2>
<ol class="feature-list">
  <li><div><strong>Build the graph</strong><span>Combine textures, constants, math, and PBR inputs around a clear material purpose.</span></div></li>
  <li><div><strong>Inspect the preview</strong><span>Rotate the preview and test roughness, metallic response, normals, and emissive values.</span></div></li>
  <li><div><strong>Expose parameters</strong><span>Keep artist-facing controls named and bounded; avoid duplicating graphs for small color changes.</span></div></li>
  <li><div><strong>Compile and save</strong><span>Write the asset below the project root, then assign it in Scene Editor or code.</span></div></li>
</ol>
<figure class="doc-figure"><img src="$Mat/panel-graph.png" alt="Material node graph panel" /><figcaption>Graph panel: data flows from authored inputs toward the material output.</figcaption></figure>
<figure class="doc-figure"><img src="$Mat/panel-preview.png" alt="Material preview panel" /><figcaption>Preview panel: validate the compiled surface under useful lighting before scene integration.</figcaption></figure>
<figure class="doc-figure"><img src="$Mat/panel-properties.png" alt="Material properties panel" /><figcaption>Properties panel: edit the selected node or exposed material settings.</figcaption></figure>

<pre><code><span class="kw">var</span> damaged = ResourceManager.<span class="fn">LoadMaterial</span>(
    <span class="st">"materials/metal_damaged.cs"</span>);
<span class="kw">if</span> (damaged != <span class="kw">null</span>)
    <span class="fn">SetMaterial</span>(damaged);

CurrentScene.<span class="fn">PlayFX</span>(
    <span class="st">"fx/sparks.particlefx.json"</span>,
    WorldPosition + Forward * 0.5f,
    autoBegin: <span class="kw">true</span>);</code></pre>
<p><code class="inline">SetMaterial</code> applies a loaded material to the compatible render node. <code class="inline">PlayFX</code> is ideal for a one-shot effect; use a persistent ParticleFXNode when gameplay must stop, restart, or reposition the effect over time.</p>
<div class="callout"><strong>Path discipline matters.</strong> Use project-relative material and FX paths so the same code works in the editor and packaged game.</div>
<p>References: <a href="../editor/material-editor/index.html">Material Editor</a> and <a href="../editor/s3d-particle-fx.html">Particle FX</a>.</p>
<p>Next: <a href="08-menus-and-ui.html">8. Menus and UI</a>.</p>
"@

$pages["08-menus-and-ui.html"] = Page "Menus and UI" "$B<span class='sep'>/</span><span>Menus and UI</span>" "ui" @"
<h1>8. Menus and UI</h1>
<p class="lead">Save visual structure as a UI asset, find controls by stable names, and let State objects own each screen's lifetime and transitions.</p>

<h2>Layout workflow</h2>
<ol>
  <li>Build panels, labels, images, and buttons in <a href="../editor/gui-designer.html">GUI Designer</a>.</li>
  <li>Name controls that code must find, such as <code class="inline">New Game</code>, <code class="inline">Resume</code>, or <code class="inline">Health Label</code>.</li>
  <li>Save the layout under the project as a <code class="inline">.ui</code> file.</li>
  <li>Load it in a State, add its collection to the State UI, and bind events once in InitState.</li>
</ol>

<pre><code><span class="kw">public class</span> <span class="ty">MainMenuState</span> : <span class="ty">State</span>
{
    <span class="kw">public override void</span> <span class="fn">InitState</span>()
    {
        <span class="kw">base</span>.<span class="fn">InitState</span>();

        <span class="kw">var</span> menu = ResourceManager.<span class="fn">LoadUI</span>(
            <span class="st">"ui/main-menu.ui"</span>, Window.ClientSize);
        UI.<span class="fn">AddCollection</span>(menu);

        <span class="kw">var</span> play = menu.<span class="fn">FindControl</span>&lt;<span class="ty">TextButton</span>&gt;(<span class="st">"New Game"</span>);
        <span class="kw">var</span> quit = menu.<span class="fn">FindControl</span>&lt;<span class="ty">TextButton</span>&gt;(<span class="st">"Quit"</span>);

        <span class="kw">if</span> (play != <span class="kw">null</span>)
            play.OnClick = <span class="fn">StartGame</span>;
        <span class="kw">if</span> (quit != <span class="kw">null</span>)
            quit.OnClick = () =&gt; Window.<span class="fn">Close</span>();
    }

    <span class="kw">private void</span> <span class="fn">StartGame</span>()
    {
        Window.<span class="fn">PopState</span>();
        <span class="kw">var</span> game = ResourceManager.<span class="fn">GetState</span>(<span class="st">"GameplayState"</span>);
        <span class="kw">if</span> (game != <span class="kw">null</span>)
            Window.<span class="fn">PushState</span>(game);
    }
}</code></pre>

<h2>Push and pop deliberately</h2>
<p><code class="inline">PushState</code> places a new screen or mode on top. <code class="inline">PopState</code> removes the current one. Push a pause overlay when the gameplay State must remain underneath; pop the menu before pushing gameplay when the old screen should be gone. Avoid stacking duplicate States after repeated button presses.</p>
<pre><code><span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Pause"</span>))
{
    <span class="kw">var</span> pause = ResourceManager.<span class="fn">GetState</span>(<span class="st">"PauseState"</span>);
    <span class="kw">if</span> (pause != <span class="kw">null</span>)
        Window.<span class="fn">PushState</span>(pause);
}</code></pre>
<p>Check every <code class="inline">LoadUI</code> and <code class="inline">FindControl</code> result before use. A missing path or renamed control should produce a clear, recoverable menu error instead of a null crash.</p>
<p>References: <a href="../editor/gui-designer.html">GUI Designer</a> and <a href="../api/gui/index.html">GUI API</a>.</p>
<p>Next: <a href="09-play-debug-iterate.html">9. Play, debug, iterate</a>.</p>
"@

$pages["09-play-debug-iterate.html"] = Page "Play, debug, iterate" "$B<span class='sep'>/</span><span>Play, debug, iterate</span>" "play" @"
<h1>9. Play, debug, iterate</h1>
<p class="lead">Short feedback loops beat large speculative changes. Save, Play, observe Console and debug geometry, Stop, fix one behavior, and repeat before packaging.</p>
<figure class="doc-figure tight"><img src="$S3d/toolbar-playback.png" alt="Scene Editor playback toolbar" /><figcaption>Playback toolbar: Play enters runtime simulation; Stop returns to editing.</figcaption></figure>
<figure class="doc-figure tight"><img src="$S3d/icon-play.png" alt="Play icon" /> <img src="$S3d/icon-stop.png" alt="Stop icon" /><figcaption>Play starts GameNode OnInit and Update. Stop ends runtime state and restores the editor workflow.</figcaption></figure>

<h2>A reliable test loop</h2>
<ol>
  <li>Save scripts and wait for compilation to finish.</li>
  <li>Save the <code class="inline">.scene</code>.</li>
  <li>Press Play and reproduce one behavior with a short, explicit test.</li>
  <li>Read Console from the first error onward; later errors can be consequences.</li>
  <li>Use temporary DebugDraw lines and spheres to verify invisible spatial assumptions.</li>
  <li>Press Stop before changing editor properties, then repeat.</li>
</ol>
<figure class="doc-figure"><img src="$S3d/panel-console.png" alt="Scene Editor Console output panel" /><figcaption>Console: compilation diagnostics, runtime messages, and exceptions are part of the test result.</figcaption></figure>

<h2>Visualize and schedule</h2>
<pre><code><span class="kw">var</span> hit = <span class="fn">RayCastForward</span>(20f);
<span class="kw">var</span> end = hit.Hit ? hit.Position : WorldPosition + Forward * 20f;
DebugDraw.<span class="fn">Line</span>(WorldPosition, end);

<span class="kw">if</span> (hit.Hit)
    DebugDraw.<span class="fn">Sphere</span>(hit.Position, 0.2f, duration: 0.5f);

<span class="fn">InvokeAfter</span>(0.25f, () =&gt;
    CurrentScene.<span class="fn">PlayFX</span>(<span class="st">"fx/dust.particlefx.json"</span>, WorldPosition));</code></pre>
<p><code class="inline">DebugDraw</code> makes rays, target points, normals, and ranges visible. <code class="inline">InvokeAfter</code> delegates to the scene scheduler and is preferable to a one-off countdown field. For global work, <code class="inline">SceneScheduler.InvokeAfter</code> returns a job id that can be tracked.</p>

<h2>Before packaging</h2>
<ol class="feature-list">
  <li><div><strong>Resolve errors</strong><span>Package from a clean compile and test the startup path from a fresh launch.</span></div></li>
  <li><div><strong>Verify project-relative assets</strong><span>Scenes, materials, FX, UI, audio, and models must resolve below the selected root.</span></div></li>
  <li><div><strong>Check flow</strong><span>Test menu-to-game, pause/resume, failure, restart, and exit transitions.</span></div></li>
  <li><div><strong>Use Project Manager</strong><span>Review project metadata and packaging settings, produce the build, then test that output separately.</span></div></li>
</ol>
<p>Open <a href="../editor/project-manager.html">Project Manager</a> from the Hub for packaging. A successful editor Play session does not prove the packaged build contains every referenced asset, so always run the produced game.</p>
<div class="callout"><strong>Continue deeper:</strong> use the <a href="../api/gamenode.html">GameNode API</a>, <a href="../api/index.html">C# API guides</a>, and <a href="../editor/index.html">editor references</a> when a recipe needs exact overloads or tool controls.</div>
"@

$obsolete = @(
  "04-materials-and-fx.html",
  "05-menus-and-ui.html",
  "06-play-build-iterate.html"
)
foreach ($name in $obsolete) {
  $oldPath = Join-Path $Out $name
  if (Test-Path $oldPath) {
    Remove-Item -Force $oldPath
    Write-Output "removed guide\$name"
  }
}

foreach ($kv in $pages.GetEnumerator()) {
  $path = Join-Path $Out $kv.Key
  [System.IO.File]::WriteAllText($path, $kv.Value, $Utf8)
  Write-Output "wrote guide\$($kv.Key)"
}
Write-Output "done $($pages.Count) guide pages"
