# Builds WinRedline.exe, then dist\WinRedlineSetup.exe, with the compiler that ships with Windows (nothing to install).
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$common = '/nologo', '/codepage:65001', '/target:winexe', '/platform:x64', '/optimize+', "/win32icon:$PSScriptRoot\winredline.ico",
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll'

& $csc $common /r:System.Management.dll "/out:$PSScriptRoot\WinRedline.exe" "$PSScriptRoot\*.cs"
if ($LASTEXITCODE) { exit $LASTEXITCODE }

New-Item -ItemType Directory -Force "$PSScriptRoot\dist" | Out-Null
$files = @("/resource:$PSScriptRoot\WinRedline.exe,file:WinRedline.exe")
Get-ChildItem "$PSScriptRoot\lang\*.po" | ForEach-Object { $files += "/resource:$($_.FullName),file:lang\$($_.Name)" }
& $csc $common $files "/out:$PSScriptRoot\dist\WinRedlineSetup.exe" "$PSScriptRoot\setup\Setup.cs"
exit $LASTEXITCODE
