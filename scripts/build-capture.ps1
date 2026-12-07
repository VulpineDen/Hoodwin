param([Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$hoodwinRoot = Split-Path -Parent $PSScriptRoot
$nativeOutput = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $nativeOutput | Out-Null
$programFilesX86 = [Environment]::GetFolderPath('ProgramFilesX86')
$vswhere = Join-Path $programFilesX86 'Microsoft Visual Studio/Installer/vswhere.exe'
$vsRoot = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vsRoot) { throw 'MSVC x64 tools are required.' }
$vcRoot = Get-ChildItem (Join-Path $vsRoot 'VC/Tools/MSVC') -Directory | Sort-Object Name -Descending | Select-Object -First 1
$sdkRoot = if ($env:WindowsSdkDir) { $env:WindowsSdkDir } else { Join-Path $programFilesX86 'Windows Kits/10' }
$sdkVersion = Get-ChildItem (Join-Path $sdkRoot 'Include') -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'um/d3d11.h') } | Sort-Object Name -Descending | Select-Object -First 1
$compiler = Join-Path $vcRoot.FullName 'bin/Hostx64/x64/cl.exe'
$nativeArgs = @('/nologo','/std:c++17','/EHsc','/W4','/WX','/O2','/MD','/LD','/DUNICODE','/D_UNICODE','/DNOMINMAX',
    ('/I' + (Join-Path $vcRoot.FullName 'include')))
foreach ($part in @('ucrt','shared','um','winrt')) { $nativeArgs += '/I' + (Join-Path $sdkVersion.FullName $part) }
$nativeArgs += @((Join-Path $hoodwinRoot 'src/Hoodwin/Capture/Native/Capture.cpp'), ('/Fo' + (Join-Path $nativeOutput 'Capture.obj')),
    '/link', ('/OUT:' + (Join-Path $nativeOutput 'HdrCaptureNative.dll')),('/IMPLIB:' + (Join-Path $nativeOutput 'HdrCaptureNative.lib')),
    ('/LIBPATH:' + (Join-Path $vcRoot.FullName 'lib/x64')))
foreach ($part in @('ucrt','um')) { $nativeArgs += '/LIBPATH:' + (Join-Path $sdkRoot ('Lib/' + $sdkVersion.Name + '/' + $part + '/x64')) }
$nativeArgs += @('d3d11.lib','dxgi.lib','user32.lib','d2d1.lib','dxguid.lib')
& $compiler @nativeArgs
if ($LASTEXITCODE -ne 0) { throw 'Native HDR capture build failed.' }
