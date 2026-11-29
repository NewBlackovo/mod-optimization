# mod-optimization

潜渊症（Barotrauma）及其 LuaCs 和 C# 插件环境的服务端、客户端运行优化。

| 目录 | 内容 |
| --- | --- |
| `ReboundGuard/` | 深潜稳帧 Rebound Guard 模组（工坊 3822960332）。第一次提交是工坊 0.4.0 的原样快照，之后是 1.15 适配版 0.4.1 |
| `docs/ReboundGuard-1.15适配分析.md` | 各优化点的原理、预期收益，1.15 适配改动和验证记录 |
| `docs/ProjectEP分析.md` | 同类模组 ProjectEP 的做法、可以借鉴的地方和要避开的缺点 |
| `tools/` | 不启动游戏也能做的适配检查：IL 指纹计算、按 LuaCs 方式编译、服务端冒烟测试 |

目标环境：Barotrauma 1.15.33.2 + LuaCsForBarotrauma 1.0.121（插件版）。
