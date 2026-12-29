#requires -Version 7.5
[CmdletBinding()]
param([string] $Kit, [string] $KitPackages = $env:NUGET_PACKAGES)
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
if (!$Kit) { $Kit = Join-Path (Split-Path $project) 'SetupKit' }
$Kit = (Resolve-Path -LiteralPath $Kit).Path
$gitOptions = @('-c',"safe.directory=$($Kit.Replace('\','/'))",'-C',$Kit)
$pin = '8aeef2cb82f70af366003f725ca6726e10db7fa0'
if ((git @gitOptions rev-parse HEAD) -ne $pin) { throw 'Review the SetupKit revision before packaging.' }
if (!$KitPackages) { $KitPackages = Join-Path $HOME '.nuget\packages' }
$KitPackages = (Resolve-Path -LiteralPath $KitPackages).Path
$artifacts = Join-Path $project 'artifacts'
$feed = (Resolve-Path -LiteralPath "$artifacts\local-feed").Path
$work = (New-Item -ItemType Directory "$artifacts\live-$([guid]::NewGuid().ToString('N').Substring(0,8))").FullName
Write-Host "Building in $work"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_HOME = "$artifacts\dotnet"
$env:NUGET_PACKAGES = "$artifacts\packages"
$env:NUGET_HTTP_CACHE_PATH = "$artifacts\http"
$env:NUGET_SCRATCH = "$artifacts\scratch"
$env:TEMP = $env:TMP = (New-Item -ItemType Directory "$work\temp").FullName
$app = (New-Item -ItemType Directory "$work\app").FullName
$output = (New-Item -ItemType Directory "$work\feed").FullName
$src = (New-Item -ItemType Directory "$work\src").FullName
New-Item -ItemType Directory "$src\Terminal","$src\ui" | Out-Null
foreach ($file in 'Switchover.csproj','Switchover.ico','Program.cs','BrowserWindow.cs','MainWindow.cs',
    'AccountManager.cs','Connections.cs','CodexInstall.cs','CodexServer.cs','Terminal\switch-codex.csproj',
    'Terminal\Program.cs','ui\app.js','ui\index.html','ui\live.js','ui\styles.css') {
    Copy-Item -LiteralPath "$project\$file" -Destination "$src\$file"
}
$version = ([xml](Get-Content "$src\Switchover.csproj" -Raw)).Project.PropertyGroup.Version
dotnet restore "$src\Switchover.csproj" -r win-x64 --source $feed --packages $env:NUGET_PACKAGES -p:SelfContained=true -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Restore failed. Check the local .NET runtime and WebView2 packages.' }
dotnet publish "$src\Switchover.csproj" -c Release -r win-x64 --self-contained true --no-restore -p:DebugType=None -p:DebugSymbols=false "-p:Version=$version" -o $app
if ($LASTEXITCODE) { throw 'Publish failed.' }
foreach ($name in 'LICENSE','NOTICE') {
    Copy-Item "$env:NUGET_PACKAGES\microsoft.web.webview2\1.0.4402.50\$name.txt" "$app\WebView2-$name.txt"
}
foreach ($required in 'Switchover.exe','switch-codex.exe','switch-codex.dll','switch-codex.deps.json',
    'System.Private.CoreLib.dll','hostfxr.dll','WebView2Loader.dll','ui\index.html','ui\app.js','ui\live.js','ui\styles.css') {
    if (!(Test-Path -LiteralPath "$app\$required" -PathType Leaf)) { throw "Missing $required" }
}
foreach ($name in 'Switchover','switch-codex') {
    $options = (Get-Content "$app\$name.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions
    if (!$options.includedFrameworks) { throw "$name must be self-contained." }
}
$invalid = Get-ChildItem -LiteralPath $app -Recurse -Force |
    Where-Object { $_.Name -match '^(Profiles|WebView|preferences\.json|auth\.json|\.env.*)$|\.(cmd|ps1|pdb|key|pem|p8|p12|pfx|flag|version|dpapi|local\.json|db|sqlite|log)$' }
if ($invalid) { throw 'Unexpected files in the application folder.' }

# Build a clean copy of the pinned kit. With updates off, suppress its otherwise
# unconditional updater Run entry and first-install scheduler process.
$kitCopy = "$work\kit"
git @gitOptions archive --format=zip "--output=$work\kit.zip" $pin build src schema
if ($LASTEXITCODE) { throw 'Could not export SetupKit.' }
[IO.Compression.ZipFile]::ExtractToDirectory("$work\kit.zip",$kitCopy)
function Set-SchedulerGuard([string]$file,[string]$original,[string]$guarded) {
    $path = "$kitCopy\src\Setup.Engine\$file"
    $source = [IO.File]::ReadAllText($path)
    if (!$source.Contains($original)) { throw "Review scheduling in $file." }
    [IO.File]::WriteAllText($path,$source.Replace($original,$guarded))
}
Set-SchedulerGuard 'Shell.cs' 'Startup(".Update","schedule");' 'if (state.Mode!="off") Startup(".Update","schedule");'
Set-SchedulerGuard 'Lifecycle.cs' 'if (first) Shell.Start(Launcher,"schedule");' 'if (first && db.Mode!="off") Shell.Start(Launcher,"schedule");'
$buildOptions = @('-c','Release','--source',$KitPackages,'-p:NuGetAudit=false','--nologo','-v:q')
dotnet build "$kitCopy\src\Setup.UI" --artifacts-path "$kitCopy\artifacts\ui" @buildOptions
if ($LASTEXITCODE) { throw 'SetupKit UI build failed.' }
Copy-Item "$kitCopy\artifacts\ui\bin\Setup.UI\release\Setup.UI.dll" "$kitCopy\artifacts\Setup.UI.dll"
foreach ($component in 'build\ThemeCheck','src\Setup.Command','src\Setup.Engine') {
    dotnet build "$kitCopy\$component" @buildOptions
    if ($LASTEXITCODE) { throw "Build failed for $component." }
}
Copy-Item "$src\Switchover.ico" $work
$settings = "$work\settings.json"
@{
    id='Switchover.Live'
    name='Switchover Live'
    version=$version
    exe='Switchover.exe'
    folder='./app'
    feed='./feed'
    channel='stable'
    mode='off'
    hours=24
    healthSeconds=30
    rollout=100
    minimumVersion=$version
    notes='Manage your connected accounts for new Codex sessions.'
    language='en'
    accent='#1D7A46'
    icon='./Switchover.ico'
    dataFolders=@('%LOCALAPPDATA%\Switchover.Live')
    setup=@{options=@(
        @{id='startMenu'; on=$true; show=$true}
        @{id='desktop'; on=$false; show=$true}
        @{id='startWithWindows'; on=$false; show=$false}
        @{id='openAfter'; on=$true; show=$true}
    )}
    texts=@{en=@{tagline='Manage accounts for new Codex sessions.'}}
    codeSigning=$false
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $settings -Encoding utf8
$signer = [Security.Cryptography.RSA]::Create(3072)
try {
    & "$kitCopy\build\pack.ps1" $settings $output -Signer $signer
} finally { $signer.Dispose() }
$installer = "$artifacts\Switchover-Live-$version-Setup.exe"
$standalone = "$artifacts\Switchover-Live-$version"
if (Test-Path -LiteralPath $standalone) {
    $standalone = "$work\Switchover-Live-$version"
    $installer = "$work\Switchover-Live-$version-Setup.exe"
}
Copy-Item -LiteralPath $app -Destination $standalone -Recurse
Write-Host "Standalone app $standalone\Switchover.exe"
Copy-Item -LiteralPath "$output\Setup.exe" -Destination $installer
Get-FileHash -LiteralPath $installer | Format-List
