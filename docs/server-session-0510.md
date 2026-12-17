# 2026-12-16 专服长局记录 · Runtime Accelerator 0.5.10 RC1

本次数据能确认两个事件索引在大服上实际执行，也能把一轮已占领哨站与离站后的航线分开。没有同场景开关对照、客户端视角或逐事件回放，无法据此计算 RA 整机增益、确认掉线原因或解释人物骨骼异常。

## 数据来源和复算

用户提供一份私有 `ReboundGuardReports.zip`，含同一进程的日志、metrics 和 outpost。以下仅保留汇总。日志自报专服 1.15.38.1，RA `v115-rc-0510-1`，optimized，.NET 8.0.0，可见逻辑处理器 2。按源码快照 `149470b` 解释字段。专服 DLL 日志 SHA-256 为 `29CF73DED5ECDF3B2F1A45A2B84F82065EE57839064003E308A90D097C4CD64F`。包列表包含 LuaCs 1.0.124、TSM 1.1.341、Performance Fix 1.0.15、Home & Harbor Expansion 1.29.3.1。混装记录无法证明补丁相互兼容。CPU 型号、实际配额、GC 模式和稳定在线人数未知。

在仓库根目录用 Python 3.8+ 运行，第二个参数指定空输出目录。脚本仅使用标准库，要求单组完整专服报表和详细日志。原始压缩包留在本机。

```sh
python -I tools/bench/long_session.py ReboundGuardReports.zip session-summary
```

结果见 [分轮、分阶段汇总](bench-data/server-session-0510/rounds.csv) 和 [网络及模块计数](bench-data/server-session-0510/network.csv)。脚本另打印加载计时与部分峰值。表中 `round=all` 是同阶段合计，不能再与逐轮行相加。

- `Plugin.AfterStep` 和 `MetricsCsv` 记录 899 窗，约 9,403 秒。按日志时间、实测步数和 pending 查询数核对，再以结束 UTC 相差不超过 1 秒唯一匹配 900 个 outpost 的 `simulation.step` 窗，最大偏差 463.087 ms。窗口边界略有差异，只借用场景及端点快照。最初一个未匹配的 outpost 窗包含启动以来 751.67 秒，仅 1 步，保留加载计时，排除在游玩统计外。
- 第一个 metrics 窗单列为 startup。之后含 `load.round` 的 16 个窗口标为 load，余下 882 窗标为 play。这里的 play 仍含尖峰。所有阶段标记均为 unmarked，无法定位传送按钮或具体操作。加载窗跨越旧场景和新场景，表内位置取结束时的起点。
- `avg_update_ms` 指 GameScreen.Update，`avg_net_ms` 指 GameServer.Update，后者并非往返时延。分位数来自 metrics，先按窗求原始步耗时 P99，再取各窗 P99 的中位数。该值不等同于合并全部步的 P99。分配按 MiB 计算，GC 暂停是整窗累计。子系统计时可能嵌套，启动时子系统覆盖区间与 metrics 不同，只对 play 展示网络线程分配速率。

## 换图与站内

| 场景 | 窗数 | 模拟速率中位 | 平均步时中位 ms | 窗 P99 步时中位 ms | 网络 ms/s 中位 | 超过 16.67 ms / 50 ms 的步数 |
|---|---:|---:|---:|---:|---:|---:|
| 全部 play | 882 | 1.000 | 1.8905 | 4.6193 | 69.15 | 283 / 23 |
| 第 13 轮已占领站 play | 42 | 1.000 | 1.5209 | 3.6210 | 62.60 | 3 / 0 |
| 第 14 轮离站航线 play | 135 | 1.000 | 2.6440 | 5.9180 | 90.01 | 88 / 5 |

`OutpostDiagnostics.BuildContext` 读取起点持久化数据的 IsPlayerOwned。第 13 轮为 Outpost 且 ownership=True，约 420 秒、25,224 步，居民 3–4，工作站 3，站内物品 487–1,352。最大步时 38.03 ms。未见这个规模的站内持续服务端失速。第 14 轮的 ownership=True 描述起点，关卡已是 LocationConnection，不能用作站内证据。需要同存档反复进出并配对客户端帧间隔、管理界面和服务端时间，区分站内卡顿与加载问题。

第 13 轮跨图窗长 35.84 秒，步间最大空隙 31.53 秒，GC 累计 1.82 秒。StartRound 2.416 秒，DLC 的 LoadOutpost 788.01 ms、SpawnNPCs 43.68 ms。它们可能嵌套，不能相加，也不能把整段空隙归给 DLC。16 次跨图的 GC 暂停中位约 1.65 秒，值得单独跟踪。

## 网络路径和下一步

1. 全部 899 窗的 unique 索引共 992,098 次查询，线性候选 1,869,058。pending 共 1,177,620 次查询，候选 102,171,721，平均 86.76 次，单看 play 为 94.08 次。清理实际执行 187,256 次、跳过 757,719 次。两类候选计数覆盖不同分支，无法直接换算 CPU 收益。应独立计时 pending 候选遍历与清理，并验证已发送状态改变、清理及跨局后的原版顺序。
2. `PendingEventIndex.Report` 在该版按窗清零 duplicates，而 direct 保持累计。逐窗 direct 增量等于当窗 duplicates，共 185,522。直接求和 direct 列会得到错误的 82,324,375。shadow 和 rejected 末值均为 0，未见 Verify 对拍字段。不能据此断言零差异。历史索引高水位 16,272，outpost 窗末快照峰值分别为历史 16,237、实时列表 11,684。实时列表规模不等于实际未确认跨度。
3. `EventSelection.Report` 末值 starts 18,387、copies 2,602,236、halfCrossings 和 fallback 均为 0。16 项环形缓冲共回显 14,377 行，其中 mid=True 18 行，未见风险标记。回显可重复且只覆盖部分样本，无法统计成功加入数，更未覆盖半空间与超容量问题。原版输入队列裁剪 96 次、丢弃 3,095 个输入，缺少因果证据。位置队列 62,015,614 次检查中 1,397,119 次走索引。Nearby 查询、并行约束准备、并行有序求解均未见执行计数。
4. play 窗 GameServer.Update 线程分配中位约 22.80 MiB/s，进程总分配中位约 66.12 MiB/s。按 metrics 数据行从 1 编号，第 453、536 窗网络调用峰值为 215.26、203.85 ms，同窗 GC 累计仅 45.72、15.81 ms。应拆分收包、事件选择及按收件人序列化耗时。第 269 窗最慢步 265.63 ms，其中 World.Step 253.63 ms。第 487、708 窗最慢步中 MapEntity.UpdateAll 占 38.28、71.69 ms，对应整窗该入口线程分配 593.31、376.81 MiB。应在高分配场景限时捕获调用树，避免凭入口名称归因到某个模组。
