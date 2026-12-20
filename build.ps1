# Builds nonand2_Trainer.exe and Nonand2TrainerBridge.dll into .\build with the C# compiler
# that ships with Windows (.NET Framework 4, C# 5). No SDK needed.
# The bridge is compiled against the game's bundled .NET 6 runtime and BepInEx, so the game
# folder must have BepInEx 6 (IL2CPP) installed:
#   .\build.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\nonand2'
param([string]$GameDir = 'C:\Program Files (x86)\Steam\steamapps\common\nonand2')
$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$src = $PSScriptRoot
$out = Join-Path $src 'build'
New-Item -ItemType Directory -Force $out | Out-Null

$net6 = Join-Path $GameDir 'dotnet'
$core = Join-Path $GameDir 'BepInEx\core'
if (-not (Test-Path (Join-Path $core 'BepInEx.Core.dll'))) { throw "BepInEx not found under $GameDir (pass -GameDir)." }

Write-Host '1. Compiling nonand2_Trainer.exe...'
$guiArgs = @('/nologo', '/optimize', '/platform:x64', '/target:winexe',
  '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
  "/out:$out\nonand2_Trainer.exe")
$icon = Join-Path $src 'trainer_icon.ico'          # optional: put your own icon here
if (Test-Path $icon) { $guiArgs += "/win32icon:$icon" }
& $csc $guiArgs "$src\Nonand2TrainerGui.cs" "$src\Nonand2TrainerUi.cs"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host '2. Compiling Nonand2TrainerBridge.dll...'
$refs = 'System.Private.CoreLib.dll', 'System.Runtime.dll', 'System.Runtime.InteropServices.dll',
  'System.ComponentModel.Primitives.dll', 'netstandard.dll', 'System.Console.dll', 'System.Collections.dll',
  'System.Diagnostics.Process.dll', 'System.IO.MemoryMappedFiles.dll', 'System.Runtime.Extensions.dll',
  'System.Threading.dll' | ForEach-Object { "/r:$net6\$_" }
$refs += 'BepInEx.Core.dll', 'BepInEx.Unity.Common.dll', 'BepInEx.Unity.IL2CPP.dll', 'Il2CppInterop.Runtime.dll', '0Harmony.dll' |
  ForEach-Object { "/r:$core\$_" }
& $csc /nologo /optimize /nostdlib /noconfig /nowarn:1701 /target:library $refs `
  "/out:$out\Nonand2TrainerBridge.dll" "$src\Nonand2TrainerBridge.cs"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Done: $out"
