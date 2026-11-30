param([switch]$Test)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
if (!$msbuild) { throw 'MSBuild with .NET Framework 4.8 desktop build tools is required.' }
$metadata = Get-ChildItem (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/UnionMetadata') -Directory |
    Where-Object { $_.Name -match '^10\.' } | Sort-Object { [version]$_.Name } -Descending |
    ForEach-Object { Join-Path $_.FullName 'Windows.winmd' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (!$metadata) { throw 'Windows 10 or 11 SDK metadata is required.' }
& $msbuild (Join-Path $root 'src/NearCharge/NearCharge.csproj') /nologo /v:minimal /p:Configuration=Release "/p:SdkMetadata=$metadata"
if ($LASTEXITCODE) { throw "Build failed: $LASTEXITCODE" }
$exe = Join-Path $root 'src/NearCharge/bin/Release/NearCharge.exe'
if ($Test) {
    & (Join-Path $root 'tests/verify.ps1') -Executable $exe
}
$release = Join-Path $root 'dist/NearCharge'
$null = New-Item -ItemType Directory -Force -Path $release
Copy-Item -LiteralPath $exe -Destination $release -Force
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $release -Force
$zip = Join-Path $root 'dist/NearCharge-0.2.1-win-x64.zip'
# Explicit allowlist keeps local cache and preferences out of the distributable.
Compress-Archive -LiteralPath (Join-Path $release 'NearCharge.exe'),(Join-Path $release 'README.md') -DestinationPath $zip -Force
$digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
Set-Content -LiteralPath ($zip + '.sha256') -Value ($digest + '  ' + [IO.Path]::GetFileName($zip)) -Encoding ascii
Write-Output "Portable executable: $release\NearCharge.exe"
Write-Output "Archive SHA256: $digest"
