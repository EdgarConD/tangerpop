<#
Builds the installer of Tangerpop in publish\Tangerpop-<version>-setup.exe.
Needs Windows and the .NET 10 SDK. Uses the Inno Setup installed, 7 or 6 (tested with 6.7.3), or downloads
the 7 from NuGet the first time when there is none.
The version is the <Version> of ChineseView.csproj.
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$innoVersion = '7.1.1'
# Change it together with the version.
$innoHash = '116cc1548c861f2f9bb9aef9b3017ed834e49804b6435853a8b6ba2e8f76ba67'
$root = Split-Path $PSScriptRoot
$publish = Join-Path $root 'publish'
$app = Join-Path $publish 'app'
$inno = Join-Path $root "obj/inno-$innoVersion"
$folders = $env:ProgramFiles, ${env:ProgramFiles(x86)}, "$env:LOCALAPPDATA\Programs"
$compiler = 7, 6 | ForEach-Object { foreach ($folder in $folders) { "$folder\Inno Setup $_\ISCC.exe" } } |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $compiler) { $compiler = Join-Path $inno 'tools/ISCC.exe' }

if (Test-Path $app) { Remove-Item $app -Recurse -Force }
# With its own folder, it does not touch the copy in bin, which may be open.
dotnet publish (Join-Path $root 'ChineseView.csproj') -c Release --self-contained true -p:DebugType=none "-p:OutputPath=$publish/build/" -o $app
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

if (-not (Test-Path $compiler)) {
    $package = "$inno.zip"
    New-Item (Split-Path $inno) -ItemType Directory -Force | Out-Null
    Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/tools.innosetup/$innoVersion/tools.innosetup.$innoVersion.nupkg" -OutFile $package
    if ((Get-FileHash $package -Algorithm SHA256).Hash -ne $innoHash) {
        Remove-Item $package
        throw 'The download of Inno Setup is not the expected one.'
    }
    Expand-Archive $package $inno -Force
    Remove-Item $package
}

& $compiler /Q "/DSourceDir=$app" "/DOutputDir=$publish" (Join-Path $PSScriptRoot 'Tangerpop.iss')
if ($LASTEXITCODE -ne 0) { throw 'The installer could not be created.' }
Get-Item (Join-Path $publish 'Tangerpop-*-setup.exe') | Select-Object Name, Length
