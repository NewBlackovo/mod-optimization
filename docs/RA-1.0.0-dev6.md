# Runtime Accelerator 1.0.0 dev6 · 巡回开局广播

2026-12-21 · 双端开发版 · 基于 `research/ra-1.0` 的 dev5 `6b34b7a` · Barotrauma 1.15.40.0

## 玩家会看到什么

`CPU 单核 50%  内存 5%`

每轮默认一条，所有接收者看到相同的专服采样。安装并启用 dev6 的客户端在原版滚动字幕队列显示约 5 秒，保留聊天记录，无弹窗。其他客户端在原版聊天栏查看。双方的 `ReboundGuardSettings.txt` 均可设 `RoundLoadBroadcast=false` 后重启，服务端控制全服发送，客户端只控制本地字幕。基线配置默认关闭。

## 采样与传输

- `Server/RoundLoadBroadcast.cs` 在专服 `GameServer.Update` 完成后识别当轮关卡。以开局约 3 秒内主线程执行时间增量除以实际经过时间，得到占一个逻辑核的比例。Windows 用 `GetThreadTimes`，Linux 64 位用 `clock_gettime(CLOCK_THREAD_CPUTIME_ID)`。采样线程变化或时钟不可用就跳过该轮，避免误报。
- 内存取采样结束时专服进程工作集 `Environment.WorkingSet` 除以 `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes`。分母受容器和运行时内存限制影响。此值仅反映专服进程，不能用来推算整机所有程序的总占用。两项按整数显示并限制在 0% 至 100%。
- 一次格式化，通过原版 `SendDirectChatMessage` 向采样时连接的玩家逐人投递，含旁观者。慢加载者每 250 毫秒检查一次，开局 20 秒时仍在线就投入原版聊天队列。断开者移除，后加入者不补发旧值。轮末、卸载与插件退出清空状态。
- `Client/RoundLoadSubtitle.cs` 仅处理原版已接收、无发言人、格式和范围严格匹配的 Server 消息，调用 `GUI.AddMessage` 并关闭字幕音效。客户端不读取本机性能数据来生成这条消息。未改玩家协议、名单、同步事件或模拟频率。

## 验证记录

| 检查 | 专服记录 | 协议端 |
| --- | --- | --- |
| 同一进程 32 人第一轮 | CPU 单核 50%  内存 5% | 32/32 各一次 |
| 同一进程 32 人第二轮 | CPU 单核 35%  内存 5% | 32/32 各一次 |
| 关闭开关 4 人一轮 | 无样本 | 0 条 |

Windows 隔离专服与 T.S.M、Performance Fix 混装，使用回环协议端。计时区间内掉线与名单解析错误均为 0，主动停服不计。开局数值用于核对广播，不能代表线上大服平均负载或性能提升。原版客户端 DLL 离线回放验证了接收、5 秒静音字幕调用、重复编号、玩家同文、越界值及关闭路径。未启动图形客户端。Windows 和 Linux 目标各通过 12 组服务端检查，Linux 目标使用 Windows 宿主加载 Linux 程序集，尚未在 Linux 原生系统运行线程时钟。

[匿名记录](bench-data/ra-100-dev6/)保留专服采样、接收槽位、原生消息编号及计时结束前的连接统计。仓库根运行 `python -I tools/bench/check_100_dev6.py` 可复核。更多步骤见 [tools](../tools/README.md)。

- [双端包](../release/RuntimeAccelerator-1.0.0-dev6.zip) · [双语更新说明](../release/Workshop-1.0.0-dev6.txt) · 构建号 `v11540-dev-1000-6`
- ZIP SHA-256 `538f5ac9a6ed4790f7b375936d668c63b837e1ba00180cf98f1b8ee2b1a67507`
- 游戏 expectedhash `C72BB432CBD1D9D6AF667D4C82C920CC`。当前包只登记依赖，名称和 ModVersion 保持原值。区分 dev5 与 dev6 请查构建号和 ZIP SHA-256。
