# Builds dist\Kanzume.exe with the C# compiler that ships with Windows. Nothing to install.
# -Test builds the version used by tests\test.ps1, which only touches dummy files.
param([switch]$Test, [string]$Out = "$PSScriptRoot\dist\Kanzume.exe")
$ErrorActionPreference = 'Stop'
$csc = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$icon = "$PSScriptRoot\assets\Kanzume.ico"
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$options = '/nologo', '/target:winexe', '/optimize+', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll',
    '/r:Microsoft.CSharp.dll', '/r:System.Core.dll', "/win32icon:$icon", "/resource:$icon,app.ico", "/out:$Out"
if ($Test) { $options += '/define:TEST' }
& $csc $options "$PSScriptRoot\src\Kanzume.cs"
if ($LASTEXITCODE) { throw 'Build failed.' }
Write-Host "Built $Out"
