$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$framework\csc.exe" /nologo /target:winexe /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll `
    "/reference:$framework\WPF\UIAutomationProvider.dll" "/reference:$framework\WPF\UIAutomationTypes.dll" `
    "/win32icon:$root\portable\QuickMPV.ico" "/win32manifest:$root\src\QuickMPV.manifest" "/out:$root\portable\QuickMPV.exe" `
    "$root\src\Launcher.cs" "$root\src\AccessibleControls.cs" "$root\src\ShellIdentity.cs" "$root\src\Version.cs"
if ($LASTEXITCODE -ne 0) { throw 'Launcher compilation failed' }
Write-Output 'Built portable\QuickMPV.exe'
