# 内置 Python 运行时（Windows 打包用）

- 文件：`python-3.13.17-embed-amd64.zip`
- 来源：<https://www.python.org/ftp/python/3.13.17/python-3.13.17-embed-amd64.zip>
- 版本：Python 3.13.17（Windows embeddable package，64-bit）
- SHA256：`9e35319bffedab8b36ad44d8f377cb4f1733bcec257a0b6d04d94f01486ddb38`
- 许可证：`python/LICENSE.txt`（随包解压，Python Software Foundation License）

`Server\打包.ps1` 会校验 SHA256，然后把该 zip 解压到：
`发布\BallArenaServer\runtime\python\`（最终生成 `runtime\python\python.exe`）。

服务端解析顺序：

1. `ai.python` 显式写成路径或 `python3` 时，先尊重配置；
2. `ai.python` 为默认值 `python`（或为空）时，优先使用发布包内置的 `runtime\python\python.exe`；
3. 内置运行时缺失或不可用时，再尝试系统的 `python` / `python3` / `py`。

因此 Windows 服务器主机不需要预装 Python。Linux 发布包不包含该运行时，仍依赖服务器上的 Python 3。

升级 Python 版本时需要同步修改：

- 本目录的 zip 文件名与 SHA256（本文件）；
- `Server\打包.ps1` 里的 `$embeddedPythonZip` 与 `$embeddedPythonSha256`；
- 重新打包后跑一局，确认启动日志出现 `外部 AI：已启用；Python = ...（...，发布包内置）`。
