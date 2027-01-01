# 开发文档

## 1. 目标与边界

一个独立 Dalamud 插件，用来管理「其他插件」的开启/关闭与分组：

- 扫描已安装插件（来自 Dalamud `PluginManager.InstalledPlugins`，含开发插件，是 Dalamud 认为已安装的权威集合）。
- 单独的开关，状态持久化（与 Dalamud 插件安装器里勾选开关等效）。
- 常驻（全局唯一的常驻插件列表，始终开启、优先级最高）与情景模式（互斥集合），规则见 `README.md` 与 `Core\GroupPlanner.cs`。

不做：安装、卸载、更新、仓库管理。

## 2. 运行时调研（2026-12-30，针对本机国服运行时）

运行时位置：`%APPDATA%\XIVLauncherCN\addon\Hooks\26-12-29-01\Dalamud.dll`（与 `Hooks\dev\Dalamud.dll` 相同，Dalamud 10.0.1，API Level 15）。
源码快照 `D:\Projects\Dalamud\Dalamud` 是 2026-03 的上游代码，**与当前运行时内部实现已有差异**，因此以实际程序集为准：用 `ilspycmd -t <类型> <Dalamud.dll>` 反编译核对。

### 2.1 公开 API 不够用

- `IDalamudPluginInterface.InstalledPlugins`（`IExposedPlugin`）只读：有 `IsLoaded`、`Manifest` 等，但没有 `WorkingPluginId`、`PluginState`、持久化开关状态，也没有开启/关闭方法。
- 没有公开的插件开关/合集接口；只有聊天命令 `/xlenableplugin`、`/xldisableplugin`、`/xlenablecollection` 等。

### 2.2 当前运行时的实际模型（反编译结论）

- `Dalamud.Plugin.Internal.Profiles.ProfileManager`
  - `pluginStatesStore`（即配置里的 `DefaultProfile`）是**唯一的插件开关状态存储**：每个插件一条 `{InternalName, WorkingPluginId, IsEnabled}`。
  - `SavedProfiles` 是用户自定义「合集」，只是一组插件条目；启动时 `LoadProfilesFromConfigInitially` 会把它们归一化进状态存储并清掉合集自身的启用态。
  - `GetWantStateFast(Guid) : bool` —— 读取插件在状态存储中的开关。
  - `SetPluginEnabledStateAsync(Guid, string?, bool enabled, bool apply = false) : Task` —— 写入状态并 `QueueSave`；`apply=true` 时再调 `PluginManager.ApplyPluginRunningStateAsync`。
  - `ApplyProfileAsync(Profile, bool exclusive, string reason)` / `DeactivateProfileAsync(Profile, string reason)` —— 原生合集的应用/停用，会**重写**状态存储（exclusive 时把其他插件全部置 false）。
- `Dalamud.Plugin.Internal.PluginManager`
  - `IEnumerable<LocalPlugin> InstalledPlugins { get; }` —— 加锁返回列表副本，跨线程读取安全。
  - `Task<bool> ApplyPluginRunningStateAsync(LocalPlugin plugin, bool enable, PluginLoadReason reason, OperationHandle? handle = null, Guid? batchId = null, CancellationToken cancellationToken = default)` —— 真正的加载/卸载入口；由 `PluginOperationTracker` 保证同一插件不会并发操作，被他处占用时返回 `false`。
  - `apply=true` 的 `SetPluginEnabledStateAsync` 直接调用它，但**忽略返回值**，所以正式命令不用它来加载/卸载。
- `LocalPlugin`（`LocalDevPlugin` 继承它）成员：
  `EffectiveWorkingPluginId`、`InternalName`、`Name`、`IsLoaded`、`State`（`PluginState`）、`EffectiveVersion`、`IsDev`、`IsOutdated`、`IsBanned`、`IsOrphaned`、`IsDecommissioned`、`IsTesting`、`ApplicableForAutomaticLoads`、`Manifest`（`ILocalPluginManifest : IPluginManifest`）。
- 内部服务获取方式：`Dalamud.Service<T>.Get()`（`internal static class Service<T>`，泛型方法 `public static T Get()`）。反射路径：`typeof(IDalamudPluginInterface).Assembly.GetType("Dalamud.Service`1").MakeGenericType(服务类型).GetMethod("Get").Invoke(null, null)`。

### 2.2.1 插件图标（可选增强）

- `Dalamud.Interface.Internal.Windows.PluginImageCache`（`[ServiceManager.EarlyLoadedService]`，可用 `Service<PluginImageCache>.Get()` 取得）：
  - `bool TryGetIcon(LocalPlugin? plugin, IPluginManifest manifest, out IDalamudTextureWrap? iconTexture, out DateTime? loadedSince)` —— 首次调用会在后台下载清单 `IconUrl` 指向的图标（开发插件读 DLL 同目录下的 `images`），就绪前返回 null；与原生插件安装器共用同一份缓存与 LRU。
  - `IDalamudTextureWrap DefaultIcon { get; }` —— 原生默认图标。
- 反射时注意有两个同名 `TryGetIcon` 重载，按「参数 4 个且第一个参数类型为 LocalPlugin」挑选。
- `DalamudBridge` 对图标做了 1.5 秒冷却（`_iconRetryAfter`，无图标来源的插件记为不再重试），避免每帧对无图标插件重复触发下载任务；图标解析/调用失败只降级为「首字占位块」，不影响开关与分组功能。

### 2.2.2 卫月原生「合集」（「从插件合集导入」功能）

- `ProfileManager.Profiles` → `IReadOnlyList<Profile>`（内部类型，反射读取；读取器在 `DalamudBridge.ReadNativeCollections`，不可用时只禁用导入并在弹窗里说明原因）。
- `Profile.Name : string`、`Profile.Plugins : IEnumerable<ProfilePluginEntry>`；`ProfilePluginEntry.InternalName : string`、`IsEnabled : bool`。
- 导入只取 `IsEnabled == true` 的条目，按内部名去重；再由 `GroupPlanner.ImportFromCollections` 过滤掉未安装插件（管理器自身也会被调用方从已安装集合中排除）。原生合集是“应用后才改变插件开关”的预设，导入只搬运清单数据，不会触发原生 `ApplyProfileAsync`。

### 2.3 官方 `/xlenableplugin`、`/xldisableplugin` 的做法（`PluginManagementCommandHandler`）

- 开启：`previousWant = GetWantStateFast(id)` → `SetPluginEnabledStateAsync(id, internalName, true, apply:false)` → `ApplyPluginRunningStateAsync(plugin, true, PluginLoadReason.Installer)`；若返回 `false`（忙碌）且此前并未开启，则把状态回滚为 `false`。
- 关闭：先 `ApplyPluginRunningStateAsync(plugin, false, ...)`；返回 `true` 才 `SetPluginEnabledStateAsync(id, internalName, false, apply:false)`。
- 处于 `LoadError / UnloadError` 的插件拒绝操作；`Loading / Unloading` 时延后重试。

`Runtime\DalamudBridge.cs` 完整复刻了这套流程，并补充：未运行时的目标状态也会写入状态存储（例如插件未安装/上次加载失败时，开启只记录开启态；关闭只清掉开启态），保证分组规则与重启后的加载意图一致。

## 3. 源码结构

```
PluginManager.csproj        插件本体（Microsoft.NET.Sdk，直接引用运行时 Dalamud.dll / Dalamud.Bindings.ImGui.dll，Private=false）
PluginManager.json          插件清单（InternalName=PluginManager，API 15）
Plugin.cs                   IDalamudPlugin 入口：窗口注册、命令 /pmgr（含 /pmgr icon 子命令）、悬浮图标显隐同步与图标纹理加载
Configuration.cs            Core.Configuration 的 Dalamud 对接部分（IPluginConfiguration + Save）
Core\                       纯逻辑，不引用 Dalamud，测试工程直接编译这部分
  GroupType.cs              情景模式（互斥）类型；保留 Persistent 枚举值仅用于兼容读取旧配置做迁移
  PluginGroup.cs            情景模式数据（Id、Name、Type、Enabled（旧版兼容字段）、Plugins=InternalName 列表）
  Configuration.cs          配置数据（Groups=情景模式 / ActiveExclusiveId / Favorites / PersistentPlugins）+ Normalize() 修正脏数据与旧版常驻集合迁移
  PluginChange.cs           规划结果（InternalName, Enable, Reason）
  ImportSource.cs           导入来源模型（原合集名 + 其中已启用插件的内部名）
  FavoriteNameDisplay.cs    快捷方式/常驻条目名称规则（8 个汉字宽常量、英文名判定、首字母缩写并用 "." 分隔）
  ScenarioNameDisplay.cs    首页情景按钮名称规则（6 字符上限，超限显示前 4 个 + "..."）
  GroupPlanner.cs           全部分组规则（查询 / 常驻列表增删 / 情景增删改 / 开关 / 切换 / 移出 / 删除 / 重新应用 / 从合集导入 / 快捷方式归属）
Runtime\                    与 Dalamud 对接
  PluginEntry.cs            插件快照（含 Manifest、SourcePlugin 供取图标）+ 运行状态枚举 + ApplyResult
  DalamudBridge.cs          反射解析内部服务与成员、扫描、幂等应用单条 PluginChange、图标查询
  PluginManagerController.cs 快照缓存、配置保存、后台串行执行队列、操作日志、聊天摘要、图标入口
UI\MainWindow.cs            ImGui 窗口（标题「插件管理器」）：页签区（快捷操作 / 插件列表 / 情景模式）+ 底部统计行（首页右下角含「插件安装器」按钮）；快捷操作（情景模式按钮排；常驻：全局唯一卡片列表、无开关、标题后刷新图标可重扫并重新开启被卫月原生关闭的常驻插件、小齿轮管理图标进入管理显示红叉移除；快捷方式：图标+名称+图形滑块、可拖动排序，管理模式右侧红叉可移出）/ 插件列表（冻结表头、「插件 / 状态」两列可拖动列宽；原生风格条目：图标+名称/版本/来源+作者/简介，右侧靠右的滑块开关+合集管理弹窗（常驻/情景模式/快捷方式））/ 情景模式（顶部工具条 + 紧凑列表行：名称高亮 | 插件数 | 行内开关按钮 + 详情面板）
UI\DesktopIconWindow.cs     桌面悬浮图标：透明无边框窗口（NoBackground + NoTitleBar），只画 images\desktop-icon.png；左键单击打开主界面、按住拖动并持久化位置（DesktopIconX/Y，ImGui 像素坐标；Dalamud Window.Position 不乘 GlobalScale）；右键菜单（打开主界面 / 卫月插件安装器（浅红色文字，调用 `/xlplugins`）/ 图标大小滑块 28–112 px 实时生效并持久化到 DesktopIconSize / 重置为默认大小 56 px / 锁定位置 DesktopIconLocked / 恢复默认位置）；显示/隐藏入口在主界面底部「快捷入口」复选框（ShowDesktopIcon）与 `/pmgr icon`；调大顶到屏幕边缘时自动把位置收回可见范围并保存；默认落点屏幕右上角；主界面关闭后由 Plugin.OnDraw 每帧重新打开
Tests\CoreTests\            GroupPlanner 控制台单元测试（130 个断言）```

## 4. 线程与数据流

1. UI 线程（`MainWindow`）：点击按钮 → 调用 `GroupPlanner.Xxx(config, ...)` **同步修改配置并拿到 `List<PluginChange>`** → `controller.TryApply(title, changes, announce)`：保存配置、置忙、`Task.Run` 后台执行。
2. 后台线程：按列表顺序 `await bridge.ApplyChangeAsync(change)`；每条结果写 `IPluginLog`；结束后 `Refresh()` 重新扫描快照、发聊天摘要、清忙标记（界面不再有底部状态栏，忙时在底部统计行最右侧显示「处理中…」）。
3. 界面每帧只读 `controller.Plugins`（整表替换的不可变快照）与 `config`（只由 UI 线程改），不会和后台线程争用；忙碌期间所有会改配置/触发操作的控件禁用。
4. 窗口打开时每 1 秒自动重扫一次快照，保证外部（Dalamud 安装器、其他插件）改动后状态及时刷新。

幂等性：`ApplyChangeAsync` 对“已加载要继续开启”“已关闭要继续关闭”只补记状态或什么都不做，不重复加载/卸载，因此规划器可以放心输出全量目标状态。

## 5. 规则设计与决策

核心不变量：`由规则保持开启 = 常驻插件（PersistentPlugins） ∪ 当前激活互斥集合成员`；既非常驻也未加入任何情景的插件不受约束。

- **常驻（全局唯一、优先级最高）**：`Configuration.PersistentPlugins` 列表中的插件始终开启；`IsLockedOn` 把常驻计入持有者（文案 "常驻"）、`CanManuallyDisable` 拒绝关闭；`SwitchExclusive / DeactivateExclusive` 都跳过常驻插件。`AddPersistent` 加入列表并产生开启变更；`RemovePersistent` 移出列表，若插件不再被当前情景持有则产生关闭变更，仍被当前情景持有则保持不动。旧配置迁移：`Normalize()` 把旧版 `Type == Persistent && Enabled` 的常驻集合成员并入 `PersistentPlugins`，然后删除所有常驻集合（未开启的旧常驻集合只是分组数据，直接丢弃）。
- **切换情景到 B**：
  1. 遍历**所有其他互斥集合**（不仅是原先激活的那个），其成员若不在 B、也不是常驻 → 关闭；
  2. B 中不在原激活情景里的成员 → 开启（常驻已始终开启，跳过）；
  3. B ∩ 原激活情景 → **完全不生成变更**（不动）。
  
  第 1 步顺带清理了“未激活情景的插件被手动打开”的残留，符合“切换时全部关闭其他互斥集合中的插件”的字面语义；常驻插件因排除条件永不被关。
- **加入/移出情景成员即时生效**：加入当前激活情景立即开启（已由常驻或当前情景持有则无需再次开启）；从当前激活情景移出且不再被常驻/当前情景持有则立即关闭。
- **新建情景默认未激活**：装配成员阶段不改变任何运行状态。
- **手动开关**：`IsLockedOn` 为真（常驻或当前激活情景持有）禁止关闭，`GroupPlanner.CanManuallyDisable` 给出持有者文案；其余允许，下一次集合操作或「重新应用分组规则」校正。
- **删除情景**：若是当前激活情景等价于先关闭再移除数据；常驻插件不受影响。
- **重新应用**：常驻插件一律给出开启；情景成员按当前情景是否激活给出目标状态；其它插件不受影响。
- **从插件合集导入**（`ImportFromCollections`）：只导入为情景模式（互斥集合），纯数据导入、不产生运行时变更；只保留已启用且已安装的成员；新情景默认未激活；重名/超长按 ` (2)`、` (3)`… 生成合法且 ≤24 字符的唯一名称；空成员来源跳过并给出原因（`ImportOutcome`）。导入后立即保存配置并写入 Dalamud 日志与聊天栏摘要。
- **快捷方式**（`Configuration.Favorites`，全局唯一、不进 `Groups`）：只存内部名列表，不算常驻/互斥成员，`IsManaged / IsLockedOn / IsWantedByGroups / Reapply / SwitchExclusive` 均看不到它（单测覆盖）；归属增删用 `GroupPlanner.AddFavorite / RemoveFavorite`：`RemoveFavorite` 是纯数据；`AddFavorite` 返回 `List<PluginChange>`——**快捷方式与常驻互斥**，若插件当前是常驻会先移出常驻（未被当前情景持有则产生关闭变更，仍被当前情景持有则无变更），再加入快捷方式（否则不产生运行时变更）；`合集管理` 弹窗的「快捷方式」勾选框调用：有变更时走 `TryApply`，否则只 `Save`。首页「快捷操作」页最下面渲染（`CollectFavoriteEntries()` 取 `_config.Favorites` 中已安装且非自身的条目，没有则整段不显示）：每个条目是 `DrawFavoriteItem` 自绘的圆角底板 + 22px 图标 + 名称 + 18px 高的小号胶囊滑块（`DrawToggleSwitchVisual` 纯绘制可复用，`DrawToggleSwitch` 只是“隐形按钮 + 该方法”），状态完全用轨道颜色/圆钮位置表达，不写“已开启/已关闭”。**条目固定宽度**：`FavoriteNameMaxWidth()` = `CalcTextSize("汉").X × 8`（8 个汉字宽，随字体缩放），`FavoriteChipWidth()` = 内边距×2 + 图标 + 间距 + 名称栏 + 间距(6) + 外链按钮(`OpenUiButtonSize`=18) + 间距(8) + 开关，所有条目等宽便于成列；条目内名称与开关之间画外链按钮 `DrawOpenPluginUiButton`（打开插件设置/主页，管理模式下只画压暗图标不可点）。**名称放不下时** `ChipDisplayName(name, maxWidth)`（快捷方式与常驻共用）：英文名（`FavoriteNameDisplay.IsEnglishName`：非空且全为 ASCII）改用 `AbbreviateEnglish` 首字母缩写并用 `.` 连接（按非字母数字分词取各词首字母，单词取大写字母，不足两个字母退回词首大写；如 `RotationSolverReborn` → `R.S.R`、`AutoRetainer` → `A.R`；缩写仍放不下再 `FitText`），中文等非英文名直接 `FitText` 省略；名称被缩写/截断时悬停名称区域（管理模式下悬停整块）显示完整名称。点击滑块走 `ManualToggle`：开启永远允许，关闭在 `IsLockedOn`（常驻或当前情景持有）时禁用并提示持有者；因此快捷方式插件可被情景/常驻操作自由改变，也允许在关闭时手动开启。
- **快捷方式拖动排序与删除**：快捷方式标题不显示数量，标题「快捷方式」后紧跟粉色小齿轮图标按钮 `DrawFavoriteManageGearButton(active)`（三个分组的「管理」入口统一使用 `DrawManageGearButton` 绘制的同一枚 8 齿对称齿轮贴图 `docs/manage-gear.png` → 输出 `images\manage-gear.png`，贴图缺失时回退为自绘简化齿轮；分别按浅蓝/金色/粉色主题着色；激活时主题色底板高亮，悬停提示「管理快捷方式（调整顺序 / 移出）」/「结束管理快捷方式（调整顺序 / 移出）」）切换 `_favoriteManageMode`，不再靠右对齐；情景模式标题后的管理按钮 `DrawScenarioManageIconButton(active)` 同样使用小齿轮（浅蓝色），悬停提示「调整情景模式顺序」/「结束调整情景模式顺序」；常驻开启标题后的管理按钮 `DrawPersistentManageIconButton(active)` 同样使用小齿轮（金色），悬停提示「管理常驻（移出插件）」/「结束管理常驻」。管理模式激活时在对应分组说明下方追加一行主题色高亮操作提示：情景模式「拖动以修改情景模式顺序」、常驻开启「点击右侧红色叉号以移出常驻开启」、快捷方式「拖动以修改快捷方式顺序；点击右侧红色叉号以移出快捷方式」。管理模式中每个快捷方式条目用左侧 `InvisibleButton("##pmFavDrag_<内部名>")` 作为拖放项（宽度避让右侧删除按钮）：提交隐形按钮后立即注册拖放源 `BeginDragDropSource`（记录 `_dragFavoriteIndex` 并 `SetDragDropPayload(FavoriteDragPayloadType, {1}, 0)`）与拖放目标 `BeginDragDropTarget`（`AcceptDragDropPayload(FavoriteDragPayloadType, ImGuiDragDropFlags.AcceptNoDrawDefaultRect)` 关闭 ImGui 默认按 LastItemData 绘制的偏移黄框），卡片内容画完后按整张卡片 `p0..p0+size` 自绘黄色目标高亮框，并用「拖动下标有效 + 左键按下 + 鼠标悬停整卡」兜底保证黄框不丢失；`IsDelivery()` 时调用 `MoveFavoriteByDisplayedIndex(from, to)` → `GroupPlanner.MoveFavorite(config, 源内部名, 目标内部名)`（移除源后在目标原下标插入：向后拖落在目标之后、向前拖落在目标之前，单测覆盖）并立即 `Save()`；拖动期间不弹名称截断提示（`_dragFavoriteIndex < 0` 才显示）；此时右侧不再绘制开关，而是显示与常驻管理相同的红色圆形叉号按钮 `DrawPersistentDeleteButton("##pmFavoriteDelete_<内部名>")`，点击设置 `_pendingRemoveFavoriteId/_pendingRemoveFavoriteName` 并打开 `DrawRemoveFavoriteConfirmPopup()` 模态确认弹窗（点「移出」才 `GroupPlanner.RemoveFavorite` 并保存，不改变插件开关状态；点「取消」保持原样）；整块悬停有亮边与“按住拖动调整快捷方式顺序”提示。再次点击小齿轮退出管理模式、恢复滑块点击。
- **常驻列表（首页）**：`Configuration.PersistentPlugins` 全局唯一，不进 `Groups`，不设分组/名称/开关。首页「快捷操作」页在情景模式下方、快捷方式上方渲染（`CollectPersistentEntries()` 取列表里已安装且非自身的条目；列表为空时只显示一行添加提示并复位管理模式）。每个条目 `DrawPersistentChip` 自绘：与快捷方式条目同款圆角蓝色底板（始终开启态）+ 22px 图标 + 名称，**没有开关**、不写“已开启”；`PersistentChipWidth()` = `(GridContentWidth() − QuickButtonSpacing*4) / 5`（默认字体 190.4px，5 个/行恰好铺满内容区；管理模式宽度不变、仍为 5 个/行），`PersistentNameMaxWidth(manageMode)` = 条目宽 − 内边距/图标/间距/外链按钮（管理模式再扣 `6+16` 删除叉号）后的剩余宽度（默认约 122.4px；管理模式约 100.4px），名称过长同样用 `ChipDisplayName`。标题只显示金色「常驻」（不显示数量），后紧跟自绘刷新图标按钮 `DrawPersistentRefreshIconButton()`（悬停提示「刷新常驻开启（重新开启被卫月原生关闭的插件）」；点击 `RefreshPersistentPlugins()` 先 `_controller.Refresh()` 重扫插件状态，再收集 `CollectPersistentEntries()` 中 `!IsChecked` 的条目生成 `PluginChange(name, true, "刷新常驻开启")` 交给 `TryApply` 重新开启，不改动其他分组/快捷方式/未分组插件，已全部开启时仅刷新快照）和统一小齿轮管理按钮 `DrawPersistentManageIconButton(active)`（金色高亮激活态）切换 `_persistentManageMode`：管理模式下标题下方显示一行操作提示，每个条目右侧出现自绘红色圆形叉号按钮 `DrawPersistentDeleteButton`（`InvisibleButton("##pmPersistentDelete_<内部名>")`），点击不直接移除，而是设置 `_pendingRemovePersistentId/_pendingRemovePersistentName` 并打开 `DrawRemovePersistentConfirmPopup()` 模态确认弹窗（「确定把「名称」移出常驻开启吗？」说明未被当前情景持有时会立即关闭，按钮「移出 / 取消」）；点「移出」才调用 `GroupPlanner.RemovePersistent` 把该插件移出常驻开启并保存/执行开关变更，点「取消」保持原样；再次点击小齿轮管理图标退出管理。添加常驻在「插件列表 → 合集管理」弹窗的「常驻」区（`DrawPersistentSection` 勾选框「设为常驻」→ `AddPersistent`）完成。**常驻与快捷方式互斥**：`AddPersistent` 会先把插件移出快捷方式再加入常驻；`AddFavorite` 会先把插件移出常驻（按 `RemovePersistent` 规则决定是否关闭）再加入快捷方式；`Normalize()` 清理脏数据时若两列表重叠以常驻优先（从快捷方式移除）。`合集管理` 弹窗区块顺序为 常驻 → 快捷方式 → 情景模式（快捷方式在情景模式上方）。
- **排版与布局**：
  - 底部状态栏（“就绪”行）与「操作记录」已整体移除：窗口 = `##pmTabArea` 子窗口（高度 = 剩余高度 − 底部统计行预留 `文字行高 + ItemSpacing.Y + 2`，WindowPadding 置 0）+ 底部统计行 `DrawFooter`（`已安装 / 已开启 / 运行中`，左下角左对齐；不再在顶部 DrawHeader，内容区不重复写管理器名称）。窗口默认/最小尺寸在首次 `Draw` 由 `ApplyInitialWindowMetrics()` 设定初值并记录 `_autoSize`。**宽度只由 `DesiredMinWidthPx()` 决定（纯 X 轴计算，不掺任何高度数据）**：`FavoriteChipWidth()*4 + QuickButtonSpacing*3 + style.WindowPadding.X*2`（不预留滚动条宽度、不再用运行时布局差值、不再额外加右侧余量，4 个条目正好铺满左右内边距之间的内容区，左右对称）；默认字体单条目 240px，4×240+3×8+16 = 1000px，`DrawQuickTab` 每帧调用 `RefreshMinWidth()` 用该公式更新 `_minWidth`。**主页（快捷操作）不可拖动**：`Flags` 含 `ImGuiWindowFlags.NoResize`，`ApplyWindowSizeConstraints()` 把 `MinimumSize` 与 `MaximumSize` 都设为 `(_minWidth, _minHeight)`；宽度固定为 4 个快捷方式条目 + 3 个间距 + 左右内边距（默认字体约 1000px），高度由 `UpdateQuickTabMinHeight()` 每帧按内容计算（`neededPx = max(200, 快捷操作内容底 Y（相对 ##pmTabArea 顶部，含页签栏） + (主窗口实际高 − 子窗口实际高) + 4)`），并通过 `ForceWindowSizePx(_minWidth × 当前高度)`（一次 `SizeCondition = Always`，下一帧恢复 `FirstUseEver`）强制窗口尺寸等于 锁定宽度 × 内容高度：内容增多/减少或字体、界面缩放变化时高度自动跟随，全部快捷操作元素完整显示且无滚动条。**插件列表 / 情景模式可以拖动**：`OnTabActivated` 调用 `EnterOtherTabMode()` 清除 `NoResize`，约束放开为最小 640×360px、最大 4096×2160px，并恢复上次记录的其他页签实际尺寸（`_otherWidthPx/_otherHeightPx`；首次默认 锁定宽度 × max(主页高度, 1000px)）；其他页签之间切换不改尺寸。切回主页时 `EnterHomeTabMode()` 记录其他页签当前实际宽高到 `_otherWidthPx/_otherHeightPx`，重新加上 `NoResize` 并锁定为 锁定宽度 × 主页动态高度。**关键：Dalamud 的 `Window.Size / SizeConstraints` 会由 `WindowHost` 乘以 `ImGuiHelpers.GlobalScale`**，而以上测量/计算都是 ImGui 实际像素，所以存入前统一除以 `WindowScale = ImGuiHelpers.GlobalScale`（否则界面缩放 125%/200% 时宽高会被二次放大）。操作进行中在底部统计行同一行最右侧显示黄色「处理中…」；操作结果/错误提示由 `ShowNotice` 统一 `Notify` 到聊天栏并写 `IPluginLog`（`AppendLog` 不再保留内存历史）。内容区不再写「插件管理器」（窗口标题栏已有，窗口标题与插件名均为「插件管理器」），统计行只保留「已安装 · 已开启 · 运行中」，不含「当前情景」；底部行预留高度改为 `FooterReserveHeight() = max(文字行高, 24px 按钮高) + ItemSpacing.Y + 2`，首页（`_activeTabIndex == 0`）时同一行右侧由 `DrawQuickCardButton("##pmOpenPluginInstaller", "插件安装器", …, height: 24)` 绘制紧凑版带边框圆角按钮，点击 `IsOpen = false` 关闭自身并调用 `_openPluginInstaller()`（由 `Plugin.cs` 传入 `() => _commands.ProcessCommand("/xlplugins")` 打开卫月原生插件安装器）；其他页签不显示该按钮；全局「刷新」按钮移入「插件列表」页签工具条最右侧（`刷新##pmPluginRefresh`）。
  - 情景模式页顶部工具条（`DrawGroupToolbar`）放「+ 新建情景模式 / 重新应用分组规则 / 从插件合集导入」；点新建后 `DrawCreateGroupForm` 在工具条下方展开输入框，不再放进列表；按钮行下方单独一行显示「当前情景：名称」（完整显示、悬停全文），顶部不再有切换按钮区。
  - 情景列表（`DrawGroupList`）为紧凑三栏行：名称（`Selectable` 整行可选 + 高亮当前激活情景名称）| 插件数（右对齐独立一栏）| 行内操作按钮（右对齐「启用/关闭」）。行内按钮在 `Selectable(AllowItemOverlap)` 之后绘制，点击优先命中按钮；列表顶部有「名称 / 插件数」列头；列表宽度由 `ComputeGroupListWidth` 按最长集合名称自适应。
  - 详情面板名称默认只读：`名称` + 文本 + `DrawEditIconButton` 自绘铅笔图标（`InvisibleButton` + `AddLine/AddTriangleFilled`，不依赖字体字形）；点击后 `StartRenameEdit` 进入编辑（`_renameGroupId == g.Id` 时显示 `InputText`（`EnterReturnsTrue | AutoSelectAll`，自动聚焦）+「确定」/「取消」），`CommitRenameEdit` 校验并保存，`ResetRenameState` 在切换/删除/新建/关闭时退出编辑。
  - 底部统计等长文本按可用宽度 `FitText` 截断（悬停看全文）；情景模式页的「当前情景：名称」在工具条按钮行下方单独占一行并完整显示；情景详情页成员列表为自绘整行列表（不使用表格）：每行先提交整行 `Selectable`（`AllowItemOverlap`，行高 `max(26, FrameHeight+4)`），作为拖放源与拖放目标（载荷 `MemberDragPayloadType = "PM_MEMBER_ROW"`，`_dragMemberIndex` 记源下标），拖到另一行松手调用 `GroupPlanner.MoveGroupPluginTo(config, groupId, 源名, 目标名)`（与快捷方式拖动一致：向后拖插到目标之后、向前拖插到目标之前，只改顺序不改开关状态）；行内用 `DrawSmallPluginIconAt` 画 20px 插件图标（`DrawSmallPluginIconAt` 只绘制不生成布局项，未安装压暗）+ 左对齐插件名称（超宽 `FitText` 省略，成员行不弹任何悬停提示），右侧为「移出」（56px）按钮；偶数行加 3% 白底条纹，不再显示内部名与运行状态文字；快捷操作页自上而下为 情景模式 → 常驻开启 → 快捷方式（`DrawQuickTab` 依次渲染；快捷方式为空时整段不显示且复位管理状态；常驻为空时只显示一行添加提示）；「关闭当前情景模式」不再与情景按钮同行，而是单独一行放在情景模式按钮排下方并整块水平居中（x = 内容左边界 + (GridContentWidth() − 按钮宽)/2；无激活情景或忙碌时置灰）；情景模式区域末尾（关闭按钮/无情景提示之后）与「常驻开启」区域之前有 `ImGui.Separator()` 分割线，「常驻开启」区域末尾与「快捷方式」区域之前也有 `ImGui.Separator()` 分割线；当前有激活情景且 `CollectScenarioOpenedEntries(active)` 非空（该情景成员中已安装、非管理器自身且 `!GroupPlanner.IsPersistent` 的条目，按成员顺序）时，在情景按钮排与「关闭当前情景模式」按钮之间先画 `ImGui.Separator()` 分割线，在插件条目上方先以 `ImGui.TextDisabled("当前模式插件：")` 在内容区水平居中位置画一行文本（x = 内容左边界 + (GridContentWidth() - 文本宽)/2），再画间距；然后用与常驻开启相同的 `DrawPersistentChip(entry, busy, false)` 画插件条目列表，固定每行 4 个（`scenarioOpenedColumns = 4`），条目宽度为 `FavoriteChipWidth() - 6px`（默认字体 234px），网格块宽度 `4 * 宽 + 3 * QuickButtonSpacing` = 960px，在内容区内水平居中（`blockStartX = 内容左边界 + (GridContentWidth() - blockWidth) / 2`，左右各留 12px），每行从 blockStartX 按列左对齐摆放，不足 4 个的末行仍靠左；左侧标题文本为 `ImGui.TextDisabled("当前模式插件")`（无冒号）；情景模式区域下方不再显示任何说明文本（原通用切换说明与「xxx 激活中…」状态段落均已删除）。首页三行子项共用 `GridContentWidth() = FavoriteChipWidth()*4 + QuickButtonSpacing*3`（默认 984px）作为内容区宽度，并各自按固定列数反算条目宽度、用显式网格定位（`col = index % 列数`，x = 行起点 + col*(宽+间距)，新行取上一行后的光标 Y）：情景模式 `ScenarioColumns = 7`，`ScenarioButtonWidth() = (GridContentWidth() − 6*8) / 7`（默认约 133.7px，7 个/行）；常驻 `PersistentColumns = 5`，`PersistentChipWidth() = (GridContentWidth() − 4*8) / 5`（默认 190.4px，5 个/行）；快捷方式 `MinFavoriteColumns = 4`，`FavoriteChipWidth()`（默认 240px，4 个/行）；三行总宽都等于 984px，左右边缘完全对齐、两侧留白相等。情景按钮文字由 `ScenarioNameDisplay.Format` 生成（≤6 字符原样，>6 字符取前 4 个 + `...`，悬停按钮调用 `ShowScenarioTooltip(g, isActive)`：第一行情景名称（当前项带「当前情景模式：」前缀），下面逐行列出成员插件文本「成员插件（N 个）：」+ `· 插件名`（`FindEntry(内部名)?.Name ?? 内部名`，无成员显示「暂无成员插件」）），激活项不加“当前 · ”前缀，改用绿色底板 + 亮白文字作图形化区分。常驻条目 `DrawPersistentChip` 与快捷方式条目配色风格一致（同款蓝色圆角底板 + 浅色描边 + 亮白名称文字），名称紧跟图标左对齐（`nameX = FavoriteChipPadding + FavoriteIconSize + 6`），过长会被限制在图标右侧与外链/删除叉号左侧之间的名称区域内（`PersistentNameMaxWidth` 先行缩写/省略）；快捷方式条目 `DrawFavoriteItem` 保持图标 + 名称 + 外链 + 开关左对齐布局。情景模式按钮与「关闭当前情景模式」按钮不再用 ImGui 默认方形按钮，统一由 `DrawQuickCardButton(id, label, width, fill, fillHovered, fillActive, enabled)` 自绘成**快捷方式同款带边框圆角长方形**（与快捷方式/常驻条目相同的 6px 圆角、1px 浅色描边 `white α=0.10`、悬停/按下渐亮、32px 高、禁用整体压暗，`InvisibleButton` 命中，文字在按钮框内水平+垂直居中）；「关闭当前情景模式」单独一行左对齐。三个分区标题统一由 `DrawSectionTitleTab(title, color)` 绘制**纯文字彩色标题（不再画圆角底板/描边/底部强调线等外框）**，行高 `max(20px, 文字行高)`，标题右侧的「当前：名称」文字或管理图标由 `SameLineCentered` 垂直居中放置；三个分区之间用 `DrawQuickSectionDivider(quickContentLeftX)`：只占固定高度 `QuickSectionDividerBandPx = 8px` 的间隔带（`ImGui.Dummy(0, 8)`），用 `drawList.AddLine` 在带正中画一条 1px 分割线（颜色 `ImGuiCol.Separator`，从内容左边界横跨 `GridContentWidth()`），不再使用 `ImGui.Separator()` 自带上下内边距，因而上下元素到线的距离完全一致且紧凑；分割线只在分组交界处使用（情景模式/常驻开启之间、常驻开启/快捷方式之间各一条），标题下方与分区内部不再画分割线。常驻与快捷方式的条目/管理细节见上文两条；不再有常驻集合表格；成员区说明为独立换行段落。插件列表「状态」列显示金色「常驻」标签与合并后的情景文本（`情景·名称1、名称2、…`，只加一次「情景·」前缀、名称用顿号连接，按状态列剩余宽度 `FitText` 省略截断，截断时悬停显示全文；任一所属情景为当前激活时整体青色、否则灰色），被锁定时第二行「已锁定保持开启」；快捷方式/常驻条目内均有外链按钮 `DrawOpenPluginUiButton(p, pos, interactive)`（18px 自绘外链，点击调 `PluginManagerController.TryOpenPluginUi`：反射取 LocalPlugin.DalamudInterface.UiBuilder，优先 `OpenConfig` 打开插件设置，没有设置界面时 `OpenMain` 打开插件主页；都没有/未加载返回 false 并在聊天栏提示；快捷方式拖拽管理模式下外链不交互）；「合集管理」弹窗依次为 常驻（`DrawPersistentSection`）/ 快捷方式（`DrawFavoriteSection`）/ 情景模式（`DrawMembershipSection`），且快捷方式与常驻互斥（见上）。
  - 插件列表表头用 `TableSetupScrollFreeze(0, 1)` 冻结，只有插件行滚动；表带 `Resizable` 可拖动调整「插件 / 状态」列宽（去掉 `NoSavedSettings`，会话内保持）。
  - **首页分组说明与情景排序图标颜色（1.1.0.7）**：快捷操作页每个分组标题下方新增一行灰色功能说明（情景模式「同一时间只启用一个情景，切换时自动开关各情景独有插件。」、常驻开启「始终开启且优先级最高，不会因情景切换或手动关闭而关闭。」、快捷方式「常用插件的独立快捷开关，不受情景切换影响。」、其他开启「当前已开启，但未由常驻开启、快捷方式或当前激活情景模式管理的插件。」）；`CollectOtherEnabledEntries()` 只把常驻、快捷方式与当前激活情景模式的成员排除在「其他开启」之外，属于未激活情景模式的插件若当前已开启也显示在「其他开启」；三个分组标题后的管理图标现已统一为小齿轮（`DrawManageGearButton`，浅蓝/金色/粉色主题色）。
  - **悬浮图标位置修正与配置迁移（1.1.0.7）**：`Window.Position` 按 ImGui 像素传给 `ImGui.SetNextWindowPos`，不再除以 `GlobalScale`；`DesktopIconX/Y` 统一为像素坐标并用于 `SavePosition`/`ClampToScreen`；`Configuration.Version` 升至 3，`Plugin.MigrateLegacyDesktopIconPosition` 把 1.1.0.6 遗留的 `DesktopIconX=0 && DesktopIconY=0`（错误落点）视为未设置，重新回到默认右上角；`DesktopIconSize` 默认 56（28–112 可调），`DesktopIconLocked` 勾选后禁止拖动但不影响左键打开主界面。
  - **主界面底部快捷入口开关与右键菜单安装器（1.1.0.8）**：`DrawFooter` 右下角在「插件安装器」按钮左侧新增 `ImGui.Checkbox("快捷入口##pmQuickAccessToggle")`（由 `ShowDesktopIcon` 驱动，切换即保存；悬浮显示/隐藏入口从右键菜单移到这里，右键菜单不再含「隐藏悬浮图标」）；`DesktopIconWindow` 右键菜单在「打开插件管理器」下方新增浅红色（`(1.00, 0.64, 0.62)`）的「卫月插件安装器」菜单项，回调由 `Plugin` 传入 `() => _commands.ProcessCommand("/xlplugins")`；快捷方式管理模式每个条目右侧新增自绘红色圆形叉号按钮（`InvisibleButton("##pmFavoriteDelete_<内部名>")`，复用 `DrawPersistentDeleteButton`，拖拽热区改为条目左侧并避让删除按钮，悬停提示「移出快捷方式」），点击后设置 `_pendingRemoveFavoriteId/_pendingRemoveFavoriteName` 并打开 `DrawRemoveFavoriteConfirmPopup()` 模态确认弹窗（「确定把「名称」移出快捷方式吗？」说明不会改变插件开关状态，按钮「移出 / 取消」），确认才调用 `GroupPlanner.RemoveFavorite` 并保存，取消保持原样；常驻红叉悬停提示「移出常驻开启」，常驻小齿轮管理图标悬停提示「管理常驻（移出插件）」/「结束管理常驻」。
  - **首页常驻开启刷新（1.1.0.9）**：`DrawQuickTab` 在「常驻开启」标题后（垃圾桶管理图标左侧）新增 `DrawPersistentRefreshIconButton()` 自绘环形箭头；点击调用 `RefreshPersistentPlugins()`：先 `_controller.Refresh()` 重扫插件快照，再把 `CollectPersistentEntries()` 中 `!IsChecked` 的常驻插件生成 `PluginChange(name, true, "刷新常驻开启")` 交给 `_controller.TryApply` 重新开启，用于插件被卫月原生安装器关闭后恢复；不动其他分组/快捷方式/未分组插件，已全部开启时仅刷新快照；悬停提示「刷新常驻开启（重新开启被卫月原生关闭的插件）」。

## 6. 测试

`Tests\CoreTests\Program.cs` 为纯控制台断言（无第三方框架），覆盖：
常驻全局列表（加入即开启、重复/空白不加入、视为已分组/要求开启/锁定、禁止手动关闭并给出常驻原因、移出未被当前情景持有则关闭、移出仍被当前情景持有则不动、移出不存在项无变更、`PersistentPlugins` 的 `Normalize` 去重去空）；旧配置常驻集合迁移（已开启旧常驻集合成员并入常驻列表并去重去空、未开启旧常驻集合不并入、旧常驻集合被移除、情景模式与激活 Id 保留、迁移后常驻被锁定并被规则要求开启）；情景切换基本/交集不动/常驻保护/清扫未激活互斥集合；关闭情景；从无常驻到激活情景；加入/移出情景成员（常驻插件加入情景无需重复开启、移出情景仍由常驻持有不关闭）；删除情景；手动开关锁定；重新应用（常驻一律开启，含不在任何情景里的常驻）；集合名校验与 `Normalize()` 脏数据修正；重复切换同一情景无变更；从合集导入（只导入为情景模式、过滤未安装、默认未激活、空/全未安装来源跳过并说明、重名与超长名称生成合法唯一名）；快捷方式（增删去重、不算已分组/不锁定/不进重新应用/不被切换清扫、与常驻锁定关系、`MoveFavorite` 前后拖动/相邻/自身/不存在、名称显示规则：英文名判定/驼峰与分词缩写并用 `.` 分隔（如 RotationSolverReborn → R.S.R）/退回与空值、`Normalize` 清理）；常驻与快捷方式互斥（设为常驻自动移出快捷方式、加入快捷方式自动移出常驻并按规则关闭或保持、Normalize 重叠时以常驻优先）；首页情景按钮名称 `ScenarioNameDisplay.Format`（6 字符内完整、7+ 显示前 4 个 + `...`、中英文与空值）。当前共 140 项断言。

```
dotnet run --project Tests\CoreTests -c Release
```

## 7. 实机验证清单（尚未由开发者执行）

本机没有可驱动的游戏/卫月会话给插件做实跑（DalamudMCP 仅做只读查询），以下需进游戏确认：

1. `/xlplugins` 开发插件添加 `F:\FF14\XIVLauncherTestPlugin\PluginManager\PluginManager.dll`（或安装到 `installedPlugins\PluginManager\1.0.0.0\`）并启用；窗口标题与 `/xlplugins` 列表里的插件名均显示「插件管理器」；`/pmgr` 打开窗口：页签为 快捷操作 / 插件列表 / 情景模式（只有三个，不再有「常驻集合」页签）；窗口最下面左下角只有一行统计「已安装 / 已开启 / 运行中」（各页签都可见，左对齐）——顶部不再有统计行、没有重复的「插件管理器」标题、没有「当前情景」；**首页（快捷操作页签）同一行右下角对齐显示「插件安装器」按钮**（带边框圆角长方形，仅首页显示；切到插件列表/情景模式后不显示），悬停提示“关闭本窗口并打开卫月原生插件安装器”，点击后本窗口关闭且卫月原生插件安装器打开；顶部没有全局刷新按钮（刷新在插件列表页签工具条内）；操作进行中底部统计行右侧（按钮左侧）显示黄色「处理中…」。
2. 插件列表：表头为「插件 / 状态」两列，向下滚动插件行时表头保持固定不动；鼠标悬停表头列分隔线可拖动调整两列宽度（插件列最窄时信息截断，状态列最窄时标签被裁剪），松手后宽度在当前会话内保持；管理器自身（PluginManager）不显示在列表中，顶部「已安装」数量比原生插件总数少 1；每条显示图标（多数插件应有真实图标；无图标来源的显示首字占位块）、第一行 名称+版本+来源地址、第二行 作者+简介首行；「插件」列最右侧靠右对齐胶囊滑块开关与「合集管理」按钮（两者在同一行、垂直居中于条目）；滑块开启为蓝轨圆钮在右、关闭为灰轨圆钮在左，被常驻或当前情景锁定时压暗且悬停提示原因；点击未锁定插件的滑块 → 滑块到位即表示开启，状态列**不显示“运行中”**（只显示金色「常驻」/情景标签或“未分组”，以及未运行/加载失败/API 过时等异常文字）；再点关闭后状态列同样不出现“已关闭/已开启”字样；搜索简介关键字能命中；筛选各档正常；重载 Dalamud 后开关保持。
3. 合集管理：在插件列表点某插件的「合集管理」，弹窗自上而下依次显示「常驻 / 快捷方式 / 情景模式」三区（快捷方式在情景模式上方）；勾选「设为常驻」→ 该插件立即开启、行状态列出现金色「常驻」标签、滑块压暗锁定、快捷操作页常驻区出现该插件卡片；取消「设为常驻」→ 插件关闭（若正被当前激活情景持有则保持开启）、标签消失、卡片消失；常驻与快捷方式互斥：对常驻插件勾选「加入快捷方式」→ 自动取消常驻（未被当前情景持有时插件关闭）并出现在首页快捷方式；对快捷方式插件勾选「设为常驻」→ 自动取消快捷方式并立即开启、出现在首页常驻区；情景模式按集合勾选加入/取消移出，标签与详情页成员列表同步刷新；对当前激活情景勾选/取消 → 插件开启/关闭（常驻插件不受影响）；快捷方式勾选框与首页快捷方式区同步；情景模式详情页成员列表每行只有 小图标 + 插件名称 + 「移出」按钮；不再有“添加插件”列表。
4. 快捷操作·情景模式：三个分区标题（情景模式 / 常驻开启 / 快捷方式）均为纯文字彩色标题、没有任何底框/描边/下划线框（右侧紧跟状态文字或管理图标），三个分区之间留有 16px 垂直间距不堆在一起；所有子项统一为快捷方式同款带边框圆角长方形（6px 圆角 + 1px 浅色描边 + 32px 高，无方形默认按钮）；所有条目均左对齐自动换行（没有整排页面居中）；情景按钮与「关闭当前情景模式」按钮文字在按钮框内水平居中；常驻开启条目与快捷方式条目配色风格一致（蓝色圆角底板 + 浅色描边 + 亮白名称文字），名称紧跟图标左对齐（过长时限制在图标与外链/删除叉号之间）；快捷方式条目保持图标+名称左对齐；首页三行按固定列数精确铺满同一内容区宽度：情景模式 7 个/行、常驻 5 个/行、快捷方式 4 个/行，三行左右边缘对齐、两侧留白相等；情景按钮等宽（按（内容区宽度 − 6×8px 间距）÷ 7 反算，默认字体约 133.7px），名称 ≤6 字符完整显示、>6 字符显示前 4 个 + `...`；悬停任意情景按钮弹出提示文本：情景名称 + 成员插件列表（逐行 `· 插件名`，未安装显示内部名，无成员显示「暂无成员插件」）；当前激活按钮不加“当前”文字，显示为绿色底板 + 亮白文字，其它按钮为普通样式；点击其它按钮即切换高亮；「关闭当前情景模式」可用/置灰正确；情景模式区域下方不显示切换说明或「xxx 激活中…」文字；按钮过多时自动换行不重叠。
4.0 快捷操作·常驻：没有常驻插件时只显示「常驻」标题 + 一行添加提示（无垃圾桶图标）；通过「合集管理」勾选「设为常驻」后，常驻区出现与快捷方式同款风格的卡片（圆角蓝色底板 + 22px 图标 + 名称，**没有开关、不显示数量/已开启文字**，宽度比快捷方式条目更窄）；标题「常驻开启」后紧跟小齿轮管理图标；点击小齿轮管理图标 → 图标金色高亮并出现操作提示，每个常驻卡片右侧出现红色圆形叉号（卡片略变宽）；点叉号 → 先弹出确认弹窗（「确定把「名称」移出常驻开启吗？」+「移出 / 取消」）；点取消 → 弹窗关闭、插件仍在常驻开启卡片不消失；点移出 → 该插件被移出常驻开启、卡片消失，未处于当前情景时插件随即关闭；若该插件同时属于当前激活情景则保持开启且仍被情景锁定；再次点小齿轮管理图标退出管理（叉号与提示消失）；常驻插件在插件列表、快捷方式滑块处均锁定不可关（悬停提示含「常驻」）；常驻名称超过 8 个汉字/英文过长时的截断与悬停全名同快捷方式。
4.1 情景模式页：顶部工具条依次为「+ 新建情景模式 / 重新应用分组规则 / 从插件合集导入」，不在左侧列表内部；点「+ 新建情景模式」后输入框在工具条下方展开，创建后新情景出现在列表中并选中；顶部没有一排切换按钮，工具条按钮行下方单独一行显示「当前情景：名称」（不与按钮同行）；列表列头为 名称 / 插件数，每行右侧有操作按钮（未激活显示「启用」、激活的显示「关闭」），点击即可切换；激活的情景名称显示青色高亮，没有“已激活/未激活”文字；点击行内按钮不会误触发行选中；窗口底部不再有“就绪”状态行。
4.2 重命名：详情面板名称默认是普通文字不可直接输入，旁边有铅笔图标（悬停高亮并提示“修改名称”）；点击后才出现输入框（已全选原名），回车或「确定」保存并回到只读显示；空名/超长/重名时留在编辑状态并在旁边红字提示；「取消」或 Esc 放弃不改名；点击其他集合行、删除/新建集合时自动退出编辑。
5. 常驻优先级最高：把 X 设为常驻 → X 开启；此时手动关 X 被拒绝（锁定提示含「常驻」）；将 X 移出常驻且当前无持有它的情景 → X 关闭；若当前激活情景也含 X，移出常驻时 X 保持开启并继续由情景锁定。
6. 情景模式：建 A{BossMod, RotationSolver, vnavmesh}、B{AutoHook, vnavmesh}，激活 A → 三者开启；切到 B → BossMod/RotationSolver 关闭，vnavmesh 不断线不重载（不动），AutoHook 开启；关闭当前情景 → AutoHook/vnavmesh 关闭（若 vnavmesh 已设为常驻则保持开启）。
7. 常驻与情景重叠：把 vnavmesh 设为常驻后，切到任何情景/关闭情景 vnavmesh 都不会被关闭，插件行状态显示金色「常驻」+ 当前情景标签，开关锁定不可点；移出常驻而当前情景仍含它时继续开启；关闭该情景后才关闭。状态列被锁定的第二行显示「已锁定保持开启」。
8. 失败场景：在插件运行中手动去 Dalamud 安装器禁用某插件后点「重新应用分组规则」→ 应被重新开启；对 API 过时插件开启 → 日志提示失败且不卡死其他插件。
9. 窗口尺寸与拖动：**快捷操作（主页）不可拖动**（`Flags` 含 `NoResize`，最小尺寸 = 最大尺寸），宽度（X 轴）固定为 4 个快捷方式条目宽度 + 3 个间距 + 窗口左右内边距（不加额外右侧余量，4 个条目正好铺满内容区、左右边距完全相等、界面左右对称；同一内容区宽度下，情景模式按钮 7 个/行、常驻条目 5 个/行、快捷方式条目 4 个/行，均恰好铺满自己的一行且左右边缘对齐；不预留滚动条宽度；按当前字体像素计算并按界面缩放换算，默认字体 1000px；界面缩放 125%/150% 时实际像素宽度仍应能一行放下 4 个快捷方式条目，而不是被二次放大或只剩 3 个；左右拖不动窗口边缘），高度（Y 轴）每帧按快捷操作页全部内容高度 + 底部统计行动态计算（随情景/常驻/快捷方式数量与换行变化）：快捷方式一行正好放下 4 个条目且右侧余量很小，快捷操作页所有元素（三个分区标题、按钮、条目、统计行）完整显示且无竖向滚动条截断；增加条目使内容换行变多时窗口自动增高，删除内容使高度降低时自动回落到新的内容高度（不能手动拖动改变主页尺寸）。**插件列表 / 情景模式可以拖动**：窗口边缘可自由拖动改变宽高（最小 640×360px）；从主页第一次切到其他页签时尺寸为 锁定宽度 × max(主页高度, 1000px)；在「插件列表」与「情景模式」之间切换保持当前尺寸（包括拖动后的尺寸）；切回「快捷操作」时恢复主页固定宽度与按内容动态的高度（不可拖动），再次切到其他页签时恢复上次在其他页签拖出的尺寸；各页排版不重叠；情景模式、常驻开启、快捷方式三个分区标题均为纯文字彩色标题（无底框/描边/下划线），三个分区之间有 16px 的较大垂直间距；条目均左对齐自动换行（无整排居中）：情景模式按钮与「关闭当前情景模式」按钮文字在按钮内居中；常驻开启条目与快捷方式条目配色风格一致（蓝色圆角底板 + 浅色描边 + 亮白名称文字）且名称紧跟图标左对齐（过长时限制在图标与外链/删除叉号之间）、快捷方式条目保持图标+名称左对齐；快捷操作页顺序为 情景模式 → 常驻开启 → 快捷方式（最下面），「关闭当前情景模式」单独一行居中在情景模式按钮排下方，分割线仅在分组交界处使用（情景模式/常驻开启之间与常驻开启/快捷方式之间各一条，标题下方与各组内部无分割线）；插件列表页签工具条最右侧有「刷新」按钮；窗口底部只有左下角一行统计，没有“就绪”行、也不与页签内容重叠（页签子窗口高度已为统计行预留）；插件列表滚到底部时最后一行完整可见、不被统计行遮挡也不溢出；操作进行中底部统计行最右侧出现黄色「处理中…」、完成后消失；「合集管理」弹窗位置随插件行正常弹出且可连续勾选多个情景；快捷操作页底部提示完整可见、不被其他区域压住。
10. 从插件合集导入：在「情景模式」页点顶部工具条的「从插件合集导入」→ 弹窗列出原生合集（名称/启用数/已安装数），不再有「导入为」单选（固定导入为情景模式）→ 全选可导入 / 清空 / 多选 → 导入所选：新建未激活的情景模式、成员与原生合集启用项一致（未安装被忽略并记日志）、重名追加 (2)、聊天栏出现导入摘要、操作明细写入 `/xllog`；再次打开弹窗列表应即时反映当前原生合集；若原生没有合集时显示空提示。
11. 快捷方式：未加入任何快捷方式时「快捷操作」页底部没有快捷方式区域；在插件列表某插件的「合集管理」弹窗勾选「加入快捷方式」→ 快捷操作页最下面出现「快捷方式」区，条目为 图标 + 名称 + 胶囊滑块（开启蓝轨圆钮在右、关闭灰轨圆钮在左，无文字状态）；点关闭插件的滑块 → 插件开启、滑块变蓝；再点 → 关闭；把该插件设为常驻或激活含它的情景 → 滑块压暗不可点、悬停提示持有者；取消常驻/关闭情景后滑块恢复可点；把已在快捷方式的插件设为常驻 → 它自动从快捷方式消失并出现在常驻区（反向：常驻插件加入快捷方式后从常驻区消失、出现在快捷方式）；切换情景时快捷方式中属于其他情景的插件会被照常关闭；取消「加入快捷方式」后条目消失；全部取消后区域隐藏；重载插件后快捷方式保留。
12. 快捷方式拖动排序与删除：标题只显示「快捷方式」三个字、不显示数量，紧跟其后有一个粉色小齿轮管理图标（不靠右）；点该图标 → 小齿轮变为粉色高亮激活态并出现拖动提示，条目开关变为不可点图形并替换为右侧红色圆形叉号；把一个条目按住拖到另一条目上松手 → 拖动中目标高亮黄框完整贴合目标卡片四边（不偏移、不穿出卡片），松手后顺序按“向后拖落在目标之后、向前拖落在目标之前”调整并立即生效（重载插件后顺序保持）；拖动时显示条目名预览且不弹出名称截断提示；悬停条目描亮边并提示“按住拖动调整快捷方式顺序”；点条目右侧红叉 → 弹出确认弹窗（「确定把「名称」移出快捷方式吗？」+「移出 / 取消」），点取消条目保持、插件开关不变，点移出条目从快捷方式消失并保存（不改变插件开关）；再次点击小齿轮退出管理、恢复滑块点击；悬停小齿轮提示当前用途（未管理时「管理快捷方式（调整顺序 / 移出）」，已管理时「结束管理快捷方式（调整顺序 / 移出）」）；悬停条目红叉提示「移出常驻开启」/「移出快捷方式」；快捷方式为空时管理状态自动复位。
13. 快捷方式固定宽度与名称缩写：所有快捷方式条目等宽（名称栏 8 个汉字宽）；不超过 8 个汉字的中文名和短英文名完整显示；超过 8 个汉字的中文名以省略号截断、悬停看全名；超过宽度的英文名显示为首字母缩写并用 `.` 分隔（如 AutoRetainer→A.R、SomethingLongName→S.L.N、auto_retainer_plus→A.R.P、RotationSolverReborn→R.S.R；常驻条目同名规则一致），悬停看全名；调整界面字体缩放后宽度随字体等比变化。
14. 旧版配置迁移：用旧版本（≤1.0.0.13）保存过含「已开启常驻集合」的配置，升级到本版后打开：旧已开启常驻集合里的插件出现在快捷操作页「常驻」区且保持开启/锁定，旧常驻集合不再出现，情景模式页与原有情景、快捷方式保持正常；未开启的旧常驻集合不会变成常驻。
15. 状态列情景文本与外链按钮：某插件同时属于多个情景模式时，插件列表「状态」列只显示一处「情景·」前缀，名称用顿号 `、` 连成一个文本（如 `情景·深层迷宫、生产采集、新月岛`）；列宽较窄时文本以省略号截断，悬停显示完整文本；为快捷方式/常驻的插件状态列同时显示金色「常驻」标签与合并后的情景文本。快捷方式与常驻条目的名称与开关（或右端）之间均有外链按钮：点击能打开该插件的设置界面（有设置时）或主页（无设置时）；未加载或无界面的插件点击后静默无动作（不向聊天栏输出任何提示）；快捷方式拖动排序模式下外链压暗不可点、不干扰拖拽；主页窗口宽度仍锁死并保持左右对称（默认字体下单条目 240px，锁定宽度 1000px）；其他两个页签窗口可自由拖动改变宽高，切回主页自动恢复固定宽度与内容高度。
16. 桌面悬浮图标（1.1.0.6 起，大小可调自 1.1.0.7 起）：插件加载后（主界面尚未打开）默认出现在屏幕右上角（1.1.0.6 遗留的 `DesktopIconX/Y=0` 配置会在升级后自动回到右上角，若已手动拖到左上角则保持手动位置）一枚透明底齿轮图标，图标周围没有底色与边框；左键单击 → 主界面打开、图标随即消失；点主界面关闭按钮或再执行 `/pmgr` → 主界面关闭后图标自动重新出现；按住图标拖动 → 图标跟随鼠标移动，松手后位置写入配置（`DesktopIconX/Y`，重载插件与重启游戏后仍在同一位置）；位移超过 4px 视为拖动、不触发打开主界面；右键图标 → 菜单「打开插件管理器 / 卫月插件安装器 / 图标大小滑块 / 重置为默认大小 / 锁定位置 / 恢复默认位置」可用（「卫月插件安装器」为浅红色文字，点击打开卫月原生插件安装器，等同执行 `/xlplugins`；不再有「隐藏悬浮图标」项）：拖动滑块时图标实时放大/缩小（28–112 px，100% UI 缩放下），松手后写入 `DesktopIconSize`（重载插件与重启游戏后保持），「重置为默认大小」回到 56 px；图标靠近屏幕右/下边缘时调大，窗口会被自动收回屏幕内并记住新位置；勾选「锁定位置」后按住拖动图标不再移动（也不误触发打开主界面），左键单击仍可打开主界面，且 `DesktopIconLocked=true` 持久化；主界面底部「插件安装器」按钮左侧有「快捷入口」复选框，显示状态与 `ShowDesktopIcon` 一致：取消勾选后关闭主界面不再显示悬浮图标（`ShowDesktopIcon=false`），重新勾选后关闭主界面图标恢复显示；执行 `/pmgr icon` 可切换该配置；把 `images\desktop-icon.png` 临时改名后图标位置显示金色占位圆点（不崩溃、仍可点开主界面）。
17. 首页分组说明与情景排序图标（1.1.0.7）：快捷操作页「情景模式 / 常驻开启 / 快捷方式 / 其他开启（有内容时）」每个分组标题下方都有一行灰色简短功能说明，单行显示不折行且不挤压下方条目、窗口高度自动适配；「情景模式」标题后的排序管理图标默认与标题文字同为浅蓝色（悬停/激活为同色系高亮），快捷方式标题后的排序图标保持粉色；管理模式的拖动排序与提示文案不变。
18. 首页常驻开启刷新（1.1.0.9）：「常驻开启」标题后有刷新图标（悬停提示「刷新常驻开启（重新开启被卫月原生关闭的插件）」）；通过卫月原生安装器关闭某个常驻插件后回到管理器点刷新 → 该常驻插件被重新开启并恢复运行，其他未被管理的插件不受影响；全部常驻正常开启时点刷新不产生多余变更。

## 8. Dalamud 更新后的排查

若窗口提示“无法连接 Dalamud 内部插件管理服务”，先看插件日志里的缺失成员名，再对照新 DLL 核对：

```powershell
$dll = "$env:APPDATA\XIVLauncherCN\addon\Hooks\dev\Dalamud.dll"
ilspycmd -t Dalamud.Plugin.Internal.PluginManager $dll | Select-String "ApplyPluginRunningStateAsync|InstalledPlugins"
ilspycmd -t Dalamud.Plugin.Internal.Profiles.ProfileManager $dll | Select-String "SetPluginEnabledStateAsync|GetWantStateFast"
ilspycmd -t Dalamud.Plugin.Internal.Types.LocalPlugin $dll | Select-String "public .* (EffectiveWorkingPluginId|IsLoaded|State|EffectiveVersion|IsDev|ApplicableForAutomaticLoads|Manifest)"
```

同时更新 `PluginManager.csproj` 的引用目录 / `PluginManager.json` 的 `DalamudApiLevel`，并重建。

## 9. 版本管理与发布（卫月规则 / MuAi 仓库）

- 源码仓库：`https://github.com/SuzukazeYuYa/PluginManager`（`main`），本地工作目录 `D:\Projects\Dalamud\PluginManager`；当前随附 `v1.0.0.0` 标签。
- 提交习惯：功能/修复提交用中文说明改动；发版时单独提交版本号变更，格式 `版本：x.y.z.w，…`（若该版本同时改了清单描述等，一并放入该提交，参考 WorldGrouping 仓库历史）。
- 版本号必须四处一致：`PluginManager.csproj` 的 `<Version>`、`PluginManager.json` 的 `AssemblyVersion`、`pluginmaster.json` 条目的 `AssemblyVersion`、`dist\PluginManager\<版本>\` 目录名及包内清单；`package-release.ps1` 会校验 dll 与清单版本。
- 图标：仓库只保留 `docs/icon.png`（512×512 正方形 PNG，`IconUrl` 指它）；csproj 以 `<None Include="docs\icon.png" Link="images\icon.png" CopyToOutputDirectory="PreserveNewest" />` 复制到 `bin\Release\images\icon.png`，开发/本地插件由此读取列表图标，发布仓库 `assets/PluginManager/icon.png` 为同一份图。
- 桌面悬浮图标：`docs\desktop-icon.png`（512×512，透明底、只有齿轮主体，由图标母版裁出）；csproj 同样以 `<None>` 链接到 `images\desktop-icon.png`，运行时按 `<dll 目录>\images\desktop-icon.png` 用 `ITextureProvider.GetFromFileAbsolute` 加载，不做缓存下载。
- 发布到 MuAi 卫月第三方仓库（`D:\Projects\Dalamud\MuAi`，`pluginmaster.json` 为库链 `https://raw.githubusercontent.com/SuzukazeYuYa/MuAi/main/pluginmaster.json`）：
  1. 构建 Release（`dotnet build PluginManager.csproj -c Release`），确认 `bin\Release` 含 `PluginManager.dll`、`PluginManager.deps.json`、`PluginManager.json`、`images\icon.png`、`images\desktop-icon.png`。
  2. 打包 `MuAi\dist\PluginManager\<版本>\PluginManager.zip`（内容即上述文件）+ `SHA256SUMS.txt`（`<sha256>  PluginManager.zip`）+ `BUILDINFO.json`（`plugin / version / builtAt / sourceCommit / package / packageSha256 / dllSha256`）。`scripts\package-release.ps1` 的 `$plugins` 已含 `PluginManager`（整表跑会重打所有插件，仅发本插件时按脚本同样步骤单独打包，避免动到其他插件的历史 dist）。
  3. 复制 `docs\icon.png` → `MuAi\assets\PluginManager\icon.png`；写 `MuAi\docs\更新说明-PluginManager-<版本>.md`；更新 `MuAi\README.md` 插件表。
  4. 在 MuAi 提交上述文件（消息如 `PluginManager <版本>：…`），取得该提交完整哈希；再修改 `pluginmaster.json` 的 `IconUrl / DownloadLinkInstall / DownloadLinkUpdate` 为 `https://raw.githubusercontent.com/SuzukazeYuYa/MuAi/<完整哈希>/...`（**固定 commit 直链**，不要用 branch），`LastUpdate` 用当前 Unix 秒、`Changelog` 写本版摘要；单独提交 `pluginmaster：PluginManager <版本> 指向本次发布提交`。
  5. 本地校验：`scripts\validate-repository.ps1`（需 pwsh；本机只有 Windows PowerShell 5.1 时，把脚本另存为带 BOM 的 UTF-8 临时副本再 `-RepoRoot D:\Projects\Dalamud\MuAi` 运行）；推送 MuAi 后 GitHub Actions `validate` 也会再跑。
  6. `git push origin main`（源码仓库与 MuAi 仓库均推）；发布后用 `raw.githubusercontent.com` 的固定链接 HEAD 请求确认 200、下载 zip 核对 SHA256 与 BUILDINFO 一致。
- 工作副本约定：日常改动在交付目录 `outputs\PluginManager` 完成后同步源文件（不含 `bin/obj/.git`）到 `D:\Projects\Dalamud\PluginManager`，再在后者执行 git 提交/推送；`bin\Release` 同步覆盖到 `F:\FF14\XIVLauncherTestPlugin\PluginManager`（含 `images\icon.png`）供本地开发插件验证。
