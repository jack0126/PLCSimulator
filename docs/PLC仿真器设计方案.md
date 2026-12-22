# PLCSimulator · PLC 仿真器设计方案（C# / WPF）

> 版本：v1.6（新增梯形图自定义变量（$名 引用、0xF000 起自动分配）、拖拽编辑（梯级排序/元件移动）、集合手动保存、设置导入/导出与数据复位）　日期：2026-12-22　状态：v1.0.1 已实现

## 1. 产品定位

面向**上位机联调**的桌面级虚拟 PLC：在无真实硬件的环境下，为 HMI、组态软件、SCADA 或自研上位机程序提供一个可读写的 Modbus 从站设备；同时内置 **MCP 服务**，可供大模型客户端直接读写点位。

核心能力：

- **Modbus TCP Server**（默认 :502，支持多客户端并发，空闲超时踢除）
- **Modbus RTU Server**（串口，CRC16 校验，静默 + 预期长度混合切帧，配置页启停）
- **MCP 服务**（Model Context Protocol 服务器，Streamable HTTP，默认 `http://127.0.0.1:8765/mcp`，兼容旧版 HTTP+SSE，随主服务启停联动，开放面板可见点位给大模型读写）
- **四区寄存器模型**：线圈 0x / 离散输入 1x / 输入寄存器 3x / 保持寄存器 4x（每区固定 65536 点）
- **手动编辑**：四区表格与面板直接改值，寄存器多视图（十进制/HEX/可点击二进制/浮点）；面板页一键复位四区数据
- **梯形图（基础位逻辑）**：表格化编辑器按梯级组织触点与线圈，支持常开/常闭/上升沿/下降沿触点、比较元件、能流取反/能流逻辑或，线圈/置位/复位/赋值/运算线圈（add/sub/mul/div/mod，16 位无符号）；**自定义变量**（集合内声明 `$名`，启动时从 0xF000 起自动分配真实地址）；梯级拖拽排序与元件拖拽移动；具名集合管理（手动"保存"落盘）、全部集合同时参与 50ms 扫描（随主窗口"启动/停止"联动，配置页可整体启用/停用），运行中实时高亮导通路径
- **面板页**：X/Y 指示灯面板模拟现场按钮与信号灯，点击翻转、双击改寄存器，直观演示联调效果
- **报文级通讯日志**：hex 帧收发记录（RX/TX 着色），另有 MCP 连接与调用日志，联调排障必备
- **快照持久化**：四区值（稀疏）一键保存/载入（全量还原）
- **设置导入/导出**：工具栏设置菜单一键导出/导入 zip（settings.json + 全部梯形图集合），导入后重启应用整体替换配置目录
- **双主题**：Light / Dark 主题随时切换，随 settings.json 持久化

明确不做的事（边界）：

- 梯形图不提供并联支路、定时器/计数器、数据传送的**专用元件**，但可经现有元件组合等效实现：
  - **并联支路** → 能流逻辑或触点（`or`）：上游能流与位地址逻辑或
  - **计数器** → 运算线圈 `add` 累加 + 比较触点判定（累加值建议用 `HR1000+` 临时变量地址）
  - **计时器** → 运算线圈 `add` 按 50ms 扫描间隔累加 + 比较触点换算时间
  - **数据传送** → 赋值线圈 `mov`（dest = 操作数）直接复制寄存器值
- 不做被控对象（电机、阀门等）物理过程仿真；但输入寄存器 3x 可充当"虚拟传感器模拟量输入"、保持寄存器 4x 充当"设定值/模拟量输出"，按真实点位联调
- 不支持 S7 / OPC UA（如后续需要，通信层按模块扩展）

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
                        │            WPF 前端（MVVM）              │
                        │ 面板 四区表格 梯形图编辑 MCP页 报文日志    │
                        └─────────────────────────────────────────┘
```

关键设计原则：

- **数据区是唯一状态源**：通信服务、梯形图引擎、UI、MCP 工具四方围绕它读写，彼此完全解耦
- **Core 与 UI 严格分离**：`PLCSimulator.Core` 为纯逻辑库（net8.0，仅依赖 System.IO.Ports，零 UI 依赖），协议栈可被控制台程序复用；`PLCSimulator.App` 为 net8.0-windows WPF 前端（另通过包传递引用 ASP.NET Core 框架承载 MCP 服务）
- **ViewModel 层零 WPF 依赖**：MessageBox/文件对话框/编辑窗口全部经委托或 `IDialogService` 注入，每个页面有独立 ViewModel
- 主数据通路：上位机 → Modbus 服务 → 数据区（绿色焦点链路）

## 3. 技术选型

| 项目 | 选型 | 理由 |
|---|---|---|
| 运行时 | .NET 8 (LTS) + WPF | 长期支持，Win10/11 原生 |
| MVVM | CommunityToolkit.Mvvm 8.4.2 | 源代码生成器，`[ObservableProperty]` 省去样板代码 |
| Modbus 协议栈 | **自研**（约 500 行） | TCP/RTU 报文格式简单；NModbus4 等开源库已停止维护，自研可控且无依赖风险 |
| MCP | ModelContextProtocol.AspNetCore **1.4.2** | 官方 C# SDK；net8 必须锁 1.x（2.x 起仅支持 net10），运行需本机 ASP.NET Core 8 运行时 |
| 序列化 | System.Text.Json + XML | 快照/设置持久化用 JSON；梯形图存取用 XML |
| 串口 | System.IO.Ports 8.0.0 | 官方 NuGet 包 |
| UI | 原生 WPF + DataGrid（行虚拟化 Recycling） | 极简风格，不引入控件库；Light/Dark 双主题资源字典 |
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
| `1000` 以后（如 `X1000` / `Y1000` / `IR1000` / `HR1000`） | **PLC 临时变量**——梯形图内部中间标志位、计数器/计时器累加值等，不与外部映射，避免与上位机点位冲突 |
| `0xF000 ~ 0xFFFF` | **梯形图自定义变量保留段**（每区 4096 点，引擎启动时按声明顺序自动分配，见 4.4），不与外部映射 |

关键细节（对接上位机的高频坑）：

- **Float32 字序可配置**：ABCD / CDAB / BADC / DCBA（`FloatCodec` 用字节序 [B0,B1,B2,B3] 定义，B0 为最高有效字节），默认 **CDAB**（Modicon 字交换）
- **有符号/无符号/HEX/二进制多视图**，表格中直接切换；浮点视图跨本行 + 下一行寄存器对，可编辑回写；二进制列支持逐位点击切换（复用共享位行组件，完整走锁定/同步/回滚链路）
- 地址显示采用 **16 进制前缀记法**（0x/1x/3x/4x 区基地址 0x0000/0x10000/0x30000/0x40000，前缀 + 4 位十六进制恰好覆盖 65536 个点位）；偏移策略可配置（0 基 vs 1 基显示，即 40001 ↔ offset 0），默认 **1 基**
- 数值输入框统一挂接输入过滤附加属性（`NumericTextInputFilter`：U16 十进制/0x 十六进制、16 进制地址、纯数字等模式），键入/粘贴/拖放三层拦截，范围校验保留在提交时

### 4.2 Modbus TCP Server（`TcpServer`）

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

- `SerialPort` 收发，CRC16（Modbus 查表法）
- **帧间静默 ≥3.5 字符时间**判定帧边界（波特率 >19200 时按规范固定 1.75ms）
- 帧边界实现方案：后台持续读循环（不依赖不可靠的 `DataReceived` 事件），每收到字节用 `Stopwatch` 记录时间戳写入缓冲区
- **混合切帧策略（`RtuFrameAssembler`，实测关键改进）**：批量交付会抹平帧间时间差，仅靠静默切帧可能把同批到达的两帧合成一帧双双丢弃。因此对主站请求按"预期长度 + CRC 校验"提前成帧（01~06/08 固定 8 字节、0F/10 按 byteCount 推算、07/11 等按规范长度），长度不可判定或 CRC 不符时回退静默切帧
- 广播帧（UnitId = 0）只执行不回帧；UnitId 过滤不匹配时不响应
- 波特率/数据位/校验位/停止位可配置（默认 COM3 / 9600 / 8 / None / 1）；配置页"启停 RTU"开关（`RtuEnabled` 随 settings.json 持久化）
- **连接类参数仅在服务停止时可编辑**（TCP 端口、仅本机、RTU 串口参数运行中自动置灰），这些参数仅在启动时读取
- 诊断计数器：CRC 错误数在状态栏展示
- 无串口环境的联调建议：用 com0com 虚拟串口对，一端接 PLCSimulator，一端接被测程序

### 4.4 梯形图引擎（`LadderEngine` + `LadderProgram`）

表格化编辑器：每行 = 一个梯级，6 个串联触点槽 + 1 个线圈槽，点击单元格弹出对话框编辑；按住左侧"启用勾选框 + 序号"区域上下拖动可调整梯级顺序，按住有元件的单元格拖到空格可移动元件（平移不交换，目标格必须为空），运行中两者锁定。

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
| 赋值线圈 | `mov` | 能流为真时 `目标(IR/HR) = 操作数`（非累加、每周期覆盖）；操作数为 `operand`（IR/HR 寄存器，优先）或 `value`（常量 0~65535） |
| 运算线圈 | `add` / `sub` / `mul` / `div` / `mod` | 能流为真时 `目标(IR/HR) = 目标 op 操作数`；操作数同上；16 位无符号自然回绕（含减法下溢，如 3-5=65534），除/模零跳过本周期不报错 |

**自定义变量**：每个集合可在底部"变量定义区"声明变量（变量类型 X/Y/IR/HR + 名称 + 说明），触点/线圈的目标与运算线圈的操作数可直接写 `$变量名` 引用，免去记具体地址：

- 命名规则：字母开头、仅字母与数字、区分大小写；引用一律带 `$` 前缀（声明名不含，校验规则由 `LadderVariableName` 统一维护）
- **地址自动分配**：引擎启动（`Start`）时按 集合列表顺序 → 声明顺序，对 X/Y/IR/HR 四区各自从 `0xF000` 起依次分配真实地址（0xF000~0xFFFF 为变量保留段，每区 4096 个），随后把梯级中的 `$引用` 回写为真实地址；地址分配跨集合全局编号，`$引用` 仅在本集合的声明表内解析
- 引用无法解析（未声明/名称无效/区类型不匹配）时所在梯级**自动停用**，错误文本逐条上报 UI，不阻断其余梯级扫描
- 编辑对话框目标/操作数支持 `$变量名`（引擎启动前不落真实地址）；集合 XML 以 `<Variable Name Area Description>` 声明，`$引用` 原样写入 Target/Operand

其余扫描与编辑语义要点：

- 执行语义：自上而下、梯级内从左到右串联求值（能流 AND），空槽直通；每 50ms 整程序扫描一遍（`PeriodicTimer` 后台线程，扫描随主窗口"启动/停止"同步开关、共用 `PlcDataStore`），上位机经 Modbus 实时可见写入结果
- **边沿记忆**：引擎内部三态字节数组（0=未知/1=false/2=true，按 集合×梯级×槽 展平）；引擎 Start、梯级数变化或梯级停用（含故障自动停用）时置未知，下个周期重建基线，避免启动/再启用产生伪边沿
- **具名集合**：编辑器左侧为集合列表（新建/删除/重命名/点击切换打开），`LadderProgram` 带 Name；**所有集合按列表顺序同时参与扫描**；集合增删/载入 XML/梯级结构编辑受运行中锁定，切换打开集合与重命名运行中允许
- **手动保存持久化**：集合增删、梯级增删、单元格回写、梯级启用勾选、变量编辑、载入 XML、重命名后仅标记"未保存"（集合列表项出现"保存"按钮，点击才落盘，支持"保存全部"）；落盘写 `%AppData%\PLCSimulator\Ladders\<集合名>.xml`（每集合一个文件，临时文件 + `File.Move(overwrite)` 原子替换，冲突检测 OrdinalIgnoreCase；重命名先写新文件再删旧文件，删除集合连带删文件）；关窗时有未保存修改弹"保存并退出 / 放弃 / 取消"三选，保存失败取消关闭；启动时全部载入（集合名取文件名，解析错误报告但不删文件；"0 梯级且有错误"的文件跳过不建集合），无文件时建默认"主程序"并落盘
- 地址记法与面板页一致：**X00 = 输入（1x）、Y00 = 输出（0x）、IR00 = 输入寄存器（3x）、HR00 = 保持寄存器（4x）**，由 `TargetRef.TryParse`（`PLCSimulator.Core.Data`）统一解析，仅接受该面板记法（不支持 `coil:` / `di:` / `ir:` / `hr:` 冒号记法），编号仅接受纯数字；目标与操作数另支持 `$变量名` 引用（见上文自定义变量）；梯形图保存统一格式化为 X/Y 与 IR/HR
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

### 4.5 MCP 服务（`McpServiceHost` + `PlcPanelTools`）

内置 Model Context Protocol 服务器，让大模型客户端直接读写面板可见点位：

- **实现**：ModelContextProtocol.AspNetCore 1.4.2（Streamable HTTP）；WPF 进程内 Kestrel 承载，`SemaphoreSlim` 防并发启停
- **端点**：端口固定 8765；监听地址随"仅本机"勾选（勾选 `127.0.0.1`，取消 `0.0.0.0` 局域网可接入）；`/mcp` 与根路径 `/` 同时映射（兼容只填 `host:port` 的客户端），另开 `/sse` 兼容旧版 HTTP+SSE 传输（会话模式 + `EnableLegacySse=true`：标准 Streamable HTTP 客户端连 `/mcp` 握手，旧版客户端 GET `/sse` 建 SSE 流后 POST `/message`）
- **生命周期**：与 RTU/梯形图一致——随主工具栏"启动/停止"联动；配置页"启用 MCP 服务"复选框（`McpEnabled`，默认关）控制是否随启动拉起，运行中勾选/取消立即启停；"仅本机"（默认开）运行中修改立即重启生效；MCP 页不设启停按钮，仅显示状态胶囊/接入地址/说明；启动失败仅提示不阻断 TCP（与 RTU 同语义）
- **工具集 `PlcPanelTools`**：只开放面板可见点位——X/IR 只读、Y/HR 可读写；`list_panel_points` / `read_x` / `read_y` / `write_y` / `read_ir` / `read_hr` / `write_hr`；地址仅面板记法（`TargetRef.TryParse`），X/Y 支持面板别名；写入检查梯形图锁定（`IsLocked`），拒绝时返回文本错误——**全链路错误文本返回、不抛异常**；面板元数据经 `Dispatcher.Invoke` 切 UI 线程读取避免集合竞态
- **日志**：`McpLogService` 统一收集「服务」（启停）/「连接」（会话建立/关闭、SSE 流建立/断开）/「调用」（每个工具的调用与返回）三类日志，展示于底部日志区 MCP 卡片
- **McpChatDemo**：独立控制台示例程序（不在解决方案内，`dotnet run --project McpChatDemo` 运行），演示「大模型 → MCP 工具 → PLC 点位」完整链路（MCP 客户端 + OpenAI 兼容 API）

### 4.6 快照与配置持久化

| 文件 | 内容 | 保存方式 |
|---|---|---|
| 快照 JSON（用户选择路径） | 四区**非零值稀疏存储**（`SnapshotService`） | 工具栏"保存快照/载入快照" |
| 梯形图 XML（用户选择路径） | 梯形图集合（变量声明 + 梯级/元件） | 梯形图页"保存 XML / 载入 XML"（文件对话框过滤 *.xml，上次目录随 settings.json 记忆，默认"文档"目录） |
| `Ladders\<集合名>.xml`（%AppData%\PLCSimulator） | 梯形图集合**手动保存**，每集合一个文件 | 编辑仅标记未保存（列表项"保存"按钮/关窗提示/设置导入导出前校验），启动时全部载入 |
| `settings.json`（%AppData%\PLCSimulator） | 主题（Theme，Light/Dark）、TCP（端口、仅本机）、RTU（启停开关、串口参数与上次选择）、梯形图启用开关、MCP（启用、仅本机）、日志区收起状态、梯形图 XML 对话框目录、面板点位数量与标签（`Panel` 节） | 变更即时或关窗时自动保存（临时文件 + `File.Move` 原子替换）；旧版 `panel.json` 首次启动自动迁移到 `Panel` 节；theme.txt 已废弃 |
| 设置导出 zip（用户选择路径） | settings.json + Ladders 目录整体打包 | 工具栏设置菜单"导出设置"；"导入设置"解压到配置目录暂存文件夹 `_will_be_import_settings_`，**重启应用时整体替换配置目录**（导入后本会话跳过设置回写） |

- 快照载入为**全量还原**：先将四区全部清零再写入快照条目（稀疏存储只记录非零值，未覆盖的地址即为 0）；选文件后弹确认框（引擎运行中附梯级回写提示）；地址越界条目忽略，校验错误以文本汇总提示；旧快照附带的 `rules` 字段被忽略

### 4.7 UI（实际布局）

```text
┌────────────────────────────────────────────────────────────────┐
│ [S] PLCSimulator  [▶启动][■停止] │ [⚙配置][💾保存快照][📂载入快照] │主题▾│ ● 运行状态 │
├────────────────────────────────────────────────────────────────┤
│ Tab: 面板 | 梯形图 | MCP服务 | 线圈 | 离散输入 | 输入寄存器 | 保持寄存器 │
│  面板页：X 输入灯(点击翻转) │ 设备面板 + IR/HR 数码显示(双击编辑) + 复位按钮 │ Y 输出灯 │
│  表格页：地址│值│HEX│二进制(可逐位点击)│浮点 + 分页栏（起始地址/每页行数/翻页跳转）│
│  梯形图页：左侧集合列表(未保存显示"保存"按钮) + 添加/删除梯级/保存载入XML，     │
│           扫描随主启动/停止，每行 [启用] #N ─┤ ├─┤/├─…──( )── 母线，运行中绿色高亮，│
│           梯级/元件支持拖拽，底部变量定义区（默认收起，声明 $变量）              │
│  MCP页：状态胶囊 + 接入地址（Streamable HTTP / 旧版 SSE 各一）+ 接入说明 │
├────────────────────────────────────────────────────────────────┤
│ 日志区：[通讯日志|MCP 日志]卡片 + [⇕收起]│ 12:01:03.123 [RX] 01 03 00 00 00 0A … │
├────────────────────────────────────────────────────────────────┤
│ RX 123 · TX 122 · CRC错误 0        （提示行：锁定拒绝等操作反馈，靠右） │
└────────────────────────────────────────────────────────────────┘
```

UI 原则：

- 功能按钮带图标（Segoe MDL2 Assets）+ 文字（仅纯图标辨识度不足）
- **六个功能 Tab 均为独立 UserControl + 独立 ViewModel**（DataContext 由主窗口注入）；顶部工具栏、四区分页栏、二进制位行组件同样独立成 View
- **配置对话框**（SettingsWindow，卡片式）：Modbus-TCP 服务（端口、仅本机开关）、Modbus-RTU 串口设置（启停 RTU 开关、端口下拉/刷新、波特率、数据位、校验位、停止位）、梯形图（启用开关）、MCP 服务（启用开关、仅本机）、显示设置（浮点字序、1 基地址开关）、面板点位（X/Y/IR/HR 点数，1~256 自动生效）；连接类参数服务运行中置灰；**主题切换在顶部工具栏下拉**（不在配置页）
- 寄存器表格支持行内编辑（附加属性跟踪编辑态，编辑中的行轮询暂停覆盖）；二进制列逐位点击切换；引擎锁定的地址拒绝写入并回显；数值框统一输入过滤
- 面板页 X 点为实心圆（红=无信号/绿=有信号）、Y 点为空心圆环，点击翻转；标签可编辑并自动持久化；默认点数 X/Y 12、IR/HR 8；页内"复位"按钮一键清零四区数据（确认框，引擎运行中提示地址会被扫描回写）
- 顶部工具栏设置菜单：**导出/导入设置 zip**（settings.json + Ladders 目录）；导入前确认并强制重启生效，任一服务运行中或存在未保存梯形图修改时禁用
- 底部日志区：通讯日志与 MCP 日志两张卡片切换，可暂停/清空/按方向过滤（RX/TX 着色区分），新日志自动滚动，可整体收起/展开（状态持久化）
- 状态栏显示收发计数与 CRC 错误数；操作提示（锁定拒绝、启动失败原因等）单行靠右展示，空提示自动隐藏
- Light/Dark 双主题（ThemeManager 切换资源字典），主题下拉切换后立即落盘

## 5. 线程模型与性能

| 线程 | 职责 | 说明 |
|---|---|---|
| Socket IO 线程 | TCP 协议收发 | `async/await` 线程池线程，与 UI 无关 |
| 串口读循环线程 | RTU 协议收发 | 专用循环 + `Stopwatch` 时间戳切帧，端口异常自动重试 |
| MCP 服务线程 | HTTP 服务收发 | Kestrel 后台承载（进程内 ASP.NET Core），启停由 `SemaphoreSlim` 串行化 |
| 梯形图扫描线程 | 梯形图整程序扫描 | `PeriodicTimer` 50ms tick 独立后台线程，随主窗口"启动/停止"同步开关 |
| UI 线程 | 界面刷新 | `DispatcherTimer`（Background 优先级）200ms 节流，批量取快照 diff 更新 |

性能要点：

- **数据区单锁保护**：单次读写微秒级，无竞争瓶颈
- **表格规模可控**：数据区固定 65536 点，但四区表格为**分页显示**（每区分页栏 AreaPageBar：起始地址 + 每页行数可调，默认 16 行、最大全区，"上一页/下一页/跳转"滑窗 + 页码回显），只按当前页建行 ViewModel；配合 `VirtualizingPanel.VirtualizationMode="Recycling"` 行虚拟化
- **报文日志双层缓冲**：Core 侧环形缓冲（1000 条，累计计数单调递增支撑增量拉取）+ UI 侧 ObservableCollection（上限 2000 行），高频通信时 UI 不洪泛，日志面板可暂停
- **UI/后台解耦**：ViewModel 层零 WPF 依赖，对话框与文件选择经 `IDialogService` / 委托注入

## 6. 工程结构

```text
PLCSimulator/
├─ PLCSimulator.slnx
├─ README.md                       # 使用指南（地址约定 / MCP 接入 / 模拟量仿真 / 等效实现）
├─ docs/
│  └─ PLC仿真器设计方案.md
├─ src/
│  ├─ PLCSimulator.Core/           # 纯逻辑库，net8.0，零 UI 依赖
│  │  ├─ Data/
│  │  │  ├─ PlcDataStore.cs        # 四区数据区（唯一状态源）
│  │  │  ├─ FloatCodec.cs          # Float32 四种字序编解码
│  │  │  ├─ TargetRef.cs           # 地址引用与统一解析（X/Y/IR/HR 面板记法）
│  │  │  └─ SnapshotService.cs     # 快照捕获/恢复（稀疏 JSON，全量还原）
│  │  ├─ Modbus/
│  │  │  ├─ TcpServer.cs           # TCP 服务 + PDU 请求处理（可单测）
│  │  │  ├─ RtuServer.cs           # RTU 服务 + RtuFrameAssembler 混合切帧
│  │  │  ├─ Crc16.cs               # CRC16 查表法
│  │  │  └─ Frames.cs              # MBAP / PDU 编解码 + 异常码
│  │  ├─ Ladder/
│  │  │  ├─ LadderProgram.cs       # 集合/梯级/触点/线圈模型 + LadderKinds 枚举
│  │  │  ├─ LadderVariable.cs      # 自定义变量模型 + 名称/引用校验（$名）与 0xF000 保留段常量
│  │  │  ├─ LadderEngine.cs        # PeriodicTimer 50ms 整程序扫描 + 变量地址分配 + 导通快照 + 边沿记忆
│  │  │  ├─ LadderKinds.cs         # 元件类型文本↔枚举唯一映射（单一事实源）
│  │  │  └─ LadderXml.cs           # 梯形图 XML 存取与逐条校验（含 <Variable> 声明与 $引用）
│  │  └─ Logging/TrafficLog.cs     # 报文日志环形缓冲
│  └─ PLCSimulator.App/            # WPF 前端（net8.0-windows）
│     ├─ Mcp/                      # McpServiceHost（Kestrel 承载）/ PlcPanelTools（工具集）/
│     │                            # McpLogService（服务/连接/调用日志）
│     ├─ ViewModels/               # MainWindow / Toolbar / Rtu / CommLog / McpLog / Mcp /
│     │                            # Panel / RegisterArea(抽象基类)+四区子类 /
│     │                            # Ladder(VM/集合/梯级/单元格/变量/编辑模型) /
│     │                            # RegisterEdit / BinaryBits / IDialogService 等接口
│     ├─ Views/                    # ToolbarView / PanelView / LadderView / McpView /
│     │                            # CoilsView / DiscreteInputsView / InputRegistersView /
│     │                            # HoldingRegistersView / AreaPageBar / BitEditRow /
│     │                            # CommLogView / McpLogView / SettingsWindow /
│     │                            # RegisterEditWindow / LadderCellEditWindow /
│     │                            # NumericTextInputFilter（数值输入过滤附加属性）/
│     │                            # DialogService（IDialogService 的 WPF 实现）
│     ├─ Behaviors/                # DataGridEditBehavior（编辑态跟踪）/
│     │                            # LadderCellDragBehavior（元件拖拽移动）/
│     │                            # RungDragReorderBehavior（梯级拖拽排序）
│     ├─ Themes/                   # Controls.xaml（全局样式）+ LightTheme.xaml / DarkTheme.xaml
│     ├─ ThemeManager.cs           # 主题切换（Light/Dark，随 settings.json 持久化）
│     ├─ SettingsStore.cs          # settings.json 读写 + 设置导入/导出 zip（暂存目录下次启动整体替换）
│     ├─ LadderStore.cs            # 梯形图集合文件存取（Ladders\ 目录，原子替换）
│     └─ MainWindow.xaml           # 主布局（工具栏 + 七个 Tab + 日志区 + 状态栏）
├─ McpChatDemo/                    # 独立控制台 Demo：MCP 客户端 + OpenAI 兼容大模型（不在 slnx 内）
├─ PLCSimulator-v<版本>-win-x64.zip # dotnet publish 后由 PostBuild 自动打包（PublishBuildEvent.bat，需 7z）
└─ tests/
   └─ PLCSimulator.Core.Tests/     # xUnit：Crc16 / Frames / RequestHandler / Rtu /
                                   #        Snapshot / FloatCodec / PlcDataStore /
                                   #        Ladder（扫描语义 + 边沿 + XML 往返/校验）/
                                   #        LadderVariable（变量命名/$引用/保留段校验）/
                                   #        LadderKinds（映射穷举/容错解析/往返）/
                                   #        TcpIntegration（socket 级 8 功能码往返）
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

## 8. 已定决策

| 决策点 | 结论 | 状态 |
|---|---|---|
| Float32 默认字序 | **CDAB**（字节序 [C,D,A,B]，Modicon 字交换），文档与代码一律用字节序定义，不用风格别名 | ✅ 已定 |
| 默认 TCP 端口 | 502（被占用时可改 1502，UI 支持端口 0 由系统分配并回显实际值） | ✅ 已定 |
| 地址显示基 | **16 进制前缀记法**（3x 区显示 30000–3FFFF），默认 **1 基**（40001 风格），设置中可切换 0 基 | ✅ 已定 |
| 版本号 | v1.0.1（唯一来源 App csproj `<Version>`，标题栏展示 `PLCSimulator · v<版本> · 用户名`） | ✅ 已定 |
| 梯形图变量地址段 | 自定义变量保留段 `0xF000~0xFFFF`（每区 4096 点），引擎启动时按 集合列表顺序 → 声明顺序 自动分配，`$引用` 启动时回写真实地址 | ✅ 已定 |
| 梯形图集合持久化 | **手动保存**：编辑仅标记未保存（列表项"保存"按钮/关窗三选提示），落盘仍为每集合一个 XML 原子替换 | ✅ 已定 |
| 梯形图形态 | **表格化编辑器 + 基础位逻辑**（串联触点、线圈/置位/复位，50ms 扫描）；并联支路、定时器/计数器、数据传送不设专用元件，可经 or 触点、add+cmp、mov 等效实现 | ✅ 已定 |
| 地址段约定 | `0~999` 保留给上位机/现场 I/O 映射点位；**PLC 临时变量一律用 1000 以后地址**（X1000/Y1000/IR1000/HR1000），不与外部映射 | ✅ 已定 |
| MCP 服务 | 端口固定 8765，会话模式 + EnableLegacySse（`/mcp`、`/`、`/sse` 均可接入）；默认**关闭**，"仅本机"默认**开**；随主服务启停联动，页内无启停按钮 | ✅ 已定 |
| MCP SDK 版本 | ModelContextProtocol.AspNetCore **1.4.2**（net8 须锁 1.x，2.x 仅 net10） | ✅ 已定 |
| 持久化归一 | 设置统一存 `settings.json`（含主题、面板、MCP、日志收起状态、梯形图对话框目录）；`panel.json` 自动迁移、`theme.txt` 废弃；梯形图集合每集合一个 XML 手动保存到 `Ladders\`；梯形图 XML 为唯一工程格式（旧 JSON 兼容已移除） | ✅ 已定 |
| 主题 | Light / Dark 双主题资源字典，随 settings.json 持久化，未登记值回退 Light | ✅ 已定 |
| 面板默认点数 | 输入/输出 12 点、IR/HR 8 点（配置页 1~256 可调） | ✅ 已定 |
