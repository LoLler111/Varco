# Crea publish\Varco.exe: un unico file che fa da setup, icona, servizio e agent.
# Non serve installare .NET sui PC: il runtime è incluso nel file.
#   powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
#   -Version 1.2.3 per una versione diversa da quella in Directory.Build.props (lo usa scripts\release.ps1).
#   -Unix crea anche varco-linux-x64, varco-linux-arm64, varco-macos-arm64 e varco-macos-x64 (agent e riga di comando).
param([string]$Output = (Join-Path $PSScriptRoot '..\publish'), [string]$Version, [switch]$Unix)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')

if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
$extra = @()
if ($Version) { $extra += "-p:Version=$Version" }
dotnet publish (Join-Path $root 'src\Varco.App\Varco.App.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -o $Output -nologo -v q @extra
if ($LASTEXITCODE -ne 0) { throw 'Publish fallito' }

if ($Unix) {
    foreach ($rid in 'linux-x64', 'linux-arm64', 'osx-arm64', 'osx-x64') {
        $tmp = Join-Path $Output "tmp-$rid"
        dotnet publish (Join-Path $root 'src\Varco.Unix\Varco.Unix.csproj') -c Release -r $rid --self-contained true `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
            -p:DebugType=None -o $tmp -nologo -v q @extra
        if ($LASTEXITCODE -ne 0) { throw "Publish fallito ($rid)" }
        Move-Item (Join-Path $tmp 'varco') (Join-Path $Output ('varco-' + $rid.Replace('osx', 'macos')))
        Remove-Item $tmp -Recurse -Force
    }
    Write-Host "Pronti anche gli eseguibili per Linux e macOS (varco-*)."
}

$exe = Join-Path (Resolve-Path $Output).Path 'Varco.exe'
Write-Host ("Pronto: {0} ({1:N0} MB)" -f $exe, ((Get-Item $exe).Length / 1MB))
Write-Host "Copialo su ogni PC e aprilo con un doppio clic."
