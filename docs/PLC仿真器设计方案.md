# PLCSimulator · PLC 仿真器设计方案（C# / Avalonia）

> 版本：v1.15（未发布：Lua 脚本引擎）　日期：2027-01-02　状态：v1.1.1 已发布（含 Avalonia 迁移）；未发布改动已实现——Lua 脚本引擎、配置按钮 ToolTip 文案

## 1. 产品定位

面向**上位机联调**的桌面级虚拟 PLC：在无真实硬件的环境下，为 HMI、组态软件、SCADA 或自研上位机程序提供一个可读写的 Modbus 从站 / OPC UA 服务器 / EtherNet/IP 适配器 / MQTT 数据接入设备；同时内置 **MCP 服务**，可供大模型客户端直接读写点位。

核心能力：

- **Modbus TCP Server**（默认 :502，支持多客户端并发，空闲超时踢除）
- **Modbus RTU Server**（串口，CRC16 校验，静默 + 预期长度混合切帧，配置页启停）
- **MQTT 通道**（作为 MQTT 客户端连接 broker：周期发布面板点位遥测 JSON，订阅 Y/HR 写入指令 topic，断线自动重连，配置页启停；可选启用**内置 broker**——MQTTnet 内嵌服务端，默认 1883 仅本机，免装外部 broker）
- **OPC UA Server**（opc.tcp 服务器供上位机客户端接入：PLCSimulator/X|Y|IR|HR 地址空间，匿名 + SecurityPolicy None，Y/HR 可写、X/IR 只读，配置页启停）
- **EtherNet/IP 适配器**（TCP:44818 CIP 显式消息：Symbol 类符号寻址读写 X0/Y1/IR7/HR12，UDP ListIdentity 广播发现；不做 ForwardOpen 隐式 I/O，配置页启停）
- **通讯方式五选一**（配置页下拉互斥启用 Modbus-TCP / Modbus-RTU / MQTT / OPC-UA / EtherNet-IP 之一：仅显示并开启所选协议卡片，其余协议参数保留、卡片隐藏）
- **MCP 服务**（Model Context Protocol 服务器，Streamable HTTP，默认 `http://127.0.0.1:8765/mcp`，兼容旧版 HTTP+SSE，随主服务启停联动，开放面板可见点位给大模型读写）
- **四区寄存器模型**：线圈 0x / 离散输入 1x / 输入寄存器 3x / 保持寄存器 4x（每区固定 65536 点）
- **手动编辑**：四区表格与面板直接改值，寄存器多视图（十进制/HEX/可点击二进制/浮点）；面板页一键复位四区数据
- **梯形图（基础位逻辑）**：表格化编辑器按梯级组织触点与线圈，支持常开/常闭/上升沿/下降沿触点、比较元件、能流取反/能流逻辑或，线圈/置位/复位/赋值/运算线圈（add/sub/mul/div/mod）与位运算线圈（and/or/xor，16 位无符号）；**自定义变量**（集合内声明 `$名`，启动时从 0xF000 起自动分配真实地址）；梯级拖拽排序与元件拖拽移动；具名集合管理（手动"保存"落盘）、全部集合同时参与 50ms 扫描（随主窗口"启动/停止"联动，配置页可整体启用/停用），运行中实时高亮导通路径
- **Lua 脚本**（MoonSharp 硬沙箱引擎，见 4.12）：脚本页编辑 `scripts.lua`，`read_port`/`write_port` 四区读写（di/ir 为模拟传感器侧写入口）、`subscribe_port` 端口变化事件驱动订阅、`wait_ms` 节拍控制、`print` 输出脚本控制台；随主"启动/停止"联动，执行异常自动停用单脚本
- **面板页**：X/Y 指示灯面板模拟现场按钮与信号灯，点击翻转，双击弹出端口编辑对话框（X/Y 通断值与说明、IR/HR 数值与说明统一编辑），各点位可设端口说明（服务运行中锁定），支持一键弹出到独立窗口调试（关闭后自动迁回面板页），直观演示联调效果
- **报文级通讯日志**：hex 帧收发记录（RX/TX 着色），另有 MCP 连接与调用日志，联调排障必备
- **快照持久化**：四区值（稀疏）一键保存/载入（全量还原）
- **设置导入/导出**：工具栏设置菜单一键导出/导入 zip（settings.json + 全部梯形图集合），导入后重启应用整体替换配置目录
- **双主题**：Light / Dark 主题随时切换，随 settings.json 持久化

明确不做的事（边界）：

- 梯形图不提供定时器/计数器、数据传送的**专用元件**，但可经现有元件组合等效实现：
  - **并联支路** → 表格编辑器的跨梯级**并联连线**（`Wire`，见"梯形图元件"节）；单格等效还可用能流逻辑或触点（`or`）：上游能流与位地址逻辑或
  - **计数器** → 运算线圈 `add` 累加 + 比较触点判定（累加值建议用集合自定义 `$变量`）
  - **计时器** → 运算线圈 `add` 按 50ms 扫描间隔累加 + 比较触点换算时间
  - **数据传送** → 赋值线圈 `mov`（dest = 操作数）直接复制寄存器值
- 不做被控对象（电机、阀门等）物理过程仿真；但输入寄存器 3x 可充当"虚拟传感器模拟量输入"、保持寄存器 4x 充当"设定值/模拟量输出"，按真实点位联调
- 不支持 S7（OPC UA / EtherNet/IP 已按 4.6 / 4.7 通道模块化接入；其余协议按第 4.4 节接入清单扩展）

## 2. 总体架构

```text
┌──────────────┐        ┌─────────────────────────────────────────┐
│ 上位机 / HMI  │        │              PLCSimulator 虚拟 PLC             │
│              │ TCP/RTU│  ┌────────────┐   主通路   ┌──────────┐  │
│ WinCC/组态/  │ ───────▶  │ Modbus 服务 │ ────────▶ │ PLC 数据区 │  │
│ 自研上位机    │        │  │ TCP :502   │           │  (焦点)   │  │
│              │        │  │ RTU 串口    │           │ 0x/1x/3x/4x│ │
└──────────────┘        │  └─────┬──────┘           └────▲─────┘  │
                        │        │            ┌──────────┴─────┐  │
                        │        └───────────▶│  梯形图引擎     │  │
                        │                     │ 手动编辑·LD扫描  │  │
                        │                     └────────────────┘  │
                        │  ┌──────────────┐                       │
   大模型客户端 ────────▶│ │  MCP 服务     │ ──面板可见点位读写────▶│
                        │  │ HTTP :8765   │                       │
                        │  └──────────────┘                       │
                        └──────────────────▲──────────────────────┘
                                           │ 监视 / 控制
                        ┌──────────────────┴──────────────────────┐
                        │         Avalonia 前端（MVVM）           │
                        │ 面板 四区表格 梯形图编辑 MCP页 报文日志    │
                        └─────────────────────────────────────────┘
```

关键设计原则：

- **数据区是唯一状态源**：通信服务、梯形图引擎、Lua 脚本引擎、UI、MCP 工具各方围绕它读写，彼此完全解耦；Lua 脚本经 `read_port`/`write_port` 访问数据区，写入口值变化经 `PortChanged` 事件驱动脚本订阅回调
- **Core 与 UI 严格分离**：`PLCSimulator.Core` 为纯逻辑库（net8.0，仅依赖 System.IO.Ports，零 UI 依赖），协议栈可被控制台程序复用；UI 层再分三块——`PLCSimulator.App.Shared`（net8.0：ViewModels、MCP 服务、设置/梯形图存取等 UI 无关逻辑）、`PLCSimulator.App.Avalonia`（net8.0，Avalonia 12.1.2 主入口）与 `PLCSimulator.App`（net8.0-windows，WPF 遗留并行入口），双应用工程引用同一份共享代码（另经包传递引用 ASP.NET Core 框架承载 MCP 服务）
- **ViewModel 层零 UI 框架依赖**（置于 App.Shared，双入口复用）：MessageBox/文件对话框/编辑窗口全部经委托或 `IDialogService` 注入，UI 线程派发经 `UiDispatcher` 抽象（各入口启动最早阶段 `Platform.Register()` 注册平台实现），每个页面有独立 ViewModel
- 主数据通路：上位机 → Modbus 服务 → 数据区（绿色焦点链路）

## 3. 技术选型

| 项目 | 选型 | 理由 |
|---|---|---|
| 运行时 | .NET 8 (LTS) + Avalonia 12.1.2 | 长期支持；Avalonia 跨平台，当前验证与发布以 Windows 为主（WPF 遗留入口并行保留） |
| MVVM | CommunityToolkit.Mvvm 8.4.2 | 源代码生成器，`[ObservableProperty]` 省去样板代码 |
| Modbus 协议栈 | **自研**（约 500 行） | TCP/RTU 报文格式简单；NModbus4 等开源库已停止维护，自研可控且无依赖风险 |
| MQTT 客户端 | MQTTnet **4.3.7.1207**（Core 传递引用） | 事实标准的 .NET MQTT 库（MIT）；锁 4.x——5.x API 大改且托管客户端拆分到扩展包，4.3.7 原生客户端 + 事件重连已满足 |
| OPC UA 服务器 | OPCFoundation.NetStandard.Opc.Ua.Server **1.5.378.210**（Core 传递引用，MIT） | OPC 基金会参考栈（net8.0 目标）；锁 1.5.x——2.x API 大改；仅开放 SecurityPolicy None + 匿名，服务端仍需自签应用证书做域名校验（见 4.6） |
| EtherNet/IP | **自研**（约 700 行，无新依赖） | 生态无 MIT 纯 .NET 服务端库（ethernetip 仅低质 1.0.0、libplctag GPL、HslCommunication 商业）；封装层 + CIP 显式消息子集简单明确，与 Modbus 协议栈自研先例一致（见 4.7） |
| Lua 脚本引擎 | MoonSharp **2.0.0**（Core 引用，MIT） | 成熟 .NET Lua 解释器；`Preset_HardSandbox` 白名单沙箱开箱即用，不加载 io/os/require/load、无 CLR 互操作——脚本无文件/网络/系统访问能力（见 4.12） |
| MCP | ModelContextProtocol.AspNetCore **1.4.2** | 官方 C# SDK；net8 必须锁 1.x（2.x 起仅支持 net10），运行需本机 ASP.NET Core 8 运行时 |
| 序列化 | System.Text.Json + XML | 快照/设置持久化用 JSON；梯形图存取用 XML |
| 串口 | System.IO.Ports 8.0.0 | 官方 NuGet 包 |
| UI | Avalonia Fluent 主题 + Avalonia.Controls.DataGrid（主入口）；原生 WPF + DataGrid（遗留入口） | 极简风格，不引入第三方控件库；自定义样式对齐 WPF 视觉基线（字体/滚动条/ToolTip/控件尺寸），字号统一三档规范（12 辅助 / 14 正文 / 16 标题）；Light/Dark 双主题资源字典双入口共用 |
| 单元测试 | xUnit | 协议栈帧编解码 + socket 级 TCP 集成测试 |

## 4. 核心模块设计

### 4.1 数据区（`PlcDataStore`）

系统的唯一状态源，独立于 UI 和通信层：

```csharp
public sealed class PlcDataStore
{
    private readonly bool[]   _coils;            // 0x  线圈（可读可写）
    private readonly bool[]   _discreteInputs;   // 1x  离散输入（对主站只读，供"模拟传感器"用）
    private readonly ushort[] _inputRegisters;   // 3x  输入寄存器（对主站只读）
    private readonly ushort[] _holdingRegisters; // 4x  保持寄存器（可读可写）
    private readonly object   _lock = new();

    // 批量读写 API：ReadCoils(start, count) / WriteRegisters(start, values) ...
    // 全部操作单锁保护 —— 单次操作微秒级，无需复杂并发结构
}
```

- 四区**各固定 65536 点**（与 Modbus 地址空间一致），UI 显示行数另行控制（见第 5 节）
- **不提供变更事件**：UI、日志、MCP 等消费方统一走 200ms 轮询快照 diff（主窗口 `DispatcherTimer` Tick），避免跨线程事件与刷新风暴
- **地址使用约定**（建议按用途划分地址段）：

| 地址段 | 用途 |
|---|---|
| `0 ~ 999` | 与上位机/现场 I/O 映射的点位（面板 X/Y、Modbus 主站实际读写的地址） |
| `0xF000 ~ 0xFFFF` | **梯形图自定义变量保留段**（每区 4096 点，引擎启动时按声明顺序自动分配，见 4.8），不与外部映射 |

关键细节（对接上位机的高频坑）：

- **Float32 字序可配置**：ABCD / CDAB / BADC / DCBA（`FloatCodec` 用字节序 [B0,B1,B2,B3] 定义，B0 为最高有效字节），默认 **CDAB**（Modicon 字交换）
- **有符号/无符号/HEX/二进制多视图**，表格中直接切换；浮点视图跨本行 + 下一行寄存器对，可编辑回写；二进制列支持逐位点击切换（复用共享位行组件，完整走锁定/同步/回滚链路）
- 地址显示采用 **16 进制前缀记法**（0x/1x/3x/4x 区基地址 0x0000/0x10000/0x30000/0x40000，前缀 + 4 位十六进制恰好覆盖 65536 个点位）；固定按 **1 基** 显示（40001 ↔ offset 0），5 位宽度补零，无 0 基/1 基切换开关
- 数值输入框统一挂接输入过滤附加属性（`NumericTextInputFilter`：U16 十进制/0x 十六进制、16 进制地址、纯数字等模式），键入/粘贴/拖放三层拦截，范围校验保留在提交时

### 4.2 Modbus TCP Server（`TcpServer`）

- `ICommChannel` 实现（通道抽象见 4.4）；PDU 处理拆出为 `ModbusRequestHandler.Process`（协议层与传输层解耦，TCP/RTU 共用、可单测）
- `TcpListener` + `async/await`，每客户端一个读循环，支持多客户端同时连接
- 报文结构：MBAP 头（事务 ID 2B + 协议 ID 2B + 长度 2B + 单元 ID 1B）+ PDU
- 支持功能码：`01/02/03/04`（读）、`05/06`（单写）、`0F/10`（多写）
- 异常响应码：`01` 非法功能、`02` 非法地址、`03` 非法数据值、`04` 从站故障
- 连接参数（`TcpServerOptions`）：
  - 监听地址默认 `127.0.0.1`，可切换为 `0.0.0.0` 对局域网开放；端口默认 502，支持 0（系统分配，UI 回显实际端口）
  - 最大客户端数默认 8（超限直接关闭新连接）
  - **空闲超时踢除**：默认 60s 未收到新请求即断开；≤0 表示不踢除
  - UnitId 过滤可配置：null 接受任意 UnitId；指定值不匹配时**静默不响应**
- 防御性断连：协议标识非 0、长度字段非法（<1 或 >253）的 MBAP 头直接断开该客户端
- **PDU 硬限制（自研栈最常见的越界坑）**：PDU 总长 ≤253 字节；读寄存器最多 **125** 个、写多寄存器最多 **123** 个（FC16 规范上限）、读/写线圈最多 **1968** 个；任何越界一律回异常，不部分执行
- 异常码映射表：

| 违规情形 | 异常响应 |
|---|---|
| 不支持的功能码 | 01 非法功能 |
| 地址 / 地址+数量越出本区范围 | 02 非法地址 |
| 数量超限（读>125 / 写>123 / 位>1968）、线圈写入值非 0x0000/0xFF00、报文长度不符 | 03 非法数据值 |
| 1x / 3x 只读区：3x/4x 区无写功能码，写 0x 区越界回 02 | 02 非法地址 |
| 从站内部故障（未预期异常，防御性兜底） | 04 从站故障 |

### 4.3 Modbus RTU Server（`RtuServer` + `RtuFrameAssembler`）

- `ICommChannel` 实现（串口操作为同步实现，`StartAsync/StopAsync` 返回已完成任务以对齐通道契约）；PDU 处理复用 `ModbusRequestHandler.Process`
- `SerialPort` 收发，CRC16（Modbus 查表法）
- **帧间静默 ≥3.5 字符时间**判定帧边界（波特率 >19200 时按规范固定 1.75ms）
- 帧边界实现方案：后台持续读循环（不依赖不可靠的 `DataReceived` 事件），每收到字节用 `Stopwatch` 记录时间戳写入缓冲区
- **混合切帧策略（`RtuFrameAssembler`，实测关键改进）**：批量交付会抹平帧间时间差，仅靠静默切帧可能把同批到达的两帧合成一帧双双丢弃。因此对主站请求按"预期长度 + CRC 校验"提前成帧（01~06/08 固定 8 字节、0F/10 按 byteCount 推算、07/11 等按规范长度），长度不可判定或 CRC 不符时回退静默切帧
- 广播帧（UnitId = 0）只执行不回帧；UnitId 过滤不匹配时不响应
- 波特率/数据位/校验位/停止位可配置（默认 COM3 / 9600 / 8 / None / 1）；RTU 通道由配置页「通讯方式」五选一选中时启用（`ModbusRtu.Enabled` 随 settings.json 持久化）
- **连接类参数仅在全部通道停止时可编辑**（各通道启用开关、TCP 端口/仅本机、RTU 串口参数运行中自动置灰），这些参数仅在启动时读取
- 诊断计数器：CRC 错误数在状态栏展示
- 无串口环境的联调建议：用 com0com 虚拟串口对，一端接 PLCSimulator，一端接被测程序

### 4.4 通讯通道模块化（`ICommChannel` / `ICommChannelViewModel`）

为支持后续新增通讯方式，Modbus/MQTT/OPC UA/EtherNet/IP 已按"通道"模块化，分两层契约：

- **Core 层 `Communication/ICommChannel`**：通道生命周期契约（`IsRunning` / `StartAsync(ct)` / `StopAsync()`），`TcpServer`、`RtuServer`、`MqttChannel`、`OpcUaChannel`、`EnipChannel` 为现有实现；通道只读写 `PlcDataStore`，不持有 PLC 状态；映射型通道共享 `Communication/CommPointAreas`（面板四区点位数量快照）
- **App 层 `ViewModels/ICommChannelViewModel`**：主 VM 编排契约（`DisplayName` / `Enabled` / `IsRunning` / `StatusLabel` / `TryStartAsync()` 返回错误文本 / `StopAsync()`），每种通道一个 VM：`ModbusTcpViewModel`（端口/仅本机/启用开关）、`RtuViewModel`（串口参数）、`MqttViewModel`（broker 连接参数）、`OpcUaViewModel`（端口/仅本机）、`EnipViewModel`（端口/仅本机）
- **主 VM 统一编排**：`MainWindowViewModel.Channels` 持有全部通道 VM；启动时各启用通道**独立启动**（单通道失败仅提示、不阻断其余通道），全部停止后梯形图/MCP 不随启；状态栏按 `DisplayName + StatusLabel` 汇总；`IsRunning` 为“任一通道运行中”的计算属性，通道 `PropertyChanged` 统一驱动连接设置置灰与工具栏命令刷新
- **通讯方式五选一（`CommMode`）**：配置页下拉在 Modbus-TCP / Modbus-RTU / MQTT / OPC-UA / EtherNet-IP 中互斥选一，统一派生各通道 `Enabled`，仅所选协议卡片显示、随启停开启；下拉运行中锁定；`LoadSettings` 按存档各通道启用标记回推下拉（按 TCP→RTU→MQTT→OPC-UA→EtherNet-IP 优先序，全禁用回退 TCP 并提示）；持久化沿用各通道 `Enabled` 字段，`settings.json` 结构不变
- **新增通讯方式的接入清单**（MQTT、OPC UA、EtherNet/IP 均已按此清单接入，未改动任何编排代码）：① Core 实现 `ICommChannel`（协议栈自持目录，如 `Mqtt/`、`OpcUa/`、`Enip/`）② App 新增通道 VM 实现 `ICommChannelViewModel` ③ `Settings` 加配置节（如 `MqttConfig`）④ 配置页加卡片 ⑤ 主 VM `Channels` 列表追加——启停编排/状态栏/设置读写均无需改动
- **命名跟随启动快照端口名**：协议通道对外暴露的地址使用面板记法前缀（`Notation`）**通道启动时快照**的端口名（MQTT 区键名/write topic 段小写、OPC UA 文件夹与 NodeId 前缀、EtherNet/IP 符号名），未自定义即规范名 X/Y/IR/HR；MCP 与三协议通道同约定：**对外仅启动快照端口名可解析，不支持规范名兜底**（改前缀后需重启对应服务生效，MCP 快照另含点位数）。面板/梯形图编辑则经 `TargetRef.TryParse` 实时跟随当前端口名，且**规范名恒作等价别名**（自定义名在前、长前缀优先命中）
- **端口脏值回退按通道各自默认**：`LoadSettings` 规范化持久化端口串时各通道回退自己的标准端口（Modbus TCP→502、OPC UA→4840、EtherNet/IP→44818），不复用其他通道的回退值

### 4.5 MQTT 通道（`MqttChannel`）

产品形态为**MQTT 客户端**（默认连外部 broker：Mosquitto / EMQX / 物联网平台；可选启用**内置 broker** 免装外部服务）；依赖 MQTTnet 4.3.7（见第 3 节）。

- **连接**：broker 地址/端口/客户端 ID 可配；用户名可选（留空匿名，密码明文存 settings.json 随设置导出）；KeepAlive 30s，CleanSession
- **内置 broker（`EmbeddedMqttBroker`，可选）**：启用后启动先拉起内嵌 MQTTnet 服务端监听（默认端口 1883 可改，仅本机开关同其他通道约定），通道固定连 `127.0.0.1:监听端口`，**不覆写**外部 broker 地址/端口配置（勾选期间输入禁用、原值保留）；配置用户名非空时 broker 端同步校验接入凭据（BadUserNameOrPassword 拒绝）；任一启动步骤失败统一 `StopBrokerAsync` 回收监听不留孤儿；三字段（启用/端口/仅本机）随 `Mqtt` 节持久化
- **启动语义**：首次连接带 5s 超时**快速失败**（返回错误文本、通道不进入运行态）；运行后断线由后台循环按 3s 间隔自动重连，每次连上重新订阅（CleanSession 下订阅不持久）；后台循环的取消令牌链接 `StartAsync(ct)` 的外部 ct——调用方取消即终止循环，与 `ICommChannel` 契约一致
- **固定 topic 约定**（prefix 为配置的 topic 前缀，区键名取启动快照端口名小写，未自定义即 x/y/ir/hr，自定义后规范名不再可用）：
  - 发布 `{prefix}/telemetry`：`{"seq":1,"ts":"12:00:00.123","x":[bool…],"y":[bool…],"ir":[int…],"hr":[int…]}`，四区数组长度 = 启动时面板点位数量快照，QoS1
  - 订阅 `{prefix}/write/{Y区端口名小写}`（线圈）与 `{prefix}/write/{HR区端口名小写}`（保持寄存器）：`{"addr":0,"value":…}` 或 `{"addr":0,"values":[…]}`，QoS1；位区/寄存器区（输入侧）不可写
- **写入校验**：addr 非负且 addr+数量 不越出目标区、位值必须布尔、寄存器值 0~65535；非法载荷计入写入错误数（状态栏展示），不抛异常不改数据；写入与 Modbus 主站同权（不检查梯形图地址锁，最后写入者生效）
- **报文日志**：收发消息以 `MQTT RX/TX {topic} {JSON}` 文本条目写入共享 `TrafficLog`（`TrafficLogEntry` 新增可选 `Text` 字段，UI 优先展示文本而非 hex）
- **测试**：载荷编解码/前缀规则单测 + 端到端集成测试（遥测断言、注入写入指令、非法载荷错误计数）；`EmbeddedMqttBrokerTests` 覆盖匿名转发、拒绝重复启动、幂等停止、凭据校验与事件钩子

### 4.6 OPC UA 通道（`OpcUaChannel`）

产品形态为 **opc.tcp 服务器**（上位机作为 OPC UA 客户端接入，与 Modbus 从站定位一致）；依赖 OPC 基金会参考栈 1.5.378（见第 3 节）。

- **接入**：`opc.tcp://{127.0.0.1|0.0.0.0}:{端口}`（默认 4840，仅本机开关同 TCP）；**匿名 + SecurityPolicy None**（联调定位，未开放加密/账号）；MaxSession 16
- **证书引导**：参考栈即使仅 None 策略，CreateSession 也会用**应用证书校验接入域名**（缺失直接 BadUnexpectedError）——启动时在 `%AppData%\PLCSimulator\OpcUa\own` 目录存储（`certs/*.der` + `private/*.pfx` 结构）查找 CN=PLCSimulator 证书，不存在或主机名变化/临期时自动 RSA2048 自签（SAN 含主机名与 urn:PLCSimulator，EKU serverAuth，有效期 2 年）
- **地址空间固定约定**（`OpcUaAddressSpace`，命名空间 `http://plcsimulator.org/opcua`）：Objects 下根文件夹 `PLCSimulator`，子文件夹取启动快照端口名（默认 `X`/`Y`/`IR`/`HR`），点位节点为命名空间内字符串 NodeId **"X00"/"Y03"/"IR07"/"HR12"**（0 基偏移、编号两位补零与面板显示记法一致；服务端按 NodeId 精确匹配节点，仅启动快照端口名 + 补零文本可寻址，不补零写法与改名后的旧规范名均返回 BadNodeIdUnknown）；位区 Boolean、寄存器区 UInt16；**X/IR 只读**（AccessLevel=CurrentRead），**Y/HR 可读写**；范围 = 启动时面板点位数量快照（`CommPointAreas`）
- **读写路径**：客户端写经 `OpcUaNodeManager.Write` 拦截（1.5.378 异步服务路径走 3 参 `Write(OperationContext,…)` 重载而非 5 参批处理重载）→ 校验（只读区 BadNotWritable、类型/范围不符 BadTypeMismatch）→ 直接落 `PlcDataStore`（与 Modbus/MQTT 同权，不检查梯形图地址锁）→ 立即回写节点值保证读后写一致；外部变更（Modbus/面板/梯形图）由通道后台循环默认 **100ms** 同步到节点并 `ClearChangeMasks` 推送订阅。客户端 Write 服务线程与后台同步线程对节点值/时间戳/变更掩码的修改**统一在节点管理器 `Lock` 内串行**（Write 拦截路径与 `SyncFromStore` 同锁协议，`base.Write` 在锁外调用避免重入）
- **状态栏**：`OPC-UA :4840 · 会话 N · 写入拒绝 M`
- **测试**：地址空间映射纯函数单测 + 真实 OPC UA 客户端端到端（读初值、写 Y/HR 落库、只读区拒绝、类型不符拒绝、外部变更订阅同步可见）

### 4.7 EtherNet/IP 通道（`EnipChannel`）

产品形态为 **EtherNet/IP 适配器**（上位机作为客户端发起显式消息，与 Modbus 从站定位一致）；协议栈**自研**、无新 NuGet 依赖（见第 3 节），仅实现显式消息子集，**不做 ForwardOpen/隐式 I/O**（UDP:2222 周期交换明确排除）。

- **接入**：TCP:44818 显式消息 + UDP:44818 ListIdentity 广播发现；默认仅本机监听（取消后可局域网接入，此时身份应答广播本机首个非回环 IPv4）；最大 8 客户端，空闲超时踢除与 Modbus TCP 同约定（默认 60s，0=不踢除）；TCP 与 UDP 同端口双绑定，**UDP 绑定失败自动回滚已启动的 TCP 监听**（不泄漏端口，修正配置后可直接重启）
- **封装层**（`EnipProtocol`，24 字节小端封装头）：RegisterSession **0x0065**（分配会话句柄，绑定 TCP 连接）、UnregisterSession 0x0066（规范无应答，仅复位会话、连接保留）、SendRRData **0x006F** / SendUnitData 0x0070（按无连接同等处理，CPF：空地址 item 0x0000 + 数据 item 0x00B2）、ListIdentity 0x0063（UDP 应答 0x000C 身份 item：封装版本 + 大端 sockaddr_in + Identity 属性序列，产品名 1 字节长度原样存放不补位，与 Wireshark `packet-enip.c` 解析一致）；会话句柄无效回封装状态 **0x650**、未知命令回 0x0001
- **CIP 层（Symbol 类 0x64 符号寻址）**：符号名 = 启动快照端口名 + 0 基下标（未自定义即 **X0/Y1/IR7/HR12**，大小写不敏感；自定义后仅端口名可解析、不支持规范名兜底，与 MQTT/OPC UA 同约定）；路径 = CLASS8 `[0x20,0x64]` + ANSI_EXT `[0x91,len,name]`（名称长度奇数补 1 字节；16-bit 形式 `[0x21,0x00,id16]` 同样接受）；服务 **Read/GetAttributesAll 0x01**（应答数据带 CIP 类型头：BOOL **0xC2** 1 字节 / UINT **0xC7** 2 字节）、**Write/SetAttributesAll 0x02**（请求值接受裸值或匹配类型头前缀）、**GetAttributeSingle 0x0E**（仅 Identity）
- **Identity 对象（类 0x01 实例 1）**：TCP 上支持 GetAttributesAll（服务 0x01，属性 1-8 序列，产品名为 uint16 长度 CIP STRING）与 GetAttributeSingle 属性 1-8；自定值：Vendor 0x01D7、DeviceType 14（可编程控制器）、ProductCode 1、版本 1.0、序列号 "PLCS"、状态字节 0xFF
- **错误语义**（CIP Vol1 通用状态码）：非法路径语法 0x04、下标越出面板快照 0x05、不支持的类 0x05、未知符号名 0x16、只读区（X/IR）写入 0x08、数据过短 0x13 / 过长 0x15、类型头不符或 BOOL 非 0/1 0x20、路径大小字段非法 0x26；错误应答计入 `ErrorCount`（状态栏展示），不抛异常不改数据；写入与 Modbus/MQTT/OPC UA 同权（不检查梯形图地址锁，最后写入者生效）
- **报文日志**：收发以 `EIP RX/TX Read HR0 OK` 形式的文本条目写入共享 `TrafficLog`（服务名 + 符号/Identity 目标 + 状态），hex 原文同时保留
- **状态栏**：`EtherNet-IP :44818 · 客户端 N · 错误 M`
- **测试**：封装头 round-trip、CPF 提取、路径编解码（含 8/16-bit 形式与非法段）、符号解析、写值校验、ListIdentity 字节布局纯函数单测 + 裸 TcpClient/UdpClient 手写最小 CIP 客户端端到端（RegisterSession→读写 HR/Y→只读/越界/未知符号/非法值错误→Identity 属性读→UnregisterSession 后 0x650→UDP ListIdentity 应答）

### 4.8 梯形图引擎（`LadderEngine` + `LadderProgram`）

表格化编辑器：每行 = 一个梯级，6 个串联触点槽 + 1 个线圈槽，双击单元格弹出对话框编辑（单元格聚焦后按 Enter/空格等效）；按住左侧"启用勾选框 + 序号"区域上下拖动可调整梯级顺序，按住有元件的单元格拖到空格可移动元件（平移不交换，目标格必须为空），运行中两者锁定。

元件类型文本与枚举的映射统一由 `LadderKinds` 维护（XML Type 属性与编辑器单元格共用同一套记法，单一事实源；枚举→文本显式穷举、漏配抛异常，文本→枚举容错返回 false）。

| 元件 | XML Type | 说明 |
|---|---|---|
| 常开触点 | `no` | 位为 1 时导通，地址必须为位区（X/Y） |
| 常闭触点 | `nc` | 位为 0 时导通 |
| 上升沿触点 | `re` | 位信号 0→1 跳变时仅一个扫描周期导通（IEC R_TRIG 语义，首次观察只建基线不导通）；地址可留空，留空时检测本触点上游能流的 0→1 跳变 |
| 下降沿触点 | `fe` | 位信号 1→0 跳变时仅一个扫描周期导通；地址可留空，留空时检测本触点上游能流的 1→0 跳变（下降沿时上游能流已断开，脉冲主动输出一个扫描周期，PLF 语义） |
| 比较元件 | `cmp` | 寄存器区（IR/HR）当前值与常量按 `op`（eq/ne/gt/lt/ge/le，兼容 `=`/`<>`/`!=`/`>`/`<`/`>=`/`<=` 符号）比较，成立导通；另带 `value`（0~65535） |
| 能流取反 | `inv` | 反转该处能流（其后逻辑取反），无地址；XML 中 Target 省略 |
| 能流逻辑或 | `or` | 上游能流与位地址（X/Y）逻辑或，任一为真即导通（`power \|= bit`），等效并联支路 |
| 线圈 | `coil` | 梯级能流直接驱动输出 |
| 置位线圈 | `set` | 能流为真时置 1，条件消失后保持 |
| 复位线圈 | `rst` | 能流为真时清 0 |
| 赋值线圈 | `mov` | 能流为真时 `目标(HR) = 操作数`（非累加、每周期覆盖）；操作数为 `operand`（IR/HR 寄存器，优先）或 `value`（常量 0~65535） |
| 运算线圈 | `add` / `sub` / `mul` / `div` / `mod` | 能流为真时 `目标(HR) = 目标 op 操作数`；操作数同上；16 位无符号自然回绕（含减法下溢，如 3-5=65534），除/模零跳过本周期不报错 |
| 位运算线圈 | `and` / `or` / `xor` | 能流为真时逐位 `目标(HR) &= / \|= / ^= 操作数`；操作数同上；`and`/`or` 幂等（重复扫描结果不变），`xor` 每周期翻转一次，需配边沿触点或仅导通一个周期的条件使用，否则输出在两值间振荡；目标限保持寄存器（HR 地址或 HR 类型 `$变量`） |

**并联连线（跨梯级竖线）**：表格编辑器可在某一列绘制跨相邻梯级的竖线，把一个梯级的能流并联分给下方多个梯级（等效经典梯形图的分支结构，如"某触点 → 并联 N 条支路"，免在每个梯级重复放同一触点）。连线格共四种形态（XML `<Wire>` 子元素；左→右直通即空槽，无需连线元件）：

| 形态 | 符号 | 语义 |
| --- | --- | --- |
| 分支 `branch` | `──┬──` | 左→右供电，同时把本列能流向下传递 |
| 接入 `sink` | `  ┗──` | 从上取电给右（左母线通路断开），链到此为止 |
| 接入并向下 `sinkthru` | `  ┣──` | 从上取电给右，竖线继续向下传递 |
| 直通 `thru` | `  │  ` | 竖线从上到下穿过本格并延续向下，同时断开本梯级左右串联路径（该列右侧的元件与末端线圈须再有接入列从上方注入才能得电，否则启动/保存校验报断开区错误） |

- 单元格编辑对话框的「并联连线」四选项直接选择形态；连线槽必须为空槽；同一梯级允许多列连线并存（如某列接入、另一列再分支向下）
- 求值语义：`branch` 在连线槽处取能流沿竖线向下；`sink`/`sinkthru` 进入连线槽的能流改由竖线注入，本梯级左母线到**最左接入列**的通路断开（其左侧槽位不带电）；`thru` 仅延续竖链并断开本梯级左右串联路径；各列竖链只允许**相邻梯级同列连续**，且竖链末端必须落在接入列（`┗`）——分支/直通/接入并向下的向下线头须被下一梯级同列的接收型连线承接，否则报「向下悬空」；接入列的水平能流还须直达末端线圈、或经其右侧分支向下取能的竖链落地，被直通列断开或被后续接入列覆盖且其间无分支时报「末端没有接输出点」；同理每个元件串入的结果必须能走到输出点（线圈或右侧分支），被其右侧直通/接入切断时报「结果无法到达输出点」
- `branch` 梯级停用或故障时竖线失电，下游接入梯级不得电；`sink`/`sinkthru`/`thru` 梯级停用不影响竖线从其位置通过
- 持久化：`<Rung>` 的 `<Wire Col="列序号" Kind="类型"/>` 子元素（每列一个；旧单列 `Wire`/`WireKind` 属性与早期 `WireSource="true"` 格式仍兼容载入）；带连线的梯级按列写出全部槽位（空槽写占位）以保留列位，旧紧凑布局载入时触点自动重排避让连线列；引擎启动校验各列连线链，含违规列的梯级自动停用并摘除其全部连线，逐条报错

**自定义变量**：每个集合可在底部"变量定义区"声明变量（变量类型 Y=线圈 / HR=保持寄存器 + 名称 + 说明），触点/线圈的目标与运算线圈的操作数可直接写 `$变量名` 引用，免去记具体地址：

- 命名规则：字母开头、仅字母与数字、区分大小写；引用一律带 `$` 前缀（声明名不含，校验规则由 `LadderVariableName` 统一维护）
- **地址自动分配**：引擎启动（`Start`）时按 集合列表顺序 → 声明顺序，对 X/Y/IR/HR 四区各自从 `0xF000` 起依次分配真实地址（0xF000~0xFFFF 为变量保留段，每区 4096 个），随后把梯级中的 `$引用` 回写为真实地址；地址分配跨集合全局编号，`$引用` 仅在本集合的声明表内解析
- 引用无法解析（未声明/名称无效/区类型不匹配）时所在梯级**自动停用**，错误文本逐条上报 UI，不阻断其余梯级扫描
- 编辑对话框目标/操作数支持 `$变量名`（引擎启动前不落真实地址）；集合 XML 以 `<Variable Name Area Description>` 声明，`$引用` 原样写入 Target/Operand

其余扫描与编辑语义要点：

- 执行语义：自上而下、梯级内从左到右串联求值（能流 AND），空槽直通；每 50ms 整程序扫描一遍（`PeriodicTimer` 后台线程，扫描随主窗口"启动/停止"同步开关、共用 `PlcDataStore`），上位机经 Modbus 实时可见写入结果
- **边沿记忆**：引擎内部三态字节数组（0=未知/1=false/2=true，按 集合×梯级×槽 展平）；引擎 Start、梯级数变化或梯级停用（含故障自动停用）时置未知，下个周期重建基线，避免启动/再启用产生伪边沿
- **具名集合**：编辑器左侧为集合列表（新建/删除/重命名/点击切换打开），`LadderProgram` 带 Name；**所有集合按列表顺序同时参与扫描**；集合增删/载入 XML/梯级结构编辑受运行中锁定，切换打开集合与重命名运行中允许
- **手动保存持久化**：集合增删、梯级增删、单元格回写、梯级启用勾选、变量编辑、载入 XML、重命名后仅标记"未保存"（集合列表项出现"保存"按钮，点击才落盘，支持"保存全部"）；落盘写 `%AppData%\PLCSimulator\Ladders\<集合名>.xml`（每集合一个文件，临时文件 + `File.Move(overwrite)` 原子替换，冲突检测 OrdinalIgnoreCase；重命名先写新文件再删旧文件，删除集合连带删文件）；关窗时有未保存修改弹"保存并退出 / 放弃 / 取消"三选，保存失败取消关闭；启动时全部载入（集合名取文件名，解析错误报告但不删文件；"0 梯级且有错误"的文件跳过不建集合），无文件时建默认"主程序"并落盘
- 地址记法与面板页一致，区前缀默认 **X00 = 输入（1x）、Y00 = 输出（0x）、IR00 = 输入寄存器（3x）、HR00 = 保持寄存器（4x）**，可在配置页自定义为 1~4 位大写字母（全局单一事实源 `Notation`，四区互斥且不得占用他区默认名）；**内部记法恒以规范名 X/Y/IR/HR 为准，自定义名只是展示别名**：编辑对话框/快速切换经 `TargetRef.TryParse` 解析时规范名恒可用、自定义名等价（MCP 对外寻址仅接受服务启动快照端口名，见 4.9；同名冲突自定义名优先、长前缀优先命中；不支持 `coil:` / `di:` / `ir:` / `hr:` 冒号记法，编号仅接受纯数字）；目标与操作数另支持 `$变量名` 引用（见上文自定义变量）；梯形图 XML 恒以规范名持久化（`FormatCanonicalAddress`），载入按规范名解析、显示转为当前端口名，改名不影响已保存文件
- 导通回显：每次扫描生成逐槽导通快照（`LadderScanResult`，外层按集合分组），UI 200ms 轮询高亮"电流路径"（绿色）；梯形图工具栏右端显示扫描周期信息（空闲"扫描周期 50ms"，运行中另附**单次扫描耗时**——引擎 Stopwatch 统计启动以来的累计平均耗时，随 200ms 轮询更新）
- 运行中锁定：梯形图启动后禁止结构编辑（加删集合/梯级、改元件、载入 XML），线圈输出地址在四区表格与面板中锁定（`IAddressLockProvider`），手动编辑拒绝写入并提示
- **故障隔离**：单个梯级执行异常只自动停用该梯级并通知 UI 提示（`RungFaulted` 事件带集合/梯级序号），不终止扫描循环
- 梯形图以 XML 文件存取（`LadderXml`，单集合文件根元素 `<LadderProgram>`），校验错误以文本逐条返回（含梯级/槽位序号），不抛异常；用户另可"保存 XML / 载入 XML"到任意路径
- 功能开关：配置页"启用梯形图"复选框控制扫描联动（梯形图 Tab 始终显示，不随开关隐藏），设置持久化到 `settings.json`
- UI 触点下拉顺序：清除 → 常开 → 常闭 → 上升沿 → 下降沿 → 能流取反 → 能流逻辑或 → 比较元件

梯形图配置示例：

```xml
<LadderProgram Name="主程序">
  <Variable Name="Light" Area="Y" Description="照明灯输出" />
  <Variable Name="Count" Area="HR" />
  <Rung Comment="照明灯控制">
    <Contact Type="no" Target="X00" />
    <Contact Type="nc" Target="Y01" />
    <Output Type="set" Target="$Light" />
  </Rung>
  <Rung>
    <Contact Type="cmp" Target="HR00" Op="ge" Value="100" />
    <Output Type="coil" Target="Y02" />
  </Rung>
  <Rung>
    <Contact Type="no" Target="X01" />
    <Output Type="rst" Target="$Light" />
  </Rung>
  <Rung>
    <Contact Type="re" Target="X02" />
    <Output Type="add" Target="$Count" Value="1" />
  </Rung>
  <Rung>
    <Contact Type="or" Target="X03" />
    <Output Type="mov" Target="HR11" Operand="IR05" />
  </Rung>
</LadderProgram>
```

- 梯级 `Enabled` 属性仅 false 时写出；空槽不序列化（载入时触点按序紧凑排列，电路逻辑不变；解析端仍兼容旧版 `<Contact Type="" />` 空占位文件）；寄存器操作线圈写 `Operand`（寄存器，优先）或 `Value`（常量）；边沿触点地址留空时 `Target` 省略（能流边沿）；`$变量引用` 原样写入 Target/Operand

### 4.9 MCP 服务（`McpServiceHost` + `PlcPanelTools`）

内置 Model Context Protocol 服务器，让大模型客户端直接读写面板可见点位：

- **实现**：ModelContextProtocol.AspNetCore 1.4.2（Streamable HTTP）；应用进程内 Kestrel 承载（WPF/Avalonia 双入口共用 App.Shared 的 `McpServiceHost`），`SemaphoreSlim` 防并发启停
- **端点**：端口固定 8765；监听地址随"仅本机"勾选（勾选 `127.0.0.1`，取消 `0.0.0.0` 局域网可接入）；`/mcp` 与根路径 `/` 同时映射（兼容只填 `host:port` 的客户端），另开 `/sse` 兼容旧版 HTTP+SSE 传输（会话模式 + `EnableLegacySse=true`：标准 Streamable HTTP 客户端连 `/mcp` 握手，旧版客户端 GET `/sse` 建 SSE 流后 POST `/message`）
- **生命周期**：与 RTU/梯形图一致——随主工具栏"启动/停止"联动；配置页"启用 MCP 服务"复选框（`McpEnabled`，默认关）控制是否随启动拉起，运行中勾选/取消立即启停；"仅本机"（默认开）运行中修改立即重启生效；MCP 页不设启停按钮，仅显示状态胶囊/接入地址/说明；启动失败仅提示不阻断 TCP（与 RTU 同语义）
- **工具集 `PlcPanelTools`**：只开放面板可见点位——X/IR 只读、Y/HR 可读写；`list_panel_points` / `read_x` / `read_y` / `write_y` / `read_ir` / `read_hr` / `write_hr`；地址仅面板记法（区端口名与点位数取 MCP 服务启动时捕获的 `CommPointAreas` 快照，经 `TargetRef.TryParse` 候选重载解析，**仅快照端口名可寻址、无规范名兜底**，改名/调数需重启 MCP 服务生效），端口说明不参与寻址、仅在 `list_panel_points` 与读写结果中随点位展示（如 `Y00(照明灯开关)`），供调用方把业务意图映射到地址；写入检查梯形图锁定（`IsLocked`），拒绝时返回文本错误——**全链路错误文本返回、不抛异常**；端口说明等面板元数据经 `UiDispatcher` 切 UI 线程读取避免集合竞态
- **日志**：`McpLogService` 统一收集「服务」（启停）/「连接」（会话建立/关闭、SSE 流建立/断开）/「调用」（每个工具的调用与返回）三类日志，展示于底部日志区 MCP 卡片
- **演示客户端**：`McpChatDemo` 演示「大模型 → MCP 工具 → PLC 点位」完整链路（MCP 客户端 + OpenAI 兼容 API）；`OpcUaDemo`（浏览/监视/单点读写，经 AccessLevel 判可写）、`EtherNetIPDemo`（显式消息读写/ListIdentity 发现/监视）、`MqttDemo`（遥测订阅/读写/独立拉起内置 broker）分别演示三个协议通道；四者均已挂入 `PLCSimulator.slnx`，协议类 Demo 带 `check` 子命令全自动验证

### 4.10 快照与配置持久化

| 文件 | 内容 | 保存方式 |
|---|---|---|
| 快照 JSON（用户选择路径） | 四区**非零值稀疏存储**（`SnapshotService`） | 工具栏"保存快照/载入快照" |
| 梯形图 XML（用户选择路径） | 梯形图集合（变量声明 + 梯级/元件） | 梯形图页"保存 XML / 载入 XML"（文件对话框过滤 *.xml，上次目录随 settings.json 记忆，默认"文档"目录） |
| `Ladders\<集合名>.xml`（%AppData%\PLCSimulator） | 梯形图集合**手动保存**，每集合一个文件 | 编辑仅标记未保存（列表项"保存"按钮/关窗提示/设置导入导出前校验），启动时全部载入 |
| `scripts.lua`（%AppData%\PLCSimulator） | Lua 脚本代码（单文件，脚本页"保存"按钮落盘） | 临时文件 + `File.Move(overwrite)` 原子替换；首次启动无文件时落盘示例代码；设置导出前自动落盘 |
| `settings.json`（%AppData%\PLCSimulator） | 主题（Theme，Light/Dark）、**通讯通道按节持久化**（`ModbusTcp` 节：启用、端口、仅本机；`ModbusRtu` 节：启用、串口参数与上次选择；`Mqtt` 节：启用、broker 地址/端口、客户端 ID、topic 前缀、发布间隔、用户名/密码、内置 broker（启用/监听端口/仅本机）；`OpcUa` 节：启用、端口、仅本机；`Enip` 节：启用、端口、仅本机；新增通讯方式追加自己的节）、梯形图启用开关、**Lua 脚本启用开关（`ScriptEnabled`，唯一开关在脚本页顶部，配置页不设卡片）**、MCP（启用、仅本机）、日志区收起状态、梯形图 XML 对话框目录、面板点位数量、区前缀与端口说明（`Panel` 节：`InputPrefix`/`OutputPrefix`/`IrPrefix`/`HrPrefix` 默认 X/Y/IR/HR，旧配置缺省自动取默认；`XLabels`/`YLabels`/`IrLabels`/`HrLabels`，采集与回填统一去首尾空白） | 变更即时或关窗时自动保存（临时文件 + `File.Move` 原子替换）；旧版 `panel.json` 首次启动自动迁移到 `Panel` 节；旧版扁平连接字段（PortText/ListenLocalOnly/RtuEnabled/Selected*）经 `JsonExtensionData` 收集后一次性迁移进对应通道节；theme.txt 已废弃 |
| 设置导出 zip（用户选择路径） | settings.json + Ladders 目录 + scripts.lua 整体打包 | 工具栏设置菜单"导出设置"；"导入设置"解压到配置目录暂存文件夹 `_will_be_import_settings_`，**重启应用时整体替换配置目录**（导入后本会话跳过设置回写；导入校验接受 settings.json / Ladders/ 前缀 / scripts.lua 任一存在） |

- 快照载入为**全量还原**：先将四区全部清零再写入快照条目（稀疏存储只记录非零值，未覆盖的地址即为 0）；选文件后弹确认框（引擎运行中附梯级回写提示）；地址越界条目忽略，校验错误以文本汇总提示；旧快照附带的 `rules` 字段被忽略

### 4.11 UI（实际布局）

```text
┌────────────────────────────────────────────────────────────────┐
│ [S] PLCSimulator  [▶启动][■停止] │ [⚙配置][💾保存快照][📂载入快照] │主题▾│ ● 运行状态 │
├────────────────────────────────────────────────────────────────┤
│ Tab: 面板 | 梯形图 | 脚本 | MCP服务 | 线圈 | 离散输入 | 输入寄存器 | 保持寄存器 │
│  面板页：X 输入灯(点击翻转) │ 设备面板 + IR/HR 数码显示(双击编辑) + 复位按钮 │ Y 输出灯 │
│  表格页：地址│值│HEX│二进制(可逐位点击)│浮点 + 分页栏（起始地址/每页行数/翻页跳转）│
│  梯形图页：左侧集合列表(未保存显示"保存"按钮) + 添加/删除梯级/保存载入XML/重新载入，│
│           扫描随主启动/停止，每行 [启用] #N ─┤ ├─┤/├─…──( )── 母线，运行中绿色高亮，│
│           梯级/元件支持拖拽，底部变量定义区（默认收起，声明 $变量）              │
│  脚本页：工具条(启用勾选+保存+状态胶囊+「?」API速查) + 圆角代码编辑器(scripts.lua) │
│  MCP页：状态胶囊 + 接入地址（Streamable HTTP / 旧版 SSE 各一）+ 接入说明 │
├────────────────────────────────────────────────────────────────┤
│ 日志区：[通讯日志|MCP 日志|脚本控制台]卡片 + [⇕收起]│ 12:01:03.123 [RX] 01 03 00 00 00 0A … │
├────────────────────────────────────────────────────────────────┤
│ RX 123 · TX 122 · CRC错误 0        （提示行：锁定拒绝等操作反馈，靠右） │
└────────────────────────────────────────────────────────────────┘
```

UI 原则：

- 功能按钮带图标（Segoe MDL2 Assets）+ 文字（仅纯图标辨识度不足）
- **六个功能 Tab 均为独立 UserControl + 独立 ViewModel**（DataContext 由主窗口注入）；顶部工具栏、四区分页栏、二进制位行组件同样独立成 View
- **配置对话框**（SettingsWindow，卡片式）：**通讯方式**（下拉五选一互斥：Modbus-TCP/Modbus-RTU/MQTT/OPC-UA/EtherNet-IP，仅所选协议卡片显示，运行中锁定）、Modbus-TCP 服务（端口、仅本机）、Modbus-RTU 串口设置（端口下拉/刷新、波特率、数据位、校验位、停止位）、MQTT 通道（内置 broker 启用/监听端口/仅本机 + 外部 broker 地址/端口、客户端 ID、topic 前缀、发布间隔、用户名/密码，附约定说明；启用内置时外部地址/端口禁用保留原值）、OPC-UA 服务（监听端口、仅本机，附接入地址空间说明）、EtherNet-IP 服务（监听端口、仅本机，附符号寻址说明）、面板点位（X/Y/IR/HR 点数 1~256 失焦提交生效 + 各区名称前缀 1~4 位大写字母、失焦生效、四区互斥且保留他区默认名，附记法预览列）、梯形图（启用开关）、MCP 服务（启用开关、仅本机）、显示设置（浮点字序）；五协议卡片不再有独立启用勾选框（由通讯方式派生）；连接类参数任一通道运行中置灰；**主题切换在顶部工具栏下拉**（不在配置页）
- 寄存器表格支持行内编辑（附加属性跟踪编辑态，编辑中的行轮询暂停覆盖）；二进制列逐位点击切换；引擎锁定的地址拒绝写入并回显；数值框统一输入过滤
- 面板页 X 点为实心圆（红=无信号/绿=有信号）、Y 点为空心圆环，点击翻转；点位标签与端子文字前缀取 `Notation` 当前端口名（可在配置页自定义，解析规范名恒可用）；端口说明经双击弹出的端口编辑对话框编辑并自动持久化（X/Y 双击说明框——通断值与说明一并修改，说明框本体只读、悬停提示可编辑；IR/HR 双击热区仅数值框——数值与说明一并修改；任一服务运行中锁定编辑），仅用于标识端口用途、不参与 MCP 寻址；默认点数 X/Y 12、IR/HR 8；页内"复位"按钮一键清零四区数据（确认框，引擎运行中提示地址会被扫描回写）；"独立窗口"按钮把面板整体迁移到独立窗口（同一实例，状态与绑定不丢，便于调试），关闭独立窗口后自动迁回面板 Tab，弹出期间 Tab 显示占位提示，主窗口关闭时联动关闭
- 顶部工具栏设置菜单：**导出/导入设置 zip**（settings.json + Ladders 目录）；导入前确认并强制重启生效，任一服务运行中或存在未保存梯形图修改时禁用
- 底部日志区：通讯日志、MCP 日志与脚本控制台三张卡片切换，可暂停/清空/按方向过滤（RX/TX 着色区分），新日志自动滚动，可整体收起/展开（状态持久化）；Modbus 报文显示 hex，MQTT 报文显示 `MQTT RX/TX {topic} {JSON}` 文本，EtherNet/IP 报文显示 `EIP RX/TX {服务} {符号} {状态}` 文本
- 状态栏固定紧凑高度，显示收发计数与 CRC 错误数；操作提示（锁定拒绝、启动失败原因等）靠右展示，超长截断为省略号并悬停显示全文，空提示自动隐藏
- Light/Dark 双主题（ThemeManager 切换资源字典），主题下拉切换后立即落盘；Avalonia 入口切换主题时同步 Fluent `RequestedThemeVariant`（按主题名 Light/Dark），修复系统深色模式下亮色主题的编辑框等未重模板控件取深色变体前景（白字白底不可见）的问题
- 字号统一三档规范（WPF/Avalonia 双入口一致）：辅助文本 12 / 正文 14 / 标题 16——原 10/11→12、12/13→14、标题类 14→16 批量归并；16 号加粗用于点位编辑弹窗标题、MCP 页接入地址/小节标题、配置页卡片标题；例外保留 MessageDialog 图标字形 26 号，DataGrid 表头取 14；Avalonia 默认 14 经 App.axaml Window 样式命中派生窗，WPF 隐式样式不作用于派生窗、窗口根元素显式 FontSize=14
- Avalonia 数据表格外观微调：DataGrid 禁用自身聚焦消除单元格焦点框、行内编辑框直角、二进制位列宽 95
- 工具栏配置按钮 ToolTip 采用通用文案「打开配置对话框」（不随配置页内容演进失效）

### 4.12 Lua 脚本引擎（`LuaScriptEngine`）

内置 Lua 脚本能力，供现场侧模拟（脚本写 di/ir 充当虚拟传感器）、端口联动与小型业务仿真；脚本页编辑单文件 `scripts.lua`，API 语义、沙箱白名单与完整示例见 `docs/脚本API说明.md`。

- **实现**：MoonSharp 2.0.0 `Preset_HardSandbox` 硬沙箱，按白名单掩码组装核心库（basic/string/math/table/bit32/错误处理/元表/JSON），不加载 io/os/require/load 模块、未注册任何 CLR 互操作对象——脚本无文件、网络、系统、动态求值访问能力
- **执行模型**：每个启用脚本独立后台线程顺序执行，节奏由脚本自身决定（循环 + `wait_ms`；`wait_ms` 直接阻塞当前线程，引擎停止/取消勾选时打断，不影响其他脚本）；无循环的顺序脚本主体执行一遍后线程退出，但**虚拟机与订阅不清理**——`subscribe_port` 回调继续生效，直到取消勾选/故障停用/引擎停止才清理
- **数据访问（地址 0 基，与四区表格一致）**：`read_port(type, addr)`（位区返回 bool、寄存器区返回 0~65535）/ `write_port(type, addr, value)`（ci/di 接受 bool 或数值非零为真；ir/hr 仅数值、截取 0~65535）；区号 type：ci=0 线圈 / di=1 离散输入 / ir=3 输入寄存器 / hr=4 保持寄存器；**di/ir 写为模拟传感器侧入口**（主站协议不可写这两个区，与 Modbus 从站定位一致）
- **事件驱动订阅**：`PlcDataStore` 写入口新增 `PortChanged` 事件（单写/批量写逐地址比对，**写同值不触发**；数据锁外、写入者线程同步执行；数据区复位 ResetAll 不触发）；`subscribe_port(type, addr, fn)` / `unsubscribe_port(type, addr)` 值变化时在写入者线程内即时回调 `fn(type, addr, value)`——变化响应无轮询延迟，回调应轻量（回调内 `wait_ms` 会阻塞写入方线程）
- **并发模型**：MoonSharp Script 非线程安全——同一脚本主体与订阅回调经脚本级 Gate 互斥（脚本全局变量可跨主体/回调安全共享）；全部脚本的回调经引擎级锁**全局串行**（防跨脚本回调链交叉持有 Gate 形成 AB-BA 死锁），锁序引擎锁 → 脚本 Gate 从不反向
- **生命周期与故障**：随主"启动/停止"联动（无启用脚本静默跳过，引擎始终随启停创建）；脚本页顶部「启用脚本」勾选为**唯一开关**（配置页不设卡片；运行期切换即时生效：拉起/打断线程、清理订阅与虚拟机；状态随 `settings.json` 的 `ScriptEnabled` 持久化）；语法错误、运行错误、参数非法（区号/地址非整数、越界、值类型错误）**自动停用该脚本**并经 UI 提示，不影响其余脚本；已知取舍——不含 `wait_ms` 的死循环线程无法强制终止（.NET 不能终止线程），持续到进程退出（后台线程随进程回收）
- **持久化与 UI**：脚本单文件 `%AppData%\PLCSimulator\scripts.lua`（临时文件 + 原子替换；首次启动无文件时落盘示例代码、默认不启用，避免未感知即改写数据区）；设置导出 zip 同步打包 `scripts.lua`，导入校验同步接受；主窗口新增「脚本」Tab（梯形图之后）：工具条（启用勾选 + 保存按钮 + 运行状态胶囊 +「?」API 速查悬停提示）、圆角代码编辑器（Tab 缩进 4 空格、脏文件名星号）、底部文件名栏；`print` 输出进底部日志区"脚本控制台"卡片（脚本停用后残留线程输出丢弃防刷屏）

## 5. 线程模型与性能

| 线程 | 职责 | 说明 |
|---|---|---|
| Socket IO 线程 | TCP 协议收发 | `async/await` 线程池线程，与 UI 无关；EtherNet/IP 另有独立 UDP 循环应答 ListIdentity |
| 串口读循环线程 | RTU 协议收发 | 专用循环 + `Stopwatch` 时间戳切帧，端口异常自动重试 |
| MCP 服务线程 | HTTP 服务收发 | Kestrel 后台承载（进程内 ASP.NET Core），启停由 `SemaphoreSlim` 串行化 |
| 梯形图扫描线程 | 梯形图整程序扫描 | `PeriodicTimer` 50ms tick 独立后台线程，随主窗口"启动/停止"同步开关 |
| Lua 脚本线程 | 脚本主体执行与订阅回调 | 每启用脚本一个独立后台线程（循环 + `wait_ms` 自调节奏）；订阅回调由写入者线程同步驱动、经引擎级锁全局串行（见 4.12） |
| UI 线程 | 界面刷新 | `DispatcherTimer`（Background 优先级）200ms 节流，批量取快照 diff 更新 |

性能要点：

- **数据区单锁保护**：单次读写微秒级，无竞争瓶颈
- **表格规模可控**：数据区固定 65536 点，但四区表格为**分页显示**（每区分页栏 AreaPageBar：起始地址 + 每页行数可调，默认 16 行、最大全区，"上一页/下一页/跳转"滑窗 + 页码回显），只按当前页建行 ViewModel；配合 `VirtualizingPanel.VirtualizationMode="Recycling"` 行虚拟化
- **报文日志双层缓冲**：Core 侧环形缓冲（1000 条，累计计数单调递增支撑增量拉取）+ UI 侧 ObservableCollection（上限 2000 行），高频通信时 UI 不洪泛，日志面板可暂停
- **UI/后台解耦**：ViewModel 层零 UI 框架依赖（App.Shared 共享），对话框与文件选择经 `IDialogService` / 委托注入，UI 线程派发经 `UiDispatcher` 抽象

## 6. 工程结构

```text
PLCSimulator/
├─ PLCSimulator.slnx
├─ README.md                       # 使用指南（地址约定 / MCP 接入 / 模拟量仿真 / 等效实现）
├─ docs/
│  ├─ PLC仿真器设计方案.md
│  ├─ 梯形图使用说明.md          # 梯形图功能使用说明
│  └─ 脚本API说明.md             # Lua 脚本 API 语义、沙箱边界与示例
├─ src/
│  ├─ PLCSimulator.Core/           # 纯逻辑库，net8.0，零 UI 依赖
│  │  ├─ Data/
│  │  │  ├─ PlcDataStore.cs        # 四区数据区（唯一状态源）
│  │  │  ├─ FloatCodec.cs          # Float32 四种字序编解码
│  │  │  ├─ Notation.cs            # 面板端口名全局配置（规范名 X/Y/IR/HR 恒定 + 展示别名，解析候选长前缀优先）
│  │  │  ├─ TargetRef.cs           # 地址引用与解析（TryParse：规范名恒可用、自定义端口名等价别名）
│  │  │  └─ SnapshotService.cs     # 快照捕获/恢复（稀疏 JSON，全量还原）
│  │  ├─ Communication/
│  │  │  └─ ICommChannel.cs        # 通讯通道生命周期抽象（Modbus/MQTT/OPC UA… 统一启停契约）
│  │  ├─ Modbus/
│  │  │  ├─ TcpServer.cs           # TCP 通道（ICommChannel 实现）
│  │  │  ├─ RtuServer.cs           # RTU 通道 + RtuFrameAssembler 混合切帧
│  │  │  ├─ ModbusRequestHandler.cs # PDU 请求处理（协议层核心，TCP/RTU 共用，可单测）
│  │  │  ├─ Crc16.cs               # CRC16 查表法
│  │  │  └─ Frames.cs              # MBAP / PDU 编解码 + 异常码
│  │  ├─ Mqtt/
│  │  │  ├─ MqttChannel.cs         # MQTT 通道（ICommChannel 实现，MQTTnet 客户端 + 后台重连/发布循环）
│  │  │  ├─ EmbeddedMqttBroker.cs  # 内置 MQTT broker（MQTTnet 内嵌服务端，可选启用，凭据校验）
│  │  │  ├─ MqttChannelOptions.cs  # broker/前缀/周期/认证/点位数量参数
│  │  │  └─ MqttPayload.cs         # 固定 topic 约定 + 遥测/写入指令 JSON 编解码（可单测）
│  │  ├─ OpcUa/
│  │  │  ├─ OpcUaChannel.cs        # OPC UA 通道（ICommChannel 实现，服务器启停 + 证书引导 + 数据区同步循环）
│  │  │  ├─ OpcUaChannelOptions.cs # 端口/仅本机/点位数量/PKI 路径/同步周期参数
│  │  │  ├─ OpcUaAddressSpace.cs   # 固定约定地址空间纯函数（NodeId 文本映射/可写性，可单测）
│  │  │  ├─ OpcUaServer.cs         # StandardServer 子类（挂接节点管理器）
│  │  │  └─ OpcUaNodeManager.cs    # CustomNodeManager2 子类（建地址空间、拦截写入、同步推送订阅）
│  │  ├─ Enip/
│  │  │  ├─ EnipChannel.cs         # EtherNet/IP 通道（ICommChannel 实现，TCP 显式消息 + UDP ListIdentity 双循环）
│  │  │  ├─ EnipChannelOptions.cs  # 端口/仅本机/点位数量/厂商 ID/产品名参数
│  │  │  ├─ EnipProtocol.cs        # 封装头/CPF/CIP 路径与值编解码纯函数（可单测）
│  │  │  └─ EnipRequestHandler.cs  # CIP 服务路由（符号读写/Identity，落 PlcDataStore）
│  │  ├─ Scripting/
│  │  │  ├─ LuaScriptEngine.cs     # MoonSharp 硬沙箱 Lua 引擎（独立线程 + PortChanged 端口事件订阅，见 4.12）
│  │  │  └─ LuaScript.cs           # 脚本模型（名称/代码/启用标记）
│  │  ├─ Ladder/
│  │  │  ├─ LadderProgram.cs       # 集合/梯级/触点/线圈模型 + LadderKinds 枚举
│  │  │  ├─ LadderVariable.cs      # 自定义变量模型 + 名称/引用校验（$名）与 0xF000 保留段常量
│  │  │  ├─ LadderEngine.cs        # PeriodicTimer 50ms 整程序扫描 + 变量地址分配 + 导通快照 + 边沿记忆
│  │  │  ├─ LadderKinds.cs         # 元件类型文本↔枚举唯一映射（单一事实源）
│  │  │  └─ LadderXml.cs           # 梯形图 XML 存取与逐条校验（含 <Variable> 声明与 $引用）
│  │  └─ Logging/TrafficLog.cs     # 报文日志环形缓冲
│  ├─ PLCSimulator.App.Shared/     # 共享前端库（net8.0，WPF/Avalonia 双入口引用，RootNamespace=PLCSimulator.App）
│  │  ├─ Mcp/                      # McpServiceHost（Kestrel 承载）/ PlcPanelTools（工具集）/
│  │  │                            # McpLogService（服务/连接/调用日志）
│  │  ├─ ViewModels/               # MainWindow / Toolbar / ModbusTcp / Rtu / Mqtt / OpcUa / Enip / CommLog / McpLog / Mcp / Script /
│  │  │                            # Panel / RegisterArea(抽象基类)+四区子类 /
│  │  │                            # Ladder(VM/集合/梯级/单元格/变量/编辑模型，按职责拆 partial) /
│  │  │                            # PointEdit / BinaryBits / IDialogService、ICommChannelViewModel 等接口（零 UI 框架依赖）
│  │  ├─ UiDispatcher.cs           # UI 线程派发抽象（平台钩子注册实现，单例复用）
│  │  ├─ ThemeManager.cs           # 主题切换（Light/Dark，随 settings.json 持久化，含 PlatformApply 平台钩子）
│  │  ├─ SettingsStore.cs          # settings.json 读写 + 设置导入/导出 zip（暂存目录下次启动整体替换）
│  │  ├─ LadderStore.cs            # 梯形图集合文件存取（Ladders\ 目录，原子替换）
│  │  └─ ScriptStore.cs            # Lua 脚本单文件存取（scripts.lua，原子替换）
│  ├─ PLCSimulator.App.Avalonia/   # Avalonia 前端（net8.0，主入口，Avalonia 12.1.2 Fluent + DataGrid）
│  │  ├─ Program.cs / App.axaml    # 入口（启动最早阶段 Platform.Register）/ 应用资源与全局字体
│  │  ├─ Platform.cs               # 平台钩子：注册 UiDispatcher 工厂与 ThemeManager.PlatformApply
│  │  ├─ Views/                    # 各页面 View（.axaml）/ DialogService（IDialogService 实现，含嵌套模态泵）/
│  │  │                            # ScriptView（脚本页）/ ScriptLogView（脚本控制台）/
│  │  │                            # MessageDialog / NumericTextInputFilter（数值输入过滤附加属性）等
│  │  ├─ Behaviors/                # DataGridEditBehavior（编辑态跟踪）/ LadderCellDragBehavior（元件拖拽移动）/
│  │  │                            # RungDragReorderBehavior（梯级拖拽排序）/ DoubleClickBehavior 等
│  │  ├─ Converters/               # 值转换器（字符串相等/数值桥接等）
│  │  └─ Themes/                   # Controls.axaml 全局样式 + Light/Dark 主题资源字典
│  └─ PLCSimulator.App/            # WPF 前端（net8.0-windows，遗留并行入口，可随时回退比对）
│     ├─ Platform.cs               # WPF 平台钩子（捕获 Application.Current.Dispatcher / 主题字典替换）
│     ├─ Views/                    # 对应 WPF 页面（XAML，含 ScriptView / ScriptLogView）与 DialogService（IDialogService 的 WPF 实现）
│     ├─ Behaviors/                # 对应 WPF 拖拽/编辑行为
│     ├─ Themes/                   # Controls.xaml（全局样式）+ LightTheme.xaml / DarkTheme.xaml
│     └─ MainWindow.xaml           # 主布局（工具栏 + 八个 Tab + 日志区 + 状态栏）
├─ McpChatDemo/                    # 控制台 Demo：MCP 客户端 + OpenAI 兼容大模型
├─ OpcUaDemo/                      # 控制台 Demo：OPC UA 客户端（浏览/监视/读写/check）
├─ EtherNetIPDemo/                 # 控制台 Demo：EtherNet/IP 显式消息客户端（读写/发现/check）
├─ MqttDemo/                       # 控制台 Demo：MQTT 订阅/读写/独立内置 broker（check）
├─ PublishAppBuildEvent.bat        # 仓库根发布打包脚本（PostBuild 调用，需 7z）：WPF → PLCSimulator-v<版本>-win-x64.zip；
│                                  # Avalonia → PLCSimulator-avalonia-v<版本>.zip（keep-runtimes 保留跨平台 runtimes、no-arch 去架构后缀）
└─ tests/
   └─ PLCSimulator.Core.Tests/     # xUnit：Crc16 / Frames / RequestHandler / Rtu /
                                   #        Snapshot / FloatCodec / PlcDataStore / Notation（规范名/别名解析）/
                                   #        Ladder（扫描语义 + 边沿 + XML 往返/校验）/ LadderConnectivity /
                                   #        LadderVariable（变量命名/$引用/保留段校验）/
                                   #        LadderKinds（映射穷举/容错解析/往返）/
                                   #        TcpIntegration（socket 级 8 功能码往返）/
                                   #        MqttPayload / MqttChannelIntegration / EmbeddedMqttBroker /
                                   #        OpcUaChannel / EnipChannel（三通道编解码单测 + 端到端集成）
```

## 7. 实施里程碑

| 阶段 | 内容 | 验收标准 | 状态 |
|---|---|---|---|
| M1 通信内核 | 数据区 + TCP Server + 单元测试 | xUnit 帧编解码单测 + socket 级 TCP 集成测试覆盖 8 个功能码读写；Modbus Poll 作人工冒烟 | ✅ 已完成 |
| M2 监视 UI | 连接控制 + 四区表格编辑/监视 | 表格改值后上位机立即读到新值 | ✅ 已完成 |
| M3 RTU + 日志 | RTU Server、hex 日志 | RTU 报文读写往返、CRC 错误计数准确 | ✅ 已完成 |
| M4 收尾 | 快照持久化、面板页、单文件打包 | self-contained exe 一键运行（publish/） | ✅ 已完成 |
| M5 梯形图 | 表格化 LD 编辑器 + 基础位逻辑扫描引擎（含比较/边沿/取反/或触点、赋值/运算线圈、具名集合） | 置位/复位梯级运行中，上位机读到线圈按逻辑翻转，导通路径实时高亮 | ✅ 已完成 |
| M6 MCP 服务 | Streamable HTTP + 旧版 SSE 兼容、面板工具集、调用日志、McpChatDemo | 大模型客户端经 MCP 成功读写面板点位，联调链路可演示 | ✅ 已完成 |
| M7 v1.0 收尾 | 梯形图自定义变量（$引用 + 0xF000 自动分配）、拖拽编辑（梯级排序/元件移动）、集合手动保存、设置导入/导出 zip、面板复位按钮、发布打包脚本 | 变量 $引用启动后按分配地址参与扫描；导入 zip 重启后配置整体替换；publish 自动产出带版本号 zip | ✅ 已完成 |
| M8 UI 迁移 | WPF → Avalonia 12 主入口切换、App.Shared 共享层抽取、双入口发布链路、逐页视觉零差异对齐 | 各页面截图与 WPF 基线零差异，双入口均可构建发布，功能行为一致 | ✅ 已完成 |
| M8 多协议通道 | 通讯通道模块化（ICommChannel）+ MQTT / OPC UA / EtherNet-IP 三通道 + MQTT 内置 broker + 通讯方式五选一 + 端口名别名模型 + 四个协议 Demo 客户端 | 各通道经对应协议客户端端到端验证（读写/只读拒绝/发现/订阅），Demo `check` 子命令全自动通过 | ✅ 已完成 |
| M9 Lua 脚本 | MoonSharp 硬沙箱脚本引擎（独立线程 + PortChanged 端口事件订阅）、脚本页与脚本控制台（WPF/Avalonia 双侧）、scripts.lua 持久化、设置导出含 scripts.lua、脚本 API 说明文档 | 脚本读写四区与端口订阅联动可演示；执行异常自动停用单脚本不影响其余；随主启停联动 | ✅ 已完成（未发布） |

## 8. 已定决策

| 决策点 | 结论 | 状态 |
|---|---|---|
| Float32 默认字序 | **CDAB**（字节序 [C,D,A,B]，Modicon 字交换），文档与代码一律用字节序定义，不用风格别名 | ✅ 已定 |
| 默认 TCP 端口 | 502（被占用时可改 1502，UI 支持端口 0 由系统分配并回显实际值） | ✅ 已定 |
| 地址显示基 | **16 进制前缀记法**（3x 区显示 30001–3FFFF），固定 **1 基**（40001 风格），5 位补零，不提供 0 基切换 | ✅ 已定 |
| 版本号 | v1.1.1（App 与 App.Avalonia 两应用 csproj `<Version>` 同步维护，标题栏展示 `PLCSimulator · v<版本> · 用户名`） | ✅ 已定 |
| UI 框架 | **Avalonia 12.1.2 为主入口**（net8.0，Fluent 主题 + DataGrid 控件包，自定义样式对齐 WPF 视觉基线），WPF 入口并行保留可回退；UI 无关逻辑抽取 `PLCSimulator.App.Shared` 双入口共用，UI 线程派发/主题应用经各入口 `Platform.Register()` 平台钩子接入 | ✅ 已定 |
| 梯形图变量地址段 | 自定义变量保留段 `0xF000~0xFFFF`（每区 4096 点），引擎启动时按 集合列表顺序 → 声明顺序 自动分配，`$引用` 启动时回写真实地址 | ✅ 已定 |
| 梯形图集合持久化 | **手动保存**：编辑仅标记未保存（列表项"保存"按钮/关窗三选提示），落盘仍为每集合一个 XML 原子替换 | ✅ 已定 |
| 梯形图形态 | **表格化编辑器 + 基础位逻辑**（串联触点、线圈/置位/复位，50ms 扫描）；并联支路经跨梯级**并联连线**（Wire 竖线）或 or 触点实现；定时器/计数器、数据传送不设专用元件，可经 add+cmp、mov 等效实现 | ✅ 已定 |
| 地址段约定 | `0~999` 保留给上位机/现场 I/O 映射点位；梯形图内部临时值一律用集合自定义 `$变量`（自动分配 `0xF000~0xFFFF` 保留段地址），不与外部映射 | ✅ 已定 |
| MCP 服务 | 端口固定 8765，会话模式 + EnableLegacySse（`/mcp`、`/`、`/sse` 均可接入）；默认**关闭**，"仅本机"默认**开**；随主服务启停联动，页内无启停按钮 | ✅ 已定 |
| MCP SDK 版本 | ModelContextProtocol.AspNetCore **1.4.2**（net8 须锁 1.x，2.x 仅 net10） | ✅ 已定 |
| 持久化归一 | 设置统一存 `settings.json`（含主题、面板、MCP、日志收起状态、梯形图对话框目录）；`panel.json` 自动迁移、`theme.txt` 废弃；梯形图集合每集合一个 XML 手动保存到 `Ladders\`；梯形图 XML 为唯一工程格式（旧 JSON 兼容已移除） | ✅ 已定 |
| 主题 | Light / Dark 双主题资源字典，随 settings.json 持久化，未登记值回退 Light | ✅ 已定 |
| 面板默认点数 | 输入/输出 12 点、IR/HR 8 点（配置页 1~256 可调） | ✅ 已定 |
| 通讯方式 | 配置页下拉**五选一互斥**（CommMode 派生各通道 Enabled，仅所选协议卡片显示；持久化沿用各通道 `Enabled` 字段，settings.json 结构不变） | ✅ 已定 |
| 端口名模型 | **内部规范名 X/Y/IR/HR 恒定 + 自定义展示别名**：面板/梯形图内部解析恒接受规范名（自定义名等价、长前缀优先）；MCP 与 MQTT/OPC UA/EtherNet-IP 对外寻址不支持规范名兜底，统一取服务启动时的端口名/点位数快照，改名或调数量需重启对应服务 | ✅ 已定 |
| Lua 脚本沙箱 | MoonSharp 2.0.0 `Preset_HardSandbox` 白名单（basic/string/math/table/bit32/错误处理/元表/JSON），无 io/os/require/load 与 CLR 互操作——脚本无文件/网络/系统访问能力；脚本写 di/ir 允许（模拟传感器侧入口，与主站只读语义不冲突） | ✅ 已定 |
| 脚本持久化与开关 | 单文件 `%AppData%\PLCSimulator\scripts.lua` 手动"保存"落盘（原子替换，导出 zip 随包）；「启用脚本」勾选在脚本页顶部为唯一开关（settings.json `ScriptEnabled`），配置页不设卡片；引擎随主"启动/停止"联动 | ✅ 已定 |
