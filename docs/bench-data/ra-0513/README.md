# 0.5.13 测量记录索引

测试于 2026-12-17 在 Windows 上执行。所有客户端均来自本机回环测试。这里保存了性能 CSV、脱敏日志摘录和离线回归结果。原始游戏目录、DLL 和玩家文件均不在这里。

[实测报告](../../RA-0.5.13.md) · [复测步骤](../../../tools/README.md) · [复算脚本](../../../tools/bench/check_0513.py)

在仓库根目录运行 `python -I tools/bench/check_0513.py`。只读取存档，无需安装游戏。脚本核对版本、连接状态、连续确认、丢段位置、历史快照计数、配对顺序和离线回放摘要。输出中的 `reduction` 按百分比表示耗时或分配的降幅。

## 专服记录

| 场景 | 构建 | 输入及比较范围 | 主要记录 |
| --- | --- | --- | --- |
| PairFire | 0.5.13 dev3 | 8 端，目标每秒发射 155 次。同局切换位置批处理 | [逐次计时](PairFire-pairs.csv) · [负载](PairFire-scene.txt) · [客户端](PairFire-clients.txt) |
| PosBaseA / PosNewA | 0.5.12 RC1 / 0.5.13 dev3 | 8 端，额外生成 4,500 件物品。两次独立开局，各取 6 个稳定窗口 | [基线](PosBaseA.csv) · [新版](PosNewA.csv) · [退出记录](PosNewA-teardown.txt) |
| PairItems | 0.5.13 dev1 | 8 端，额外生成 4,500 件物品。同局切换位置批处理 | [逐次计时](PairItems-pairs.csv) · [负载](PairItems-scene.txt) |
| LongBaseA / LongStreamA | 0.5.12 RC1 / 0.5.13 dev1 | 3 个常驻端和 1 个迟加入端，历史目标 36,500 | [基线追赶](LongBaseA-visit0.txt) · [新版追赶](LongStreamA-visit0.txt) |
| LongBaseEdge / LongNewEdge | 0.5.12 RC1 / 0.5.13 dev2 | 3 个常驻端和 1 个迟加入端，历史目标 64,950 | [基线追赶](LongBaseEdge-visit0.txt) · [新版追赶](LongNewEdge-visit0.txt) · [快照计数](LongNewEdge-network.txt) |
| Pair16 | 0.5.13 dev3 测试计划 | 最后记录为第 30 秒的 16 端入局，未取得完整计时，排除 | [未完成记录](Pair16-incomplete.txt) |

同一名称的 `-build.txt` 记录实际构建，`-scene.txt` 记录负载与警告，`-clients.txt` 记录常驻客户端进度。PosNewA 在驱动发出 end、exit 时有一条 ServerShutdown，已保留在单独文件中。不能将其他断线当作正常关服。

- **逐次计时**　`-pairs.csv` 的 A 关闭批处理，B 开启。耗时毫秒为 `ticks × 1000 / frequency`，访问量为 `hits + computed`。每四次更新组成 ABBA 或 BAAB。计入访问了物品的更新，P99 取排序后第 ⌈0.99 × N⌉ 个值。
- **约 10 秒的窗口**　无后缀的同名 CSV 覆盖全部网络更新。散落物品组选择 `items >= 6000` 后舍弃首个含创建过程的窗口。报告中的窗口 P99 均值是各窗 P99 的算术平均。分配字段 `alloc_mb_per_s` 来自进程托管分配字节数除以 1,048,576 和窗口秒数，单位为 MiB/s。
- **历史追赶**　`-visit0.csv` 记录冻结量、片段首编号、事件数、是否主动丢弃、处理后的连续确认编号。仅丢第 3 段，起始编号 79，共 18 条。末行冻结量为 0，表示恢复实时接收。用 `-visit0.txt` 中的 transition 时间计量追赶，按时间戳关联 `-network.txt` 与窗口 CSV，仅取累计 starts 增长的窗口。脚本中的 refs 是由片段起点、快照和短尾复制推算的引用数量，不代表传输字节数。

## 离线回归

- [dev3 全部回归记录](dev3/) 包含两端编译摘要、[程序集哈希与 SDK](dev3/client-inputs.txt)、[生命周期](dev3/server-lifecycletest.txt)、[事件与位置对照](dev3/server-eventtest.txt)和[客户端回放](dev3/client-smoke.txt)。采样、刚体与烟雾测试一并保留。
- [服务端摘录](server-tests.txt) 中 streambench 列依次为标记、冻结数量、批次编号、开关、批内调用数、总毫秒、线程分配字节、首事件编号校验和。每档预热后各 4 批，首次创建快照的分配单列为 stream cold。
- [客户端摘录](client-tests.txt) 有 7 条回放结果。本轮回放覆盖 LongBaseA、LongBaseEdge 和 LongStreamA。LongNewEdge 在该次回放后才完成，只有协议客户端证据。使用当前目录重新回放会额外读到该文件。
