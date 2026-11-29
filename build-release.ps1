param([string]$DotNet = 'dotnet.exe', [switch]$IncludePlaceholderImages, [string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dotnetPath = Get-Command -Name $DotNet -CommandType Application -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty Source
if (!$dotnetPath -or !(Test-Path -LiteralPath $dotnetPath -PathType Leaf)) {
    throw "Could not find the .NET SDK executable: $DotNet"
}
$dotnetDirectory = Split-Path -Parent $dotnetPath
$cache = Join-Path $root 'build/release-cache'
$output = if ($OutputDirectory -and [IO.Path]::IsPathRooted($OutputDirectory)) { [IO.Path]::GetFullPath($OutputDirectory) }
    elseif ($OutputDirectory) { [IO.Path]::GetFullPath((Join-Path $root $OutputDirectory)) }
    elseif ($IncludePlaceholderImages) { Join-Path $root 'dist/review/win-x64' }
    else { Join-Path $root 'dist/win-x64' }
$staging = Join-Path $cache ([Guid]::NewGuid().ToString('N'))
$python = Join-Path $cache 'python-3.14.10-embed-amd64.zip'
$pythonHash = '90905e64a840557d8c1bc4f5b74db3d7ee85e3ffb217611cac1c7813acea4159'
$images = $IncludePlaceholderImages.IsPresent.ToString().ToLowerInvariant()

if ($IncludePlaceholderImages) {
    foreach ($file in 'gallery-1.png', 'gallery-3.png', 'gallery-4.png', 'store-6.png', 'store-10.png', 'store-11.png') {
        if (!(Test-Path -LiteralPath (Join-Path $root "local/monitor-images/$file") -PathType Leaf)) {
            throw "The concept build requires local/monitor-images/$file."
        }
    }
}

$null = New-Item -ItemType Directory -Path $staging, $output -Force
if (!(Test-Path -LiteralPath $python) -or (Get-FileHash -LiteralPath $python -Algorithm SHA256).Hash -ne $pythonHash) {
    Invoke-WebRequest -UseBasicParsing -Uri 'https://www.python.org/ftp/python/3.14.10/python-3.14.10-embed-amd64.zip' -OutFile $python
    if ((Get-FileHash -LiteralPath $python -Algorithm SHA256).Hash -ne $pythonHash) {
        throw 'The Python runtime archive failed SHA-256 verification.'
    }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$worker = Join-Path $staging 'worker'
[IO.Compression.ZipFile]::ExtractToDirectory($python, $worker)
$workerFiles = @('ui/bridge.py', 'controls.py', 'msi_usb.py', 'profiles.py', 'advanced.py', 'firmware.py', 'protocol-fields.json',
    'protocol-queries.json', 'protocol-behaviors.json')
foreach ($file in $workerFiles) {
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $worker
}

$licenses = Join-Path $worker 'licenses'
$null = New-Item -ItemType Directory -Path $licenses
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $licenses 'OpenMonitorControl.txt')
Copy-Item -LiteralPath (Join-Path $worker 'LICENSE.txt') -Destination (Join-Path $licenses 'Python.txt')
Copy-Item -LiteralPath (Join-Path $dotnetDirectory 'LICENSE.txt') -Destination (Join-Path $licenses 'DotNet.txt')
Copy-Item -LiteralPath (Join-Path $dotnetDirectory 'ThirdPartyNotices.txt') -Destination (Join-Path $licenses 'DotNetThirdPartyNotices.txt')

$bundle = Join-Path $staging 'worker.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($worker, $bundle)
$publish = Join-Path $staging 'publish'
$project = Join-Path $root 'ui/MonitorControl.csproj'
& $dotnetPath publish $project --configuration Release --runtime win-x64 --self-contained true --output $publish `
    '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:EnableCompressionInSingleFile=true' `
    '-p:DebugType=embedded' '-p:RuntimeFrameworkVersion=10.0.15' `
    '-p:RestoreSources=https://api.nuget.org/v3/index.json' "-p:ReleaseWorkerArchive=$bundle" "-p:IncludePlaceholderImages=$images"
if ($LASTEXITCODE -ne 0) {
    throw 'The standalone Windows build failed.'
}

$files = @(Get-ChildItem -LiteralPath $publish -Force)
if ($files.Count -ne 1 -or $files[0].Name -ne 'MonitorControl.exe') {
    throw 'The release build produced unexpected sidecar files.'
}
$package = Join-Path $output 'MonitorControl.exe'
Move-Item -LiteralPath $files[0].FullName -Destination $package -Force
Get-FileHash -LiteralPath $package -Algorithm SHA256
