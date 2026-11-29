# 深潜稳帧 | Rebound Guard 0.4.2（1.15 真服实测版）

0.4.2 新增（在原版 1.15.33.2 专用服务端 + LuaCs 1.0.121 + T.S.M MISSIONS 上实测，同种子 A/B）：
- 实测结果：托管内存分配 -70%，GC 暂停 -61%，最大卡顿尖峰 -41%，原版每局两次的 300~800 ms GC 大停顿减为一次。
- LuaCs 事件管线快速路径：零分配读锁；没有订阅者时跳过信号、状态效果、Update、缝隙、病症事件的查询；判空改为无锁扫描。有订阅者的 Lua 回调照常触发，已用测试模组逐窗口验证触发次数一致。
- 活动刚体表 O(1)；`Powered.Voltage` 零分配（结果逐位一致）；混合角色加物品的附近查询走索引；后台任务统一作用域；外部补丁检查按仿真步缓存。
- 新增 CSV 指标（`ReboundGuardReports/*_metrics.csv`），以及 `ReboundGuardSettings.txt` 开关（`profile=baseline` 可一键对照）。
- `DetailedProfiling` 改为默认关闭（它本身要吃掉约 6% 的模拟时间）。
- 所有优化都不改变游戏行为、不降低任何频率。报告见仓库 `docs/ReboundGuard-0.4.2实测报告.md`。

---

# 0.4.1（1.15 适配）

0.4.1 适配 Barotrauma 1.15.30+（官方插件系统）与 LuaCsForBarotrauma 插件版 1.0.121：
- 修复 0.4.0 在 1.15 上的两处编译错误（`StatusEffect.type` 已改为 `Type`；LuaCs 私有类型 `MethodKey` 不再公开），以及对 LuaCs 插件程序集私有成员的运行时访问授权。未修复时整个模组在 1.15 上不会加载。
- 1.15 已启用：Lua 桥接优化、服务端位置队列索引、输入积压监控、容器无效附近搜索跳过（服务端）、附近物品标签索引（服务端，已按 1.15 重新审计）、接触约束初始化并行、程序集引用枚举修复、回弹遥测。
- 新增：修复 1.15 原版角色碰撞体每 tick 更新两次的问题（网络修正平滑时间被减半，回弹更突兀），设置项 `FixDoubleColliderUpdate`。
- 附近物品标签索引优化：原生实现 onlysharedhull；后台构建不再因物品列表变化被丢弃；中间删除走增量合并；单标识符候选不再排序。
- 1.15 回退原版：容器快速路径和附近物品索引的客户端侧（待客户端指纹）。退役：刚体维护并行（原版已改为 ActiveBodyList）、退出顺序修复（1.15 不再需要）。
- 启动报告的 `method evidence` 行会打印客户端尚未审计的方法哈希，欢迎反馈。
- 详见仓库 `docs/ReboundGuard-1.15适配分析.md`。

以下为 0.4.0 原说明（版本号与构建名以 F3 输出为准）。

---

# 深潜稳帧 | Rebound Guard 0.4.0

需要兼容 LuaCs 并启用 C# scripting。已验证 Windows、游戏 1.13.4.0 及匹配的方法构建；未知代码或竞争补丁会使对应功能回退。

订阅后在游戏中启用，停用旧版 Rebound Guard，完整重启。希望获得本机优化的玩家、房主客户端和实际服务器进程分别加载。服务器也需要 LuaCs/C#；仅客户端加载不代表服务器生效。

原理：跳过空 LuaCs 回调阶段、缓存不变元数据、类型化转交返回值；使用辅助索引减少队列与附近查询的重复扫描；仅把已分析的独立工作并行化；修复引用枚举计数与已知退出顺序。默认不降低物理/AI/效果频率或碰撞迭代，不改变网络权威位置规则。

当前构建 `performance-maintenance-20261019` 的新增尾部维护路径尚待 Windows 隔离验证。当前测试版不能保证根治全部回弹、不同步、掉帧或崩溃。局部调用包装的分配下降约 57%，不等于整局 FPS 提升 57%。源码随包提供，未包含游戏 DLL。

F3 查看 `loaded; version=0.4.0` 及各功能安装/回退原因。报告位于对应进程目录 `ReboundGuardReports`，只在本地记录，不自动上传。`Collect-Reports.ps1 -GameDir '你的游戏目录'` 可复制近期报告及崩溃错误到脚本旁的 ZIP；公开前检查本地路径等个人信息。

停用并重启即可撤回通用补丁。`Optional` 中的规则移植须手工选择，普通使用无需执行；若用过它，应先按说明恢复 Lua 原文。

设置：`CSharp/Shared/Settings.cs`，改后完整重启。位置投影与共享速度求解研究默认关闭。不要同时启用多个 Rebound Guard 版本。

LuaCs 前置：https://steamcommunity.com/sharedfiles/filedetails/?id=2559634234
本包封面使用内置 image_gen 生成。

GitHub / 源码与进展：https://github.com/laohei-moddeveloper/barotrauma-rebound-guard

Experimental multiplayer performance snapshot. Requires compatible Windows Barotrauma 1.13.4.0 + LuaCs with C# scripting on clients and the actual server. Later tail-maintenance paths await Windows isolated validation. Disable older versions and restart. No universal FPS or rubberbanding guarantee.


本地修复副本说明：在 CSharp/Shared/LuaBridgeOptimizer.cs 中将 IL 跳转标签显式标注为 System.Reflection.Emit.Label，以修复与 Barotrauma.Label 的命名冲突。此副本与 Workshop 原件分离；请在启用本地修复版时停用 Workshop 原版。
