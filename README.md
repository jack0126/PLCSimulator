# PLCSimulator · 桌面级虚拟 PLC 仿真器

> 面向**上位机联调**的桌面级虚拟 PLC：在无真实硬件的环境下，为 HMI、组态软件、SCADA 或自研上位机程序提供一个可读写的 Modbus 从站设备，并内置梯形图引擎、面板模拟与 MCP 服务，可供大模型直接读写点位。

基于 **.NET 8 + Avalonia 12（MVVM）**（WPF 遗留入口并行保留），Modbus 协议栈自研、零外部协议依赖。

## ✨ 核心能力

| 能力 | 说明 |
|---|---|
| **Modbus TCP Server** | 默认监听 `:502`，支持多客户端并发、空闲超时踢除、UnitId 过滤 |
| **Modbus RTU Server** | 串口通信，CRC16 校验，静默 + 预期长度混合切帧 |
| **MQTT 通道** | 作为 MQTT 客户端连接 broker：周期发布面板点位遥测 JSON，订阅 Y/HR 写入指令 topic，断线自动重连；可选启用**内置 broker**（MQTTnet 内嵌服务端，默认 1883 仅本机），免装外部 broker 即可联调 |
| **OPC UA Server** | opc.tcp 服务器（默认 `:4840`，匿名 + SecurityPolicy None）：PLCSimulator/X|Y|IR|HR 地址空间（NodeId 为两位补零面板记法如 `X00`/`HR12`），Y/HR 可写、X/IR 只读 |
| **EtherNet/IP 适配器** | TCP `:44818` CIP 显式消息：Symbol 类符号寻址读写（端口名 + 0 基下标，如 X0/Y1/IR7/HR12），UDP ListIdentity 广播发现；不做 ForwardOpen 隐式 I/O |
| **通讯方式五选一** | 配置页下拉互斥启用 Modbus-TCP / Modbus-RTU / MQTT / OPC-UA / EtherNet-IP 之一，仅显示所选协议设置卡片，其余参数保留 |
| **四区寄存器模型** | 线圈 `0x` / 离散输入 `1x` / 输入寄存器 `3x` / 保持寄存器 `4x`（每区 65536 点），作为系统唯一状态源 |
| **手动编辑** | 四区表格与面板直接改值，寄存器多视图（十进制 / HEX / 二进制 / 浮点） |
| **梯形图（基础位逻辑）** | 表格化编辑器按梯级组织常开/常闭触点与线圈/置位/复位，另支持比较元件、能流取反/逻辑或与运算线圈（add/sub/mul/div/mod）及位运算线圈（and/or/xor，16 位无符号）；**自定义变量**（集合内声明 `$名`，启动时从 0xF000 起自动分配真实地址）；梯级拖拽排序与元件拖拽移动；集合支持保存与撤消集合；50ms 扫描执行，随主"启动/停止"联动，运行中实时高亮导通路径 |
| **Lua 脚本** | 内置 MoonSharp 硬沙箱 Lua 引擎：脚本页编辑 `scripts.lua`，`read_port`/`write_port` 四区读写（di/ir 为模拟传感器侧写入口）、`subscribe_port` 端口变化事件驱动订阅、`wait_ms` 节拍控制、`print` 输出脚本控制台；随主"启动/停止"联动，执行异常自动停用单脚本 |
| **面板页** | X/Y 指示灯面板模拟现场按钮与信号灯，点击翻转、双击弹出端口编辑框（通断/数值与端口说明一并修改），各点位可设端口说明（服务运行中锁定），四区名称前缀可自定义（默认 X/Y/IR/HR，自定义名是展示别名、面板/梯形图中规范名恒可解析；面板/梯形图记法随改名同步，MCP 与对外协议（MQTT/OPC-UA/EtherNet-IP）改名需重启对应服务、之后仅接受新端口名，梯形图文件恒存默认记法不受影响），支持一键弹出到独立窗口调试（关闭后自动迁回） |
| **报文级通讯日志** | hex 帧收发记录（RX/TX 着色），联调排障必备 |
| **快照持久化** | 四区值（稀疏）一键保存/载入（全量还原），面板页另有一键复位四区数据 |
| **设置导入/导出** | 工具栏设置菜单一键导出/导入 zip（设置 + 全部梯形图集合），导入后重启应用整体替换配置目录 |
| **MCP 服务** | 内置 Model Context Protocol 服务器（Streamable HTTP，默认 `http://127.0.0.1:8765/mcp`，兼容旧版 HTTP+SSE），可配置仅本机或开放局域网接入，随主服务启停联动 |

## 🖼 界面预览

**面板页** —— X/Y 指示灯模拟现场按钮与信号灯，中间可直改输入/保持寄存器，底部实时显示 Modbus 通讯日志：

![面板页](assets/plc-tab.png)

**梯形图页** —— 表格化梯级编辑器，运行中实时扫描并高亮导通路径：

![梯形图页](assets/ladder-tab.png)

**MCP 服务页** —— 一键接入大模型，展示端点、点位权限与可用工具：

![MCP 服务页](assets/mcp-tab.png)

## 🚀 快速开始

### 环境要求

- .NET 8 SDK（Windows；Avalonia 入口本身跨平台，当前验证与发布以 Windows 为主）

### 构建与运行

```bash
# 构建整个解决方案
dotnet build PLCSimulator.slnx

# 运行主程序（Avalonia，当前主入口）
dotnet run --project src/PLCSimulator.App.Avalonia

# 运行测试
dotnet test tests/PLCSimulator.Core.Tests

# 发布 self-contained 单目录（PostBuild 自动打包 PLCSimulator-avalonia-v<版本>.zip，需 PATH 中有 7z）
dotnet publish src/PLCSimulator.App.Avalonia -c Release -r win-x64 --self-contained

# 遗留 WPF 入口（与 Avalonia 版并行保留，UI 逐页比对期间可随时回退）
dotnet run --project src/PLCSimulator.App
dotnet publish src/PLCSimulator.App -c Release -r win-x64 --self-contained
```

## 📘 使用指南

### 地址使用约定

四区每区固定 65536 点，建议按用途划分地址段：

| 地址段 | 用途 |
|---|---|
| `0 ~ 999` | 与上位机/现场 I/O 映射的点位（面板 X/Y、Modbus 主站实际读写的地址） |
| `0xF000 ~ 0xFFFF` | **梯形图自定义变量保留段**（每区 4096 点，引擎启动时自动分配，不与外部映射） |

### 梯形图自定义变量

每个梯形图集合可在页面底部"变量定义区"声明变量（类型 Y=线圈 / HR=保持寄存器 + 名称 + 说明，旧文件中的 X/IR 变量载入后显示为空、改选即迁移），触点/线圈目标与运算线圈操作数直接写 `$变量名` 引用，免去记具体地址：

- 命名规则：字母开头、仅字母与数字、区分大小写；引用一律带 `$` 前缀（如 `$Light`）
- **地址自动分配**：点击"启动"时按 集合列表顺序 → 声明顺序，对每区从 `0xF000` 起依次分配真实地址，并把 `$引用` 回写为真实地址
- 引用未声明或区类型不匹配时，所在梯级自动停用并在状态栏提示，不影响其余梯级
- 集合编辑（增删梯级/改元件/变量）后点集合列表项出现的"保存"按钮落盘到 `%AppData%\PLCSimulator\Ladders\<集合名>.xml`，关窗时也会提示保存未保存的修改；集合列表项另提供"**撤消集合**"按钮（与"保存"按钮同条件启用，即有未保存修改时才可点），从该集合已保存的文件恢复并丢弃未保存的修改

### Lua 脚本

主窗口"脚本"Tab（梯形图之后）内置 MoonSharp 硬沙箱 Lua 引擎，编辑 `%AppData%\PLCSimulator\scripts.lua`（首次启动自动落盘示例代码、默认不启用），顶部「启用脚本」勾选为唯一开关，随主"启动/停止"联动执行：

- `read_port(type, addr)` / `write_port(type, addr, value)`：四区读写（地址 0 基，与四区表格一致；区号 type：ci=0 线圈 / di=1 离散输入 / ir=3 输入寄存器 / hr=4 保持寄存器；di/ir 为模拟传感器侧写入口，主站协议不可写这两个区）
- `subscribe_port(type, addr, fn)` / `unsubscribe_port(type, addr)`：端口值变化事件驱动回调 `fn(type, addr, value)`（写同值不触发、数据区复位不触发），可用于现场信号联动模拟
- `wait_ms(ms)` 阻塞当前脚本线程控制节奏（不影响其他脚本）；`print(...)` 输出底部日志区"脚本控制台"卡片

沙箱白名单提供 basic/string/math/table/bit32/错误处理/元表/JSON，无 io/os/require/load 与任何 CLR 互操作——脚本无文件、网络、系统访问能力；执行异常自动停用该脚本，不影响其余脚本。完整 API 语义、线程模型与示例见 [docs/脚本API说明.md](docs/脚本API说明.md)。

### MCP 服务

1. 启动主程序，在配置页勾选启用 MCP 服务（可选是否仅监听 127.0.0.1）
2. 点击主界面"启动"，MCP 服务随 Modbus 主服务一同启动
3. 在 MCP 客户端中接入端点 `http://127.0.0.1:8765/mcp`（Streamable HTTP）

MCP 工具列表：

| 工具 | 说明 |
|---|---|
| `list_panel_points` | 列出面板点位、端口说明与当前值（只读） |
| `read_x` / `read_y` | 读取 X/Y 位区 |
| `write_y` | 写入 Y 位区 |
| `read_ir` / `read_hr` | 读取输入/保持寄存器 |
| `write_hr` | 写入保持寄存器 |

读写地址仅接受面板记法（默认 `X00` / `Y00` / `IR00` / `HR00`；区前缀可在配置页自定义，自定义后 MCP 仅接受服务启动时快照的新端口名，旧规范名不再解析，改名需重启 MCP 服务生效）；端口说明（如 `Y00(照明灯开关)`）仅用于把业务意图映射到地址，不能作为读写地址，可先调 `list_panel_points` 查询。

### 演示客户端

**McpChatDemo** —— 独立控制台程序，演示「大模型 → MCP 工具 → PLC 点位」的完整链路：连接 PLCSimulator 的 MCP 服务，列出工具，由大模型决定是否调用工具并自动执行，输出最终回答。

运行前在 `McpChatDemo/Program.cs` 顶部的配置区修改 MCP 端点、大模型 Base URL、API Key 与模型名，然后：

```bash
dotnet run --project McpChatDemo
```

**MCP 服务页聊天演示**

![McpChatDemo](assets/mcp-chat-demo.png)

**OpcUaDemo / EtherNetIPDemo / MqttDemo** —— 三个协议通道的控制台演示客户端（均已挂入解决方案）：

- `OpcUaDemo`：OPC UA 客户端浏览/监视/单点读写，经 AccessLevel 判可写、不硬编码区名
- `EtherNetIPDemo`：EtherNet/IP 显式消息读写、ListIdentity 发现与监视，端口名读 `settings.json` 按面板补零记法
- `MqttDemo`：MQTT 遥测订阅/读写，可独立拉起内置 broker（复用 Core 组件，默认仅本机）

三者均提供 `check` 子命令一键全自动验证通道行为（`dotnet run --project OpcUaDemo -- check` 等）。

### 模拟量仿真（输入寄存器 3x / 保持寄存器 4x）

不仿真物理过程，但两类寄存器可分别充当"虚拟传感器输入"与"设定值/模拟量输出"，供上位机按真实点位联调：

| 对比项 | 输入寄存器 `3x`（IR） | 保持寄存器 `4x`（HR） |
|---|---|---|
| **仿真定位** | 虚拟传感器的模拟量**输入** | 下发给执行设备的**设定值** / 模拟量输出通道 |
| **典型场景** | 重量传感器称重值、温度传感器实测值（1 字标度如 0.1 kg / 0.1℃，或双字组合表示 32 位/浮点） | 空调目标温度、目标重量/配料量、压力设定、速度给定、PID 参数 |
| **值注入方式** | 四区表格手动改值、模拟升温/称重变化序列 | 上位机直接写入，或梯形图赋值线圈转发 |
| **Modbus 功能码** | `04` 读（上位机侧只读，与现场模拟量输入行为一致） | `03` 读、`06`/`16` 写（双向可读写） |
| **梯形图侧消费** | 比较触点做阈值判断（超限报警、区间联锁），赋值/运算线圈做换算与传递 | 与 `IR` 实测值比较做联锁/报警，设定值可换算后转发到输出点位 |
| **MCP 工具** | `read_ir` 回读（改值走手动编辑，符合"现场侧驱动"语义） | `read_hr` / `write_hr`，大模型可直接下发/回读设定值，模拟改参数联调 |

## 🏗 架构

```text
上位机 / HMI ──Modbus/MQTT/OPC UA/EnIP──▶ 通讯通道（模块化） ──▶ PLC 数据区（唯一状态源）
                                             ▲
                     梯形图引擎 / Lua 脚本 / 手动编辑 ───┘
                                             ▲
                     Avalonia 前端（MVVM）───┘   MCP 服务 ──▶ 大模型客户端
```

- **Core 与 UI 严格分离**：`PLCSimulator.Core` 为纯逻辑库（net8.0，仅依赖 System.IO.Ports），协议栈可被控制台程序复用；UI 层再分三块——`PLCSimulator.App.Shared`（ViewModels / MCP / 设置与梯形图存取等 UI 无关逻辑，net8.0）、`PLCSimulator.App.Avalonia`（Avalonia 主入口，net8.0）与 `PLCSimulator.App`（WPF 遗留入口，net8.0-windows），双应用工程共用同一份共享代码
- 通信服务、梯形图引擎、UI、MCP 工具四方全部围绕 `PlcDataStore` 读写，彼此解耦

### 项目结构

```text
PLCSimulator.slnx
├── src/
│   ├── PLCSimulator.Core/          # 纯逻辑库（net8.0）
│   │   ├── Data/                   # PlcDataStore（含 PortChanged 写变化事件）、浮点编解码、快照、目标引用、Notation 端口名
│   │   ├── Communication/          # ICommChannel 通道抽象与点位快照
│   │   ├── Modbus/                 # 自研协议栈：Crc16、Frames、TcpServer、RtuServer
│   │   ├── Mqtt/                   # MQTT 通道（MQTTnet 客户端 + 内置 broker）与载荷编解码
│   │   ├── OpcUa/                  # OPC UA 通道（参考栈服务器、地址空间、节点管理）
│   │   ├── Enip/                   # EtherNet/IP 通道（自研封装层 + CIP 显式消息）
│   │   ├── Scripting/              # Lua 脚本引擎（MoonSharp 硬沙箱、独立线程、端口事件订阅）
│   │   ├── Ladder/                 # 梯形图引擎、程序模型、自定义变量、XML 存取
│   │   └── Logging/                # TrafficLog 报文日志
│   ├── PLCSimulator.App.Shared/    # 共享前端库（net8.0，WPF/Avalonia 双入口引用）
│   │   ├── Mcp/                    # MCP 服务主机、面板工具、调用日志
│   │   ├── ViewModels/             # 四区/梯形图/脚本/面板/各通讯通道/通讯日志/MCP 等 VM（零 UI 框架依赖）
│   │   ├── SettingsStore.cs        # settings.json 读写 + 设置导入/导出 zip（含 scripts.lua）
│   │   ├── LadderStore.cs          # 梯形图集合文件存取（%AppData%\PLCSimulator\Ladders）
│   │   ├── ScriptStore.cs          # Lua 脚本单文件存取（%AppData%\PLCSimulator\scripts.lua，原子替换）
│   │   └── UiDispatcher.cs         # UI 线程派发抽象 + ThemeManager 主题平台钩子
│   ├── PLCSimulator.App.Avalonia/  # Avalonia 前端（net8.0，主入口）
│   │   ├── Views/                  # 对应页面与对话框（.axaml，含 DialogService 模态泵、ScriptView 脚本页）
│   │   ├── Behaviors/              # 表格编辑态跟踪、梯级拖拽排序、元件拖拽移动等附加行为
│   │   ├── Themes/                 # Controls.axaml 全局样式 + Light/Dark 主题字典
│   │   └── Platform.cs             # 平台钩子注册（UiDispatcher / ThemeManager）
│   └── PLCSimulator.App/           # WPF 遗留前端（net8.0-windows，并行回退入口）
│       ├── Views/                  # 对应 WPF 页面与对话框（XAML，含 ScriptView 脚本页）
│       ├── Behaviors/              # 对应 WPF 拖拽/编辑行为
│       └── Themes/                 # 主题样式
├── tests/
│   └── PLCSimulator.Core.Tests/    # xUnit 单元测试（含 socket 级 TCP 集成测试）
├── McpChatDemo/                    # 控制台 Demo：MCP 客户端 + OpenAI 兼容大模型
├── OpcUaDemo/                      # 控制台 Demo：OPC UA 客户端（浏览/监视/读写/check）
├── EtherNetIPDemo/                 # 控制台 Demo：EtherNet/IP 显式消息客户端（读写/发现/check）
├── MqttDemo/                       # 控制台 Demo：MQTT 订阅/读写/独立内置 broker（check）
├── VersionHistory.md               # 版本记录
└── docs/
    ├── PLC仿真器设计方案.md         # 完整设计方案（v1.15）
    ├── 梯形图使用说明.md           # 梯形图功能使用说明
    └── 脚本API说明.md              # Lua 脚本 API 语义、沙箱边界与示例
```

## 🛠 技术选型

| 项目 | 选型 |
|---|---|
| 运行时 | .NET 8 (LTS) + Avalonia 12.1.2（主入口）+ WPF（遗留入口） |
| MVVM | CommunityToolkit.Mvvm |
| Modbus 协议栈 | 自研（TCP/RTU，约 500 行，无外部依赖） |
| MQTT 客户端 | MQTTnet 4.x |
| OPC UA 服务器 | OPCFoundation.NetStandard.Opc.Ua.Server 1.5.x |
| EtherNet/IP | 自研（封装层 + CIP 显式消息子集，无外部依赖） |
| Lua 脚本引擎 | MoonSharp 2.0.0（Preset_HardSandbox 硬沙箱白名单） |
| MCP | ModelContextProtocol.AspNetCore |
| 序列化 | System.Text.Json（快照/配置）+ XML（梯形图） |
| 串口 | System.IO.Ports |
| 单元测试 | xUnit |

## 📐 设计边界（明确不做）

- 梯形图不提供并联支路、定时器/计数器与数据传送指令等专用元件，但可经现有元件组合等效实现：
  - **并联支路** → 逻辑或触点（`or`）：上游能流与位地址做逻辑或，等效于并联分支
  - **计数器** → 运算线圈 `add`：条件每次导通时累加 1，配合比较触点判定计数值（累加值建议使用集合自定义 `$变量`）
  - **计时器** → 运算线圈 `add` × 扫描周期：梯级导通期间按 50ms 间隔累加，比较触点换算出经过时间（如 +20 计满即 1s；累加值同上）
  - **数据传送** → 赋值线圈（`dest = 操作数`）：寄存器间直接复制值
- 不做被控对象（电机、阀门等）物理过程仿真；但可用**输入寄存器 `3x` 模拟传感器模拟量输入、保持寄存器 `4x` 模拟设定值/模拟量输出**（见上文"模拟量仿真"）
- 不支持 S7（Modbus / MQTT / OPC UA / EtherNet/IP 已按通道模块化架构接入，其余协议按设计方案 §4.4 接入清单扩展）

## 📖 文档

详细设计见 [docs/PLC仿真器设计方案.md](docs/PLC仿真器设计方案.md)（当前版本 v1.15，对应实现 v1.1.1 + 未发布改动，含 Avalonia UI 迁移与 Lua 脚本引擎）；梯形图功能详见 [docs/梯形图使用说明.md](docs/梯形图使用说明.md)，Lua 脚本 API 详见 [docs/脚本API说明.md](docs/脚本API说明.md)，版本变更见 [VersionHistory.md](VersionHistory.md)。

## 📄 许可证

本项目基于 [MIT License](LICENSE) 开源。
