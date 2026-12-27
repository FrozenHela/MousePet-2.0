$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$publish = Join-Path $root 'dist/windows'
$zip = Join-Path $root 'dist/MousePet-Windows-x64.zip'
dotnet publish "$PSScriptRoot/CatCursor.csproj" -c Release -o $publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
Compress-Archive -LiteralPath "$publish/MousePet.exe","$root/LICENSE","$root/README.md","$PSScriptRoot/致谢表.txt" -DestinationPath $zip -Force
Get-FileHash -LiteralPath $zip -Algorithm SHA256