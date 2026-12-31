$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$cargo = Get-Command cargo.exe -ErrorAction SilentlyContinue
if ($cargo) {
    $cargo = $cargo.Source
} else {
    $toolsDir = Join-Path $root 'build\rust-tools'
    $cargo = Join-Path $toolsDir 'cargo\bin\cargo.exe'
    if (!(Test-Path -LiteralPath $cargo)) {
        throw 'Cargo is required. Install stable Rust for x86_64-pc-windows-msvc or provide the project-local toolchain in build\rust-tools.'
    }
    $env:CARGO_HOME = Join-Path $toolsDir 'cargo'
    $env:RUSTUP_HOME = Join-Path $toolsDir 'toolchains'
}
$rustTarget = Join-Path $root 'build\rust-browser'
$env:RUSTFLAGS = '-C target-feature=+crt-static'
$manifest = "$root\browser\Cargo.toml"
& $cargo build --locked --offline --release --target x86_64-pc-windows-msvc --target-dir $rustTarget --manifest-path $manifest
if ($LASTEXITCODE -ne 0) { throw 'Rust media browser compilation failed' }
$rustRelease = "$rustTarget\x86_64-pc-windows-msvc\release"
Copy-Item -LiteralPath "$rustRelease\quickmpv_browser.dll","$rustRelease\QuickMPV-Browser.exe" -Destination "$root\portable" -Force
$rustc = Join-Path (Split-Path -Parent $cargo) 'rustc.exe'
$rustSysroot = & $rustc --print sysroot --target x86_64-pc-windows-msvc
if ($LASTEXITCODE -ne 0) { throw 'Could not locate the Rust standard library notices' }
Copy-Item -LiteralPath "$rustSysroot\share\doc\rust\COPYRIGHT-library.html" -Destination "$root\portable\licenses\Rust-COPYRIGHT-library.html" -Force
$metadata = & $cargo metadata --format-version 1 --offline --locked --filter-platform x86_64-pc-windows-msvc --manifest-path $manifest
if ($LASTEXITCODE -ne 0) { throw 'Could not locate the Rust dependency notices' }
$packages = $metadata | ConvertFrom-Json
$resolved = @($packages.resolve.nodes | ForEach-Object id)
$notices = foreach ($package in ($packages.packages | Sort-Object name, version)) {
    if (!$package.source -or $package.id -notin $resolved) { continue }
    "$($package.name) $($package.version) | $($package.license) | $($package.repository)"
    $folder = Split-Path -Parent $package.manifest_path
    $licenses = Get-ChildItem -LiteralPath $folder -File -Recurse | Where-Object {
        $_.Name -match '^(LICENSE|LICENCE|COPYING|NOTICE|COPYRIGHT|OFL|LICENSES)(\b|_)'
    }
    foreach ($license in $licenses) {
        $license.FullName.Substring($folder.Length + 1)
        Get-Content -LiteralPath $license.FullName -Raw
    }
    ''
}
$notices | Set-Content -LiteralPath "$root\portable\licenses\Rust-browser-dependencies.txt" -Encoding UTF8
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$framework\csc.exe" /nologo /target:winexe /platform:x64 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll `
    "/reference:$framework\WPF\UIAutomationProvider.dll" "/reference:$framework\WPF\UIAutomationTypes.dll" `
    "/win32icon:$root\portable\QuickMPV.ico" "/win32manifest:$root\src\QuickMPV.manifest" "/out:$root\portable\QuickMPV.exe" `
    "$root\src\Launcher.cs" "$root\src\AccessibleControls.cs" "$root\src\MediaBrowser.cs" "$root\src\NativeBrowser.cs" "$root\src\BrowserScrollRail.cs" "$root\src\BrowserThumbnailCache.cs" "$root\src\CacheStorage.cs" "$root\src\PlayerPalette.cs" "$root\src\QuickPreview.cs" "$root\src\WindowsFolderPicker.cs" "$root\src\ShellIdentity.cs" "$root\src\Version.cs"
if ($LASTEXITCODE -ne 0) { throw 'Launcher compilation failed' }
Write-Output 'Built portable\QuickMPV.exe'
