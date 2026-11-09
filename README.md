# 电动车卫士（EbikeMonitor）—— 上位机软件

> 课题：基于 STM32 与 GNSS-IMU 的电动自行车异常移动定位报警终端设计
> 本文档对应"上位机"部分：终端 → 4G → MQTT Broker → C# 上位机（手机 App / PC）

---

## 一、这是什么

一个完整可运行的上位机工程。它包含：

| 项目 | 作用 | 能不能现在跑 |
|---|---|---|
| `EbikeMonitor.Core` | 协议、设备状态、坐标转换、轨迹算法、MQTT 客户端与 Broker | ✅ 已验证 |
| `EbikeMonitor.TestBroker` | 本地 MQTT Broker，不用装 EMQX/Docker | ✅ 已验证 |
| `EbikeMonitor.Simulator` | 终端模拟器，6 个预置场景，假装你的 STM32 在车上 | ✅ 已验证 |
| `EbikeMonitor.Probe` | 控制台版上位机，联调/验收工具 | ✅ 已验证 |
| `EbikeMonitor.SelfTest` | 18 项核心自检，一条命令出结论 | ✅ 全绿 |
| `EbikeMonitor.App` | MAUI 上位机（Android APK + Windows exe） | ✅ Windows 目标编译通过 / ⚠️ 运行未验证 |

**已验证的事实**（我在本机实际跑过）：

- 18 项自检全部通过（几何、坐标、协议、去重、状态机、MQTT 全链路）
- 终端 → Broker → 上位机 全链路连通
- **App 离线期间发出的告警，重连后被 Broker 补发**（5 条，一条不丢）
- **MAUI 上位机的 Windows 目标编译通过**（`net9.0-windows10.0.19041.0`，0 警告 0 错误）
- MAUI 运行时未验证：我的构建会话里没有 `dwm.exe`（桌面合成器），WinUI 3 无法启动，
  与代码无关。你在正常桌面上双击 exe 即可，闪退会记录到 `%TEMP%\ebapp-crash.txt`。
- 界面已按 iOS 系统风格重做（见 `docs/界面改造说明与后续完善计划.docx`），
  车辆展示用 24 角度 × 5 车漆色的预渲染帧序列，不依赖 GPU。

---

## 二、30 秒跑起来

### 方式 A：双击（推荐，不用敲命令）

| 双击这个 | 会发生什么 |
|---|---|
| **`启动上位机.cmd`** | 编译并打开上位机窗口 |
| **`一键演示.cmd`** | 自动开 4 个窗口：Broker + 模拟终端 + 上位机 + 控制台监控 |

> `.cmd` 文件已经转成 GBK + CRLF 编码，中文不会乱码。
> 不要直接双击 `build-app.ps1`——Windows 默认用记事本打开它。

### 方式 B：命令行

需要：.NET SDK 8 或 9（`dotnet --version` 能出结果就行）。

```powershell
cd EbikeMonitor
dotnet build
```

然后开**三个终端**，依次执行：

```powershell
# 终端 1：本地 Broker
dotnet run --project src/EbikeMonitor.TestBroker

# 终端 2：模拟终端（推车场景，4 倍速）
dotnet run --project src/EbikeMonitor.Simulator -- --scenario push --speed 4

# 终端 3：控制台版上位机
dotnet run --project src/EbikeMonitor.Probe
```

终端 3 里应该看到：

```
▲▲ 告警 [推车移动] EB001  15:33:14
   位置 31.230413,121.473691  精度 ±3.0m  来源 GNSS  置信 95%
   特征 Δ|a|=52mg; 窗口方差=0.31; v=0.7m/s 持续4s; Δθ=3°
   地图 https://uri.amap.com/marker?position=121.478214,31.228471&name=EB001
```

在终端 3 里输入 `list` 看设备表，`arm EB001` / `disarm EB001` 试下行命令。

> 想验证"断线不丢告警"：先 Ctrl+C 关掉终端 3，让模拟器跑一遍 push，再重新启动 Probe ——
> 离线的告警会被补发出来，Broker 日志里会有 `补发离线消息 N 条`。

---

## 三、目录结构

```
EbikeMonitor/
├─ EbikeMonitor.sln              # 5 个可编译项目（Core/工具/自检）
├─ README.md                     # 你正在看的这份
├─ docs/protocol.md              # 通信协议规范（论文可直接引用）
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
│     ├─ Views/                  # 全部界面：MainView + 4 个内容页（.xaml + .xaml.cs）
│     ├─ ViewModels/             # 每个视图一个 VM，CommunityToolkit.Mvvm
│     ├─ Controls/               # 自绘控件：TabBar / 车辆展示 / 电量环 / 分段器
│     ├─ Services/               # MonitorHub（连接中枢）、配置、Web 资源
│     ├─ Themes/IOSTheme.xaml    # iOS 风格设计系统（颜色/字号/控件样式）
│     ├─ Images/                 # ★ 所有图片资产（图标/启动图/帧序列）都在这里
│     │  ├─ AppIcon/             # 应用图标源文件（appicon.svg + appiconfg.svg）
│     │  ├─ Splash/              # 启动图源文件（splash.svg）
│     │  └─ Vehicle/             # 24 角度 × 5 车漆色 = 120 张预渲染帧
│     ├─ Raw/                    # map.html / vehicle.html / three.min.js
│     └─ Platforms/              # Android 前台服务、Windows 入口
├─ tools/
│  ├─ docker-compose.yml         # EMQX 一键起
│  └─ render_vehicle_frames.py   # 离线渲染车辆帧序列（24 角度 × 5 车漆色）
└─ data/                         # 轨迹落盘默认目录
```

> **目录约定**：Core 层的"协议三件套"（报文 DTO、主题、JSON 编解码）都在 `Models/` 下，
> 因为它们本质上是同一层概念——协议的词汇表。App 层所有 XAML 都在 `Views/`（页面）
> 或 `Themes/`（资源字典）里，不再散在项目根目录。
> 资源没有 `Resources/` 这一层包装，`Images/` `Raw/` 直接挂在 App 项目根下；
> **所有图片（图标、启动图、车辆帧序列、以后的插图）统一收在 `Images/` 下**，
> 按用途分子目录（`AppIcon/` `Splash/` `Vehicle/`），新增图片就再开一个子目录，
> 不要散落在项目根或塞进 `Raw/`（`Raw/` 只放 html/js 这类代码资源）。
> 注意 `MauiIcon` / `MauiSplashScreen` 不会自动发现 `Images/` 下的文件，路径在
> `EbikeMonitor.App.csproj` 里写死，移动这些 svg 时要同步改 csproj。

---

## 四、分步教程（按顺序做，每步都有验收标准）

### Step 0 · 环境

```powershell
dotnet --version          # 8.x 或 9.x
```

MAUI 部分还需要：Visual Studio 2022（勾选 **.NET Multi-platform App UI 开发** 工作负载）+ JDK 17 + Android SDK。

**验收**：`dotnet build` 成功，`dotnet run --project src/EbikeMonitor.SelfTest` 全绿。

---

### Step 1 · 先跑通链路，一行代码都不写

照第二节做。这一步的目的是：**在你还没有任何硬件的时候，确认协议是对的**。

**验收**：Probe 里能看到 EB001 上线、收到 MOVE 告警。

---

### Step 2 · 读协议（30 分钟）

打开 `docs/protocol.md`，重点看三件事：

1. 主题结构 `ebike/{设备号}/{消息类型}`
2. 每条消息的字段和 QoS
3. 为什么 `state` 用 retained、`alarm` 用 QoS1

**验收**：能回答"如果手机 App 被系统杀掉 5 分钟，期间的告警会不会丢？"（答案：不会，见协议文档第 4 节）

---

### Step 3 · 跑一次自检

```powershell
dotnet run --project src/EbikeMonitor.SelfTest
```

这 18 项就是论文"测试"章节的素材。想加新检查，照着 `Program.cs` 里 `Check(...)` 的样子写。

**验收**：`通过 18 项，失败 0 项`。

---

### Step 4 · 看懂 Core 怎么被用起来

按这个顺序读，每读完一个文件回头看看 Probe 里怎么用的：

1. `Models/Messages.cs` —— 报文长什么样
2. `Models/MqttTopics.cs` —— 主题怎么拼
3. `Models/MonitorJson.cs` 的 `UplinkParser` —— 一条消息怎么变成强类型对象
4. `App/DeviceRegistry.cs` 的 `Handle` —— 怎么更新设备视图
5. `Probe/Program.cs` 的 `OnMessage` —— 三行代码接上

**验收**：你能自己加一个 `TAMPER`（拆卸）告警类型，从前端显示到 Probe 打印全通。

---

### Step 5 · 编译 MAUI 上位机

**建议先编 Windows 版**，它不需要 Android SDK 和 JDK，而且答辩投屏就用它：

```powershell
.\build-app.ps1                  # 自动判断：环境全就编 APK，不全就编 Windows
.\build-app.ps1 -Run             # 编完直接启动
```

第一次运行 PowerShell 可能被策略拦住，用这个绕开：

```powershell
powershell -ExecutionPolicy Bypass -File .\build-app.ps1 -Run
```

要出 APK（手机装）时，先按 `docs/setup-android.md` 装 Android SDK + JDK 17，
然后：

```powershell
.\build-app.ps1 -Target android
```

**验收**：窗口打开，底栏有「设备 / 地图 / 告警」三个页签。

---

### Step 6 · 手机连电脑（同一 WiFi）

1. 电脑上 `ipconfig` 查局域网 IP，例如 `192.168.1.10`
2. 手机和电脑连同一个 WiFi
3. 启动 Broker 时**不要**加 `--bind 127.0.0.1`（默认监听 `0.0.0.0`）
4. Windows 防火墙弹窗选"允许专用网络"
5. App 里服务器地址填 `192.168.1.10`，端口 `1883`，点连接

**验收**：手机上能看到模拟器发出的告警。

> Android 模拟器访问宿主机用 `10.0.2.2`，不是 `127.0.0.1`。

---

### Step 7 · 真正的 4G 联调

⚠️ **重要**：上位机不需要 4G。你的电脑/手机连 WiFi 就能访问 Broker，4G 是**终端那一侧**的事。

要买的东西：

| 买这个 | 不要买这个 |
|---|---|
| **Air780E 开发板（USB 版）**，约 30–50 元，带 Type-C、SIM 卡槽、天线 | 普通"USB 4G 上网卡/随身 WiFi"（华为 E8372 那类） |
| 理由：它插电脑就是一个串口，可以用 AT 指令让它自己发 MQTT，**没有 STM32 也能验证 4G 链路** | 理由：它只能给电脑供网，没有 AT 口，当不了 MQTT 终端 |

联调顺序（等硬件到了按这个走）：

1. 板子插电脑，设备管理器看是哪个 `COMx`
2. 用串口助手发 `AT`，回 `OK` → 模块活着
3. `AT+CPIN?` → `READY`；`AT+CSQ` → 信号值
4. `AT+CGATT?` → `1`（附着网络成功）
5. 按 Air780E 的 AT 手册发 MQTT 连接/发布指令
6. 把 Broker 部署到云服务器（见 Step 8），板子直接发公网

> 我把 MQTT-over-AT 的桥接代码留到下一版了：不同固件版本的 AT 语法差异很大，
> 贸然给一份没在你板子上验证过的代码，反而是坑。先用串口助手手工跑通，
> 把可用的 AT 指令序列记下来，再写进代码。

---

### Step 8 · 换 EMQX（正式部署）

本地 TestBroker 只够开发用。答辩前换成 EMQX：

```yaml
# tools/docker-compose.yml
services:
  emqx:
    image: emqx/emqx:5
    ports: ["1883:1883", "18083:18083", "8883:8883"]
```

```powershell
docker compose -f tools/docker-compose.yml up -d
```

控制台 `http://localhost:18083`（默认 `admin/public`），能看到客户端、订阅、消息速率。

云服务器（2C2G 轻量即可）上装 EMQX 后，把 App 的服务器地址改成公网 IP 或域名。
**正式环境要开 8883 + TLS**，别把 1883 明文暴露在公网。

---

## 五、4G 这件事（专门澄清）

```
错误理解：终端 --4G--> 上位机
正确理解：终端 --4G--> MQTT Broker <--WiFi/4G--> 上位机
```

Broker 是中枢，手机和电脑都只是"连到 Broker 的客户端"。所以：

- 上位机用 WiFi、网线、4G 都行，**无所谓**
- 4G 只影响终端，而终端那块（Air780E）本来就带 4G
- 你买 USB 4G 模块的唯一价值是：**在 STM32 还没做好的时候，用 AT 指令替代 MCU 发数据**

---

## 六、关键设计（论文里直接可用）

### 1. 三级链路，不是点对点

终端 → Broker → App。这意味着"报警时延"由三段组成：终端上报、Broker 转发、App 接收。
指标里的"≤10 s"必须拆开测，否则答辩被问"你这 10 秒是测的哪一段"会答不上来。

### 2. cleanSession = false 是"告警不丢"的关键

MQTT 的会话机制：客户端用**固定 clientId** + `cleanSession=false` 连上 Broker 并订阅后，
即使它断线，Broker 也会把 QoS1 消息排队；它下次用同一个 clientId 连上来，消息补发。

我们在自检里验证了这一点：

```
✓ 离线期间 QoS1 告警在重连后补发
```

这就是"手机被系统杀掉、告警也不会丢"的实现原理。**clientId 必须固定**，
不能用 `Guid.NewGuid()`，否则每次都是新会话，永远接不上。

### 3. retained 状态：App 冷启动 1 秒还原全部设备

终端把 `state` 用 `retain=true` 发布（QoS1）。Broker 给每个主题保存最后一条。
App 一订阅，立刻收到全部设备的最后状态，不用等下一次心跳（可能 12 小时之后）。

```
✓ retained 状态：新订阅者立刻拿到
```

### 4. seq 去重

QoS1 是"至少一次"，会重复投递。不去重，轨迹回放就会出现"折返线"。
`SeqGate` 用"单调最大值 + 最近窗口"处理：新序号放行，重复丢弃，乱序首包放行一次。

### 5. 坐标系：为什么必须转 GCJ-02

GNSS 输出 WGS-84，高德/腾讯底图用 GCJ-02，两者在国内差 **200～700 m**。
不转，车停在楼里、图钉在马路上。转换在 `CoordTransform` 里，界面显示前转，存储和上报保持 WGS-84。

### 6. 双色轨迹：把"失锁推算"画出来

- 蓝色实线 = GNSS 定位点（`src=G`）
- 橙色虚线 = IMU 推算点（`src=I`）
- 半透明圆 = 当前精度/置信半径（`acc` 字段）

这是你开题报告 4.4 节"失锁推算 + 置信度"最直观的展示方式，答辩时一张截图能顶三页文字。

---

## 七、常见问题

**Q：`dotnet run` 报找不到 SDK / 版本不匹配**
→ `dotnet --list-sdks` 看有没有 8.x 或 9.x。本项目 TFM 是 `net8.0`，装了 9 的 SDK 也能编。

**Q：模拟器连不上 Broker**
→ 先确认 TestBroker 已经起来；再确认端口没被占用（`netstat -ano | findstr 1883`）。

**Q：手机上连不上电脑**
→ 90% 是防火墙。控制面板 → Windows Defender 防火墙 → 允许应用通过防火墙 → 勾上 `EbikeMonitor.TestBroker`，只勾"专用"。

**Q：地图一片空白**
→ `map.html` 从 CDN 加载 Leaflet，需要联网。答辩现场没网的话，把 Leaflet 的 js/css 下载到 `Raw/` 并把 `<script src>` 改成本地相对路径。

**Q：车辆页没有车的图片**
→ 帧序列在 `Images/Vehicle/`，构建时会复制到输出目录的 `Images/Vehicle/`。
确认那 120 个 png 在不在；不在就重新生成：

```powershell
python tools\render_vehicle_frames.py    # 24 角度 × 5 车漆色 = 120 张 PNG
```

> 渲染需要 headless Edge，用 SwiftShader 软件渲染，不需要独显。
> 改了 `Raw/vehicle.html` 里的模型后，重跑上面这条命令即可。

**Q：车辆能做成能连续旋转的真 3D 吗**
→ 可以，但当前环境（远程桌面/无 GPU）下 WebView2 跑 WebGL 会把进程带崩，
所以默认用预渲染帧序列。要上真 3D，建议改用 SkiaSharp 自绘（不依赖 WebView），
或只给 Windows 端保留 three.js 路线。详见 `docs/界面改造说明与后续完善计划.docx`。

**Q：MAUI 编译报错说找不到 Android SDK**
→ VS 安装器里补装 ".NET MAUI" 工作负载，并在 VS 选项里指定 Android SDK 路径。

**Q：`dotnet build` 整个解决方案报"生成失败"但 0 个错误**
→ 极少数环境下并行构建会出这个怪现象，加 `-m:1` 串行构建即可：
`dotnet build EbikeMonitor.sln -m:1`。本项目各项目单独构建都是正常的。

**Q：Windows 版双击闪退，没有任何提示**
→ 先看 `%TEMP%\ebapp-crash.txt`（程序内置了崩溃日志，托管异常都会写进去）。
如果这个文件不存在，说明崩在 WinUI 原生层，最常见原因是**当前会话没有桌面合成器**：

```powershell
Get-Process dwm      # 查不到进程 = WinUI 3 起不来
```

远程桌面、服务会话、精简版系统都可能关掉合成器。换到本机正常登录的桌面再试。

---

## 八、已知限制（别在答辩时被问倒）

| 限制 | 说明 | 怎么补 |
|---|---|---|
| MAUI 只验证到"编译通过" | Windows 目标编译通过（384 个文件、自包含）；我的构建会话没有 `dwm.exe`，WinUI 3 起不来，所以运行时没验证 | 你双击 exe 跑一次；闪退看 `%TEMP%\ebapp-crash.txt` |
| 自己写的 MQTT 客户端 | 只支持 QoS0/1，不支持 QoS2；TLS 参数留了但没测 | 换 MQTTnet 只需改 `MqttLiteClient` 一个类（接口是按 MQTTnet 形状设计的） |
| 轨迹存 JSONL，不是 SQLite | 开发期够用，数据量大了要换 | 下一版加 `SqliteStore`，JSONL 作为导入格式 |
| 没做电子围栏下发 | 协议里留了 `cfg` 主题和 `Fence` 结构，还没接界面 | 一个 Picker + 一个命令就行 |
| 前台服务只保证"打开 App 后常驻" | Android 15 禁止从开机广播启动 dataSync 前台服务 | 别承诺"开机自启" |

---

## 九、下一步

1. 跑 Windows 版：`.\build-app.ps1 -Run`，把闪退或异常截图发我
2. 要手机演示：按 `docs/setup-android.md` 装 Android SDK + JDK 17，再 `-Target android`
3. 买 Air780E 开发板，先用串口助手把 AT 流程走通
4. 我把 SQLite 存储 + 围栏下发补上
5. 你把 `docs/protocol.md` 里的表格贴进论文第四章
