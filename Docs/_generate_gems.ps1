# Generates Virtual3D Gems under docs/gems (ASCII-only).
# Unique one-off techniques: editor / script / both, simple -> complex.
$ErrorActionPreference = "Stop"
$Root = "C:\GameProjects\docs"
$Out = Join-Path $Root "gems"
$Utf8 = New-Object System.Text.UTF8Encoding $true
New-Item -ItemType Directory -Force -Path $Out | Out-Null

# id, file, name, kind (editor|script|both), tier (simple|medium|complex), blurb
$Gems = @(
  @{ Id="ghost-ledger"; File="01-ghost-ledger.html"; Name="Ghost Ledger"; Kind="editor"; Tier="simple";
     Blurb="Find drifted nodes with Scene Graph search before they haunt the hierarchy forever." }
  @{ Id="soft-latch"; File="02-soft-latch.html"; Name="Soft Latch"; Kind="editor"; Tier="simple";
     Blurb="Pin Properties so the inspector stays locked while you click around the stage." }
  @{ Id="chrome-mirage"; File="03-chrome-mirage.html"; Name="Chrome Mirage"; Kind="editor"; Tier="simple";
     Blurb="Pull metallic down so meshes stop dissolving into the sky IBL." }
  @{ Id="whisper-axis"; File="04-whisper-axis.html"; Name="Whisper Axis"; Kind="script"; Tier="simple";
     Blurb="Deadzone the Move stick so micro-noise cannot jitter your actor every frame." }
  @{ Id="ember-tick"; File="05-ember-tick.html"; Name="Ember Tick"; Kind="script"; Tier="simple";
     Blurb="A one-float cooldown that cools with dt and never goes negative." }
  @{ Id="silk-ray"; File="06-silk-ray.html"; Name="Silk Ray"; Kind="script"; Tier="simple";
     Blurb="RayCastForward with an explicit Miss endpoint so empty space still draws a line." }
  @{ Id="hitchhiker-nodes"; File="07-hitchhiker-nodes.html"; Name="Hitchhiker Nodes"; Kind="both"; Tier="simple";
     Blurb="Empty waypoint nodes as authored destinations FindChildByName can hitch onto." }
  @{ Id="gravity-gossip"; File="08-gravity-gossip.html"; Name="Gravity Gossip"; Kind="script"; Tier="medium";
     Blurb="Jump only on a pressed edge while IsGrounded whispers that the floor is real." }
  @{ Id="pocket-watch"; File="09-pocket-watch.html"; Name="Pocket Watch"; Kind="script"; Tier="medium";
     Blurb="Schedule InvokeAfter once at the event boundary, never every Update tick." }
  @{ Id="velvet-socket"; File="10-velvet-socket.html"; Name="Velvet Socket"; Kind="both"; Tier="medium";
     Blurb="A child empty as a muzzle socket, cached once with GetChild in OnInit." }
  @{ Id="arc-reactor"; File="11-arc-reactor.html"; Name="Arc Reactor"; Kind="editor"; Tier="medium";
     Blurb="Tune point light range and intensity so the room glows without white wash." }
  @{ Id="strobe-brand"; File="12-strobe-brand.html"; Name="Strobe Brand"; Kind="both"; Tier="medium";
     Blurb="Swap a LoadMaterial brand onto a mesh at runtime with SetMaterial." }
  @{ Id="doppelganger-cam"; File="13-doppelganger-cam.html"; Name="Doppelganger Cam"; Kind="script"; Tier="medium";
     Blurb="A camera actor that Follows its twin and SmoothLookAts the subject." }
  @{ Id="paper-trail"; File="14-paper-trail.html"; Name="Paper Trail"; Kind="script"; Tier="medium";
     Blurb="Toggle DebugDraw rays, spheres, and normals behind a Debug action." }
  @{ Id="stage-whisper"; File="15-stage-whisper.html"; Name="Stage Whisper"; Kind="both"; Tier="complex";
     Blurb="State loads a UI layout and only whispers to controls FindControl actually finds." }
  @{ Id="quantum-cage"; File="16-quantum-cage.html"; Name="Quantum Cage"; Kind="both"; Tier="complex";
     Blurb="Boundary-tagged walls plus a soft clamp against FindNodesWithTag results." }
  @{ Id="phantom-cargo"; File="17-phantom-cargo.html"; Name="Phantom Cargo"; Kind="both"; Tier="complex";
     Blurb="LoadV3d PrimaryNode parenting: cargo appears without inventing SetVisual." }
  @{ Id="latchbox"; File="18-latchbox.html"; Name="Latchbox"; Kind="script"; Tier="complex";
     Blurb="A phase enum that latches Won or Lost and freezes scoring until restart." }
  @{ Id="timefold"; File="19-timefold.html"; Name="Timefold"; Kind="both"; Tier="complex";
     Blurb="Round restart: ResetPose, Destroy runtime actors, spawn a fresh beat." }
  @{ Id="eclipse-pass"; File="20-eclipse-pass.html"; Name="Eclipse Pass"; Kind="editor"; Tier="complex";
     Blurb="Key directional light plus two tinted points for mood without bloom blowout." }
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
    "<p>Next gem: <a href=`"$($n.File)`">$($n.Name)</a>.</p>"
  } else {
    '<p>Next: return to the <a href="index.html">Gems overview</a> and pick another spark.</p>'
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
<p class="lead">A vault of one-off techniques. Each gem stands alone: editor craft, script craft, or both. They are not a tutorial trail and not aimed at a single game.</p>
<p>Browse simple sparks first, then medium tricks, then complex latches. Filter the sidebar by name or kind.</p>
<div class="card-grid">
$cards
</div>
"@

# --- Gem bodies ---
$pages["01-ghost-ledger.html"] = Page "Ghost Ledger" "$B<span class='sep'>/</span><span>Ghost Ledger</span>" "ghost-ledger" (GemPage $Gems[0] @"
<h2>Do this</h2>
<ol>
  <li>Open Scene Graph in the 3D Scene Editor.</li>
  <li>Type part of a drifted node name into the search field.</li>
  <li>Expand matches until the ghost is selected, then rename it to a lasting role name.</li>
</ol>
<div class="callout"><strong>Why it shines:</strong> Search filters the ledger without scrolling a ruined hierarchy. Empty or duplicate temporary names stop being invisible.</div>
"@)

$pages["02-soft-latch.html"] = Page "Soft Latch" "$B<span class='sep'>/</span><span>Soft Latch</span>" "soft-latch" (GemPage $Gems[1] @"
<h2>Do this</h2>
<ol>
  <li>Select the node whose Properties you need to edit carefully.</li>
  <li>Enable the Properties pin / latch so the inspector will not follow every new click.</li>
  <li>Click floor, lights, or gizmos freely; Properties stay locked to the latched node.</li>
  <li>Unpin when you want selection to drive the inspector again.</li>
</ol>
<div class="callout"><strong>Why it shines:</strong> Multi-step transform and material edits stop dying every time you frame the camera or pick another prop.</div>
"@)

$pages["03-chrome-mirage.html"] = Page "Chrome Mirage" "$B<span class='sep'>/</span><span>Chrome Mirage</span>" "chrome-mirage" (GemPage $Gems[2] @"
<h2>Do this</h2>
<ol>
  <li>Select a mesh that looks washed into the skybox or void.</li>
  <li>Open its MaterialPBR in Properties or Material Editor.</li>
  <li>Drop metallic toward ~0.05-0.15 and raise roughness toward ~0.45-0.8.</li>
  <li>Confirm albedo color still reads against the horizon.</li>
</ol>
<div class="callout"><strong>Why it shines:</strong> Default PBR can ship near-chrome. High metallic mirrors the IBL and the mesh looks like an empty scrap.</div>
"@)

$pages["04-whisper-axis.html"] = Page "Whisper Axis" "$B<span class='sep'>/</span><span>Whisper Axis</span>" "whisper-axis" (GemPage $Gems[3] @"
<h2>Script</h2>
<pre><code><span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
{
    <span class="kw">var</span> move = CurrentInput.Move;
    <span class="kw">var</span> direction = <span class="kw">new</span> <span class="ty">Vector3</span>(move.X, 0f, -move.Y);
    <span class="kw">if</span> (direction.LengthSquared &lt; 0.001f)
        <span class="kw">return</span>;

    <span class="fn">MoveAlong</span>(direction, Speed * dt, <span class="ty">TransformSpace</span>.World);
}</code></pre>
<div class="callout"><strong>Why it shines:</strong> Tiny stick noise never becomes perpetual motion. Facing and SmoothLookAt stay quiet until the player means to move.</div>
"@)

$pages["05-ember-tick.html"] = Page "Ember Tick" "$B<span class='sep'>/</span><span>Ember Tick</span>" "ember-tick" (GemPage $Gems[4] @"
<h2>Script</h2>
<pre><code><span class="kw">private float</span> _ember;

<span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
{
    _ember = MathF.<span class="fn">Max</span>(0f, _ember - dt);
    <span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Fire"</span>) &amp;&amp; _ember == 0f)
    {
        <span class="comment">// spark once</span>
        _ember = 0.65f;
    }
}</code></pre>
<div class="callout"><strong>Why it shines:</strong> One float is a timer, a gate, and a UI readout candidate. Clamp at zero so overshoot never stores phantom time.</div>
"@)

$pages["06-silk-ray.html"] = Page "Silk Ray" "$B<span class='sep'>/</span><span>Silk Ray</span>" "silk-ray" (GemPage $Gems[5] @"
<h2>Script</h2>
<pre><code><span class="kw">var</span> hit = <span class="fn">RayCastForward</span>(18f);
<span class="kw">var</span> end = hit.Hit ? hit.Position : WorldPosition + Forward * 18f;
DebugDraw.<span class="fn">Line</span>(WorldPosition, end);
<span class="kw">if</span> (hit.Hit)
    DebugDraw.<span class="fn">Sphere</span>(hit.Position, 0.1f);</code></pre>
<div class="callout"><strong>Why it shines:</strong> Miss space still has a silk endpoint. Never treat Position as gospel unless Hit is true.</div>
"@)

$pages["07-hitchhiker-nodes.html"] = Page "Hitchhiker Nodes" "$B<span class='sep'>/</span><span>Hitchhiker Nodes</span>" "hitchhiker-nodes" (GemPage $Gems[6] @"
<h2>Editor</h2>
<ol>
  <li>Create empty nodes named <code class="inline">WayNorth</code>, <code class="inline">WayEast</code>, <code class="inline">WayVault</code>.</li>
  <li>Place them where pathing, cameras, or spawns should land.</li>
  <li>Leave them meshless; they are destinations, not props.</li>
</ol>
<h2>Script</h2>
<pre><code><span class="kw">var</span> vault = <span class="fn">FindChildByName</span>(<span class="st">"WayVault"</span>);
<span class="kw">if</span> (vault != <span class="kw">null</span>)
    <span class="fn">MoveToward</span>(vault.WorldPosition, Speed * dt);</code></pre>
<div class="callout"><strong>Why it shines:</strong> Designers move hitching posts without recompiling. Code stays name-stable.</div>
"@)

$pages["08-gravity-gossip.html"] = Page "Gravity Gossip" "$B<span class='sep'>/</span><span>Gravity Gossip</span>" "gravity-gossip" (GemPage $Gems[7] @"
<h2>Script</h2>
<pre><code><span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Jump"</span>) &amp;&amp;
    <span class="fn">IsGrounded</span>(0.2f))
{
    <span class="fn">AddImpulse</span>(<span class="ty">Vector3</span>.UnitY * 6.5f,
        <span class="ty">TransformSpace</span>.World);
}</code></pre>
<div class="callout"><strong>Why it shines:</strong> Pressed is an edge; IsGrounded is gossip from a short down-probe. Held frames cannot rocket-jump forever.</div>
"@)

$pages["09-pocket-watch.html"] = Page "Pocket Watch" "$B<span class='sep'>/</span><span>Pocket Watch</span>" "pocket-watch" (GemPage $Gems[8] @"
<h2>Script</h2>
<pre><code><span class="kw">void</span> <span class="fn">OnCollected</span>()
{
    <span class="fn">InvokeAfter</span>(1.0f, () =&gt;
    {
        CurrentScene.<span class="fn">Spawn</span>&lt;<span class="ty">Orb</span>&gt;(
            NextSpawnPoint(), <span class="st">"RuntimeOrb"</span>);
    });
}</code></pre>
<div class="callout"><strong>Why it shines:</strong> Calling InvokeAfter every frame fills the pocket watch with hundreds of future jobs. Schedule at the edge of the event.</div>
"@)

$pages["10-velvet-socket.html"] = Page "Velvet Socket" "$B<span class='sep'>/</span><span>Velvet Socket</span>" "velvet-socket" (GemPage $Gems[9] @"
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
<div class="callout"><strong>Why it shines:</strong> Art adjusts the velvet socket; Fire stays world-correct without hard-coded offsets.</div>
"@)

$pages["11-arc-reactor.html"] = Page "Arc Reactor" "$B<span class='sep'>/</span><span>Arc Reactor</span>" "arc-reactor" (GemPage $Gems[10] @"
<h2>Do this</h2>
<ol>
  <li>Add a Point light near the playable volume.</li>
  <li>Lower intensity first; widen range only until the floor and props read.</li>
  <li>Keep CastShadows off for tiny accent reactors unless you budget for them.</li>
  <li>Compare two corners: one warm, one cool, both modest.</li>
</ol>
<div class="callout"><strong>Why it shines:</strong> Intensity and range are not substitutes. Overpowered arc reactors bleach the scene before narrative mood arrives.</div>
"@)

$pages["12-strobe-brand.html"] = Page "Strobe Brand" "$B<span class='sep'>/</span><span>Strobe Brand</span>" "strobe-brand" (GemPage $Gems[11] @"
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
<div class="callout"><strong>Why it shines:</strong> Status, faction, and damage brands become data. SetMaterial keeps the mesh node; only the voice changes.</div>
"@)

$pages["13-doppelganger-cam.html"] = Page "Doppelganger Cam" "$B<span class='sep'>/</span><span>Doppelganger Cam</span>" "doppelganger-cam" (GemPage $Gems[12] @"
<h2>Script</h2>
<pre><code><span class="kw">public class</span> <span class="ty">DoppelgangerCam</span> : <span class="ty">GameNode</span>
{
    [<span class="ty">ShowInEditor</span>] <span class="kw">public GameNode</span>? Twin { <span class="kw">get</span>; <span class="kw">set</span>; }

    <span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
    {
        <span class="kw">if</span> (Twin == <span class="kw">null</span>) <span class="kw">return</span>;
        <span class="fn">Follow</span>(Twin, <span class="kw">new</span> <span class="ty">Vector3</span>(0f, 7f, 11f), 6.5f, dt);
        <span class="fn">SmoothLookAt</span>(Twin.WorldPosition, 5.5f * dt);
    }
}</code></pre>
<div class="callout"><strong>Why it shines:</strong> The camera is a second self that trails. Offset and smoothing are designer knobs, not buried math.</div>
"@)

$pages["14-paper-trail.html"] = Page "Paper Trail" "$B<span class='sep'>/</span><span>Paper Trail</span>" "paper-trail" (GemPage $Gems[13] @"
<h2>Script</h2>
<pre><code><span class="kw">private bool</span> _trail;

<span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
{
    <span class="kw">if</span> (CurrentInput.<span class="fn">IsActionPressed</span>(<span class="st">"Interact"</span>))
        _trail = !_trail;

    <span class="kw">if</span> (!_trail) <span class="kw">return</span>;

    <span class="kw">var</span> hit = <span class="fn">RayCastForward</span>(16f);
    <span class="kw">var</span> end = hit.Hit ? hit.Position : WorldPosition + Forward * 16f;
    DebugDraw.<span class="fn">Line</span>(WorldPosition, end);
    <span class="kw">if</span> (hit.Hit)
        DebugDraw.<span class="fn">Line</span>(hit.Position, hit.Position + hit.Normal);
}</code></pre>
<div class="callout"><strong>Why it shines:</strong> The trail is evidence you can fold away. Production play stays clean; debug space stays honest.</div>
"@)

$pages["15-stage-whisper.html"] = Page "Stage Whisper" "$B<span class='sep'>/</span><span>Stage Whisper</span>" "stage-whisper" (GemPage $Gems[14] @"
<h2>Editor</h2>
<ol>
  <li>In GUI Designer create <code class="inline">ui/stage.ui</code> with a TextLabel named exactly <code class="inline">Cue Label</code>.</li>
</ol>
<h2>Script</h2>
<pre><code><span class="kw">public class</span> <span class="ty">StageState</span> : <span class="ty">State</span>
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

    <span class="kw">public void</span> <span class="fn">Whisper</span>(<span class="kw">string</span> line)
    {
        <span class="kw">if</span> (_cue != <span class="kw">null</span>) _cue.Text = line;
    }
}</code></pre>
<div class="callout"><strong>Why it shines:</strong> Renamed controls return null. Whisper only when the cue exists; never assume the layout forever.</div>
"@)

$pages["16-quantum-cage.html"] = Page "Quantum Cage" "$B<span class='sep'>/</span><span>Quantum Cage</span>" "quantum-cage" (GemPage $Gems[15] @"
<h2>Editor</h2>
<ol>
  <li>Tag enclosing wall cubes <code class="inline">boundary</code>.</li>
  <li>Keep them static physics so the cage is solid.</li>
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
<p>Physics walls do the hard job. Soft clamp is a second quantum fence when impulse overshoot leaks.</p>
<div class="callout"><strong>Why it shines:</strong> Designers resize the cage by moving tagged walls; code can still soft-clamp for extreme speeds.</div>
"@)

$pages["17-phantom-cargo.html"] = Page "Phantom Cargo" "$B<span class='sep'>/</span><span>Phantom Cargo</span>" "phantom-cargo" (GemPage $Gems[16] @"
<h2>Editor</h2>
<ol>
  <li>Place a project-relative <code class="inline">.v3d</code> under your assets tree.</li>
  <li>Confirm Content Browser lists it from the selected project root.</li>
</ol>
<h2>Script</h2>
<pre><code><span class="kw">var</span> cargo = ResourceManager.<span class="fn">LoadV3d</span>(
    <span class="st">"assets/tutorials/models/crystal.v3d"</span>);
<span class="kw">if</span> (cargo?.PrimaryNode != <span class="kw">null</span>)
    <span class="fn">AddChild</span>(cargo.PrimaryNode);</code></pre>
<div class="callout"><strong>Why it shines:</strong> There is no SetVisual. Cargo is a child GraphNode you parent once. Paths stay package-relative.</div>
"@)

$pages["18-latchbox.html"] = Page "Latchbox" "$B<span class='sep'>/</span><span>Latchbox</span>" "latchbox" (GemPage $Gems[17] @"
<h2>Script</h2>
<pre><code><span class="kw">enum</span> <span class="ty">Latch</span> { Open, Won, Lost }

<span class="kw">private</span> <span class="ty">Latch</span> _latch = <span class="ty">Latch</span>.Open;

<span class="kw">public override void</span> <span class="fn">Update</span>(<span class="kw">float</span> dt)
{
    <span class="kw">if</span> (_latch != <span class="ty">Latch</span>.Open) <span class="kw">return</span>;
    <span class="comment">// score, damage, timers only while Open</span>
}

<span class="kw">void</span> <span class="fn">SealWon</span>() => _latch = <span class="ty">Latch</span>.Won;
<span class="kw">void</span> <span class="fn">SealLost</span>() => _latch = <span class="ty">Latch</span>.Lost;</code></pre>
<div class="callout"><strong>Why it shines:</strong> One latch stops double scoring, late deaths, and Restart stacking without a thick state machine.</div>
"@)

$pages["19-timefold.html"] = Page "Timefold" "$B<span class='sep'>/</span><span>Timefold</span>" "timefold" (GemPage $Gems[18] @"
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

<span class="kw">void</span> <span class="fn">TimefoldRound</span>()
{
    <span class="kw">foreach</span> (<span class="kw">var</span> n <span class="kw">in</span> _runtime)
        CurrentScene.<span class="fn">Destroy</span>(n);
    _runtime.Clear();
    LocalPosition = _spawn;
    <span class="comment">// re-open Latch, reset score, spawn the first beat</span>
}</code></pre>
<div class="callout"><strong>Why it shines:</strong> Restart is a fold, not another State. Destroy runtime ghosts before they stack between rounds.</div>
"@)

$pages["20-eclipse-pass.html"] = Page "Eclipse Pass" "$B<span class='sep'>/</span><span>Eclipse Pass</span>" "eclipse-pass" (GemPage $Gems[19] @"
<h2>Do this</h2>
<ol>
  <li>Place one Directional light as the key sun; rotate until floor planes and walls cast readable silhouettes.</li>
  <li>Add a cool point near one corner and a warm point near the opposite side.</li>
  <li>Keep both ranges inside the playable volume; leave intensity modest.</li>
  <li>Play-test from the camera that will ship; fix hot spots before raising bloom.</li>
</ol>
<div class="callout"><strong>Why it shines:</strong> Mood lights are a pass, not a single nuclear light. Eclipse the bleach first, then paint temperature.</div>
"@)

foreach ($kv in $pages.GetEnumerator()) {
  $path = Join-Path $Out $kv.Key
  [System.IO.File]::WriteAllText($path, $kv.Value, $Utf8)
  Write-Host "wrote $($kv.Key)"
}
Write-Host "done $($pages.Count) gem pages"
