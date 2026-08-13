$jsonlPath = 'C:\Users\antro\.cursor\projects\c-GameProjects-Virtual3D\agent-transcripts\3bd2f106-2b7a-45c5-b9e0-c938fafcd8ee\3bd2f106-2b7a-45c5-b9e0-c938fafcd8ee.jsonl'
$lineNum = 0
$hits = @()
Get-Content -Path $jsonlPath -Encoding UTF8 | ForEach-Object {
  $lineNum++
  if ($lineNum -le 864) { return }
  $line = $_
  if ($line -notmatch 'Clouds\.cs|GetCloudHdrTarget|RecordCloudGodRays|RecordCloudShadowApply') { return }
  try { $obj = $line | ConvertFrom-Json } catch { $hits += "L${lineNum}: PARSE_FAIL role=?"; return }
  $role = $obj.role
  $tools = @()
  if ($obj.message -and $obj.message.content) {
    foreach ($c in @($obj.message.content)) {
      if ($c.type -eq 'tool_use') {
        $p = ''
        if ($c.input) {
          if ($c.input.path) { $p = [string]$c.input.path }
          elseif ($c.input.file_path) { $p = [string]$c.input.file_path }
        }
        $short = Split-Path -Leaf $p
        $tools += "$($c.name):$short"
      }
    }
  }
  $toolStr = if ($tools.Count) { ($tools -join ', ') } else { '(no tool_use)' }
  $hits += "L${lineNum}: role=$role tools=[$toolStr]"
}
Write-Output "Total matching lines after 864: $($hits.Count)"
$hits | ForEach-Object { Write-Output $_ }
