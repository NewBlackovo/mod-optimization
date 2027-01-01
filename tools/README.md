# 1.15.40.0 / 1.15.41.0 研发工具

## dev21 · 静态加入判定回归

按下方服务端验证流程在隔离目录构建 eventtest 和 dev21 的 ReboundGuardCheck_SERVER.dll，创建 `.ra-isolated-lab` 空标记，单独设 `RA_TEST_JOIN_GUARD=1` 后使用原 eventtest 参数运行，完成后清除此变量。仅分析 Stalled、Moving、Pinned 和 Blocker，未安装守卫、不调用断开路径。输出 `check` 为断言，`observation` 为风险表征，不能计作通过或真实误断。见[匿名记录](../docs/bench-data/ra-100-ntcs/dev21-join-offline.txt)与[风险说明](../docs/RA-1.0.0-dev21.md#2026-12-31--停滞加入保护离线核对)。

**独立 Python 复核**（3.11+ 标准库；云端实测 3.12.14）。在仓库根目录保留[模型源码](eventtest/join_model.py)、[测试源码](eventtest/test_join_model.py)与上述匿名记录，直接执行；无需游戏、DLL 或设置 `RA_TEST_JOIN_GUARD`。变异测试只在内存中修改本仓库的 Python 方法，不执行档案内容。

```sh
python3 -I -B tools/eventtest/test_join_model.py -v
python3 -I -B tools/eventtest/join_model.py
```

[云端输出与限制](../docs/RA-1.0.0-dev21.md#停滞加入双模型)：80 项逻辑对照、2 项未安装标记仅核档，5 项观察单列。候选与策略变体只是假设，不替代上述 C# 隔离验证或真实多人重连验证。文档检查脚本不自动执行这两条命令。

## dev21 · Windows 肢体选择微测

[候选与边界](../docs/RA-1.0.0-dev21.md#2026-12-31--肢体选择离线候选)。不要在游戏或工作树内构建；从空白隔离工作目录执行，`$repo`、`$game`、`$pub` 分别为仓库根、真实 Windows 1.15.41.0 游戏目录与 LuaCs 的 Windows 公共引用目录的绝对路径。需要 .NET 8 目标包和运行时。工具只读程序集，不加载模组或启服。

```powershell
Copy-Item "$repo/tools/healthcheck" ./healthcheck -Recurse
New-Item .ra-isolated-lab -ItemType File -ErrorAction Stop | Out-Null
dotnet build ./healthcheck -c Release -o ./out "-p:GameDir=$game" "-p:PubDir=$pub" "-p:RepoRoot=$repo" -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'healthcheck build failed' }
foreach ($order in 'ABBABAAB','BAABABBA') {
    $rows = dotnet ./out/healthcheck.dll $game $order
    if ($LASTEXITCODE) { throw 'healthcheck failed' }
    $rows | Set-Content -Encoding ascii "dev21-limb-$order.json"
}
```

从仓库根用 `python -I -B tools/healthcheck/report.py` 复算已归档窗口，`python -I -B tools/healthcheck/test_report.py` 核对归档及错配反例；默认仅接收既有 8.0.18 数据，不替换原件。两个进程输入相同，不视为两组独立病症样本。

## dev21 · Windows 信号分派

仅适用 dev21、Windows 1.15.41.0、LuaCs 1.0.125。先按下方 [verify-server.ps1](verify-server.ps1) 的隔离流程编译服务端脚本。取 `$mod` 为该次产物 ReboundGuardCheck_SERVER.dll 的绝对路径，`$game` 为真实游戏目录，`$lua` 为 LuaCs 包根，`$repo` 为库根；在**另建的空白隔离目录**中执行以下 PowerShell。不要在游戏目录或运行中插件进程内执行。

```powershell
$plugin = Join-Path $lua 'Windows/Server'
$pub = Join-Path $lua 'Content/Publicized/Windows'
Copy-Item "$repo/tools/signalcheck" ./signalcheck -Recurse
New-Item .ra-isolated-lab -ItemType File -ErrorAction Stop | Out-Null
$env:REBOUNDGUARD_SETTINGS = Join-Path $pwd 'isolated.txt'
$env:REBOUNDGUARD_PROFILE = 'optimized'
dotnet build ./signalcheck -c Release -o ./out "-p:GameDir=$game" "-p:PubDir=$pub" "-p:LuaCsDir=$plugin" -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'signalcheck build failed' }
dotnet ./out/signalcheck.dll $mod $game $plugin
if ($LASTEXITCODE) { throw 'signalcheck failed' }
```

要求本地已有 .NET 8 目标包与运行时。安装状态和实际调用计数分开核验，12 组配置及 10 个运行切换窗口须全部通过。仅信号入口离线回放，不加载 NTCS 或运行真人服务器。[方法和边界](../docs/RA-1.0.0-dev21.md) · [参考输出](../docs/bench-data/ra-100-ntcs/dev21-signal-offline.txt)。

## dev21 · NTCS 本体慢步取证

`python -I -B tools/bench/ntcs/physics_tail.py` 按场复算九份散落窗口；`python -I -B tools/bench/ntcs/test_report.py` 检查样本、构建、分段及错配。`RA_NT_PHASES=crew` 只观察角色、医疗和状态效果；`RA_NT_PHASES=1` 另观察地图，可能触发物品调度的外部补丁保护。仅用于开启物理探针的隔离本体医疗场，不与回调探针同时开。各段含子调用，不可相加，模式分开，不与普通跑分混用。见[操作与限制](../docs/RA-1.0.0-dev21.md)。

## dev13 · Linux、混装换局和 AI 标签

从仓库根目录运行 `python -I -B tools/bench/check_100_dev13.py`。Python 3.10+，只使用标准库。[记录与实验设置](../docs/RA-1.0.0-dev13.md)包含两个版本的 Linux 验证、首次失败和独立进程对照。所有专服实验只在自备的无人隔离副本运行，依照下面 dev12 的准备方法启用回环限制。

- Windows 测试程序 `tools/bench/vanilla324/windows.py LAB LOOPBACK_DLL PROBE_DLL OUT --ticks 1000 --host --activity` 记录每步目标、关节、接触、清醒物理体和采样开销。两组用同一探针，单个进程结束后再开始下一轮。测量包括探针开销。物理数据写到 `ticks.csv.activity`，使用 `fixed.py --export RUN OUT.frames.csv` 连同其他逐步数据匿名导出。
- 同局试验在 dev13 专服开启 LabCandidateLocals、LabItemTargetRules、LabItemTagScreen 后重启。改用 `--ticks 1024 --host --world --tag-pairs ABBA` 或 BAAB。Linux 私有副本也能设置 `RA_TAG_PAIRS`，其余环境变量见 dev12 的固定步数实验。每组 4 步，至少预热 32 步，正式测量为 32 的倍数。A 关闭标签筛选，B 开启。不能与四组 AI 消融同时运行。用 `vanilla324/tags.py` 复算归档的 Windows 四轮。
- 混装服务器按下方协议端说明设置独立目录，`RA_EXPECT_BUILD=v11541-dev-1000-13`、`RA_WALK=1`。两轮共用连接时设 `RA_ROUNDS=2`，使用 32 端及同样的负载命令。用 `vanilla324/network.py LAB_ROOT/TAG` 导出。跨轮使用有活动弹体的样本检查角色，避免把累计生成量当成当前弹体。
- 两版 Linux 目标分别运行 `tools/verify-server.ps1 -Target Linux`，开启 `RA_CHECK_ENEMY=1`、`RA_CHECK_ACCESS=1`。在 Linux 上用 .NET 8、相应 Posix 游戏程序集及 LuaCs 依赖执行产出的逐项检查。普通套件不设 `RA_RECHECK_LATE`。诊断运行单独设为 1 时，只对尚未写入且 late、fallback 各增加 1、bad 不变、功能未停用的指定队列检查最多重试两次。逐个核对 FIFO 实例顺序与时间戳位值。保留失败记录，不能用诊断结果替代严格运行或计时。故意停顿 25 ms 的验证始终只执行一次。
- 专服 `crew3check` 增设 `RA_TAG_STUDY=1` 可输出五种输入的 `tag_trial` 行。每种输入先预热 8 轮再记 40 轮，ABBA 分组。按进程保留分层编译设置。不要上传专服原始日志、用户资料、游戏文件或名单包。

## dev12 · 324 角色、AI 与协议端

在仓库根目录用 Python 3.10+ 运行以下命令。复算无需游戏、第三方包或原始日志。

```text
python -I -B tools/bench/check_100_dev12.py
python -I -B tools/bench/vanilla324/fixed.py
python -I -B tools/bench/vanilla324/compare.py --nightly
```

双端离线校验沿用 verify-server.ps1 与 verify-client.ps1，目标运行时 .NET 8。在专服校验前设置 `RA_CHECK_ENEMY=1` 运行 crew3check 内部的 AI 差分。对 Linux 目标需另用对应的公有化引用、运行时和游戏 DLL 重新编译。不要把 Windows 上加载 Linux 程序集的结果记作 Linux 运行测试。

重跑实服实验仅用一次性、无人的本地隔离副本。探针会自动开局、刷实体并退出进程。先用 loopback 的启动钩子，配置 serversettings.xml 私有 Sandbox、关闭 UPnP、副本根目录有 `.ra-isolated-lab`。按 [dev12 记录](../docs/RA-1.0.0-dev12.md) 分组设置内容和开关。每轮新建进程、独占测试端口和新输出目录。Windows 调用示例如下。

```text
dotnet build tools/bench/vanilla324/Probe.csproj -c Release -p:GameDir=LAB -o PROBE_DIR
python -I -B tools/bench/vanilla324/windows.py LAB HOOK_DIR/loopback.dll PROBE_DIR/Probe.dll NEW_RUN --ticks 1000
python -I -B tools/bench/vanilla324/fixed.py --export NEW_RUN OUT.frames.csv
```

RA 组先将本轮唯一的 metrics CSV 复制到 NEW_RUN/counters.csv，再导出。`--ticks 3000` 为长测。`--ablation --ticks 1024` 需要已安装两条 AI 路径。`--host` 和 `--world` 额外逐步记录主机计数及三项实体计数，另表比较。逐次计时诊断需在独立副本设置 DetailedProfiling 和 ProfileCharacterUpdates。使用 `fixed.py --systems REPORT.log OUT.systems.csv` 摘取子系统数据。完整区间由下一步开头封口，分配为当前线程，GC 暂停为进程值。实体数只能约束场景规模。首次变化后的部分保留并单列。

混装回环使用已有 loopback/run.py。配置专服、LuaCs、TSM、PerformanceFix、RA、RGStress 和同版 fakeclients，定义 RA_LAB_ROOT、RA_EXPECT_BUILD、RA_STATUS=1、RA_ROUNDS=1、FAKE_ROUND_LOAD=1、FAKE_ROSTER_AUDIT 为每次独立目录。最后一个变量保存本地测试包，禁止归档原始包。默认 RA_WALK=0 保留原静止输入，单独设 1 才发送行走输入，检查服务端启用角色实测。

```text
python -I -B tools/bench/loopback/run.py TAG 16 36 "rgstress loose 650" "rgstress fire 34 tsm"
python -I -B tools/bench/vanilla324/network.py LAB_ROOT/TAG
python -I -B tools/bench/collection_scope.py --cache STEAM_602960 --cache INSTALLED
```

32 端换新 TAG 并核对槽位。仅导出通过检查的 JSON 聚合，不包含原始名单和私人路径。缓存检查以目录数字 ID 和 filelist 自报编号一致为准，区分缺失、版本冲突及声明哈希冲突。它没有对整个包重算内容校验值。

## dev7 · 热修复验证

- 在干净目录按下文重建各目标的测试工具，确保 geometrycheck 和 freeislandtest 输出目录的客户端、Farseer 和 XNA 依赖与目标版本相同。仅替换参数中的游戏目录会保留输出目录的旧 DLL。
- fakeclients 使用实际引用程序集生成协议版本。1.15.40.0 和 1.15.41.0 均读取回合时长。按目标版本重编协议端，保留原版握手版本检查。
- 在仓库根运行 `python -I release/dev_package.py dist`，核对 [dev7 记录](../docs/RA-1.0.0-dev7.md) 的包摘要。再次验证时用解压后的 ModDir。

## 主分支文档与归档

运行 `python -I -B tools/check_release_docs.py`。使用 Python 3.11 以上和标准库即可，无需安装游戏。检查范围及更新顺序见[文档工作流](../docs/DEVELOPMENT.md)。历史 dev3 的源码摘要以对应 ZIP 内的 C# 树为准，当前分支仍核查旧配置和菜单兼容性。

## dev6 · 巡回开局广播

- `python -I tools/bench/check_100_dev6.py` 核对 ZIP、源码、游戏哈希、专服样本与每位测试接收者的两轮记录。使用 `verify-server.ps1` 复测百分比换算、线程时钟和轮末释放。使用 `verify-client.ps1` 离线回放原版 `ChatMessage.ClientRead`，拦截聊天与字幕控件，检查 5 秒静音调用、玩家同文、越界值、重复包和关闭开关。
- 隔离回环使用重编的 `fakeclients`，设置 `FAKE_ROUND_LOAD=1`、`RA_EXPECT_BUILD=v11540-dev-1000-6` 和 `RA_ROUNDS=2`，执行 `tools/bench/loopback/run.py <新标签> 32 11`。每个接收者只计新消息编号。关闭测试另设专服配置 `RoundLoadBroadcast=false`，并设置测试环境变量 `RA_EXPECT_NO_NOTICE=1`。

## dev5 · 大名单、重连与跨轮内存

- 在仓库根运行 `python -I tools/bench/check_100_dev5.py`。Python 3.11 以上，仅标准库。检查两版 ZIP、逐文件清单、游戏哈希、源码签名、实测窗、历史转换、原版名单回放和独立路径命中。历史脚本始终校验对应归档和实测记录，仅在源码构建号相同时逐文件比较工作区。
- 服务端验证增加 `rejoincheck`。包括游戏方法计算清单哈希、真实发送器构造函数的读取次数与失败重试、战役目录变化、同尺寸同时间替换、访问失败、缓存和卸载。新增 `eventtest` 冷样本边界和生命周期检查。独立验证请分别使用新目录。
- Windows 客户端 DLL 验证增加 `rosterclientcheck`。环境变量 `RA_ROSTER_REPLAY` 可指向一个绝对路径，内含同一模拟接收方按顺序编号的原生独立名单。未提供时仅跑合成边界测试。无图形客户端。回放原始包只存隔离测试目录。
- `FAKE_ROSTER_AUDIT` 指向隔离目录时，协议端完整读取每条 TempClient，校验名称与会话 ID，在 Lab01 记录至多 10 个解封装后的独立名单。用不同空目录区分运行。压缩后长度在专服 `ForwardToLidgren` 入口统计，和回放包字节不是同一层。
- 在已准备好的混装回环目录设置 `RA_EXPECT_BUILD=v11540-dev-1000-5`、`RA_STATUS=1`。保留诊断与双算，`TrustNetworkWriters=false`。每组取新名称，依次设 `RA_ROUNDS=5`、`1`、`3`。只有第二组设置 `RA_REJOIN=1`。服务端最多 32 个槽位，重连组另需一个空位。`run.py` 会核对服务器人数设置和测试端名单有效性。不要对在用的服做这些操作。

```powershell
python -I tools/bench/loopback/run.py Long28 28 27 "rgstress loose 650" "rgstress fire 34 tsm"
python -I tools/bench/loopback/run.py Join28 28 135 "rgstress loose 650" "rgstress fire 34 tsm"
python -I tools/bench/loopback/run.py Final32 32 27 "rgstress loose 650" "rgstress fire 34 tsm"
```

同进程轮次由 `rounds.csv` 界定。专服启动、开局、换轮均在原始 CSV 中。多轮比较每轮取完全落在计时区间内的最后一个完整窗。禁止同时对同一实验目录运行两个专服。使用进程快照后，等分析进程完全退出才可复用该目录。

## dev4 专服兼容与采样

- `python -I tools/bench/check_100_dev4.py` 使用 Python 3.11 以上，仅依赖标准库。逐项比对当前 C# 与包内容、两版运行摘要源码指纹、带脚本的双算差异、历史和实时命中、时间轮保护、最慢网络分项与完整计时窗。数据见 [dev4](../docs/bench-data/ra-100-dev4/)。
- `tools/verify-server.ps1 -Target Windows` 为默认路径。改为 `-Target Linux` 时，传给 GameDir 的应是隔离的 Linux 目标程序集与依赖目录，仍将 LuaCsDir 指向含 Linux/Server 与 Content/Publicized/Linux 的包根目录。优先在本机 Linux 环境使用匹配的运行依赖。此次 Windows 宿主验证用了独立的 Posix64 类型转发，仅用于解析类型，不等同启动 Linux 服务器。
- 回环实验的定时组执行 `python -I tools/bench/loopback/run.py Dev4P28 28 56 "rgstress loose 650" "rgstress fire 34 tsm"`，交换单份模组后按 4、3、3、4 顺序执行。每次用新的输出名，设置 RA_LAB_ROOT、RA_EXPECT_BUILD 和 RA_STATUS=1，DOTNET_PROCESSOR_COUNT=2，RA_ROUNDS=1。重入组另开进程，设置 RA_REJOIN=1，参数改为 Dev4Release 8 135，其余相同。只在已准备好的隔离目录使用。两组均打开 DetailedDiagnostics、VerifyBatchItemPositions 和 VerifyNetworkWrites。保持 TrustNetworkWriters=false。
- LuaCs 后按顺序装入 T.S.M、Performance Fix、当前单份 RA 和 RGStress。实际测试期间用不同构建号检查加载，按 period.txt 对齐 UTC，只选起止完整落入的窗口。检查回环端测试段与正常 ServerShutdown 分界，保留所有计数，包括超包和测试夹具警告。
- 构建与部署边界见 [dev4 交付记录](../docs/RA-1.0.0-dev4.md)。以下为通用和历史步骤。

## Windows 复测

在仓库根目录使用 PowerShell 7、SDK 8 和 Python 3。本轮复算使用 Python 3.12。将 $game 指向原版安装副本，$lua 指向 LuaCs 1.0.125 包根目录。$scratch 是测试输出目录，$newLab 是尚不存在的隔离目录。工具引用本机 DLL，不随仓库分发。不要把测试配置放入实际服务器。

```powershell
./tools/verify-server.ps1 -GameDir $game -LuaCsDir $lua -Scratch $scratch
./tools/verify-client.ps1 -GameDir $game -LuaCsDir $lua -Scratch $scratch
python -I release/dev_package.py dist
```

## 1.0.0 dev3 后台验证

[实测和快照](../docs/RA-1.0.0-dev3.md) · [脱敏记录](../docs/bench-data/ra-100-dev3/)。Windows、PowerShell 7、Python 3.12、.NET 8。服务端及客户端验证脚本包含三组新增检查。客户端仅加载程序集，不打开窗口。每次执行使用独立输出目录。以下第一组命令用于归档复核。

```powershell
$b = 'docs/bench-data/ra-100-dev3'
python -I -B tools/bench/check_100_dev2.py
python -I -B tools/bench/compare_100_dev3.py
python -I -B tools/bench/dev3_profile.py
python -I -B tools/bench/dev3_pairs.py
python -I -B tools/retention3check/test_rounds.py
python -I -B tools/retention3check/rounds.py "$b/W2" "$b/W3" -o $b
python -I -B tools/bench/check_100_dev3.py
$env:RA_HISTORY_REPLAY = (Resolve-Path docs/bench-data/ra-0512).Path
$env:RA_NETWORK_REPLAY = (Resolve-Path $b).Path
./tools/verify-client.ps1 -GameDir $game -LuaCsDir $lua -Scratch $scratch
```

在未使用的新目录准备专服。每个构建用独立目录，$package 指向解压后含 filelist.xml 的目录。dev2 使用 v11540-dev-1000-2，dev3 使用 v11540-dev-1000-3。驱动仅启动无窗口进程，限制回环地址，检查构建与压测插件。服务端的 DOTNET_PROCESSOR_COUNT 设为 2，非硬件绑核。每次测试使用唯一名称。单次运行成功才导出。存档内的 Profile3、Mixed3、Long3 及 W3 是中间构建，按 snapshots.csv 辨别。

```powershell
python -I -B tools/bench/loopback/prepare.py $game $lua $newLab $package
$env:RA_LAB_ROOT = $newLab
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:RA_EXPECT_BUILD = 'v11540-dev-1000-3'
$env:RA_STATUS = '1'
$settings = "$newLab/lab/ReboundGuardSettings.txt"
'DetailedDiagnostics=true' | Set-Content $settings
$run = 'tools/bench/loopback/run.py'
$load = @('rgstress protectcrew','rgstress loose 4500','rgstress humans 12','rgstress fire 155')
python -I -B $run D3Check16 16 64 @load
python -I -B $run D3Check32 32 64 @load
$env:RA_STEP_PAIRS = '1'
$env:RA_DEV3_PAIRS = '1'
python -I -B $run Pair3Crew16 16 210 @load
python -I -B $run Pair3Crew32 32 210 @load
Remove-Item Env:RA_STEP_PAIRS,Env:RA_DEV3_PAIRS
python -I -B tools/bench/loopback/export.py $newLab $scratch Pair3Crew16 Pair3Crew32
```

- 相同负载不开双算。两个 Pair3 场景从 steady.txt 取前 64 秒。随后同局 ABBA 每段 12 步，每周期 48 步，共 48 周期，仅切换 IndexEntityIds、IndexPathFrontier、IndexItemAttributes。激活检查及触发记录在 activation.txt 和 paths.txt。每步耗时仅含模拟，分配量只计当前线程。
- 另一个进程中的集中生成使用 32 端、rgstress loose 8000。检查最重单步的 ItemLifecycle 和构造数量。细分探针用于独立场次。Profile3Map 开 DetailedProfiling、ProfileNetworkUpdates、ProfileItemLifecycle。Profile3Items 另开 ProfileCharacterUpdates、TraceItems、CaptureProfiler，RA_CAPTURE_SECONDS 为 15。
- 每项特殊负载各用干净会话，避免残留开关。RA_LONG_HISTORY=1、RA_PAIR=1、RA_VISIT_DROP=3、RA_VISIT_SECONDS=72，传入 Long3Pair 3 320、rgstress historytarget 64950 和 rgstress fire 190。重连使用 RA_REJOIN=1，传入 Verify3Reconnect 4 125、rgstress loose 500、rgstress fire 28。
- 双算打开 VerifyNetworkWrites 和 VerifyBatchItemPositions。混装测试将本机订阅的 T.S.M 与 Performance Fix 复制到隔离目录的 LocalMods 下，按两种顺序在隔离配置启用，8 端、32 秒、rgstress loose 650 和 rgstress fire 34 tsm。勿把这些包写入发行目录。
- 连续换轮用 RA_ROUNDS=18、2 端、22 秒、rgstress loose 300。不同隔离目录使用不同的 RA_LAB_PORT 及相邻查询端口。tools/retention3check/archive.py 先后接收一次运行目录和独立归档目录。对照方法见[跨轮观测](../docs/dev3-retention.md)。

## 1.0.0 dev2 复核

用 `python -I tools/bench/check_100_dev2.py` 离线核验[本次归档](../docs/bench-data/ra-100-dev2/)。[报告](../docs/RA-1.0.0-dev2.md)区分开发中间版、最终代码与 dev1 对照。校验解压包时给上方两条 verify 命令加 `-ModDir $package`。保留 RA_HISTORY_REPLAY 指向 docs/bench-data/ra-0512，RA_NETWORK_REPLAY 指向 docs/bench-data/ra-0513。校验完成后可以改用 dev2 的历史记录目录再跑客户端校验。

dev2check 已加入两端脚本。客户端只在内存加载 DLL，测试替身在 DrawBatch 排序后返回，不创建图形设备。需要计时可在单独的 PowerShell 会话设置 RA_DEV2_TIMING=1、DOTNET_TieredCompilation=0，在各自校验输出目录中执行以下命令，切换角色时同步切换目录。关闭其他压测。每端三次，保留 bench 开头的中位数行，详见 timings.csv。常规专服测试沿用运行时默认分层编译。

```powershell
$env:DOTNET_TieredCompilation = '0'
$env:RA_DEV2_TIMING = '1'
$role = 'Client'  # 或 Server
$assembly = (Resolve-Path "ReboundGuardCheck_$($role.ToUpper()).dll").Path
1..3 | ForEach-Object {
    dotnet out/dev2check/dev2check.dll $assembly $game "$lua/Windows/$role"
    if ($LASTEXITCODE) { throw 'dev2check failed' }
}
Remove-Item Env:RA_DEV2_TIMING,Env:DOTNET_TieredCompilation
```

回到仓库根目录。每次专服压测使用独立的本地回环环境，确保 MaxPlayers 至少 32。使用随仓库提供的 RGStress 和启动钩子，不能放到玩家服务器。先清除其他 RA_* 压测变量。保护船员的命令必须先于 humans，避免训练目标因持续射击死亡。

```powershell
python -I tools/bench/loopback/prepare.py $game $lua $newLab $package
$env:RA_LAB_ROOT = $newLab
$driver = 'tools/bench/loopback/run.py'
$cfg = "$newLab/lab/ReboundGuardSettings.txt"
$profile = 'DetailedDiagnostics=true','DetailedProfiling=true','ProfileItemLifecycle=true'
$env:RA_STEP_PAIRS = '1'
$env:RA_DEV2_PAIRS = '1'
try {
    $profile | Set-Content $cfg
    python -I $driver Dense32 32 120 'rgstress loose 8000'
    'DetailedDiagnostics=true' | Set-Content $cfg
    foreach ($n in 16,32) {
        python -I $driver "Crew$n" $n 120 'rgstress protectcrew' 'rgstress loose 4500' 'rgstress humans 12' 'rgstress fire 155'
    }
} finally { Remove-Item Env:RA_STEP_PAIRS,Env:RA_DEV2_PAIRS }
$profile | Set-Content $cfg
python -I $driver RepeatDense32 32 36 'rgstress loose 8000'
'DetailedDiagnostics=true' | Set-Content $cfg
$env:RA_LONG_HISTORY = '1'
$env:RA_VISIT_DROP = '3'
$env:RA_VISIT_SECONDS = '72'
$env:RA_PAIR = '1'
try {
    python -I $driver LongDev2 3 320 'rgstress historytarget 64950' 'rgstress fire 190'
} finally { Remove-Item Env:RA_LONG_HISTORY,Env:RA_VISIT_DROP,Env:RA_VISIT_SECONDS,Env:RA_PAIR }
python -I tools/bench/loopback/export.py $newLab "$newLab/share" Dense32 Crew16 Crew32 RepeatDense32 LongDev2
```

两轮生成对照以 dev2、dev1、dev1、dev2 的相对顺序运行，中间另有其他测试。dev1 使用独立目录、相同 $profile、相同驱动和 RepeatDense32 的命令，标签分别改成 OldDense32、RepeatOld32。只有 Dense32 在生成后另做开关配对。混合模组测试在隔离副本中将本地 T.S.M MISSIONS 1.1.341 加载在 RA 前，保留 DetailedDiagnostics=true，执行 `python -I $driver TsmDev2 3 30 'rgstress loose 350' 'rgstress fire 18 tsm'`，再单独导出 TsmDev2。不要在真实游戏配置上操作。完整原始日志留在隔离目录。

## 1.0.0 dev1 离线验证

两端校验脚本读取游戏 DLL，客户端校验不会启动游戏或创建图形设备。先按本文的 0.5.13 和 0.5.12 小节设置 RA_NETWORK_REPLAY 和 RA_HISTORY_REPLAY。新检查随对应源码存在时执行。

- geometrycheck 比对原版与新路径提交的顶点、UV、颜色、深度、翻转和排序。lightcheck 核对光线段、阴影顶点、Harmony 生效位置与其他补丁介入后的回退。
- freeislandtest 在两端逐位比对刚体状态。campaigncheck 在服务器程序集上检查物品标签变化、船员列表独立性和供电回调重入。
- 可在校验生成的临时目录中用 dotnet 运行 out 下同名工具 DLL，依次传入 ReboundGuardCheck_CLIENT.dll 或 ReboundGuardCheck_SERVER.dll 的完整路径、游戏目录、LuaCs 的 Windows/Client 或 Windows/Server 目录。计时关闭 .NET 分层编译。geometrycheck 在最后附加 bench 参数，freeislandtest 附加 --bench。lightcheck 设置 RA_LIGHT_MICRO=1，campaigncheck 设置 RA_CAMPAIGN_TIMING=1。普通校验运行前清除计时变量。

复算本次归档用 python -I tools/bench/check_100.py。服务器始终使用下文 prepare.py 建立的隔离回环环境，开启 DetailedDiagnostics=true。每轮用独立目录名，16 与 32 人分别运行。比较包由相同版本的 LuaCs 加载。

```powershell
$n = 16
$driver = 'tools/bench/loopback/run.py'
python -I $driver "OneDevR$n" $n 65 'rgstress loose 4500' 'rgstress fire 155'
$env:RA_CAMPAIGN_AB = if ($n -eq 16) { 'ABBA' } else { 'BAAB' }
try {
    python -I $driver "OneAB$n" $n 134 'rgstress loose 4500' 'rgstress fire 155'
} finally { Remove-Item Env:RA_CAMPAIGN_AB }
$env:RA_STEP_PAIRS = '1'
try {
    python -I $driver "OnePair$n" $n 110 'rgstress loose 4500' 'rgstress fire 155'
} finally { Remove-Item Env:RA_STEP_PAIRS }
```

A 关闭四项共享优化，B 开启。长段对照走 rg set 命令并保存相位时间。短段 StepPairs 只在专用测试进程中开启，原生模拟持续推进，每 12 次更新记录一组，计时不含切换开关和写日志的操作。压测脚本、工具、程序集和私有日志均不进分发包。使用 loopback/export.py 导出前检查数据来自合成环境，输出目录应为空。

## 0.5.15 到期调度与事件流

仓库根目录运行 `python -I tools/bench/check_0515.py`。运行 `python -I tools/bench/atlas.py` 可重建 [跨版本离线档案](../docs/benchmark-archive/)。本轮双端校验在解压后的包根目录使用 `-ModDir $package`，客户端校验还设置下文的 RA_HISTORY_REPLAY 与 RA_NETWORK_REPLAY。

在进行服务器端验证前设置 `$env:RA_WIRE_BENCH='1'` 会在 eventtest.log 末尾追加 wire 开头的逐次数据，跑完后可用 `Remove-Item Env:RA_WIRE_BENCH` 还原。只在其他专服停机时单独测量。表头和每行去掉 wire, 后即为 dev5/wire.csv。仅用于移除列表的序列化器开销测量。

在新的隔离目录按下方命令准备 0.5.15 dev5，使用同一台主机，每次只跑一局。确认没有遗留的 RA_* 测试变量。旧版 0.5.14 dev2 在另一个隔离目录按相同参数独立计时，标签用 Old15Mix16、Old15Mix32、Old15Loose32、Old15Fire32。最后倒序重跑旧包两局混合，标签用 Repeat15Mix32、Repeat15Mix16。计时只启用 DetailedDiagnostics。开启双算时只做正确性核对。

```powershell
python -I tools/bench/loopback/prepare.py "$game" "$lua" "$newLab" "$package"
$env:RA_LAB_ROOT = $newLab
$cfg = "$newLab/lab/ReboundGuardSettings.txt"
@('DetailedDiagnostics=true','VerifyNetworkWrites=true','VerifyBatchItemPositions=true') | Set-Content $cfg
python -I tools/bench/loopback/run.py Verify15E 32 42 "rgstress loose 4500" "rgstress fire 155"
'DetailedDiagnostics=true' | Set-Content $cfg
python -I tools/bench/loopback/run.py Final15Mix32 32 90 "rgstress loose 4500" "rgstress fire 155" "rgstress wheelpairs 600"
python -I tools/bench/loopback/run.py Final15Mix16 16 90 "rgstress loose 4500" "rgstress fire 155" "rgstress wheelpairs 600"
python -I tools/bench/loopback/run.py Dev15Mix16 16 77 "rgstress loose 4500" "rgstress fire 155"
python -I tools/bench/loopback/run.py Dev15Mix32 32 77 "rgstress loose 4500" "rgstress fire 155"
python -I tools/bench/loopback/run.py Switch15Fire32 32 83 "rgstress fire 220" "rgstress wheelpairs 600"
python -I tools/bench/loopback/run.py New15Loose32 32 75 "rgstress loose 8000"
python -I tools/bench/loopback/run.py New15Fire32 32 67 "rgstress fire 220"
python -I tools/bench/loopback/export.py "$newLab" "$scratch/export" Verify15E Final15Mix32 Final15Mix16 Dev15Mix16 Dev15Mix32 Switch15Fire32 New15Loose32 New15Fire32
```

先检查导出目录里的构建标识、场景、客户端进度和警告，再把经检查的合成数据归档。不要覆盖此前对照。压力生成与回环限制方法同下。旧版同局 networkpairs 与本轮 wheelpairs 控制的开关不同。

## 0.5.14 多人重载

在仓库根目录执行 `python -I tools/bench/check_0514.py` 复算[本轮记录](../docs/bench-data/ra-0514/)。重放历史数据仍按下节指定两个环境变量。双端验证可用 `-ModDir $package` 指向解压后直接包含 filelist.xml 的目录。

在全新 PowerShell 会话确认没有遗留的 RA_* 测试变量。在独立空目录准备专服，每次只运行一个，确认回环限制生效。对照使用 0.5.13 dev3 原包，实验组使用 0.5.14 dev2 原包。以下为后者的命令。对照组另建隔离目录，用对应包根目录替换 $package，仅执行混合负载的两条计时命令，标签改为 RefMix16、RefMix32。独立开局顺序及计时方法见报告。

```powershell
python -I tools/bench/loopback/prepare.py "$game" "$lua" "$newLab" "$package"
$env:RA_LAB_ROOT = $newLab
$cfg = "$newLab/lab/ReboundGuardSettings.txt"
@('DetailedDiagnostics=true','VerifyNetworkWrites=true','VerifyBatchItemPositions=true') | Set-Content $cfg
python -I tools/bench/loopback/run.py Check14b 32 44 "rgstress loose 4500" "rgstress fire 155"
'DetailedDiagnostics=true' | Set-Content $cfg
python -I tools/bench/loopback/run.py DevMix16 16 77 "rgstress loose 4500" "rgstress fire 155"
python -I tools/bench/loopback/run.py DevMix32 32 77 "rgstress loose 4500" "rgstress fire 155"
python -I tools/bench/loopback/run.py Toggle32 32 94 "rgstress loose 4500" "rgstress fire 155" "rgstress networkpairs 600"
python -I tools/bench/loopback/run.py Toggle16 16 94 "rgstress loose 4500" "rgstress fire 155" "rgstress networkpairs 600"
python -I tools/bench/loopback/run.py Burst32 32 82 "rgstress fire 220" "rgstress networkpairs 600"
python -I tools/bench/loopback/export.py "$newLab" "$scratch/export" Check14b DevMix16 DevMix32 Toggle32 Toggle16 Burst32
python -I tools/bench/network_report.py "$scratch/report.html"
```

所有计时组启动时开启 DetailedDiagnostics，关闭双算、全量探针和逐项计时。计时开始前脚本会等待各条负载命令 3 秒。结束时先核对机器人状态，再发 end、exit。period.txt 保存起止 UTC、人数和关服前日志行数。归档脚本保留关服后样本及原生包大小警告。不要把实验配置、机器人、测试插件或 DLL 放进分发包。

## 0.5.13 专服网络

仓库根目录执行 `python -I tools/bench/check_0513.py` 可复核 [本轮数据](../docs/bench-data/ra-0513/)。服务端验证增加合成载荷与真实序列化器的字节、对象、回调对照，另有位置队列和时间戳差分。客户端同时指定两个目录可回放两轮接收记录。本轮存档有 7 份已回放结果。下方命令会再包括随后归档的 LongNewEdge，总计 8 份。

```powershell
$env:RA_HISTORY_REPLAY = (Resolve-Path docs/bench-data/ra-0512).Path
$env:RA_NETWORK_REPLAY = (Resolve-Path docs/bench-data/ra-0513).Path
./tools/verify-client.ps1 -GameDir $game -LuaCsDir $lua -Scratch $scratch
```

### 重现 dev3 的 8 端测试

使用新 PowerShell 会话和独立目录，确认没有遗留的 `RA_*` 试验变量。每次仅启动一个回环专服，检查控制台的 `loopback only`。位置对照使用默认批处理，关闭双算和旧实验。下列命令直接使用当前模组源码。若要从解压包测试，将含 filelist.xml 的模组根目录作为 prepare.py 的第四个参数。

```powershell
python -I tools/bench/loopback/prepare.py "$game" "$lua" "$newLab"
$env:RA_LAB_ROOT = $newLab
'DetailedDiagnostics=true' | Set-Content "$newLab/lab/ReboundGuardSettings.txt"
python -I tools/bench/loopback/run.py PairFire 8 60 "rgstress fire 155" "rgstress batchpairs 640"
python -I tools/bench/loopback/run.py PosNewA 8 68 "rgstress loose 4500"
python -I tools/bench/loopback/export.py "$newLab" "$newLab/share" PairFire PosNewA
python -I tools/bench/position_pairs.py "$newLab/share/PairFire-pairs.csv"
```

PosBaseA 使用 0.5.12 RC1 的独立副本，改用同样的 `rgstress loose 4500` 输入和不同的场景名。归档复算脚本核对既有记录的构建与窗口数量。新测数据保存在独立目录，以便和存档比较。

### 待补的专服测试

沿用上一节的隔离目录。以下两项未取得 dev3 完整计时。16 端需要 MaxPlayers 至少为 16。长历史命令主动丢弃第 3 段。若单独运行，可分别执行对应的导出命令。

```powershell
python -I tools/bench/loopback/run.py Pair16 16 65 "rgstress loose 4500" "rgstress batchpairs 640"
$env:RA_LONG_HISTORY = "1"
$env:RA_VISIT_DROP = "3"
$env:RA_VISIT_SECONDS = "72"
python -I tools/bench/loopback/run.py LongFinalEdge 3 320 "rgstress historytarget 64950" "rgstress fire 190"
$env:RA_LONG_HISTORY = "0"
python -I tools/bench/loopback/export.py "$newLab" "$newLab/share" Pair16 LongFinalEdge
python -I tools/bench/position_pairs.py "$newLab/share/Pair16-pairs.csv"
```

本轮边界数据来自 LongNewEdge 开发中间版 dev2。基线 LongBaseEdge 以同一命令改用 0.5.12 RC1 和独立目录。36,500 档使用 `rgstress historytarget 36500` 与 `RA_VISIT_SECONDS=44`。两版都仅设 `DetailedDiagnostics=true`。


可用 -ModDir 指定其他模组根目录，-DotNet 指定 SDK 入口。源码改动后先审查差异再用 --refresh 刷新清单。压缩包内源代码统一 LF，preview.jpg 保留二进制。LuaCs 按端编译，compilecheck 的 DLL 只供回归工具使用。

## 专服回环复测

```powershell
python -I tools/bench/loopback/prepare.py $game $lua $newLab
$env:RA_LAB_ROOT = $newLab
$settings = Join-Path $newLab 'lab/ReboundGuardSettings.txt'
@('profile=optimized','DetailedDiagnostics=true','LabPositionEarlyOut=true') | Set-Content $settings
python -I tools/bench/loopback/run.py Pair1 8 105 "rgstress loose 4500" "rgstress positionpairs 960"
python -I tools/bench/loopback/run.py Pair2 8 105 "rgstress loose 600" "rgstress positionpairs 960"
python -I tools/bench/loopback/export.py $newLab "$newLab/share" Pair1 Pair2
python -I tools/bench/position_pairs.py "$newLab/share/Pair1-pairs.csv" "$newLab/share/Pair2-pairs.csv"
```

使用私有副本和测试进程钩子，Lidgren 绑定 127.0.0.1，端口 42751、42752。检查控制台的 loopback only。场景输出目录必须为未使用的名字。每次仅启动一个测试服。早期按窗方案将持续时间改为 120，最后一条命令分别为 rgstress positionab VVABBABAAB 与 rgstress positionab VVBAABABBA，导出为 Pos1 和 Pos2 后用 python -I tools/bench/position_summary.py "$newLab/share" 复算。切勿把两种切换模式放入同一局。

```powershell
@('profile=optimized','DetailedDiagnostics=true','LabPendingPrefix=true','VerifyEntityEventIndex=true','VerifyPendingEventIndex=true') | Set-Content $settings
$env:RA_REJOIN='1'
python -I tools/bench/loopback/run.py Join1 3 110 "rgstress bigserver 5 2150" "rgstress fire 24"
Remove-Item Env:RA_REJOIN

@('profile=optimized','DetailedDiagnostics=true','LabPendingPrefix=true') | Set-Content $settings
$env:RA_CROSS_HALF='1'
python -I tools/bench/loopback/run.py Half1 3 220 "rgstress historytarget 31500" "rgstress fire 155"
Add-Content $settings 'LabHistoryCursor=false'
python -I tools/bench/loopback/run.py HalfNoCursor 3 220 "rgstress historytarget 31500" "rgstress fire 155"
Remove-Item Env:RA_CROSS_HALF
python -I tools/bench/loopback/export.py $newLab "$newLab/share" Half1 HalfNoCursor
python -I tools/bench/history_check.py "$newLab/share"
```

最后一组为故障对照。若观察者未进入实时状态，驱动按失败返回，保留日志。检查 visit0.txt 的 frozen、history、live 以及专服风险记录中的 ack、selected 和 water。模拟暂停仅影响该进程的历史确认回报，使用收到的真实连续 ID。不可将超时、拒绝或在大厅计为成功加入。export.py 的过滤只供本机合成测试，公开前仍需检查。

## 位置同步未命中实验

```powershell
@('profile=optimized','DetailedDiagnostics=true','LabPositionEarlyOut=true') | Set-Content $settings
python -I tools/bench/loopback/run.py Probe1 8 66 "rgstress fire 155" "rgstress positionprobe"
Add-Content $settings 'LabPositionUnrecorded=true'
python -I tools/bench/loopback/run.py Missing1 8 98 "rgstress fire 155" "rgstress missingpairs 960"
python -I tools/bench/loopback/run.py Missing2 8 98 "rgstress fire 155" "rgstress missingpairs 960"
Add-Content $settings 'VerifyPositionIntervalShortcut=true'
python -I tools/bench/loopback/run.py Verify4 8 34 "rgstress fire 155"
python -I tools/bench/loopback/export.py $newLab "$newLab/share" Probe1 Missing1 Missing2 Verify4
python -I tools/bench/position_pairs.py "$newLab/share/Missing1-pairs.csv" "$newLab/share/Missing2-pairs.csv"
python -I tools/bench/check_0512.py
python -I tools/bench/session_view.py "$newLab/share/RA-LongSession-Report.html"
```

Probe1 使用测试补丁观察实际调用，增加一次字典查询，禁止拿来比较耗时。Probe1 的 early、zero、missing、future、elapsed、invalid 互斥，zero_missing 是 zero 子集。infinite_result、no_body 和 inventory 是未提前跳过时的交叉统计。Missing1 按相邻网络更新切换附加分支，Verify4 使用原始比较谓词校验。最后一个命令只渲染仓库中脱敏的 17 轮历史数据。

# 适配检查工具

游戏大版本更新后，用这几样工具确认 Rebound Guard（或其它 LuaCs C# 模组）在新版上的状态，不用启动游戏。

| 工具 | 作用 |
| --- | --- |
| `ilhash.py` | 计算 .NET 方法 IL 的 SHA256。结果与 `MethodBody.GetILAsByteArray()` 相同，已用模组内置的 Farseer 哈希核对过。 |
| `compilecheck/` | 复刻 LuaCs 插件版的脚本编译流程：同样的全局 using、`IgnoresAccessChecksTo`、`MetadataImportOptions.All` 和 `IgnoreAccessibility` 绑定标志，报告模组在新版上的编译错误。 |
| `indextest/` | 附近物品索引的随机化对拍测试：用未初始化的真实游戏对象，反复做中间删除、尾部追加、改标签，把索引的候选列表和暴力扫描逐项比对。用法和 smoketest 相同，可以用环境变量 `SEED` 换随机种子 |
| `smoketest/` | 把编译出的服务端程序集和真实的游戏 DLL 加载到同一个进程，执行各功能的指纹校验和 transpiler 的 IL 形状校验，再用游戏自带的 HarmonyX 真实执行补丁，并演示碰撞体双重更新的影响。 |

## 准备引用（不进仓库，放在 `.ref/`）

```bash
steamcmd +force_install_dir "$PWD/.ref/server-linux" +login anonymous +app_update 1026340 +quit
```

```bash
steamcmd +@sSteamCmdForcePlatformType windows +force_install_dir "$PWD/.ref/server-win" +login anonymous +app_update 1026340 +quit
```

```bash
steamcmd +login anonymous +workshop_download_item 602960 2559634234 +quit
```

最后一条下载的是 LuaCsForBarotrauma。把它的目录链接或复制成 `.ref/LuaCs`，里面的 `Content/Publicized/<平台>/` 就是编译要用的 publicize 版游戏程序集。

客户端程序（app 602960）必须用正版账号才能下载，所以这里只能完整验证服务端。客户端编译时会多出一批“缺少 MonoGame 引用”的报错，那是环境缺件，可以忽略。

## 用法

```bash
python3 -I tools/ilhash.py .ref/server-win/DedicatedServer.dll Barotrauma.StatusEffect::AddNearbyTargets
```

```bash
dotnet build tools/compilecheck -c Release -o .ref/bin/compilecheck -p:LuaCsDir="$PWD/.ref/LuaCs/Windows/Server"
```

下面这条的引用目录顺序有讲究：publicize 版游戏 DLL 放第一个，LuaCs 插件目录第二个，游戏安装目录最后。

```bash
dotnet .ref/bin/compilecheck/compilecheck.dll SERVER ReboundGuard/CSharp .ref/pub_server .ref/LuaCs/Windows/Server .ref/server-win
```

```bash
dotnet build tools/smoketest -c Release -o .ref/bin/smoketest
```

```bash
dotnet .ref/bin/smoketest/smoketest.dll "$TMPDIR/ReboundGuardCheck_SERVER.dll" .ref/server-linux .ref/LuaCs/Linux/Server
```

`.ref/pub_server` 里只放 `DedicatedServer.dll` 和 `BarotraumaCore.dll`，都从 LuaCs 的 `Content/Publicized/Windows/` 复制过来。

## 压力测试（tools/bench）

| 文件 | 用途 |
| --- | --- |
| `stress.sh` | 真服压力 A/B 驱动：`stress.sh OUT "baseline optimized optimized baseline" creatures 120`。场景有 creatures / humans / afflictions / projectiles / mixed。默认 `GCPROFILE=desktop`，即 `DOTNET_GCgen0size=16MB`，模拟家用 CPU；`GCPROFILE=cloud` 用本机默认。第 5 个参数 TRACE：1 = EventPipe，2 = perf（无安全点偏差），3 = GC 时间线。一次只能运行一个驱动（有锁）。不要在运行中修改脚本，可以复制一份再运行。 |
| `mp.sh` | 多人联机 A/B 驱动：`FAKE=<fakeclients 编译目录> mp.sh OUT "baseline optimized" 32 90 [TRACE] [刷怪命令]`。N 个假客户端加入服务器、开局、走动，再测量（含网络收发耗时 `avg_net_ms`）。测试服需要设置 `RequireAuthentication="False"`、`MaxPlayers >= N` |
| `bigserver.sh` | **大服压测标准场景**：70 只生物（船内 50、船外 20）、约 7,000 件物品、约 10,000 个刚体，加上假玩家；所有角色无敌，保证测量期间人数和怪物数不变。`FAKE=<fakeclients 编译目录> bigserver.sh OUT "baseline optimized optimized baseline" 8 60` |
| `../fakeclients/` | 协议级假客户端：`dotnet build tools/fakeclients -c Release -o OUT`，然后 `dotnet OUT/fakeclients.dll 127.0.0.1 27015 N 秒数`。复用 LuaCs 公开化服务器程序集里的协议结构；握手、大厅、开局确认和实体事件确认都与原版客户端相同，不解析事件内容。环境变量 `FAKE_ACK_LAG_MS`（确认号滞后多少毫秒，模拟高延迟、丢包）、`FAKE_STUCK_CLIENTS`（前 N 个客户端一直不确认事件，模拟卡住或不同步的玩家） |
| `rgstress/` | 只用于测试的服务端模组：`rgstress monsters/outside/humans/securityteam/spitters N`、`afflictions K`、`fire R`（每秒 R 发原版射弹）、`near on/off`（模拟附近有玩家，避免 AI 休眠）、`species 名字 N`（指定种类刷怪）、`loose N`（在潜艇各舱随机刷 N 件散落物品，用来测大量刚体）、`bigserver [生物数] [物品总数]`（大服标准场景）、`players`（列出玩家角色位置）、`propevents`（统计属性事件，诊断用）、`gcpace MB`、`report` |
| `stress_summary.py` | 汇总为 JSON：只取刷完场景之后的窗口，先算每轮平均，再算各轮平均，并给出各轮的最小值和最大值 |
| `stress_table.py` | 报告里的 A/B 表格 |
| `cover_en.py` | 工坊封面（英文），数据全部取自 `docs/bench-data/stress-0.4.4`：长局逐窗口曲线和汇总数字 |
| `compose_screenshots.py` | 把两张游戏内 F7 状态窗口的真实截图拼成封面（只排版，不绘制数据） |
| `perfsummary.sh` | perf 采样的自身时间和包含子函数的时间 |
| `../traceanalyze` | EventPipe 分析：调用者和被调用者（第 4 个参数），GC 暂停时间线 |

## 战役加载测试（tools/bench）

| 文件 | 用途 |
| --- | --- |
| `campaign_load.sh` | `campaign_load.sh OUT optimized 8000 2 [TRACE=2]`：新战役开局，往船上刷 N 件物品，循环“离开前哨 → 对接 → 站点”K 次；`RELOAD=1` 时再加“结算出巡回 + 加载进巡回”。`MONSTERS`/`HUMANS`/`AFF` 指定每段加载前刷出的实体和病症，`EXTRA_SETTINGS` 追加设置（例如验证模式） |
| `rgstress/` 的 `LoadProbe` | 加载阶段计时（`[RGTime]`，带单调时钟时间，可以和 perf 对齐），命令有 `rgstress items/cycle/mark/forceplayers` |
| `load_summary.py` | 按加载段汇总：总耗时、各阶段、高频调用累计、未计时部分 |
| `perfcallers.py` | `perf script` 导出里某个函数的直接调用者和被调用者 |


## 0.5.12 RC1 长历史与旧服逐窗复盘

在源码或数据包根目录可独立复算，不需要游戏文件。round_spikes.py 单独依赖用户提供的原始私有压缩包。

```powershell
python -I tools/bench/long_history_check.py
python -I tools/bench/rc_report.py report.html
python -I tools/bench/round_spikes.py $privateZip $newNumericDir
```

复验四路已保存的记录时，先设置 `$env:RA_HISTORY_REPLAY=(Resolve-Path docs/bench-data/ra-0512).Path`，再运行上方 verify-client.ps1。结束后 `Remove-Item Env:RA_HISTORY_REPLAY`。这部分仅回放分段次序和编号。

独立专服复验沿用本文开头的 $game、$lua 和全新 $newLab。$package 指向解压后包含 filelist.xml 的目录。用新的 PowerShell 会话，确保没有遗留 RA_PAIR、RA_CROSS_HALF、RA_REJOIN 等环境变量。负载生成使用测试工具，禁止在玩家服务器执行。

```powershell
python -I tools/bench/loopback/prepare.py $game $lua $newLab $package
$env:RA_LAB_ROOT=$newLab
$settings=Join-Path $newLab 'lab/ReboundGuardSettings.txt'
'DetailedDiagnostics=true' | Set-Content $settings
$env:RA_LONG_HISTORY='1'
$env:RA_VISIT_DROP='3'
$env:RA_VISIT_SECONDS='54'
python -I tools/bench/loopback/run.py LongRC 3 240 "rgstress historytarget 36500" "rgstress fire 190"
python -I tools/bench/loopback/export.py $newLab "$newLab/share" LongRC
Remove-Item Env:RA_LONG_HISTORY,Env:RA_VISIT_DROP,Env:RA_VISIT_SECONDS
```

历史测试在命中目标后降为每秒 6 发，实际冻结量略高于目标。RA_VISIT_DROP 为首个观察者故意忽略的历史段序号，0 表示不丢弃。RA_PAIR=1 在首个观察者开始收历史后再加入一名不丢段的观察者。末次实时 ACK 会受采样时间影响，须比较连续性和切换阶段。LongBase2 与 LongRC 归档中恰有末次 ServerShutdown，离线检查器对两者验证原始关闭记录。新运行未必遇到相同的关服采样时刻，勿用新测试结果覆盖历史证据。

| 归档 | 服务端 | 目标条数 | 观察秒数 | 忽略段号 | 并发 |
| --- | --- | ---: | ---: | ---: | ---: |
| LongBase2 | dev4 | 35,000 | 40 秒末采样，预期驱动判停滞 | 0 | 1 |
| Long35 | dev5 早期 | 35,000 | 54 | 0 | 1 |
| Long58Drop | dev5 早期 | 58,000 | 84 | 3 | 1 |
| LongPair | dev5 | 62,500 | 82 | 4 | 2 |
| LongEdge | dev5 | 64,950 | 73 | 3 | 1 |
| LongRC | RC1 | 36,500 | 54 | 3 | 1 |

开发版场景额外使用 LabPendingPrefix=true。dev5 还需 LabLongHistory=true。LongEdge 另开 DetailedProfiling 和 ProfileItemLifecycle。重跑 Churn1 时清除上述 RA_LONG_HISTORY 等运行变量，启用这两项诊断，执行 `python -I tools/bench/loopback/run.py Churn1 4 46 "rgstress loose 1200" "rgstress fire 90"`。完整解释见 [长历史验收](../docs/long-history-0512.md)。
