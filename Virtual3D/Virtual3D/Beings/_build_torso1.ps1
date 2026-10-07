# Regenerates Beings/Male Human/torso1.chunk and its PBR pngs.
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$proj = Join-Path $env:TEMP "v3d-torso1gen"
New-Item -ItemType Directory -Force -Path $proj | Out-Null
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0-windows10.0.19041.0</TargetFramework>
    <ImplicitUsings>disable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <UseWindowsForms>true</UseWindowsForms>
  </PropertyGroup>
</Project>
'@ | Set-Content -Path (Join-Path $proj "Torso1Gen.csproj") -Encoding utf8
@'
class Program
{
    static void Main(string[] args)
    {
        Torso1Gen.Build(args[0]);
    }
}
'@ | Set-Content -Path (Join-Path $proj "Program.cs") -Encoding utf8
Copy-Item (Join-Path $root "_torso1gen.cs") (Join-Path $proj "Torso1GenImpl.cs") -Force
$outDir = Join-Path $root "Male Human"
dotnet run --project (Join-Path $proj "Torso1Gen.csproj") -c Release -- $outDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
