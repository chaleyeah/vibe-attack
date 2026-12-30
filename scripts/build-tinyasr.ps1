param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$TinyAsrCommit = 'c2e03f26442ab2e4b9e14c3919a85eede2f86d84'
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Split-Path -Parent $ScriptDir
$OutDir = Join-Path $RepoRoot 'native\win-x64'
$OutLib = Join-Path $OutDir 'tinyasr.dll'

if ((Test-Path $OutLib) -and (-not $Force)) {
    Write-Host "tinyasr.dll already exists at $OutLib (pass -Force to rebuild)."
    exit 0
}

$TmpDir = Join-Path ([System.IO.Path]::GetTempPath()) "tinyasr-build-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force -Path $TmpDir | Out-Null

try {
    $SrcDir = Join-Path $TmpDir 'tinyasr'
    Write-Host "Fetching dkaraush/tinyasr source (sparse, no models) @ $TinyAsrCommit..."
    git clone --filter=blob:none --no-checkout https://github.com/dkaraush/tinyasr.git $SrcDir
    if ($LASTEXITCODE -ne 0) { throw "git clone failed with exit code $LASTEXITCODE" }

    Push-Location $SrcDir
    try {
        git sparse-checkout set --no-cone Cargo.toml LICENSE README.md /include/ /src/
        if ($LASTEXITCODE -ne 0) { throw "git sparse-checkout failed with exit code $LASTEXITCODE" }

        git checkout --detach $TinyAsrCommit
        if ($LASTEXITCODE -ne 0) { throw "git checkout failed with exit code $LASTEXITCODE" }

        Write-Host 'Building tinyasr.dll (release, c-api, cdylib)...'
        cargo rustc --release --features c-api --crate-type cdylib
        if ($LASTEXITCODE -ne 0) { throw "cargo rustc failed with exit code $LASTEXITCODE" }
    }
    finally {
        Pop-Location
    }

    $BuiltDll = Join-Path $SrcDir 'target\release\tinyasr.dll'
    if (-not (Test-Path $BuiltDll)) {
        throw "Expected native binary not found at $BuiltDll"
    }

    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    Copy-Item -Path $BuiltDll -Destination $OutLib -Force
    Get-Item $OutLib | Select-Object FullName, Length | Format-List
}
finally {
    if (Test-Path $TmpDir) {
        Remove-Item -Path $TmpDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
