$ErrorActionPreference = "Stop"

$projectPath = Join-Path $PSScriptRoot "desktop\Nova.Desktop\Nova.Desktop.csproj"
$buildScript = Join-Path $PSScriptRoot "build-exe.ps1"
[xml]$project = Get-Content -LiteralPath $projectPath -Raw
$version = [string]$project.Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "Die NOVA-Version konnte nicht aus Nova.Desktop.csproj gelesen werden."
}

$dist = Join-Path $PSScriptRoot "dist"
$output = Join-Path $dist "NOVA-Desktop-v$version-offline-parts"
$qualityModelName = "Qwen3.8-2B-Q8_0.gguf"
$smallModelNames = @(
    "Qwen3-0.6B-Q4_K_M.gguf",
    "SmolVLM2-500M-Video-Instruct-Q4_K_M.gguf",
    "SmolVLM2-500M-Video-Instruct-mmproj-f16.gguf",
    "SmolVLM2-256M-Video-Instruct-Q4_K_M.gguf",
    "mmproj-SmolVLM2-256M-Video-Instruct-Q8_0.gguf"
)
$speechModelName = "vosk-model-small-de-0.15"
$speechArchiveName = "$speechModelName.zip"
$speechModelUrl = "https://alphacephei.com/vosk/models/$speechArchiveName"
$maxReleaseAssetBytes = 2L * 1024 * 1024 * 1024
$maxSpeechModelArchiveBytes = 80L * 1024 * 1024
$maxSpeechModelExpandedBytes = 200L * 1024 * 1024

if (Test-Path -LiteralPath $output) {
    throw "Die Ausgabe existiert bereits: $output. Benenne sie vor einem neuen Paketlauf um."
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET SDK 8 oder neuer wurde nicht gefunden."
}

& $buildScript
if (-not $?) {
    throw "Der NOVA-Build ist fehlgeschlagen."
}

$requiredFiles = @(
    (Join-Path $dist "NOVA.exe"),
    (Join-Path $PSScriptRoot "Install-NOVA.ps1"),
    (Join-Path $PSScriptRoot "Install-NOVA.cmd"),
    (Join-Path $PSScriptRoot ".env.example"),
    (Join-Path $PSScriptRoot "README.md"),
    (Join-Path $dist "WpfMath-LICENSE.txt"),
    (Join-Path $dist "WpfMath-FONT-LICENSES.md"),
    (Join-Path $dist "THIRD-PARTY-NOTICES.md")
) + @(
    (Join-Path $PSScriptRoot "compatibility\CoderToolchains.json")
) + ($smallModelNames + $qualityModelName | ForEach-Object {
    Join-Path (Join-Path $dist "models") $_
})

foreach ($file in $requiredFiles) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
        throw "Erforderliche Paketdatei fehlt: $file"
    }
}

$toolchainManifestPath = Join-Path $PSScriptRoot "compatibility\CoderToolchains.json"
$toolchainManifest = Get-Content -LiteralPath $toolchainManifestPath -Raw | ConvertFrom-Json
$expectedOptionalToolchains = @(
    @{ Key = "rust"; WingetId = "Rustlang.Rustup"; Publisher = "The Rust Programming Language" },
    @{ Key = "go"; WingetId = "GoLang.Go"; Publisher = "https://go.dev" },
    @{ Key = "wix"; WingetId = "WiXToolset.WiXToolset"; Publisher = ".NET Foundation" },
    @{ Key = "inno_setup"; WingetId = "JRSoftware.InnoSetup"; Publisher = "jrsoftware.org" }
)
if ($toolchainManifest.schemaVersion -ne 1 -or $toolchainManifest.toolchains.Count -ne $expectedOptionalToolchains.Count) {
    throw "Der Part-3-Toolchain-Katalog hat ein ungültiges oder nicht unterstütztes Format."
}
foreach ($expectedToolchain in $expectedOptionalToolchains) {
    $entry = $toolchainManifest.toolchains |
        Where-Object { $_.key -eq $expectedToolchain.Key } |
        Select-Object -First 1
    if ($null -eq $entry -or $entry.wingetId -cne $expectedToolchain.WingetId -or $entry.publisher -cne $expectedToolchain.Publisher) {
        throw "Der Part-3-Katalogeintrag '$($expectedToolchain.Key)' stimmt nicht mit der freigegebenen Paketquelle überein."
    }
}

$runtimeExecutable = Get-ChildItem -LiteralPath (Join-Path $dist "llama-runtimes\CPU") `
    -Filter "llama-server.exe" -File -Recurse |
    Sort-Object FullName |
    Select-Object -First 1
if ($null -eq $runtimeExecutable) {
    throw "Keine CPU-Runtime unter dist\llama-runtimes\CPU gefunden."
}

$speechDirectory = Join-Path $dist "speech-models"
New-Item -ItemType Directory -Path $speechDirectory -Force | Out-Null
$speechArchive = Join-Path $speechDirectory $speechArchiveName
if (-not (Test-Path -LiteralPath $speechArchive -PathType Leaf)) {
    Invoke-WebRequest -Uri $speechModelUrl -OutFile $speechArchive
}

$speechArchiveInfo = Get-Item -LiteralPath $speechArchive
if ($speechArchiveInfo.Length -le 0 -or $speechArchiveInfo.Length -gt $maxSpeechModelArchiveBytes) {
    throw "Das Vosk-Modellarchiv hat eine ungültige Größe: $($speechArchiveInfo.Length) Bytes."
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$speechZip = [System.IO.Compression.ZipFile]::OpenRead($speechArchive)
try {
    $expandedBytes = 0L
    $hasAcousticModel = $false
    foreach ($entry in $speechZip.Entries) {
        $entryPath = $entry.FullName.Replace('\', '/')
        if ($entryPath.StartsWith('/') -or $entryPath.Split('/') -contains '..') {
            throw "Das Vosk-Modellarchiv enthält einen ungültigen Pfad: $($entry.FullName)"
        }
        if ($entryPath -notlike "$speechModelName/*") {
            throw "Das Vosk-Modellarchiv enthält einen unerwarteten Pfad: $($entry.FullName)"
        }
        if ($entry.Length -gt ($maxSpeechModelExpandedBytes - $expandedBytes)) {
            throw "Das Vosk-Modellarchiv überschreitet das erlaubte Entpacklimit."
        }
        $expandedBytes += $entry.Length
        if ($entryPath -eq "$speechModelName/am/final.mdl" -and $entry.Length -gt 0) {
            $hasAcousticModel = $true
        }
    }
    if (-not $hasAcousticModel) {
        throw "Das Vosk-Modellarchiv enthält keine erwartete akustische Modell-Datei."
    }
}
finally {
    $speechZip.Dispose()
}

$runtimeLicenses = Get-ChildItem -LiteralPath $runtimeExecutable.Directory.FullName `
    -File -Recurse | Where-Object { $_.Name -match "^(LICENSE|NOTICE)(\.|$)" }
$stagingRoot = Join-Path $env:TEMP "NOVA-OfflineBundle-$([guid]::NewGuid().ToString('N'))"
$partOne = Join-Path $stagingRoot "part1"
$partTwo = Join-Path $stagingRoot "part2"
$partThree = Join-Path $stagingRoot "part3"
$outputCreated = $false

try {
    New-Item -ItemType Directory -Path $partOne -Force | Out-Null
    New-Item -ItemType Directory -Path $partTwo -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $partThree "compatibility") -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $partOne "models") -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $partOne "speech-models") -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $partOne "llama-runtimes\CPU") -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $partOne "LICENSES") -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $partTwo "models") -Force | Out-Null

    foreach ($file in @(
        (Join-Path $dist "NOVA.exe"),
        (Join-Path $PSScriptRoot "Install-NOVA.ps1"),
        (Join-Path $PSScriptRoot "Install-NOVA.cmd"),
        (Join-Path $PSScriptRoot ".env.example"),
        (Join-Path $PSScriptRoot "README.md"),
        (Join-Path $dist "WpfMath-LICENSE.txt"),
        (Join-Path $dist "WpfMath-FONT-LICENSES.md"),
        (Join-Path $dist "THIRD-PARTY-NOTICES.md")
    )) {
        Copy-Item -LiteralPath $file -Destination $partOne
    }

    foreach ($modelName in $smallModelNames) {
        Copy-Item -LiteralPath (Join-Path (Join-Path $dist "models") $modelName) `
            -Destination (Join-Path $partOne "models")
    }
    Copy-Item -LiteralPath $speechArchive `
        -Destination (Join-Path $partOne "speech-models")

    $runtimeTarget = Join-Path (Join-Path $partOne "llama-runtimes\CPU") `
        $runtimeExecutable.Directory.Name
    New-Item -ItemType Directory -Path $runtimeTarget -Force | Out-Null
    Get-ChildItem -LiteralPath $runtimeExecutable.Directory.FullName -Force |
        Copy-Item -Destination $runtimeTarget -Recurse -Force

    Copy-Item -LiteralPath (Join-Path (Join-Path $dist "models") $qualityModelName) `
        -Destination (Join-Path $partTwo "models")
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "compatibility\CoderToolchains.json") `
        -Destination (Join-Path $partThree "compatibility\CoderToolchains.json")

    Invoke-WebRequest -Uri "https://www.apache.org/licenses/LICENSE-2.0.txt" `
        -OutFile (Join-Path $partOne "LICENSES\Apache-2.0.txt")
    Invoke-WebRequest -Uri "https://raw.githubusercontent.com/ggml-org/llama.cpp/master/LICENSE" `
        -OutFile (Join-Path $partOne "LICENSES\llama.cpp-MIT.txt")

    foreach ($license in $runtimeLicenses) {
        $runtimeLicenseName = "runtime-$($license.Directory.Name)-$($license.Name)"
        Copy-Item -LiteralPath $license.FullName `
            -Destination (Join-Path $partOne "LICENSES\$runtimeLicenseName")
    }

    @"
NOVA Offline Bundle v$version

Für die vollständige Offline-Installation alle drei GitHub-Release-Dateien in
denselben Ordner herunterladen und alle drei ZIP-Dateien in denselben Zielordner
entpacken. Danach Install-NOVA.cmd ausführen.

Teil 1 enthält NOVA, die llama.cpp-CPU-Runtime, das kleine Qwen-Textmodell,
Bildmodelle samt Projektoren, das deutsche Vosk-Sprachmodell und Lizenzen.
Teil 2 ergänzt das stärkere Qwen3.8-2B-Textmodell. NOVA wählt es beim ersten
Start automatisch aus, wenn beide Teile entpackt wurden; sonst verwendet
NOVA das mitgelieferte kleinere Qwen-Modell.

Teil 3 ergänzt den lokalen Toolchain-Katalog für Rust, Go, WiX und Inno Setup.
Compiler und SDKs werden nicht ungefragt mitgeliefert oder installiert. NOVA
zeigt bei einer Installation den festgelegten Paketnamen und Herausgeber und
fragt vorher ausdrücklich nach Zustimmung.

Die erste Vosk-Nutzung entpackt das mitgelieferte Sprachmodell lokal. Dafür
ist kein Netzwerkzugriff erforderlich. Chat, Research, Bildanalyse und
Audio-Transkription sind nach der Installation lokal verfügbar. Eine GPU ist
nicht erforderlich; CPU-Inferenz kann langsamer sein.

Die derzeitige NOVA-Version transkribiert keine Videos oder YouTube-Links.
Ein Modellname mit „Video“ bedeutet nicht, dass die App Videoeingaben
verarbeitet.

Zusätzliche GGUF-Modelle können später im Modelleinstellungen-Dialog und in
den Research-/Coder-Arbeitsbereichen ergänzt werden.

Lizenz- und Quellenangaben befinden sich in MODEL-SOURCES.txt und LICENSES.
"@ | Set-Content -LiteralPath (Join-Path $partOne "README-Offline-Installation.txt") -Encoding UTF8

    @"
NOVA Offline Bundle v$version - Quality Model (Teil 2)

Entpacke diese ZIP-Datei in denselben Ordner wie Teil 1, bevor du
Install-NOVA.cmd ausführst. Sie ergänzt das Qwen3.8-2B-Modell unter models.
Die Modellauswahl in NOVA erkennt es automatisch.
"@ | Set-Content -LiteralPath (Join-Path $partTwo "README-Quality-Model-Part2.txt") -Encoding UTF8

    @"
NOVA Offline Bundle v$version - Toolchain-Kompatibilität (Teil 3)

Entpacke diese ZIP-Datei in denselben Ordner wie Teil 1 und Teil 2, bevor du
Install-NOVA.cmd ausführst. Sie ergänzt den geprüften Katalog für Rust/Cargo,
Go, WiX Toolset und Inno Setup. Die Compiler selbst werden nicht mitgeliefert.

NOVA kann fehlende Pakete nach einer ausdrücklichen Bestätigung über winget
installieren. Installer-, Lizenz- und UAC-Dialoge bleiben sichtbar und müssen
vom Nutzer selbst geprüft und bestätigt werden. Emscripten und Android NDK
werden mit ihren offiziellen Downloadseiten dokumentiert, aber manuell
eingerichtet:
- Emscripten: https://emscripten.org/docs/getting_started/downloads.html
- Android NDK: https://developer.android.com/ndk/downloads

iOS/macOS-Binaries und -Signierung erfordern macOS und Xcode.
"@ | Set-Content -LiteralPath (Join-Path $partThree "README-Toolchain-Part3.txt") -Encoding UTF8

    @"
NOVA Offline Bundle v$version - Modellquellen

Qwen3.8-2B-Q8_0.gguf
Quelle: https://huggingface.co/empero-ai/Qwen3.8-2B-GGUF
Lizenz: Apache-2.0 (siehe LICENSES/Apache-2.0.txt)

Qwen3-0.6B-Q4_K_M.gguf
Quelle: https://huggingface.co/unsloth/Qwen3-0.6B-GGUF

SmolVLM2-500M-Video-Instruct-Q4_K_M.gguf und
SmolVLM2-500M-Video-Instruct-mmproj-f16.gguf
Quelle: https://huggingface.co/second-state/SmolVLM2-500M-Video-Instruct-GGUF

SmolVLM2-256M-Video-Instruct-Q4_K_M.gguf und
mmproj-SmolVLM2-256M-Video-Instruct-Q8_0.gguf
Quelle: https://huggingface.co/ggml-org/SmolVLM2-256M-Video-Instruct-GGUF
Lizenz: Apache-2.0 (siehe LICENSES/Apache-2.0.txt)

vosk-model-small-de-0.15.zip
Quelle: $speechModelUrl
Lizenz: Apache-2.0 (siehe LICENSES/Apache-2.0.txt)

llama.cpp CPU-Runtime
Lizenz und Hinweise: LICENSES/llama.cpp-MIT.txt sowie die mitgelieferten
Runtime-Lizenzdateien.
"@ | Set-Content -LiteralPath (Join-Path $partOne "MODEL-SOURCES.txt") -Encoding UTF8

    @"
NOVA Offline Bundle v$version - Modellquelle

$qualityModelName
Quelle: https://huggingface.co/empero-ai/Qwen3.8-2B-GGUF
Lizenz: Apache-2.0 (LICENSES/Apache-2.0.txt aus Teil 1)
"@ | Set-Content -LiteralPath (Join-Path $partTwo "MODEL-SOURCES-PART2.txt") -Encoding UTF8

    New-Item -ItemType Directory -Path $output | Out-Null
    $outputCreated = $true
    $partOneZip = Join-Path $output "NOVA-Desktop-v$version-windows-x64-part1-offline.zip"
    $partTwoZip = Join-Path $output "NOVA-Desktop-v$version-windows-x64-part2-quality-model.zip"
    $partThreeZip = Join-Path $output "NOVA-Desktop-v$version-windows-x64-part3-toolchains.zip"
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $partOne, $partOneZip, [System.IO.Compression.CompressionLevel]::NoCompression, $false)
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $partTwo, $partTwoZip, [System.IO.Compression.CompressionLevel]::NoCompression, $false)
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $partThree, $partThreeZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    foreach ($archive in @($partOneZip, $partTwoZip, $partThreeZip)) {
        $length = (Get-Item -LiteralPath $archive).Length
        if ($length -ge $maxReleaseAssetBytes) {
            throw "Release-Datei überschreitet das GitHub-Limit von 2 GiB: $archive ($length Bytes)."
        }
        $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $(Split-Path -Leaf $archive)" |
            Set-Content -LiteralPath "$archive.sha256" -Encoding ASCII
    }

    @"
NOVA Offline Release Candidate v$version

Alle drei Dateien herunterladen:
- $(Split-Path -Leaf $partOneZip)
- $(Split-Path -Leaf $partTwoZip)
- $(Split-Path -Leaf $partThreeZip)

Alle drei ZIP-Dateien in denselben Ordner entpacken und anschließend
Install-NOVA.cmd starten. Keine GGUF-Modelle, llama.cpp-Runtime oder
Vosk-Sprachmodell-Dateien müssen separat beschafft werden.

Teil 3 ergänzt den geprüften Toolchain-Katalog; Compiler/SDKs werden nur nach
Bestätigung nachinstalliert. Jede ZIP-Datei liegt unter 2 GiB und kann einzeln als GitHub-Release-
Asset hochgeladen werden. Dieses Skript veröffentlicht nichts auf GitHub.
"@ | Set-Content -LiteralPath (Join-Path $output "README-Offline-Release.txt") -Encoding UTF8

    Write-Host "Offline-Release-Kandidat erstellt: $output"
    Write-Host ("Gesamtgröße der drei ZIP-Dateien: {0:N2} GiB" -f (
        ((Get-Item -LiteralPath $partOneZip).Length + (Get-Item -LiteralPath $partTwoZip).Length +
         (Get-Item -LiteralPath $partThreeZip).Length) / 1GB))
    Write-Host ("Teil 1: {0:N2} GiB" -f ((Get-Item -LiteralPath $partOneZip).Length / 1GB))
    Write-Host ("Teil 2: {0:N2} GiB" -f ((Get-Item -LiteralPath $partTwoZip).Length / 1GB))
    Write-Host ("Teil 3: {0:N2} GiB" -f ((Get-Item -LiteralPath $partThreeZip).Length / 1GB))
    Write-Host "GitHub wurde nicht verändert."
}
catch {
    if ($outputCreated -and (Test-Path -LiteralPath $output)) {
        Remove-Item -LiteralPath $output -Recurse -Force
    }
    throw
}
finally {
    if (Test-Path -LiteralPath $stagingRoot) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force
    }
}
