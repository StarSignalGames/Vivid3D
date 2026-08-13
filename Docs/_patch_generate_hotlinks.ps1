# Patches _generate.ps1 cheat-sheet bodies with ref/ hotlinks (idempotent-ish).
$ErrorActionPreference = "Stop"
$path = "C:\GameProjects\docs\_generate.ps1"
$t = [System.IO.File]::ReadAllText($path)
$reps = @(
  @('Extends <code class="inline">GraphNode</code> with play lifecycle, mesh helpers, and gameplay APIs. Namespace:',
    'Extends <a href="ref/graphnode.html"><code class="inline">GraphNode</code></a> with play lifecycle, mesh helpers, and gameplay APIs. Full members: <a href="ref/gamenode.html"><code class="inline">GameNode</code></a>. Namespace:'),
  @('<tr><td><code>OnInit()</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.OnInit"><code>OnInit()</code></a></td>'),
  @('<tr><td><code>Play()</code> / <code>Stop()</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.Play"><code>Play()</code></a> / <a href="ref/gamenode.html#GameNode.Stop"><code>Stop()</code></a></td>'),
  @('<tr><td><code>Update(float dt)</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.Update"><code>Update(float dt)</code></a></td>'),
  @('<tr><td><code>GetChild&lt;T&gt;()</code></td><td><code>FindChild&lt;T&gt;()</code></td></tr>',
    '<tr><td><a href="ref/gamenode.html#GameNode.GetChild"><code>GetChild&lt;T&gt;()</code></a></td><td><a href="ref/gamenode.html#GameNode.FindChild"><code>FindChild&lt;T&gt;()</code></a></td></tr>'),
  @('<tr><td><code>GetChildList&lt;T&gt;()</code></td><td><code>FindChildList&lt;T&gt;()</code></td></tr>',
    '<tr><td><a href="ref/gamenode.html#GameNode.GetChildList"><code>GetChildList&lt;T&gt;()</code></a></td><td><a href="ref/gamenode.html#GameNode.FindChildList"><code>FindChildList&lt;T&gt;()</code></a></td></tr>'),
  @('<tr><td><code>GetComponent&lt;T&gt;()</code></td><td><code>FindComponent&lt;T&gt;()</code></td></tr>',
    '<tr><td><a href="ref/gamenode.html#GameNode.GetComponent"><code>GetComponent&lt;T&gt;()</code></a></td><td><a href="ref/gamenode.html#GameNode.FindComponent"><code>FindComponent&lt;T&gt;()</code></a></td></tr>'),
  @('<tr><td>--</td><td><code>FindChildByName(name)</code></td></tr>',
    '<tr><td>--</td><td><a href="ref/gamenode.html#GameNode.FindChildByName"><code>FindChildByName(name)</code></a></td></tr>'),
  @('<tr><td>--</td><td><code>GetOrAddComponent&lt;T&gt;()</code></td></tr>',
    '<tr><td>--</td><td><a href="ref/gamenode.html#GameNode.GetOrAddComponent"><code>GetOrAddComponent&lt;T&gt;()</code></a></td></tr>'),
  @('<tr><td><code>SetStaticMesh(path)</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.SetStaticMesh"><code>SetStaticMesh(path)</code></a></td>'),
  @('<tr><td><code>SetSkeletalMesh(path)</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.SetSkeletalMesh"><code>SetSkeletalMesh(path)</code></a></td>'),
  @('<tr><td><code>SetBlendSpace(path)</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.SetBlendSpace"><code>SetBlendSpace(path)</code></a></td>'),
  @('On <code class="inline">GraphNode</code>:', 'On <a href="ref/graphnode.html"><code class="inline">GraphNode</code></a>:'),
  @('<code class="inline">TransformSpace.Local</code>: treat input as local, return world (or the reverse for World). Same semantics as <code class="inline">Move</code>.</p>',
    '<a href="ref/transformspace.html"><code class="inline">TransformSpace</code></a>.Local: treat input as local, return world (or the reverse for World). Same semantics as <a href="ref/graphnode.html#GraphNode.Move"><code class="inline">Move</code></a>.</p>'),
  @('<tr><td><code>TransformPosition</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.TransformPosition"><code>TransformPosition</code></a></td>'),
  @('<tr><td><code>TransformVector</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.TransformVector"><code>TransformVector</code></a></td>'),
  @('<tr><td><code>TransformNormal</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.TransformNormal"><code>TransformNormal</code></a></td>'),
  @('<tr><td><code>TransformDirection</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.TransformDirection"><code>TransformDirection</code></a></td>'),
  @('<tr><td><code>AlignToVector(dir, space)</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.AlignToVector"><code>AlignToVector(dir, space)</code></a></td>'),
  @('<tr><td><code>AlignToVector(dir, twistRef, space)</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.AlignToVector-2"><code>AlignToVector(dir, twistRef, space)</code></a></td>'),
  @('<tr><td><code>AlignToPoint(worldTarget)</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.AlignToPoint"><code>AlignToPoint(worldTarget)</code></a></td>'),
  @('<tr><td><code>FaceDirection</code> / <code>LookAt</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.FaceDirection"><code>FaceDirection</code></a> / <a href="ref/gamenode.html#GameNode.LookAt"><code>LookAt</code></a></td>'),
  @('<tr><td><code>AlignAxisToVector</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.AlignAxisToVector"><code>AlignAxisToVector</code></a></td>'),
  @('<tr><td><code>RotateAround(worldAxis, rad)</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.RotateAround"><code>RotateAround(worldAxis, rad)</code></a></td>'),
  @('<tr><td><code>SetWorldRotation</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.SetWorldRotation"><code>SetWorldRotation</code></a></td>'),
  @('Results are <code class="inline">RayCastHit</code>. GameNode casts ignore the owning subtree. Optional GPU picking: <code class="inline">CurrentScene.PreferGpuPicking()</code>.</p>',
    'Results are <a href="ref/raycasthit.html"><code class="inline">RayCastHit</code></a>. <a href="ref/gamenode.html"><code class="inline">GameNode</code></a> casts ignore the owning subtree. Optional GPU picking: <a href="ref/currentscene.html#CurrentScene.PreferGpuPicking"><code class="inline">CurrentScene.PreferGpuPicking()</code></a>.</p>'),
  @('<tr><td><code>Hit</code></td><td>True if something was hit.</td></tr>',
    '<tr><td><a href="ref/raycasthit.html#RayCastHit.Hit"><code>Hit</code></a></td><td>True if something was hit.</td></tr>'),
  @('<tr><td><code>MoveToward(worldTarget, maxDist)</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.MoveToward"><code>MoveToward(worldTarget, maxDist)</code></a></td>'),
  @('<tr><td><code>MoveAlong(dir, distance, space)</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.MoveAlong"><code>MoveAlong(dir, distance, space)</code></a></td>'),
  @('<tr><td><code>RotateToward</code> / <code>SmoothLookAt</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.RotateToward"><code>RotateToward</code></a> / <a href="ref/gamenode.html#GameNode.SmoothLookAt"><code>SmoothLookAt</code></a></td>'),
  @('<tr><td><code>Orbit(target, yaw, distance, height)</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.Orbit"><code>Orbit(target, yaw, distance, height)</code></a></td>'),
  @('<tr><td><code>Follow(target, localOffset, smoothing, dt)</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.Follow"><code>Follow(target, localOffset, smoothing, dt)</code></a></td>'),
  @('<tr><td><code>SetWorldPosition</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.SetWorldPosition"><code>SetWorldPosition</code></a></td>'),
  @('<tr><td><code>SnapToGround</code> / <code>IsGrounded</code></td>', '<tr><td><a href="ref/gamenode.html#GameNode.SnapToGround"><code>SnapToGround</code></a> / <a href="ref/gamenode.html#GameNode.IsGrounded"><code>IsGrounded</code></a></td>'),
  @('Movement helpers and rigid-body velocity / impulse APIs. Space overloads',
    'Movement helpers and rigid-body velocity / impulse APIs on <a href="ref/gamenode.html"><code class="inline">GameNode</code></a>. Physics setup: <a href="ref/physicstype.html"><code class="inline">PhysicsType</code></a>. Space overloads'),
  @('Static access to the bound <code class="inline">GameGraph</code> and active camera. Bind from the play host before gameplay code runs.</p>',
    'Static access to the bound <code class="inline">GameGraph</code> and active <a href="ref/cameracomponent.html"><code class="inline">CameraComponent</code></a>. Full members: <a href="ref/currentscene.html"><code class="inline">CurrentScene</code></a>. Bind from the play host before gameplay code runs.</p>'),
  @('Prefer <code class="inline">CurrentInput</code>; <code class="inline">CurrentScene</code> exposes mirrors for convenience.</p>',
    'Prefer <a href="ref/currentinput.html"><code class="inline">CurrentInput</code></a>; fuller surface is <a href="ref/gameinput.html"><code class="inline">GameInput</code></a>. <a href="ref/currentscene.html"><code class="inline">CurrentScene</code></a> exposes mirrors for convenience.</p>'),
  @('Assign the path, then call <code class="inline">Begin()</code> from script or use scene begin mode.</p>',
    'Full members: <a href="ref/particlefxnode.html"><code class="inline">ParticleFXNode</code></a>. Assign the path, then call <a href="ref/particlefxnode.html#ParticleFXNode.Begin"><code class="inline">Begin()</code></a> from script or use scene begin mode.</p>'),
  @('<tr><td><code>FxAssetPath</code></td>', '<tr><td><a href="ref/particlefxnode.html#ParticleFXNode.FxAssetPath"><code>FxAssetPath</code></a></td>'),
  @('<tr><td><code>Effects</code></td><td>Live effect instances.</td></tr>',
    '<tr><td><a href="ref/particlefxnode.html#ParticleFXNode.Effects"><code>Effects</code></a></td><td>Live effect instances (<a href="ref/particleeffectinstance.html"><code class="inline">ParticleEffectInstance</code></a>).</td></tr>'),
  @('<tr><td><code>Begin()</code> / <code>Stop()</code></td><td>Start or stop playback.</td></tr>',
    '<tr><td><a href="ref/particlefxnode.html#ParticleFXNode.Begin"><code>Begin()</code></a> / <a href="ref/particlefxnode.html#ParticleFXNode.Stop"><code>Stop()</code></a></td><td>Start or stop playback.</td></tr>'),
  @('Helpers in <code class="inline">Virtual3D.Core</code>.</p>',
    'Helpers in <code class="inline">Virtual3D.Core</code>. Full lists: <a href="ref/gamemaths.html"><code class="inline">GameMaths</code></a>, <a href="ref/gamerandom.html"><code class="inline">GameRandom</code></a>.</p>'),
  @('<code class="inline">SceneScheduler</code> for delayed work and tweens; <code class="inline">DebugDraw</code> for overlays. GameNode mirrors timers and cooldowns.</p>',
    '<a href="ref/scenescheduler.html"><code class="inline">SceneScheduler</code></a> for delayed work and tweens; <a href="ref/debugdraw.html"><code class="inline">DebugDraw</code></a> for overlays. <a href="ref/gamenode.html"><code class="inline">GameNode</code></a> mirrors timers and cooldowns.</p>')
)
$n = 0
foreach ($r in $reps) {
  if ($t.Contains($r[0])) {
    $idx = $t.IndexOf($r[0])
    $t = $t.Substring(0, $idx) + $r[1] + $t.Substring($idx + $r[0].Length)
    $n++
  } else {
    Write-Output ("MISS: " + $r[0].Substring(0, [Math]::Min(80, $r[0].Length)))
  }
}
$utf8 = New-Object System.Text.UTF8Encoding $true
[System.IO.File]::WriteAllText($path, $t, $utf8)
Write-Output "applied $n of $($reps.Count)"
