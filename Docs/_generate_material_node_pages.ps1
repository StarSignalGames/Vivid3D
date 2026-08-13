# Generates Material Editor node reference pages from nodes-catalog.json (ASCII only).
$ErrorActionPreference = "Stop"
$Root = "C:\GameProjects\docs"
$Utf8 = New-Object System.Text.UTF8Encoding $true
$AssetRoot = "../../assets/editor/material-editor"
$Dir = Join-Path $Root "editor\material-editor"
$CatalogPath = Join-Path $Root "assets\editor\material-editor\nodes-catalog.json"

if (-not (Test-Path $CatalogPath)) {
  throw "Missing $CatalogPath. Run --docs-capture material-editor first."
}

function HtmlEncode([string]$s) {
  if ($null -eq $s) { return "" }
  return [System.Net.WebUtility]::HtmlEncode($s)
}

function CategoryFile([string]$cat) {
  $slug = ($cat.ToLowerInvariant() -replace '[^a-z0-9]+', '-').Trim('-')
  if ([string]::IsNullOrWhiteSpace($slug)) { $slug = "uncategorized" }
  return "nodes-$slug.html"
}

function CategoryActive([string]$cat) {
  $slug = ($cat.ToLowerInvariant() -replace '[^a-z0-9]+', '-').Trim('-')
  if ([string]::IsNullOrWhiteSpace($slug)) { $slug = "uncategorized" }
  return "nodes-$slug"
}

function BuildNav([string]$active, [object[]]$categories) {
  $sb = New-Object System.Text.StringBuilder
  [void]$sb.AppendLine('<nav class="nav-section">')
  [void]$sb.AppendLine('  <h3>Start</h3>')
  [void]$sb.AppendLine('  <a href="../../index.html" data-search="home">Home</a>')
  [void]$sb.AppendLine('  <a href="../index.html" data-search="editor">Editor overview</a>')
  [void]$sb.AppendLine('  <a href="../hub.html" data-search="hub">Editor Hub</a>')
  [void]$sb.AppendLine('</nav>')
  [void]$sb.AppendLine('<nav class="nav-section">')
  [void]$sb.AppendLine('  <h3>Material Editor</h3>')
  $a = { param($id) if ($active -eq $id) { ' class="active"' } else { '' } }
  [void]$sb.AppendLine(('  <a href="index.html" data-search="overview"{0}>Overview</a>' -f (& $a 'index')))
  [void]$sb.AppendLine(('  <a href="toolbar.html" data-search="compile clean export"{0}>Toolbar</a>' -f (& $a 'toolbar')))
  [void]$sb.AppendLine(('  <a href="menus.html" data-search="file edit new material"{0}>Menus</a>' -f (& $a 'menus')))
  [void]$sb.AppendLine('</nav>')
  [void]$sb.AppendLine('<nav class="nav-section">')
  [void]$sb.AppendLine('  <h3>Workspace</h3>')
  [void]$sb.AppendLine(('  <a href="graph.html" data-search="graph wires pan"{0}>Material Graph</a>' -f (& $a 'graph')))
  $nodesActive = if ($active -eq 'nodes' -or $active.StartsWith('nodes-')) { ' class="active"' } else { '' }
  [void]$sb.AppendLine(('  <a href="nodes.html" data-search="node palette categories"{0}>Nodes</a>' -f $nodesActive))
  [void]$sb.AppendLine(('  <a href="preview.html" data-search="preview sphere cube"{0}>Preview</a>' -f (& $a 'preview')))
  [void]$sb.AppendLine(('  <a href="properties.html" data-search="properties inspector"{0}>Properties</a>' -f (& $a 'props')))
  [void]$sb.AppendLine(('  <a href="variables.html" data-search="variables uniforms"{0}>Variables</a>' -f (& $a 'vars')))
  [void]$sb.AppendLine(('  <a href="content-browser.html" data-search="content browser"{0}>Content Browser</a>' -f (& $a 'content')))
  [void]$sb.AppendLine('</nav>')
  [void]$sb.AppendLine('<nav class="nav-section">')
  [void]$sb.AppendLine('  <h3>Node categories</h3>')
  foreach ($g in $categories) {
    $file = CategoryFile $g.Name
    $act = CategoryActive $g.Name
    $cls = if ($active -eq $act) { ' class="active"' } else { '' }
    $label = HtmlEncode $g.Name
    [void]$sb.AppendLine(('  <a href="{0}" data-search="{1} nodes"{2}>{1} ({3})</a>' -f $file, $label, $cls, $g.Count))
  }
  [void]$sb.AppendLine('</nav>')
  [void]$sb.AppendLine('<nav class="nav-section">')
  [void]$sb.AppendLine('  <h3>Pipeline</h3>')
  [void]$sb.AppendLine(('  <a href="compile-export.html" data-search="compile export shader"{0}>Compile and Export</a>' -f (& $a 'compile')))
  [void]$sb.AppendLine('</nav>')
  [void]$sb.AppendLine('<nav class="nav-section">')
  [void]$sb.AppendLine('  <h3>Also</h3>')
  [void]$sb.AppendLine('  <a href="../../tutorials/index.html" data-search="tutorials">Tutorials</a>')
  [void]$sb.AppendLine('  <a href="../../gems/index.html" data-search="gems">Gems</a>')
  [void]$sb.AppendLine('  <a href="../s3d-editor/index.html" data-search="s3d">3D Scene Editor</a>')
  [void]$sb.AppendLine('  <a href="../../api/index.html" data-search="api">C# API</a>')
  [void]$sb.AppendLine('</nav>')
  return $sb.ToString()
}

function BuildPage([string]$title, [string]$crumb, [string]$active, [string]$body, [object[]]$categories) {
  $nav = BuildNav $active $categories
  $sb = New-Object System.Text.StringBuilder
  [void]$sb.AppendLine('<!DOCTYPE html>')
  [void]$sb.AppendLine('<html lang="en">')
  [void]$sb.AppendLine('<head>')
  [void]$sb.AppendLine('  <meta charset="utf-8" />')
  [void]$sb.AppendLine('  <meta name="viewport" content="width=device-width, initial-scale=1" />')
  [void]$sb.AppendLine(('  <title>{0} - Virtual3D</title>' -f (HtmlEncode $title)))
  [void]$sb.AppendLine('  <link rel="preconnect" href="https://fonts.googleapis.com" />')
  [void]$sb.AppendLine('  <link rel="preconnect" href="https://fonts.gstatic.com" crossorigin />')
  [void]$sb.AppendLine('  <link href="https://fonts.googleapis.com/css2?family=JetBrains+Mono:wght@400;500&family=Outfit:wght@400;500;600;700&display=swap" rel="stylesheet" />')
  [void]$sb.AppendLine('  <link rel="stylesheet" href="../../assets/site.css" />')
  [void]$sb.AppendLine('</head>')
  [void]$sb.AppendLine('<body>')
  [void]$sb.AppendLine('  <button class="mobile-toggle" id="nav-toggle" type="button">Menu</button>')
  [void]$sb.AppendLine('  <div class="shell">')
  [void]$sb.AppendLine('    <aside class="sidebar">')
  [void]$sb.AppendLine('      <a class="brand" href="../../index.html">')
  [void]$sb.AppendLine('        <div class="brand-mark" aria-hidden="true"></div>')
  [void]$sb.AppendLine('        <div class="brand-text"><strong>Virtual3D</strong><span>Documentation</span></div>')
  [void]$sb.AppendLine('      </a>')
  [void]$sb.AppendLine('      <input class="search" id="doc-search" type="search" placeholder="Filter pages..." autocomplete="off" />')
  [void]$sb.AppendLine($nav)
  [void]$sb.AppendLine('    </aside>')
  [void]$sb.AppendLine('    <main class="main">')
  [void]$sb.AppendLine(('      <div class="topbar"><div class="crumbs">{0}</div></div>' -f $crumb))
  [void]$sb.AppendLine($body)
  [void]$sb.AppendLine('    </main>')
  [void]$sb.AppendLine('  </div>')
  [void]$sb.AppendLine('  <script src="../../assets/site.js"></script>')
  [void]$sb.AppendLine('</body>')
  [void]$sb.AppendLine('</html>')
  return $sb.ToString()
}

function PinTable([object[]]$pins, [string]$heading) {
  $sb = New-Object System.Text.StringBuilder
  if ($null -eq $pins -or $pins.Count -eq 0) {
    [void]$sb.AppendLine(('<p><em>No {0} pins.</em></p>' -f $heading.ToLowerInvariant()))
    return $sb.ToString()
  }
  [void]$sb.AppendLine(('<h3>{0}</h3>' -f $heading))
  [void]$sb.AppendLine('<table class="api-table"><tr><th>Pin</th><th>Type</th><th>Description</th></tr>')
  foreach ($p in $pins) {
    $extra = ''
    if ($p.DefaultValue) {
      $extra = ' Default shown: ' + (HtmlEncode ([string]$p.DefaultValue)) + '.'
    }
    [void]$sb.AppendLine(('<tr><td>{0}</td><td><code>{1}</code></td><td>{2}{3}</td></tr>' -f `
      (HtmlEncode $p.Name), (HtmlEncode $p.Type), (HtmlEncode $p.Description), $extra))
  }
  [void]$sb.AppendLine('</table>')
  return $sb.ToString()
}

$catalog = Get-Content $CatalogPath -Raw | ConvertFrom-Json
$categories = @($catalog | Group-Object Category | Sort-Object Name)
$B = '<a href="../../index.html">Docs</a><span class="sep">/</span><a href="../index.html">Editor</a><span class="sep">/</span><a href="index.html">Material Editor</a>'

New-Item -ItemType Directory -Force -Path $Dir | Out-Null

# Hub
$cards = New-Object System.Text.StringBuilder
foreach ($g in $categories) {
  $file = CategoryFile $g.Name
  [void]$cards.AppendLine(('<a class="card" href="{0}"><h3>{1}</h3><p>{2} node type(s).</p><div class="meta">reference</div></a>' -f `
    $file, (HtmlEncode $g.Name), $g.Count))
}

$hubBody = @"
<h1>Nodes</h1>
<p class="lead">Every unique <code class="inline">MaterialNode</code> type in the Material Editor palette (<code class="inline">IMaterialNodeSelector(typeof(MaterialNode))</code>). Catalog from live instances: <strong>$($catalog.Count)</strong> types across <strong>$($categories.Count)</strong> categories.</p>
<figure class="doc-figure"><img src="$AssetRoot/overlay-node-selector.png" alt="Node selector" /><figcaption>Node selector (search + categories).</figcaption></figure>
<h2>Selector</h2>
<ul>
  <li>Open with Space, Shift+A, or RMB click on the graph</li>
  <li>Search filters by display name; Enter selects the highlighted entry</li>
  <li>Escape closes</li>
</ul>
<h2>Categories</h2>
<div class="card-grid">
$($cards.ToString())
</div>
<p>Each category page shows the captured node UI and documents every input and output pin in English.</p>
"@

$hubHtml = BuildPage "Nodes" "$B<span class='sep'>/</span><span>Nodes</span>" "nodes" $hubBody $categories
[IO.File]::WriteAllText((Join-Path $Dir "nodes.html"), $hubHtml, $Utf8)
Write-Output "wrote nodes.html"

foreach ($g in $categories) {
  $file = CategoryFile $g.Name
  $active = CategoryActive $g.Name
  $body = New-Object System.Text.StringBuilder
  [void]$body.AppendLine(('<h1>{0} nodes</h1>' -f (HtmlEncode $g.Name)))
  [void]$body.AppendLine(('<p class="lead">{0} unique node type(s) in category <strong>{1}</strong>. Pins and properties are read from constructed node instances during docs capture.</p>' -f $g.Count, (HtmlEncode $g.Name)))
  [void]$body.AppendLine('<p><a href="nodes.html">All node categories</a></p>')

  foreach ($node in ($g.Group | Sort-Object DisplayName, ClassName)) {
    $title = HtmlEncode $node.DisplayName
    $cls = HtmlEncode $node.ClassName
    $desc = HtmlEncode $node.Description
    $imageSrc = "$AssetRoot/$($node.Image)"
    [void]$body.AppendLine(('<h2 id="{0}">{1}</h2>' -f $node.Id, $title))
    [void]$body.AppendLine(('<p><code class="inline">{0}</code> -- {1}</p>' -f $cls, $desc))
    [void]$body.AppendLine(('<figure class="doc-figure tight"><img src="{0}" alt="{1} node" /><figcaption>{1} node UI.</figcaption></figure>' -f $imageSrc, $title))
    [void]$body.AppendLine((PinTable @($node.Inputs) 'Inputs'))
    [void]$body.AppendLine((PinTable @($node.Outputs) 'Outputs'))

    if ($node.Properties -and $node.Properties.Count -gt 0) {
      [void]$body.AppendLine('<h3>Properties</h3>')
      [void]$body.AppendLine('<table class="api-table"><tr><th>Property</th><th>Type</th><th>Description</th></tr>')
      foreach ($p in $node.Properties) {
        [void]$body.AppendLine(('<tr><td>{0}</td><td><code>{1}</code></td><td>{2}</td></tr>' -f `
          (HtmlEncode $p.Name), (HtmlEncode $p.Type), (HtmlEncode $p.Description)))
      }
      [void]$body.AppendLine('</table>')
    }
  }

  $crumb = "$B<span class='sep'>/</span><a href='nodes.html'>Nodes</a><span class='sep'>/</span><span>{0}</span>" -f (HtmlEncode $g.Name)
  $html = BuildPage ("{0} nodes" -f $g.Name) $crumb $active ($body.ToString()) $categories
  [IO.File]::WriteAllText((Join-Path $Dir $file), $html, $Utf8)
  Write-Output ("wrote {0} ({1} nodes)" -f $file, $g.Count)
}

Write-Output ("done node pages: {0} types, {1} categories" -f $catalog.Count, $categories.Count)
