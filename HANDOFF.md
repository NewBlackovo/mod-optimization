# 2026-12-17 研发交接

本轮接续 `NewBlackovo/mod-optimization` 的 `research/long-session-0512`。主线基点 `149470b`，本机 0.5.11 回收点 `945487f`，dev3 模组源码 `1bf8b00`，专服半区实测与工具 `c4d74e8`。交接文档会使分支头前移，接力时用 `git status -sb`、`git log -1` 和 `git ls-remote origin refs/heads/main refs/heads/research/long-session-0512` 核对本地与远端。原始用户交接书、存档与玩家日志留在仓库外。

当前包为 0.5.12 `v11540-dev-0512-3`。运行 `python -I release/dev_package.py dist`，预期 Windows 本轮生成的 RuntimeAccelerator-0.5.12-dev3.zip SHA-256 为 `a50bf468de030179674221ed8c02dea2b46af41d66696c3aac37945da6aed903`。不同压缩库可能改变压缩流，另逐项核对包内清单 84 项。工坊、主分支和真实玩家配置未改。开发包仅在隔离环境启用。

## 已完成

- [状态](PROJECT_STATUS.md) 和 [数据、限制与原始路径](docs/RA-0.5.12.md) 记录实测。双端编译、服务端故障注入、事件差分、原生 DLL 客户端回放、协议重入和专服位置配对已执行。模块 0.5.11 审查见 [兼容性](docs/compatibility-0511.md)。避免把早期故障注入中的 34 个目标与最终增加 SetData 后的 35 个目标混用。
- 核心结果是实际复现关闭历史游标时卡在 ACK 238，开启时同类延迟负载完成。该能力沿用原有代码。另行修复已有事件 SetData 变更后的索引漏查。未更改全局编号规则、服务器超时、模拟与默认画质。
- [旧服复算](docs/server-session-0510.md) 聚焦地图实体短时高分配、少数物理和网络长尾、换图收尾。旧服记录没有覆盖实测半区风险。按窗位置对照存在负载混杂，后加同局相邻更新配对。事件清理局部提速未形成稳定整服结论。
- 当前可复算命令见 [工具](tools/README.md)。先运行 `python -I tools/bench/history_check.py` 对照已提交样本。后续可执行专服复测，关闭游标组按观察者停滞判失败。保留失败证据。

## 接下来的三个实验

1. **入场时冻结终点已超过 32,768。** 先读 EventSelection.Start、JoinSafety、tools/eventtest 的 partial-history 和真实 ClientReadIngame。单纯扩大搜索会撞到原生部分进度校验。先用只读记录器核对首次可达确认、重发和已发范围，再决定兼容方法。65536 容量截断另立用例。不要将拒绝入场计作成功。
2. **原大服位置路径有 97.32% 继续计算。** 在 PositionIntervalShortcut 和 MetricsCsv 细分缺少记录、零间隔、已到期与未来时间戳。先测低命中场景的查找和计时开销，再比较直接归还原判断或单次查询方案。保留目前可回退且默认关闭的两个服务端实验。
3. **双端实战。** 使用相同战役存档在隔离服重复入站、管理界面和离站，对照 LuaCs、RA、PF、RA+PF。记录游戏、包版本和 Harmony 实际 owner。标注玩家本地、观察者和服务端的时间点，核对库存、伤害、身体、关节与显示偏移。现有客户端验证仅加载真实程序集，没有真人图形联机或玩家反馈的因果闭环。
