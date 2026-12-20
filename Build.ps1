param([string]$Version, [switch]$PrepareOnly)

$ErrorActionPreference = "Stop"
$ProjectRoot = $PSScriptRoot
$BuildsPath = [IO.Path]::GetFullPath((Join-Path $ProjectRoot "builds"))
$OutputPath = [IO.Path]::GetFullPath((Join-Path $BuildsPath "Sequence"))
$CargoPath = Join-Path $env:USERPROFILE ".cargo\bin\cargo.exe"
$FfmpegCachePath = Join-Path $BuildsPath "cache\ffmpeg"
$BuildProperties = [xml](Get-Content (Join-Path $ProjectRoot "Directory.Build.props") -Raw)
$BuildVersion = if ($Version) { $Version.TrimStart("v") } else { [string]$BuildProperties.Project.PropertyGroup.Version }

if ($BuildVersion -notmatch '^\d+\.\d+\.\d+([-.][0-9A-Za-z.-]+)?$') {
    throw "Version '$BuildVersion' is not a valid release version."
}

if (-not $OutputPath.StartsWith("$BuildsPath$([IO.Path]::DirectorySeparatorChar)", [StringComparison]::OrdinalIgnoreCase)) {
    throw "The build output resolved outside the builds folder."
}

if (-not (Test-Path $CargoPath)) {
    throw "Rust was not found. Install rustup from https://rustup.rs and run this script again."
}

$FfmpegPath = Get-Command ffmpeg.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $FfmpegPath) {
    $FfmpegPath = Get-ChildItem (Join-Path $env:LOCALAPPDATA "Microsoft\WinGet\Packages") -Filter ffmpeg.exe -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
}

if (-not $FfmpegPath) {
    $PreviousFfmpegPath = Join-Path $OutputPath "tools\ffmpeg.exe"
    if (Test-Path $PreviousFfmpegPath) {
        New-Item -ItemType Directory -Force -Path $FfmpegCachePath | Out-Null
        Copy-Item $PreviousFfmpegPath $FfmpegCachePath -Force
        $PreviousFfprobePath = Join-Path $OutputPath "tools\ffprobe.exe"
        if (Test-Path $PreviousFfprobePath) {
            Copy-Item $PreviousFfprobePath $FfmpegCachePath -Force
        }
    }
}

if (-not $FfmpegPath) {
    $FfmpegPath = Join-Path $FfmpegCachePath "ffmpeg.exe"
}

function Invoke-Download([string]$Url, [string]$OutFile) {
    for ($Attempt = 1; ; $Attempt++) {
        try {
            Invoke-WebRequest $Url -OutFile $OutFile -UseBasicParsing
            return
        }
        catch {
            if ($Attempt -ge 3) {
                throw
            }

            Start-Sleep -Seconds (10 * $Attempt)
        }
    }
}

if (-not (Test-Path $FfmpegPath)) {
    $DownloadPath = Join-Path $env:TEMP "SequenceFfmpeg-$([Guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Force -Path $DownloadPath | Out-Null
    try {
        $ArchivePath = Join-Path $DownloadPath "ffmpeg.zip"
        $HashPath = Join-Path $DownloadPath "ffmpeg.zip.sha256"
        try {
            Invoke-Download "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip" $ArchivePath
            Invoke-Download "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip.sha256" $HashPath
            $ExpectedHash = ((Get-Content $HashPath -Raw).Trim() -split "\s+")[0]
        }
        catch {
            Write-Host "gyan.dev didn't answer ($($_.Exception.Message)), using its GitHub mirror"
            $Release = Invoke-RestMethod "https://api.github.com/repos/GyanD/codexffmpeg/releases/latest"
            $Asset = $Release.assets | Where-Object { $_.name -like "*-essentials_build.zip" } | Select-Object -First 1
            if (-not $Asset -or -not $Asset.digest) {
                throw "The GitHub mirror has no essentials build with a published hash."
            }

            Invoke-Download $Asset.browser_download_url $ArchivePath
            $ExpectedHash = $Asset.digest -replace "^sha256:", ""
        }

        $ActualHash = (Get-FileHash $ArchivePath -Algorithm SHA256).Hash
        if ($ActualHash -ne $ExpectedHash) {
            throw "The downloaded FFmpeg archive did not match its published SHA-256 hash."
        }

        Expand-Archive $ArchivePath -DestinationPath $DownloadPath
        $DownloadedFfmpegPath = Get-ChildItem $DownloadPath -Filter ffmpeg.exe -Recurse | Select-Object -First 1 -ExpandProperty FullName
        $DownloadedFfprobePath = Join-Path (Split-Path $DownloadedFfmpegPath) "ffprobe.exe"
        New-Item -ItemType Directory -Force -Path $FfmpegCachePath | Out-Null
        Copy-Item $DownloadedFfmpegPath $FfmpegPath -Force
        Copy-Item $DownloadedFfprobePath $FfmpegCachePath -Force
    }
    finally {
        Remove-Item -LiteralPath $DownloadPath -Recurse -Force
    }
}

$VideoLibraryPath = Join-Path $BuildsPath "cache\flyleaf-ffmpeg"
if (-not (Test-Path (Join-Path $VideoLibraryPath "avcodec-63.dll"))) {
    $DownloadPath = Join-Path $env:TEMP "SequenceFlyleaf-$([Guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Force -Path $DownloadPath | Out-Null
    try {
        $ArchivePath = Join-Path $DownloadPath "ffmpeg.zip"
        Invoke-Download "https://github.com/SuRGeoNix/FFmpeg/releases/download/flyleaf-20261122/ffmpeg-flyleaf-53b08558ea-win64-lgpl-shared.zip" $ArchivePath
        if ((Get-FileHash $ArchivePath -Algorithm SHA256).Hash -ne "1AE79CBE67C969CB0BC8547DE2DF22DE023BC7727A67A176BA1D65B851CDE826") {
            throw "The downloaded video libraries did not match their pinned SHA-256 hash."
        }

        New-Item -ItemType Directory -Force -Path $VideoLibraryPath | Out-Null
        Expand-Archive $ArchivePath -DestinationPath $VideoLibraryPath -Force
    }
    finally {
        Remove-Item -LiteralPath $DownloadPath -Recurse -Force
    }
}

if ($PrepareOnly) {
    if ($env:GITHUB_ENV) {
        "SEQUENCE_FFMPEG=$FfmpegPath" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
    }

    Write-Host "FFmpeg: $FfmpegPath"
    return
}

if (Test-Path -LiteralPath $OutputPath) {
    Remove-Item -LiteralPath $OutputPath -Recurse -Force
}

& $CargoPath build --release --manifest-path (Join-Path $ProjectRoot "Cargo.toml")
if ($LASTEXITCODE -ne 0) {
    throw "The Rust media core did not build."
}

dotnet publish (Join-Path $ProjectRoot "src\Sequence.App\Sequence.App.csproj") `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    -p:Version=$BuildVersion `
    --output $OutputPath
if ($LASTEXITCODE -ne 0) {
    throw "The desktop app did not publish."
}

Copy-Item (Join-Path $ProjectRoot "target\release\sequence_media_core.dll") $OutputPath -Force
Copy-Item (Join-Path $ProjectRoot "THIRD_PARTY_NOTICES.md") $OutputPath -Force
Copy-Item (Join-Path $ProjectRoot "LICENSE") (Join-Path $OutputPath "LICENSE.txt") -Force
New-Item -ItemType Directory -Force -Path (Join-Path $OutputPath "plugins") | Out-Null
dotnet build (Join-Path $ProjectRoot "plugins\McpServer\McpServer.csproj") --configuration Release -p:Version=$BuildVersion
if ($LASTEXITCODE -ne 0) {
    throw "The MCP plugin did not build."
}

$McpPath = Join-Path $OutputPath "plugins\McpServer"
New-Item -ItemType Directory -Force -Path $McpPath | Out-Null
Copy-Item (Join-Path $ProjectRoot "plugins\McpServer\bin\Release\net10.0\McpServer.dll") $McpPath -Force
$ExtrasPath = Join-Path $OutputPath "extras"
New-Item -ItemType Directory -Force -Path $ExtrasPath | Out-Null
Copy-Item (Join-Path $McpPath "McpServer.dll") $ExtrasPath -Force
Copy-Item (Join-Path $OutputPath "Models\rnnoise-sh.rnnn") $ExtrasPath -Force

$ToolsPath = Join-Path $OutputPath "tools"
New-Item -ItemType Directory -Force -Path $ToolsPath | Out-Null
Copy-Item $FfmpegPath $ToolsPath -Force
$FfprobePath = Join-Path (Split-Path $FfmpegPath) "ffprobe.exe"
if (Test-Path $FfprobePath) {
    Copy-Item $FfprobePath $ToolsPath -Force
}

$InnoCandidates = @(
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
)
$InnoPath = $InnoCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($InnoPath) {
    & $InnoPath "/DAppVersion=$BuildVersion" (Join-Path $ProjectRoot "installer\Sequence.iss")
    if ($LASTEXITCODE -ne 0) {
        throw "The setup wizard did not compile."
    }
}

Write-Host "Portable build: $OutputPath\Sequence.exe"
if (Test-Path (Join-Path $ProjectRoot "builds\SequenceSetup.exe")) {
    Write-Host "Setup wizard: $(Join-Path $ProjectRoot 'builds\SequenceSetup.exe')"
}

