param([switch]$Dev, [string]$Out)
# Builds ClearDrive.exe with the C# compiler from Visual Studio Build Tools. No packages needed.
$ErrorActionPreference='Stop'; $here=$PSScriptRoot
$csc=Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft Visual Studio\2022\*\MSBuild\Current\Bin\Roslyn\csc.exe","$env:ProgramFiles\Microsoft Visual Studio\2022\*\MSBuild\Current\Bin\Roslyn\csc.exe" -EA SilentlyContinue | Select-Object -First 1
$fw="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
if(-not $Out){ $Out = if($Dev){"$here\bin\dev\ClearDrive.exe"}else{"$here\bin\ClearDrive.exe"} }
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
# The program asks for admin rights itself when it opens. The background check must start without them.
$level = 'asInvoker'
$man="$here\bin\app.$level.manifest"
(Get-Content "$here\app.manifest" -Raw).Replace('@LEVEL@',$level) | Out-File $man -Encoding utf8
$a=@('/nologo','/target:winexe','/platform:x64','/optimize+','/langversion:latest',"/lib:$fw,$fw\WPF","/win32manifest:$man","/out:$Out")
if(Test-Path "$here\ui\app.ico"){ $a+="/win32icon:$here\ui\app.ico" }
if($Dev){ $a+='/define:DEV' }
$a += 'PresentationFramework','PresentationCore','WindowsBase','System.Xaml','System.Web.Extensions','System.Xml.Linq','System.Xml','System.Core','System.Management','System.Windows.Forms','System.Drawing','Microsoft.CSharp' | % { "/r:$_.dll" }
Get-ChildItem "$here\ui" -Include *.xaml,*.ico -Recurse | % { $a+="/resource:$($_.FullName),$($_.Name)" }
$a += Get-ChildItem "$here\src\*.cs" | % FullName
& $csc.FullName $a; if($LASTEXITCODE){ throw "build failed" }
"built $Out ($([math]::Round((Get-Item $Out).Length/1KB)) KB)"
