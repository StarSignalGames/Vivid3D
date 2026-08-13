$ErrorActionPreference = 'Stop'
$jsonlPath = 'C:\Users\antro\.cursor\projects\c-GameProjects-Virtual3D\agent-transcripts\3bd2f106-2b7a-45c5-b9e0-c938fafcd8ee\3bd2f106-2b7a-45c5-b9e0-c938fafcd8ee.jsonl'
$recoverPath = 'C:\GameProjects\Virtual3D\_recover_clouds.cs'
$outPath = 'C:\GameProjects\Virtual3D\_recover_clouds_final.cs'

$content = Get-Content -Path $recoverPath -Raw -Encoding UTF8
if ($null -eq $content) { $content = '' }

$applied = New-Object System.Collections.Generic.List[string]
$failures = New-Object System.Collections.Generic.List[string]

$interestMethods = @('GetCloudHdrTarget', 'RecordCloudGodRays', 'RecordCloudShadowApply')

function Test-IsCloudsPath([string]$path) {
  if ([string]::IsNullOrEmpty($path)) { return $false }
  return ($path -match 'VulkanRasterManager\.Clouds\.cs' -or $path -match '[\\/]Clouds\.cs$')
}

function Test-TargetsInterest([string]$oldStr, [string]$newStr) {
  $blob = "$oldStr`n$newStr"
  foreach ($m in $interestMethods) {
    if ($blob -match [regex]::Escape($m)) { return $true }
  }
  return $false
}

$lineNum = 0
Get-Content -Path $jsonlPath -Encoding UTF8 | ForEach-Object {
  $lineNum++
  if ($lineNum -le 864) { return }

  $line = $_
  if ([string]::IsNullOrWhiteSpace($line)) { return }

  if ($line -notmatch 'Clouds\.cs|GetCloudHdrTarget|RecordCloudGodRays|RecordCloudShadowApply') { return }

  try {
    $obj = $line | ConvertFrom-Json
  } catch {
    $failures.Add("LINE ${lineNum}: JSON parse failed")
    return
  }

  if ($obj.role -ne 'assistant') { return }
  if ($null -eq $obj.message -or $null -eq $obj.message.content) { return }

  $items = @($obj.message.content)
  $toolIndex = 0
  foreach ($item in $items) {
    if ($item.type -ne 'tool_use') { continue }
    $name = [string]$item.name
    if ($name -ne 'StrReplace' -and $name -ne 'Write') { continue }

    $input = $item.input
    if ($null -eq $input) { continue }

    $path = [string]$input.path
    if ([string]::IsNullOrEmpty($path)) { $path = [string]$input.file_path }
    if ([string]::IsNullOrEmpty($path)) { $path = [string]$input.filePath }

    $isClouds = Test-IsCloudsPath $path
    $oldStr = ''
    $newStr = ''
    if ($null -ne $input.old_string) { $oldStr = [string]$input.old_string }
    elseif ($null -ne $input.oldString) { $oldStr = [string]$input.oldString }
    if ($null -ne $input.new_string) { $newStr = [string]$input.new_string }
    elseif ($null -ne $input.newString) { $newStr = [string]$input.newString }

    $writeContents = $null
    if ($null -ne $input.contents) { $writeContents = [string]$input.contents }
    elseif ($null -ne $input.content) { $writeContents = [string]$input.content }

    $interest = $false
    if ($name -eq 'StrReplace') {
      $interest = Test-TargetsInterest $oldStr $newStr
    }

    if (-not $isClouds -and -not $interest) { continue }

    if ($name -eq 'Write') {
      if (-not $isClouds) { continue }
      if ($null -eq $writeContents) {
        $failures.Add("LINE ${lineNum}#${toolIndex}: Write to Clouds.cs but no contents")
        $toolIndex++
        continue
      }
      $content = $writeContents
      $msg = "LINE ${lineNum}: Write -> replaced entire file ($($writeContents.Length) chars) path=$path"
      $applied.Add($msg)
      Write-Output "APPLIED: $msg"
    }
    elseif ($name -eq 'StrReplace') {
      if ([string]::IsNullOrEmpty($oldStr)) {
        $failures.Add("LINE ${lineNum}#${toolIndex}: StrReplace missing old_string path=$path")
        $toolIndex++
        continue
      }
      $idx = $content.IndexOf($oldStr)
      if ($idx -lt 0) {
        $oldLf = $oldStr -replace "`r`n", "`n"
        $contentLf = $content -replace "`r`n", "`n"
        $idxLf = $contentLf.IndexOf($oldLf)
        if ($idxLf -ge 0) {
          $newLf = $newStr -replace "`r`n", "`n"
          $content = $contentLf.Remove($idxLf, $oldLf.Length).Insert($idxLf, $newLf)
          $msg = "LINE ${lineNum}: StrReplace OK (LF-normalized) oldLen=$($oldStr.Length) newLen=$($newStr.Length) path=$path"
          $applied.Add($msg)
          Write-Output "APPLIED: $msg"
        } else {
          $fail = "LINE ${lineNum}: StrReplace FAILED (old_string not found) oldLen=$($oldStr.Length) path=$path interest=$interest"
          $failures.Add($fail)
          Write-Output "FAILED: $fail"
        }
      } else {
        $replaceAll = $false
        if ($null -ne $input.replace_all) { $replaceAll = [bool]$input.replace_all }
        elseif ($null -ne $input.replaceAll) { $replaceAll = [bool]$input.replaceAll }

        if ($replaceAll) {
          $count = 0
          $searchFrom = 0
          while (($idx = $content.IndexOf($oldStr, $searchFrom)) -ge 0) {
            $content = $content.Remove($idx, $oldStr.Length).Insert($idx, $newStr)
            $searchFrom = $idx + $newStr.Length
            $count++
          }
          $msg = "LINE ${lineNum}: StrReplace OK (replace_all x$count) oldLen=$($oldStr.Length) newLen=$($newStr.Length) path=$path"
        } else {
          $content = $content.Remove($idx, $oldStr.Length).Insert($idx, $newStr)
          $msg = "LINE ${lineNum}: StrReplace OK oldLen=$($oldStr.Length) newLen=$($newStr.Length) path=$path"
        }
        $applied.Add($msg)
        Write-Output "APPLIED: $msg"
      }
    }
    $toolIndex++
  }
}

[System.IO.File]::WriteAllText($outPath, $content, [System.Text.UTF8Encoding]::new($false))

Write-Output ""
Write-Output "========== SUMMARY =========="
Write-Output "Applied count: $($applied.Count)"
Write-Output "Failure count: $($failures.Count)"
Write-Output "Final file chars: $($content.Length)"
Write-Output "Final file lines: $(($content -split "`n").Count)"
Write-Output ""
Write-Output "--- APPLIED ---"
$applied | ForEach-Object { Write-Output $_ }
Write-Output ""
Write-Output "--- FAILURES ---"
if ($failures.Count -eq 0) { Write-Output "(none)" } else { $failures | ForEach-Object { Write-Output $_ } }
Write-Output ""
Write-Output "--- METHOD SIGNATURES (private void / private bool) ---"
Select-String -Path $outPath -Pattern '^\s*private (void|bool)\s+\w+' | ForEach-Object {
  Write-Output ("L$($_.LineNumber): $($_.Line.Trim())")
}
