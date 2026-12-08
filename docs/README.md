# 文档导航

接手只读 [CONTEXT](../CONTEXT.md)、[NEXT_AGENT](../NEXT_AGENT.md) 与 [工作方式](agent-collaboration.md)，其余按任务查阅。

| 内容 | 文档 |
|---|---|
| 需求澄清、任务说明、子 agent 分派和验收 | [工作方式](agent-collaboration.md) |
| 当前开发包、工作区与验证状态 | [接手入口](../NEXT_AGENT.md) |
| 下一轮实机验收与待复现问题 | [任务清单](backlog.md) |
| 构建目录、版本和人工验收门槛 | [构建规范](build-policy.md) |
| 开发、验证、发布与清理命令 | [开发手册](development.md) |
| 源码位置与技术选择 | [实现地图](architecture.md) |
| 默认日常、首次选档、方案嵌套与组合 | [可组合脚本](script-composition.md) |
| 窗口刷材料和零件的路线、限额与装备准备 | [天空顶](sky-top-materials.md) · [苍木道](cangmu-materials.md) |
| 共用图案、关卡/用途隔离及更新规则 | [识别资源拆分](automation-resources.md) |
| 直接修改WPF按钮、说明与动态提示 | [界面文案修改](ui-text-editing.md) |
| Cookie 隔离与入口的验证依据 | [技术决策](decisions.md) |
| 历史缺陷的有效结论与验证入口 | [回归要点](regressions.md) |
| 窗口缩放与实际像素证据 | [显示诊断](diagnostics/viewport-loading.md) |
| 长时加载、参考启动器与命令恢复 | [加载诊断](diagnostics/flash-next-level-stall.md) |
| 登录窗口、游戏登录与读档异常的现场记录 | [登录与读档诊断](diagnostics/login-and-save-loading.md) |
| 当前远程正式版修复内容 | [v0.1.5](release-v0.1.5.md) |

根 [README](../README.md) 介绍软件，项目采用已有 [GPLv3](../LICENSE) 许可证。[第三方声明](../THIRD_PARTY_NOTICES.md) 随完整包发布；[覆盖更新说明](../tools/Publish-HotUpdate.README.md) 由打包脚本读取。分析用第三方二进制、账号库、日志、开发包均不进入 Git。

当前只保留 v0.1.5 发行说明；旧版发行内容在 [GitHub Releases](https://github.com/Derawaze/bqtj/releases) 与 Git 历史查阅。已废弃工具不列为当前操作入口，仍有效的诊断源码与结论保留。
