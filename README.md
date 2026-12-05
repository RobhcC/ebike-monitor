# 电动车卫士（EbikeMonitor）—— 上位机软件

> 课题：基于 STM32 与 GNSS-IMU 的电动自行车异常移动定位报警终端设计
> 本仓库是课题的**上位机**部分：终端 → 4G → MQTT Broker → C# 上位机（手机 App / PC）

---

## 一、项目组成

链路是三级的，不是点对点：

```
终端（STM32 + 4G Cat.1） → MQTT Broker → 上位机（手机 App / PC）
```

Broker 是中枢，手机和电脑都只是"连到 Broker 的客户端"。上位机走 WiFi、网线或 4G 都可以，4G 只影响终端侧。

| 项目 | 作用 |
|---|---|
| `EbikeMonitor.Core` | 全部业务逻辑，零第三方依赖：协议报文、MQTT 主题、JSON 编解码与序号去重、坐标转换、几何与围栏计算、轨迹抽稀、MQTT 客户端与迷你 Broker、设备注册表、轨迹落盘 |
| `EbikeMonitor.TestBroker` | 本地 MQTT Broker，不需要装 EMQX 或 Docker |
| `EbikeMonitor.Simulator` | 终端模拟器，6 个预置场景，代替硬件联调 |
| `EbikeMonitor.Probe` | 控制台版上位机，联调与验收工具 |
| `EbikeMonitor.SelfTest` | 19 项核心自检，一条命令出结论 |
| `EbikeMonitor.App` | MAUI 上位机（Android APK + Windows exe），iOS 风格界面 |

---

## 二、环境要求

| 组件 | 版本 | 必需范围 |
|---|---|---|
| .NET SDK | 9.0.x | App 目标框架是 `net9.0` |
| .NET 运行时 | 8.0.x | Core 与四个工具项目目标框架是 `net8.0`（默认 roll-forward 不跨大版本，必须单独装） |
| MAUI 工作负载 | net9 档 `maui-windows`、`maui-android` | 编 App 必需 |
| Windows SDK | 10.0.19041.0 | 编 Windows 版必需（WinUI 3 依赖平台 SDK） |
| JDK | 17 | 编 APK 必需 |
| Android SDK | `platforms;android-35`、`build-tools;35.0.0`、`platform-tools` | 编 APK 必需 |

- 只跑 Core 与四个工具项目：.NET SDK 9 + .NET 8 运行时即可。
- 只编 Windows 版：不需要 JDK 和 Android SDK。
- 装工作负载：`dotnet workload install maui-windows maui-android`（需联网）。
- Android SDK 与 JDK 的安装方式见 [docs/setup-android.md](docs/setup-android.md)。

---

## 三、快速开始

### 方式 A：双击（Windows）

| 双击这个 | 会发生什么 |
|---|---|
| `启动上位机.cmd` | 编译并打开上位机窗口 |
| `一键演示.cmd` | 依次启动 Broker、模拟终端、上位机、控制台监控，共 4 个窗口 |

`.cmd` 已转成 GBK + CRLF 编码，中文不会乱码。`build-app.ps1` 不要直接双击——Windows 默认用记事本打开它。

### 方式 B：命令行

```powershell
cd EbikeMonitor
dotnet build
```

开三个终端，依次执行：

```powershell
# 终端 1：本地 Broker
dotnet run --project src/EbikeMonitor.TestBroker

# 终端 2：模拟终端（推车场景，4 倍速）
dotnet run --project src/EbikeMonitor.Simulator -- --scenario push --speed 4

# 终端 3：控制台版上位机
dotnet run --project src/EbikeMonitor.Probe
```

终端 3 会输出类似内容：

```
▲▲ 告警 [推车移动] EB001  15:33:14
   位置 31.230413,121.473691  精度 ±3.0m  来源 GNSS  置信 95%
   特征 Δ|a|=52mg; 窗口方差=0.31; v=0.7m/s 持续4s; Δθ=3°
   地图 https://uri.amap.com/marker?position=121.478214,31.228471&name=EB001
```

在终端 3 里输入 `list` 看设备表，`arm EB001` / `disarm EB001` 试下行命令。

验证"断线不丢告警"：先关掉终端 3，让模拟器跑一遍 push，再重新启动 Probe——离线期间的告警会被补发，Broker 日志里会有 `补发离线消息 N 条`。

### 编译 MAUI 上位机

```powershell
.\build-app.ps1                    # 自动判断：Android SDK + JDK 都在就编 APK，否则编 Windows 版
.\build-app.ps1 -Target windows    # 强制 Windows 版
.\build-app.ps1 -Target android    # 强制 APK
.\build-app.ps1 -Run               # 编完直接启动
.\build-app.ps1 -Configuration Release   # 出 Release 版
```

产物：

- Windows：`src\EbikeMonitor.App\bin\<Config>\net9.0-windows10.0.19041.0\win10-x64\EbikeMonitor.App.exe`
- Android：`src\EbikeMonitor.App\bin\<Config>\net9.0-android\com.ebike.monitor-Signed.apk`

Windows 版是自包含的（`SelfContained` + `WindowsAppSDKSelfContained`），输出目录自带 .NET 与 Windows App SDK 运行时，拷到没装过环境的机器也能双击运行。代价是输出目录约 200 MB，且必须整个目录一起拷贝。

装到手机：

```powershell
adb install -r "src\EbikeMonitor.App\bin\Debug\net9.0-android\com.ebike.monitor-Signed.apk"
```

### 手机连电脑（同一 WiFi）

1. `ipconfig` 查局域网 IP，例如 `192.168.1.10`
2. 手机和电脑连同一个 WiFi
3. 启动 Broker 时**不要**加 `--bind 127.0.0.1`（默认监听 `0.0.0.0`）
4. Windows 防火墙弹窗选"允许专用网络"
5. App 里服务器地址填 `192.168.1.10`，端口 `1883`，点连接

Android 模拟器访问宿主机用 `10.0.2.2`，不是 `127.0.0.1`。

---

## 四、自检

```powershell
dotnet run --project src/EbikeMonitor.SelfTest
```

覆盖几何计算、坐标系转换、主题与协议、序号去重与状态机、MQTT 全链路（含 retained 状态与离线补发），共 19 项。新增检查照 `Program.cs` 里 `Check(...)` 的写法添加。

---

## 五、目录结构

```
EbikeMonitor/
├─ EbikeMonitor.sln              # 5 个可编译项目（Core / 工具 / 自检）
├─ EbikeMonitor.Mobile.sln       # 含 MAUI 上位机的解决方案
├─ README.md
├─ docs/
│  ├─ protocol.md                # 通信协议规范
│  ├─ setup-android.md           # Android 编译环境配置
│  └─ 界面改造说明与后续完善计划.docx
├─ src/
│  ├─ EbikeMonitor.Core/         # ★ 全部业务逻辑，零第三方依赖
│  │  ├─ Models/Messages.cs      # 报文 DTO + 告警类型 + 设备状态
│  │  ├─ Models/MqttTopics.cs    # 主题构造/解析/通配符匹配
│  │  ├─ Models/MonitorJson.cs   # JSON 编解码（源生成）+ 上行分发 + 序号去重
│  │  ├─ Geo/GeoMath.cs          # 距离、方位、围栏、轨迹抽稀
│  │  ├─ Geo/CoordTransform.cs   # WGS84 ↔ GCJ02 ↔ BD09
│  │  ├─ Mqtt/                   # MQTT 3.1.1 客户端 + 迷你 Broker
│  │  ├─ App/DeviceRegistry.cs   # 消息 → 设备视图（唯一真相来源）
│  │  └─ Storage/JsonlTraceLog.cs# 轨迹 JSONL 落盘
│  ├─ EbikeMonitor.TestBroker/   # 本地 Broker（可给手机连）
│  ├─ EbikeMonitor.Simulator/    # 终端模拟器 + 6 个场景
│  ├─ EbikeMonitor.Probe/        # 控制台版上位机
│  ├─ EbikeMonitor.SelfTest/     # 19 项自检
│  └─ EbikeMonitor.App/          # ★ MAUI 上位机（Android + Windows），iOS 风格界面
│     ├─ Views/                  # 全部界面：MainView + 4 个内容页
│     ├─ ViewModels/             # 每个视图一个 VM，CommunityToolkit.Mvvm
│     ├─ Controls/               # 自绘控件：TabBar / 车辆展示 / 电量环 / 分段器
│     ├─ Services/               # MonitorHub（连接中枢）、配置、Web 资源
│     ├─ Themes/IOSTheme.xaml    # iOS 风格设计系统
│     ├─ Images/                 # ★ 所有图片资产
│     │  ├─ AppIcon/             # 应用图标源文件（svg）
│     │  ├─ Splash/              # 启动图源文件（svg）
│     │  └─ Vehicle/             # 24 角度 × 5 车漆色 = 120 张预渲染帧
│     ├─ Raw/                    # map.html / vehicle.html / three.min.js
│     └─ Platforms/              # Android 前台服务、Windows 入口
├─ tools/
│  ├─ docker-compose.yml         # EMQX 一键起
│  └─ render_vehicle_frames.py   # 离线渲染车辆帧序列
└─ data/                         # 轨迹落盘默认目录
```

**目录约定**

- Core 层的"协议三件套"（报文 DTO、主题、JSON 编解码）都在 `Models/` 下，它们本质是同一层概念——协议的词汇表。
- App 层所有 XAML 都在 `Views/`（页面）或 `Themes/`（资源字典）里，不散在项目根目录。
- 图片统一收在 `Images/` 下，按用途分子目录，新增图片再开一个子目录；`Raw/` 只放 html/js 这类代码资源。
- `MauiIcon` / `MauiSplashScreen` 不会自动发现 `Images/` 下的文件，路径在 `EbikeMonitor.App.csproj` 里写死，移动 svg 时要同步改 csproj。
- 车辆帧序列两个平台打包方式不同：Windows 走 `Content` 复制到输出目录，Android 走 `MauiAsset` 打进 APK 的 assets（Android 不支持 `Content` build action，会报 XA0101 并丢图）。

---

## 六、通信协议

完整规范见 [docs/protocol.md](docs/protocol.md)，两端只通过该文档耦合，字段变更必须同步改版本号。要点：

| 项 | 取值 |
|---|---|
| 协议 | MQTT 3.1.1（Air780E 的 AT MQTT 只支持到 3.1.1） |
| 编码 | UTF-8 JSON，字段名用短键省流量 |
| 端口 | 1883（开发）/ 8883（TLS，正式环境必须） |
| 主题 | `ebike/{设备号}/{消息类型}`，上位机订阅 `ebike/+/+` |
| 心跳 | 30 s，上位机用 3× 心跳超时判离线 |

- `alarm` 用 QoS1（不可丢），`loc` 用 QoS0（可丢），`state` 用 retained（App 冷启动即可还原全部设备状态）。
- 固定 clientId + `cleanSession=false`：App 被系统杀掉期间 Broker 代为排队，重连后补发。clientId 不能用随机值，否则每次都是新会话。
- `SeqGate` 按 `(id, seq)` 去重，避免 QoS1 重复投递在轨迹回放时画出折返线。
- 坐标系：GNSS 输出 WGS-84，国内底图用 GCJ-02，两者相差 200～700 m。显示前转换，存储与上报保持 WGS-84。
- 双色轨迹：蓝色实线为 GNSS 定位点，橙色虚线为 IMU 推算点，半透明圆为当前精度/置信半径。

---

## 七、正式部署（换 EMQX）

本地 TestBroker 只够开发用。生产环境换成 EMQX：

```powershell
docker compose -f tools/docker-compose.yml up -d
```

控制台 `http://localhost:18083`（默认 `admin/public`），可查看客户端、订阅与消息速率。云服务器（2C2G 轻量即可）装 EMQX 后，把 App 的服务器地址改成公网 IP 或域名。**正式环境要开 8883 + TLS**，不要把 1883 明文暴露在公网。

---

## 八、4G 与硬件联调

上位机不需要 4G，4G 是终端侧的事。要在没有 STM32 的情况下先验证 4G 链路，需要带 AT 指令的 Cat.1 模块（例如 Air780E 开发板，USB 版），而不是普通 USB 4G 上网卡——后者只能给电脑供网，没有 AT 口，当不了 MQTT 终端。

联调顺序：

1. 板子插电脑，设备管理器确认 `COMx`
2. 串口助手发 `AT`，回 `OK` → 模块正常
3. `AT+CPIN?` → `READY`；`AT+CSQ` → 信号值
4. `AT+CGATT?` → `1`（附着网络成功）
5. 按模块的 AT 手册发 MQTT 连接/发布指令
6. Broker 部署到云服务器，板子直接发公网

不同固件版本的 AT 语法差异较大，建议先用串口助手手工跑通、记录可用的指令序列，再写进代码。

---

## 九、常见问题

**`dotnet run` 报找不到 SDK / 版本不匹配**
→ `dotnet --list-sdks` 确认有 9.x；`dotnet --list-runtimes` 确认有 `Microsoft.NETCore.App 8.x`（net8.0 的工具项目需要）。

**模拟器连不上 Broker**
→ 先确认 TestBroker 已启动；再确认端口没被占用（`netstat -ano | findstr 1883`）。

**手机上连不上电脑**
→ 多数是防火墙。控制面板 → Windows Defender 防火墙 → 允许应用通过防火墙 → 勾上 `EbikeMonitor.TestBroker`，只勾"专用"。

**地图一片空白**
→ `map.html` 从 CDN 加载 Leaflet，需要联网。离线环境需把 Leaflet 的 js/css 放到 `Raw/` 并把 `<script src>` 改成本地相对路径。

**车辆页没有车的图片**
→ 帧序列在 `Images/Vehicle/`，Windows 目标会复制到输出目录的 `Images/Vehicle/`。确认那 120 个 png 在不在；不在就重新生成：

```powershell
python tools\render_vehicle_frames.py    # 24 角度 × 5 车漆色 = 120 张 PNG
```

渲染需要 headless Edge，用 SwiftShader 软件渲染，不需要独显。改了 `Raw/vehicle.html` 里的模型后重跑即可。

**车辆能做成能连续旋转的真 3D 吗**
→ 可以，但 WebView2 跑 WebGL 在无 GPU 环境（远程桌面、虚拟机）会把进程带崩，所以默认用预渲染帧序列。要上真 3D，建议改用 SkiaSharp 自绘（不依赖 WebView），或只给 Windows 端保留 three.js 路线。详见 `docs/界面改造说明与后续完善计划.docx`。

**MAUI 编译报错说找不到 Android SDK**
→ VS 安装器里补装 ".NET MAUI" 工作负载，或按 `docs/setup-android.md` 单独装 Android SDK 与 JDK 17。

**`dotnet build` 整个解决方案报"生成失败"但 0 个错误**
→ 极少数环境下并行构建会出这个现象，加 `-m:1` 串行构建即可：`dotnet build EbikeMonitor.sln -m:1`。

**Windows 版双击闪退，没有任何提示**
→ 先看 `%TEMP%\ebapp-crash.txt`（程序内置崩溃日志，托管异常都会写进去）。如果该文件不存在，说明崩在 WinUI 原生层，常见原因是当前会话没有桌面合成器：

```powershell
Get-Process dwm      # 查不到进程 = WinUI 3 起不来
```

远程桌面、服务会话、精简版系统都可能关掉合成器，换到本机正常登录的桌面再试。

---

## 十、已知限制

| 限制 | 说明 | 怎么补 |
|---|---|---|
| Android 目标未在真机验证 | 已验证可编译出 APK，未做真机安装与联调 | 用 `adb install` 装到手机跑一遍 |
| 自己写的 MQTT 客户端 | 只支持 QoS0/1，不支持 QoS2；TLS 参数留了但没测 | 换 MQTTnet 只需改 `MqttLiteClient` 一个类（接口按 MQTTnet 形状设计） |
| 轨迹存 JSONL，不是 SQLite | 开发期够用，数据量大了要换 | 加 `SqliteStore`，JSONL 作为导入格式 |
| 没做电子围栏下发 | 协议里留了 `cfg` 主题和 `Fence` 结构，还没接界面 | 一个 Picker + 一个命令 |
| 前台服务只保证"打开 App 后常驻" | Android 15 禁止从开机广播启动 dataSync 前台服务 | 不要承诺"开机自启" |
| MQTT-over-AT 桥接未实现 | 不同固件版本的 AT 语法差异大 | 先手工跑通 AT 序列，再写进代码 |

---

## 十一、后续计划

1. Android 真机安装与联调（含车辆帧在手机上的显示效果）
2. SQLite 存储，JSONL 作为导入格式
3. 电子围栏下发界面
4. MQTT-over-AT 桥接代码
5. 正式环境 TLS（8883）实测
