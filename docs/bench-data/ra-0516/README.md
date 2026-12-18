# 0.5.16 研发记录

Windows 1.15.40.0 专服、LuaCs 1.0.125、Azimuth 与本机协议客户端。文件前缀为实验时命名，构建以 -build.txt 为准。

| 文件前缀 | 构建 | 场景 |
| --- | --- | --- |
| Baseline16Loose32 / Base16Fire32 / Base16Mix16 | 0.5.15 dev5 | 32 端散落物、32 端射弹、16 端混合对照 |
| Fix16Loose32 / Fix16Fire32 | RC1 | 待发掩码和单条事件绕过合包 |
| Fix16Mix16 / Final16Loose32 | RC2 | 增加实时快照与连续编号定位 |
| Verify16Mixed32 | RC2 | 额外纯数据包，一次位置差异，保留失败记录 |
| Release16Loose32 | RC3 | 短队列有序追加实验 |
| Verify16RC4Mix32 | RC4 | 上传包加纯数据包执行位置、事件双算 |

仓库根目录执行 python -I tools/bench/check_0516.py。每局 .csv 为十秒采样，-period.txt 记录起止、端数与关服前样本数。-clients.txt、-scene.txt、-warnings.csv 保留协议端、模拟设置和原版超包告警。rc4-offline.txt 是实际 DLL 验证摘录。按 tools/README.md 的 0.5.15 流程用相同命令独立开局，散落物 75 秒，射弹 67 秒，混合 77 秒。双算另开 42 秒，增加仅含英文 Text XML 的本地包。

计时开启 DetailedDiagnostics。burst 取物品总数首次达到一万的采样点及下一窗，包含生成阶段。steady 只取开始十秒后至结束前的完整采样窗。二者可能重叠，不能相加。p99Net 为各窗 P99 均值。ri_late 是最后检查发现已过期并在提交前回退的次数。早期版本没有的计数器由复算脚本显示为零。见[报告](../../RA-0.5.16.md)。
