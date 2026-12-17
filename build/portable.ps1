<#
.SYNOPSIS
  Builds the portable ZIP of Sagaro Verdict: the web app, the host, self-contained x64 and x86
  workers and the sample generator, published for win-x64. It needs no .NET install; it does
  need the WebView2 Runtime, which Windows 11 includes.

.DESCRIPTION
  Uses the same publish steps as build/package.ps1, but publishes the host unpackaged instead
  of as an MSIX, leaves out the symbol files and zips the folder. The release workflow
  (.github/workflows/release.yml) runs this script.

.PARAMETER Version
  The version to stamp into the binaries and the ZIP name. Defaults to the <Version> in
  Directory.Build.props.

.PARAMETER OutputDir
  Where the publish folders and the ZIP go. Defaults to artifacts/portable.

.PARAMETER SkipStartCheck
  Don't start the published app to check that its window and WebView come up.

.EXAMPLE
  ./build/portable.ps1
#>
param(
    [string]$Version,
    [string]$OutputDir,
    [string]$Configuration = 'Release',
    [switch]$SkipStartCheck
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version | Select-Object -First 1
}
if (-not $OutputDir) { $OutputDir = Join-Path $root 'artifacts/portable' }
$publish = Join-Path $OutputDir 'publish'
$app = Join-Path $OutputDir 'SagaroVerdict'
$zip = Join-Path $OutputDir "SagaroVerdict-$Version-win-x64-portable.zip"

function Step($text) { Write-Host "`n==> $text" -ForegroundColor Cyan }

Remove-Item -Recurse -Force $publish, $app, $zip -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $publish | Out-Null

Step 'Web app'
Push-Location (Join-Path $root 'web')
try {
    npm ci --no-audit --no-fund
    if ($LASTEXITCODE) { throw 'npm ci failed' }
    npm run build
    if ($LASTEXITCODE) { throw 'Web build failed' }
}
finally { Pop-Location }

Step 'Workers (self-contained, x64 and x86)'
foreach ($rid in 'win-x64', 'win-x86') {
    dotnet publish (Join-Path $root 'src/DumpDebugger.Worker') -c $Configuration -r $rid --self-contained `
        -p:Version=$Version -o (Join-Path $publish "workers/$rid") -nologo -v q
    if ($LASTEXITCODE) { throw "Worker publish failed ($rid)" }
}

Step 'Sample generator (self-contained)'
dotnet publish (Join-Path $root 'src/DumpDebugger.DumpGen') -c $Configuration -r win-x64 --self-contained `
    -p:Version=$Version -o (Join-Path $publish 'dumpgen') -nologo -v q
if ($LASTEXITCODE) { throw 'DumpGen publish failed' }

Step "Host (unpackaged, self-contained, win-x64, $Version)"
dotnet publish (Join-Path $root 'src/DumpDebugger.Host') -c $Configuration -r win-x64 -p:Platform=x64 --self-contained `
    -p:Version=$Version `
    -p:WorkerX64Dir="$publish\workers\win-x64" -p:WorkerX86Dir="$publish\workers\win-x86" -p:DumpGenDir="$publish\dumpgen" `
    -o $app -nologo -v q
if ($LASTEXITCODE) { throw 'Host publish failed' }

# The licence and the third-party notices go next to the exe.
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $app

# Symbols are a large share of the size and users don't need them; leave them out of the download.
Get-ChildItem $app -Recurse -Filter *.pdb | Remove-Item -Force

foreach ($required in 'DumpDebugger.Host.exe', 'DumpDebugger.Host.pri', 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'web/index.html', 'Workers/win-x64/DumpDebugger.Worker.exe',
    'Workers/win-x86/DumpDebugger.Worker.exe', 'Tools/DumpGen/DumpDebugger.DumpGen.exe') {
    if (-not (Test-Path (Join-Path $app $required))) { throw "$required is missing from the publish output" }
}

if (-not $SkipStartCheck) {
    # Start the published exe with a scratch data folder and wait until its WebView answers on the DevTools port.
    # Catches a publish that leaves out what the window needs (it once crashed on start without its PRI).
    Step 'Start check'
    $port = 9400 + (Get-Random -Maximum 500)
    $data = Join-Path ([IO.Path]::GetTempPath()) "sagaro-verdict-start-check-$PID"
    $previous = $env:SAGARO_VERDICT_DATA_ROOT
    $env:SAGARO_VERDICT_DATA_ROOT = $data
    try { $proc = Start-Process (Join-Path $app 'DumpDebugger.Host.exe') -ArgumentList '--cdp', $port -PassThru }
    finally { $env:SAGARO_VERDICT_DATA_ROOT = $previous }
    $deadline = (Get-Date).AddSeconds(90)
    $ok = $false
    $exit = $null
    while ((Get-Date) -lt $deadline -and -not $proc.HasExited) {
        try { $ok = (Invoke-WebRequest "http://127.0.0.1:$port/json/version" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200 } catch { }
        if ($ok) { break }
        Start-Sleep -Milliseconds 500
    }
    if ($proc.HasExited) { $exit = $proc.ExitCode } else { Stop-Process -Id $proc.Id -Force; $proc.WaitForExit(10000) | Out-Null }
    # Best effort: WebView2's child processes can still be deleting files in the scratch folder as we walk it,
    # and a vanished file is a terminating error in Remove-Item even with SilentlyContinue.
    for ($attempt = 0; $attempt -lt 5 -and (Test-Path $data); $attempt++) {
        try { Remove-Item -Recurse -Force $data -ErrorAction Stop } catch { Start-Sleep -Milliseconds 500 }
    }
    if (-not $ok) {
        if ($null -ne $exit) { throw ('The published app exited on start (exit code 0x{0:x8}).' -f $exit) }
        throw "The published app didn't open its WebView within 90 seconds."
    }
    Write-Host 'The published app started and its WebView answered.'
}

Step 'ZIP'
Compress-Archive -Path $app -DestinationPath $zip -CompressionLevel Optimal
$size = (Get-Item $zip).Length
Write-Host "`nPortable ZIP: $zip ($([math]::Round($size / 1MB, 1)) MB)"
if ($env:GITHUB_OUTPUT) {
    "zip=$zip" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8
    "name=$([IO.Path]::GetFileName($zip))" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8
}
