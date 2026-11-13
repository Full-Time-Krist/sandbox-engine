<#
Фоновый снимок настоящего клиента без фокуса окна и системного ввода.
Мир, моды, кадр и логи живут в отдельном каталоге прогона.

    powershell -ExecutionPolicy Bypass -File tools/background-playtest.ps1
    powershell -ExecutionPolicy Bypass -File tools/background-playtest.ps1 -OutputDirectory D:\temp\my-playtest -NoBuild
    powershell -ExecutionPolicy Bypass -File tools/background-playtest.ps1 -RunCombatTests

Обычный прогон проверяет загрузку, OpenGL-рендер и сохранение кадра. -RunCombatTests
проверяет серверную логику, -CombatScenario выполняет бой в скрытом клиенте.
#>
param(
    [string]$OutputDirectory,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [ValidateSet('creative', 'survival')][string]$Mode = 'creative',
    [ValidateRange(1, 45)][int]$CaptureAfterSeconds = 12,
    [ValidateRange(10, 120)][int]$TimeoutSeconds = 60,
    [int]$Seed = 1,
    [switch]$RunCombatTests,
    [switch]$CombatScenario,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$runDir = if ($OutputDirectory) {
    [IO.Path]::GetFullPath($OutputDirectory)
} else {
    Join-Path ([IO.Path]::GetTempPath()) ("sandbox-background-{0}-{1}" -f
        (Get-Date -Format 'yyyyMMdd-HHmmss'), [Guid]::NewGuid().ToString('N').Substring(0, 8))
}

if (Test-Path -LiteralPath $runDir) {
    if (Get-ChildItem -LiteralPath $runDir -Force | Select-Object -First 1) {
        throw "Каталог прогона уже содержит файлы: $runDir"
    }
} else {
    New-Item -ItemType Directory -Path $runDir -Force | Out-Null
}

if (-not $NoBuild) {
    dotnet build (Join-Path $root 'src\Client\Client.csproj') -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "Сборка клиента завершилась с кодом $LASTEXITCODE" }
}

$combatLog = $null
if ($RunCombatTests) {
    $combatLog = Join-Path $runDir 'combat-tests.log'
    foreach ($testClass in @('Server.Tests.Entities.CombatTests', 'Server.Tests.Modding.MobModEventsTests')) {
        dotnet test --project (Join-Path $root 'tests\Server.Tests\Server.Tests.csproj') --filter-class $testClass *>&1 |
            Out-File -LiteralPath $combatLog -Append -Encoding UTF8
        if ($LASTEXITCODE -ne 0) { throw "Боевой тест $testClass не прошёл. Лог: $combatLog" }
    }
}

$exe = Join-Path $root "src\Client\bin\$Configuration\net10.0\Sandbox.exe"
if (-not (Test-Path -LiteralPath $exe)) { throw "Не найден клиент: $exe" }

$stdout = Join-Path $runDir 'stdout.log'
$stderr = Join-Path $runDir 'stderr.log'
$frame = Join-Path $runDir 'frame.bmp'
$argumentLine = '--world playtest --mode {0} --seed {1} --capture-after {2} --background-playtest "{3}"' -f
    $Mode, $Seed, $CaptureAfterSeconds, $runDir
if ($CombatScenario) {
    if ($Mode -ne 'creative') { throw 'Боевой сценарий начинается в творческом режиме.' }
    $argumentLine += ' --background-combat'
    if ($TimeoutSeconds -lt 80) { $TimeoutSeconds = 80 }
}
$process = Start-Process -FilePath $exe -ArgumentList $argumentLine -WorkingDirectory $runDir `
    -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru

if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
    $process.Kill()
    $process.WaitForExit()
    throw "Фоновая игра не завершилась за $TimeoutSeconds с. Логи: $stdout, $stderr"
}
$process.Refresh()
$exitCode = [int]$process.ExitCode

if ($exitCode -ne 0 -or -not (Test-Path -LiteralPath $frame)) {
    $errorText = if (Test-Path -LiteralPath $stderr) { Get-Content -LiteralPath $stderr -Raw -Encoding UTF8 } else { '' }
    throw "Фоновая проверка не создала кадр (код $exitCode): $errorText"
}
if ($CombatScenario -and -not (Select-String -LiteralPath $stdout -Pattern '\[Playtest\] Зомби погиб' -Quiet)) {
    throw "Бой не подтверждён сообщением клиента: $stdout"
}

$header = New-Object byte[] 54
$file = [IO.File]::OpenRead($frame)
try {
    if ($file.Read($header, 0, $header.Length) -ne $header.Length)
        { throw 'Кадр короче заголовка BMP.' }
    $frameLength = $file.Length
} finally {
    $file.Dispose()
}
$width = [BitConverter]::ToInt32($header, 18)
$height = [BitConverter]::ToInt32($header, 22)
if ($header[0] -ne 0x42 -or $header[1] -ne 0x4D -or
    [BitConverter]::ToInt32($header, 2) -ne $frameLength -or
    [BitConverter]::ToInt32($header, 10) -ne 54 -or
    [BitConverter]::ToInt16($header, 28) -ne 32 -or
    $width -le 0 -or $height -le 0 -or
    $frameLength -ne (54 + [long]$width * $height * 4)) {
    throw "Некорректный BMP-кадр: $frame"
}

[pscustomobject]@{
    Directory = $runDir
    Frame = $frame
    StandardOutput = $stdout
    StandardError = $stderr
    CombatTests = $combatLog
    ExitCode = $exitCode
    Width = $width
    Height = $height
}
