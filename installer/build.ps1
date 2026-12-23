<#
Builds the installer of Tangerpop in publish\Tangerpop-<version>-setup.exe or, with -Store, the package of the
Microsoft Store in publish\Tangerpop-<version>.msix. The Store signs the package, so it cannot be installed directly.
Needs Windows and the .NET 10 SDK. Uses the Inno Setup installed, 7 or 6 (tested with 6.7.3), or downloads
the 7 from NuGet the first time when there is none.
The version is the <Version> of ChineseView.csproj.
#>
param([switch]$Store)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$innoVersion = '7.1.1'
# Change it together with the version.
$innoHash = '116cc1548c861f2f9bb9aef9b3017ed834e49804b6435853a8b6ba2e8f76ba67'
$toolsVersion = '10.0.28000.3231'
$toolsHash = '8a4264ae5b6294fbe74718f954fe276a5ee88c0df2b2483a6e5f53ce2be963d0'
$root = Split-Path $PSScriptRoot
$publish = Join-Path $root 'publish'
$app = Join-Path $publish 'app'
$inno = Join-Path $root "obj/inno-$innoVersion"
$folders = $env:ProgramFiles, ${env:ProgramFiles(x86)}, "$env:LOCALAPPDATA\Programs"
$compiler = 7, 6 | ForEach-Object { foreach ($folder in $folders) { "$folder\Inno Setup $_\ISCC.exe" } } |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $compiler) { $compiler = Join-Path $inno 'tools/ISCC.exe' }

function Get-Tool($name, $version, $hash, $folder) {
    $package = "$folder.zip"
    New-Item (Split-Path $folder) -ItemType Directory -Force | Out-Null
    Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/$name/$version/$name.$version.nupkg" -OutFile $package
    if ((Get-FileHash $package -Algorithm SHA256).Hash -ne $hash) {
        Remove-Item $package
        throw "The download of $name is not the expected one."
    }
    Expand-Archive $package $folder -Force
    Remove-Item $package
}

if (Test-Path $app) { Remove-Item $app -Recurse -Force }
# With its own folder, it does not touch the copy in bin, which may be open.
dotnet publish (Join-Path $root 'ChineseView.csproj') -c Release --self-contained true -p:DebugType=none "-p:OutputPath=$publish/build/" -o $app
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

if ($Store) {
    $sdk = Join-Path $root "obj/sdk-tools-$toolsVersion"
    if (-not (Test-Path $sdk)) { Get-Tool 'microsoft.windows.sdk.buildtools' $toolsVersion $toolsHash $sdk }
    $tools = Get-ChildItem "$sdk/bin/*/x64" | Select-Object -First 1
    $version = ([xml](Get-Content (Join-Path $root 'ChineseView.csproj') -Raw)).Project.PropertyGroup.Version | Where-Object { $_ }
    Copy-Item "$PSScriptRoot/store/*" $app -Recurse
    $manifest = "$app/AppxManifest.xml"
    # The Store does not accept versions that start with 0, so its packages are one ahead: 0.9.0 is 1.9.0.0.
    $major, $rest = "$version" -split '\.', 2
    $xml = [xml](Get-Content $manifest -Raw)
    $xml.Package.Identity.Version = "$([int]$major + 1).$rest.0"
    $xml.Save($manifest)
    $config = Join-Path $publish 'priconfig.xml'
    & "$tools/makepri.exe" createconfig /cf $config /dq en /pv 10.0.0 /o | Out-Null
    # Without this, the images of the scales 200 and 400 go to other .pri files, which only work in a bundle.
    $xml = [xml](Get-Content $config -Raw)
    $xml.resources.RemoveChild($xml.resources.SelectSingleNode('packaging')) | Out-Null
    $xml.Save($config)
    & "$tools/makepri.exe" new /pr "$PSScriptRoot/store" /cf $config /mn $manifest /of "$app/resources.pri" /o | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The images of the package could not be prepared.' }
    $msix = Join-Path $publish "Tangerpop-$version.msix"
    & "$tools/makeappx.exe" pack /d $app /p $msix /o | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The package could not be created.' }
    Get-Item $msix | Select-Object Name, Length
    return
}

if (-not (Test-Path $compiler)) { Get-Tool 'tools.innosetup' $innoVersion $innoHash $inno }

& $compiler /Q "/DSourceDir=$app" "/DOutputDir=$publish" (Join-Path $PSScriptRoot 'Tangerpop.iss')
if ($LASTEXITCODE -ne 0) { throw 'The installer could not be created.' }
Get-Item (Join-Path $publish 'Tangerpop-*-setup.exe') | Select-Object Name, Length
