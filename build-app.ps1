<#
.SYNOPSIS
    一键编译 / 运行 EbikeMonitor 上位机。

.DESCRIPTION
    自动检测本机的 Android SDK 与 JDK：
      · 两者都在 → 编译 Android APK
      · 缺任意一个 → 自动改编译 Windows 版（不需要 Android 环境，答辩投屏就靠它）
    也可以强制指定目标。

.EXAMPLE
    .\build-app.ps1
    自动判断目标并编译。

.EXAMPLE
    .\build-app.ps1 -Run
    编译完直接启动。

.EXAMPLE
    .\build-app.ps1 -Target windows -Configuration Release
    强制编 Windows Release 版。

.EXAMPLE
    .\build-app.ps1 -Target android
    强制编 APK（环境不全时会打印怎么装）。
#>
[CmdletBinding()]
param(
    [ValidateSet('auto', 'android', 'windows')]
    [string]$Target = 'auto',

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [switch]$Run
)

$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot 'src\EbikeMonitor.App\EbikeMonitor.App.csproj'

if (-not (Test-Path $project)) {
    Write-Host "× 找不到上位机工程：$project" -ForegroundColor Red
    exit 1
}

function Find-AndroidSdk {
    $candidates = New-Object System.Collections.Generic.List[string]

    if ($env:ANDROID_HOME)     { $candidates.Add($env:ANDROID_HOME) }
    if ($env:ANDROID_SDK_ROOT) { $candidates.Add($env:ANDROID_SDK_ROOT) }

    $candidates.Add((Join-Path $env:LOCALAPPDATA 'Android\Sdk'))
    $candidates.Add('C:\Program Files (x86)\Android\android-sdk')
    $candidates.Add('C:\Android\Sdk')
    $candidates.Add('D:\Android\Sdk')
    $candidates.Add((Join-Path $PSScriptRoot '.android-sdk'))

    foreach ($path in $candidates) {
        if ([string]::IsNullOrWhiteSpace($path)) { continue }
        # 判据：必须有 platform-tools\adb.exe，光有目录不算
        if (Test-Path (Join-Path $path 'platform-tools\adb.exe')) { return $path }
    }
    return $null
}

function Find-Jdk {
    $candidates = New-Object System.Collections.Generic.List[string]

    if ($env:JAVA_HOME) { $candidates.Add($env:JAVA_HOME) }

    foreach ($root in @('C:\Program Files\Microsoft', 'C:\Program Files\Android\jdk',
                        'C:\Program Files\Java', 'C:\Program Files\Eclipse Adoptium')) {
        if (-not (Test-Path $root)) { continue }
        Get-ChildItem $root -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match 'jdk[-_]?1[78]|jdk-17' } |
            ForEach-Object { $candidates.Add($_.FullName) }
    }

    foreach ($path in $candidates) {
        if ([string]::IsNullOrWhiteSpace($path)) { continue }
        if (Test-Path (Join-Path $path 'bin\java.exe')) { return $path }
    }
    return $null
}

$sdk = Find-AndroidSdk
$jdk = Find-Jdk

Write-Host ""
Write-Host "环境检测" -ForegroundColor Cyan
Write-Host ("  Android SDK : " + $(if ($sdk) { $sdk } else { "未找到" })) -ForegroundColor $(if ($sdk) { 'Green' } else { 'Yellow' })
Write-Host ("  JDK         : " + $(if ($jdk) { $jdk } else { "未找到" })) -ForegroundColor $(if ($jdk) { 'Green' } else { 'Yellow' })

if ($Target -eq 'auto') {
    $Target = if ($sdk -and $jdk) { 'android' } else { 'windows' }
    Write-Host ("  目标        : 自动选择 -> " + $Target) -ForegroundColor Green
} else {
    Write-Host ("  目标        : 手动指定 -> " + $Target) -ForegroundColor Green
}

if ($Target -eq 'android' -and (-not $sdk -or -not $jdk)) {
    Write-Host ""
    Write-Host "× 缺少编译 APK 必需的环境：" -ForegroundColor Red
    if (-not $sdk) { Write-Host "    · Android SDK  —— 见 docs\setup-android.md 第二节" -ForegroundColor Yellow }
    if (-not $jdk) { Write-Host "    · JDK 17       —— https://aka.ms/msopenjdk-17-windows-x64.msi" -ForegroundColor Yellow }
    Write-Host ""
    Write-Host "  想立刻看到界面，可以改用 Windows 版：" -ForegroundColor Cyan
    Write-Host "     .\build-app.ps1 -Target windows -Run" -ForegroundColor White
    exit 2
}

if ($Target -eq 'android') {
    $tfm = 'net9.0-android'
    # Android 目标默认不编，靠 IncludeAndroid 开关打开
    $buildArgs = @('build', $project, '-c', $Configuration, '-f', $tfm,
                   '-p:IncludeAndroid=true',
                   "-p:AndroidSdkDirectory=$sdk")
    if ($jdk) { $buildArgs += "-p:JavaSdkDirectory=$jdk" }
} else {
    $tfm = 'net9.0-windows10.0.19041.0'
    $buildArgs = @('build', $project, '-c', $Configuration, '-f', $tfm)
}

Write-Host ""
Write-Host "开始编译 $tfm ($Configuration)" -ForegroundColor Cyan
& dotnet @buildArgs

if ($LASTEXITCODE -ne 0) {
    Write-Host ""
    Write-Host "× 编译失败（退出码 $LASTEXITCODE）" -ForegroundColor Red
    Write-Host "  常见原因见 docs\setup-android.md 第五节" -ForegroundColor Yellow
    exit $LASTEXITCODE
}

Write-Host ""
Write-Host "✓ 编译成功" -ForegroundColor Green

if ($Target -eq 'android') {
    Write-Host "  APK: src\EbikeMonitor.App\bin\$Configuration\net9.0-android\com.ebike.monitor-Signed.apk" -ForegroundColor Gray
} else {
    Write-Host "  exe: src\EbikeMonitor.App\bin\$Configuration\net9.0-windows10.0.19041.0\win10-x64\EbikeMonitor.App.exe" -ForegroundColor Gray
}

if ($Run) {
    Write-Host ""
    Write-Host "启动中…（关掉窗口即退出）" -ForegroundColor Cyan
    & dotnet run --project $project -c $Configuration -f $tfm --no-build
}
