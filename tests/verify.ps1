param([Parameter(Mandatory=$true)][string]$Executable)
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$testDir = Join-Path $project ('artifacts/portable smoke/' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $testDir -Force
$app = Join-Path $testDir 'NearCharge.exe'
Copy-Item -LiteralPath $Executable -Destination $app
$compiler = Join-Path $env:WinDir 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.8'
$refs = @('WindowsBase','PresentationFramework','PresentationCore','System.Xaml') | ForEach-Object { '/r:' + (Join-Path $framework ($_+'.dll')) }
$runner = Join-Path $testDir 'Verify.exe'
& $compiler /nologo /platform:x64 /codepage:65001 "/out:$runner" "/r:$app" @refs (Join-Path $PSScriptRoot 'Verify.cs') (Join-Path $PSScriptRoot 'WechatPriceChecks.cs')
if ($LASTEXITCODE) { throw 'Test compilation failed' }
& $runner
if ($LASTEXITCODE) { throw 'Regression checks failed' }
# Exercise the packaged entry point using only the OS runtime.
$proc = Start-Process -FilePath $app -WorkingDirectory $testDir -PassThru -WindowStyle Hidden
try {
    $limit = (Get-Date).AddSeconds(35)
    do {
        Start-Sleep -Milliseconds 150
        $proc.Refresh()
        if ($proc.HasExited) { throw "Portable app exited early: $($proc.ExitCode)" }
    } until ($proc.MainWindowHandle -ne 0 -or (Get-Date) -gt $limit)
    if ($proc.MainWindowHandle -eq 0) { throw 'No main window detected' }
    if (!$proc.CloseMainWindow() -or !$proc.WaitForExit(8000) -or $proc.ExitCode -ne 0) { throw 'Portable app did not close normally' }
    Write-Output 'PASS: standalone portable launch and close'
} finally {
    if (!$proc.HasExited) { $proc.Kill() }
    $proc.Dispose()
}
