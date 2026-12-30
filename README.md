# 百川汇

百川汇是基于 WPF 和 Microsoft Edge WebView2 的 Windows 多平台、多店铺桌面工作台。当前版本为 **0.2.2**；此前 0.1.19 等编号为内部开发记录。

## 项目解决什么问题

经营多个平台或同平台多个店铺时，反复登录、切换浏览器窗口和辨认账号容易打断工作。百川汇把商家后台集中到一个窗口，以固定店铺 ID 分配独立浏览器资料目录，便于区分店铺、切换页面并在正常关闭后尝试恢复原会话。

工作台展示的是各平台的官方商家网页。当前功能不包含跨平台订单汇总、商品批量发布、自动经营操作或经营报表导出；订单、商品等业务仍在对应平台页面中操作。

## 主要功能

| 功能 | 当前行为 |
| --- | --- |
| 多平台入口 | 内置拼多多、淘宝、京东、抖店、微信小店、快手小店、天猫、阿里巴巴（1688）八个平台入口 |
| 同平台多店隔离 | 每家店铺使用独立 WebView2 资料目录；同一店铺的新页面共享该店会话；重命名保留店铺 ID 和原资料目录 |
| 会话保存与恢复 | 页面加载后和运行中每 30 秒自动保存会话 Cookie 快照，正常关页和退出时再保存；恢复只补充缺失 Cookie，保留浏览器已有状态；快照由 Windows 当前用户加密保护 |
| 多标签浏览 | 顶部只显示当前店铺页面，记住各店最近页面；使用网页标题，子页面紧邻来源，关闭后返回来源；支持同店拖动、后退、前进、刷新和后台首页 |
| 店铺定位与整理 | 按店名或平台名称搜索、筛选已打开店铺，支持拖动排序、分组、组内置顶或置底 |
| 店铺辨识 | 平台 Logo、店名首字占位头像、本地图片头像，以及登录后自动识别并缓存平台已有头像 |
| 本地管理 | 重命名、复制店名、编辑备注和标记；删除店铺后可从「最近删除」恢复原 ID 及资料 |
| 可调区域 | 左右拖动分隔线调整店铺列表与后台区域，保存比例并在下次启动恢复 |
| 检查更新 | 帮助菜单手动检查正式 Release，支持版本/架构匹配、进度、取消、SHA256 校验及保存会话后原目录升级 |

登录、扫码和验证码由用户在官方页面完成。平台决定会话有效期，保存本地资料不保证永久免登录。头像同步依赖页面结构和来源规则，识别不到时保留原头像或占位头像。

八个平台入口均已在代码中配置；已有记录中的真实头像读取检查覆盖拼多多、淘宝、京东、抖店、微信小店和快手小店，**天猫和 1688 尚未完成真实登录验收**。模拟检查不等于所有平台真实账号验收，详见文末检查记录。

## 安装方法

### 安装桌面版

1. 在 [v0.2.2 Release](https://github.com/Yujay-Si/baichuan-store-workbench/releases/tag/v0.2.2) 按 CPU 架构下载安装包：x64 选择文件名含 `win-x64` 的 Setup.exe，ARM64 选择含 `win-arm64` 的 Setup.exe。
2. 运行安装向导。x64 包要求 Windows 10 1809 及以上，ARM64 包要求 Windows 11 及以上，默认安装到当前用户的 `%LOCALAPPDATA%\Programs\BaichuanStoreWorkbench`，提供开始菜单快捷方式和可选桌面快捷方式。
3. 安装包包含 .NET 8 运行时，无需单独安装 .NET。需要 Microsoft Edge WebView2 Runtime，缺失时由安装程序调用微软官方引导程序联网补齐，失败时会提示重试。
4. 从开始菜单打开「百川汇」，按下方步骤添加店铺并由本人完成平台登录。访问商家后台需要联网。

安装或卸载前，请从托盘菜单选择“完全退出”保存会话并结束程序。可以在 Windows「已安装的应用」中卸载。卸载保留 `%LOCALAPPDATA%\StoreWorkbench` 中的店铺资料，也不会卸载共享 WebView2 Runtime。安装程序尚未配置代码签名，Windows 可能提示未知发布者；Release 同时提供 `SHA256SUMS.txt` 校验文件。

本版提供可编辑的安装位置、浏览窗口“新建文件夹”、协议页默认同意，以及沿用现有目录的原位升级与失败恢复。已安装 v0.1.0 的用户先手动运行本版安装包，此后可通过「帮助 → 检查更新」获取新版。本轮本机曾使用的 0.2.3～0.2.7 是未公开的内部试用编号，统一发布为正式 v0.2.2；内部试用版用户需手动运行正式安装包，正式 v0.2.1 用户可正常检查更新。历史 v0.1.0 Release 和 Tag 保持不变；详见[安装位置与升级](docs/安装位置与升级.md)。

### 从源码构建安装包

需要 Windows、.NET SDK 8.0.428、Inno Setup 6.7.4 和网络连接。构建工具只在开发机使用，不是用户运行应用的额外依赖。项目目标框架为 `net8.0-windows10.0.17763.0`。

在项目根目录运行：

```powershell
./scripts/build-release.ps1 -Runtime win-x64
# ARM64 候选包必须在 ARM64 Windows 上验证后才能发布
./scripts/build-release.ps1 -Runtime win-arm64
```

如果 SDK 或编译器不在默认位置，可传入 `-DotnetPath` 和 `-InnoCompilerPath`。脚本会发布自包含应用、校验微软 WebView2 引导程序的数字签名、生成安装包与校验文件，输出至 `artifacts/releases/v0.2.2/<runtime>/`；其中 `app/百川汇.exe` 也可以在保留完整 app 目录时直接运行。

`artifacts/`、`work/` 和构建缓存已被 Git 忽略，不随源码提交。源码不需要配置数据库、模型 API 或代理服务。打包脚本见 [build-release.ps1](scripts/build-release.ps1)，安装规则见 [安装脚本](installer/baichuan-store-workbench.iss)。

已配置 Windows x64 与 Windows ARM64 原生 GitHub Actions 构建和安装验证。当前 WPF/WebView2 应用不支持 macOS 或 Linux，不提供 DMG、AppImage 或 DEB。系统边界、原生验证方式和迁移所需改造见 [平台支持说明](docs/platform-support.md)。

## 使用

1. 按安装方法启动程序。已有桌面「百川汇」快捷方式时，也可通过快捷方式打开。
2. 点击「添加店铺」，选择平台卡片并填写便于区分的名称。同平台的每家店各添加一次。
3. 点击「添加并登录」打开对应平台后台，按官方页面提示完成密码、扫码或验证码操作。已有店铺在左侧单击即可打开或切换后台；已打开的店铺继续该店上次使用的页面，长按拖动排序和右键管理仍保留。
4. 通过左侧搜索或「已打开」筛选定位店铺，右侧顶部只显示当前店铺的页面，并标明店名、平台和页面数量。按住顶部标签文字拖动，按插入位置提示松开即可调整顺序，按 Esc 取消；排序保留原网页，不重新加载。平台新开的网页紧邻来源页，标签显示网页实际标题；标题为空时使用“后台首页”或“功能页面”。点击标签右侧「×」保存会话并关闭该页；关闭当前子页面后回到来源页；来源已关闭时沿上级来源返回，或选择本店最近页面，最后再切换其他店铺。关闭未选中的标签时保留当前页面。“返回来源页”保留子页面，切换店铺直接点击左侧店铺列表。最近页面和来源关系仅在当前运行期间保留。关闭标签或退出工作台后，从店铺列表重新打开即可尝试继续使用原会话。
5. 新增店铺默认自动同步该店在平台上已有的头像，完成登录并进入后台后识别；识别不到时继续显示占位头像。也可在左侧店铺项上右键，选择「设置店铺头像」并选取本地图片。手动设置或恢复默认头像会暂停自动同步；可右键启用「自动同步店铺头像」或点击「立即同步店铺头像」。头像右下角显示该平台 Logo。未设置头像时使用店名首字，平台 Logo 始终显示。

6. 按住店铺卡片约 0.35 秒后移动鼠标，可拖动调整顺序；松开保存，按 Esc 取消。
7. 在店铺列表中右键「新建分组」。右键店铺选择「移至分组」，或拖到分组标题上归组；右键分组标题可重命名或移除，移除分组会保留其中店铺。

左右拖动店铺列表与后台之间的分隔线，可调整两侧区域大小。鼠标移到分隔线上会显示左右调整光标；分隔线获得键盘焦点后，也可用左右方向键调整。列表最小宽度为 234，后台最小宽度为 440（WPF 逻辑像素）。拖动松开后自动保存比例，下次启动恢复上次布局；收起再展开列表仍保留调整结果。布局保存在本地 `window-layout.json`，不影响店铺、分组或登录资料。

8. 右键店铺可快速打开/切换、刷新/返回首页、重命名、恢复默认头像、复制名称、编辑备注和标记、组内置顶/置底或关闭其全部页面。
9. 「删除店铺…」确认后移入最近删除；通过「文件 → 最近删除」或列表右键入口恢复，沿用原 ID、头像、分组、备注和浏览器资料。原分组已移除时归入未分组。

遇到登录页时，在对应店铺标签里重新验证。短时断网后可在该标签点击「刷新」。程序使用 WebView2 的正常浏览器存储，并关闭浏览器密码自动保存及通用自动填充；店铺清单不包含账户密码、验证码或 Cookie。

## 系统托盘

启动后在 Windows 通知区域显示百川汇图标。点击窗口右上角 ×、Alt+F4 或任务栏“关闭窗口”只收起窗口，现有店铺页面和后台会话保存继续运行。单击/双击托盘图标、右键“打开百川汇”，或再次启动程序，都可回到原窗口。最小化按钮仍最小化到任务栏。

需要结束程序时，右键托盘图标选择“完全退出”，或选择“文件 → 完全退出百川汇”；保存失败会保留程序并显示提示。正常升级会保存后真正退出，Windows 结束会话时不拦住关机或注销。系统强制结束时不保证最后一刻的会话 Cookie 快照，运行中检查点和浏览器正常存储继续保留。

图标可能位于任务栏右侧的“^”折叠菜单，显示位置由 Windows 管理。完全退出后图标消失，之后通过原程序入口启动。此功能不增加开机自启，不修改 Windows 图标可见性设置。

部署/验证脚本需要退出正在运行的程序时，调用 `scripts/close-workbench.ps1` 中的 `Stop-WorkbenchGracefully`；不要再把 `CloseMainWindow()` 当作完全退出。

## 输入输出示例

这是图形界面程序，以下示例中的「输入」是界面填写或操作，「输出」是可见结果与本地保存内容，不是业务数据接口或命令行参数。店名均为虚构示例。

### 示例一：添加同平台两家店铺

| 输入／操作 | 输出／结果 |
| --- | --- |
| 「添加店铺」→ 平台选「拼多多」→ 名称填「日用品一店」→「添加并登录」 | 左侧新增「日用品一店 · 拼多多」，打开拼多多商家后台网页，等待用户登录 |
| 再添加平台「拼多多」、名称「日用品二店」 | 新增第二家店及其后台页面，两家店分配不同 ID 和浏览器资料目录，可分别登录不同账号 |
| 将「日用品一店」重命名为「日用品旗舰店」 | 列表名称更新，原店铺 ID 和浏览器资料目录保持不变 |

例如首次添加后，`%LOCALAPPDATA%\StoreWorkbench\shops.json` 中的单条记录结构如下（ID 由程序随机生成；示例假设尚未识别或设置头像，不能直接作为导入文件）：

```json
{
  "Id": "b5d8c0f1-2a34-4e56-8901-23456789abcd",
  "Name": "日用品一店",
  "PlatformId": "pdd",
  "AvatarPath": null
}
```

实际文件的最外层为记录数组 `[...]`。上述示例对应的浏览器目录为 `Profiles/b5d8c0f12a344e56890123456789abcd/`，目录名使用去掉连字符的同一 ID。头像同步成功或手动设置后，`AvatarPath` 会更新为本地缓存图片路径。

### 示例二：搜索、分组与恢复

| 输入／操作 | 输出／结果 |
| --- | --- |
| 搜索框输入「拼多多」 | 列表显示名称或平台匹配该关键词的店铺；选择「已打开」时进一步限制为已有页面的店铺 |
| 新建分组「日用品」，将店铺移入该组 | 列表按分组显示；排序和分组写入本地 `sidebar-layout.json` |
| 删除店铺并确认，再在「文件 → 最近删除」恢复 | 店铺回到列表，沿用原 ID 和浏览器资料；原分组已移除时进入未分组 |
| 点击标签右侧「×」，随后重新打开该店铺 | 保存会话后关闭该页；重新打开时访问平台后台，登录是否仍有效由平台判定 |

### 示例三：无效店名

在添加或重命名窗口中输入空白名称并保存时，窗口提示：`请输入店铺名称。` 店名输入框最多允许 60 个字符，保存前会去除首尾空白；底层存储也校验名称长度为 1～60 个字符。

## 本地数据

- `%LOCALAPPDATA%\StoreWorkbench\shops.json` 保存店铺名称、平台和固定 ID。
- `%LOCALAPPDATA%\StoreWorkbench\Profiles\<店铺 ID>` 保存该店铺的 WebView2 数据。改名保留 ID。浏览器数据由运行时管理，这个目录可能包含有效登录状态，应随 Windows 用户数据保护。
- 各店铺资料目录中的 `session-cookies.bin` 为会话 Cookie 加密快照，使用 Windows 当前用户的数据保护机制；不要将资料目录作为可公开分享的文件，也不要假设复制到另一 Windows 用户后可以直接恢复登录。
- 会话恢复只补充浏览器缺失的 Cookie，不覆盖已有 Cookie，不延长持久 Cookie 的有效期；损坏的可选快照会记录错误并继续打开原浏览器资料。各资料目录的 `session-events.jsonl` 仅记录时间、保存/恢复动作、会话 Cookie 数量和错误类型，不记录 Cookie 名称、值、网址或账号；日志轮转保留当前文件及上一份。
- `%LOCALAPPDATA%\StoreWorkbench\sidebar-layout.json` 独立保存排序和分组，`.bak` 为上一次布局。不会迁移或改写店铺登录资料。
- `%LOCALAPPDATA%\StoreWorkbench\deleted-shops.json` 保存可恢复删除记录；`shop-details.json` 保存本地备注与标记。两者不含浏览器登录凭证，写入前一版保留 `.bak`。
- `%LOCALAPPDATA%\StoreWorkbench\avatar-sync.json` 保存用户的头像同步开关；自动头像按店铺 ID 缓存在 `Avatars/Auto`。
- 工作台以独立目录启动，可与其他应用并存。同一个数据目录一次由一个工作台实例打开。

可通过「文件 → 打开本地数据文件夹」定位这些文件。需要备份时先正常退出程序，再复制整个 `%LOCALAPPDATA%\StoreWorkbench`，完整保留清单、浏览器资料、头像和布局；`.bak` 只保留相关文件的上一版，不是完整工作区备份。

## 构建与验证

```powershell
dotnet publish src/StoreWorkbench/StoreWorkbench.csproj -c Release -o artifacts/百川汇-0.2.2 --source https://api.nuget.org/v3/index.json
dotnet build tests/SessionSmoke/SessionSmoke.csproj -c Release --source https://api.nuget.org/v3/index.json
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('workbench-smoke-' + [Guid]::NewGuid().ToString('N'))
$smoke = Resolve-Path tests/SessionSmoke/bin/Release/net8.0-windows10.0.17763.0/SessionSmoke.exe
& $smoke write $testRoot
& $smoke read $testRoot
& $smoke routes (Join-Path $testRoot 'routes')
& $smoke picker (Join-Path $testRoot 'picker')
& $smoke filtered (Join-Path $testRoot 'filtered')
& $smoke tabs (Join-Path $testRoot 'tabs')
& $smoke tabclose (Join-Path $testRoot 'tabclose')
& $smoke tray (Join-Path $testRoot 'tray')
& $smoke trayupdates (Join-Path $testRoot 'trayupdates')
& $smoke taborder (Join-Path $testRoot 'taborder')
& $smoke shoptabs (Join-Path $testRoot 'shoptabs')
& $smoke sessionrestore (Join-Path $testRoot 'sessionrestore')
& $smoke sessioncheckpoint (Join-Path $testRoot 'sessioncheckpoint')
# 以下两项必须使用同一个全新隔离目录；第一项直接退出测试进程，跳过正常关窗保存
& $smoke sessioncrashwrite (Join-Path $testRoot 'sessioncrash')
& $smoke sessioncrashread (Join-Path $testRoot 'sessioncrash')
```

烟测用环回网页模拟同平台两个账户，断言 Cookie 和 `localStorage` 彼此独立，并在关闭页面、重新启动进程后恢复。`routes` 会在临时浏览器目录中访问各平台公开入口。`tabs` 从工作台正常入口打开两个拼多多标签，来回切换并检查每一页都能渲染。真实验收时，逐家核对后台账号，再退出工作台启动一次。系统重启后的验收可在下一次正常重启时进行。

详见 [0.1.9 标题栏与菜单说明](docs/0.1.9-标题栏与菜单.md) 和 [0.1.10 Logo 接入与检查](docs/0.1.10-Logo接入与检查.md)。

品牌名称及版本更新见 [0.1.11 百川汇命名与检查](docs/0.1.11-百川汇命名与检查.md)。

名称统一检查见 [0.1.12 名称核查](docs/0.1.12-名称核查.md)。

EXE 中文命名、弹窗样式及数据兼容检查见 [0.1.14 弹窗样式与EXE改名](docs/0.1.14-弹窗样式与EXE改名.md)。

其余窗口与菜单样式统一见 [0.1.15 窗口与菜单风格统一](docs/0.1.15-窗口与菜单风格统一.md)。

店铺排序与分组见 [0.1.16 店铺排序与分组](docs/0.1.16-店铺排序与分组.md)。

右键快捷操作和可恢复删除见 [0.1.17 店铺快捷操作与最近删除](docs/0.1.17-店铺快捷操作与最近删除.md)。

新增店铺默认头像同步见 [0.1.18 新增店铺头像自动同步](docs/0.1.18-新增店铺头像自动同步.md)。

标签右侧关闭按钮见 [0.1.19 标签页关闭按钮](docs/0.1.19-标签页关闭按钮.md)。

## 许可证与第三方资源

**0.2.0** 的使用及附件规范见 [桌面检查更新与发布规范](docs/桌面检查更新与发布规范.md)，开发阶段测试范围及未验证事项见 [桌面更新验收报告](docs/桌面更新验收报告.md)。正式安装包的逐架构验证记录和校验值见 [v0.2.0 Release](https://github.com/Yujay-Si/baichuan-store-workbench/releases/tag/v0.2.0) 附件。

**0.2.1** 改进会话自动保存与恢复，左侧单击即可打开或切换后台，顶部标签支持拖动排序。发布功能和边界见 [v0.2.1 说明](docs/releases/v0.2.1.md)，逐架构验证和校验文件随 [v0.2.1 Release](https://github.com/Yujay-Si/baichuan-store-workbench/releases/tag/v0.2.1) 提供。

项目代码使用 [MIT License](LICENSE)。平台名称、Logo 及第三方资源的权利归原权利人，本项目的 MIT 声明不授予这些素材的第三方权利。平台图片来源记录见 [sources.json](src/StoreWorkbench/Assets/Platforms/sources.json)，公开分发前仍需核对适用的使用许可。

`docs/` 中保留历史版本说明和验收结论；文中 `work/` 路径对应的原始截图、浏览器资料和运行记录已在项目之外归档，不随源码公开。公开安装版的发布说明见 [v0.1.0](docs/releases/v0.1.0.md)；此前内部版本的验证结论不等于所有平台在本版均完成真实账号验收。

**0.2.2** 整合店铺页面归组、来源页返回、悬停提示修复、简洁界面与系统托盘常驻。功能、下载和边界见 [v0.2.2 说明](docs/releases/v0.2.2.md)，内部试用编号说明见 [本轮迭代记录](docs/development/2026-12-30-local-iterations.md)。
