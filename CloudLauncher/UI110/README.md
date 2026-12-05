# 110CN 云服登录器

正式包只包含 `DNF110CloudLauncher.exe`。登录器通过原生 TCLS 共享内存启动客户端，不注入巴卡尔结算组件，不要求 `DNF110BakalCompletion.dll` 或 `BakalCompletion/QuickTestLoader110.exe`，不修改 DNF.exe、电影、翻牌界面或 PVF。

巴卡尔结局由服务端原生流程推进：任意成员确认跳过则全团跳过，电影、回营、翻牌和竞拍由服务端管理期限。客户端完成回报不是推进条件。新登录器会清除子进程继承的旧 `QT110_BAKAL_CLOUD` 和 `QT110_BAKAL_FLIP_TEST` 标记。

## 构建与验证

从仓库根运行 `CloudLauncher/Build-110CN-Launcher.ps1 -ClientAssets <现有七张登录器素材PNG目录> -OutputDirectory <新输出目录>`。无需先编译测试插件。素材沿用原登录器，不作为游戏资源提交。

发布包可执行 `DNF110CloudLauncher.exe --self-test`，验证共享内存布局、子进程环境、更新配置与 ACE 隔离还原；不会启动游戏。游戏内登录、电影、翻牌和竞拍另行验收。

## 从旧注入版迁移

新登录器必须与支持原生期限推进的服务端配套发布。旧的事件驱动服务端仍可能等待组件回报，不能只换一侧。

1. 发布原生结局服务端，确认配置采用原生期限推进。
2. 从对应云服资源更新清单删除 `DNF110BakalCompletion.dll` 条目，保留其他资源及 PVF 差分；重新生成清单版本与摘要，避免旧组件被下载回来。
3. 退出游戏及旧登录器，备份旧登录器后，用新包中的 `DNF110CloudLauncher.exe` 替换。不要将运行中的登录器本体加入资源替换事务。
4. 将客户端根目录的 `DNF110BakalCompletion.dll`、登录器同目录下的 `BakalCompletion/QuickTestLoader110.exe` 移到客户端目录外的备份目录。只处理这两个旧组件，保留日志、常规测试插件、GameLoader.exe、DNF.exe 和 PVF。
5. 从新登录器重新进入游戏，验证通关衔接。已加载到旧进程中的 DLL 必须在退出游戏后才不再驻留，移动磁盘文件不能代替重启客户端。

不要在旧登录器仍在使用时单独删除组件，它有强制校验，会导致无法启动。暂停部署期间只生成候选包，不执行上述线上迁移。
