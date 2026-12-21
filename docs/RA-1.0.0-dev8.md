# dev8 研发记录 · Linux 写包、战役清单和网络峰值

2026-12-21　基线 research/ra-1.0 的 fde91a5，正式 dev7 ZIP SHA-256 与报告一致。研发构建 v11541-dev-1000-8，124 文件，本地 ZIP SHA-256 为 `40b4717e558bda7f59d6bdfddf15bde6e3030d5acefed66eac02d1ee943fb2d1`。未改动 main 或工坊，未合入旧网络实验。见[原始记录](bench-data/ra-100-dev8/)和[复算结果](bench-data/ra-100-dev8/summary.txt)。

## 两处 Linux 精确匹配

Linux x64，.NET SDK 8.0.428，CPU 配额 2 核，内存上限 8 GiB。使用 NuGet Barotrauma.ReferenceAssemblies.Vanilla.Publicized 与 Libraries 1.15.40.2 和 1.15.41，辅助依赖来自本地 1.15.38.1 与 LuaCs 1.0.124。以前在 Windows 加载 Linux 目标且用转接依赖的结果不能代替这次验证。本次 Linux 直接加载目标 DLL，未启动完整游戏。两个 Linux DedicatedServer.dll 的 SHA-256 分别为
`46bf44141ac673594edaf132729036d4ec2d359901f15cdcf4b404cc89dea2ef` 和
`fbbee0a66372a1ce4734b26f58284d642f9a6063e69fdb97e8916da0a8551072`。

- 对照 dev7 及诊断初版，在 .40 的清单复用安装检查均失败。用 Harmony 原始指令逐项对比两个版本的 Linux 方法，SaveUtil.ExtractGameSessionRootElementFromSaveFile 的差异集中在错误格式化临时量和 InvalidDataException 的槽位，分别为 14/12、15/14。CampaignMetadataReuse 增补 .40 的精确方法指纹。
- 清单恢复后，生命周期测试进一步暴露 live=False、stream=False。EntitySpawner.ServerEventWrite 的角色生成日志插值临时量使用槽位 5/4，其余指令文本相同。LiveWriter 增补 .40 的精确方法指纹。两个变体均同时要求 Linux 目标、程序集版本 1.15.40.0 和特定指纹。未泛化槽位匹配，其他方法、注入位置、外部补丁检查与回退保持原样。该原因不能解释 .41 混装的部分回退。
- [失败记录](bench-data/ra-100-dev8/failed.txt)按正式 dev7、诊断初版、仅修清单排列。首轮夹具还缺少隔离 HOME 下的游戏数据目录，补建后重跑。客户端首次编译误引入多平台 MonoGame，改用 Windows 单平台引用后通过，仅编译，未启动客户端。

## 验证与收益边界

两个目标各通过 eventtest、lifecycletest、rejoincheck。每版覆盖 68 组写包预算、352 组流、16 对生成写包、序号回绕、历史追赶、第三方补丁动态插拔、重试和卸载。混装脚本夹具仍拒绝时间轮，保留原生移除事件共享。每版清单 29 读、22 命中、3 次变化或失败。Linux .40 合成清单八次查询，高压缩 4 MiB 夹具关/开为 108.053/0.638 ms，线程分配 84,038,568/79,464 B。低压缩关/开为 188.013/102.007 ms。仅单轮开关，读完整文件校验仍有成本。

使用 tools/eventtest 的 RA_WIRE_BENCH=1。对相同移除事件向 16/32 个内存接收者写包，分别测 2、8、32、96、128 条候选。每档预热 8 区块再测 50 区块，每块随机顺序再反序，单次 4 批。A 关闭连续流但保留单条模板，B 开连续流，C 再开范围组装。各版 3000 行。以下为 96 条的每批中位微秒和每批线程分配字节。

| 目标 | 接收者 | A / B / C 微秒 | A / C 字节 |
|---|---:|---:|---:|
| .40 | 16 | 361.29 / 139.11 / 72.89 | 66792 / 41448 |
| .40 | 32 | 632.65 / 204.93 / 101.95 | 132200 / 81512 |
| .41 | 16 | 508.78 / 186.49 / 98.26 | 66792 / 41448 |
| .41 | 32 | 616.01 / 222.33 / 121.79 | 132200 / 81512 |

这是已有算法的局部消融，不能换算为 dev8 对 dev7 的净提升。2、8 条未减少分配。固定先跑 16 再跑 32，部分小档后跑更快，JIT 和调度影响未排除，不跨档推算容量。128 条实际写出前缀受原生预算限制。未测真实线路、多人服务器、完整 Tick 或长局。

## 追踪重连尖峰

复算 dev7 混装兼容性全窗，16/32 协议端时间轮命中 0/617、0/583，连续流 2960/27664、5888/73788，单条 37522/55840、76543/134129。首窗最慢网络帧 93.6186/86.0663 ms，其中写包合计 85.0488/79.5516 ms。未复现现场约 1.5 秒尖峰。保留 TrustNetworkWriters 关闭。

NetworkPeak 在已有 MeasureNetworkPeaks 下按进入 ClientWriteIngame 时的 NeedsMidRoundSync 分组。np_write_history_* 与 np_write_live_* 的 calls、ms、max_ms 来自同一个最慢网络帧的完整调用，不能等同于历史编码的独占耗时。np_decompress_max_ms 是这帧分发消息携带的最大解压时长，原 np_w_decompress_max_ms 仍为全窗。np_gc_pause_ms 是进程累计暂停量在观察边界的差，可能含边界偏差。np_end_unix_ms 在刷新最慢帧时读取，毫秒精度。无样本返回 -1。诊断开销未做实服消融，可关闭 MeasureNetworkPeaks 并重启。

在同一 Linux 主机和进程命名空间，开启服务端诊断 CSV，用独立进程采样。文件仅配对同一进程同一次试验。

```sh
python3 -I -B tools/bench/linux_peak.py record "$SERVER_PID" 3600 > host.jsonl
python3 -I -B tools/bench/linux_peak.py join host.jsonl "$METRICS" > peaks.jsonl
python3 -I -B tools/bench/check_100_dev8.py
```

约每 250 ms 读 RSS、交换和可核对归属的 cgroup v2 计数。组内可能还有其他进程。计数看差值，缺列代表不可用。无前后样本或采样开始间隔超过 750 ms 则 samples 为 null。时钟回拨或交叠拒绝关联，墙钟跳变需另行排查。linux-probe.jsonl 是 Linux 离线生命周期测试进程采样，时间关联测试用合成帧。相关性不能确定因果。

下一步需要 1.15.41 原生 Linux 专服内容和对应 LuaCs 1.0.125、匹配的 TSM 1.1.341 与 Performance Fix 1.0.15、可复现重连的匿名战役。按 dev7 的 650 件物品、34 发/秒先双算再关双算，交错比较 16、32 协议端，另收真人反馈。对齐 np、cm、transfer、ret_full_gc_index 与外部压力，跨轮比较不同完整 GC 后的存活量。缺少这些实服证据前不调整时间轮信任、确认、超时或回收水位。
