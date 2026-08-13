$jsonlPath = 'C:\Users\antro\.cursor\projects\c-GameProjects-Virtual3D\agent-transcripts\3bd2f106-2b7a-45c5-b9e0-c938fafcd8ee\3bd2f106-2b7a-45c5-b9e0-c938fafcd8ee.jsonl'
$n = 0
Get-Content $jsonlPath -Encoding UTF8 | ForEach-Object {
  $n++
  if ($n -lt 872 -or $n -gt 873) { return }
  $obj = $_ | ConvertFrom-Json
  $ti = 0
  foreach ($c in @($obj.message.content)) {
    if ($c.type -ne 'tool_use') { continue }
    if ($c.name -ne 'StrReplace' -and $c.name -ne 'Write') { continue }
    $p = [string]$c.input.path
    $ol = if ($c.input.old_string) { $c.input.old_string.Length } else { 0 }
    $nl = if ($c.input.new_string) { $c.input.new_string.Length } else { 0 }
    $wc = if ($c.input.contents) { $c.input.contents.Length } else { 0 }
    Write-Output "L${n} tool#$ti name=$($c.name) path=$p oldLen=$ol newLen=$nl contentsLen=$wc"
    $ti++
  }
}
