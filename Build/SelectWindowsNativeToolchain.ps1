#Requires -Version 7.5

param([switch] $InstallLlvm)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$repository = Split-Path $PSScriptRoot -Parent
$profilePath = Join-Path $repository 'src/providers/cgal/TedToolkit.CppBindings.Cgal.Generator/Resources/epick-windows-v2.json'
$profile = Get-Content -LiteralPath $profilePath -Raw | ConvertFrom-Json
$toolset = $profile.toolchain.msvc
$cmakeVersion = cmake --version | Select-Object -First 1
if ($cmakeVersion -cne "cmake version $($profile.toolchain.cmake)") {
    throw "The Windows native profiles require CMake $($profile.toolchain.cmake). Found '$cmakeVersion'."
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$installations = & $vswhere -products '*' -version '[18.0,19.0)' `
    -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -format json | ConvertFrom-Json
$installation = $installations | Where-Object {
    Test-Path -LiteralPath (Join-Path $_.installationPath "VC/Tools/MSVC/$toolset/bin/Hostx64/x64/cl.exe") -PathType Leaf
} | Select-Object -First 1
if (-not $installation) {
    throw "The Windows native profiles require MSVC toolset $toolset in Visual Studio 2026. Install it side by side or update and verify the locked profiles."
}

$env:CPPBINDINGS_MSVC_TOOLSET = $toolset
$env:VCToolsInstallDir = Join-Path $installation.installationPath "VC/Tools/MSVC/$toolset"
$env:VCPKG_VISUAL_STUDIO_PATH = $installation.installationPath
Write-Output "Selected MSVC $toolset and CMake $($profile.toolchain.cmake)."

if ($InstallLlvm) {
    [xml] $packages = Get-Content -LiteralPath (Join-Path $repository 'Directory.Packages.props') -Raw
    $llvmVersion = ($packages.Project.ItemGroup.PackageVersion | Where-Object Include -EQ 'ClangSharp').Version
    $llvmRoot = Join-Path $env:RUNNER_TOOL_CACHE "cppbindings-llvm/$llvmVersion"
    $llvmBin = Join-Path $llvmRoot 'bin'
    $clang = Join-Path $llvmBin 'clang++.exe'
    if (-not (Test-Path -LiteralPath $clang -PathType Leaf)) {
        New-Item -Path $llvmRoot -ItemType Directory -Force | Out-Null
        $installer = Join-Path $llvmRoot "LLVM-$llvmVersion-win64.exe"
        $uri = "https://github.com/llvm/llvm-project/releases/download/llvmorg-$llvmVersion/LLVM-$llvmVersion-win64.exe"
        try {
            Invoke-WebRequest -Uri $uri -OutFile $installer
            $expectedHash = '16E5709785FEF73C854646241C4A92C5CD574318D1B33C63330DD7721903E55C'
            if ((Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash -cne $expectedHash) {
                throw "The LLVM $llvmVersion installer does not match the locked SHA-256."
            }
            $setup = Start-Process -FilePath $installer -ArgumentList '/S', "/D=$llvmRoot" `
                -WindowStyle Hidden -Wait -PassThru
            if ($setup.ExitCode -ne 0) { throw "LLVM setup exited with code $($setup.ExitCode)." }
        }
        finally {
            if (Test-Path -LiteralPath $installer) { Remove-Item -LiteralPath $installer }
        }
    }

    $clangVersion = & $clang --version | Select-Object -First 1
    if ($clangVersion -notmatch ('^clang version ' + [regex]::Escape($llvmVersion) + '(?:\s|$)')) {
        throw "Expected Clang $llvmVersion to match the bundled parser. Found '$clangVersion'."
    }
    Write-Output $clangVersion
    $llvmBin | Out-File -LiteralPath $env:GITHUB_PATH -Encoding utf8 -Append
}

if ($env:GITHUB_ENV) {
    @(
        "CPPBINDINGS_MSVC_TOOLSET=$env:CPPBINDINGS_MSVC_TOOLSET"
        "VCToolsInstallDir=$env:VCToolsInstallDir"
        "VCPKG_VISUAL_STUDIO_PATH=$env:VCPKG_VISUAL_STUDIO_PATH"
    ) | Out-File -LiteralPath $env:GITHUB_ENV -Encoding utf8 -Append
}
