# Builds ClaudeBuddy.exe with the C# compiler that ships with Windows. No downloads needed.
param([string]$OutDir = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
$net = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs = 'PresentationFramework', 'PresentationCore', 'WindowsBase' | ForEach-Object { "/r:$net\WPF\$_.dll" }
# Windows' own speech voices.
$refs += 'Windows.Foundation', 'Windows.Media', 'Windows.Storage' | ForEach-Object { "/r:$env:WINDIR\System32\WinMetadata\$_.winmd" }
$refs += 'System.Runtime', 'System.Runtime.InteropServices.WindowsRuntime', 'System.Xml', 'System.Xml.Linq' | ForEach-Object { "/r:$net\$_.dll" }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$src = 'Robot', 'Sessions', 'Voice', 'Links', 'Pc', 'Ahead', 'Eyes', 'LookOnly', 'Agent', 'WakeWord', 'Speech', 'Pointer', 'PromptPanel', 'Buddy' | ForEach-Object { Join-Path $PSScriptRoot "src\$_.cs" }
& "$net\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ "/out:$OutDir\ClaudeBuddy.exe" @refs "/r:$net\Microsoft.CSharp.dll" "/r:$net\System.Xaml.dll" "/r:$net\System.Web.Extensions.dll" "/r:$([psobject].Assembly.Location)" @src
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
'transcribe.py', 'listen.py' | ForEach-Object { Copy-Item (Join-Path $PSScriptRoot "src\$_") $OutDir -Force }
Write-Output "Built $OutDir\ClaudeBuddy.exe"
