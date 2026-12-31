# Download a portable, pinned Windows x64 build toolchain into .tools only.
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    New-Item -ItemType Directory -Force .tools | Out-Null
    function Expand-VerifiedTool([string]$Uri,[string]$Archive,[string]$Algorithm,[string]$Digest,[string]$Destination) {
        if (-not (Test-Path -LiteralPath $Archive)) {
            curl.exe --fail --location --silent --show-error --retry 2 -o $Archive $Uri
            if ($LASTEXITCODE) { throw "Download failed: $Uri" }
        }
        if ((Get-FileHash -LiteralPath $Archive -Algorithm $Algorithm).Hash -ne $Digest) { throw "Checksum mismatch: $Archive" }
        New-Item -ItemType Directory -Force $Destination | Out-Null
        tar.exe -xf $Archive -C $Destination
        if ($LASTEXITCODE) { throw "Cannot unpack $Archive" }
    }
    if (-not (Test-Path -LiteralPath '.tools\dotnet10\dotnet.exe')) {
        Expand-VerifiedTool 'https://dotnetcli.blob.core.windows.net/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip' '.tools\sdk10.zip' 'SHA512' '0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282' '.tools\dotnet10'
    }
    if (-not (Test-Path -LiteralPath '.tools\ziglang\zig.exe')) {
        Expand-VerifiedTool 'https://files.pythonhosted.org/packages/e0/0c/66f4710aedf5544e15779ff9c6e770322986e15daf9299b1a4df0be19e09/ziglang-0.13.0-py3-none-win_amd64.whl' '.tools\zig.whl' 'SHA256' 'b64b2aa936ebbfeecfbb2611df331a5474edebe1246b98c2f56d6ae4d58b71fc' '.tools'
    }
    & .\.tools\dotnet10\dotnet.exe --version
    & .\.tools\ziglang\zig.exe version
} finally { Pop-Location }
