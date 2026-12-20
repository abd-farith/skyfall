<#
.SYNOPSIS
  Builds a Skyfall release: a self-contained win-x64 publish, packed by Velopack into an installer and update packages.

.EXAMPLE
  .\build\pack.ps1 -Version 0.2.0
  .\build\pack.ps1 -Version 0.2.1 -Output D:\test\Releases   # a second pack into the same folder adds a delta package

.NOTES
  Used both locally and by .github/workflows/release.yml. Needs the .NET 10 SDK; vpk comes from the repo's
  tool manifest (.config/dotnet-tools.json), pinned to the same version as the Velopack package in Skyfall.App.
  Output: SkyfallApp-win-Setup.exe, SkyfallApp-<version>-full.nupkg (and -delta.nupkg), releases.win.json,
  assets.win.json, RELEASES.
  The pack id is "SkyfallApp", not "Skyfall": Velopack installs to %LocalAppData%\<packId> and deletes that folder on
  uninstall, and %LocalAppData%\Skyfall holds the user's settings, history and speech models.
#>
param(
    [Parameter(Mandatory)] [string] $Version,
    [string] $Output = "artifacts\Releases",
    # signtool parameters, e.g. '/fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f cert.pfx /p ...'. Unsigned when empty.
    [string] $SignParams = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    $publish = Join-Path $root "artifacts\publish"
    if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

    dotnet publish src\Skyfall.App\Skyfall.App.csproj -c Release -r win-x64 --self-contained `
        "-p:Version=$Version" -o $publish -nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

    dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw "dotnet tool restore failed" }

    $pack = @(
        "pack",
        "--packId", "SkyfallApp",
        "--packVersion", $Version,
        "--packDir", $publish,
        "--runtime", "win-x64",
        "--channel", "win",
        "--mainExe", "Skyfall.exe",
        "--packTitle", "Skyfall",
        "--packAuthors", "Skyfall",
        "--icon", (Join-Path $root "src\Skyfall.App\Assets\skyfall.ico"),
        "--shortcuts", "StartMenuRoot",
        "--noPortable",
        "--outputDir", $Output
    )
    if ($SignParams) { $pack += @("--signParams", $SignParams) }

    dotnet vpk @pack
    if ($LASTEXITCODE -ne 0) { throw "vpk pack failed" }

    Get-ChildItem $Output | Select-Object Name, @{ n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
}
finally {
    Pop-Location
}
