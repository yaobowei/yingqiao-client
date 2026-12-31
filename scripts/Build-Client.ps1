# Windows x64, PowerShell 7
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    $oldRoot=$env:DOTNET_ROOT
    $oldRoll=$env:DOTNET_ROLL_FORWARD
    if (Test-Path '.tools/dotnet10/dotnet.exe') { $env:DOTNET_ROOT="$PWD\.tools\dotnet10" }
    $dotnet=if ($env:DOTNET_ROOT) { "$env:DOTNET_ROOT\dotnet.exe" } else { (Get-Command dotnet).Source }
    & "$PSScriptRoot\Build-Native.ps1"
    $v=([xml](Get-Content 'Directory.Build.props' -Raw)).Project.PropertyGroup.Version
    $out="$PWD\artifacts\client-$v"
    & $dotnet publish src/YingQiao.Desktop -c Release -r win-x64 --self-contained true -o $out -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false
    if($LASTEXITCODE){throw 'Publish failed'}
    $check=Start-Process -FilePath "$out\YingQiao.exe" -ArgumentList '--check' -WorkingDirectory $out -WindowStyle Hidden -Wait -PassThru
    if ($check.ExitCode){throw 'EXE self-check failed'}
    $root=Split-Path $dotnet -Parent
    Copy-Item -LiteralPath 'docs\客户端使用.md','docs\第三方组件.md',"$root\LICENSE.txt","$root\ThirdPartyNotices.txt" -Destination $out -Force
    $base="$PWD\artifacts\YingQiao-$v-win-x64"
    Compress-Archive -LiteralPath "$out\YingQiao.exe","$out\客户端使用.md","$out\第三方组件.md","$out\LICENSE.txt","$out\ThirdPartyNotices.txt" -DestinationPath "$base.zip" -Force -CompressionLevel Fastest
    if (!(Test-Path '.tools/wix/wix.exe')) {
        & $dotnet tool install wix --version 5.0.2 --tool-path "$PWD\.tools\wix"
        if ($LASTEXITCODE){throw 'WiX install failed'}
    }
    $env:DOTNET_ROLL_FORWARD='Major'
    & .\.tools\wix\wix.exe build scripts\Client.wxs -arch x64 -d "Version=$v" -d "Output=$out" -out "$base.msi" -intermediateFolder "$PWD\artifacts\wix"
    if($LASTEXITCODE){throw 'MSI build failed'}
    $digests=foreach ($file in "$base.msi","$base.zip") { (Get-FileHash -LiteralPath $file).Hash+'  '+(Split-Path $file -Leaf) }
    Set-Content -LiteralPath "$base.sha256" -Encoding ASCII -Value $digests
    $digests
} finally {
    $env:DOTNET_ROOT=$oldRoot
    $env:DOTNET_ROLL_FORWARD=$oldRoll
    Pop-Location
}
