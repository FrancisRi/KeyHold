# 更新记录

## 0.7.1 — 2026-12-31 预发布

**游戏退出后的鼠标清理**　KeyHold 启动暂停时不安装鼠标钩子。启用宏、单击录点或录入预设按键时按需安装。游戏失焦、退出或暂停后，处理完待释放的输入和已拦截的鼠标抬起事件就卸载钩子。修复丢失抬起事件后，下一次桌面点击可能被拦截的问题。F6、F8、F12 全局快捷键仍可用。

**输入诊断**　新增 `MouseHook attached` 和 `MouseHook detached` 记录。默认关闭，可在暂停时手动开关，仅本次运行生效。

**安装与复测**　退出旧版，将 `KeyHold-v0.7.1-win-x64.zip` 完整解压到新目录，运行 `KeyHold.exe`。保留原有配置，原生接口仍为 ABI 9。请让游戏先退出，保持 KeyHold 在托盘运行，检查桌面和其他窗口的单击、右键与拖动。「只能点击任务栏」的完整现象仍需实机验证。

**English** · KeyHold now installs the mouse hook on demand and removes it after pending releases and intercepted button pairs finish. A missed button-up no longer causes the next desktop click to inherit the old interception. Optional diagnostics log hook attachment and removal and remain off by default. Extract the full ZIP into a new folder. Please test desktop clicks and dragging after closing the game with KeyHold still running.

## 0.7.0 — 2026-12-28 预发布，2026-12-29 正式发布

**更新提醒**　正式版沿用通过实机测试的 ABI 9 程序。本次重新打包只更新了文档，压缩包的 SHA-256 随之变化。已安装 ABI 9 的用户无需重新安装。使用首版 v0.7.0（ABI 8）的用户请重新下载并整包解压到新目录，避免混用新旧 EXE 和 DLL。个人配置沿用原目录。

**原生输入诊断**　默认关闭。暂停后点「输入诊断」开启，复现问题后暂停并导出。本次运行最多保留最近 4,096 条宏和控制事件，含动作时序、接管、释放、跳过原因和系统提交结果。关闭或退出即清空内存记录。双 Esc 的默认 50 毫秒间隔保持不变。

**审计修复**　切换语言后保留手动暂停与急停状态。窗口变化期间重新核对进程、客户区及稳定时间。恢复配置失败时保持暂停，防止误导入预设。自动启用失败不抢焦点，保留错误提示音。选牌前检查手牌区域和遮挡，录点时放行其他程序及标题栏的点击。

**游戏前台自动启停**　宏仅在 `BlueArchive.exe` 位于前台时运行。配置就绪后切入游戏自动启用，切出立即暂停并释放输入。手动暂停或急停后，回到游戏按 F8 恢复。

**窗口移动和分辨率变化**　F6、单击录制、候选点、个性化动作、固定点位、点击后回位和手牌校准都支持客户区百分比。窗口移动、缩放或全屏分辨率变化时会取消当前动作，窗口稳定后自动重新计算落点。若游戏出现黑边或界面重排，请复核目标位置。

**旧配置迁移**　v1～v3 配置仍可读取，整数坐标继续按桌面像素执行。先恢复原窗口位置和大小，在游戏内按 F6，再回到主窗口点「转换旧坐标」。核对后另存一份。旧版程序无法读取含百分比坐标的 v4 配置。

**安装与验证**　退出旧版，将 `KeyHold-v0.7.0-win-x64.zip` 完整解压到新目录，运行 `KeyHold.exe`。请勿混用旧版 DLL。离线指南和示例随包提供。本版通过 97 项 Rust 常规测试、2 项可选测试和 1,983 项 C# 检查。实机测试中未发现功能异常。独占全屏和跨屏 DPI 切换的表现仍需在各自环境中确认。

**English** · The repackaged ZIP updates only the documentation. Its SHA-256 checksum changed, while the ABI 9 binaries remain identical. The stable release adds opt-in, in-memory input diagnostics and fixes pause, focus, profile recovery and recording issues. Please download the full ZIP again if you installed the original ABI 8 build. KeyHold limits macros to the foreground Blue Archive window. New points and hand calibration follow the game client area across moves and resolution changes. Restore the original window layout, press F6 in the game, then choose **Convert pixels** and save a copy. Keep the original profile for v0.6.1. Extract the complete Windows x64 ZIP into a new folder.

## 0.6.1 — 2026-12-26 发布，2026-12-28 更新

**连点中换键、暂停和急停**　修复了后台正在发送选牌输入时，偶尔漏掉下一次按键的问题。此时按下另一技能键可接管连点，松开后立即重按同一键也会开始新一轮。F6、F8、F12 和自定义急停会取消尚未发出的点击。开启拦截时，首次按下、长按重复和松开沿用同一次拦截决定。

**技能连点松键修复**　如果你已下载过 0.6.1，请重新下载本页的 Windows x64 压缩包。连点保持选牌后立即点击，再等 16 ms 进入下一轮。

**新版默认预设**　按 `Q W E T Y` 单次选牌，按住 `1 2 3 5 6` 连点，按 `A S D F G` 暂停开牌。每组依次对应技能 1～5，五项全部启用。暂停开牌从 Esc 到选牌、选牌到点击、点击到 Esc 分别等 10、7、7 ms。升级会保留已保存的设置。要使用新版默认值，可先导出备份，在「预设按键」中恢复全部按键，再选择「暂停开牌」恢复默认间隔，确认并保存当前配置。

- 修复长按技能连点期间，后台发送输入时收到的松键可能被漏掉、导致持续出牌的问题。选牌和点击之间收到松键或 F12 时，跳过尚未发出的点击。快速换键后，松开旧键不会停止新技能。
- 关闭「拦截宏按键」时，后台会复核循环触发键的状态，连续两次检测到已松开就停止对应循环。开启拦截时仍以实体按键事件为准，支持同键连点。

**其他修复**　此版本还修复了代码审计发现的 10 项问题。主程序和 Rust 后台接口已同步升级至 ABI 6，请勿混用新旧 EXE 与 DLL。

- F12 可取消仍在排队的录制请求。普通录键限时 15 秒，切换配置或目标行会取消。编辑配置会取消启动倒计时。
- 「录到本行」遇到空行或等待期间修改过的行，会把坐标保留为候选点。选中目标行后点「带入本行」，按提示绑键，再保存配置。
- 实体左键按住时跳过模拟鼠标操作，避免打断拖动。开启失焦暂停后，切换窗口再松键不会把光标移回原位。
- BAauto 预设导入支持 `16.0` 这类整数值和缺少回位间隔的旧文件。共用间隔无效时会提示先修正，再切换到独立时序。
- 从源码启动时，`Start.cmd` 会先增量构建，成功后才会启动程序。

**验证**　Windows x64 构建通过 1,949 项自动化测试和检查。实际游戏复测中，松键后持续出牌的问题未再出现。

**快速切牌**　默认按住 `1` 时可以直接按 `2` 切换技能。松开旧键不会打断新技能。按键重叠不再引发占用弹窗或暂停，未拦截的实体按键由玩家松开。

**同键触发**　前 3 个连点键默认直接触发同号技能。请保持「拦截宏按键」开启。

**预设时序**　选中「技能连点 1」后，可分别调整选牌到点击、点击到下一轮的等待时间。只调这一项时先勾选「仅本项独立时序」。暂停开牌、鼠标连点和快慢卡帧也可调整。应用后请保存当前配置。独立间隔随主配置 JSON 保存，BAauto v2 文件只包含共用间隔。

**深色模式**　时序、校准、预设和个性化输入框改用细圆角边框，优化焦点提示和只读数值的对比度。

**安装与指南**　Windows 11 x64 用户请完整解压 `KeyHold-v0.6.1-win-x64.zip` 到新文件夹，退出旧版后运行 `KeyHold.exe`。启动时默认暂停，沿用原配置目录。双击同目录的 `KeyHold 功能与使用指南.html` 可离线查看新版截图、时序示例和 F6 取点步骤。真实输入效果和独占全屏兼容性请在目标应用中确认。

**English** · The December 28 update fixes missed skill switches, pause and stop shortcuts during skill repeat. The worker now pairs each intercepted press with its repeats and release, including very short taps. Download the ZIP again if you installed v0.6.1 before this fix. For skills 1–5, the new defaults are `Q W E T Y` to select, `1 2 3 5 6` to repeat and `A S D F G` to play from pause. Repeat gaps remain 0 / 16 ms. Play from pause now uses 10 / 7 / 7 ms. Existing settings are preserved. This version also addresses ten audit findings, including stale capture requests, interrupted mouse drags, cursor movement after focus loss and compatibility with older BAauto timing files. Exit the old version and extract the entire Windows x64 ZIP to a fresh folder. Keep the EXE and ABI 6 worker DLL together. Existing profiles are retained. The Chinese offline guide is included.

## 0.6.0 — 2026-12-15 发布，2026-12-23 更新

**F6 快速取点**　把光标移到目标位置，按一次 F6 记录一个候选点，无需鼠标点击。可连续记录多个位置。Ctrl+F10 是可改键的备用快捷键。手牌校准和个性化动作取点仍直接回填。

**直接在宏列表导入**　在目标行的「候选点位」列点「导入 ▾」，按编号和坐标选点。空行会提示绑定按键，已有按键的行只更新坐标。仍可用「＋ 录制」和「录到本行」单击取点。

**离线指南**　请重新下载同名 ZIP 并完整解压到新目录。双击 `KeyHold 功能与使用指南.html`，第 5 节提供取点步骤及新版截图。轻量版使用 WinForms 和系统的 .NET Framework 4.8，保留原配置和语言、声音偏好。

**许可更新**　自提交 `603b9b6` 起，KeyHold 的原创代码和文档改用 [MIT + NO CLAUDE License (MITNC-1.0)](https://github.com/FrancisRi/KeyHold/blob/603b9b6454fb197ee9bd3731775bae8796f0deb6/LICENSE)。此前发布的文件和第三方组件保留原许可。

**升级前请注意**　23 项 BAauto 预设默认启用，包括鼠标右键连点和侧键操作。与预设冲突的自定义行会标红并跳过，原数据保留。要沿用旧键位，请在按 F8 前取消「启用战斗预设」并保存当前配置，或在「预设按键」里单独改键。

- 新增最速出牌、技能连点、固定点位、点击后回位、卡帧暂停、暂停开牌与手牌定点，支持校准 3 格或 5 格手牌。
- 在「启动前确认 · 时序」中按刷新率、游戏帧率和垂直同步设置最速出牌的四个阶段，也可直接填写各动作间隔。
- 支持组合键、鼠标按键、精确匹配修饰键及 BAauto v2 预设文件导入导出。Ctrl+F9 紧急停止，Ctrl+F10 录制点位。F6、F8、F12 继续保留。

Windows 11 x64 用户请下载 `KeyHold-v0.6.0-win-x64.zip`，完整解压到新目录后运行 `KeyHold.exe`。程序默认暂停，沿用原配置目录。本版更新了 Rust 后台接口，请同时更新程序和 DLL。真实键鼠输入和独占全屏兼容性需在目标应用中验证。

**December 23 update** · Press F6 or Ctrl+F10 to record the cursor position without clicking. Choose **Import** in the target row’s **Candidates** column. Hand calibration and action capture still receive coordinates directly. The updated offline guide is included in the ZIP. This build includes the MITNC-1.0 license update from commit `603b9b6`.

**English** · KeyHold v0.6.0 adds battle macros, three- and five-slot hand calibration, configurable timing and faster settings dialogs. All 23 BAauto presets are enabled by default, including right-click repeat and mouse side buttons. Conflicting custom rows are highlighted and skipped. To keep an older layout, clear **Enable battle presets** and save the profile before pressing F8. Ctrl+F9 stops macros and Ctrl+F10 records a point. Extract the complete Windows 11 x64 ZIP into a new folder and run `KeyHold.exe`. KeyHold starts paused.

## 0.5.0 — 2026-11-26

- 主窗口迁移到 WinUI 3。配置、键位映射和运行控制分区排布，使用 WinUI 默认圆角按钮、Mica 背景和带系统窗口按钮的标题栏。
- 保留 Rust 宏引擎和个性化编辑器。现有 v1/v2 JSON、配置目录和语言、声音偏好可继续使用。
- Windows 11 x64 便携包随附 .NET 8、Windows App SDK 和 Rust 后台。解压整个 ZIP 后运行 `KeyHold.exe`，程序默认暂停。

验证了 24 项 Rust 测试、911 项 C# 检查，以及本机的暂停启动、15 行键位、JSON 导入导出和托盘恢复。真实键鼠输出与独占全屏仍需在目标应用中验证。

English: The main window now uses WinUI 3, with rounded controls, a Mica backdrop and system caption buttons. Existing JSON profiles and preferences remain compatible. Extract the complete Windows 11 x64 portable ZIP and run `KeyHold.exe`. The package includes its runtimes and always starts paused.

## 0.4.0 — 2026-11-12

- Windows x64 版本改用 Rust 执行宏状态机、低级键盘钩子、延迟调度和输入释放，保留 WinForms 界面及现有 JSON 配置。
- Rust 主动向界面投递后台事件。暂停时按需唤醒，托盘驻留时停止界面轮询，启用且空闲时优先处理 Windows 前台通知。
- 支持高分辨率定时器以减少短间隔的唤醒偏差。新建动作时长和间隔均默认 40 ms，已保存的自定义值照常读取。
- Windows x64 便携包随附 `keyhold_worker.dll`，请完整解压。Rust 工具链仅用于源码构建，构建不依赖外部 crate。

验证：24 项 Rust 测试、911 项 C# 检查通过。独占全屏和目标应用的实际输入识别需要在目标环境验证。

English: Added a native Rust worker for macro execution and input, event-driven UI notifications, foreground notifications to reduce idle polling, and high-resolution scheduling. The Windows x64 ZIP includes the required DLL. New durations and gaps default to 40 ms; existing profiles retain saved timings.

## 0.3.0 — 2026-10-19

- 新增默认开启的状态提示音：成功启用为上行双音，暂停为下行双音，紧急停止及错误分别为不同的三短音。
- 增加“状态提示音”开关和循环试听按钮，偏好独立保存，不修改宏配置；试听不会启用宏。
- 仅依据后台线程确认结果提示，合并同一批次的快速启停状态，并忽略停止后过期的启用回执；F8/F12 自动连发不重复响。
- 在界面线程异步播放内存 WAV，不在钩子或宏工作线程播放音频、等待或读写偏好；新提示替换旧提示，关闭或退出时停止播放并清理缓冲区。
- 扩展假音频、状态回执、WAV 格式和偏好保存测试；保留 v0.2.1 的局部双缓冲与恢复绘制修复。

验证：291 项核心/序列、32 项后台线程、572 项界面检查通过（共 895 项）。本机 Windows 音频接口接受四种短音，首次调用耗时 6ms、其余为 0ms，快速替换、停止和重复释放通过。用户随后反馈提示音经过实机测试正常；该结果限于当前实测环境，其他输出设备、音量及独占音频场景仍需分别确认。

English: Added confirmed state sound cues, persistent mute and safe audition, with no input-hook audio work and regression coverage for failed/canceled starts and rapid state changes.

## 0.2.1 — 2026-10-19

- 优化录入按键、切换到全屏程序后返回配置窗口时的鼠标悬停绘制。
- 移除窗口级 WS_EX_COMPOSITED，为布局容器和表格分别启用双缓冲，避免原生子窗口与整窗合成相互影响。
- 按键、配置和语言下拉框在 WM_PAINT 内一次完成缓冲绘制，不再先绘制原生外观后直接覆盖屏幕；保留原生选择、滚动和键盘操作。
- 为布局、标签和按钮使用明确的主题背景，减少透明背景触发的父控件重绘；隐藏窗口时暂停鼠标坐标显示更新，坐标不变时跳过更新。
- 新增按键选择后最小化/恢复、背景擦除、连续悬停及桌面尺寸变化的回归检查；扩展可选桌面帧采样，覆盖全屏窗口遮挡后恢复。

验证：246 项核心/序列、20 项后台线程、536 项界面检查通过（共 802 项）；24 次启动/恢复、716 帧桌面采样通过，深色窗口未检测到大面积白闪。全屏遮挡测试使用无边框测试窗口，不代表已验证目标应用的独占全屏或显示模式切换。滚动条实机拖动测试因测试窗口未取得前台而中止，未发送拖动。

English: Replaced whole-window composition with local double buffering, made dropdown face painting atomic, reduced background repaints, and added restore/hover regression coverage.

## 0.2.0 — 2026-10-19

- 新增 English / 简体中文切换，首次按系统语言选择，之后记住手动选择。
- 翻译主界面、每键个性化设置、托盘、运行提示、取点和配置校验错误。
- 切换语言先暂停，处理未保存的配置后重新打开窗口，保持默认暂停。
- 英文使用 Segoe UI，按文字宽度调整按钮；保留用户配置名称、备注及 JSON 动作标识。
- 新增英文 README、语言偏好与跨语言配置测试，完整界面测试在两种语言下执行。
- 修复本机用户目录拒绝替换语言文件、导致第二次切换报“对路径的访问被拒绝”的问题；偏好文件采用直接写入。
- 修复语言下拉框底边被顶部自动布局裁切的问题，补充两种语言、最小窗口及放大字号的完整边界检查。

验证：246 项核心/序列、20 项后台线程、512 项界面检查通过（共 778 项）；目标应用真实输入等手动验证边界不变。

English: Added English UI with a persistent language selector, localized status and validation messages, English documentation, and bilingual layout/profile regression coverage.

## 0.1.0 — 2026-10-19

首次公开源码版本，采用 MIT License。

- 每组最多 15 个单键宏，支持命名配置与 JSON 导入/导出。
- 持续按住与新键接管；接管时保持左键，只移动坐标。
- 每键前置、后置动作：键盘点按、坐标点击和移动，独立设置时长与间隔。
- 短按完成有限动作序列，支持新键接管、暂停及 F12 中止。
- Windows 11 原生窗口和深浅主题、圆角控件、原生深色滚动条及启动合成缓冲。
- 启动默认暂停，提供 F6 取点、F8 启停、F12 紧急停止及系统托盘。

验证：229 项核心/序列、16 项后台线程、151 项界面检查通过。目标应用真实输入、其他系统及多显示器/DPI 场景仍需实机确认，详见使用说明。
