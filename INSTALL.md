# DSH Skydive · Windows 0.8.31 本地测试包

这是 DSH 桌面插件，供本机安装测试。未提交插件市场。公开分发之前需核对第三方语音模型、运行库授权和随附声明。

1. 在 Windows x64 上安装并运行一次 DeepSeek Harness 桌面版。插件默认使用 DSH 中的 opencode / deepseek-v4.1-flash，可在设置中选择其他可用模型。
2. 安装 64 位 Python 3.14 和 NumPy。可在终端运行 `py -3.14 -m pip install numpy`。建议使用 PowerShell 7。
3. 把压缩包完整解压到长期保留且可写的目录。打开该目录的 PowerShell，先运行 `.\setup-windows.ps1 -CheckOnly`。需要手动指定解释器时加 `-PythonPath 'D:\Python314\python.exe'`。
4. 首次安装运行 `.\setup-windows.ps1`。已有本插件时改用 `.\setup-windows.ps1 -Upgrade`。脚本不会关闭 DSH。保存正在进行的工作后正常退出并重新打开 DSH，从侧边栏打开 Skydive。

主程序与界面装在用户目录下的 .dsh/plugins/dsh-skydive。离线语音资源仍从解压目录读取，请勿移动或删除该目录。升级时请使用新的解压目录，保留上一版资源以备回退。需要回退时，在新版目录下运行 `.\deploy.ps1 -Rollback`，仅适用于已有可验证旧版本的升级。

连续语音需要手动确认开启。转写在本机进行，任务和界面信息按设置提交给 DSH 已配置的模型。敏感操作前核对确认提示。首次使用建议先在测试窗口中试用。
