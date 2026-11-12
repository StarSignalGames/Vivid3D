[CmdletBinding()]
param(
    [string]$ShaderDirectory = (Join-Path $PSScriptRoot '..\VirtualEngine\ShadersVK')
)

$ErrorActionPreference = 'Stop'
$logPath = Join-Path $PSScriptRoot 'shader-compile.log'
Set-Content -Path $logPath -Value ("Vulkan shader build started {0:O}`r`n" -f [DateTime]::UtcNow)

function Write-ShaderLog([string]$message) {
    Add-Content -Path $logPath -Value $message
    Write-Host $message
}

function Resolve-GlslangValidator {
    if ($env:VULKAN_SDK) {
        $candidate = Join-Path $env:VULKAN_SDK 'Bin\glslangValidator.exe'
        if (Test-Path $candidate) { return $candidate }
    }

    $sdkRoot = 'C:\VulkanSDK'
    if (Test-Path $sdkRoot) {
        $candidate = Get-ChildItem -Path $sdkRoot -Directory |
            Sort-Object { [version]$_.Name } -Descending |
            ForEach-Object { Join-Path $_.FullName 'Bin\glslangValidator.exe' } |
            Where-Object { Test-Path $_ } |
            Select-Object -First 1
        if ($candidate) { return $candidate }
    }

    $fromPath = Get-Command glslangValidator.exe -ErrorAction SilentlyContinue
    if ($fromPath) { return $fromPath.Source }

    throw 'glslangValidator.exe was not found. Install the Vulkan SDK or set VULKAN_SDK.'
}

try {
    $shaderDir = [IO.Path]::GetFullPath($ShaderDirectory)
    if (-not (Test-Path $shaderDir)) {
        throw "Vulkan shader directory does not exist: $shaderDir"
    }

    $compiler = Resolve-GlslangValidator
    Write-ShaderLog "[ShadersVK] Compiler: $compiler"
    $extensions = @('.vert', '.frag', '.comp', '.rgen', '.rchit', '.rmiss', '.rahit', '.rint', '.task', '.mesh')
    $sources = Get-ChildItem -Path $shaderDir -File |
        Where-Object {
            $extensions -contains $_.Extension.ToLowerInvariant() -and
            $_.BaseName -notlike '*_template'
        } |
        Sort-Object Name

    $compiled = 0
    $failedShaders = [System.Collections.Generic.List[string]]::new()
    foreach ($source in $sources) {
        $output = Join-Path $source.DirectoryName ($source.Name + '.spv')
        Write-ShaderLog "[ShadersVK] $($source.Name) -> $([IO.Path]::GetFileName($output))"
        $compilerOutput = & $compiler '--target-env' 'spirv1.6' "-I$shaderDir" '-V' $source.FullName '-o' $output 2>&1
        if ($compilerOutput) {
            $compilerOutput | ForEach-Object { Add-Content -Path $logPath -Value $_ }
        }
        if ($LASTEXITCODE -ne 0) {
            $failedShaders.Add("$($source.FullName) (exit $LASTEXITCODE)")
            continue
        }
        $compiled++

        # Lean deferred omits the pixel march; also emit the fat volumetric variant.
        if ($source.Name -eq 'deferred_light_clustered.frag') {
            $volOut = Join-Path $source.DirectoryName 'deferred_light_clustered_vol.frag.spv'
            Write-ShaderLog "[ShadersVK] $($source.Name) -DVOLUMETRIC_PIXEL_MARCH=1 -> deferred_light_clustered_vol.frag.spv"
            $volOutput = & $compiler '--target-env' 'spirv1.6' "-I$shaderDir" '-DVOLUMETRIC_PIXEL_MARCH=1' '-V' $source.FullName '-o' $volOut 2>&1
            if ($volOutput) {
                $volOutput | ForEach-Object { Add-Content -Path $logPath -Value $_ }
            }
            if ($LASTEXITCODE -ne 0) {
                $failedShaders.Add("$($source.FullName) volumetric variant (exit $LASTEXITCODE)")
            } else {
                $compiled++
            }
        }

        # Lean skybox omits froxel 5×5 upsample; vol variant composites shafts on sky.
        if ($source.Name -eq 'skybox.frag') {
            $volOut = Join-Path $source.DirectoryName 'skybox_vol.frag.spv'
            Write-ShaderLog "[ShadersVK] $($source.Name) -DVOLUMETRIC_SKYBOX=1 -> skybox_vol.frag.spv"
            $volOutput = & $compiler '--target-env' 'spirv1.6' "-I$shaderDir" '-DVOLUMETRIC_SKYBOX=1' '-V' $source.FullName '-o' $volOut 2>&1
            if ($volOutput) {
                $volOutput | ForEach-Object { Add-Content -Path $logPath -Value $_ }
            }
            if ($LASTEXITCODE -ne 0) {
                $failedShaders.Add("$($source.FullName) volumetric variant (exit $LASTEXITCODE)")
            } else {
                $compiled++
            }
        }
    }

    Write-ShaderLog "[ShadersVK] Compiled $compiled shader(s) with $compiler"
    if ($failedShaders.Count -gt 0) {
        throw ("Shader compilation failed for:`r`n - " + ($failedShaders -join "`r`n - "))
    }
}
catch {
    $message = "[ShadersVK] FAILED: $($_.Exception.Message)"
    Add-Content -Path $logPath -Value $message
    Write-Error "$message See $logPath"
    exit 1
}
