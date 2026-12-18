# Runtime Accelerator 0.5.13 dev3 网络实测

测试于 2026-12-17 · Windows 专服 · Barotrauma 1.15.40.0 · LuaCs 1.0.125 · i5-14600KF

开发分支 `research/network-0513` · 源码 `ec226ad` · 构建 `v11540-dev-0513-3`

[实测数据索引](bench-data/ra-0513/) · [双端回归](bench-data/ra-0513/dev3/) · [复测命令](../tools/README.md) · [交接](../HANDOFF.md)

**结论**　8 个协议客户端高频开火时，dev3同局打开位置批处理，平均网络更新耗时下降 15.8%。在散落物品较多的场景，两版本独立开局相差 60.9%。同局交替的结果更适合判断单项优化贡献。网络更新计时覆盖专服 `GameServer.Update`，包括收包和向各端发送更新。追赶用时由迟加入端测量。两项均不能直接换算为玩家帧率或公网延迟。

## dev3 位置同步

| 实测项目 | 对照 | dev3 | 变化 |
| --- | ---: | ---: | ---: |
| 8 人、目标每秒发射 155 次，同局位置批处理关闭与开启，平均 | 1.703 ms | 1.434 ms | −15.8% |
| 同上，P99 | 7.162 ms | 5.336 ms | −25.5% |
| 8 人、额外 4,500 件散落物品，0.5.12 RC1 与 dev3 独立开局，平均 | 2.111 ms | 0.825 ms | −60.9% |
| 同上，各 10 秒窗口 P99 的均值 | 13.024 ms | 3.792 ms | −70.9% |
| 同上，整服分配速率 | 8.66 MiB/s | 8.63 MiB/s | 基本持平 |

- [PairFire](bench-data/ra-0513/PairFire-pairs.csv) 在同一进程预热 16 秒后，以 ABBA 或 BAAB 顺序切换 BatchItemPositions。只计访问物品的 GameServer.Update，A、B 各 320 次。B 在 160 组中快了 114 组。物品访问量分别为 818,350 与 818,464。
- [PosBaseA](bench-data/ra-0513/PosBaseA.csv) 与 [PosNewA](bench-data/ra-0513/PosNewA.csv) 使用相同负载命令。排除加载和批量创建窗口后，各取 6 个完整窗口，含全部网络更新。实际物品为 6,214 与 6,213，两边均有 morphine 预制件缺失提示。独立进程的系统负载、物理状态和 GC 时机均会影响差值。游戏模拟时间与真实时间之比分别为 1.00082 和 1.00033。新版最后 4 个连接的 ServerShutdown 记录发生在 end、exit 阶段，单列于 [PosNewA-teardown.txt](bench-data/ra-0513/PosNewA-teardown.txt)。此前 8 端均在局内且无断线。
- 两种测法取样范围不同，百分比不能相加。上述测试使用隔离的本机回环专服、协议客户端和 DetailedDiagnostics=true。测试未启用全量逐调用追踪。

## 历史写包与中途加入

### dev1 与 dev2 专服追赶

3 个常驻协议客户端和 1 个迟加入观察端。压入大量事件后降至每秒 6 次发射。观察端只丢第 3 个历史片段，共 18 条，按连续序号确认。用首个历史片段至收到首个实时片段的用时比较。

| 测试 | 0.5.12 RC1 | 0.5.13 中间构建 | 节省 |
| --- | ---: | ---: | ---: |
| 冻结 36,634 / 36,637 条，dev1 | 14.156 s | 13.406 s | 0.750 s |
| 冻结 65,185 / 65,057 条，dev2 | 37.031 s | 32.968 s | 4.063 s |

大负载两边均收到 2,296 个历史片段、追齐并转入实时同步。追赶期间按 starts 增长筛选的 10 秒窗口分别有 5 个和 4 个，平均整服分配速率从 20.81 降至 8.00 MiB/s。dev2 复用一份 65,057 条快照，2,290 次窗口选取累计涉及 87,515,286 个候选引用。以上是单次观察，dev3 新增外部写包补丁即时检查后未再跑完整迟加入。

### dev3 离线选取测试

[dev3](bench-data/ra-0513/server-tests.txt) 在实际专服 DLL 上单独比较了 65,063 条历史的选择开销。每批 128 次，开关各 4 批。预热后的批次耗时中位数从 20.853 降至 0.293 ms，线程分配从 33,860,880 降至 258,120 字节。首次建立快照约 522,968 字节。此项仅覆盖选择阶段。

## 实现与正确性

- StreamHistoryWrites 让已核验写包调用方按需读取冻结快照，剩余不足 256 条沿用原复制逻辑。原生序列化、包预算、事件顺序、重发、确认和清理保持不变。普通实时事件仍走原路径。
- BatchItemPositions 逐接收者保序扫描，复用时间戳查询和时钟下界，临界值重新读取时钟。不跨玩家缓存位置，不降低同步频率，遍历规模仍随人数和物品数增长。
- 服务端和客户端编译均为 0 错误。原生写包器配合合成载荷完成 56 组字节、已发送对象和调用次数对照。外部补丁回退、快照隔离和禁用开关均通过。首轮位置差分发现负无穷时间戳边界，修正后 128 组 × 320 件物品的队列顺序、时间戳和 4 项回退对照通过。
- 客户端 DLL 回放了本轮 LongBaseA、LongBaseEdge、LongStreamA 及前一轮 4 份记录，仅核验编号与接收状态，实体内容为空。LongNewEdge 由协议客户端核验。较早的 PairItems 在 dev1 下同局切换，平均 5.636 → 3.122 ms，160 组中 157 组更快。
- [16 人组](bench-data/ra-0513/Pair16-incomplete.txt) 缺少完整计时，不纳入统计。未执行 dev3 全量双算专服复测、真人战役、Linux 或大规模混装测试。加入前历史已经超过 65,535 条仍有计数截断问题。当前为开发分支验证记录，未合并至 main，未发布工坊。

## 使用和复算

用 `python -I release/dev_package.py dist` 生成 `RuntimeAccelerator-0.5.13-dev3.zip`。将含 filelist.xml 的整层目录置于 LocalMods，仅启用一份。启动日志核对 v11540-dev-0513-3。若需回退，可在专服程序旁的 ReboundGuardSettings.txt 分行设置 StreamHistoryWrites=false 和 BatchItemPositions=false 后重启。

[全量监测模板](../ReboundGuard/README.zh-CN.md) 位于包内说明。将需要的设置合并到目标程序旁的配置中，重启后在控制台执行 rg capture start 30，结束后执行 rg capture last。专服可执行 rg network。报告位于 ReboundGuardReports。全量追踪开销较高，采集后恢复配置。Verify 系列是额外双算校验，模板默认不启用。

在仓库根目录运行 `python -I tools/bench/check_0513.py` 可复算。基线为 `research/long-session-0512` 的 `06d0a1e`，标识为 `v11540-rc-0512-1`。

安装包 SHA-256 为 `da1a028919f835b2d6bacc098b4ef6229f52cb83dd9a399e0c91bdf66dbdc69d`。
