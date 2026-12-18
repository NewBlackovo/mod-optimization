# 潜渊症 · Runtime Accelerator 性能测试档案

[下载单文件交互档案](https://github.com/NewBlackovo/mod-optimization/raw/refs/heads/research/benchmark-archive/docs/benchmark-archive/index.html) · [指标 CSV](docs/benchmark-archive/comparisons.csv) · [证据清单与 SHA-256](docs/benchmark-archive/manifest.csv) · [全部测试记录](docs/bench-data/) · [0.5.15 报告](docs/RA-0.5.15.md)

截至 2026-12-18，覆盖 0.4 系列至 0.5.15 dev5。共 **747 份证据文件、485 条指标**，其中 436 条可计算变化。文件数、指标数和独立开局次数是三种不同的计数。云端档案分支只存放文档、数据和分析工具。

将 index.html 下载到电脑，用浏览器直接打开。页面不需要联网。可按版本、领域和变好或变差筛选，点每行的「证据」阅读、下载原始记录。0.5.14 和 0.5.15 有同局 50 个区块的对照图，点选区块可读出两组毫秒数。可把当前筛选结果导出为 CSV。

## 阅读路线

| 版本 | 关注点 | 结果举例与边界 |
| --- | --- | --- |
| [0.4.2](docs/ReboundGuard-0.4.2实测报告.md) | 专服内存回收、事件管线 | 两个基线局、一个优化局，保留 P99 上升的窗口 |
| [0.4.4](docs/ReboundGuard-0.4.4压力测试报告.md) | 生物、人类、病症、射弹、混合 | 桌面、云端、长时分开呈现 |
| [0.4.5](docs/ReboundGuard-0.4.5战役加载报告.md) | 战役与物品加载 | 叠加负载读档 23.79 → 17.93 秒 |
| [0.4.7](docs/ReboundGuard-0.4.7多人联机报告.md) | 多人、画皮与短队列 | 包含短队列建索引的负结果 |
| [0.4.8 至 0.4.10](docs/ReboundGuard-客户端AB测试报告-0.4.8.md) | 客户端、本机服、穿戴物遍历 | 客户端分配 75.3 → 59.7 MB/s，平均帧率 222 → 218 |
| [0.4.11](docs/ReboundGuard-0.4.7多人联机报告.md) | 刚体与 ACK 滞后 | 见多人报告第 7 节，含首次实现的额外开销 |
| [0.4.12](docs/ReboundGuard-0.4.12射弹风暴报告.md) | 极端射弹风暴 | 8 端网络更新 406 → 19 ms，优化后仍未实时 |
| [0.5.10](docs/server-session-0510.md) | 真实服务器长局 | 17 轮、882 个游玩窗，另有[尖峰复盘](docs/round-spikes-10-14.md)，没有同期关开对照 |
| [0.5.11](docs/compatibility-0511.md) | 故障注入、[晚到历史](docs/client-late-history.md) | DLL 级进度和兼容验证 |
| [0.5.12](docs/RA-0.5.12.md) | 长历史、位置与[丢段重放](docs/long-history-0512.md) | 保留加入卡住、微基准和未采用的实验 |
| [0.5.13](docs/RA-0.5.13.md) | 批处理与追赶写包 | 8 端同局网络均值 1.703 → 1.434 ms |
| [0.5.14](docs/RA-0.5.14.md) | 共享位置候选与模板 | 32 端同局同步更新中位 27.07 → 12.44 ms |
| [0.5.15](docs/RA-0.5.15.md) | 时间轮、距离位图、事件共享和合包 | 32 端同局中位 13.90 → 7.59 ms。独立原包、射弹和散落物回退另列 |

## 资料范围与复核

最早留存的可核对专项数据为 0.4.2。未找到独立对照的版本保留原说明，不补造数据。收录 docs 根级报告和 bench-data 中的可分享记录，包括脱敏摘要、警告、各窗 CSV、逐次计时、离线验证和部分开发期失败输出。offline-trials/index.csv 按 SHA-256 指向相同内容。原始玩家压缩包、游戏文件、存档和身份信息留在档案之外。

历史报告中的原单位、取样方法和版本基线各自保留。旧报告表格按发表精度摘录，JSON 和新版逐次 CSV 由脚本读取或复算。网络更新指专服调用的墙钟耗时。同局开关、独立启动、客户端回放和函数微测不能互相替代。改善率统一按期望方向计算，正值代表改善。不同场景的改善率不做累计。

使用 Python 3.11 或更新版本，从仓库根目录运行以下命令。文本统一 LF 换行后哈希，路径以 docs 为起点。生成文件本身不参与其内部清单。

```sh
python -I tools/bench/check_0515.py
python -I tools/bench/atlas.py
```

[开发基线](https://github.com/NewBlackovo/mod-optimization/tree/research/network-0514)　[档案分支](https://github.com/NewBlackovo/mod-optimization/tree/research/benchmark-archive)
