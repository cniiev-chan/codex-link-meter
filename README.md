# Codex 网络助手 · Codex Link Meter

**网页能打开，延迟也很低，为什么 Codex 还在转圈？**

我最初写了个握手计时器。后来遇到两件事。换台电脑，一个能测通的代理端口，Codex 可能根本没用。即使测对了线路，十次小请求全成功，一条进行中的对话也可能刚刚断过。

于是这个工具开始同时观察三件事。**Codex 连到了哪里、小请求慢在哪一步、真实对话最近有没有重试。** 如果问题出在本机代理配置，可以先验证再修复，也可以撤销。

**[下载 Windows 单文件 EXE](https://github.com/cniiev-chan/codex-link-meter/raw/refs/heads/main/download/CodexLinkMeter.exe)**　·　[实现原理](docs/design.md)　·　[参与改进](CONTRIBUTING.md)　·　[非商业许可](LICENSE)

Windows 10 / 11 · .NET Framework 4.8 · v2.2.1 · 无需安装 · 无需给工具另配 API Key

> 个人项目，与 OpenAI 无隶属关系。**限非商业用途，商业使用须另行获得授权。** [查看完整许可条款](https://polyformproject.org/licenses/noncommercial/1.0.0)

![示意图。小请求连续达标，但有一组对话在重试后未见新输出。所有数据均为模拟值，线路身份信息已遮挡。](docs/preview.png)

*示意图使用模拟数据。图中 156 ms 是一次 TLS 握手耗时。红色提示来自对话事件，说明重试之后还没看到该组对话的新输出。这两项可以同时成立。*

## 第一次用

1. 打开平时的代理软件和 Codex，双击 **CodexLinkMeter.exe**。默认开启「跟随 Codex」，启动测速不会改配置。
2. 在 Codex 发一句短消息，观察顶部的线路依据和「Codex 近 10 分钟」。看不到匹配证据时会显示「未确认」。
3. 怀疑代理端口已经失效时，先保存进行中的任务，点 **一键修复**。工具会验证端口、调用 Codex 内置诊断、备份配置并复检。多个代理程序都能用时，可以点「按软件选」指定一个。
4. 如果提示已保存，完整退出并重新打开 Codex，先发一条短消息，再观察几分钟的任务。若效果变差，点 **一键还原**，重新打开 Codex。

<details>
<summary>下载校验与系统要求</summary>

发布的 EXE 未做代码签名。可用 PowerShell 校验下载文件。

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath .\CodexLinkMeter.exe
```

版本 2.2.1 的 SHA-256 为 `1ACBF552121135CBAF981CD9BA804FEA120C142DD2B3CEFE82AE8BC8881E5252`。

仅测速可以独立运行。要使用一键修复，需要本机已存在 Codex 配置目录，以及工具能识别的 OpenAI 签名后端、系统代理功能和 `doctor` 命令。没有可读日志时，界面仍能展示小请求数据。

</details>

## 先看哪一行

| 看到的现象 | 能得出什么结论 | 建议 |
| --- | --- | --- |
| 线路未确认，测速正常 | 一条候选线路能访问目标 | 在 Codex 发一条消息，等下轮核对 |
| 建连失败或代理要求认证 | 本机端口、协议或认证有问题 | 确认代理程序正在运行，检查是否换了端口 |
| 握手很快，首字节很慢 | TLS 已经建立，等响应花了更多时间 | 观察连续样本，避免凭一次峰值换节点 |
| HTTP 200，但对话反复重试 | 测试请求通过，真实会话仍可能中断 | 看重试后有无输出，以及内置诊断给出的 WebSocket 结果 |
| 诊断通过，长任务仍卡住 | 短时连通性不足以判定长任务健康 | 保留脱敏结果并查看 [OpenAI 服务状态](https://status.openai.com/) |

## 点修复会改什么

| 文件 | 修复范围 |
| --- | --- |
| `.env` | 在确认可用的本机代理上写入 HTTP_PROXY、HTTPS_PROXY 和小写形式，更新已有的 ALL_PROXY，保留原有绕过规则并补齐本机地址 |
| `config.toml` | 在 `[features]` 下设置 `respect_system_proxy = true`，不重复创建已有段落 |

默认目录为 `%USERPROFILE%\.codex`，支持本地自定义 `CODEX_HOME`。仅有系统网络、没有可验证代理端口时，不凭空写入端口。遇到远程代理、认证配置、复杂语法或无法安全合并的文件改动，工具会停止并提示。

工具不会改 Windows 系统代理、VPN 节点、分流规则、DNS、防火墙、证书或模型设置，也不会自动结束 Codex。重复修复保留首次修改前的还原记录。工具会保护后续编辑，冲突时需要人工核对。

## 原理与隐私

- **找线路**　匹配 Windows 已建立的 TCP 连接与本机监听进程，结合域名解析、网卡和代理设置。无需预先知道 VPN 品牌或 TUN 模式。
- **测耗时**　正常运行约每 5 秒发一次轻量请求，分开记录建连、TLS 和首字节，另行统计出口变化。暂停测速可停止采样。
- **看对话**　只读查询本机 Codex 日志数据库，按会话汇总近 10 分钟事件。复制结果只提供指标和摘要，不附上对话原文、代理地址或出口 IP。
- **验证修复**　调用本机 `codex doctor` 验证 HTTP 和支持版本的 WebSocket 握手。工具不需要额外的 AI 服务。内置诊断可能使用 Codex 已有登录状态。
- **本地保存**　还原记录用 Windows 当前用户的数据保护功能加密，位于 `%LOCALAPPDATA%\CodexLinkMeter`。不要分享该目录、真实配置或原始日志。工具没有自建上报服务。

[阅读实现原理、验证方法与已知限制 →](docs/design.md)

## 从源码构建

在支持运行脚本的 Windows PowerShell 环境中执行以下命令。

```powershell
.\build.ps1
.\test.ps1
```

生成的程序位于项目根目录。仓库内的 [download](download/) 存放发布版本。离线测试在临时配置目录中执行。联网自检可运行 `CodexLinkMeter.exe --check`，10 次小请求全部通过时返回退出码 0。

## 许可

Copyright © 2026 cniiev-chan。源码与发布程序采用 [PolyForm Noncommercial 1.0.0](https://polyformproject.org/licenses/noncommercial/1.0.0)。在许可范围内可用于非商业用途、修改和分享，分发时请附带许可条款或许可网址。商业用途须事先取得另行授权。
