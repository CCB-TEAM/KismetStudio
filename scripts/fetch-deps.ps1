# Requires Git. Keep source dependencies outside the app's compile and publish globs.
$ErrorActionPreference = 'Stop'
$root = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts/deps'
New-Item -ItemType Directory -Force -Path $root | Out-Null

function Get-PinnedDependency([string]$Name, [string]$Url, [string]$Revision) {
    $folder = Join-Path $root $Name
    if (Test-Path -LiteralPath $folder) {
        if (Test-Path -LiteralPath (Join-Path $folder '.git')) {
            $current = git -C $folder rev-parse HEAD
            if ($LASTEXITCODE -eq 0 -and $current -eq $Revision) {
                Write-Host "$Name already at $Revision"
                return
            }
        }
        throw "Existing directory $folder was left unchanged. Move it aside or supply a local dependency path to dotnet build."
    }
    git init --quiet $folder
    if ($LASTEXITCODE) { throw "Cannot initialize $Name" }
    git -C $folder fetch --quiet --depth=1 --no-tags $Url $Revision
    if ($LASTEXITCODE) { throw "Cannot fetch $Name at $Revision" }
    git -C $folder checkout --quiet --detach $Revision
    if ($LASTEXITCODE) { throw "Cannot check out $Name at $Revision" }
    Write-Host "$Name at $Revision"
}

Get-PinnedDependency 'CUE4Parse' 'https://github.com/FabianFG/CUE4Parse.git' 'a098f0b6f87372e95d42701216159961eb691948'
Get-PinnedDependency 'Psychokinesis' 'https://github.com/vekolyram/Psychokinesis.git' '44b9a1adb1f404b7b69b8a04f7b6f7a2b974e781'
