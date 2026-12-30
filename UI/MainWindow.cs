using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using PluginManager.Core;
using PluginManager.Runtime;

namespace PluginManager.UI;

/// <summary>卫月插件管理器主窗口：快捷操作 / 插件列表 / 常驻集合 / 情景模式（互斥集合）。</summary>
internal sealed class MainWindow : Window
{
    private const float GroupRowHeight = 34f;
    private const float GroupRowActionWidth = 56f;
    private const long AutoRefreshIntervalMs = 1000;
    private const float QuickButtonSpacing = 8f;
    private const float PluginIconSize = 46f;
    private const float SwitchWidth = 42f;
    private const float SwitchHeight = 22f;
    private const float PluginActionsWidth = 140f;

    // 首页收藏夹条目尺寸
    private const float FavoriteIconSize = 22f;
    private const float FavoriteSwitchWidth = 36f;
    private const float FavoriteSwitchHeight = 18f;
    private const float FavoriteChipHeight = 32f;
    private const float FavoriteChipPadding = 8f;
    private const float MemberIconSize = 20f;
    private const string FavoriteDragPayloadType = "PM_FAVORITE";

    // 首页常驻集合条目：与收藏夹条目同款底板与图形开关，但无图标、名称栏更窄（6 个汉字宽）
    private const int PersistentNameMaxCharacters = 6;

    private static readonly Vector4 Accent = new(0.55f, 0.75f, 1.00f, 1f);
    private static readonly Vector4 Green = new(0.45f, 0.85f, 0.55f, 1f);
    private static readonly Vector4 Yellow = new(0.95f, 0.78f, 0.40f, 1f);
    private static readonly Vector4 Red = new(0.95f, 0.48f, 0.45f, 1f);
    private static readonly Vector4 Gray = new(0.62f, 0.64f, 0.70f, 1f);
    private static readonly Vector4 Dim = new(0.45f, 0.47f, 0.52f, 1f);
    private static readonly Vector4 Gold = new(0.95f, 0.80f, 0.45f, 1f);
    private static readonly Vector4 Teal = new(0.45f, 0.85f, 0.80f, 1f);
    private static readonly Vector4 Favorite = new(0.98f, 0.66f, 0.74f, 1f);

    private static readonly Vector4 ButtonOn = new(0.15f, 0.38f, 0.30f, 1f);
    private static readonly Vector4 ButtonOnHovered = new(0.18f, 0.46f, 0.36f, 1f);
    private static readonly Vector4 ButtonOnActive = new(0.12f, 0.32f, 0.26f, 1f);
    private static readonly Vector4 ButtonOff = new(0.42f, 0.24f, 0.24f, 1f);
    private static readonly Vector4 ButtonOffHovered = new(0.50f, 0.28f, 0.28f, 1f);
    private static readonly Vector4 ButtonOffActive = new(0.36f, 0.20f, 0.20f, 1f);

    private readonly Configuration _config;
    private readonly PluginManagerController _controller;

    // ---- 插件列表页 ----
    private string _search = string.Empty;
    private int _filterIndex;
    private readonly string[] _filterLabels = { "全部", "运行中", "已关闭", "失败 / 不兼容", "已分组", "未分组" };
    private long _lastScanAt;

    // ---- 集合页 ----
    private string? _selectedPersistentId;
    private string? _selectedExclusiveId;
    private GroupType? _creatingType;
    private string _newGroupName = string.Empty;
    private string? _newGroupError;
    private bool _focusNewGroupInput;
    private string _renameBuffer = string.Empty;
    private string? _renameGroupId; // 非 null 表示正在编辑该集合的名称
    private string? _renameError;
    private bool _focusEditNameInput;
    private string? _pendingDeleteGroupId;
    private bool _openDeletePopup;

    // ---- 收藏夹拖动排序（管理） ----
    private bool _favoriteManageMode;
    private int _dragFavoriteIndex = -1;

    // ---- 窗口最小尺寸（首次绘制时按 3 列收藏夹宽度动态计算） ----
    private bool _minWindowApplied;

    // ---- 从原生合集导入弹窗 ----
    private bool _openImportModal;
    private GroupType _importKind = GroupType.Persistent;
    private List<ImportSource> _nativeCollections = new();
    private List<bool> _importChecked = new();
    private string? _importError;

    public MainWindow(Configuration config, PluginManagerController controller)
        : base("卫月插件管理器###MuAiPluginManagerMain")
    {
        _config = config;
        _controller = controller;

        // 紧凑默认尺寸；最小宽度在首次绘制时按「3 列收藏夹略多一点」用实际字体宽度动态计算（见 ApplyInitialWindowMetrics）。
        Size = new Vector2(720, 456);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(720, 456),
            MaximumSize = new Vector2(4096, 2160),
        };
    }

    public override void OnOpen()
    {
        _controller.Refresh();
        _lastScanAt = Environment.TickCount64;
        _creatingType = null;
        _newGroupError = null;
        _pendingDeleteGroupId = null;
        ResetRenameState();
    }

    /// <summary>
    /// 首次绘制时按实际字体计算窗口最小宽度：略大于 3 列收藏夹条目并排
    /// （3×收藏条目固定宽 + 2 个间距 + 窗口左右内边距 + 预留竖向滚动条 + 少量余量），默认尺寸同步收紧到这个宽度。
    /// </summary>
    private void ApplyInitialWindowMetrics()
    {
        _minWindowApplied = true;
        var minWidth = MathF.Ceiling(FavoriteChipWidth() * 3f + QuickButtonSpacing * 2f + 16f + 14f + 12f);
        var minHeight = 456f;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(minWidth, minHeight),
            MaximumSize = new Vector2(4096f, 2160f),
        };
        Size = new Vector2(minWidth, minHeight);
    }

    public override void Draw()
    {
        if (!_minWindowApplied)
            ApplyInitialWindowMetrics();

        AutoRefresh();

        // 统计行（已安装 / 已开启 / 运行中）固定在窗口最下面左下角：先为底部这一行预留高度，
        // 页签内容在子窗口内占满其余高度，表格/列表按子窗口可用高度自适应。
        var footerReserve = ImGui.GetTextLineHeight() + ImGui.GetStyle().ItemSpacing.Y + 2f;
        var tabAreaHeight = Math.Max(160f, ImGui.GetContentRegionAvail().Y - footerReserve);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        var beginTabArea = ImGui.BeginChild("##pmTabArea", new Vector2(0f, tabAreaHeight), false);
        ImGui.PopStyleVar();
        if (beginTabArea)
            DrawTabs();
        ImGui.EndChild();

        DrawFooter();

        DrawDeleteConfirmPopup();
        DrawImportPopup();
    }

    // ==================== 顶部与底部 ====================

    private void AutoRefresh()
    {
        if (!_controller.IsAvailable)
            return;

        var now = Environment.TickCount64;
        if (now - _lastScanAt < AutoRefreshIntervalMs)
            return;

        _controller.Refresh();
        _lastScanAt = now;
    }

    private void DrawFooter()
    {
        // 窗口最下面左下角：只显示一行统计「已安装 · 已开启 · 运行中」（不含管理器自身）。
        // 忙碌时同一行最右侧显示黄色「处理中…」；统计文字按剩余宽度截断（悬停看全文）。
        var plugins = _controller.Plugins.Where(p => !p.IsSelf).ToList();
        var installed = plugins.Count;
        var want = plugins.Count(p => p.WantEnabled);
        var loaded = plugins.Count(p => p.IsLoaded);

        var busy = _controller.IsBusy;
        var busyText = "处理中…";

        var reserve = busy ? ImGui.CalcTextSize(busyText).X + 10f : 0f;
        var stats = $"已安装 {installed} · 已开启 {want} · 运行中 {loaded}";
        var statsMaxWidth = Math.Max(120f, ImGui.GetContentRegionAvail().X - reserve);
        ImGui.TextDisabled(FitText(stats, statsMaxWidth));
        if (ImGui.IsItemHovered() && ImGui.CalcTextSize(stats).X > statsMaxWidth)
            ImGui.SetTooltip(stats);

        if (busy)
        {
            SameLineRight(ImGui.CalcTextSize(busyText).X);
            ImGui.TextColored(Yellow, busyText);
        }
    }

    private void DrawTabs()
    {
        if (_controller.InitError != null)
        {
            ImGui.Spacing();
            ImGui.TextColored(Red, _controller.InitError);
            ImGui.TextWrapped("当前 Dalamud 版本的内部插件管理接口与本插件不匹配，暂时无法管理插件。请查看 Dalamud 日志或联系插件作者更新。");
            return;
        }

        if (!ImGui.BeginTabBar("##pmTabs"))
            return;

        if (ImGui.BeginTabItem("快捷操作"))
        {
            DrawQuickTab();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("插件列表"))
        {
            DrawPluginTab();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("常驻集合"))
        {
            DrawGroupTab(GroupType.Persistent);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("情景模式"))
        {
            DrawGroupTab(GroupType.Exclusive);
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    private void DrawDeleteConfirmPopup()
    {
        if (_openDeletePopup)
        {
            ImGui.OpenPopup("删除集合##pmDeletePopup");
            _openDeletePopup = false;
        }

        if (!ImGui.BeginPopupModal("删除集合##pmDeletePopup", ImGuiWindowFlags.AlwaysAutoResize))
            return;

        var group = _pendingDeleteGroupId == null ? null : GroupPlanner.FindGroup(_config, _pendingDeleteGroupId);
        if (group == null)
        {
            _pendingDeleteGroupId = null;
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        var kindText = group.Type == GroupType.Persistent ? "常驻集合" : "情景模式";
        ImGui.TextColored(Red, $"确定删除{kindText}「{group.Name}」吗？");
        ImGui.TextWrapped("删除后不可恢复。若该集合正处于开启/激活状态，其成员插件会按规则关闭（仍被其他已启用集合持有的除外）。");
        ImGui.Spacing();

        if (ImGui.Button("删除##pmDeleteYes", new Vector2(110f, 0f)))
        {
            var groupId = group.Id;
            var groupName = group.Name;
            ExecuteGroupOp($"删除{kindText}「{groupName}」", () => GroupPlanner.DeleteGroup(_config, groupId));
            if (_selectedPersistentId == groupId)
                _selectedPersistentId = null;
            if (_selectedExclusiveId == groupId)
                _selectedExclusiveId = null;
            ResetRenameState();
            _pendingDeleteGroupId = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("取消##pmDeleteNo", new Vector2(110f, 0f)))
        {
            _pendingDeleteGroupId = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    // ==================== 快捷操作页 ====================

    private void DrawQuickTab()
    {
        var busy = _controller.IsBusy;
        var exclusiveGroups = _config.Groups.Where(g => g.Type == GroupType.Exclusive).ToList();
        var persistentGroups = _config.Groups.Where(g => g.Type == GroupType.Persistent).ToList();
        var active = GroupPlanner.GetActiveExclusive(_config);

        // ---- 情景模式 ----
        ImGui.TextColored(Accent, "情景模式");
        ImGui.SameLine(0f, 10f);
        ImGui.TextDisabled(active == null ? "当前：无" : $"当前：{active.Name}");
        ImGui.Separator();

        if (exclusiveGroups.Count == 0)
        {
            ImGui.TextDisabled("还没有情景模式。到「情景模式」页新建集合并添加插件后，这里会出现一键切换按钮。");
        }
        else
        {
            var lineRight = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            var hasPrev = false;
            // 情景按钮统一宽度：按 6 个汉字宽排版；名称超 6 个字符只显示前 4 个 + "..."（悬停看全名）。
            // 当前激活项不再写“当前”文字，改用绿色高亮底板 + 亮白文字作图形化区分。
            var scenarioButtonWidth = ScenarioButtonWidth();

            ImGui.BeginDisabled(busy);
            foreach (var g in exclusiveGroups)
            {
                var isActive = active != null && active.Id == g.Id;
                var text = ScenarioNameDisplay.Format(g.Name);

                if (hasPrev && ImGui.GetItemRectMax().X + QuickButtonSpacing + scenarioButtonWidth <= lineRight)
                    ImGui.SameLine(0f, QuickButtonSpacing);

                if (isActive)
                {
                    PushButtonColors(ButtonOn, ButtonOnHovered, ButtonOnActive);
                    ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 1f, 1f, 1f));
                }

                if (ImGui.Button($"{text}##pmQuickSwitch_{g.Id}", new Vector2(scenarioButtonWidth, 0f)) && !isActive)
                    ExecuteGroupOp($"切换到情景模式「{g.Name}」", () => GroupPlanner.SwitchExclusive(_config, g.Id));

                if (isActive)
                {
                    ImGui.PopStyleColor();
                    PopButtonColors();
                }

                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(isActive ? $"当前情景：{g.Name}" : g.Name);

                hasPrev = true;
            }
            ImGui.EndDisabled();

            // 「关闭当前情景」单独一行，放在情景模式区域最下面。
            ImGui.Spacing();
            ImGui.BeginDisabled(active == null || busy);
            PushButtonColors(ButtonOff, ButtonOffHovered, ButtonOffActive);
            if (ImGui.Button("关闭当前情景##pmQuickDeactivate", new Vector2(QuickButtonWidth("关闭当前情景"), 0f)) && active != null)
                ExecuteGroupOp($"关闭情景模式「{active.Name}」", () => GroupPlanner.DeactivateExclusive(_config));
            PopButtonColors();
            ImGui.EndDisabled();

            ImGui.Spacing();
            ImGui.TextWrapped("点击情景即切换：开启该情景的成员，关闭其他互斥集合独有的插件；切换前后都有的插件不动；已开启常驻集合中的插件不会被关闭。");
        }

        // ---- 常驻集合 ----
        ImGui.Spacing();
        ImGui.TextColored(Accent, "常驻集合");
        ImGui.SameLine(0f, 10f);
        ImGui.TextDisabled($"{persistentGroups.Count} 个");
        ImGui.Separator();

        if (persistentGroups.Count == 0)
        {
            ImGui.TextDisabled("还没有常驻集合。到「常驻集合」页新建并把插件加入后，这里可以一键开启/关闭整个集合。");
        }
        else
        {
            // 与收藏夹条目同款风格：圆角底板 + 名称 + 图形化开关（不用文字写“已开启”），但无图标、宽度更窄（名称栏 6 个汉字宽）。
            // 点击开关即开启/关闭整个常驻集合。
            var persistentLineRight = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            var hasPersistentPrev = false;
            var chipWidth = PersistentChipWidth();
            foreach (var g in persistentGroups)
            {
                if (hasPersistentPrev && ImGui.GetItemRectMax().X + QuickButtonSpacing + chipWidth <= persistentLineRight)
                    ImGui.SameLine(0f, QuickButtonSpacing);

                DrawPersistentChip(g, busy);
                hasPersistentPrev = true;
            }

            ImGui.Spacing();
            ImGui.PushStyleColor(ImGuiCol.Text, Dim);
            ImGui.TextWrapped("点击开关即开启/关闭整个常驻集合：常驻集合开启期间其中插件一直保持开启；多个集合同持有一个插件时，需要全部关闭该插件才会关闭。");
            ImGui.PopStyleColor();
        }

        // ---- 收藏夹（全局唯一的特殊合集；放在首页最下面；没有已安装的收藏插件时整段不显示） ----
        var favorites = CollectFavoriteEntries();
        if (favorites.Count > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(Favorite, "收藏夹");
            // 标题不显示数量；管理按钮紧跟「收藏夹」三个字，用排序图标（上下双箭头）表示，不写“管理/取消”文字。
            ImGui.SameLine(0f, 6f);
            if (DrawFavoriteManageIconButton(_favoriteManageMode))
            {
                _favoriteManageMode = !_favoriteManageMode;
                _dragFavoriteIndex = -1;
            }

            ImGui.Separator();

            if (_favoriteManageMode)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Dim);
                ImGui.TextWrapped("按住收藏条目拖到另一个条目上即可调整顺序；再次点击标题旁的排序图标结束拖动调整。");
                ImGui.PopStyleColor();
            }

            var favoriteLineRight = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            var hasFavoritePrev = false;
            for (var i = 0; i < favorites.Count; i++)
            {
                var entry = favorites[i];
                var itemWidth = FavoriteChipWidth();
                if (hasFavoritePrev && ImGui.GetItemRectMax().X + QuickButtonSpacing + itemWidth <= favoriteLineRight)
                    ImGui.SameLine(0f, QuickButtonSpacing);

                DrawFavoriteItem(entry, busy, i, _favoriteManageMode);
                hasFavoritePrev = true;
            }
        }
        else
        {
            _favoriteManageMode = false;
            _dragFavoriteIndex = -1;
        }
    }

    /// <summary>收藏夹名称栏固定宽度 = 8 个汉字宽（按当前字体实际像素计算，字体缩放时同步变化）。</summary>
    private static float FavoriteNameMaxWidth() => ImGui.CalcTextSize("汉").X * FavoriteNameDisplay.MaxFullWidthCharacters;

    /// <summary>收藏夹条目固定宽度：内边距 + 图标 + 间距 + 8 个汉字宽的名称栏 + 间距 + 图形开关 + 内边距。</summary>
    private static float FavoriteChipWidth() =>
        FavoriteChipPadding * 2f + FavoriteIconSize + 6f + FavoriteNameMaxWidth() + 10f + FavoriteSwitchWidth;

    /// <summary>常驻集合条目名称栏固定宽度 = 6 个汉字宽（按当前字体实际像素计算，字体缩放时同步变化）。</summary>
    private static float PersistentNameMaxWidth() => ImGui.CalcTextSize("汉").X * PersistentNameMaxCharacters;

    /// <summary>常驻集合条目固定宽度（比收藏夹条目窄，无图标）：内边距 + 6 个汉字宽的名称栏 + 间距 + 图形开关 + 内边距。</summary>
    private static float PersistentChipWidth() =>
        FavoriteChipPadding * 2f + PersistentNameMaxWidth() + 10f + FavoriteSwitchWidth;

    /// <summary>
    /// 首页条目的显示名（收藏夹 / 常驻集合共用）：能放下就完整显示；放不下时，英文名改用首字母缩写
    /// （缩写仍放不下再省略截断），中文等非英文名直接省略截断。悬停条目可看完整名称。
    /// </summary>
    private static string ChipDisplayName(string name, float maxWidth)
    {
        if (ImGui.CalcTextSize(name).X <= maxWidth)
            return name;

        if (FavoriteNameDisplay.IsEnglishName(name))
            return FitText(FavoriteNameDisplay.AbbreviateEnglish(name), maxWidth);

        return FitText(name, maxWidth);
    }

    private static string FavoriteDisplayName(string name) => ChipDisplayName(name, FavoriteNameMaxWidth());

    private static string PersistentDisplayName(string name) => ChipDisplayName(name, PersistentNameMaxWidth());

    /// <summary>按配置顺序收集「已安装且非自身」的收藏插件（未安装的收藏项不显示，也不参与排序下标）。</summary>
    private List<PluginEntry> CollectFavoriteEntries()
    {
        var list = new List<PluginEntry>();
        foreach (var favoriteName in _config.Favorites)
        {
            var entry = FindEntry(favoriteName);
            if (entry != null && !entry.IsSelf)
                list.Add(entry);
        }

        return list;
    }

    /// <summary>把界面上下标为 from/to 的收藏条目调换位置（经 GroupPlanner.MoveFavorite 改配置并立即保存）。</summary>
    private void MoveFavoriteByDisplayedIndex(int from, int to)
    {
        var shown = CollectFavoriteEntries();
        if (from < 0 || from >= shown.Count || to < 0 || to >= shown.Count || from == to)
            return;

        if (GroupPlanner.MoveFavorite(_config, shown[from].InternalName, shown[to].InternalName))
            _config.Save();
    }

    /// <summary>
    /// 首页收藏夹条目：图标 + 名称 + 图形化开关（用胶囊滑块的颜色与圆钮位置表示开关，不用文字）。
    /// 普通模式：点击滑块单独开关该插件——被已开启常驻集合/当前情景持有时锁定为开（压暗不可点，悬停提示持有者），
    /// 处于关闭状态时可直接开启，未被锁定时可自由开关。
    /// 管理（拖动排序）模式：整块条目作为拖放源与拖放目标，按住拖到另一条目上即可调整收藏顺序（立即保存）；此时开关仅作图形展示。
    /// </summary>
    private void DrawFavoriteItem(PluginEntry p, bool busy, int index, bool manageMode)
    {
        var locked = GroupPlanner.IsLockedOn(_config, p.InternalName, out var holders);
        var isOn = p.IsChecked;
        var canToggle = !manageMode && !busy && !locked && !p.IsBusyState;

        // 条目固定宽度（8 个汉字宽的名称栏）；放不下时英文名显示为首字母缩写，其它省略截断。
        var nameText = FavoriteDisplayName(p.Name);
        var width = FavoriteChipWidth();
        const float height = FavoriteChipHeight;
        var size = new Vector2(width, height);
        var p0 = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();

        var chipHovered = false;
        if (manageMode)
        {
            // 管理模式下先提交整块隐形按钮作为拖放项（同时承担布局占位）。
            ImGui.InvisibleButton($"##pmFavDrag_{p.InternalName}", size);
            chipHovered = ImGui.IsItemHovered();
        }

        // 圆角底板：开启时偏主题蓝，关闭时近透明浅色；管理模式悬停时描亮边提示可拖动。
        var bg = isOn ? new Vector4(0.20f, 0.31f, 0.48f, 0.95f) : new Vector4(1f, 1f, 1f, 0.06f);
        var borderColor = manageMode && chipHovered ? new Vector4(0.55f, 0.75f, 1f, 0.90f) : new Vector4(1f, 1f, 1f, 0.10f);
        drawList.AddRectFilled(p0, p0 + size, ImGui.GetColorU32(bg), 6f);
        drawList.AddRect(p0, p0 + size, ImGui.GetColorU32(borderColor), 6f);

        // 图标
        var iconMin = p0 + new Vector2(FavoriteChipPadding, MathF.Round((height - FavoriteIconSize) * 0.5f));
        var texture = _controller.GetIcon(p) ?? _controller.DefaultIcon;
        if (texture != null)
        {
            var alpha = isOn ? 1f : 0.55f;
            drawList.AddImageRounded(texture.Handle, iconMin, iconMin + new Vector2(FavoriteIconSize, FavoriteIconSize),
                Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, alpha)), 4f);
        }
        else
        {
            drawList.AddRectFilled(iconMin, iconMin + new Vector2(FavoriteIconSize, FavoriteIconSize),
                ImGui.GetColorU32(new Vector4(0.20f, 0.24f, 0.32f, isOn ? 1f : 0.7f)), 4f);
            var initial = string.IsNullOrWhiteSpace(p.Name) ? "?" : p.Name.Substring(0, 1).ToUpperInvariant();
            var initialSize = ImGui.CalcTextSize(initial);
            drawList.AddText(iconMin + new Vector2(MathF.Round((FavoriteIconSize - initialSize.X) * 0.5f), MathF.Round((FavoriteIconSize - initialSize.Y) * 0.5f)),
                ImGui.GetColorU32(new Vector4(0.85f, 0.90f, 1f, isOn ? 1f : 0.7f)), initial);
        }

        // 名称
        var namePos = p0 + new Vector2(FavoriteChipPadding + FavoriteIconSize + 6f, MathF.Round((height - ImGui.GetTextLineHeight()) * 0.5f));
        drawList.AddText(namePos, ImGui.GetColorU32(isOn ? new Vector4(0.96f, 0.97f, 1f, 1f) : new Vector4(0.74f, 0.78f, 0.86f, 1f)), nameText);

        var switchPos = p0 + new Vector2(width - FavoriteChipPadding - FavoriteSwitchWidth, MathF.Round((height - FavoriteSwitchHeight) * 0.5f));

        if (manageMode)
        {
            // 管理模式：开关只画图形不可点；整块条目既是拖放源也是拖放目标。
            DrawToggleSwitchVisual(switchPos, isOn, !locked && !p.IsBusyState, false, FavoriteSwitchWidth, FavoriteSwitchHeight);

            if (ImGui.BeginDragDropSource())
            {
                _dragFavoriteIndex = index;
                ImGui.SetDragDropPayload(FavoriteDragPayloadType, new byte[] { 1 }, (ImGuiCond)0);
                ImGui.TextUnformatted("收藏：" + p.Name);
                ImGui.EndDragDropSource();
            }

            if (ImGui.BeginDragDropTarget())
            {
                var payload = ImGui.AcceptDragDropPayload(FavoriteDragPayloadType, (ImGuiDragDropFlags)0);
                if (!payload.IsNull && payload.IsDelivery() && _dragFavoriteIndex >= 0 && _dragFavoriteIndex != index)
                {
                    MoveFavoriteByDisplayedIndex(_dragFavoriteIndex, index);
                    _dragFavoriteIndex = -1;
                }
                ImGui.EndDragDropTarget();
            }

            if (chipHovered)
                ImGui.SetTooltip(nameText != p.Name ? p.Name + "\n按住拖动调整收藏夹顺序" : "按住拖动调整收藏夹顺序");
            return;
        }

        // 普通模式：图形化开关是唯一可点击区域（状态完全用颜色与圆钮位置表达）。
        ImGui.SetCursorScreenPos(switchPos);
        var clicked = DrawToggleSwitch($"##pmFavToggle_{p.InternalName}", isOn, canToggle, out var hovered, FavoriteSwitchWidth, FavoriteSwitchHeight);
        if (hovered)
            ImGui.SetTooltip(BuildToggleTooltip(p, busy, locked, holders));
        if (clicked)
        {
            var target = !isOn;
            try
            {
                var changes = GroupPlanner.ManualToggle(_config, p.InternalName, target);
                if (!_controller.TryApply(target ? $"开启收藏插件「{p.Name}」" : $"关闭收藏插件「{p.Name}」", changes, announceInChat: false))
                    ShowNotice("上一项操作还在执行，请稍候");
            }
            catch (Exception ex)
            {
                ShowNotice(ex.Message);
            }
        }

        // 名称被缩写或截断时，悬停名称区域显示完整名称（开关区域的提示由开关自己给出）。
        if (nameText != p.Name && ImGui.IsMouseHoveringRect(p0, p0 + new Vector2(width - FavoriteChipPadding - FavoriteSwitchWidth - 2f, height)))
            ImGui.SetTooltip(p.Name);

        // 用等尺寸 Dummy 占位，供外层按 GetItemRectMax() 自动换行；Dummy 不参与命中，不影响开关点击。
        ImGui.SetCursorScreenPos(p0);
        ImGui.Dummy(size);
    }

    /// <summary>
    /// 首页常驻集合条目：与收藏夹条目同款圆角底板 + 名称 + 图形化开关（不用文字写“已开启”），
    /// 但没有插件图标、宽度更窄（名称栏 6 个汉字宽）。点击开关即开启/关闭整个常驻集合。
    /// </summary>
    private void DrawPersistentChip(PluginGroup g, bool busy)
    {
        var isOn = g.Enabled;
        var nameText = PersistentDisplayName(g.Name);
        var width = PersistentChipWidth();
        const float height = FavoriteChipHeight;
        var size = new Vector2(width, height);
        var p0 = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();

        // 圆角底板：开启时偏主题蓝，关闭时近透明浅色（与收藏夹条目一致）。
        var bg = isOn ? new Vector4(0.20f, 0.31f, 0.48f, 0.95f) : new Vector4(1f, 1f, 1f, 0.06f);
        drawList.AddRectFilled(p0, p0 + size, ImGui.GetColorU32(bg), 6f);
        drawList.AddRect(p0, p0 + size, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.10f)), 6f);

        // 名称（无图标，从左侧内边距开始）
        var namePos = p0 + new Vector2(FavoriteChipPadding, MathF.Round((height - ImGui.GetTextLineHeight()) * 0.5f));
        drawList.AddText(namePos, ImGui.GetColorU32(isOn ? new Vector4(0.96f, 0.97f, 1f, 1f) : new Vector4(0.74f, 0.78f, 0.86f, 1f)), nameText);

        // 收藏夹同款图形化开关：唯一可点击区域（状态完全用颜色与圆钮位置表达）。
        var switchPos = p0 + new Vector2(width - FavoriteChipPadding - FavoriteSwitchWidth, MathF.Round((height - FavoriteSwitchHeight) * 0.5f));
        ImGui.SetCursorScreenPos(switchPos);
        var clicked = DrawToggleSwitch($"##pmPersistentToggle_{g.Id}", isOn, !busy, out var hovered, FavoriteSwitchWidth, FavoriteSwitchHeight);
        if (hovered)
            ImGui.SetTooltip(busy
                ? "正在执行其他操作，请稍候"
                : isOn
                    ? $"点击关闭常驻集合「{g.Name}」（{g.Plugins.Count} 个插件）"
                    : $"点击开启常驻集合「{g.Name}」（{g.Plugins.Count} 个插件）");
        if (clicked)
        {
            if (isOn)
                ExecuteGroupOp($"关闭常驻集合「{g.Name}」", () => GroupPlanner.DisablePersistent(_config, g.Id));
            else
                ExecuteGroupOp($"开启常驻集合「{g.Name}」", () => GroupPlanner.EnablePersistent(_config, g.Id));
        }

        // 名称被缩写或截断时，悬停名称区域显示完整名称（开关区域的提示由开关自己给出）。
        if (nameText != g.Name && ImGui.IsMouseHoveringRect(p0, p0 + new Vector2(width - FavoriteChipPadding - FavoriteSwitchWidth - 2f, height)))
            ImGui.SetTooltip(g.Name);

        // 用等尺寸 Dummy 占位，供外层按 GetItemRectMax() 自动换行；Dummy 不参与命中，不影响开关点击。
        ImGui.SetCursorScreenPos(p0);
        ImGui.Dummy(size);
    }

    // ==================== 插件列表页 ====================

    private void DrawPluginTab()
    {
        // 管理器自身不显示在插件列表中，也不计入“显示 x / y”的总数。
        var all = _controller.Plugins.Where(p => !p.IsSelf).ToList();
        var query = _search.Trim();
        var filtered = new List<PluginEntry>();
        foreach (var p in all)
        {
            if (query.Length > 0
                && p.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                && p.InternalName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                && p.Author.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                && (p.Manifest?.Punchline ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            if (!MatchesFilter(p))
                continue;

            filtered.Add(p);
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("搜索");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(240f);
        ImGui.InputText("##pmSearch", ref _search, 64);

        ImGui.SameLine(0f, 12f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("筛选");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(150f);
        ImGui.Combo("##pmFilter", ref _filterIndex, _filterLabels, _filterLabels.Length);

        // 「刷新」按钮放在插件列表页签的工具条右侧（重新扫描已安装插件快照）。
        var countText = $"显示 {filtered.Count} / {all.Count}";
        SameLineRight(64f + 10f + ImGui.CalcTextSize(countText).X);
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(countText);

        SameLineRight(64f);
        ImGui.BeginDisabled(_controller.IsBusy);
        if (ImGui.Button("刷新##pmPluginRefresh", new Vector2(60f, 0f)))
        {
            _controller.Refresh();
            _lastScanAt = Environment.TickCount64;
        }
        ImGui.EndDisabled();

        ImGui.Spacing();

        // Resizable：允许鼠标拖动列边界调整「插件 / 状态」宽度；不加 NoSavedSettings，拖动后的宽度在当前会话内保持。
        var tableFlags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV
                         | ImGuiTableFlags.SizingStretchProp;
        var tableSize = new Vector2(0f, Math.Max(140f, ImGui.GetContentRegionAvail().Y - 4f));
        if (!ImGui.BeginTable("##pmPluginTable", 2, tableFlags, tableSize))
            return;

        // 冻结表头行：只有插件行参与滚动，列标题固定在上方。
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("插件", ImGuiTableColumnFlags.WidthStretch, 4.2f);
        ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthStretch, 1.8f);
        ImGui.TableHeadersRow();

        var busy = _controller.IsBusy;
        if (filtered.Count == 0)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("没有匹配的插件。");
        }

        foreach (var p in filtered)
        {
            var locked = GroupPlanner.IsLockedOn(_config, p.InternalName, out var holders);

            ImGui.TableNextRow();

            ImGui.TableSetColumnIndex(0);
            DrawPluginRow(p, busy, locked, holders);

            ImGui.TableSetColumnIndex(1);
            DrawPluginStateCell(p, locked);
        }

        ImGui.EndTable();
    }

    private bool MatchesFilter(PluginEntry p)
    {
        return _filterIndex switch
        {
            1 => p.IsLoaded,
            2 => !p.IsLoaded && !p.WantEnabled,
            3 => p.IsErrorState || p.IsOutdated || p.IsBanned || p.IsOrphaned || p.IsDecommissioned || (p.WantEnabled && !p.IsLoaded),
            4 => GroupPlanner.IsManaged(_config, p.InternalName),
            5 => !GroupPlanner.IsManaged(_config, p.InternalName),
            _ => true,
        };
    }

    /// <summary>
    /// 「插件」列的一行：与卫月原生插件列表一致的排版——
    /// 左侧图标，右侧两行文字（名称 + 版本 + 来源地址 / 作者 + 一句话简介），最右侧靠右对齐开关与「合集管理」。
    /// 用嵌套两列表格实现：左列自适应放信息，右列定宽放操作，天然右对齐。
    /// </summary>
    private void DrawPluginRow(PluginEntry p, bool busy, bool locked, List<string> holders)
    {
        if (!ImGui.BeginTable($"##pmRow_{p.InternalName}", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
            return;

        ImGui.TableSetupColumn("info", ImGuiTableColumnFlags.WidthStretch, 1.0f);
        ImGui.TableSetupColumn("actions", ImGuiTableColumnFlags.WidthFixed, PluginActionsWidth);
        ImGui.TableNextRow();

        ImGui.TableSetColumnIndex(0);
        DrawPluginInfo(p);

        ImGui.TableSetColumnIndex(1);
        DrawPluginActions(p, busy, locked, holders);

        ImGui.EndTable();
    }

    private void DrawPluginInfo(PluginEntry p)
    {
        ImGui.BeginGroup();

        DrawPluginIcon(p, PluginIconSize);

        ImGui.SameLine(0f, 10f);
        ImGui.BeginGroup();
        var textWidth = Math.Max(80f, ImGui.GetContentRegionAvail().X - 4f);

        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8f, 3f));

        // 第一行：名称 + 版本 +（开发 / 测试）+ 来源地址（清单 RepoUrl，没有则退回内部名）
        var used = 0f;
        var nameText = FitText(p.Name, textWidth * 0.58f);
        ImGui.TextUnformatted(nameText);
        if (ImGui.IsItemHovered() && nameText.Length < p.Name.Length)
            ImGui.SetTooltip(p.Name);
        used += ImGui.CalcTextSize(nameText).X;

        var versionText = p.Version?.Trim() ?? string.Empty;
        if (versionText.Length > 0 && used + 8f + 44f < textWidth)
        {
            ImGui.SameLine(0f, 8f);
            ImGui.TextColored(Dim, versionText);
            used += 8f + ImGui.CalcTextSize(versionText).X;
        }

        if (p.IsDev && used + 8f + 34f < textWidth)
        {
            ImGui.SameLine(0f, 8f);
            ImGui.TextColored(Gold, "开发");
            used += 8f + ImGui.CalcTextSize("开发").X;
        }

        if (p.IsTesting && used + 8f + 34f < textWidth)
        {
            ImGui.SameLine(0f, 8f);
            ImGui.TextColored(Teal, "测试");
            used += 8f + ImGui.CalcTextSize("测试").X;
        }

        var source = string.IsNullOrWhiteSpace(p.Manifest?.RepoUrl) ? p.InternalName : p.Manifest!.RepoUrl!.Trim();
        var sourceMaxWidth = textWidth - used - 10f;
        if (sourceMaxWidth > 24f)
        {
            ImGui.SameLine(0f, 10f);
            ImGui.TextColored(Dim, FitText(source, sourceMaxWidth));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(source);
        }

        // 第二行：作者 + 一句话简介
        var author = string.IsNullOrWhiteSpace(p.Manifest?.Author) ? "未知作者" : p.Manifest!.Author!.Trim();
        var authorText = FitText(author, textWidth * 0.4f);
        ImGui.TextColored(Gray, authorText);
        if (ImGui.IsItemHovered() && authorText.Length < author.Length)
            ImGui.SetTooltip(author);
        var authorWidth = ImGui.CalcTextSize(authorText).X;

        var punchline = FirstLine(p.Manifest?.Punchline);
        if (punchline.Length > 0)
        {
            var punchMaxWidth = textWidth - authorWidth - 8f;
            if (punchMaxWidth > 24f)
            {
                ImGui.SameLine(0f, 8f);
                ImGui.TextColored(Dim, FitText(punchline, punchMaxWidth));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(punchline);
            }
        }

        ImGui.PopStyleVar();

        ImGui.EndGroup();
        ImGui.EndGroup();
    }

    /// <summary>「插件」列右侧操作区：开关 + 合集管理，垂直居中于信息区。</summary>
    private void DrawPluginActions(PluginEntry p, bool busy, bool locked, List<string> holders)
    {
        var start = ImGui.GetCursorScreenPos();
        var disabled = busy || locked || p.IsSelf || p.IsBusyState;
        var isChecked = p.IsChecked;

        var yOffset = Math.Max(0f, (PluginIconSize - SwitchHeight) * 0.5f);
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + yOffset));

        var clicked = DrawToggleSwitch($"##pmToggle_{p.InternalName}", isChecked, !disabled, out var switchHovered);
        if (switchHovered)
            ImGui.SetTooltip(BuildToggleTooltip(p, busy, locked, holders));

        if (clicked)
        {
            var target = !isChecked;
            try
            {
                var changes = GroupPlanner.ManualToggle(_config, p.InternalName, target);
                if (!_controller.TryApply(target ? $"手动开启「{p.Name}」" : $"手动关闭「{p.Name}」", changes, announceInChat: false))
                    ShowNotice("上一项操作还在执行，请稍候");
            }
            catch (Exception ex)
            {
                ShowNotice(ex.Message);
            }
        }

        ImGui.SameLine(0f, 8f);
        DrawGroupManageButton(p, busy);
    }

    private static string BuildToggleTooltip(PluginEntry p, bool busy, bool locked, List<string> holders)
    {
        if (p.IsSelf)
            return "不能在此关闭管理器自身";
        if (locked)
            return "由" + string.Join("、", holders) + "保持开启，无法单独关闭；请先关闭集合或把插件移出成员";
        if (p.IsBusyState)
            return "插件正在加载或卸载，请稍候";
        if (busy)
            return "正在执行其他操作，请稍候";
        return p.IsChecked ? "点击关闭该插件" : "点击开启该插件";
    }

    /// <summary>胶囊形开关（交互）：在当前位置画开关并接收点击；绘制细节见 <see cref="DrawToggleSwitchVisual"/>。</summary>
    private static bool DrawToggleSwitch(string id, bool value, bool enabled, out bool hovered, float width = SwitchWidth, float height = SwitchHeight)
    {
        var min = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, height);

        ImGui.InvisibleButton(id, size);
        hovered = ImGui.IsItemHovered(enabled ? ImGuiHoveredFlags.None : ImGuiHoveredFlags.AllowWhenDisabled);
        var clicked = enabled && ImGui.IsItemClicked();

        DrawToggleSwitchVisual(min, value, enabled, hovered, width, height);
        return clicked;
    }

    /// <summary>
    /// 纯绘制胶囊开关（不创建任何 ImGui 项）：开启时圆钮在右、蓝色轨道；关闭时圆钮在左、灰色轨道。
    /// 禁用的视觉会保留状态色但压暗（被集合锁定 / 忙碌 / 自身）。收藏夹管理模式下用它画不可点的静态图形。
    /// </summary>
    private static void DrawToggleSwitchVisual(Vector2 min, bool value, bool enabled, bool hovered, float width, float height)
    {
        var max = min + new Vector2(width, height);
        var drawList = ImGui.GetWindowDrawList();
        var radius = height * 0.5f;
        var knobInset = 3f * (height / SwitchHeight);
        var borderThickness = 1.2f * (height / SwitchHeight);

        if (!enabled)
        {
            // 禁用（被集合锁定 / 忙碌 / 自身）：保留状态色但压暗。
            var trackDisabled = value ? new Vector4(0.34f, 0.46f, 0.66f, 0.55f) : new Vector4(0.32f, 0.34f, 0.38f, 0.55f);
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(trackDisabled), radius);
            var knobDisabled = new Vector2(value ? max.X - radius : min.X + radius, min.Y + radius);
            drawList.AddCircleFilled(knobDisabled, radius - knobInset, ImGui.GetColorU32(new Vector4(0.86f, 0.87f, 0.90f, 0.65f)), 20);
            return;
        }

        Vector4 track;
        if (value)
            track = hovered ? new Vector4(0.46f, 0.62f, 0.92f, 1f) : new Vector4(0.39f, 0.55f, 0.85f, 1f);
        else
            track = hovered ? new Vector4(0.44f, 0.46f, 0.52f, 1f) : new Vector4(0.34f, 0.36f, 0.42f, 1f);

        drawList.AddRectFilled(min, max, ImGui.GetColorU32(track), radius);
        // 很淡的内描边，让开关与深色背景分开。
        drawList.AddRect(min, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.10f)), radius, borderThickness);

        var knobCenter = new Vector2(value ? max.X - radius : min.X + radius, min.Y + radius);
        drawList.AddCircleFilled(knobCenter, radius - knobInset, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f)), 20);
    }

    private void DrawPluginIcon(PluginEntry p, float size)
    {
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(size, size);
        var drawList = ImGui.GetWindowDrawList();
        var texture = _controller.GetIcon(p) ?? _controller.DefaultIcon;

        if (texture != null)
        {
            var alpha = p.IsChecked ? 1f : 0.5f;
            drawList.AddImageRounded(texture.Handle, min, max, Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, alpha)), 9f);
        }
        else
        {
            // 图标缓存不可用（或插件没有图标来源）时的占位：圆角底色块 + 名称首字。
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(0.20f, 0.24f, 0.32f, 1f)), 9f);
            var initial = string.IsNullOrWhiteSpace(p.Name) ? "?" : p.Name.Substring(0, 1).ToUpperInvariant();
            var textSize = ImGui.CalcTextSize(initial);
            var textPos = min + new Vector2((size - textSize.X) * 0.5f, (size - textSize.Y) * 0.5f);
            drawList.AddText(textPos, ImGui.GetColorU32(new Vector4(0.80f, 0.86f, 0.96f, 1f)), initial);
        }

        ImGui.Dummy(new Vector2(size, size));
    }

    /// <summary>
    /// 「状态」列：运行状态 + 所属集合标签合并展示。开启/关闭/运行中这些开关本身已表达的状态不再用文字重复；
    /// 仅显示异常/过渡状态（未运行、加载中、加载失败、API 过时等）以及所属集合；被集合锁定时第二行提示「由集合保持」。
    /// </summary>
    private void DrawPluginStateCell(PluginEntry p, bool locked)
    {
        var (stateText, stateColor) = GetStateDisplay(p);
        var drew = false;

        if (stateText.Length > 0)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(stateColor, stateText);
            drew = true;
        }

        foreach (var g in _config.Groups)
        {
            if (!g.Plugins.Contains(p.InternalName, StringComparer.Ordinal))
                continue;

            var exclusive = g.Type == GroupType.Exclusive;
            var on = exclusive ? _config.ActiveExclusiveId == g.Id : g.Enabled;
            var color = on ? (exclusive ? Teal : Gold) : Dim;
            var text = (exclusive ? "情景·" : "常驻·") + g.Name;

            if (drew)
                ImGui.SameLine(0f, 10f);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(color, text);
            drew = true;
        }

        if (!drew)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("未分组");
        }

        if (locked)
            ImGui.TextColored(Dim, "由集合保持");
    }

    private void DrawGroupManageButton(PluginEntry p, bool busy)
    {
        var popupId = $"##pmManagePopup_{p.InternalName}";

        ImGui.BeginDisabled(busy);
        if (ImGui.Button($"合集管理##pmManage_{p.InternalName}", new Vector2(84f, 0f)))
            ImGui.OpenPopup(popupId);
        ImGui.EndDisabled();

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("管理该插件属于哪些常驻集合 / 情景模式");

        if (!ImGui.BeginPopup(popupId))
            return;

        ImGui.TextColored(Accent, FitText(p.Name, 300f));
        ImGui.TextDisabled("勾选即加入对应合集，取消即移出");
        ImGui.Separator();

        if (_config.Groups.Count == 0)
        {
            ImGui.TextDisabled("还没有常驻集合 / 情景模式。");
            ImGui.TextDisabled("可在「常驻集合」或「情景模式」页新建。");
        }
        else
        {
            DrawMembershipSection(p, busy, GroupType.Persistent, "常驻集合");
            ImGui.Separator();
            DrawMembershipSection(p, busy, GroupType.Exclusive, "情景模式");
        }

        ImGui.Separator();
        DrawFavoriteSection(p, busy);

        ImGui.EndPopup();
    }

    /// <summary>合集管理弹窗里的「收藏夹」区：全局唯一、只是归属标记，不影响集合规则与运行状态。</summary>
    private void DrawFavoriteSection(PluginEntry p, bool busy)
    {
        ImGui.TextColored(Favorite, "收藏夹");
        var isFavorite = GroupPlanner.IsFavorite(_config, p.InternalName);

        ImGui.BeginDisabled(busy);
        if (ImGui.Checkbox($"加入收藏夹##pmFavorite_{p.InternalName}", ref isFavorite))
        {
            if (isFavorite)
                GroupPlanner.AddFavorite(_config, p.InternalName);
            else
                GroupPlanner.RemoveFavorite(_config, p.InternalName);
            _config.Save();
        }
        ImGui.EndDisabled();

        ImGui.SameLine(0f, 10f);
        ImGui.TextDisabled("显示在快捷操作页，可随时开关");
    }

    private void DrawMembershipSection(PluginEntry p, bool busy, GroupType kind, string title)
    {
        var groups = _config.Groups.Where(g => g.Type == kind).ToList();
        ImGui.TextColored(kind == GroupType.Persistent ? Gold : Teal, title);

        if (groups.Count == 0)
        {
            ImGui.TextDisabled(kind == GroupType.Persistent ? "（还没有常驻集合）" : "（还没有情景模式）");
            return;
        }

        ImGui.BeginDisabled(busy);
        foreach (var g in groups)
        {
            var member = g.Plugins.Contains(p.InternalName, StringComparer.Ordinal);
            if (ImGui.Checkbox($"{g.Name}##pmMemberToggle_{p.InternalName}_{g.Id}", ref member))
            {
                if (member)
                {
                    ExecuteGroupOp($"把「{p.Name}」加入集合「{g.Name}」", () => GroupPlanner.AddToGroup(_config, g.Id, p.InternalName));
                }
                else
                {
                    ExecuteGroupOp($"从集合「{g.Name}」移出「{p.Name}」", () => GroupPlanner.RemoveFromGroup(_config, g.Id, p.InternalName));
                }
            }

            ImGui.SameLine(0f, 10f);
            var isOn = kind == GroupType.Persistent ? g.Enabled : _config.ActiveExclusiveId == g.Id;
            var stateText = kind == GroupType.Persistent
                ? (isOn ? "已开启" : "已关闭")
                : (isOn ? "当前情景" : "未激活");
            ImGui.TextColored(isOn ? (kind == GroupType.Persistent ? Gold : Teal) : Dim, stateText);
        }
        ImGui.EndDisabled();
    }

    // ==================== 集合页（常驻 / 互斥共用） ====================

    private void DrawGroupTab(GroupType kind)
    {
        var exclusive = kind == GroupType.Exclusive;

        if (!exclusive)
        {
            ImGui.TextDisabled("常驻集合开启后，其中插件一直保持开启；多个集合同持有一个插件时，要关闭全部相关集合该插件才会关闭。");
            ImGui.Spacing();
        }

        DrawGroupToolbar(kind);
        if (_creatingType == kind)
            DrawCreateGroupForm(kind);

        ImGui.Separator();

        var groups = _config.Groups.Where(g => g.Type == kind).ToList();
        var selectedId = exclusive ? _selectedExclusiveId : _selectedPersistentId;
        if (selectedId == null || groups.All(g => g.Id != selectedId))
            selectedId = groups.Count > 0 ? groups[0].Id : null;
        if (exclusive)
            _selectedExclusiveId = selectedId;
        else
            _selectedPersistentId = selectedId;

        var avail = ImGui.GetContentRegionAvail();
        var bodyHeight = Math.Max(160f, avail.Y - 2f);
        // 列表宽度按最长的集合名称自适应，保证名称完整显示（名称/插件数/操作三栏都不截断）。
        var listWidth = ComputeGroupListWidth(groups, avail.X);

        ImGui.BeginChild(exclusive ? "##pmExclusiveList" : "##pmPersistentList", new Vector2(listWidth, bodyHeight), true);
        DrawGroupList(groups, selectedId, kind);
        ImGui.EndChild();

        ImGui.SameLine();

        ImGui.BeginChild(exclusive ? "##pmExclusiveDetail" : "##pmPersistentDetail", new Vector2(0f, bodyHeight), true);
        var selected = selectedId == null ? null : groups.FirstOrDefault(g => g.Id == selectedId);
        if (selected == null)
            DrawEmptyDetail(kind);
        else
            DrawGroupDetail(selected);
        ImGui.EndChild();
    }

    /// <summary>集合页顶部工具条：新建 / 重新应用 / 从插件合集导入；情景模式页在按钮行下方单独一行显示当前情景。</summary>
    private void DrawGroupToolbar(GroupType kind)
    {
        var exclusive = kind == GroupType.Exclusive;
        var busy = _controller.IsBusy;
        var active = exclusive ? GroupPlanner.GetActiveExclusive(_config) : null;

        ImGui.BeginDisabled(busy);

        var newLabel = exclusive ? "+ 新建情景模式##pmNewExclusive" : "+ 新建常驻集合##pmNewPersistent";
        if (_creatingType == kind)
        {
            // 正在新建时，入口按钮保持高亮，表单显示在工具条下方。
            PushButtonColors(ButtonOn, ButtonOnHovered, ButtonOnActive);
            ImGui.Button(newLabel, new Vector2(142f, 0f));
            PopButtonColors();
        }
        else if (ImGui.Button(newLabel, new Vector2(142f, 0f)))
        {
            _creatingType = kind;
            _newGroupName = string.Empty;
            _newGroupError = null;
            _focusNewGroupInput = true;
            ResetRenameState();
        }

        ImGui.SameLine(0f, 8f);
        if (ImGui.Button("重新应用分组规则##pmReapply", new Vector2(148f, 0f)))
            ExecuteGroupOp("重新应用分组规则", () => GroupPlanner.Reapply(_config));
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("按当前集合状态重新同步所有已分组插件的开关；未分组插件不受影响。");

        ImGui.SameLine(0f, 8f);
        if (ImGui.Button("从插件合集导入##pmImportOpen", new Vector2(138f, 0f)))
            OpenImportDialog(kind);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("从卫月原生「合集」导入为本页的集合类型；只取其中已启用且已安装的插件，新集合默认不开启");

        ImGui.EndDisabled();

        if (exclusive)
        {
            // 「当前情景：名称」单独占一行（位于工具条按钮行下方，不再挤在同一行右侧），名称完整显示。
            ImGui.Spacing();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("当前情景：");
            ImGui.SameLine(0f, 2f);
            ImGui.TextColored(active == null ? Gray : Teal, active?.Name ?? "无");
        }
    }

    /// <summary>新建集合表单（显示在工具条下方、列表之外）。</summary>
    private void DrawCreateGroupForm(GroupType kind)
    {
        var exclusive = kind == GroupType.Exclusive;

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Accent, exclusive ? "新建情景模式" : "新建常驻集合");
        ImGui.SameLine(0f, 8f);
        ImGui.SetNextItemWidth(220f);
        if (_focusNewGroupInput)
        {
            ImGui.SetKeyboardFocusHere();
            _focusNewGroupInput = false;
        }

        var submitted = ImGui.InputText("##pmNewGroupName", ref _newGroupName, GroupPlanner.MaxGroupNameLength, ImGuiInputTextFlags.EnterReturnsTrue);

        ImGui.SameLine(0f, 8f);
        if (submitted || ImGui.Button("创建##pmCreateGroup", new Vector2(72f, 0f)))
        {
            var error = GroupPlanner.ValidateGroupName(_config, _newGroupName);
            if (error != null)
            {
                _newGroupError = error;
            }
            else
            {
                var created = GroupPlanner.CreateGroup(_config, _newGroupName, kind);
                _config.Save();
                if (exclusive)
                    _selectedExclusiveId = created.Id;
                else
                    _selectedPersistentId = created.Id;
                _creatingType = null;
                _newGroupName = string.Empty;
                _newGroupError = null;
                ResetRenameState();
            }
        }

        ImGui.SameLine(0f, 6f);
        if (ImGui.Button("取消##pmCancelCreate", new Vector2(64f, 0f)))
        {
            _creatingType = null;
            _newGroupName = string.Empty;
            _newGroupError = null;
        }

        if (_newGroupError != null)
        {
            ImGui.SameLine(0f, 10f);
            ImGui.TextColored(Red, _newGroupError);
        }
    }

    /// <summary>
    /// 计算集合列表需要的宽度：名称列取所有集合名称中实际最宽者（不小于列头“名称”），
    /// 加上插件数列（不小于“插件数”列头）、行内按钮列、间距与子窗口边框/内边距/垂直滚动条预留。
    /// 上限为页签宽度的 60%，只有极长名称在窄窗口下才会省略截断（悬停可看全文）。
    /// </summary>
    private static float ComputeGroupListWidth(List<PluginGroup> groups, float availableWidth)
    {
        var nameColumn = ImGui.CalcTextSize("名称").X;
        var countColumn = ImGui.CalcTextSize("插件数").X;
        foreach (var g in groups)
        {
            nameColumn = MathF.Max(nameColumn, ImGui.CalcTextSize(g.Name).X);
            countColumn = MathF.Max(countColumn, ImGui.CalcTextSize($"{g.Plugins.Count} 个").X);
        }

        var style = ImGui.GetStyle();
        const float leftPad = 10f;
        const float nameCountGap = 10f;
        const float countButtonGap = 8f;
        const float rightPad = 6f;
        var content = leftPad + nameColumn + nameCountGap + countColumn + countButtonGap + GroupRowActionWidth + rightPad;
        // 子窗口：左右内边距 + 边框 + 预留垂直滚动条宽度（列表超长出现滚动条时也不挤压名称列）。
        var chrome = style.WindowPadding.X * 2f + 4f + MathF.Max(style.ScrollbarSize, 12f);
        var maxWidth = MathF.Max(280f, availableWidth * 0.6f);
        return Math.Clamp(content + chrome, 280f, maxWidth);
    }

    private void DrawGroupList(List<PluginGroup> groups, string? selectedId, GroupType kind)
    {
        var exclusive = kind == GroupType.Exclusive;
        var active = exclusive ? GroupPlanner.GetActiveExclusive(_config) : null;
        var busy = _controller.IsBusy;

        ImGui.TextColored(Accent, exclusive ? "情景列表" : "常驻列表");
        ImGui.SameLine(0f, 8f);
        ImGui.TextDisabled($"{groups.Count} 个");
        ImGui.Separator();

        var listWidth = Math.Max(220f, ImGui.GetContentRegionAvail().X);
        var actionX = listWidth - 6f - GroupRowActionWidth;
        var countRightX = actionX - 8f;
        var drawList = ImGui.GetWindowDrawList();

        // 列头：名称 | 插件数 |（操作按钮列无标题）
        var headerPos = ImGui.GetCursorScreenPos();
        var headerTextY = MathF.Round(headerPos.Y + 2f);
        drawList.AddText(new Vector2(headerPos.X + 10f, headerTextY), ImGui.GetColorU32(Dim), "名称");
        var countHeader = "插件数";
        drawList.AddText(
            new Vector2(MathF.Round(headerPos.X + countRightX - ImGui.CalcTextSize(countHeader).X), headerTextY),
            ImGui.GetColorU32(Dim),
            countHeader);
        ImGui.Dummy(new Vector2(listWidth, ImGui.GetTextLineHeight() + 6f));

        if (groups.Count == 0)
        {
            ImGui.TextDisabled(exclusive ? "还没有情景模式。" : "还没有常驻集合。");
            return;
        }

        var frameHeight = ImGui.GetFrameHeight();
        var normalName = new Vector4(0.90f, 0.92f, 0.96f, 1f);

        foreach (var g in groups)
        {
            var isSelected = g.Id == selectedId;
            var isOn = exclusive ? active != null && active.Id == g.Id : g.Enabled;

            var p0 = ImGui.GetCursorScreenPos();
            if (ImGui.Selectable($"##pmGroupItem_{g.Id}", isSelected, ImGuiSelectableFlags.AllowItemOverlap, new Vector2(listWidth, GroupRowHeight)))
            {
                if (exclusive)
                    _selectedExclusiveId = g.Id;
                else
                    _selectedPersistentId = g.Id;
                ResetRenameState();
            }

            var centerY = p0.Y + GroupRowHeight * 0.5f;
            var textY = MathF.Round(centerY - ImGui.GetTextLineHeight() * 0.5f);

            // 插件数量：独立一栏，右对齐。
            var countText = $"{g.Plugins.Count} 个";
            var countTextWidth = ImGui.CalcTextSize(countText).X;
            drawList.AddText(
                new Vector2(MathF.Round(p0.X + countRightX - countTextWidth), textY),
                ImGui.GetColorU32(Dim),
                countText);

            // 名称：激活/开启的集合高亮，其余为普通亮色；不再写“已激活/未激活（已开启/已关闭）”。
            // 宽度按子窗口内容坐标计算（名称从 x=10 起，到数量文字左侧留 10px 间隔为止）；列表宽度已按最长名称自适应，正常不会截断。
            var nameMaxWidth = Math.Max(40f, countRightX - countTextWidth - 10f - 10f);
            var nameText = FitText(g.Name, nameMaxWidth);
            var nameColor = isOn ? (exclusive ? Teal : Gold) : normalName;
            drawList.AddText(new Vector2(p0.X + 10f, textY), ImGui.GetColorU32(nameColor), nameText);
            if (nameText.Length < g.Name.Length && ImGui.IsMouseHoveringRect(p0, new Vector2(p0.X + actionX - 6f, p0.Y + GroupRowHeight)))
                ImGui.SetTooltip(g.Name);

            // 行内操作按钮：靠右对齐（后绘制且 Selectable 允许重叠，点击优先命中按钮）。
            ImGui.SetCursorScreenPos(new Vector2(p0.X + actionX, MathF.Round(centerY - frameHeight * 0.5f)));
            ImGui.BeginDisabled(busy);
            if (isOn)
                PushButtonColors(ButtonOff, ButtonOffHovered, ButtonOffActive);
            else
                PushButtonColors(ButtonOn, ButtonOnHovered, ButtonOnActive);
            var buttonLabel = (isOn ? "关闭" : (exclusive ? "启用" : "开启")) + $"##pmRowToggle_{g.Id}";
            var clicked = ImGui.Button(buttonLabel, new Vector2(GroupRowActionWidth, 0f));
            PopButtonColors();
            ImGui.EndDisabled();

            if (clicked)
            {
                if (exclusive)
                {
                    if (isOn)
                        ExecuteGroupOp($"关闭情景模式「{g.Name}」", () => GroupPlanner.DeactivateExclusive(_config));
                    else
                        ExecuteGroupOp($"切换到情景模式「{g.Name}」", () => GroupPlanner.SwitchExclusive(_config, g.Id));
                }
                else
                {
                    if (isOn)
                        ExecuteGroupOp($"关闭常驻集合「{g.Name}」", () => GroupPlanner.DisablePersistent(_config, g.Id));
                    else
                        ExecuteGroupOp($"开启常驻集合「{g.Name}」", () => GroupPlanner.EnablePersistent(_config, g.Id));
                }
            }

            ImGui.SetCursorScreenPos(new Vector2(p0.X, p0.Y + GroupRowHeight + 2f));
        }
    }

    private void DrawEmptyDetail(GroupType kind)
    {
        ImGui.Spacing();
        ImGui.TextDisabled(kind == GroupType.Persistent
            ? "在左侧选择一个常驻集合，或在顶部工具条新建一个。"
            : "在左侧选择一个情景模式，或在顶部工具条新建一个。");
    }

    private void DrawGroupDetail(PluginGroup g)
    {
        var exclusive = g.Type == GroupType.Exclusive;
        var busy = _controller.IsBusy;

        // ---- 名称：默认只读展示（防止误输入改掉名称），点名称后的铅笔图标才进入编辑 ----
        if (_renameGroupId == g.Id)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Accent, "名称");
            ImGui.SameLine(0f, 8f);
            ImGui.SetNextItemWidth(260f);
            if (_focusEditNameInput)
            {
                ImGui.SetKeyboardFocusHere();
                _focusEditNameInput = false;
            }

            var submitted = ImGui.InputText("##pmRename", ref _renameBuffer, GroupPlanner.MaxGroupNameLength,
                ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);

            ImGui.SameLine(0f, 6f);
            if (submitted || ImGui.Button("确定##pmRenameOk", new Vector2(56f, 0f)))
                CommitRenameEdit(g);

            ImGui.SameLine(0f, 4f);
            if (ImGui.Button("取消##pmRenameCancel", new Vector2(56f, 0f)) || ImGui.IsKeyPressed(ImGuiKey.Escape))
                ResetRenameState();

            if (_renameError != null)
            {
                ImGui.SameLine(0f, 8f);
                ImGui.TextColored(Red, _renameError);
            }
        }
        else
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Accent, "名称");
            ImGui.SameLine(0f, 8f);
            ImGui.TextUnformatted(g.Name);
            ImGui.SameLine(0f, 6f);
            if (DrawEditIconButton($"##pmEditName_{g.Id}"))
                StartRenameEdit(g);
        }

        // ---- 状态说明与启停按钮 ----
        if (exclusive)
        {
            var isActive = _config.ActiveExclusiveId == g.Id;
            ImGui.TextColored(isActive ? Green : Gray, isActive
                ? "当前已激活：其成员插件保持开启，常驻集合持有的插件不受影响"
                : "未激活：当前不按此情景调整插件");

            ImGui.BeginDisabled(busy);
            if (isActive)
            {
                PushButtonColors(ButtonOff, ButtonOffHovered, ButtonOffActive);
                if (ImGui.Button("关闭此情景##pmGroupToggle", new Vector2(160f, 0f)))
                    ExecuteGroupOp($"关闭情景模式「{g.Name}」", () => GroupPlanner.DeactivateExclusive(_config));
                PopButtonColors();
            }
            else
            {
                PushButtonColors(ButtonOn, ButtonOnHovered, ButtonOnActive);
                if (ImGui.Button("切换到此情景##pmGroupToggle", new Vector2(160f, 0f)))
                    ExecuteGroupOp($"切换到情景模式「{g.Name}」", () => GroupPlanner.SwitchExclusive(_config, g.Id));
                PopButtonColors();
            }
            ImGui.EndDisabled();
        }
        else
        {
            ImGui.TextColored(g.Enabled ? Green : Gray, g.Enabled
                ? "已开启：成员插件保持开启，直到关闭本集合或移出成员"
                : "已关闭：成员插件不被本集合保持");

            ImGui.BeginDisabled(busy);
            if (g.Enabled)
            {
                PushButtonColors(ButtonOff, ButtonOffHovered, ButtonOffActive);
                if (ImGui.Button("关闭集合##pmGroupToggle", new Vector2(160f, 0f)))
                    ExecuteGroupOp($"关闭常驻集合「{g.Name}」", () => GroupPlanner.DisablePersistent(_config, g.Id));
                PopButtonColors();
            }
            else
            {
                PushButtonColors(ButtonOn, ButtonOnHovered, ButtonOnActive);
                if (ImGui.Button("开启集合##pmGroupToggle", new Vector2(160f, 0f)))
                    ExecuteGroupOp($"开启常驻集合「{g.Name}」", () => GroupPlanner.EnablePersistent(_config, g.Id));
                PopButtonColors();
            }
            ImGui.EndDisabled();
        }

        SameLineRight(96f);
        ImGui.BeginDisabled(busy);
        if (ImGui.Button("删除集合##pmDeleteGroup", new Vector2(92f, 0f)))
        {
            _pendingDeleteGroupId = g.Id;
            _openDeletePopup = true;
        }
        ImGui.EndDisabled();

        // ---- 成员插件（添加/移出改在「插件列表 → 合集管理」里操作） ----
        ImGui.Separator();

        ImGui.TextColored(Accent, "成员插件");
        ImGui.SameLine(0f, 8f);
        ImGui.TextDisabled($"{g.Plugins.Count} 个");

        ImGui.PushStyleColor(ImGuiCol.Text, Dim);
        ImGui.TextWrapped("在「插件列表 → 合集管理」里勾选本集合可加入成员；移出正持有它的集合会立即关闭该插件。");
        ImGui.PopStyleColor();

        var membersHeight = Math.Max(100f, ImGui.GetContentRegionAvail().Y - 4f);
        var membersId = $"##pmMembers_{g.Id}";
        if (ImGui.BeginChild(membersId, new Vector2(0f, membersHeight), true))
        {
            if (g.Plugins.Count == 0)
            {
                ImGui.TextDisabled("暂无成员。到「插件列表」页点击插件行的「合集管理」，勾选本集合即可加入。");
            }
            else if (ImGui.BeginTable($"##pmMemberTable_{g.Id}", 2,
                         ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
            {
                // 成员列表只保留「小图标 + 插件名称」与右侧「移出」按钮，不再显示内部名、运行状态等说明文字。
                ImGui.TableSetupColumn("插件", ImGuiTableColumnFlags.WidthStretch, 1.0f);
                ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 68f);
                ImGui.TableHeadersRow();

                foreach (var internalName in g.Plugins.ToList())
                {
                    var entry = FindEntry(internalName);
                    ImGui.TableNextRow();

                    ImGui.TableSetColumnIndex(0);
                    ImGui.BeginGroup();
                    DrawSmallPluginIcon(entry, internalName, MemberIconSize);
                    ImGui.SameLine(0f, 6f);
                    ImGui.AlignTextToFramePadding();
                    if (entry != null)
                        ImGui.TextUnformatted(entry.Name);
                    else
                        ImGui.TextColored(Gray, internalName); // 未安装：占位小图标 + 内部名（灰）
                    ImGui.EndGroup();

                    ImGui.TableSetColumnIndex(1);
                    ImGui.BeginDisabled(busy);
                    if (ImGui.Button($"移出##pmRemove_{g.Id}_{internalName}", new Vector2(56f, 0f)))
                    {
                        var displayName = entry?.Name ?? internalName;
                        ExecuteGroupOp($"从集合「{g.Name}」移出「{displayName}」", () => GroupPlanner.RemoveFromGroup(_config, g.Id, internalName));
                    }
                    ImGui.EndDisabled();
                }

                ImGui.EndTable();
            }
        }
        ImGui.EndChild();
    }

    /// <summary>
    /// 列表用的小图标：优先取插件图标（原生图标缓存/默认图标），取不到时画圆角占位块 + 名称首字；未安装（entry 为 null）时压暗。
    /// 当前位置绘制并推进同等尺寸的布局占位。
    /// </summary>
    private void DrawSmallPluginIcon(PluginEntry? entry, string fallbackName, float size)
    {
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(size, size);
        var drawList = ImGui.GetWindowDrawList();
        var texture = entry == null ? null : (_controller.GetIcon(entry) ?? _controller.DefaultIcon);

        if (texture != null)
        {
            drawList.AddImageRounded(texture.Handle, min, max, Vector2.Zero, Vector2.One,
                ImGui.GetColorU32(new Vector4(1f, 1f, 1f, entry == null ? 0.55f : 1f)), 4f);
        }
        else
        {
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(0.20f, 0.24f, 0.32f, entry == null ? 0.55f : 0.95f)), 4f);
            var source = entry?.Name ?? fallbackName;
            var initial = string.IsNullOrWhiteSpace(source) ? "?" : source.Substring(0, 1).ToUpperInvariant();
            var textSize = ImGui.CalcTextSize(initial);
            drawList.AddText(min + new Vector2(MathF.Round((size - textSize.X) * 0.5f), MathF.Round((size - textSize.Y) * 0.5f)),
                ImGui.GetColorU32(new Vector4(0.85f, 0.90f, 1f, entry == null ? 0.6f : 0.95f)), initial);
        }

        ImGui.Dummy(new Vector2(size, size));
    }

    // ==================== 从原生合集导入 ====================

    private void OpenImportDialog(GroupType kind)
    {
        _importKind = kind;
        _importError = null;

        var collections = _controller.GetNativeCollections(out var error);
        _importError = error;
        _nativeCollections = collections ?? new List<ImportSource>();
        _importChecked = new List<bool>(_nativeCollections.Count);
        for (var i = 0; i < _nativeCollections.Count; i++)
            _importChecked.Add(false);

        _openImportModal = true;
    }

    private HashSet<string> GetInstalledSet()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in _controller.Plugins)
        {
            if (!p.IsSelf)
                set.Add(p.InternalName);
        }

        return set;
    }

    private static int CountInstalled(ImportSource source, HashSet<string> installed) =>
        source.Plugins.Count(installed.Contains);

    private void DrawImportPopup()
    {
        if (_openImportModal)
        {
            ImGui.OpenPopup("从插件合集导入##pmImportPopup");
            _openImportModal = false;
        }

        ImGui.SetNextWindowSize(new Vector2(620f, 520f), ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal("从插件合集导入##pmImportPopup"))
            return;

        ImGui.TextColored(Accent, "从卫月原生「合集」导入");
        ImGui.PushStyleColor(ImGuiCol.Text, Gray);
        ImGui.TextWrapped("只导入所选合集中「已启用且当前已安装」的插件；新集合默认未开启/未激活，不会立刻改变插件状态。名称重复时自动追加 (2)、(3)…");
        ImGui.PopStyleColor();
        ImGui.Spacing();

        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("导入为");
        ImGui.SameLine(0f, 8f);
        if (ImGui.RadioButton("常驻集合##pmImportKindP", _importKind == GroupType.Persistent))
            _importKind = GroupType.Persistent;
        ImGui.SameLine(0f, 16f);
        if (ImGui.RadioButton("情景模式##pmImportKindE", _importKind == GroupType.Exclusive))
            _importKind = GroupType.Exclusive;

        ImGui.Spacing();

        var installed = GetInstalledSet();
        var importableCount = 0;
        for (var i = 0; i < _nativeCollections.Count; i++)
        {
            if (CountInstalled(_nativeCollections[i], installed) > 0)
                importableCount++;
        }

        if (_importError != null)
        {
            ImGui.TextColored(Red, _importError);
            ImGui.TextWrapped("无法读取原生合集。请确认当前 Dalamud 版本，或改用各集合页手动新建并添加成员。");
        }
        else if (_nativeCollections.Count == 0)
        {
            ImGui.TextDisabled("没有找到卫月原生合集（可能尚未在卫月的合集页面创建过）。");
        }
        else
        {
            ImGui.TextDisabled($"原生合集 {_nativeCollections.Count} 个，其中 {importableCount} 个含有已安装的启用插件");
            var listHeight = Math.Max(120f, ImGui.GetContentRegionAvail().Y - 100f);
            if (ImGui.BeginChild("##pmImportList", new Vector2(0f, listHeight), true))
            {
                for (var i = 0; i < _nativeCollections.Count; i++)
                {
                    var source = _nativeCollections[i];
                    var present = CountInstalled(source, installed);
                    var canImport = present > 0;
                    var label = FitText(source.Name, 300f) + $"##pmImport_{i}";

                    var isChecked = _importChecked[i];
                    ImGui.BeginDisabled(!canImport);
                    if (ImGui.Checkbox(label, ref isChecked))
                        _importChecked[i] = isChecked;
                    ImGui.EndDisabled();

                    ImGui.SameLine(0f, 10f);
                    ImGui.TextDisabled($"启用 {source.Plugins.Count} 个 · 已安装 {present} 个" + (canImport ? string.Empty : " · 无可导入"));
                }
            }
            ImGui.EndChild();
        }

        ImGui.Spacing();

        ImGui.BeginDisabled(_importError != null || importableCount == 0);
        if (ImGui.Button("全选可导入##pmImportAll", new Vector2(108f, 0f)))
        {
            for (var i = 0; i < _nativeCollections.Count; i++)
                _importChecked[i] = CountInstalled(_nativeCollections[i], installed) > 0;
        }
        ImGui.SameLine();
        if (ImGui.Button("清空选择##pmImportNone", new Vector2(88f, 0f)))
        {
            for (var i = 0; i < _importChecked.Count; i++)
                _importChecked[i] = false;
        }
        ImGui.EndDisabled();

        var selectedCount = 0;
        for (var i = 0; i < _importChecked.Count; i++)
        {
            if (_importChecked[i])
                selectedCount++;
        }

        SameLineRight(212f);
        if (ImGui.Button("取消##pmImportCancel", new Vector2(80f, 0f)))
            ImGui.CloseCurrentPopup();
        ImGui.SameLine();
        ImGui.BeginDisabled(selectedCount == 0);
        if (ImGui.Button($"导入所选 ({selectedCount})##pmImportConfirm", new Vector2(124f, 0f)))
        {
            ConfirmImport(installed);
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();

        ImGui.EndPopup();
    }

    private void ConfirmImport(HashSet<string> installed)
    {
        var chosen = new List<ImportSource>();
        for (var i = 0; i < _nativeCollections.Count && i < _importChecked.Count; i++)
        {
            if (_importChecked[i])
                chosen.Add(_nativeCollections[i]);
        }

        if (chosen.Count == 0)
            return;

        var (created, outcomes) = GroupPlanner.ImportFromCollections(_config, _importKind, chosen, installed);
        foreach (var outcome in outcomes)
            _controller.AppendLog("导入：" + outcome.Message);

        var kindText = _importKind == GroupType.Persistent ? "常驻集合" : "情景模式";
        if (created.Count > 0)
        {
            _config.Save();
            if (_importKind == GroupType.Persistent)
                _selectedPersistentId = created[0].Id;
            else
                _selectedExclusiveId = created[0].Id;
            ResetRenameState();

            var skipped = outcomes.Count - created.Count;
            var summary = $"导入完成：新建 {created.Count} 个{kindText}" + (skipped > 0 ? $"，跳过 {skipped} 个（详情见日志）" : string.Empty);
            _controller.Notify(summary);
        }
        else
        {
            _controller.Notify("导入未完成：所选合集没有可导入的已安装插件（详情见日志）");
        }
    }

    // ==================== 公共辅助 ====================

    private PluginEntry? FindEntry(string internalName) =>
        _controller.Plugins.FirstOrDefault(p => p.InternalName == internalName);

    /// <summary>
    /// 插件列表「状态」列的文字与颜色：正常的“运行中”与普通的“已关闭”（未运行且未要求开启）都不返回文字，
    /// 避免与开关状态重复；只在异常 / 过渡状态时返回说明文字（空字符串表示该列只显示集合标签）。
    /// </summary>
    private static (string Text, Vector4 Color) GetStateDisplay(PluginEntry p)
    {
        if (p.IsSelf)
            return ("本管理器", Accent);
        if (p.IsBanned)
            return ("已封禁", Red);

        switch (p.State)
        {
            case PluginRunState.Loaded:
                // 正常的“运行中”由开关本身表达，不再用文字重复。
                return (string.Empty, Green);
            case PluginRunState.Loading:
                return ("加载中…", Yellow);
            case PluginRunState.Unloading:
                return ("卸载中…", Yellow);
            case PluginRunState.LoadError:
                return ("加载失败", Red);
            case PluginRunState.UnloadError:
                return ("卸载失败", Red);
            case PluginRunState.DependencyResolutionFailed:
                return ("依赖解析失败", Red);
        }

        if (p.IsDecommissioned)
            return ("已下架", Yellow);
        if (p.IsOrphaned)
            return ("无来源仓库", Yellow);
        if (p.IsOutdated)
            return ("API 过时", Yellow);
        if (p.WantEnabled)
            return ("未运行", Yellow);
        return (string.Empty, Gray);
    }

    private void ExecuteGroupOp(string title, Func<List<PluginChange>> plannerAction)
    {
        if (_controller.IsBusy)
        {
            ShowNotice("上一项操作还在执行，请稍候");
            return;
        }

        try
        {
            var changes = plannerAction();
            if (!_controller.TryApply(title, changes, announceInChat: true))
                ShowNotice("上一项操作还在执行，请稍候");
        }
        catch (Exception ex)
        {
            ShowNotice(ex.Message);
        }
    }

    /// <summary>无底部状态栏后，提示统一发到聊天栏（并写入日志）。</summary>
    private void ShowNotice(string message) => _controller.Notify(message);

    /// <summary>退出名称编辑状态（也用于切换选中集合、删除/新建集合、关闭窗口时复位）。</summary>
    private void ResetRenameState()
    {
        _renameGroupId = null;
        _renameBuffer = string.Empty;
        _renameError = null;
        _focusEditNameInput = false;
    }

    /// <summary>点击铅笔图标后进入名称编辑：预填当前名称并聚焦输入框（全选，直接输入即覆盖）。</summary>
    private void StartRenameEdit(PluginGroup g)
    {
        _renameGroupId = g.Id;
        _renameBuffer = g.Name;
        _renameError = null;
        _focusEditNameInput = true;
    }

    /// <summary>提交名称编辑：回车或点「确定」。校验失败留在编辑状态并显示原因；成功则保存并退出编辑。</summary>
    private void CommitRenameEdit(PluginGroup g)
    {
        var trimmed = (_renameBuffer ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            _renameError = "集合名称不能为空";
            return;
        }

        if (trimmed == g.Name)
        {
            ResetRenameState();
            return;
        }

        var error = GroupPlanner.ValidateGroupName(_config, trimmed, g.Id);
        if (error != null)
        {
            _renameError = error;
            return;
        }

        GroupPlanner.RenameGroup(_config, g.Id, trimmed);
        _config.Save();
        ResetRenameState();
    }

    /// <summary>
    /// 收藏夹标题后的“管理收藏夹（拖动排序）”图标按钮：自绘上下双箭头（不依赖字体是否含符号字形），
    /// 点击进入/退出拖动排序模式；激活时用收藏夹粉色高亮底板 + 亮色图标表示正在管理中，悬停高亮并提示。
    /// </summary>
    private static bool DrawFavoriteManageIconButton(bool active)
    {
        const float size = 20f;
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(size, size);
        var clicked = ImGui.InvisibleButton("##pmFavManage", new Vector2(size, size));
        var hovered = ImGui.IsItemHovered();
        if (hovered)
            ImGui.SetTooltip(active ? "结束管理（退出拖动排序）" : "管理收藏夹（拖动排序）");

        var drawList = ImGui.GetWindowDrawList();
        if (active)
        {
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(0.98f, 0.66f, 0.74f, 0.22f)), 4f);
            drawList.AddRect(min, max, ImGui.GetColorU32(new Vector4(0.98f, 0.66f, 0.74f, 0.70f)), 4f);
        }
        else if (hovered)
        {
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.10f)), 4f);
        }

        var color = ImGui.GetColorU32(active
            ? new Vector4(1f, 0.80f, 0.86f, 1f)
            : hovered
                ? new Vector4(0.98f, 0.82f, 0.88f, 1f)
                : new Vector4(0.72f, 0.60f, 0.66f, 1f));

        // 上下双箭头（排序/拖动）：左箭头向上、右箭头向下。
        var upX = min.X + 7f;
        var downX = min.X + 13f;
        var topY = min.Y + 4.5f;
        var bottomY = min.Y + 15.5f;
        drawList.AddLine(new Vector2(upX, bottomY), new Vector2(upX, topY), color, 1.8f);
        drawList.AddLine(new Vector2(upX, topY), new Vector2(upX - 2.8f, topY + 3.0f), color, 1.8f);
        drawList.AddLine(new Vector2(upX, topY), new Vector2(upX + 2.8f, topY + 3.0f), color, 1.8f);
        drawList.AddLine(new Vector2(downX, topY), new Vector2(downX, bottomY), color, 1.8f);
        drawList.AddLine(new Vector2(downX, bottomY), new Vector2(downX - 2.8f, bottomY - 3.0f), color, 1.8f);
        drawList.AddLine(new Vector2(downX, bottomY), new Vector2(downX + 2.8f, bottomY - 3.0f), color, 1.8f);

        return clicked;
    }

    /// <summary>名称后的“修改名称”图标按钮：自绘铅笔（不依赖字体是否含符号字形），悬停高亮并提示。</summary>
    private static bool DrawEditIconButton(string id)
    {
        const float size = 22f;
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(size, size);
        var clicked = ImGui.InvisibleButton(id, new Vector2(size, size));
        var hovered = ImGui.IsItemHovered();
        if (hovered)
            ImGui.SetTooltip("修改名称");

        var drawList = ImGui.GetWindowDrawList();
        if (hovered)
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.10f)), 4f);

        var color = ImGui.GetColorU32(hovered ? new Vector4(0.78f, 0.88f, 1f, 1f) : new Vector4(0.58f, 0.66f, 0.82f, 1f));

        // 铅笔：斜向笔身 + 笔尾色带 + 左下笔尖三角
        drawList.AddLine(min + new Vector2(7.2f, 14.8f), min + new Vector2(16.2f, 5.8f), color, 2.8f);
        var bandCenter = min + new Vector2(14.6f, 7.4f);
        drawList.AddLine(bandCenter - new Vector2(1.5f, 1.5f), bandCenter + new Vector2(1.5f, 1.5f),
            ImGui.GetColorU32(new Vector4(0.16f, 0.20f, 0.28f, 1f)), 1.4f);
        drawList.AddTriangleFilled(min + new Vector2(4.8f, 17.2f), min + new Vector2(8.2f, 15.8f), min + new Vector2(6.2f, 13.8f), color);

        return clicked;
    }

    private static float QuickButtonWidth(string text) => ImGui.CalcTextSize(text).X + 28f;

    /// <summary>首页情景模式按钮的统一宽度：按 6 个汉字宽计算（与实际字体缩放同步）。</summary>
    private static float ScenarioButtonWidth() =>
        ImGui.CalcTextSize(new string('汉', ScenarioNameDisplay.MaxCharacters)).X + 28f;

    /// <summary>取多行文本的第一行非空内容（清单里的 Punchline 可能带换行与缩进）。</summary>
    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        foreach (var raw in text.Replace("\r", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length > 0)
                return line;
        }

        return string.Empty;
    }

    /// <summary>超出宽度的文本截断并加省略号（按当前字体实际像素宽度计算）。</summary>
    private static string FitText(string? text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 1f)
            return string.Empty;
        if (ImGui.CalcTextSize(text).X <= maxWidth)
            return text;

        const string ellipsis = "…";
        var ellipsisWidth = ImGui.CalcTextSize(ellipsis).X;
        if (maxWidth <= ellipsisWidth)
            return string.Empty;

        var lo = 0;
        var hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (ImGui.CalcTextSize(text.Substring(0, mid)).X + ellipsisWidth <= maxWidth)
                lo = mid;
            else
                hi = mid - 1;
        }

        return lo <= 0 ? ellipsis : text.Substring(0, lo).TrimEnd() + ellipsis;
    }

    private static void SameLineRight(float itemWidth)
    {
        var x = ImGui.GetContentRegionMax().X - itemWidth;
        ImGui.SameLine(Math.Max(x, 0f));
    }

    private static void PushButtonColors(Vector4 normal, Vector4 hovered, Vector4 active)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, normal);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hovered);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, active);
    }

    private static void PopButtonColors() => ImGui.PopStyleColor(3);
}
