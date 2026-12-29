# RA dev20 · Linux 专服三方对照与 LuaCs 读锁实验

`v11541-dev-1000-20` · [实验包](../release/1.15.41/RuntimeAccelerator-1.0.0-dev20.zip) · 工坊编号 3848036735

SHA-256 `cf82dde079f636c168d3685101b5a937dbcd7a5426b2774392e7b42e35e5dcc0`

## 可复现实验

本轮以 RC1 f8c2680 为研发基线，PEP master 2d3e9ea3d6d8e0fc800c01ac8b0a5e692835095a 使用对应 Release Linux 专服归档（SHA256 edf19c9d477329efde9bd845e3478ada63b34bed1eae150518d174ee021a0115），Dev efac4e6eb4c2389eb5bb6d13bf523801076ceb5b 按 LinuxServer.csproj 的 Unstable x64 配置构建。Nightly 7777f82 与 Dev 相差 21 文件。未移植 PEP 代码。

Linux x64 两核配额，真实专服零连接，独立网络命名空间和临时目录。各组使用 1.15.41.0 服务端、同一份 1.15.38.1 内容，Berilia、epaudit34、8 名初始船员。测量期间每步须有 324 个存活且启用的角色、5680 件物品、15615 个物理体和 16015 个世界刚体。内容版本不齐、短窗口和独立世界模拟差异限制结论。物体计数一致仍可能有不同的碰撞及 AI 工作量。

用现有 vanilla324/Probe.csproj 编译探针，在私有副本创建 .ra-isolated-lab，设置 DOTNET_STARTUP_HOOKS 指向 Probe.dll，RA_FIXED_TICKS=160、RA_WARMUP_TICKS=32、RA_LINUX_CPU=1、RA_WORLD_COUNTS=1、EP_AUDIT_DURATION=120。输出 EP_AUDIT_CSV 指向每次独立目录的 ticks.csv，标准输出存 log.txt。导出命令为 python3 -IB tools/bench/vanilla324/fixed.py --linux-private --expect 标识 --export 目录 文件名.frames.csv，标识分别为 pep-2d3e9ea、pep-efac4e6e 和 v11541-rc-1000-1。用 python3 -IB tools/bench/vanilla324/pep41.py 复算。

第一轮 m2、d2、r3 仅作试跑，d2 与依赖编译重叠。正式短窗顺序 d4、r4、m4、m5、r5、d5。每次新进程，比较每组两次的中位数。时间以实测步间隔计，分配为主线程每步字节数，CPU 为主线程每步毫秒。目标为吞吐增幅及各项成本降幅分别至少 20%。零连接压测仅覆盖一个场景。

## 环境失效记录

- m0 因系统盘满无法创建 Lidgren 全局互斥锁。m1 独立临时目录解决该问题，但仅有回环设备时网卡初始化失败。后续在隔离网络中建立私有虚拟网卡。Steam 注册不可用，未测公网、房主和 P2P。
- r2 中 LuaCs 1.0.124 的 Character_Create_Post 找不到补丁目标。专服仍能完成采集，工具按加载标志拒绝该样本。随后从 Luatrauma/LuaCsForBarotraumaPlugin b424de54756463686f0c87863cf16b6061019575 及固定 MoonSharp 子模块构建 Linux 插件，引用 1.15.41。实际加载日志确认 RA 与 LuaCs C# 运行。该构建与工坊 1.0.125 的二进制对应关系尚待核实。
- RC1 在上述插件上回退 Lua 事件、桥接和引用枚举优化。事件首个不匹配方法为 Connection_SendSignal_Post。使用现有 semfp 比较插件和 1.0.124 的读写锁获取、释放、两个异步状态机 MoveNext、令牌构造和释放，八项语义指纹逐项一致。更大范围离线枚举遇到 Microsoft.Toolkit.Diagnostics 解析失败，未放行事件或桥接。

## 文件清单及影响

本轮无文件或功能删除。运行时文件均在 ReboundGuard/CSharp/Shared 下。

|位置及操作|前后行为、风险和验证|
|---|---|
|改 LuaEventFastPath.cs 120、153–158、181–211、402、410|原来一个事件方法不匹配即整体回退。启用实验后允许单独审核读锁，每个角色分别匹配 8 个指纹并检查外部补丁。仅安装既有读取前缀，继续沿用取消和竞争时原生等待。事件仍由 LuaCs 执行。记录 reader_only，卸载重置。对未知指纹和冲突保持回退。|
|改 Settings.cs 84–85、SettingsOverrides.cs 37、StatusReport.cs 225–226|安装前读取 LabLuaReaderFallback，默认关。状态区分仅优化读锁与完整事件通道。需重启，OptimizeLuaEvents 仍为总开关。|
|改 Plugin.cs 22、ReboundGuard/PUBLIC-PACKAGE.json 7–9、373、425、461、465、469、517、ReboundGuard/README.zh-CN.md 1–5|RC1 后另设 dev20 实验构建，ModVersion 仍为 1.0.0。工坊编号及依赖沿用原包，按构建号识别。|
|改 tools/bench/vanilla324/fixed.py 102–127、146–148、154–157、173–182、295、302|保留旧 AI 实验限制。增加 Linux 三方导出选项，要求执行标志、预期版本、逐步世界计数和主线程数据完整，拒绝加载失败的空白对照。|
|改同目录 test_capture.py 22–35、新增 pep41.py 全文|增加角色和构建不符的负例。复用 fixed 的读取和统计，按独立进程复算，不合并预跑。|
|改同目录 StartupHook.cs 168，新增 ReaderCheck.cs 全文|私有专服显式设置 RA_READER_CHECK=reader 或 native 后才运行。在独立锁上检查取消、嵌套读取、写入阻塞、读者等待及预热后的托管分配。超时或状态错误直接中止该次测试。|
|改 README.md、HANDOFF.md、PROJECT_STATUS.md 第 3 行，新增本报告全文、release/1.15.41/RuntimeAccelerator-1.0.0-dev20.zip 全包|接续入口、实验开关和候选下载。只打包模组文件。|
|新增 [匿名原始数据](bench-data/ra-100-pep41/) 全部文件|每个进程保留 .frames.csv 逐 Tick 数据、.frames.json 构建及场景、.cpu.csv 主线程时间、.world.csv 实体数量。m 为 master，d 为 Dev，r 为 RA RC1，reader 和 native 为 dev20 的实验开关两组。|

## RC1 对照结果

|指标|RA RC1|PEP master|PEP Dev|相对 master 改善|相对 Dev 改善|
|---|---:|---:|---:|---:|---:|
|每秒模拟步数|16.650|13.759|10.711|+21.01%|+55.45%|
|P95 ms|106.14|140.85|183.22|+24.64%|+42.07%|
|P99 ms|255.49|206.55|271.03|−23.69%|+5.74%|
|主线程每步分配 B|2875105|2936636|2795224|+2.10%|−2.86%|
|主线程每步 CPU ms|59.53|73.78|93.95|+19.32%|+36.64%|
|窗口内 GC 暂停 ms|933.86|775.22|645.44|−20.46%|−44.69%|

每端的两次数据分散。RC1 单次 P99 为 335.89 和 175.09 ms，按 160 步样本的第二慢一步确定，排序不稳。d5 采集期间执行过短时文档检查。上述比较用于选方向，尚未通过 20% 目标。优先调查主线程分配和 GC，再用更长窗口验证。容量、16/32 人、重 MOD、同步重连、长期稳定性和客户端非帧率成本均待测。

## dev20 读锁实验

Linux 服务端使用本轮源码构建的 LuaCs，客户端编译用本地 1.0.124 辅助依赖。1.15.41 双端离线编译、公开和内部重复特性隔离及下游绑定检查通过。客户端图形程序未运行。专服用实际 C# 加载路径。实验的读锁审核仅对这次加载进行，未覆盖运行中新增 Harmony 补丁、锁对象身份依赖或长期并发压力，因此默认关闭。

在相同的私人场景中，设置 REBOUNDGUARD_SETTINGS 指向独立设置文件，LabLuaReaderFallback=true 对应 RA_READER_CHECK=reader，false 对应 native。按 reader20、native20、native21、reader21 串行重启。每次开局前单独创建锁，取消请求、两个读者阻塞写入、持有写锁时阻塞新读者、最后再写入的检查都须通过。预热 2000 次，随后计量 10 万次无竞争读锁的线程分配。游戏数据来自之后的独立窗口。首次 reader20 的启动期并行了离线编译。所有进程仅测主线程读取，无法据此判断高争用场景。

### 实测及取舍

两次实验均从 16,000,160 B 降至 160 B，每次读锁平均减少 160 B。两次反序对照的整服主线程每步分配分别减少 100,129 和 101,616 B。GC 暂停在两个配对中均下降，但吞吐也均下降。

|指标|关闭实验|开启实验|改善|
|---|---:|---:|---:|
|每秒模拟步数|17.191|15.108|−12.11%|
|P95 ms|91.66|99.86|−8.95%|
|P99 ms|215.78|194.36|+9.93%|
|主线程每步 CPU ms|56.83|66.21|−16.50%|
|主线程每步分配 B|2867833|2766960|+3.52%|
|160 步 GC 暂停 ms|1138.10|848.27|+25.47%|

仅各两次，首对 P99 实际变差，尚不能确定主线程时间增加的原因。维持默认关闭，现阶段不推荐发布。下一轮在单进程交替读锁模式下验证调用量、争用和每步 CPU 差异，另测带真实订阅者的混装场景。只要 CPU 回归可重复，就停止推广该路径。先查高频事件发布与回调分配，逐个核实新版 LuaCs 的行为。

[逐轮复算](bench-data/ra-100-pep41/summary.txt)及[编译与故障摘录](bench-data/ra-100-pep41/checks.txt)均为新增记录。新增 13 组共 52 份数字采集文件，包含三组预跑、六组三方对照和四组读锁消融。初次运行 Python 测试因临时盘满失败，切换到有空间的临时目录后 3 项通过。压缩包从清单重新生成，128 文件逐字节复核通过。
