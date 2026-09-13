# Generates updates/index.html from _feature_log.json (ASCII only).
# Groups published entries by landing date (entry.date), newest first.
# Each date is split into Engine then Editor. includedInDocsUpdate is metadata only.
$ErrorActionPreference = "Stop"
$Root = "C:\GameProjects\docs"
$Utf8 = New-Object System.Text.UTF8Encoding $true
$LogPath = Join-Path $Root "_feature_log.json"
$OutDir = Join-Path $Root "updates"
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$log = Get-Content $LogPath -Raw -Encoding UTF8 | ConvertFrom-Json
$allStamped = @($log.entries | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_.date) })

function Esc([string]$s) {
  if ($null -eq $s) { return "" }
  return ($s -replace '&', '&amp;' -replace '<', '&lt;' -replace '>', '&gt;')
}

function Format-DocsDate([string]$iso) {
  # Expects yyyy-MM-dd -> dd/MM/yyyy
  $dt = [datetime]::ParseExact($iso, "yyyy-MM-dd", [Globalization.CultureInfo]::InvariantCulture)
  return $dt.ToString("dd/MM/yyyy", [Globalization.CultureInfo]::InvariantCulture)
}

function Format-DocsDateLong([string]$iso) {
  $dt = [datetime]::ParseExact($iso, "yyyy-MM-dd", [Globalization.CultureInfo]::InvariantCulture)
  return $dt.ToString("dd MMMM yyyy", [Globalization.CultureInfo]::InvariantCulture)
}

function Get-EntryProducts($e) {
  $raw = [string]$e.product
  if ([string]::IsNullOrWhiteSpace($raw)) { return @('editor') }
  $raw = $raw.Trim().ToLowerInvariant()
  if ($raw -eq 'both' -or $raw -eq 'engine+editor' -or $raw -eq 'all') {
    return @('engine', 'editor')
  }
  if ($raw -eq 'engine' -or $raw -eq 'editor') { return @($raw) }
  return @('editor')
}

function Get-ProductLabel([string]$product) {
  switch ($product) {
    'engine' { return 'Engine' }
    'editor' { return 'Editor' }
    default { return $product }
  }
}

function Format-AreaName([string]$area) {
  if ([string]::IsNullOrWhiteSpace($area)) { return "" }
  $acronyms = @{
    'ai' = 'AI'
    'gui' = 'GUI'
    'api' = 'API'
    'fps' = 'FPS'
    'mx' = 'MX'
    'ui' = 'UI'
    'pp' = 'PP'
    'rt' = 'RT'
    'vram' = 'VRAM'
  }
  $parts = @($area -split '[-_]' | Where-Object { $_ })
  return (($parts | ForEach-Object {
    $key = $_.ToLowerInvariant()
    if ($acronyms.ContainsKey($key)) { $acronyms[$key] }
    elseif ($_.Length -eq 1) { $_.ToUpperInvariant() }
    else { $_.Substring(0, 1).ToUpperInvariant() + $_.Substring(1) }
  }) -join ' ')
}

# Prefer explicit docsUpdates metadata (preserves labels / summaries); else derive from entry.date.
$batchIds = @()
$batchMeta = @{}
if ($log.docsUpdates) {
  foreach ($b in $log.docsUpdates) {
    $id = [string]$b.id
    if (-not $id) { $id = [string]$b.generatedDate }
    if (-not $id) { continue }
    $batchIds += $id
    $batchMeta[$id] = $b
  }
}
foreach ($e in $allStamped) {
  $id = [string]$e.date
  if ($batchIds -notcontains $id) { $batchIds += $id }
}

# Newest first
$batchIds = @($batchIds | Sort-Object { [datetime]::ParseExact($_, "yyyy-MM-dd", [Globalization.CultureInfo]::InvariantCulture) } -Descending)
$newestDate = if ($batchIds.Count -gt 0) { [string]$batchIds[0] } else { "" }

$cards = New-Object System.Text.StringBuilder
$total = 0
foreach ($batchId in $batchIds) {
  $entries = @($allStamped | Where-Object { [string]$_.date -eq $batchId } | Sort-Object area, title)
  if ($entries.Count -eq 0) { continue }
  $total += $entries.Count
  $meta = $batchMeta[$batchId]
  $displayShort = if ($meta -and $meta.label) { [string]$meta.label } else { Format-DocsDate $batchId }
  $displayLong = Format-DocsDateLong $batchId
  $headingId = "update-" + ($batchId -replace '-', '')
  $isLatest = ($batchId -eq $newestDate)

  [void]$cards.AppendLine("<section class=`"update-batch`" id=`"$(Esc $headingId)`">")
  [void]$cards.AppendLine("<h2>$(Esc $displayLong) <span class=`"meta`">$(Esc $displayShort)</span>$(if ($isLatest) { ' <span class="badge">Latest</span>' })</h2>")
  if ($meta -and $meta.summary) {
    [void]$cards.AppendLine("<p>$(Esc $meta.summary)</p>")
  }
  if ($entries.Count -eq 0) {
    [void]$cards.AppendLine("<p class=`"footer-note`">No feature entries in this batch.</p>")
  } else {
    foreach ($product in @('engine', 'editor')) {
      $subset = @($entries | Where-Object { (Get-EntryProducts $_) -contains $product })
      if ($subset.Count -eq 0) { continue }
      $productLabel = Get-ProductLabel $product
      [void]$cards.AppendLine("<h3 class=`"update-product update-product-$product`">$(Esc $productLabel)</h3>")
      $byArea = $subset | Group-Object area | Sort-Object Name
      foreach ($g in $byArea) {
        [void]$cards.AppendLine("<h4>$(Esc (Format-AreaName $g.Name))</h4>")
        [void]$cards.AppendLine('<ul class="feature-list">')
        foreach ($e in ($g.Group | Sort-Object title)) {
          $links = ""
          if ($e.docsPaths) {
            $parts = @()
            foreach ($p in $e.docsPaths) {
              $href = "../" + ($p -replace '\\', '/')
              $label = Split-Path $p -Leaf
              $parts += "<a href=`"$(Esc $href)`">$(Esc $label)</a>"
            }
            $links = " <span class=`"meta`">" + ($parts -join " | ") + "</span>"
          }
          $badges = ""
          foreach ($bp in (Get-EntryProducts $e)) {
            $badges += "<span class=`"product-badge product-badge-$bp`">$(Esc (Get-ProductLabel $bp))</span>"
          }
          [void]$cards.AppendLine("<li><div><strong>$(Esc $e.title)</strong>$badges<span>$(Esc $e.summary)</span>$links</div></li>")
        }
        [void]$cards.AppendLine("</ul>")
      }
    }
  }
  [void]$cards.AppendLine("</section>")
}

$datedSections = 0
foreach ($batchId in $batchIds) {
  $n = @($allStamped | Where-Object { [string]$_.date -eq $batchId }).Count
  if ($n -gt 0) { $datedSections++ }
}
$latestLine = if ($newestDate) {
  "Latest change: <strong>$(Esc (Format-DocsDateLong $newestDate))</strong> ($(Esc (Format-DocsDate $newestDate)))."
} else {
  "No dated updates recorded yet."
}

$html = @"
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <title>Updates Info - Virtual3D</title>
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
        <div class="brand-text">
          <strong>Virtual3D</strong>
          <span>Documentation</span>
        </div>
      </a>
      <input class="search" id="doc-search" type="search" placeholder="Filter pages..." autocomplete="off" />
      <nav class="nav-section">
  <h3>Start</h3>
  <a href="../index.html" data-search="home">Home</a>
  <a href="index.html" data-search="updates changelog whats new" class="active">Updates Info</a>
  <a href="../editor/s3d-editor/index.html" data-search="s3d scene editor tools">3D Scene Editor</a>
</nav>
<nav class="nav-section">
  <h3>Learn</h3>
  <a href="../tutorials/index.html" data-search="tutorials">Tutorials</a>
  <a href="../gems/index.html" data-search="gems">Gems</a>
  <a href="../guide/index.html" data-search="general guide">General Guide</a>
</nav>
<nav class="nav-section">
  <h3>Reference</h3>
  <a href="../editor/index.html" data-search="editor">Editor tools</a>
  <a href="../api/index.html" data-search="api">C# API</a>
</nav>
    </aside>
    <main class="main">
      <div class="topbar">
        <div class="crumbs"><a href="../index.html">Docs</a><span class="sep">/</span><span>Updates Info</span></div>
      </div>
      <h1>Updates Info</h1>
      <p class="lead">Cumulative Engine and Editor changelog. Each section is the day the change landed, then split into Engine and Editor. Older days stay on this page. $latestLine $datedSections dated section$(if ($datedSections -ne 1) { 's' }); $total features total.</p>
      <div class="callout">
        <strong>Maintainer note.</strong> When Engine or Editor behavior changes, append an entry to
        <code class="inline">_feature_log.json</code> with <code class="inline">date</code> set to the day the work
        landed (<code class="inline">yyyy-MM-dd</code>), and <code class="inline">product</code> set to
        <code class="inline">engine</code>, <code class="inline">editor</code>, or <code class="inline">both</code>.
        Then run <code class="inline">powershell -File docs/_generate_updates.ps1</code>. Previous dates are never removed.
      </div>
      $($cards.ToString())
      <p class="footer-note">Source of truth: <code class="inline">_feature_log.json</code>. Page regenerated $(Get-Date -Format 'dd/MM/yyyy').</p>
    </main>
  </div>
  <script src="../assets/site.js"></script>
</body>
</html>
"@

[System.IO.File]::WriteAllText((Join-Path $OutDir "index.html"), $html, $Utf8)
Write-Host "Wrote updates/index.html ($datedSections dates, $total entries)"
