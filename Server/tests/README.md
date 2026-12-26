# 本地联机回归测试

从 Arena 根目录执行。使用 Python 3，Windows 发行目录与 Arena 并列。

```powershell
python Server/tests/test_empty_match.py ../Windows/Server/bin/BallArena.Server.exe
python Server/tests/check_client.py ../Windows ../../work
```

第一条命令用临时配置和回环端口启动真实服务端，依次验证多人退出、中途加入、再次开局、关闭开关、热重载、超时、胜负结算和观战。第二条需要图形桌面、空闲的 19671 和 19672 端口、客户端已保存的非空昵称和本地 tide-pack。它启动正式客户端并以 `--lobby-check` 驱动界面。客户端会记住本次连接地址。日志与退出、重连截图保存在第二个参数指定的测试目录。脚本只管理自己启动的进程。
