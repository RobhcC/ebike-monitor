# Android 编译环境配置

> 适用症状：`The Android SDK directory could not be found.`
> 本文针对你这台机器的实际情况写的（.NET SDK 9.0.305 + VS2022 Professional + MAUI 工作负载已装，
> 只缺 Android SDK 和 JDK）。

---

## 0. 先搞清楚缺的是什么

编译 APK 需要三样东西，缺一不可：

| 组件 | 作用 | 你现在有吗 |
|---|---|---|
| **MAUI 工作负载** | 把 C#/XAML 编成 Android 程序 | ✅ 已装 |
| **Android SDK** | 里面有 `adb`、`aapt2`、各 API 级别的 `android.jar` | ❌ 没有 |
| **JDK 17** | 打包 APK 时要跑 `keytool`、`d8`、`apksigner` | ❌ 没有 |

三条报错分别长这样，可以对号入座：

| 报错 | 缺什么 |
|---|---|
| `The Android SDK directory could not be found` | Android SDK |
| `Java SDK directory could not be found` / `JAVA_HOME` | JDK |
| `NETSDK1147: workloads must be installed` | MAUI 工作负载 |

---

## 一、最快解锁：先跑 Windows 版（不需要 Android SDK）

MAUI 工程本来就同时编 Windows 和 Android 两个目标。**Windows 目标完全不需要 Android SDK 和 JDK**，
而它恰好是答辩投屏最需要的那个。

```powershell
cd EbikeMonitor
dotnet build src\EbikeMonitor.App\EbikeMonitor.App.csproj -f net9.0-windows10.0.19041.0
dotnet run   --project src\EbikeMonitor.App\EbikeMonitor.App.csproj -f net9.0-windows10.0.19041.0
```

或者用我写的脚本，它会自动判断该编哪个：

```powershell
.\build-app.ps1            # 有 Android SDK 就编 APK，没有就编 Windows 版
.\build-app.ps1 -Run       # 编完直接启动
```

**验收**：弹出一个窗口，底栏有「设备 / 地图 / 告警」。服务器地址填 `127.0.0.1`、端口 `1883`，
配合同目录的 TestBroker + Simulator 就能看到车辆在图上动。

> 磁盘提示：整套 Android 工具链（SDK + 模拟器镜像）大约 10 GB，装之前先确认剩余空间。

---

## 二、装 Android SDK + JDK（要出 APK 时再装）

### 方案 A：Visual Studio Installer（推荐，你已经装了 VS）

1. 开始菜单搜 **Visual Studio Installer** → 找到 VS2022 Professional → **修改**
2. 切到 **单个组件** 页签，搜索框里依次搜：
   - `Android` → 勾选
     - **Android SDK Platform 35**（或 34）
     - **Android SDK Build-Tools**
     - **Android SDK Platform-Tools**
     - （可选）**Android Emulator** + **Android Emulator Hypervisor Driver**
   - `OpenJDK` → 勾选 **Microsoft OpenJDK 17**
3. 点 **修改**，等下载安装完成（约 2–4 GB，视网速）

装完后路径通常是：

```
Android SDK  C:\Program Files (x86)\Android\android-sdk
JDK 17       C:\Program Files\Microsoft\jdk-17.0.x-hotspot
```

### 方案 B：命令行让 .NET Android 工具自己下（不装 VS 组件）

```powershell
cd EbikeMonitor

dotnet build src\EbikeMonitor.App\EbikeMonitor.App.csproj `
  -t:InstallAndroidDependencies `
  -f net9.0-android `
  -p:AndroidSdkDirectory="D:\Android\Sdk" `
  -p:AcceptAndroidSDKLicenses=True
```

这一步会从 Google 下载 `platform-tools`、`platforms;android-35`、`build-tools`。
**它不会装 JDK**，JDK 还得单独装：

```
https://aka.ms/msopenjdk-17-windows-x64.msi
```

装完如果 `-p:JavaSdkDirectory` 没自动找到，手工指过去：

```powershell
-p:JavaSdkDirectory="C:\Program Files\Microsoft\jdk-17.0.13.11-hotspot"
```

### 方案 C：全手动（网络受限时的兜底）

1. 装 JDK 17：上面的 MSI
2. 下命令行工具：`https://dl.google.com/android/repository/commandlinetools-win-11076708_latest.zip`
3. 解压到 `D:\Android\Sdk\cmdline-tools\latest`（注意目录层级，`bin` 必须在 `latest\bin`）
4. 装包：

```powershell
$env:JAVA_HOME = "C:\Program Files\Microsoft\jdk-17.0.13.11-hotspot"
cd D:\Android\Sdk\cmdline-tools\latest\bin
.\sdkmanager.bat --sdk_root=D:\Android\Sdk "platform-tools" "platforms;android-35" "build-tools;35.0.0"
.\sdkmanager.bat --sdk_root=D:\Android\Sdk --licenses    # 一路 y
```

---

## 三、让工具链找到它们

装完后配环境变量（**新开一个终端才生效**）：

```powershell
# 用户级环境变量，只需设置一次
[Environment]::SetEnvironmentVariable("ANDROID_HOME",     "D:\Android\Sdk", "User")
[Environment]::SetEnvironmentVariable("ANDROID_SDK_ROOT", "D:\Android\Sdk", "User")
[Environment]::SetEnvironmentVariable("JAVA_HOME",        "C:\Program Files\Microsoft\jdk-17.0.13.11-hotspot", "User")

# 把 platform-tools 加进 PATH，方便直接用 adb
$old = [Environment]::GetEnvironmentVariable("Path", "User")
[Environment]::SetEnvironmentVariable("Path", "$old;D:\Android\Sdk\platform-tools", "User")
```

> 改成你自己实际装的路径。设置完**关掉所有终端重开**，`dotnet build` 才读得到。

---

## 四、验证

```powershell
# 1. JDK
& "$env:JAVA_HOME\bin\java.exe" -version      # 期望：openjdk version "17.x"

# 2. SDK
& "$env:ANDROID_HOME\platform-tools\adb.exe" version

# 3. 编译 APK
cd EbikeMonitor
dotnet build src\EbikeMonitor.App\EbikeMonitor.App.csproj -f net9.0-android -c Debug
```

产物在：

```
src\EbikeMonitor.App\bin\Debug\net9.0-android\com.ebike.monitor-Signed.apk
```

装到手机：

```powershell
adb install -r "src\EbikeMonitor.App\bin\Debug\net9.0-android\com.ebike.monitor-Signed.apk"
```

或者直接 `dotnet build -t:Run -f net9.0-android`。

---

## 五、仍然报错怎么办

| 报错 | 原因 | 解决 |
|---|---|---|
| `Android SDK directory could not be found` | 环境变量没生效 | 关掉终端重开；或显式传 `-p:AndroidSdkDirectory=...` |
| `Java SDK directory could not be found` | 同上 | 传 `-p:JavaSdkDirectory=...` |
| `XA5300: The Android SDK directory could not be found` | SDK 目录里没有 `platform-tools` | 说明下的是个空目录，重跑 `InstallAndroidDependencies` |
| `Failed to load AAPT2` / `aapt2 not found` | 缺 build-tools | `sdkmanager "build-tools;35.0.0"` |
| `NETSDK1147: maui-android 工作负载` | 工作负载没装 | `dotnet workload install maui-android`（要联网） |
| 编译过了但装不上手机 | 手机没开 USB 调试 / 没信任电脑 | 开发者选项 → USB 调试；插上手机点"允许" |
| 中文路径下编译异常 | 极少数工具对非 ASCII 路径敏感 | 把工程复制到 `D:\work\EbikeMonitor` 再编译 |

---

## 六、本项目的一条经验

不用一开始就把 Android 环境配齐。推荐顺序：

1. **先 Windows 目标**跑通界面和联调（今天就能做）
2. 逻辑和界面都稳定了，**再花半天配 Android**
3. 最后再做真机 + 4G 联调

这样即使 Android 环境卡住，你的进度不会停——答辩演示用 Windows 版完全够用。
