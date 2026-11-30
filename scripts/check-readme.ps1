$ErrorActionPreference = "Stop"
Push-Location (Join-Path $PSScriptRoot "..")
try {
    python "scripts/check-readme.py"
    if ($LASTEXITCODE -ne 0) { throw "check-readme failed (exit code $LASTEXITCODE)." }
}
finally {
    Pop-Location
}
