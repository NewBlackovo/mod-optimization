# 0.5.15 网络同步试验索引

[完整报告](../../RA-0.5.15.md) · [复算](../../../tools/bench/check_0515.py) · [双端输出](dev5/) · [早期离线记录](offline-trials/index.csv)

每次计时均来自隔离的 Windows 1.15.40.0 专服、LuaCs 1.0.125 和本机回环协议端。连接数是同时接收的客户端数。未采集真实玩家数据。混合场景用 4,500 件散落物和每模拟秒 155 枚射弹，单项场景分别用 8,000 件或每模拟秒 220 枚。

| 前缀 | 构建 | 类型 |
| --- | --- | --- |
| Old15Mix16、Old15Mix32 | 0.5.14 dev2 | 混合负载首测 |
| Old15Loose32、Old15Fire32 | 0.5.14 dev2 | 散落物、射弹单项 |
| Verify15A 至 Verify15E | 0.5.15 dev1 至 dev5 | B 为 16 端射弹，其余为 32 端混合双算。前三次写包挂载失败，见各自的 -install.txt |
| New15Mix16、New15Mix32 | dev4 | 独立计时，保留负结果 |
| Switch15Mix32、Switch15Mix16 | dev4 | 同局六模式 |
| Final15Mix32、Final15Mix16 | dev5 | 同局六模式 |
| Dev15Mix16、Dev15Mix32 | dev5 | 最终压缩包独立计时 |
| Switch15Fire32 | dev5 | 射弹专项，同局六模式 |
| New15Loose32、New15Fire32 | dev5 | 散落物、射弹单项 |
| Repeat15Mix32、Repeat15Mix16 | 0.5.14 dev2 | 反序复测，检查运行状态变化 |

每个同名前缀的 CSV 保留完整指标窗口。-period.txt 按行记录起止 UTC、接收端数与关服前采样行数。-clients.txt 是计时结束前的客户端汇总。-teardown.txt 为关服阶段。-build.txt 记录构建标识。-scene.txt 摘录潜艇、负载、实体及警告。存在原生超包时，-warnings.csv 逐条记录包长、上限、玩家表、聊天和位置段字节数。没有上传整份专服日志或游戏文件。

dev5/wire.csv 为 DLL 写包微测。A 沿用模板，B 开共享，C 再开区间合包。events 是每名接收者的输入长度，sent 为按原生容量实际写入的条数。每行连续处理 rounds 批，计时单位为 ticks，计数频率为 frequency，线程分配 allocated 单位为字节。输入 128 条只写出 103 条。首版测试错误假设全部装入，已改为原生发送前缀对照并重新测量。

-pairs.csv 每行是一次包含物品同步的 GameServer.Update。ticks ÷ frequency × 1000 得到毫秒。visits 仅计剩余精确复核数。hits、direct、wheel 是共享事件命中、直接写入和成功采用调度的接收者计数。生成时随机种子 514，每个区块内六种模式各两次，后六次倒序。复算对 50 个完整区块有放回抽样 5,000 次，种子 515。区间用于观察本局内的波动。

独立开服舍弃计时前 10 秒，保留整个窗口都落在剩余计时段内的样本。各窗等权，未剔除慢窗。双算按整个记录文件统计，单列正确性数据。offline-trials 按内容 SHA-256 去重，索引里的相对路径均以 docs/bench-data 为起点。索引内的开发期目录代号只用于区分尝试。相同文本不能证明对应构建相同。
