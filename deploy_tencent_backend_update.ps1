param(
    [string]$Host = "101.35.20.156",
    [string]$User = "ubuntu",
    [string]$RemoteRoot = "/opt/desktop-ai/app",
    [string]$ServiceName = "desktop-ai-backend",
    [switch]$SkipRestart
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path

$files = @(
    "Python/backend_server.py",
    "Python/runtime_context.py",
    "Python/runtime_store.py",
    "Python/character_profiles.json",
    "Python/task_profiles.json",
    "Python/bundles.json"
)

Write-Host "Uploading backend files to $User@$Host ..."
foreach ($relativePath in $files) {
    $localPath = Join-Path $repoRoot $relativePath
    if (-not (Test-Path -LiteralPath $localPath)) {
        throw "Missing local file: $relativePath"
    }

    $remotePath = "$User@${Host}:$RemoteRoot/$relativePath"
    Write-Host "  -> $relativePath"
    & scp $localPath $remotePath
}

$pythonFiles = "Python/backend_server.py Python/runtime_context.py Python/runtime_store.py"
$healthChecks = @(
    "curl -fsS http://127.0.0.1:9876/health",
    "curl -fsS http://127.0.0.1:9876/character/profiles",
    "curl -fsS http://127.0.0.1:9876/task/profiles",
    "curl -fsS http://127.0.0.1:9876/bundles"
) -join " && "

$restartCommand = if ($SkipRestart) {
    "echo 'Skip service restart by request.'"
} else {
    "sudo systemctl restart $ServiceName"
}

$remoteCommand = @"
set -e
cd $RemoteRoot
source .venv/bin/activate
python3 -m py_compile $pythonFiles
$restartCommand
sleep 2
$healthChecks
"@

Write-Host "Running remote validation on $Host ..."
& ssh -t "$User@$Host" "bash -lc '$remoteCommand'"

Write-Host ""
Write-Host "Backend update finished."
Write-Host "If /tts still fails, check your CloudStudio IndexTTS workspace status."
