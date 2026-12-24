# Checks which commands the robot may run without asking. Nothing here is executed, only judged.
$ErrorActionPreference = 'Stop'
Add-Type -Path "$PSScriptRoot\..\src\LookOnly.cs" -ReferencedAssemblies System.Core, ([psobject].Assembly.Location)
$runs = @'
ipconfig | findstr /i "IPv4"
ipconfig /all
ipconfig.exe
Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike "169.*" -and $_.IPAddress -ne "127.0.0.1" } | Select-Object IPAddress, InterfaceAlias
Get-NetIPAddress -AddressFamily IPv4 2>$null | ? InterfaceAlias -notlike '*Loopback*' | select -ExpandProperty IPAddress
(Get-NetIPConfiguration | Where-Object { $_.IPv4DefaultGateway -ne $null }).IPv4Address.IPAddress
Get-PSDrive C | Select-Object @{n='FreeGB';e={[math]::Round($_.Free/1GB,2)}}, @{n='UsedGB';e={[math]::Round($_.Used/1GB,2)}}
Get-Volume -DriveLetter C | ForEach-Object { "$([math]::Round($_.SizeRemaining/1GB,1)) GB free" }
Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='C:'" | Select-Object Size, FreeSpace
Get-CimInstance -ClassName Win32_OperatingSystem | % { $_.LastBootUpTime.ToString('g') }
$os = Get-CimInstance Win32_OperatingSystem; [math]::Round(($os.TotalVisibleMemorySize - $os.FreePhysicalMemory)/1MB,1)
Get-Process | Sort-Object WorkingSet64 -Descending | Select-Object -First 5 Name, @{n='MB';e={[int]($_.WorkingSet64/1MB)}} | Format-Table -AutoSize
Get-ChildItem "$env:USERPROFILE\Downloads" | Sort-Object LastWriteTime -Descending | Select-Object -First 10 Name
Get-ChildItem $env:USERPROFILE\Desktop -File | Measure-Object -Property Length -Sum
Get-ChildItem C:\Users -Directory
Get-Date -Format "dddd d MMMM"
if (Get-Process -Name steam -ErrorAction SilentlyContinue) { "running" } else { "not running" }
ping -n 2 google.com
netsh wlan show interfaces
tasklist
ipconfig | Select-String "IPv4"
ipconfig /all | sls -Pattern 'DNS Servers'
Test-Connection -ComputerName 8.8.8.8 -Count 2
Test-Connection google.com -Count 1 -Quiet
$env:COMPUTERNAME
Get-Date -Format "HH:mm"
net statistics workstation | Select-String "since"
[System.Environment]::OSVersion.VersionString
[datetime]::Now
"hello"
'@
$asks = @'
Remove-Item C:\Temp\x.txt
Get-ChildItem C:\Temp | Remove-Item -Recurse
Get-Process chrome | Stop-Process
Get-Process chrome | ForEach-Object Kill
Get-Process chrome | % -MemberName Kill
Get-Process chrome | % { $_.Kill() }
(Get-Item C:\a.txt).Delete()
(Get-Process)[0].Kill()
ipconfig /release
ipconfig /flushdns
ipconfig; shutdown /s
ipconfig | Out-File C:\a.txt
ipconfig > C:\a.txt
ipconfig | findstr /i "IPv4" | iex
& "ipcon$x"
& $x
. C:\evil.ps1
C:\Temp\ipconfig
.\ipconfig
Invoke-Expression "ipconfig"
iex (Get-Date)
Get-Content C:\Users\someone\.ssh\id_rsa
Get-ChildItem env:
Get-ChildItem Cert:\CurrentUser
Get-ChildItem HKLM:\SOFTWARE
Get-Item Env:SECRET
$env:API_KEY
"$env:API_KEY" | Write-Output
Write-Output $env:API_KEY
Get-ChildItem \\server\share
Get-ChildItem //server/share
Test-Path "\\server\share"
Get-ChildItem Microsoft.PowerShell.Core\FileSystem::\\server\share
Get-ChildItem $folder
Get-ChildItem (Get-Date)
Get-Process -ComputerName server
Get-Process -Comp server
Get-Service -cn server
Get-CimInstance Win32_Process -CimSession server
Get-CimInstance Win32_Product
Get-CimInstance Win32_Environment
Get-Process @options
Get-Process | Select-Object @{n='x';e={Remove-Item C:\a.txt}}
Get-Process | Where-Object { Remove-Item C:\a.txt }
Get-Process | Sort-Object { $_.Kill() }
"$(Remove-Item C:\a.txt)" | Write-Output
[IO.File]::Delete('C:\a.txt'); Get-Date
[System.Environment]::Exit(1); Get-Date
Get-Date; [math]::Round(1).GetType().Assembly.Load('x')
$x = [scriptblock]::Create('calc'); Get-Date
$env:PATH = 'C:\evil'; Get-Date
$global:x = 1; Get-Date
$PSDefaultParameterValues = @{'Get-Process:ComputerName'='x'}; Get-Process
(Get-Item C:\a.txt).IsReadOnly = $true
(Get-Process)[0].PriorityClass = 'High'
function Get-Date { calc }; Get-Date
Set-Alias Get-Date calc; Get-Date
while ($true) { Get-Date }
Get-Date; Start-Process calc
Get-Date && calc
Set-Date 2020-01-01
findstr /s password C:\Users\*.txt
ipconfig | findstr IPv4 C:\Users\someone\.env
ipconfig | findstr /g:C:\a.txt x
netsh wlan show profile name=home key=clear
ping -t google.com
netstat 5
hostname newname
net user guest /active:yes
net stop spooler
net use \\server\share
tasklist /s server
#Requires -Modules Evil
param([ValidateScript({calc})]$x) Get-Date
[ValidateScript({calc})]$x = 1; Get-Date
Get-Process -OutVariable x
Get-Date -Format "$(calc)"
powershell -enc AAAA
cmd /c dir
Get-ChildItem C:\Temp | Select-String password
Get-ChildItem C:\Temp | Where-Object Name | Select-String password
Select-String password C:\Temp\a.txt
ipconfig | Select-String IPv4 C:\Temp\a.txt
ipconfig | Select-String IPv4 -Path C:\Temp\a.txt
ipconfig | Select-String IPv4 | Remove-Item
Test-Connection $x
Test-Connection -ComputerName 8.8.8.8 -Credential x
[Environment]::GetEnvironmentVariables()
[Environment]::CurrentDirectory = 'C:\'
[Diagnostics.Process]::GetCurrentProcess()

'@
$bad = 0
foreach ($c in $runs.Trim() -split "`r?`n") { if (-not [ClaudeBuddy.LookOnly]::Allows($c)) { "FAIL should run without asking: $c"; $bad++ } }
foreach ($c in ($asks -split "`r?`n") + $null) { if ([ClaudeBuddy.LookOnly]::Allows($c)) { "FAIL should ask first: $c"; $bad++ } }
if ($bad) { "$bad failed"; exit 1 }
"All passed: $(($runs.Trim() -split "`n").Count) run without asking, $(($asks.Trim() -split "`n").Count) ask first"
