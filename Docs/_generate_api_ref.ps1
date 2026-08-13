# Generates api/ref/*.html from _api_ref_data.ps1
# ASCII-only content (avoid smart dashes / arrows).
$ErrorActionPreference = "Stop"
$Root = "C:\GameProjects\docs"
$Utf8 = New-Object System.Text.UTF8Encoding $true
. "$Root\_api_ref_data.ps1"

function HtmlEnc([string]$s) {
  if ($null -eq $s) { return "" }
  ($s -replace '&','&amp;' -replace '<','&lt;' -replace '>','&gt;' -replace '"','&quot;')
}

function StripPublic([string]$sig) {
  if ($null -eq $sig) { return "" }
  $s = $sig.Trim()
  $s = $s -replace '^public\s+',''
  $s = $s -replace '^protected\s+',''
  $s = $s -replace '^static\s+','static '
  $s = $s -replace '^abstract\s+','abstract '
  return $s
}

function NavApiRef([string]$active) {
  $refLinks = foreach ($t in $ApiTypes) {
    if ($t.TypeName -eq 'GameNode') {
      $cls = if ($active -eq 'gamenode') { ' class="active"' } else { '' }
      "  <a href=`"../gamenode.html`" data-search=`"GameNode`"$cls>GameNode</a>"
    } else {
      $cls = if ($active -eq $t.Id) { ' class="active"' } else { '' }
      "  <a href=`"$($t.Id).html`" data-search=`"$($t.TypeName)`"$cls>$($t.TypeName)</a>"
    }
  }
@"
<nav class="nav-section">
  <h3>Guides</h3>
  <a href="../../index.html" data-search="home">Home</a>
  <a href="../index.html" data-search="api overview">API overview</a>
  <a href="../gamenode.html" data-search="gamenode">GameNode</a>
  <a href="../transforms.html" data-search="transforms">Transforms</a>
  <a href="../raycasting.html" data-search="raycasting">Raycasting</a>
  <a href="../physics-motion.html" data-search="physics">Physics</a>
  <a href="../current-scene.html" data-search="currentscene">CurrentScene</a>
  <a href="../input.html" data-search="input">Input</a>
  <a href="../particle-fx.html" data-search="particle">Particle FX</a>
  <a href="../math-random.html" data-search="math">Math</a>
  <a href="../timing-debug.html" data-search="timing">Timing</a>
</nav>
<nav class="nav-section">
  <h3>Reference</h3>
  <a href="index.html" data-search="member reference"$(if($active -eq 'index'){' class="active"'})>All types</a>
$($refLinks -join "`n")
</nav>
<nav class="nav-section">
  <h3>Also</h3>
  <a href="../../tutorials/index.html" data-search="tutorials">Tutorials</a>
  <a href="../../gems/index.html" data-search="gems">Gems</a>
  <a href="../../guide/index.html" data-search="general guide">General Guide</a>
  <a href="../../editor/index.html" data-search="editor">Editor tools</a>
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

function MemberAnchorId([string]$typeName, [string]$name, [hashtable]$seen) {
  $base = "$typeName.$name"
  if (-not $seen.ContainsKey($base)) {
    $seen[$base] = 1
    return $base
  }
  $seen[$base] = [int]$seen[$base] + 1
  return "$base-$($seen[$base])"
}

function RenderParams($params) {
  if (-not $params -or $params.Count -eq 0) { return "" }
  $rows = foreach ($p in $params) {
    $def = if ($null -eq $p.Default -or $p.Default -eq '') { '--' } else { [System.Net.WebUtility]::HtmlEncode([string]$p.Default) }
    "  <tr><td><code>$([System.Net.WebUtility]::HtmlEncode([string]$p.Name))</code></td><td><code>$([System.Net.WebUtility]::HtmlEncode([string]$p.Type))</code></td><td><code>$def</code></td><td>$([System.Net.WebUtility]::HtmlEncode([string]$p.Desc))</td></tr>"
  }
@"
<table class="api-table param-table">
  <tr><th>Parameter</th><th>Type</th><th>Default</th><th>Description</th></tr>
$($rows -join "`n")
</table>
"@
}

function FindApiType([string]$typeName) {
  foreach ($x in $ApiTypes) {
    if ($x.TypeName -eq $typeName) { return $x }
  }
  return $null
}

function MemberCategory([string]$declaredOn, [string]$name, [string]$kind) {
  if ($kind -eq 'enum') { return 'Enums' }
  $map = @{
    'OnInit'='Lifecycle'; 'Play'='Lifecycle'; 'Stop'='Lifecycle'; 'Update'='Lifecycle'
    'OnUpdate'='Lifecycle'; 'OnStop'='Lifecycle'; 'OnDestroy'='Lifecycle'
    'SaveState'='Lifecycle'; 'RestoreState'='Lifecycle'; 'SaveConfig'='Lifecycle'; 'IsPlaying'='Lifecycle'
    'GetChild'='Hierarchy and lookup'; 'GetChildList'='Hierarchy and lookup'
    'FindChild'='Hierarchy and lookup'; 'FindChildList'='Hierarchy and lookup'; 'FindChildByName'='Hierarchy and lookup'
    'GetComponent'='Hierarchy and lookup'; 'GetComponentList'='Hierarchy and lookup'; 'FindComponent'='Hierarchy and lookup'
    'GetOrAddComponent'='Hierarchy and lookup'; 'AddComponent'='Hierarchy and lookup'; 'GetComponents'='Hierarchy and lookup'
    'RemoveComponent'='Hierarchy and lookup'; 'Components'='Hierarchy and lookup'
    'AttachTo'='Hierarchy and lookup'; 'Detach'='Hierarchy and lookup'
    'AddChild'='Hierarchy and lookup'; 'RemoveChild'='Hierarchy and lookup'; 'ClearChildren'='Hierarchy and lookup'
    'AttachChildPreserveWorld'='Hierarchy and lookup'; 'Parent'='Hierarchy and lookup'; 'Children'='Hierarchy and lookup'
    'LocalPosition'='Transforms'; 'LocalRotation'='Transforms'; 'LocalScale'='Transforms'; 'EulerRotation'='Transforms'
    'WorldPosition'='Transforms'; 'WorldRotation'='Transforms'; 'WorldScale'='Transforms'; 'WorldDirection'='Transforms'
    'LocalMatrix'='Transforms'; 'WorldMatrix'='Transforms'; 'PrevWorldMatrix'='Transforms'
    'Position'='Transforms'; 'Rotation'='Transforms'; 'Direction'='Transforms'; 'Scale'='Transforms'; 'Z'='Transforms'
    'Forward'='Transforms'; 'Right'='Transforms'; 'Up'='Transforms'; 'HasMoved'='Transforms'
    'Move'='Transforms'; 'SetWorldPosition'='Transforms'; 'SetWorldRotation'='Transforms'
    'SetLocalRotationFromAnimation'='Transforms'; 'UpdateWorldTransform'='Transforms'; 'ClearMovedFlag'='Transforms'
    'TransformPosition'='Transforms'; 'TransformVector'='Transforms'; 'TransformNormal'='Transforms'; 'TransformDirection'='Transforms'
    'InverseTransformPosition'='Transforms'; 'InverseTransformVector'='Transforms'; 'InverseTransformNormal'='Transforms'; 'InverseTransformDirection'='Transforms'
    'GetRelativePosition'='Transforms'; 'GetDirectionTo'='Transforms'; 'GetDistanceTo'='Transforms'; 'GetDistanceSquaredTo'='Transforms'
    'AlignToVector'='Orientation'; 'AlignToPoint'='Orientation'; 'FaceDirection'='Orientation'; 'LookAt'='Orientation'
    'AlignAxisToVector'='Orientation'; 'RotateAround'='Orientation'; 'RotateToward'='Orientation'; 'SmoothLookAt'='Orientation'; 'Orbit'='Orientation'
    'RayCast'='Raycasting'; 'RayCastTo'='Raycasting'; 'RayCastUp'='Raycasting'; 'RayCastForward'='Raycasting'
    'RayCastWorldUp'='Raycasting'; 'RayCastDown'='Raycasting'; 'SnapToGround'='Raycasting'; 'IsGrounded'='Raycasting'
    'PhysicsType'='Physics'; 'PhysicsEnabled'='Physics'; 'PhysicsBodyID'='Physics'; 'PhysicsBody'='Physics'
    'IsStatic'='Physics'; 'CollisionLayer'='Physics'; 'LinearVelocity'='Physics'; 'AngularVelocity'='Physics'
    'AddImpulse'='Physics'; 'AddForce'='Physics'; 'AddTorque'='Physics'; 'AddAngularImpulse'='Physics'; 'OnCollisionEntered'='Physics'
    'SetStaticMesh'='Mesh and rendering'; 'SetSkeletalMesh'='Mesh and rendering'; 'SetBlendSpace'='Mesh and rendering'
    'SkeletalMeshPath'='Mesh and rendering'; 'StaticMeshPath'='Mesh and rendering'
    'BlendSpacePath'='Mesh and rendering'; 'BlendSpaceCoord'='Mesh and rendering'; 'BlendSpaceCoordCurrent'='Mesh and rendering'
    'PlayAnimation'='Mesh and rendering'; 'SetMaterial'='Mesh and rendering'; 'RenderKind'='Mesh and rendering'
    'IsVisible'='Mesh and rendering'; 'Render'='Mesh and rendering'; 'UpdateEnabled'='Lifecycle'
    'AddTag'='Identity and tags'; 'RemoveTag'='Identity and tags'; 'HasTag'='Identity and tags'; 'ClearTags'='Identity and tags'
    'GameplayTags'='Identity and tags'; 'Name'='Identity and tags'; 'Category'='Identity and tags'; 'Tag'='Identity and tags'; 'IsActive'='Identity and tags'
    'MoveToward'='Motion helpers'; 'MoveAlong'='Motion helpers'; 'Follow'='Motion helpers'
    'InvokeAfter'='Timing'; 'TweenTo'='Timing'; 'TryUseCooldown'='Timing'; 'IsOnCooldown'='Timing'
  }
  if ($map.ContainsKey($name)) { return $map[$name] }
  if ($declaredOn -eq 'GraphNode') { return 'GraphNode (other)' }
  if ($declaredOn -eq 'GameObject') { return 'GameObject (other)' }
  return 'Other'
}

function CollectFlattenedMembers($t) {
  $items = New-Object System.Collections.Generic.List[object]
  $chain = @()
  if ($t.TypeName -eq 'GameNode') { $chain = @('GameNode','GraphNode','GameObject') }
  elseif ($t.TypeName -eq 'GraphNode') { $chain = @('GraphNode','GameObject') }
  else { $chain = @($t.TypeName) }

  $seenNames = @{}
  foreach ($typeName in $chain) {
    $src = FindApiType $typeName
    if (-not $src) { continue }
    foreach ($m in $src.Members) {
      if ($seenNames.ContainsKey($m.Name)) { continue }
      if ($typeName -ne $t.TypeName -and $m.Kind -eq 'enum') { continue }
      $seenNames[$m.Name] = $true
      $items.Add([pscustomobject]@{
        DeclaredOn = $typeName
        Inherited = ($typeName -ne $t.TypeName)
        Member = $m
        Category = (MemberCategory $typeName $m.Name $m.Kind)
      })
    }
  }
  return $items
}

function RenderMemberBlock($pageTypeName, $entry, $seen, [string]$inheritedBase = '') {
  $m = $entry.Member
  $decl = $entry.DeclaredOn
  # Keep stable anchors: own members use PageType.Name; inherited keep DeclaringType.Name
  $anchorType = if ($entry.Inherited) { $decl } else { $pageTypeName }
  $aid = MemberAnchorId $anchorType $m.Name $seen
  $kind = HtmlEnc $m.Kind
  $name = HtmlEnc $m.Name
  $sig = HtmlEnc (StripPublic $m.Sig)
  $sum = HtmlEnc $m.Summary
  $badge = ""
  if ($entry.Inherited) {
    $href = $inheritedBase + ($decl.ToLower() + '.html')
    $badge = "<div class=`"member-inherited`">Inherited from <a href=`"$href#$aid`"><code>$decl</code></a></div>"
  }
  $paramTable = RenderParams $m.Params
  return @{
    Anchor = $aid
    Toc = "  <li><a href=`"#$aid`"><code>$name</code></a> <span class=`"member-kind`">$kind</span>$(if($entry.Inherited){' <span class="member-kind">inherited</span>'})</li>"
    Html = @"
<div class="member" id="$aid">
  <div class="member-kind">$kind</div>
  $badge
  <h3><a href="#$aid">$name</a></h3>
  <code class="member-sig">$sig</code>
  <p>$sum</p>
$paramTable
</div>
"@
  }
}

function RenderTypePageBody($t, [string]$inheritedBase = '') {
  $flatten = ($t.TypeName -in @('GameNode','GraphNode'))
  $entries = if ($flatten) { CollectFlattenedMembers $t } else {
    @($t.Members | ForEach-Object {
      [pscustomobject]@{ DeclaredOn = $t.TypeName; Inherited = $false; Member = $_; Category = (MemberCategory $t.TypeName $_.Name $_.Kind) }
    })
  }

  $seen = @{}
  $orderedCats = @(
    'Identity and tags','Lifecycle','Hierarchy and lookup','Transforms','Orientation',
    'Motion helpers','Raycasting','Physics','Mesh and rendering','Timing',
    'GraphNode (other)','GameObject (other)','Enums','Other'
  )
  $byCat = @{}
  foreach ($e in $entries) {
    $c = $e.Category
    if (-not $byCat.ContainsKey($c)) { $byCat[$c] = New-Object System.Collections.Generic.List[object] }
    $byCat[$c].Add($e)
  }

  $sectionJump = New-Object System.Collections.Generic.List[string]
  $bodyParts = New-Object System.Collections.Generic.List[string]
  $total = 0
  foreach ($cat in $orderedCats) {
    if (-not $byCat.ContainsKey($cat) -or $byCat[$cat].Count -eq 0) { continue }
    $sid = 'sec-' + ($cat -replace '[^A-Za-z0-9]+','-').ToLower()
    $sectionJump.Add("  <a href=`"#$sid`">$([System.Net.WebUtility]::HtmlEncode($cat))</a>")
    $tocItems = New-Object System.Collections.Generic.List[string]
    $memberHtml = New-Object System.Collections.Generic.List[string]
    foreach ($e in $byCat[$cat]) {
      $block = RenderMemberBlock $t.TypeName $e $seen $inheritedBase
      $tocItems.Add($block.Toc)
      $memberHtml.Add($block.Html)
      $total++
    }
    $bodyParts.Add(@"
<h2 id="$sid">$([System.Net.WebUtility]::HtmlEncode($cat))</h2>
<ul class="toc">
$($tocItems -join "`n")
</ul>
$($memberHtml -join "`n")
"@)
  }

  $ib = $inheritedBase
  $inherit = ""
  if ($t.Inherits) {
    if ($t.TypeName -eq 'GameNode') {
      $inherit = "<div class=`"inherits`"><strong>Inheritance:</strong> <a href=`"$($ib)idynamicproperties.html`"><code>IDynamicProperties</code></a> &rarr; <a href=`"$($ib)gameobject.html`"><code>GameObject</code></a> &rarr; <a href=`"$($ib)graphnode.html`"><code>GraphNode</code></a> &rarr; <code>GameNode</code></div>"
      if ($flatten) {
        $inherit += "<div class=`"callout`"><strong>Complete surface:</strong> Own GameNode members plus inherited GraphNode/GameObject APIs (LocalPosition, Move, GetChild, AddComponent, tags, ...).</div>"
      }
    } elseif ($t.TypeName -eq 'GraphNode') {
      $inherit = "<div class=`"inherits`"><strong>Inheritance:</strong> <a href=`"$($ib)idynamicproperties.html`"><code>IDynamicProperties</code></a> &rarr; <a href=`"$($ib)gameobject.html`"><code>GameObject</code></a> &rarr; <code>GraphNode</code></div>"
      if ($flatten) {
        $inherit += "<div class=`"callout`"><strong>Complete surface:</strong> Includes inherited GameObject members used from 3D nodes.</div>"
      }
    } elseif ($t.InheritsHref) {
      $inherit = "<div class=`"inherits`"><strong>Inherits:</strong> <a href=`"$($ib)$($t.InheritsHref)`"><code>$($t.Inherits)</code></a></div>"
    } else {
      $inherit = "<div class=`"inherits`"><strong>Inherits:</strong> <code class=`"inline`">$($t.Inherits)</code></div>"
    }
  }

  $jump = ""
  if ($sectionJump.Count -gt 0) {
    $jump = "<div class=`"toc-api`">$($sectionJump -join "`n")</div>"
  }

  $sample = ""
  if ($t.TypeName -eq 'GameNode') {
    $sample = @"
<pre><code><span class="kw">public class</span> <span class="ty">Player</span> : <span class="ty">GameNode</span>
{
    <span class="kw">public override void</span> <span class="fn">OnInit</span>()
    {
        <span class="fn">AddTag</span>(<span class="st">"player"</span>);
        LocalPosition = <span class="kw">new</span> <span class="ty">Vector3</span>(0, 1, 0);
        <span class="fn">LookAt</span>(<span class="kw">new</span> <span class="ty">Vector3</span>(0, 0, 10));
    }
}</code></pre>
"@
  }

@"
<h1>$($t.TypeName)</h1>
<p class="lead">$($t.Lead) Namespace: <code class="inline">$($t.Namespace)</code>.</p>
$inherit
$sample
<p><strong>$total</strong> members$(if($flatten){' (including inherited)'} else {''}).</p>
$jump
$($bodyParts -join "`n")
"@
}

function NavApiGameplay([string]$active) {
@"
<nav class="nav-section">
  <h3>Start</h3>
  <a href="../index.html" data-search="home">Home</a>
  <a href="index.html" data-search="api overview">API overview</a>
</nav>
<nav class="nav-section">
  <h3>Gameplay</h3>
  <a href="gamenode.html" data-search="gamenode"$(if($active -eq 'gamenode'){' class="active"'})>GameNode</a>
  <a href="transforms.html" data-search="transform lookat">Transforms</a>
  <a href="raycasting.html" data-search="raycast pick">Raycasting</a>
  <a href="physics-motion.html" data-search="physics impulse motion">Physics and motion</a>
  <a href="current-scene.html" data-search="currentscene spawn">CurrentScene</a>
  <a href="input.html" data-search="input action">Input</a>
  <a href="particle-fx.html" data-search="particle fx">ParticleFXNode</a>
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

function RenderTypePage($t) {
  $body = RenderTypePageBody $t ''
  $crumb = '<a href="../../index.html">Docs</a><span class="sep">/</span><a href="../index.html">API</a><span class="sep">/</span><a href="index.html">Reference</a><span class="sep">/</span><span>' + $t.TypeName + '</span>'
  Page $t.TypeName $crumb (NavApiRef $t.Id) $body "../.."
}

function RenderGameNodePrimaryPage($t) {
  $body = RenderTypePageBody $t 'ref/'
  $crumb = '<a href="../index.html">Docs</a><span class="sep">/</span><a href="index.html">API</a><span class="sep">/</span><span>GameNode</span>'
  Page $t.TypeName $crumb (NavApiGameplay 'gamenode') $body ".."
}

# ---- write ----
$outDir = Join-Path $Root "api\ref"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$cards = foreach ($t in $ApiTypes) {
  $href = if ($t.TypeName -eq 'GameNode') { '../gamenode.html' } else { "$($t.Id).html" }
  $meta = if ($t.TypeName -eq 'GameNode') { 'full + inherited' } else { "$($t.Members.Count) members" }
  "  <a class=`"card`" href=`"$href`"><h3>$($t.TypeName)</h3><p>$([System.Net.WebUtility]::HtmlEncode($t.Lead))</p><div class=`"meta`">$meta</div></a>"
}

$indexBody = @"
<h1>API member reference</h1>
<p class="lead">Full public member lists for gameplay and editor scripting types. Cheat sheets live under <a href="../index.html">API overview</a>. <a href="../gamenode.html">GameNode</a> is the primary gameplay page (own + inherited members).</p>
<div class="card-grid">
$($cards -join "`n")
</div>
"@

$indexCrumb = '<a href="../../index.html">Docs</a><span class="sep">/</span><a href="../index.html">API</a><span class="sep">/</span><span>Reference</span>'
$indexHtml = Page "API Reference" $indexCrumb (NavApiRef 'index') $indexBody "../.."
[System.IO.File]::WriteAllText((Join-Path $outDir "index.html"), $indexHtml, $Utf8)
Write-Output "wrote api\ref\index.html"

$counts = @()
foreach ($t in $ApiTypes) {
  if ($t.TypeName -eq 'GameNode') {
    $primary = RenderGameNodePrimaryPage $t
    $primaryPath = Join-Path $Root "api\gamenode.html"
    [System.IO.File]::WriteAllText($primaryPath, $primary, $Utf8)
    Write-Output "wrote api\gamenode.html (primary full reference)"

    $redirect = @"
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <title>GameNode - Virtual3D</title>
  <meta http-equiv="refresh" content="0; url=../gamenode.html" />
  <script>location.replace('../gamenode.html' + location.hash);</script>
  <link rel="canonical" href="../gamenode.html" />
</head>
<body>
  <p>Moved to <a href="../gamenode.html">api/gamenode.html</a>.</p>
</body>
</html>
"@
    [System.IO.File]::WriteAllText((Join-Path $outDir "gamenode.html"), $redirect, $Utf8)
    Write-Output "wrote api\ref\gamenode.html (redirect)"
    $counts += [pscustomobject]@{ Type = $t.TypeName; Count = $t.Members.Count }
    continue
  }

  $html = RenderTypePage $t
  $path = Join-Path $outDir "$($t.Id).html"
  [System.IO.File]::WriteAllText($path, $html, $Utf8)
  Write-Output "wrote api\ref\$($t.Id).html ($($t.Members.Count) members)"
  $counts += [pscustomobject]@{ Type = $t.TypeName; Count = $t.Members.Count }
}

Write-Output "---"
Write-Output "pages: $($ApiTypes.Count + 1) (index + types)"
$counts | Sort-Object Count -Descending | ForEach-Object { Write-Output ("{0,4} {1}" -f $_.Count, $_.Type) }
Write-Output "done"
