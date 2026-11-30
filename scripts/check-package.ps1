param([string]$PackageDirectory = "artifacts")
$ErrorActionPreference = "Stop"
Push-Location (Join-Path $PSScriptRoot "..")
try {
    python "scripts/check-package.py" $PackageDirectory
    if ($LASTEXITCODE -ne 0) { throw "check-package failed (exit code $LASTEXITCODE)." }
}
finally {
    Pop-Location
}
