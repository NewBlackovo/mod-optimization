# dev3 网络生效记录与边界

## 服务器如何定位问题

进入一轮后，在专服输入 `rg net` 或 `rg network`。完整 `rg text` 还包含实体、角色、跨轮和安装列表。客户端 F7 显示本地进程，未引入服务器遥测数据包。默认每十秒采样一次，读取窗口不清计数。第一次完成采样前显示当前累计。未启用基础 Diagnostics 时只读启动以来的计数。

| 路径与入口 | 命中 / 机会 | 主要限制 |
| --- | --- | --- |
| `effect_recipients` · RecipientIndex.TryWrite | 提交一次位置筛选 / 达到 512 个物品的发送尝试 | 需要批处理与位置队列，至少 4 名非追赶玩家，名单、位置、时间戳或列表变化时回到原循环 |
| `effect_wheel` · PositionWheel.Prepare | 建立或推进有效发送期限 / 尝试准备 | 未能跟踪全部写入的脚本包不持有跨更新证明。真实发送才记时间，排队时不记 |
| `effect_payload` · LiveWriter.Encode | 单条模板或长度预判 / 符合来源检查的单条生成或移除事件 | 历史追赶、插件事件、带身份、WiFi、名称或自定义段的载荷保留原生写入。最新版首次原生学习单列为未命中 |
| `effect_stream` · EventStream.Append | 实际写入一个连续块 / 通过外层判断的预检 | 块数与事件条数不同。核对 `es_records`、`es_checked`、`es_mismatch`。可逆预检后才提交，提交后不重试 |
| `effect_history` · HistoryWriter | 历史视图 / 至少 256 条的历史发送范围 | 冻结前缀必须有效。未发生中途加入时 0/0 合理 |
| `effect_liveview` · HistoryWriter | 实时视图 / 至少 256 条的实时发送范围 | 未知写入者不使用跨调用镜像。A/B 版分母统计全局队列达到 256 的选择请求，包含已确认及重传等待。D 版改成实际选出的范围，不能直接比较两者比例 |

每行分开报告开关、安装、最近窗口和本次启动命中及回退。配置关闭、安装受阻、已安装等待负载、实际生效、部分回退、验证失败停用分别表示当前状态。某路径安装后因条件不符连续回退，仍归入部分回退并显示 0/N。查看 `effect_*_on`、`_installed`、`_calls`、`_hits`、`_fallback`、`_failed`。诊断记录包括依赖、程序集方法语义指纹差异、Harmony 所有者、包名和首次差异。在原子路径上计次，避免给每个对象加计时。详细排查可在重启前加 `DetailedProfiling=true` 和 `ProfileNetworkUpdates=true`。收包分发、玩家写入、名单、位置、事件筛选、编码和发送的父子调用重叠。

## 混装处理

- 距离分层在当前发送遍历复用。脚本可原位改写字典时，`ClassifyLiveRecipients` 重读每位玩家的真实条目，检查对象身份、时间是否异常及观察者位置，仍由原生间隔决定最终入队。CPU 缺少对应指令集时保留原有单元格逻辑。
- `ReuseSpawnFields` 仅对已学得的原生松散物品模板改写变动的 XY 和角度字段。预制体、物品 ID、潜艇、质量或标志变化时重新写完整尾部。包预算、客户端、发送顺序与 ACK 仍由独立写入路径处理。
- `ShareVerifiedRemovals` 在未知脚本包下仅共享确认为原生类型的移除记录。逐条验证事件引用、实体 ID、移除 ID、插件标记，载荷按原版 1 位标志和 16 位 ID 编码。物品写入钩子只影响物品路径。若接管的是共同序列化方法，则对应记录按原生回调执行。
- D 版把长队列的准备信息保存在当前调用中。当筛选结果确需快照时再创建视图。递归调用在 finally 中恢复外层状态。观察 `ev_deferred` 可知有多少次准备最终不需要分配视图。没有改变发送频率、包长上限、事件编号、确认、历史水位或超时。默认 `TrustNetworkWriters=false`。

## 已验证证据

[混装统计](bench-data/ra-100-dev3/Mixed3Before.csv) · [现场状态](bench-data/ra-100-dev3/Mixed3Before-status.txt) · [协议端](bench-data/ra-100-dev3/Mixed3Before-clients.txt) · [负载](bench-data/ra-100-dev3/Mixed3Before-scene.txt)

B 版在 T.S.M MISSIONS 1.1.341 和 Performance Fix 1.0.15 之后加载，8 个协议端、650 件物品、目标每秒 34 发 T.S.M 弹药。位置排除检查 3,812,853 次、单条载荷 21,040 次、连续流 2,496 条，三项均零差异。6,115 次位置筛选采用实时表，时间轮不跨步复用。2,496 条混装移除记录实际进入连续流。日志中的组件类型冲突不影响属性初始化和编号优化。

独立程序集验证覆盖 352 个原生网络包，按字节、长度和 sent 引用顺序对照，含部分字节起点、包预算、编号回绕和混装移除路径。另有后挂物品写入补丁、共同事件回调计数、卸载恢复、状态读取无副作用等检查。旧大服的 `recipients=False`、`liveWriter=False`、`historyWriter=False` 并未在本机 dev2 重现。不能根据脚本包审查失败直接断言三个入口都没有安装。

D 版调换顺序，先加载 RA，随后 T.S.M 和 Performance Fix。[混装反向复测](bench-data/ra-100-dev3/Mixed3After.csv)中位置 3,728,760 次、载荷 20,696 次、连续流 2,560 条均零差异。两次合计分别为 7,541,613、41,736 和 5,056。两局的 RA 构建有差异，只验证两种组合均正常，不据此衡量排序的性能影响。[状态输出](bench-data/ra-100-dev3/Mixed3After-status.txt)显示 ItemComponent.Load 的外部所有者为 tsm.requisition.store，组件类型查找走原生，属性初始化 10,717 次和 XML 查询 407,283 次仍走 RA 路径。未验证 Home & Harbor Expansion 和原服整套 41 包。

## 长局与重连

[专服进度](bench-data/ra-100-dev3/Long3Pair-network.txt) · [逐窗计数](bench-data/ra-100-dev3/Long3Pair.csv) · [丢段端](bench-data/ra-100-dev3/Long3Pair-visit0.txt) · [正常端](bench-data/ra-100-dev3/Long3Pair-visit1.txt) · [客户端回放](bench-data/ra-100-dev3/Long3Pair-replay.txt)

D 版保持 3 个协议端在线，累积至目标 64,950 后减至每模拟秒 6 发，再加入两个新端。第一个端丢弃第三段的 18 条记录，确认停在 78，直到缺失数据补齐。按实际顺序检查每段连续进度。两个端分别在 36.657 秒、24.891 秒收到全部 65,060、65,173 条，首条实时编号分别为 1,662、1,843。观察器 invalid 与 restarts 均为零。历史视图命中 3,819 次、实时视图 79 次，20,020 次预备无需生成视图。E 版加载原生客户端 DLL，回放两个端 2,293、1,542 个分段，通过分发和确认检查。回放保留编号顺序，内容用空事件替代。此项不能用于断言任意第三方载荷都一致。

[E 版重连](bench-data/ra-100-dev3/Verify3Reconnect.csv)另开独立专服。四个常驻协议端，500 件散落物，目标每模拟秒 28 发。[首次接入](bench-data/ra-100-dev3/Verify3Reconnect-visit0.txt)与[同名端退出后重入](bench-data/ra-100-dev3/Verify3Reconnect-visit1.txt)分别补齐 4,199 和 8,412 条，恢复实时进度。位置、载荷和流检查分别为 5,386,432、10,085 和 10,307，均为零差异。未模拟公网认证和移动网络抖动。
