# Runtime Accelerator 开发约定

- 先看 [PROJECT_STATUS.md](PROJECT_STATUS.md) 和 [HANDOFF.md](HANDOFF.md)，核对分支、已安装包版本及工作区。保留用户修改。开发分支同步与主分支合并、工坊发布分开处理。
- 优先解决专服模拟、联机和长局问题。保留完整 AI、物理、事件顺序与默认画质。独立实现。第三方优化项目只作研究线索。
- 对照目标版本真实程序集。指纹或补丁环境不符时仅回退对应路径。不要伪造 ACK、改超时、强推清理水位或丢弃必需事件。将客户端回放、协议客户端与真实玩家结果分开报告。
- Windows 复测见 [tools/README.md](tools/README.md)。先在隔离目录运行 `tools/verify-server.ps1` 和 `tools/verify-client.ps1`。用 `python -I release/dev_package.py dist` 校验清单并构建本地包。
- 在 docs 记录版本、原始数据位置、失败试验与限制。分享前检查本机路径、玩家信息及授权。游戏/插件 DLL、私人存档、原始玩家压缩包和测试工具不随模组分发。
- 仅保留 `main` 和 `research/ra-1.0` 两个长期分支。下次更新前的开发进入研发分支，工坊发布并核验后按获批提交同步主分支。按[文档工作流](docs/DEVELOPMENT.md)分别记录，主分支交接运行 `python -I -B tools/check_release_docs.py`。
