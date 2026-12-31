$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    New-Item -ItemType Directory -Force artifacts\native | Out-Null
    $localZig = Join-Path $PWD '.tools\ziglang\zig.exe'
    $zig = if (Test-Path -LiteralPath $localZig) { $localZig } else { (Get-Command zig -ErrorAction SilentlyContinue).Source }
    if ($zig) {
        $env:ZIG_GLOBAL_CACHE_DIR = "$PWD\.tools\zig-cache"
        $flags = @('c++','-std=c++20','-shared','-O2','-s','-fno-exceptions','-fno-rtti','-nostdlib++')
        & $zig @flags native\RemoteCore\remote_core.cpp -o artifacts\native\RemoteCore.dll
        if ($LASTEXITCODE) { throw 'RemoteCore build failed' }
        & $zig @flags native\WindowsCapture\capture.cpp -ld3d11 -ldxgi -luser32 -o artifacts\native\WindowsCapture.dll
        if ($LASTEXITCODE) { throw 'WindowsCapture build failed' }
    } else {
        cmake -S native -B artifacts\cmake -A x64
        if ($LASTEXITCODE) { throw 'CMake configure failed' }
        cmake --build artifacts\cmake --config Release
        if ($LASTEXITCODE) { throw 'CMake build failed' }
        Copy-Item artifacts\cmake\Release\*.dll -Destination artifacts\native -Force
    }
} finally { Pop-Location }
