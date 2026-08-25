# Generates updates/index.html from _feature_log.json (ASCII only).
# Keeps every published batch: groups entries by includedInDocsUpdate (newest first).
# Pending entries (includedInDocsUpdate null) are omitted until the next docs refresh.
$ErrorActionPreference = "Stop"
$Root = "C:\GameProjects\docs"
$Utf8 = New-Object System.Text.UTF8Encoding $true
$LogPath = Join-Path $Root "_feature_log.json"
$OutDir = Join-Path $Root "updates"
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$log = Get-Content $LogPath -Raw -Encoding UTF8 | ConvertFrom-Json
$allStamped = @($log.entries | Where-Object { $null -ne $_.includedInDocsUpdate -and $_.includedInDocsUpdate -ne "" })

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

# Prefer explicit docsUpdates metadata (preserves empty batches / labels); else derive from entries.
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
  $id = [string]$e.includedInDocsUpdate
  if ($batchIds -notcontains $id) { $batchIds += $id }
}

# Newest first
$batchIds = @($batchIds | Sort-Object { [datetime]::ParseExact($_, "yyyy-MM-dd", [Globalization.CultureInfo]::InvariantCulture) } -Descending)

$cards = New-Object System.Text.StringBuilder
$total = 0
foreach ($batchId in $batchIds) {
  $entries = @($allStamped | Where-Object { $_.includedInDocsUpdate -eq $batchId } | Sort-Object area, title)
  $total += $entries.Count
  $meta = $batchMeta[$batchId]
  $displayShort = if ($meta -and $meta.label) { [string]$meta.label } else { Format-DocsDate $batchId }
  $displayLong = Format-DocsDateLong $batchId
  $headingId = "update-" + ($batchId -replace '-', '')
  $isLatest = ($batchId -eq $log.lastDocsUpdate)

  [void]$cards.AppendLine("<section class=`"update-batch`" id=`"$(Esc $headingId)`">")
  [void]$cards.AppendLine("<h2>$(Esc $displayLong) <span class=`"meta`">$(Esc $displayShort)</span>$(if ($isLatest) { ' <span class="badge">Latest</span>' })</h2>")
  if ($meta -and $meta.summary) {
    [void]$cards.AppendLine("<p>$(Esc $meta.summary)</p>")
  }
  if ($entries.Count -eq 0) {
    [void]$cards.AppendLine("<p class=`"footer-note`">No feature entries in this batch.</p>")
  } else {
    $byArea = $entries | Group-Object area | Sort-Object Name
    foreach ($g in $byArea) {
      [void]$cards.AppendLine("<h3>$(Esc $g.Name)</h3>")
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
        [void]$cards.AppendLine("<li><div><strong>$(Esc $e.title)</strong><span>$(Esc $e.summary)</span>$links</div></li>")
      }
      [void]$cards.AppendLine("</ul>")
    }
  }
  [void]$cards.AppendLine("</section>")
}

$batchCount = $batchIds.Count
$latestLine = if ($log.lastDocsUpdate) {
  "Latest docs refresh: <strong>$(Esc (Format-DocsDateLong $log.lastDocsUpdate))</strong> ($(Esc (Format-DocsDate $log.lastDocsUpdate)))."
} else {
  "No docs refresh recorded yet."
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
      <p class="lead">Cumulative changelog of features documented in each docs refresh. Older sections stay on this page. $latestLine $batchCount dated section$(if ($batchCount -ne 1) { 's' }); $total features total.</p>
      <div class="callout">
        <strong>Maintainer note.</strong> Append product changes to <code class="inline">docs/_feature_log.json</code> with
        <code class="inline">includedInDocsUpdate: null</code>. On a docs refresh: push a new object onto
        <code class="inline">docsUpdates</code> (id / generatedDate / label as dd/MM/yyyy), set
        <code class="inline">lastDocsUpdate</code>, stamp pending entries with that id, then run
        <code class="inline">powershell -File docs/_generate_updates.ps1</code>. Previous batches are never removed.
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
Write-Host "Wrote updates/index.html ($batchCount batches, $total entries)"
