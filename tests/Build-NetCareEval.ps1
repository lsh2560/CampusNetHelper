# Builds tests\output\NetCareEval.exe (offline scoring of NetCare on recorded scenarios).
param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'output'), [string]$Test = 'NetCareEval')
$ErrorActionPreference = 'Stop'
$base = Split-Path -Parent $PSScriptRoot
[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$antdui = Join-Path $base 'lib\AntdUI.2.3.0\AntdUI.dll'
Copy-Item -LiteralPath $antdui -Destination $OutputDirectory -Force
# Every app source except the installer and the icon tool.
$sources = Get-ChildItem -LiteralPath $base -Filter *.cs | Where-Object { $_.Name -notin 'Installer.cs', 'IconMaker.cs' } | ForEach-Object { $_.FullName }
$extra = @(); if ($Test -eq 'FlickerVerify') { $extra += Join-Path $PSScriptRoot 'ScreenRecorder.cs' }
& $compiler /nologo /target:exe /codepage:65001 "/main:$Test" ('/win32manifest:' + (Join-Path $base 'app.manifest')) ("/out:" + (Join-Path $OutputDirectory "$Test.exe")) "/reference:$antdui" /reference:System.Data.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Security.dll /reference:System.Web.Extensions.dll /reference:System.Numerics.dll $sources $extra (Join-Path $PSScriptRoot "$Test.cs")
if ($LASTEXITCODE -ne 0) { throw "$Test build failed" }
