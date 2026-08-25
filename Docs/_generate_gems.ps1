# Generates Virtual3D Gems under docs/gems (ASCII-only).
# Unique one-off techniques: editor / script / both, simple -> complex.
$ErrorActionPreference = "Stop"
$Root = "C:\GameProjects\docs"
$Out = Join-Path $Root "gems"
$Utf8 = New-Object System.Text.UTF8Encoding $true
New-Item -ItemType Directory -Force -Path $Out | Out-Null

# id, file, name, kind (editor|script|both), tier (simple|medium|complex), blurb
$Gems = @(
  @{ Id="ghost-ledger"; File="01-ghost-ledger.html"; Name="Scene Graph Search"; Kind="editor"; Tier="simple";
     Blurb="Use Scene Graph search to find and rename nodes without scrolling the full tree." }
  @{ Id="soft-latch"; File="02-soft-latch.html"; Name="Pin Properties"; Kind="editor"; Tier="simple";
     Blurb="Pin Properties so the inspector stays on one node while you click elsewhere." }
  @{ Id="chrome-mirage"; File="03-chrome-mirage.html"; Name="Fix Chrome Materials"; Kind="editor"; Tier="simple";
     Blurb="Lower metallic and raise roughness so meshes do not mirror the sky IBL." }
  @{ Id="whisper-axis"; File="04-whisper-axis.html"; Name="Move Deadzone"; Kind="script"; Tier="simple";
     Blurb="Ignore small Move stick values so stick noise does not move the actor every frame." }
  @{ Id="ember-tick"; File="05-ember-tick.html"; Name="Cooldown Timer"; Kind="script"; Tier="simple";
     Blurb="A single float that counts down with dt and stays at zero when idle." }
  @{ Id="silk-ray"; File="06-silk-ray.html"; Name="Raycast Debug Line"; Kind="script"; Tier="simple";
     Blurb="Draw RayCastForward with an explicit miss endpoint so misses still show a line." }
  @{ Id="hitchhiker-nodes"; File="07-hitchhiker-nodes.html"; Name="Named Waypoints"; Kind="both"; Tier="simple";
     Blurb="Empty named nodes as destinations that FindChildByName can resolve at runtime." }
  @{ Id="gravity-gossip"; File="08-gravity-gossip.html"; Name="Grounded Jump"; Kind="script"; Tier="medium";
     Blurb="Apply jump impulse only on a pressed edge while IsGrounded reports contact." }
  @{ Id="pocket-watch"; File="09-pocket-watch.html"; Name="InvokeAfter Once"; Kind="script"; Tier="medium";
     Blurb="Call InvokeAfter once at the event, not every Update frame." }
  @{ Id="velvet-socket"; File="10-velvet-socket.html"; Name="Muzzle Socket Child"; Kind="both"; Tier="medium";
     Blurb="A child empty as a muzzle socket, found once with FindChildByName in OnInit." }
  @{ Id="arc-reactor"; File="11-arc-reactor.html"; Name="Point Light Tuning"; Kind="editor"; Tier="medium";
     Blurb="Set point light intensity and range so the area reads without washing out." }
  @{ Id="strobe-brand"; File="12-strobe-brand.html"; Name="Runtime SetMaterial"; Kind="both"; Tier="medium";
     Blurb="Load a material and assign it to a mesh at runtime with SetMaterial." }
  @{ Id="doppelganger-cam"; File="13-doppelganger-cam.html"; Name="Follow Camera"; Kind="script"; Tier="medium";
     Blurb="A camera actor that Follows a target and SmoothLookAts its world position." }
  @{ Id="paper-trail"; File="14-paper-trail.html"; Name="DebugDraw Toggle"; Kind="script"; Tier="medium";
     Blurb="Toggle DebugDraw rays and normals behind an input action." }
  @{ Id="stage-whisper"; File="15-stage-whisper.html"; Name="FindControl HUD"; Kind="both"; Tier="complex";
     Blurb="A State loads a UI layout and updates controls only when FindControl succeeds." }
  @{ Id="quantum-cage"; File="16-quantum-cage.html"; Name="Tagged Boundaries"; Kind="both"; Tier="complex";
     Blurb="Tag walls as boundary and optionally soft-clamp against FindNodesWithTag results." }
  @{ Id="phantom-cargo"; File="17-phantom-cargo.html"; Name="LoadV3d Child"; Kind="both"; Tier="complex";
     Blurb="Parent LoadV3d PrimaryNode as a child; there is no SetVisual API." }
  @{ Id="latchbox"; File="18-latchbox.html"; Name="Round Phase Enum"; Kind="script"; Tier="complex";
     Blurb="A phase enum that locks to Won or Lost and stops scoring until restart." }
  @{ Id="timefold"; File="19-timefold.html"; Name="Round Restart"; Kind="both"; Tier="complex";
     Blurb="Reset pose, destroy runtime actors, and clear the spawn list for a new round." }
  @{ Id="eclipse-pass"; File="20-eclipse-pass.html"; Name="Three-Light Setup"; Kind="editor"; Tier="complex";
     Blurb="One directional key plus two tinted points for readable lighting without blowout." }
)

function KindBadge([string]$kind) {
  $label = switch ($kind) {
    "editor" { "Editor only" }
    "script" { "Script only" }
    default { "Editor + Script" }
  }
  return "<span class=`"gem-badge gem-badge-$kind`">$label</span>"
}

function TierBadge([string]$tier) {
  return "<span class=`"gem-tier gem-tier-$tier`">$tier</span>"
}

function Nav([string]$active) {
  $simple = ($Gems | Where-Object { $_.Tier -eq "simple" } | ForEach-Object {
    $c = if ($active -eq $_.Id) { ' class="active"' } else { '' }
    "  <a href=`"$($_.File)`" data-search=`"$($_.Name) $($_.Kind)`"$c>$($_.Name)</a>"
  }) -join "`n"
  $medium = ($Gems | Where-Object { $_.Tier -eq "medium" } | ForEach-Object {
    $c = if ($active -eq $_.Id) { ' class="active"' } else { '' }
    "  <a href=`"$($_.File)`" data-search=`"$($_.Name) $($_.Kind)`"$c>$($_.Name)</a>"
  }) -join "`n"
  $complex = ($Gems | Where-Object { $_.Tier -eq "complex" } | ForEach-Object {
    $c = if ($active -eq $_.Id) { ' class="active"' } else { '' }
    "  <a href=`"$($_.File)`" data-search=`"$($_.Name) $($_.Kind)`"$c>$($_.Name)</a>"
  }) -join "`n"
  $overviewClass = if ($active -eq "index") { ' class="active"' } else { '' }
@"
<nav class="nav-section">
  <h3>Start</h3>
  <a href="../index.html" data-search="home">Home</a>
  <a href="index.html" data-search="gems overview"$overviewClass>Gems overview</a>
</nav>
<nav class="nav-section">
  <h3>Simple</h3>
$simple
</nav>
<nav class="nav-section">
  <h3>Medium</h3>
$medium
</nav>
<nav class="nav-section">
  <h3>Complex</h3>
$complex
</nav>
<nav class="nav-section">
  <h3>Also</h3>
  <a href="../tutorials/index.html" data-search="tutorials">Tutorials</a>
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
      <input class="search" id="doc-search" type="search" placeholder="Filter gems..." autocomplete="off" />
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

function GemPage([hashtable]$g, [string]$body) {
  $idx = [array]::IndexOf(($Gems | ForEach-Object { $_.Id }), $g.Id)
  $nextHtml = if ($idx -ge 0 -and $idx -lt ($Gems.Count - 1)) {
    $n = $Gems[$idx + 1]
    "<p>Next: <a href=`"$($n.File)`">$($n.Name)</a>.</p>"
  } else {
    '<p>Back to <a href="index.html">gems overview</a>.</p>'
  }
  $badges = "$(KindBadge $g.Kind) $(TierBadge $g.Tier)"
@"
<h1>$($g.Name)</h1>
<p class="gem-meta">$badges</p>
<p class="lead">$($g.Blurb)</p>
$body
$nextHtml
"@
}

$B = '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">Gems</a>'
$pages = [ordered]@{}

# --- Index ---
$cards = ($Gems | ForEach-Object {
  $badge = KindBadge $_.Kind
  $tier = TierBadge $_.Tier
@"
  <a class="card gem-card" href="$($_.File)">
    <h3>$($_.Name)</h3>
    <p>$($_.Blurb)</p>
    <div class="meta">$badge $tier</div>
  </a>
"@
}) -join "`n"

$pages["index.html"] = Page "Virtual3D Gems" $B "index" @"
<h1>Virtual3D Gems</h1>
<p class="lead">Short standalone tips for the editor and C# scripts. Not a tutorial sequence.</p>
<p>Browse simple first, then medium, then complex. Filter the sidebar by name or kind.</p>
<div class="card-grid">
$cards
</div>
"@

# --- Gem bodies ---
$pages["01-ghost-ledger.html"] = Page "Scene Graph Search" "$B<span class='sep'>/</span><span>Scene Graph Search</span>" "ghost-ledger" (GemPage $Gems[0] @"
<h2>Do this</h2>
<ol>
  <li>Open Scene Graph in the 3D Scene Editor.</li>
  <li>Type part of a node name into the search field.</li>
  <li>Expand matches until the node is selected, then rename it to a clear role name.</li>
</ol>
"@)

$pages["02-soft-latch.html"] = Page "Pin Properties" "$B<span class='sep'>/</span><span>Pin Properties</span>" "soft-latch" (GemPage $Gems[1] @"
<h2>Do this</h2>
<ol>
  <li>Select the node whose Properties you need to edit.</li>
  <li>Enable the Properties pin so the inspector does not follow every new click.</li>
  <li>Click floor, lights, or gizmos freely; Properties stay locked to the pinned node.</li>
  <li>Unpin when you want selection to drive the inspector again.</li>
</ol>
"@)

$pages["03-chrome-mirage.html"] = Page "Fix Chrome Materials" "$B<span class='sep'>/</span><span>Fix Chrome Materials</span>" "chrome-mirage" (GemPage $Gems[2] @"
<h2>Do this</h2>
<ol>
  <li>Select a mesh that looks washed into the skybox or void.</li>
  <li>Open its MaterialPBR in Properties or Material Editor.</li>
  <li>Drop metallic toward ~0.05-0.15 and raise roughness toward ~0.45-0.8.</li>
  <li>Confirm albedo color still reads against the horizon.</li>
</ol>
<div class="callout"><strong>Note:</strong> High metallic mirrors the IBL, so default PBR can look like chrome even when that was not intended.</div>
"@)

$pages["04-whisper-axis.html"] = Page "Move Deadzone" "$B<span class='sep'>/</span><span>Move Deadzone</span>" "whisper-axis" (GemPage $Gems[3] @"
<h2>Script</h2>
<pre><code><span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
{
    <span class="kw">var</span> move = CurrentInput.Move;
    <span class="kw">var</span> direction = <span class="kw">new</span> <span class="ty">Vector3</span>(move.X, 0f, -move.Y);
    <span class="kw">if</span> (direction.LengthSquared &lt; 0.001f)
        <span class="kw">return</span>;

    <span class="fn">MoveAlong</span>(direction, Speed * dt, <span class="ty">TransformSpace</span>.World);
}</code></pre>
"@)

$pages["05-ember-tick.html"] = Page "Cooldown Timer" "$B<span class='sep'>/</span><span>Cooldown Timer</span>" "ember-tick" (GemPage $Gems[4] @"
<h2>Script</h2>
<pre><code><span class="kw">private float</span> _cooldown;

<span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
{
    _cooldown = MathF.<span class="fn">Max</span>(0f, _cooldown - dt);
    <span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Fire"</span>) &amp;&amp; _cooldown == 0f)
    {
        _cooldown = 0.65f;
    }
}</code></pre>
"@)

$pages["06-silk-ray.html"] = Page "Raycast Debug Line" "$B<span class='sep'>/</span><span>Raycast Debug Line</span>" "silk-ray" (GemPage $Gems[5] @"
<h2>Script</h2>
<pre><code><span class="kw">var</span> hit = <span class="fn">RayCastForward</span>(18f);
<span class="kw">var</span> end = hit.Hit ? hit.Position : WorldPosition + Forward * 18f;
DebugDraw.<span class="fn">Line</span>(WorldPosition, end);
<span class="kw">if</span> (hit.Hit)
    DebugDraw.<span class="fn">Sphere</span>(hit.Position, 0.1f);</code></pre>
<div class="callout"><strong>Note:</strong> Use <code class="inline">hit.Position</code> only when <code class="inline">hit.Hit</code> is true.</div>
"@)

$pages["07-hitchhiker-nodes.html"] = Page "Named Waypoints" "$B<span class='sep'>/</span><span>Named Waypoints</span>" "hitchhiker-nodes" (GemPage $Gems[6] @"
<h2>Editor</h2>
<ol>
  <li>Create empty nodes named <code class="inline">WayNorth</code>, <code class="inline">WayEast</code>, <code class="inline">WayWest</code>.</li>
  <li>Place them where pathing, cameras, or spawns should land.</li>
  <li>Leave them meshless; they are destinations, not props.</li>
</ol>
<h2>Script</h2>
<pre><code><span class="kw">var</span> waypoint = <span class="fn">FindChildByName</span>(<span class="st">"WayWest"</span>);
<span class="kw">if</span> (waypoint != <span class="kw">null</span>)
    <span class="fn">MoveToward</span>(waypoint.WorldPosition, Speed * dt);</code></pre>
"@)

$pages["08-gravity-gossip.html"] = Page "Grounded Jump" "$B<span class='sep'>/</span><span>Grounded Jump</span>" "gravity-gossip" (GemPage $Gems[7] @"
<h2>Script</h2>
<pre><code><span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Jump"</span>) &amp;&amp;
    <span class="fn">IsGrounded</span>(0.2f))
{
    <span class="fn">AddImpulse</span>(<span class="ty">Vector3</span>.UnitY * 6.5f,
        <span class="ty">TransformSpace</span>.World);
}</code></pre>
<div class="callout"><strong>Note:</strong> <code class="inline">IsActionPressed</code> is an edge; holding Jump does not keep applying impulse.</div>
"@)

$pages["09-pocket-watch.html"] = Page "InvokeAfter Once" "$B<span class='sep'>/</span><span>InvokeAfter Once</span>" "pocket-watch" (GemPage $Gems[8] @"
<h2>Script</h2>
<pre><code><span class="kw">void</span> <span class="fn">OnCollected</span>()
{
    <span class="fn">InvokeAfter</span>(1.0f, () =&gt;
    {
        CurrentScene.<span class="fn">Spawn</span>&lt;<span class="ty">Orb</span>&gt;(
            NextSpawnPoint(), <span class="st">"RuntimeOrb"</span>);
    });
}</code></pre>
<div class="callout"><strong>Note:</strong> Calling <code class="inline">InvokeAfter</code> every frame schedules many overlapping jobs. Call it once when the event happens.</div>
"@)

$pages["10-velvet-socket.html"] = Page "Muzzle Socket Child" "$B<span class='sep'>/</span><span>Muzzle Socket Child</span>" "velvet-socket" (GemPage $Gems[9] @"
<h2>Editor</h2>
<ol>
  <li>Under the player create a child Cube or empty named <code class="inline">Muzzle</code>.</li>
  <li>Place it on local -Z (or your forward) with a small offset.</li>
</ol>
<h2>Script</h2>
<pre><code><span class="kw">private</span> <span class="ty">GraphNode</span>? _muzzle;

<span class="kw">public override void</span> <span class="fn">OnInit</span>()
{
    _muzzle = <span class="fn">FindChildByName</span>(<span class="st">"Muzzle"</span>);
}

<span class="kw">void</span> <span class="fn">Fire</span>()
{
    <span class="kw">if</span> (_muzzle == <span class="kw">null</span>) <span class="kw">return</span>;
    CurrentScene.<span class="fn">PlayFX</span>(
        <span class="st">"fx/muzzle.particlefx.json"</span>,
        _muzzle.WorldPosition);
}</code></pre>
"@)

$pages["11-arc-reactor.html"] = Page "Point Light Tuning" "$B<span class='sep'>/</span><span>Point Light Tuning</span>" "arc-reactor" (GemPage $Gems[10] @"
<h2>Do this</h2>
<ol>
  <li>Add a Point light near the playable volume.</li>
  <li>Lower intensity first; widen range only until the floor and props read.</li>
  <li>Keep CastShadows off for small accent lights unless you budget for them.</li>
  <li>Compare two corners: one warm, one cool, both modest.</li>
</ol>
"@)

$pages["12-strobe-brand.html"] = Page "Runtime SetMaterial" "$B<span class='sep'>/</span><span>Runtime SetMaterial</span>" "strobe-brand" (GemPage $Gems[11] @"
<h2>Editor</h2>
<ol>
  <li>Author <code class="inline">materials/brand-hot.cs</code> and <code class="inline">materials/brand-cool.cs</code>.</li>
  <li>Confirm both appear under the project root in Content Browser.</li>
</ol>
<h2>Script</h2>
<pre><code><span class="kw">var</span> hot = ResourceManager.<span class="fn">LoadMaterial</span>(
    <span class="st">"materials/brand-hot.cs"</span>);
<span class="kw">if</span> (hot != <span class="kw">null</span>)
    <span class="fn">SetMaterial</span>(hot);</code></pre>
"@)

$pages["13-doppelganger-cam.html"] = Page "Follow Camera" "$B<span class='sep'>/</span><span>Follow Camera</span>" "doppelganger-cam" (GemPage $Gems[12] @"
<h2>Script</h2>
<pre><code><span class="kw">public class</span> <span class="ty">FollowCam</span> : <span class="ty">GameNode</span>
{
    [<span class="ty">ShowInEditor</span>] <span class="kw">public GameNode</span>? Target { <span class="kw">get</span>; <span class="kw">set</span>; }

    <span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
    {
        <span class="kw">if</span> (Target == <span class="kw">null</span>) <span class="kw">return</span>;
        <span class="fn">Follow</span>(Target, <span class="kw">new</span> <span class="ty">Vector3</span>(0f, 7f, 11f), 6.5f, dt);
        <span class="fn">SmoothLookAt</span>(Target.WorldPosition, 5.5f * dt);
    }
}</code></pre>
"@)

$pages["14-paper-trail.html"] = Page "DebugDraw Toggle" "$B<span class='sep'>/</span><span>DebugDraw Toggle</span>" "paper-trail" (GemPage $Gems[13] @"
<h2>Script</h2>
<pre><code><span class="kw">private bool</span> _debugDraw;

<span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
{
    <span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Interact"</span>))
        _debugDraw = !_debugDraw;

    <span class="kw">if</span> (!_debugDraw) <span class="kw">return</span>;

    <span class="kw">var</span> hit = <span class="fn">RayCastForward</span>(16f);
    <span class="kw">var</span> end = hit.Hit ? hit.Position : WorldPosition + Forward * 16f;
    DebugDraw.<span class="fn">Line</span>(WorldPosition, end);
    <span class="kw">if</span> (hit.Hit)
        DebugDraw.<span class="fn">Line</span>(hit.Position, hit.Position + hit.Normal);
}</code></pre>
"@)

$pages["15-stage-whisper.html"] = Page "FindControl HUD" "$B<span class='sep'>/</span><span>FindControl HUD</span>" "stage-whisper" (GemPage $Gems[14] @"
<h2>Editor</h2>
<ol>
  <li>In GUI Designer create <code class="inline">ui/stage.ui</code> with a TextLabel named exactly <code class="inline">Cue Label</code>.</li>
</ol>
<h2>Script</h2>
<pre><code><span class="kw">public class</span> <span class="ty">HudState</span> : <span class="ty">State</span>
{
    <span class="kw">private</span> <span class="ty">TextLabel</span>? _cue;

    <span class="kw">public override void</span> <span class="fn">InitState</span>()
    {
        <span class="kw">base</span>.<span class="fn">InitState</span>();
        <span class="kw">var</span> ui = ResourceManager.<span class="fn">LoadUI</span>(
            <span class="st">"ui/stage.ui"</span>, Window.ClientSize);
        UI.<span class="fn">AddCollection</span>(ui);
        _cue = ui.<span class="fn">FindControl</span>&lt;<span class="ty">TextLabel</span>&gt;(<span class="st">"Cue Label"</span>);
    }

    <span class="kw">public void</span> <span class="fn">SetCue</span>(<span class="kw">string</span> line)
    {
        <span class="kw">if</span> (_cue != <span class="kw">null</span>) _cue.Text = line;
    }
}</code></pre>
<div class="callout"><strong>Note:</strong> Renamed controls return null from FindControl. Check the result before writing text.</div>
"@)

$pages["16-quantum-cage.html"] = Page "Tagged Boundaries" "$B<span class='sep'>/</span><span>Tagged Boundaries</span>" "quantum-cage" (GemPage $Gems[15] @"
<h2>Editor</h2>
<ol>
  <li>Tag enclosing wall cubes <code class="inline">boundary</code>.</li>
  <li>Keep them static physics so the walls are solid.</li>
</ol>
<h2>Script</h2>
<pre><code><span class="kw">var</span> walls = CurrentScene.<span class="fn">FindNodesWithTag</span>(<span class="st">"boundary"</span>);
<span class="kw">float</span> radius = 9f;
<span class="kw">var</span> p = WorldPosition;
<span class="kw">var</span> flat = <span class="kw">new</span> <span class="ty">Vector3</span>(p.X, 0f, p.Z);
<span class="kw">if</span> (flat.LengthSquared &gt; radius * radius)
{
    flat = flat.Normalized() * radius;
    <span class="fn">SetWorldPosition</span>(<span class="kw">new</span> <span class="ty">Vector3</span>(flat.X, p.Y, flat.Z));
}</code></pre>
<p>Physics walls handle collisions. The soft clamp is a backup when impulse overshoot pushes past them.</p>
"@)

$pages["17-phantom-cargo.html"] = Page "LoadV3d Child" "$B<span class='sep'>/</span><span>LoadV3d Child</span>" "phantom-cargo" (GemPage $Gems[16] @"
<h2>Editor</h2>
<ol>
  <li>Place a project-relative <code class="inline">.v3d</code> under your assets tree.</li>
  <li>Confirm Content Browser lists it from the selected project root.</li>
</ol>
<h2>Script</h2>
<pre><code><span class="kw">var</span> model = ResourceManager.<span class="fn">LoadV3d</span>(
    <span class="st">"assets/tutorials/models/crystal.v3d"</span>);
<span class="kw">if</span> (model?.PrimaryNode != <span class="kw">null</span>)
    <span class="fn">AddChild</span>(model.PrimaryNode);</code></pre>
<div class="callout"><strong>Note:</strong> There is no SetVisual. Parent the PrimaryNode once. Paths stay package-relative.</div>
"@)

$pages["18-latchbox.html"] = Page "Round Phase Enum" "$B<span class='sep'>/</span><span>Round Phase Enum</span>" "latchbox" (GemPage $Gems[17] @"
<h2>Script</h2>
<pre><code><span class="kw">enum</span> <span class="ty">Phase</span> { Playing, Won, Lost }

<span class="kw">private</span> <span class="ty">Phase</span> _phase = <span class="ty">Phase</span>.Playing;

<span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
{
    <span class="kw">if</span> (_phase != <span class="ty">Phase</span>.Playing) <span class="kw">return</span>;
}

<span class="kw">void</span> <span class="fn">SetWon</span>() => _phase = <span class="ty">Phase</span>.Won;
<span class="kw">void</span> <span class="fn">SetLost</span>() => _phase = <span class="ty">Phase</span>.Lost;</code></pre>
"@)

$pages["19-timefold.html"] = Page "Round Restart" "$B<span class='sep'>/</span><span>Round Restart</span>" "timefold" (GemPage $Gems[18] @"
<h2>Editor</h2>
<ol>
  <li>Author spawn markers and a player start transform you are willing to restore.</li>
</ol>
<h2>Script</h2>
<pre><code><span class="kw">private</span> <span class="ty">Vector3</span> _spawn;
<span class="kw">private readonly</span> List&lt;<span class="ty">GraphNode</span>&gt; _runtime = <span class="kw">new</span>();

<span class="kw">public override void</span> <span class="fn">OnInit</span>()
{
    _spawn = LocalPosition;
}

<span class="kw">void</span> <span class="fn">RestartRound</span>()
{
    <span class="kw">foreach</span> (<span class="kw">var</span> n <span class="kw">in</span> _runtime)
        CurrentScene.<span class="fn">Destroy</span>(n);
    _runtime.Clear();
    LocalPosition = _spawn;
}</code></pre>
<div class="callout"><strong>Note:</strong> Destroy runtime-spawned nodes before they accumulate across rounds.</div>
"@)

$pages["20-eclipse-pass.html"] = Page "Three-Light Setup" "$B<span class='sep'>/</span><span>Three-Light Setup</span>" "eclipse-pass" (GemPage $Gems[19] @"
<h2>Do this</h2>
<ol>
  <li>Place one Directional light as the key; rotate until floor planes and walls cast readable silhouettes.</li>
  <li>Add a cool point near one corner and a warm point near the opposite side.</li>
  <li>Keep both ranges inside the playable volume; leave intensity modest.</li>
  <li>Play-test from the camera that will ship; fix hot spots before raising bloom.</li>
</ol>
"@)

foreach ($kv in $pages.GetEnumerator()) {
  $path = Join-Path $Out $kv.Key
  [System.IO.File]::WriteAllText($path, $kv.Value, $Utf8)
  Write-Host "wrote $($kv.Key)"
}
Write-Host "done $($pages.Count) gem pages"
