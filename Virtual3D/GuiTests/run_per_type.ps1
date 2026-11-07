# Runs each widget type's benchmarks in its own process, so one failing type cannot poison the others.
# Output per type: %TEMP%\pt\<Type>.txt. Summary: %TEMP%\pt\summary.txt. Completion marker: %TEMP%\pt\DONE.
param([int]$TimeoutSec = 180)

$exe = 'C:\GameProjects\Virtual3D\GuiTests\bin\Release\net11.0\GuiTests.exe'
$out = Join-Path $env:TEMP 'pt'
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $out | Out-Null

# Widget type names from the inventory test.
$inv = Join-Path $out 'inventory.txt'
$p = Start-Process -FilePath $exe -ArgumentList @('--bench', '--filter', 'Inventory') -RedirectStandardOutput $inv -PassThru -NoNewWindow
if (-not $p.WaitForExit(120000)) { Stop-Process -Id $p.Id -Force }
$names = Get-Content $inv | Where-Object { $_ -match '^\s+widget: ' } | ForEach-Object { ($_ -replace '^\s+widget:\s+', '').Split('.')[-1].Split('+')[-1] } | Sort-Object -Unique

$rows = @()
foreach ($n in $names) {
    $file = Join-Path $out ("$n.txt")
    $p = Start-Process -FilePath $exe -ArgumentList @('--bench', '--type', $n) -RedirectStandardOutput $file -PassThru -NoNewWindow
    $timedOut = -not $p.WaitForExit($TimeoutSec * 1000)
    if ($timedOut) { Stop-Process -Id $p.Id -Force }
    $text = Get-Content $file -ErrorAction SilentlyContinue
    $perItem = ($text | Where-Object { $_ -match 'per item:' } | ForEach-Object { ($_ -replace '.*per item:\s*([\d.]+) us.*', '$1') })
    $fails = ($text | Where-Object { $_ -match '^FAIL' }).Count
    $heavy = [bool]($text | Where-Object { $_ -match 'heavy: skipped' })
    $rows += [pscustomobject]@{
        Type = $n
        PerItemUs = ($perItem -join ' / ')
        Fails = $fails
        Heavy = $heavy
        TimedOut = $timedOut
    }
}

$rows | Format-Table -AutoSize | Out-String -Width 200 | Set-Content (Join-Path $out 'summary.txt')
'done' | Set-Content (Join-Path $out 'DONE')
