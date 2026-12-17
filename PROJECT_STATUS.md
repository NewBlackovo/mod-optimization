# Runtime Accelerator 研发状态 · 2026-12-17

**Server First. Full-Fidelity Performance. Independent Engineering.**

| 版本 | 角色 | 证据 |
| --- | --- | --- |
| 0.5.10 RC1 | GitHub main 基点 `149470b`，1.15.38.1 / LuaCs 1.0.124 | [17 轮专服长局](docs/server-session-0510.md) |
| 0.5.11 | 恢复的本机基线 `945487f`，1.15.40.0 / 1.0.125 | [兼容性和故障注入](docs/compatibility-0511.md) |
| 0.5.12 dev3 | 前一阶段包 `1bf8b00`，标识 `v11540-dev-0512-3` | [研发实测](docs/RA-0.5.12.md) · [回归](docs/bench-data/ra-0512/dev3/) |
| 0.5.12 dev4 | 当前测试包源码 `e431164`，标识 `v11540-dev-0512-4` | [位置未命中实验](docs/RA-0.5.12.md) · [回归](docs/bench-data/ra-0512/dev4/) |

以上不代表当前工坊线上版本。未上传工坊、未合并主分支。尚未对 Linux、真实图形联机或完整多人战役做候选版验收。

| 路径 | 当前结论 | 证据边界 |
| --- | --- | --- |
| EntityEventIndex 与 PendingEventIndex | 事件数据原位替换漏查已修复，1.15.40 恢复直接求秩 | 真实 DLL 随机差分和专服对拍。忽略 List 版本的底层改写、绕开 SetData 和副作用型 Equals 仍需独立核对 |
| EventSelection | 继承已有历史游标和复制优化，原版 ACK、重试和清理保留 | 已测冻结范围内追赶。冻结终点超过 32768 时游标回退。65536 以上仍有协议容量问题 |
| LabPendingPrefix | 有序时间戳辅助过期清理，默认关闭 | 局部无到期时大幅减少扫描。整服收益尚不稳定 |
| LabPositionEarlyOut | 位置下界已足以跳过时省去第二次查询，默认关闭 | 两档专服配对测试有收益。与原大服命中分布有差别 |
| LabPositionUnrecorded | 无发送记录且间隔为正无穷时省去读钟。附加实验默认关闭 | 依赖 LabPositionEarlyOut。真实专服核对 1,469,893 次，两轮平均约 −6%，两轮 P99 都变差，暂不推广 |
| GuardLateHistory | 客户端限时识别已消费的末段重放，默认关闭 | [客户端离线复现](docs/client-late-history.md)，缺少实际玩家数据及副作用验证 |
| 生命周期、刚体索引、采样 | 启动失败清理、同长替换和两处计时已修复 | 故障注入或合成替代前缀通过。无证据把玩家骨骼异常归于这些问题 |
| DLC 哨站、PF、TSM | 可见一轮站内采样，缺少同存档双端对照 | 暂无全面兼容或因果结论。保留既有路径，不修改第三方 MOD |

[复测步骤](tools/README.md) · [下一轮交接](HANDOFF.md)
