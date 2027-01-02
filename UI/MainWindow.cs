using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using PluginManager.Core;
using PluginManager.Runtime;

namespace PluginManager.UI;

/// <summary>插件管理器主窗口：快捷操作 / 插件列表 / 情景模式（互斥集合）；常驻与快捷方式是快捷操作页上的全局唯一列表。</summary>
internal sealed class MainWindow : Window
{
    private const float GroupRowHeight = 34f;
    private const float GroupRowActionWidth = 56f;
    private const long AutoRefreshIntervalMs = 1000;
    private const float QuickButtonSpacing = 8f;
    private const float QuickSectionDividerBandPx = 8f; // 分组交界分割线占用的垂直间隔带高度（线画在间隔带正中，上下等距且紧凑）
    private const int GridBaseColumns = 3; // 锁定窗口宽度/内容区宽度的基准列数（3 个基准快捷方式条目 + 2 个间距 + 左右内边距）
    private const int FavoriteColumns = 3;
    private const int ScenarioColumns = 5;
    private const int PersistentColumns = 4;
    private const float PluginIconSize = 46f;
    private const float SwitchWidth = 42f;
    private const float SwitchHeight = 22f;
    private const float PluginActionsWidth = 140f;

    // 首页快捷方式条目尺寸
    private const float FavoriteIconSize = 22f;
    private const float FavoriteSwitchWidth = 36f;
    private const float FavoriteSwitchHeight = 18f;
    private const float FavoriteChipHeight = 32f;
    private const float FavoriteChipPadding = 8f;
    private const float MemberIconSize = 20f;
    private const string FavoriteDragPayloadType = "PM_FAVORITE";
    private const string MemberDragPayloadType = "PM_MEMBER_ROW";
    private const string ScenarioDragPayloadType = "PM_SCENARIO";
    private const string GroupDragPayloadType = "PM_GROUP_ROW";

    // 首页常驻条目管理模式下右侧删除图标按钮的尺寸
    private const float PersistentChipDeleteSize = 16f;

    // 首页快捷方式 / 常驻条目内「打开插件设置/主页」外链图标按钮的尺寸（与名称区间距 6px）
    private const float OpenUiButtonSize = 18f;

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
    private readonly Action _openPluginInstaller;
    private readonly ISharedImmediateTexture? _manageGearTexture;

    // ---- 插件列表页 ----
    private string _search = string.Empty;
    private int _filterIndex;
    private readonly string[] _filterLabels = { "全部", "运行中", "已关闭", "失败 / 不兼容", "已分组", "未分组" };
    private long _lastScanAt;

    // ---- 情景模式页 ----
    private string? _selectedExclusiveId;
    private bool _creatingExclusive;
    private string _newGroupName = string.Empty;
    private string? _newGroupError;
    private bool _focusNewGroupInput;
    private string _renameBuffer = string.Empty;
    private string? _renameGroupId; // 非 null 表示正在编辑该集合的名称
    private string? _renameError;
    private bool _focusEditNameInput;
    private string? _pendingDeleteGroupId;
    private bool _openDeletePopup;
    private string? _pendingRemovePersistentId;
    private string? _pendingRemovePersistentName;
    private bool _openRemovePersistentPopup;
    private string? _pendingRemoveFavoriteId;
    private string? _pendingRemoveFavoriteName;
    private bool _openRemoveFavoritePopup;

    // ---- 通用提示弹窗（代替悬停提示/聊天栏提示：错误、忙碌、被锁定原因、导入结果等用模态弹窗明确告知） ----
    private string? _alertMessage;
    private bool _openAlertPopup;

    // ---- 快捷方式拖动排序（管理） ----
    private bool _favoriteManageMode;
    private int _dragFavoriteIndex = -1;
    private bool _scenarioManageMode;
    private int _dragScenarioIndex = -1;
    private int _dragGroupIndex = -1;
    private int _dragMemberIndex = -1;

    // ---- 常驻管理（开启后显示移除按钮，可把插件移出常驻） ----
    private bool _persistentManageMode;

    // ---- 窗口尺寸（X=宽度：4 个快捷方式条目并排再多一点；Y=高度：按快捷操作页全部内容动态计算） ----
    // 注意：Dalamud 的 Window.Size / SizeConstraints 以“未缩放单位”传入，WindowHost 会用 ImGuiHelpers.GlobalScale 乘一次；
    // 而这里的 CalcTextSize / GetContentRegionAvail / GetWindowHeight 都是 ImGui 实际像素，所以存入前统一除以 WindowScale。
    private bool _minWindowApplied;
    private float _minWidth;
    private float _minHeight = 456f;
    private float _mainWindowWidthPx = 1000f; // 当前帧主窗口实际宽度（ImGui 像素）
    private float _mainWindowHeightPx = 456f; // 当前帧主窗口实际高度（ImGui 像素）
    private bool _resetSizeCondition;

    // ---- 页签切换与拖动规则 ----
    // 快捷操作（主页）：不可拖动（NoResize + 最小尺寸 = 最大尺寸），宽度固定为锁定宽度，高度每帧按页内元素动态调整。
    // 插件列表 / 情景模式：可自由拖动窗口边缘改变宽高（有最小尺寸下限），切回主页时恢复主页固定尺寸；再次切回其他页签时恢复上次拖出的尺寸。
    private const float OtherTabHeightPx = 1000f;
    private const float OtherTabMinWidthPx = 640f;
    private const float OtherTabMinHeightPx = 360f;
    private const float FooterButtonHeight = 24f;
    private int _activeTabIndex = -1;
    private bool _homeTabMode = true; // true=主页模式（不可拖动、宽度锁定、高度动态）；false=其他页签模式（可拖动）
    private float _homeHeightPx; // 主页按内容算出的高度（像素）
    private float _otherWidthPx; // 其他页签上次实际显示的宽度（像素），0 表示尚未调整/记录
    private float _otherHeightPx; // 其他页签上次实际显示的高度（像素），0 表示尚未调整/记录

    /// <summary>
    /// 底部行预留高度：取统计文字行高与「插件安装器」按钮高度中的较大者，再留出项间距与 12px 余量。
    /// 余量用于底部文字/按钮在「顶格分割线 → 窗口下边缘」之间垂直居中后仍完全落在窗口内容区内，避免主窗口出现竖向滚动条。
    /// </summary>
    private static float FooterReserveHeight() =>
        MathF.Max(ImGui.GetTextLineHeight(), FooterButtonHeight) + ImGui.GetStyle().ItemSpacing.Y + 12f;

    private static float WindowScale => MathF.Max(0.01f, ImGuiHelpers.GlobalScale);

    // ---- 从原生合集导入弹窗 ----
    private bool _openImportModal;
    private List<ImportSource> _nativeCollections = new();
    private List<bool> _importChecked = new();
    private string? _importError;

    public MainWindow(
        Configuration config,
        PluginManagerController controller,
        Action openPluginInstaller,
        ISharedImmediateTexture? manageGearTexture = null)
        : base("插件管理器###MuAiPluginManagerMain")
    {
        _config = config;
        _controller = controller;
        _openPluginInstaller = openPluginInstaller;
        _manageGearTexture = manageGearTexture;

        // 默认/最小尺寸在首次绘制时按实际字体与快捷操作内容动态计算（见 ApplyInitialWindowMetrics / UpdateQuickTabMinHeight）。
        // 初始按主页模式处理：不可拖动（NoResize），尺寸锁定，随后由首页内容动态决定高度。
        Flags = ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoScrollbar;
        Size = new Vector2(920, 456);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(920, 456),
            MaximumSize = new Vector2(920, 456),
        };
    }

    public override void OnOpen()
    {
        _controller.Refresh();
        _lastScanAt = Environment.TickCount64;
        _creatingExclusive = false;
        _newGroupError = null;
        _pendingDeleteGroupId = null;
        _pendingRemovePersistentId = null;
        _pendingRemovePersistentName = null;
        _pendingRemoveFavoriteId = null;
        _pendingRemoveFavoriteName = null;
        _alertMessage = null;
        _openAlertPopup = false;
        if (_controller.InitError != null)
            ShowNotice("插件管理接口初始化失败，暂时无法管理插件：\n" + _controller.InitError);
        ResetRenameState();
    }

    /// <summary>
    /// 首页三行子项共用的内容区宽度：按「3 个基准快捷方式条目 + 2 个间距」计算（默认字体 3×240+2×8 = 736px），
    /// 窗口总宽 = 内容区宽度 + 左右内边距（默认 736+16 = 752px，即以前 3 个快捷方式 + 边缘的宽度）。
    /// 情景模式 5 列、常驻开启 4 列、快捷方式 3 列的条目宽度都由这个宽度反算，三行整体宽度一致、左右边缘完全对齐。
    /// </summary>
    private static float GridContentWidth() =>
        FavoriteChipWidth() * GridBaseColumns + QuickButtonSpacing * (GridBaseColumns - 1);

    /// <summary>
    /// 窗口锁定宽度（ImGui 实际像素）：4 个快捷方式条目宽度 + 3 个条目间距 + 窗口左右内边距。
    /// 不再额外加右侧余量，4 个条目正好铺满左右内边距之间的内容区，左右边距完全相等、界面左右对称。
    /// 默认字体（汉字宽 16px、窗口内边距 8px）下：单个快捷方式条目 240px，4×240 + 3×8 + 16 = 1000px。
    /// </summary>
    private static float DesiredMinWidthPx() =>
        GridContentWidth() + ImGui.GetStyle().WindowPadding.X * 2f;

    /// <summary>首次绘制时按实际字体设定窗口默认/最小尺寸初值（宽度=X=4 个快捷方式条目并排多一点；高度先给 456px，随后按内容动态计算）。</summary>
    private void ApplyInitialWindowMetrics()
    {
        _minWindowApplied = true;
        _minWidth = MathF.Ceiling(DesiredMinWidthPx() / WindowScale);
        _minHeight = MathF.Ceiling(456f / WindowScale);
        ApplyWindowSizeConstraints();
        Size = new Vector2(_minWidth, _minHeight);
        _homeHeightPx = _minHeight * WindowScale;
    }

    private void ApplyWindowSizeConstraints()
    {
        if (_homeTabMode)
        {
            // 主页：完全不可拖动 —— 最小尺寸 = 最大尺寸 =（锁定宽度 × 按内容动态算出的高度）。
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(_minWidth, _minHeight),
                MaximumSize = new Vector2(_minWidth, _minHeight),
            };
            return;
        }

        // 其他页签：可自由拖动窗口边缘改变宽高，仅保留一个最小尺寸下限。
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(MathF.Ceiling(OtherTabMinWidthPx / WindowScale), MathF.Ceiling(OtherTabMinHeightPx / WindowScale)),
            MaximumSize = new Vector2(4096f, 2160f),
        };
    }

    /// <summary>立即把窗口设为指定像素尺寸（内部换算为 Dalamud 窗口单位）；用一次 SizeCondition = Always 立即生效，下一帧恢复普通条件。</summary>
    private void ForceWindowSizePx(float widthPx, float heightPx)
    {
        Size = new Vector2(MathF.Max(200f, widthPx) / WindowScale, MathF.Max(200f, heightPx) / WindowScale);
        SizeCondition = ImGuiCond.Always;
        _resetSizeCondition = true;
    }

    /// <summary>进入主页模式：不可拖动（NoResize），锁定宽度与当前主页高度。</summary>
    private void EnterHomeTabMode()
    {
        _homeTabMode = true;
        Flags = ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoScrollbar;
        ApplyWindowSizeConstraints();
        var heightPx = _homeHeightPx > 0f ? _homeHeightPx : _minHeight * WindowScale;
        ForceWindowSizePx(DesiredMinWidthPx(), heightPx);
    }

    /// <summary>
    /// 进入其他页签模式：清除 NoResize 允许自由拖动窗口边缘改变宽高。
    /// 首次进入默认 锁定宽度 × max(主页高度, 1000px)；若之前在其他页签拖动过，则恢复上次的实际尺寸。
    /// </summary>
    private void EnterOtherTabMode()
    {
        _homeTabMode = false;
        Flags = ImGuiWindowFlags.NoScrollbar;
        ApplyWindowSizeConstraints();
        var widthPx = _otherWidthPx > 0f ? _otherWidthPx : DesiredMinWidthPx();
        var heightPx = _otherHeightPx > 0f ? _otherHeightPx : MathF.Max(_homeHeightPx, OtherTabHeightPx);
        ForceWindowSizePx(widthPx, heightPx);
    }

    /// <summary>
    /// 页签切换时的尺寸与拖动规则：
    ///   快捷操作（主页）：不可拖动，宽度固定为锁定宽度，高度按页内元素动态计算；
    ///   主页 → 插件列表 / 情景模式：记录主页高度，恢复上次在其他页签的尺寸（未记录过则用 锁定宽度 × max(主页高度, 1000px)），此后可自由拖动宽高；
    ///   插件列表 ↔ 情景模式：保持当前（可能是用户拖动后的）尺寸，不重置；
    ///   其他页签 → 主页：记录当前其他页签尺寸，恢复主页固定宽度与按内容动态的高度（不可拖动）。
    /// </summary>
    private void OnTabActivated(int tabIndex)
    {
        if (_activeTabIndex == tabIndex)
            return;

        var previous = _activeTabIndex;
        _activeTabIndex = tabIndex;

        if (tabIndex == 0)
        {
            if (previous > 0)
            {
                _otherWidthPx = _mainWindowWidthPx;
                _otherHeightPx = _mainWindowHeightPx;
            }

            EnterHomeTabMode();
            return;
        }

        if (previous == 0)
            _homeHeightPx = _mainWindowHeightPx;

        if (_homeTabMode)
            EnterOtherTabMode();
    }

    /// <summary>按当前字体刷新最小宽度（只影响主页宽度），主页模式下立即把窗口宽度同步到新的锁定宽度。字体/界面缩放变化时自动跟进。</summary>
    private void RefreshMinWidth()
    {
        var targetMinWidth = MathF.Ceiling(DesiredMinWidthPx() / WindowScale);
        if (MathF.Abs(targetMinWidth - _minWidth) <= 0.5f)
            return;

        _minWidth = targetMinWidth;
        ApplyWindowSizeConstraints();
        if (_homeTabMode)
            ForceWindowSizePx(DesiredMinWidthPx(), _minHeight * WindowScale);
    }

    /// <summary>
    /// 按快捷操作页的内容总高度动态更新窗口高度，使全部快捷操作元素完整显示（不出现滚动条截断）。
    /// 计算全部用同一帧的实际像素：窗口总高 − 子窗口高 = 标题栏 + 上下内边距 + 底部统计行预留等固定占用，
    /// 再加上快捷操作内容底部的 Y 坐标（相对 ##pmTabArea 顶部，含顶部页签栏）+ 8px 余量；最后除以 WindowScale 转为
    /// Dalamud Window.Size 使用的未缩放单位。主页不可拖动：每帧保证窗口尺寸等于 锁定宽度 × 该高度，内容增减时立即跟随。
    /// </summary>
    private void UpdateQuickTabMinHeight(float quickContentBottomYPx)
    {
        var childHeightPx = ImGui.GetWindowHeight(); // 当前位于 ##pmTabArea 子窗口内：子窗口实际高度（像素）
        var fixedHeightPx = MathF.Max(0f, _mainWindowHeightPx - childHeightPx);
        var neededHeightPx = MathF.Max(200f, quickContentBottomYPx + fixedHeightPx + 8f);
        var targetMinHeight = MathF.Ceiling(neededHeightPx / WindowScale);
        var changed = MathF.Abs(targetMinHeight - _minHeight) > 0.5f;
        if (changed)
        {
            _minHeight = targetMinHeight;
            ApplyWindowSizeConstraints();
        }

        var targetHeightPx = _minHeight * WindowScale;
        _homeHeightPx = targetHeightPx;
        if (_homeTabMode && (changed
            || MathF.Abs(_mainWindowWidthPx - DesiredMinWidthPx()) > 0.75f
            || MathF.Abs(_mainWindowHeightPx - targetHeightPx) > 0.75f))
            ForceWindowSizePx(DesiredMinWidthPx(), targetHeightPx);
    }

    public override void Draw()
    {
        if (!_minWindowApplied)
            ApplyInitialWindowMetrics();

        // 上次为了立即把窗口撑到新的最小尺寸临时用了 Always，下一帧恢复为普通条件，避免锁死用户手动拉大。
        if (_resetSizeCondition)
        {
            SizeCondition = ImGuiCond.FirstUseEver;
            _resetSizeCondition = false;
        }

        AutoRefresh();

        // 后台操作失败/跳过等需要明确告知的结果，从控制器队列取出并以弹窗显示（不再输出到聊天栏）。
        while (_controller.TryDequeueNotice(out var controllerNotice))
            ShowNotice(controllerNotice);

        // 记录当前主窗口实际宽高（像素）：供快捷操作页动态计算高度时与子窗口高度作差，也用于记录其他页签被拖动后的实际尺寸。
        _mainWindowWidthPx = ImGui.GetWindowWidth();
        _mainWindowHeightPx = ImGui.GetWindowHeight();

        // 统计行（已安装 / 已开启 / 运行中）固定在窗口最下面左下角，首页同一行右下角放「插件安装器」按钮：
        // 先为底部这一行预留高度（要容纳按钮高度），页签内容在子窗口内占满其余高度，表格/列表按子窗口可用高度自适应。
        var footerReserve = FooterReserveHeight();
        var tabAreaHeight = Math.Max(160f, ImGui.GetContentRegionAvail().Y - footerReserve);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        // 主页永不显示滚动条（高度由内容动态撑开）；其他两个页签保持可滚动。
        var tabAreaFlags = _activeTabIndex == 0 ? ImGuiWindowFlags.NoScrollbar : ImGuiWindowFlags.None;
        var beginTabArea = ImGui.BeginChild("##pmTabArea", new Vector2(0f, tabAreaHeight), false, tabAreaFlags);
        ImGui.PopStyleVar();
        if (beginTabArea)
            DrawTabs();
        ImGui.EndChild();

        DrawFooter();

        DrawDeleteConfirmPopup();
        DrawRemovePersistentConfirmPopup();
        DrawRemoveFavoriteConfirmPopup();
        DrawImportPopup();
        DrawAlertPopup();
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
        // 窗口最下面左下角：一行统计「已安装 · 已开启 · 运行中」（不含管理器自身）。
        // 首页（快捷操作页签）同一行右下角对齐放「插件安装器」按钮：点击后关闭本窗口并打开卫月原生插件安装器。
        // 忙碌时在统计与右侧按钮之间显示黄色「处理中…」；统计文字按剩余宽度截断（悬停看全文）。
        // 统计不含管理器自身：同时按 IsSelf 与内部名排除，避免任何情况下把插件管理器自己算进去。
        var selfInternalName = _controller.SelfInternalName;
        var plugins = _controller.Plugins
            .Where(p => !p.IsSelf && !string.Equals(p.InternalName, selfInternalName, StringComparison.Ordinal))
            .ToList();
        var installed = plugins.Count;
        var want = plugins.Count(p => p.WantEnabled);
        var loaded = plugins.Count(p => p.IsLoaded);

        var rowTop = ImGui.GetCursorScreenPos();
        var rowLeft = rowTop.X;
        var rowWidth = ImGui.GetContentRegionAvail().X;
        var rowHeight = MathF.Max(ImGui.GetTextLineHeight(), FooterButtonHeight);
        var textLineHeight = ImGui.GetTextLineHeight();

        // 底部统计文本上方加一条顶格分割线：从窗口左边缘到右边缘横跨整个窗口宽度（不受内容左右内边距限制）。
        var windowPos = ImGui.GetWindowPos();
        var windowWidth = ImGui.GetWindowSize().X;
        var windowHeight = ImGui.GetWindowSize().Y;
        var footerLineY = MathF.Round(rowTop.Y);
        ImGui.GetWindowDrawList().AddLine(
            new Vector2(windowPos.X, footerLineY),
            new Vector2(windowPos.X + windowWidth, footerLineY),
            ImGui.GetColorU32(ImGuiCol.Separator), 1f);

        // 统计文本与「插件安装器」按钮在「分割线 → 窗口下边缘」之间的底部区域内整体垂直居中。
        var footerBandHeight = MathF.Max(rowHeight, windowPos.Y + windowHeight - footerLineY);
        var contentTopY = footerLineY + MathF.Round((footerBandHeight - rowHeight) * 0.5f);
        var textY = contentTopY + MathF.Round((rowHeight - textLineHeight) * 0.5f);

        // 右下角按钮尺寸：与快捷操作页其他按钮/条目同款带边框圆角长方形，只是高度紧凑为 24px；三个页签都显示。
        const bool showInstallerButton = true;
        const string installerText = "插件安装器";
        var installerWidth = showInstallerButton ? MathF.Ceiling(ImGui.CalcTextSize(installerText).X + 20f) : 0f;

        // 「快捷入口」复选框紧挨「插件安装器」按钮左侧：勾选 = 关闭主界面后显示桌面悬浮图标，取消勾选 = 隐藏（取代原右键菜单里的隐藏项）。
        const string quickAccessText = "快捷入口";
        const string quickAccessId = "快捷入口##pmQuickAccessToggle";
        const float quickAccessGap = 14f;
        var quickAccessWidth = MathF.Ceiling(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(quickAccessText).X);
        var rightControlsWidth = installerWidth + quickAccessGap + quickAccessWidth;
        var rightControlsLeftX = rowLeft + rowWidth - rightControlsWidth;

        var busy = _controller.IsBusy;
        const string busyText = "处理中…";
        var busyWidth = busy ? ImGui.CalcTextSize(busyText).X + 10f : 0f;

        // 三组统计分颜色显示：已安装（灰）、已开启（蓝）、运行中（青绿），分隔点保持暗色。
        var statsGroups = new (string Text, Vector4 Color)[]
        {
            ($"已安装 {installed}", Gray),
            ($"已开启 {want}", Accent),
            ($"运行中 {loaded}", Green),
        };
        var statsMaxWidth = Math.Max(80f, rowWidth - rightControlsWidth - 12f - busyWidth);
        var statsEndX = rowLeft + statsMaxWidth;
        var footerDrawList = ImGui.GetWindowDrawList();
        var statsX = rowLeft;
        for (var index = 0; index < statsGroups.Length; index++)
        {
            if (index > 0)
            {
                const string separator = " · ";
                var separatorWidth = ImGui.CalcTextSize(separator).X;
                if (statsX + separatorWidth > statsEndX)
                    break;
                footerDrawList.AddText(new Vector2(statsX, textY), ImGui.GetColorU32(Dim), separator);
                statsX += separatorWidth;
            }

            var groupText = FitText(statsGroups[index].Text, MathF.Max(0f, statsEndX - statsX));
            if (groupText.Length == 0)
                break;

            footerDrawList.AddText(new Vector2(statsX, textY), ImGui.GetColorU32(statsGroups[index].Color), groupText);
            statsX += ImGui.CalcTextSize(groupText).X;
            if (statsX >= statsEndX - 1f)
                break;
        }

        if (busy)
        {
            var busyX = rightControlsLeftX - 12f - ImGui.CalcTextSize(busyText).X;
            ImGui.SetCursorScreenPos(new Vector2(busyX, textY));
            ImGui.TextColored(Yellow, busyText);
        }

        // 「快捷入口」复选框：与底部行垂直居中，状态即 ShowDesktopIcon（桌面悬浮图标的显示开关）。
        var checkboxHeight = ImGui.GetFrameHeight();
        ImGui.SetCursorScreenPos(new Vector2(rightControlsLeftX, contentTopY + MathF.Round((rowHeight - checkboxHeight) * 0.5f)));
        var showQuickAccess = _config.ShowDesktopIcon;
        if (ImGui.Checkbox(quickAccessId, ref showQuickAccess))
        {
            _config.ShowDesktopIcon = showQuickAccess;
            _config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("勾选后关闭主界面时显示悬浮快捷入口图标；取消勾选则隐藏（也可用 /pmgr icon 切换）。");

        if (showInstallerButton)
        {
            var buttonPos = new Vector2(rowLeft + rowWidth - installerWidth, contentTopY + MathF.Round((rowHeight - FooterButtonHeight) * 0.5f));
            ImGui.SetCursorScreenPos(buttonPos);
            var clicked = DrawQuickCardButton(
                "##pmOpenPluginInstaller",
                installerText,
                installerWidth,
                new Vector4(0.21f, 0.23f, 0.31f, 0.95f),
                new Vector4(0.26f, 0.29f, 0.39f, 0.98f),
                new Vector4(0.17f, 0.19f, 0.26f, 0.98f),
                true,
                FooterButtonHeight);
            if (clicked)
            {
                IsOpen = false;
                _openPluginInstaller();
            }
        }
    }

    private void DrawTabs()
    {
        if (_controller.InitError != null)
        {
            ImGui.Spacing();
            ImGui.TextColored(Red, _controller.InitError);
            return;
        }

        if (!ImGui.BeginTabBar("##pmTabs"))
            return;

        if (ImGui.BeginTabItem("快捷操作"))
        {
            OnTabActivated(0);
            DrawQuickTab();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("插件列表"))
        {
            OnTabActivated(1);
            DrawPluginTab();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("情景模式"))
        {
            OnTabActivated(2);
            DrawGroupTab();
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

        const string kindText = "情景模式";
        ImGui.TextColored(Red, $"确定删除{kindText}「{group.Name}」吗？");
        ImGui.TextWrapped("删除后不可恢复。若该情景正处于激活状态，其成员插件会按规则关闭（常驻开启插件不受影响）。");
        ImGui.Spacing();

        if (ImGui.Button("删除##pmDeleteYes", new Vector2(110f, 0f)))
        {
            var groupId = group.Id;
            var groupName = group.Name;
            ExecuteGroupOp($"删除{kindText}「{groupName}」", () => GroupPlanner.DeleteGroup(_config, groupId));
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

    /// <summary>常驻开启管理模式点击红色叉号后的确认弹窗：确认才真正把该插件移出常驻开启，取消则保持原样。</summary>
    private void DrawRemovePersistentConfirmPopup()
    {
        if (_openRemovePersistentPopup)
        {
            ImGui.OpenPopup("移出常驻开启##pmRemovePersistentPopup");
            _openRemovePersistentPopup = false;
        }

        if (!ImGui.BeginPopupModal("移出常驻开启##pmRemovePersistentPopup", ImGuiWindowFlags.AlwaysAutoResize))
            return;

        var id = _pendingRemovePersistentId;
        var displayName = _pendingRemovePersistentName;
        if (string.IsNullOrEmpty(id) || !GroupPlanner.IsPersistent(_config, id))
        {
            _pendingRemovePersistentId = null;
            _pendingRemovePersistentName = null;
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        var entry = FindEntry(id);
        var name = entry?.Name ?? displayName ?? id;
        ImGui.TextColored(Gold, $"确定把「{name}」移出常驻开启吗？");
        ImGui.TextWrapped("移出后该插件不再强制保持开启；若它未被当前激活的情景模式持有，会立即关闭。");
        ImGui.Spacing();

        if (ImGui.Button("移出##pmRemovePersistentYes", new Vector2(110f, 0f)))
        {
            ExecuteGroupOp($"移除常驻开启「{name}」", () => GroupPlanner.RemovePersistent(_config, id));
            _pendingRemovePersistentId = null;
            _pendingRemovePersistentName = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("取消##pmRemovePersistentNo", new Vector2(110f, 0f)))
        {
            _pendingRemovePersistentId = null;
            _pendingRemovePersistentName = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    /// <summary>快捷方式管理模式点击红色叉号后的确认弹窗：确认才把该插件移出快捷方式，取消则保持原样。</summary>
    private void DrawRemoveFavoriteConfirmPopup()
    {
        if (_openRemoveFavoritePopup)
        {
            ImGui.OpenPopup("移出快捷方式##pmRemoveFavoritePopup");
            _openRemoveFavoritePopup = false;
        }

        if (!ImGui.BeginPopupModal("移出快捷方式##pmRemoveFavoritePopup", ImGuiWindowFlags.AlwaysAutoResize))
            return;

        var id = _pendingRemoveFavoriteId;
        var displayName = _pendingRemoveFavoriteName;
        if (string.IsNullOrEmpty(id) || !_config.Favorites.Contains(id, StringComparer.Ordinal))
        {
            _pendingRemoveFavoriteId = null;
            _pendingRemoveFavoriteName = null;
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        var entry = FindEntry(id);
        var name = entry?.Name ?? displayName ?? id;
        ImGui.TextColored(Accent, $"确定把「{name}」移出快捷方式吗？");
        ImGui.TextWrapped("移出后首页快捷方式区不再显示该插件；不会改变插件当前的开启或关闭状态。");
        ImGui.Spacing();

        if (ImGui.Button("移出##pmRemoveFavoriteYes", new Vector2(110f, 0f)))
        {
            GroupPlanner.RemoveFavorite(_config, id);
            _config.Save();
            _pendingRemoveFavoriteId = null;
            _pendingRemoveFavoriteName = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("取消##pmRemoveFavoriteNo", new Vector2(110f, 0f)))
        {
            _pendingRemoveFavoriteId = null;
            _pendingRemoveFavoriteName = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    /// <summary>通用模态提示弹窗：显示错误、忙碌、被锁定原因、导入结果等必须让用户明确看到的信息（代替悬停提示与聊天栏提示）。</summary>
    private void DrawAlertPopup()
    {
        // 提示弹窗固定为原先紧凑宽度（约 132px）的两倍，避免长提示每行只塞几个字。
        const float alertPopupWidth = 264f;
        if (_openAlertPopup)
        {
            ImGui.OpenPopup("提示##pmAlertPopup");
            _openAlertPopup = false;
        }

        ImGui.SetNextWindowSizeConstraints(
            new Vector2(alertPopupWidth, 0f),
            new Vector2(alertPopupWidth, float.MaxValue));
        if (!ImGui.BeginPopupModal("提示##pmAlertPopup", ImGuiWindowFlags.AlwaysAutoResize))
            return;

        ImGui.TextColored(Accent, "插件管理器");
        ImGui.TextWrapped(_alertMessage ?? string.Empty);
        ImGui.Spacing();
        const float okButtonWidth = 110f;
        var centeredX = ImGui.GetCursorPosX() + MathF.Max(0f, (ImGui.GetContentRegionAvail().X - okButtonWidth) * 0.5f);
        ImGui.SetCursorPosX(centeredX);
        if (ImGui.Button("确定##pmAlertOk", new Vector2(okButtonWidth, 0f)))
        {
            _alertMessage = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    // ==================== 快捷操作页 ====================

    private void DrawQuickTab()
    {
        RefreshMinWidth();
        var quickContentLeftX = ImGui.GetCursorScreenPos().X;
        var busy = _controller.IsBusy;
        var exclusiveGroups = _config.Groups.Where(g => g.Type == GroupType.Exclusive).ToList();
        var active = GroupPlanner.GetActiveExclusive(_config);

        // ---- 情景模式（纯文字彩色标题，无外框；标题后跟 [当前情景名]/[已关闭] 状态，状态用不同颜色高亮） ----
        var scenarioRowTop = ImGui.GetCursorScreenPos().Y;
        var scenarioTabHeight = DrawSectionTitleTab("情景模式", Accent);
        // 与快捷方式一致：标题旁的排序图标进入/退出拖动排序模式；拖动情景按钮可调整首页与情景模式页的顺序。
        SameLineCentered(scenarioRowTop, scenarioTabHeight, 8f, 20f);
        if (DrawScenarioManageIconButton(_scenarioManageMode))
        {
            _scenarioManageMode = !_scenarioManageMode;
            _dragScenarioIndex = -1;
        }
        var scenarioStatusText = active == null ? "[已关闭]" : $"[{active.Name}]";
        var scenarioStatusColor = active == null ? Gray : new Vector4(0.40f, 0.95f, 0.95f, 1f);
        SameLineCentered(scenarioRowTop, scenarioTabHeight, 10f, ImGui.GetTextLineHeight());
        ImGui.TextColored(scenarioStatusColor, scenarioStatusText);
        ImGui.Spacing();
        if (exclusiveGroups.Count == 0)
        {
            _scenarioManageMode = false;
            _dragScenarioIndex = -1;
        }

        // 分组标题下方一行简短的功能说明。
        ImGui.TextColored(Gray, "同一时间只启用一个情景，切换时自动开关各情景独有插件。");
        if (_scenarioManageMode)
            ImGui.TextColored(Accent, "拖动以修改情景模式顺序");
        ImGui.Spacing();

        // 标题下方居中显示「所有情景模式」标签。
        const string allScenariosLabel = "所有情景模式";
        var allScenariosLabelWidth = ImGui.CalcTextSize(allScenariosLabel).X;
        var allScenariosLabelY = ImGui.GetCursorScreenPos().Y;
        ImGui.SetCursorScreenPos(new Vector2(quickContentLeftX + (GridContentWidth() - allScenariosLabelWidth) * 0.5f, allScenariosLabelY));
        ImGui.TextDisabled(allScenariosLabel);
        ImGui.SetCursorScreenPos(new Vector2(quickContentLeftX, ImGui.GetCursorScreenPos().Y));
        ImGui.Spacing();

        if (exclusiveGroups.Count > 0)
        {
            // 情景按钮统一宽度：按「5 个按钮 + 4 个间距 = 内容区宽度」反算，5 个恰好铺满一行并与常驻开启 4 列、快捷方式 3 列左右对齐；
            // 名称超 6 个字符只显示前 4 个 + "..."（悬停看全名）。全部采用快捷方式同款带边框圆角长方形，
            // 当前激活项绿色底板 + 亮白文字作图形化区分，文字在按钮内居中。
            var scenarioButtonWidth = ScenarioButtonWidth();
            var rowLeftX = ImGui.GetCursorScreenPos().X;
            var rowY = ImGui.GetCursorScreenPos().Y;
            var normalFill = new Vector4(0.21f, 0.23f, 0.31f, 0.95f);
            var normalHover = new Vector4(0.26f, 0.29f, 0.39f, 0.98f);
            var normalActive = new Vector4(0.17f, 0.19f, 0.26f, 0.98f);
            // 当前激活情景按钮：更鲜艳的绿色高亮（普通按钮保持原深色底）。
            var activeFill = new Vector4(0.16f, 0.68f, 0.44f, 1f);
            var activeHover = new Vector4(0.20f, 0.78f, 0.52f, 1f);
            var activePress = new Vector4(0.12f, 0.56f, 0.36f, 1f);

            for (var index = 0; index < exclusiveGroups.Count; index++)
            {
                var g = exclusiveGroups[index];
                var isActive = active != null && active.Id == g.Id;
                var text = ScenarioNameDisplay.Format(g.Name);

                var col = index % ScenarioColumns;
                if (index > 0 && col == 0)
                    rowY = ImGui.GetCursorScreenPos().Y;
                var buttonPos = new Vector2(rowLeftX + col * (scenarioButtonWidth + QuickButtonSpacing), rowY);
                ImGui.SetCursorScreenPos(buttonPos);

                var clicked = DrawQuickCardButton(
                    $"##pmQuickSwitch_{g.Id}",
                    text,
                    scenarioButtonWidth,
                    isActive ? activeFill : normalFill,
                    isActive ? activeHover : normalHover,
                    isActive ? activePress : normalActive,
                    !busy);

                // 情景排序模式：整个按钮既是拖放源也是拖放目标，拖到另一按钮上松手即调整情景顺序并保存。
                if (_scenarioManageMode && !busy)
                {
                    if (ImGui.BeginDragDropSource())
                    {
                        _dragScenarioIndex = index;
                        ImGui.SetDragDropPayload(ScenarioDragPayloadType, new byte[] { 1 }, (ImGuiCond)0);
                        ImGui.TextUnformatted("情景模式：" + g.Name);
                        ImGui.EndDragDropSource();
                    }

                    if (ImGui.BeginDragDropTarget())
                    {
                        var payload = ImGui.AcceptDragDropPayload(ScenarioDragPayloadType, (ImGuiDragDropFlags)0);
                        if (!payload.IsNull && payload.IsDelivery() && _dragScenarioIndex >= 0 && _dragScenarioIndex != index
                            && _dragScenarioIndex < exclusiveGroups.Count
                            && GroupPlanner.MoveGroupTo(_config, exclusiveGroups[_dragScenarioIndex].Id, g.Id))
                        {
                            _config.Save();
                            _dragScenarioIndex = -1;
                        }
                        ImGui.EndDragDropTarget();
                    }
                }

                // 情景名称被缩写/省略时，悬停按钮显示完整名称。
                if (text != g.Name && ImGui.IsMouseHoveringRect(buttonPos, buttonPos + new Vector2(scenarioButtonWidth, FavoriteChipHeight)))
                    ImGui.SetTooltip(g.Name);
                if (!_scenarioManageMode && clicked && !isActive)
                    ExecuteGroupOp($"切换到情景模式「{g.Name}」", () => GroupPlanner.SwitchExclusive(_config, g.Id));

            }

            // 当前激活情景模式「通过情景模式打开」的插件列表：放在模式切换按钮与「关闭当前情景模式」按钮之间（同组内不用分割线）；
            // 条目完全复用「常驻开启」子项样式（蓝色圆角底板 + 22px 图标 + 左对齐名称 + 外链按钮）。
            // 每行固定 4 个：整体（按完整 4 列计算的网格块）水平居中，块内各行统一从块左边界左对齐（末行不足 4 个也靠左）；
            // 已被常驻开启持有、未安装或管理器自身不列入。
            const int scenarioOpenedColumns = 4;
            var scenarioOpenedEntries = CollectScenarioOpenedEntries(active);
            if (scenarioOpenedEntries.Count > 0)
            {
                ImGui.Spacing();
                // 情景模式打开的插件列表沿用常驻开启条目样式，每行 4 个，4 列宽度按（内容区宽度 − 3 个间距）÷ 4 反算后每项再减 6px
                // （默认字体 178 − 6 = 172px），4 个条目加间距的网格块居中显示，左右各留 12px 空白。
                var openedChipWidth = (GridContentWidth() - QuickButtonSpacing * 3f) / 4f - 6f;
                var openedContentLeftX = ImGui.GetCursorScreenPos().X;
                var openedContentWidth = GridContentWidth();

                // 列表上方居中文本「当前情景模式插件」
                const string scenarioOpenedLabel = "当前情景模式插件";
                var labelWidth = ImGui.CalcTextSize(scenarioOpenedLabel).X;
                var labelCursorY = ImGui.GetCursorScreenPos().Y;
                ImGui.SetCursorScreenPos(new Vector2(openedContentLeftX + (openedContentWidth - labelWidth) * 0.5f, labelCursorY));
                ImGui.TextDisabled(scenarioOpenedLabel);
                ImGui.Spacing();

                // 整体居中的网格块：宽度始终按完整的 4 列计算（与条目数量无关），块内各行统一从块左边界左对齐。
                var openedBlockWidth = scenarioOpenedColumns * openedChipWidth + (scenarioOpenedColumns - 1) * QuickButtonSpacing;
                var openedBlockStartX = openedContentLeftX + (openedContentWidth - openedBlockWidth) * 0.5f;
                var openedRowY = ImGui.GetCursorScreenPos().Y;
                for (var rowStart = 0; rowStart < scenarioOpenedEntries.Count; rowStart += scenarioOpenedColumns)
                {
                    if (rowStart > 0)
                        openedRowY = ImGui.GetCursorScreenPos().Y;
                    var rowCount = Math.Min(scenarioOpenedColumns, scenarioOpenedEntries.Count - rowStart);
                    for (var col = 0; col < rowCount; col++)
                    {
                        ImGui.SetCursorScreenPos(new Vector2(openedBlockStartX + col * (openedChipWidth + QuickButtonSpacing), openedRowY));
                        DrawPersistentChip(scenarioOpenedEntries[rowStart + col], busy, false, openedChipWidth);
                    }
                }
            }

            // 「关闭当前情景模式」单独一行，放在情景模式区域最下面，同样是快捷方式同款带边框圆角按钮（文字居中），
            // 按钮整块在内容区内水平居中。
            var closeScenarioButtonWidth = QuickButtonWidth("关闭当前情景模式");
            ImGui.Spacing();
            ImGui.SetCursorScreenPos(new Vector2(
                quickContentLeftX + (GridContentWidth() - closeScenarioButtonWidth) * 0.5f,
                ImGui.GetCursorScreenPos().Y));
            if (DrawQuickCardButton(
                    "##pmQuickDeactivate",
                    "关闭当前情景模式",
                    closeScenarioButtonWidth,
                    ButtonOff, ButtonOffHovered, ButtonOffActive,
                    active != null && !busy)
                && active != null)
                ExecuteGroupOp($"关闭情景模式「{active.Name}」", () => GroupPlanner.DeactivateExclusive(_config));
        }

        // 情景模式区域与「常驻开启」区域之间的分割线（上下等距，垂直居中于两组之间）。
        DrawQuickSectionDivider(quickContentLeftX);

        // ---- 常驻开启（纯文字彩色标题，无外框；标题与上方分割线的距离和快捷方式标题保持一致；全局唯一列表：始终开启、优先级最高） ----
        var persistentEntries = CollectPersistentEntries();
        var persistentRowTop = ImGui.GetCursorScreenPos().Y;
        var persistentTabHeight = DrawSectionTitleTab("常驻开启", Gold);
        if (persistentEntries.Count > 0)
        {
            SameLineCentered(persistentRowTop, persistentTabHeight, 8f, 20f);
            if (DrawPersistentRefreshIconButton())
                RefreshPersistentPlugins();
            SameLineCentered(persistentRowTop, persistentTabHeight, 6f, 20f);
            if (DrawPersistentManageIconButton(_persistentManageMode))
                _persistentManageMode = !_persistentManageMode;
        }
        else
        {
            _persistentManageMode = false;
        }

        ImGui.Spacing();
        ImGui.TextColored(Gray, "始终开启且优先级最高，不会因情景切换或手动关闭而关闭。");
        if (_persistentManageMode)
            ImGui.TextColored(Gold, "点击右侧红色叉号以移出常驻开启");
        ImGui.Spacing();

        if (persistentEntries.Count > 0)
        {
            // 常驻条目统一宽度：按「5 个条目 + 4 个间距 = 内容区宽度」反算，5 个恰好铺满一行并与情景/快捷方式左右对齐；
            // 条目名称紧跟图标左对齐（见 DrawPersistentChip）。
            var chipWidth = PersistentChipWidth();
            var rowLeftX = ImGui.GetCursorScreenPos().X;
            var rowY = ImGui.GetCursorScreenPos().Y;
            for (var index = 0; index < persistentEntries.Count; index++)
            {
                var col = index % PersistentColumns;
                if (index > 0 && col == 0)
                    rowY = ImGui.GetCursorScreenPos().Y;
                ImGui.SetCursorScreenPos(new Vector2(rowLeftX + col * (chipWidth + QuickButtonSpacing), rowY));
                DrawPersistentChip(persistentEntries[index], busy, _persistentManageMode);
            }
        }

        // ---- 快捷方式（纯文字彩色标题，无外框；与上一组之间加大间距；全局唯一的特殊合集；放在首页最下面） ----
        var favorites = CollectFavoriteEntries();
        if (favorites.Count > 0)
        {
            // 「常驻开启」区域与「快捷方式」区域之间的分割线（上下等距，垂直居中于两组之间）。
            DrawQuickSectionDivider(quickContentLeftX);
            var favoriteRowTop = ImGui.GetCursorScreenPos().Y;
            var favoriteTabHeight = DrawSectionTitleTab("快捷方式", Favorite);
            // 标题不显示数量；管理按钮紧跟标题，用清楚的粉色小齿轮图标进入管理模式（拖动排序 / 移出）。
            SameLineCentered(favoriteRowTop, favoriteTabHeight, 8f, 20f);
            if (DrawFavoriteManageGearButton(_favoriteManageMode))
            {
                _favoriteManageMode = !_favoriteManageMode;
                _dragFavoriteIndex = -1;
            }

            ImGui.Spacing();
            ImGui.TextColored(Gray, "常用插件的独立快捷开关，不受情景切换影响。");
            if (_favoriteManageMode)
                ImGui.TextColored(Favorite, "拖动以修改快捷方式顺序；点击右侧红色叉号以移出快捷方式");
            ImGui.Spacing();

            // 快捷方式条目：固定 4 列网格，4 个条目 + 3 个间距正好等于内容区宽度（与情景 7 列、常驻 5 列左右边缘对齐）。
            var itemWidth = FavoriteItemWidth();
            var rowLeftX = ImGui.GetCursorScreenPos().X;
            var rowY = ImGui.GetCursorScreenPos().Y;
            for (var i = 0; i < favorites.Count; i++)
            {
                var col = i % FavoriteColumns;
                if (i > 0 && col == 0)
                    rowY = ImGui.GetCursorScreenPos().Y;
                ImGui.SetCursorScreenPos(new Vector2(rowLeftX + col * (itemWidth + QuickButtonSpacing), rowY));
                DrawFavoriteItem(favorites[i], busy, i, _favoriteManageMode);
            }
        }
        else
        {
            _favoriteManageMode = false;
            _dragFavoriteIndex = -1;
        }

        // ---- 其他开启（第四个分组：未被情景模式/快捷方式/常驻开启管理、但当前已开启的插件；没有任何此类插件时整组不显示） ----
        var otherEnabled = CollectOtherEnabledEntries();
        if (otherEnabled.Count > 0)
        {
            DrawQuickSectionDivider(quickContentLeftX);
            DrawSectionTitleTab("其他开启", Teal);
            ImGui.Spacing();
            ImGui.TextColored(Gray, "当前已开启，但未由常驻开启、快捷方式或当前激活情景模式管理的插件。");
            ImGui.Spacing();

            // 外观与尺寸与快捷方式条目一致（3 列、同宽 240px）；这些条目固定是已开启状态，不使用绿色强调边框。
            var itemWidth = FavoriteItemWidth();
            var rowLeftX = ImGui.GetCursorScreenPos().X;
            var rowY = ImGui.GetCursorScreenPos().Y;
            for (var i = 0; i < otherEnabled.Count; i++)
            {
                var col = i % FavoriteColumns;
                if (i > 0 && col == 0)
                    rowY = ImGui.GetCursorScreenPos().Y;
                ImGui.SetCursorScreenPos(new Vector2(rowLeftX + col * (itemWidth + QuickButtonSpacing), rowY));
                DrawFavoriteItem(otherEnabled[i], busy, i, manageMode: false, emphasizeOn: false);
            }
        }

        // 快捷操作页内容总高度 → 动态更新窗口最小高度，保证全部元素完整显示。
        UpdateQuickTabMinHeight(ImGui.GetCursorPosY());
    }

    /// <summary>
    /// 快捷操作页统一的“快捷方式同款”按钮/条目底板：带边框圆角长方形（6px 圆角、1px 浅色描边）+ 内部水平/垂直居中文字。
    /// 情景模式按钮与「关闭当前情景」按钮走这里，与快捷方式、常驻条目的圆角底板保持同一视觉风格；
    /// 命中用 InvisibleButton（不依赖 ImGui 默认方形按钮框），禁用时整体压暗。
    /// </summary>
    private static bool DrawQuickCardButton(string id, string label, float width, Vector4 fill, Vector4 fillHovered, Vector4 fillActive, bool enabled, float height = FavoriteChipHeight)
    {
        const float rounding = 6f;
        var p0 = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, height);
        ImGui.InvisibleButton(id, size);
        var hovered = enabled && ImGui.IsItemHovered();
        var held = enabled && ImGui.IsItemActive();
        var clicked = enabled && ImGui.IsItemClicked();

        var bg = held ? fillActive : hovered ? fillHovered : fill;
        var text = new Vector4(0.90f, 0.92f, 0.96f, 1f);
        var border = new Vector4(1f, 1f, 1f, hovered || held ? 0.22f : 0.10f);
        if (!enabled)
        {
            bg.W *= 0.5f;
            text.W *= 0.5f;
            border.W *= 0.5f;
        }

        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(p0, p0 + size, ImGui.GetColorU32(bg), rounding);
        drawList.AddRect(p0, p0 + size, ImGui.GetColorU32(border), rounding);
        var textSize = ImGui.CalcTextSize(label);
        drawList.AddText(
            p0 + new Vector2(MathF.Round((width - textSize.X) * 0.5f), MathF.Round((height - textSize.Y) * 0.5f)),
            ImGui.GetColorU32(text),
            label);
        return clicked;
    }

    /// <summary>
    /// 快捷操作页统一的分区标题样式（情景模式 / 常驻开启 / 快捷方式共用）：只画纯文字彩色标题，不再画圆角底板/描边/底部强调线等外框。
    /// 返回该行行高（至少 20px，与右侧 20px 管理图标对齐），供 <see cref="SameLineCentered"/> 居中放置右侧附加内容。
    /// </summary>
    private static float DrawSectionTitleTab(string title, Vector4 color)
    {
        var rowHeight = MathF.Max(20f, ImGui.GetTextLineHeight());
        var textSize = ImGui.CalcTextSize(title);
        var p0 = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        var textY = p0.Y + MathF.Round((rowHeight - textSize.Y) * 0.5f);
        drawList.AddText(new Vector2(p0.X, textY), ImGui.GetColorU32(color), title);

        ImGui.SetCursorScreenPos(p0);
        ImGui.Dummy(new Vector2(MathF.Ceiling(textSize.X), rowHeight));
        return rowHeight;
    }

    /// <summary>
    /// 首页分组交界处的分割线：只占一个固定高度（QuickSectionDividerBandPx）的间隔带，分割线画在间隔带正中，
    /// 不再使用 ImGui.Separator（其自带上下内边距导致空白过大且不一致）。上一元素与下一元素到分割线的距离因此完全相同且紧凑。
    /// </summary>
    private static void DrawQuickSectionDivider(float contentLeftX)
    {
        var start = ImGui.GetCursorScreenPos();
        var width = GridContentWidth();
        var lineY = start.Y + MathF.Round(QuickSectionDividerBandPx * 0.5f);
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddLine(new Vector2(contentLeftX, lineY), new Vector2(contentLeftX + width, lineY),
            ImGui.GetColorU32(ImGuiCol.Separator), 1f);

        ImGui.SetCursorScreenPos(new Vector2(contentLeftX, start.Y));
        ImGui.Dummy(new Vector2(0f, QuickSectionDividerBandPx));
    }

    /// <summary>紧跟上一次绘制项（同一行），按行高把后续项垂直居中放置，用于分区页签标题右侧的附加文字 / 图标。</summary>
    private static void SameLineCentered(float rowTopY, float rowHeight, float spacing, float itemHeight)
    {
        ImGui.SameLine(0f, spacing);
        var pos = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(pos.X, MathF.Round(rowTopY + (rowHeight - itemHeight) * 0.5f)));
    }

    /// <summary>快捷方式名称栏固定宽度 = 8 个汉字宽（按当前字体实际像素计算，字体缩放时同步变化）。</summary>
    private static float FavoriteNameMaxWidth() => ImGui.CalcTextSize("汉").X * FavoriteNameDisplay.MaxFullWidthCharacters;

    /// <summary>快捷方式基准条目宽度（窗口宽度基准）：内边距 + 图标 + 间距 + 8 个汉字宽的名称栏 + 间距 + 打开设置/主页按钮 + 间距 + 图形开关 + 内边距。</summary>
    private static float FavoriteChipWidth() =>
        FavoriteChipPadding * 2f + FavoriteIconSize + 6f + FavoriteNameMaxWidth() + 6f + OpenUiButtonSize + 8f + FavoriteSwitchWidth;

    /// <summary>快捷方式实际条目宽度：按「3 个条目 + 2 个间距 = 内容区宽度」反算（默认字体 (736-16)/3 = 240px），3 个恰好铺满一行。</summary>
    private static float FavoriteItemWidth() =>
        (GridContentWidth() - QuickButtonSpacing * (FavoriteColumns - 1)) / FavoriteColumns;

    /// <summary>快捷方式条目名称栏可用宽度 = 实际条目宽 − 内边距/图标/间距/外链按钮/间距/开关后的剩余宽度，随字体缩放。</summary>
    private static float FavoriteItemNameMaxWidth() =>
        MathF.Max(20f, FavoriteItemWidth()
            - (FavoriteChipPadding * 2f + FavoriteIconSize + 6f + 6f + OpenUiButtonSize + 8f + FavoriteSwitchWidth));

    /// <summary>常驻条目固定宽度：按「4 个条目 + 3 个间距 = 内容区宽度」反算（默认字体 (736-24)/4 = 178px），4 个恰好铺满一行。</summary>
    private static float PersistentChipWidth() =>
        (GridContentWidth() - QuickButtonSpacing * (PersistentColumns - 1)) / PersistentColumns;

    /// <summary>快捷方式条目内「打开设置/主页」按钮相对条目左上角的位置（位于名称栏与开关之间）。</summary>
    private static Vector2 FavoriteOpenUiButtonOffset(float width, float height) =>
        new(width - FavoriteChipPadding - FavoriteSwitchWidth - 8f - OpenUiButtonSize, MathF.Round((height - OpenUiButtonSize) * 0.5f));

    /// <summary>常驻条目内「打开设置/主页」按钮相对条目左上角的位置（管理模式也保持不变，删除叉号在其右侧）。</summary>
    private static Vector2 PersistentOpenUiButtonOffset(float width, float height, bool manageMode) =>
        new(width - FavoriteChipPadding - OpenUiButtonSize - (manageMode ? 6f + PersistentChipDeleteSize : 0f),
            MathF.Round((height - OpenUiButtonSize) * 0.5f));

    /// <summary>
    /// 首页条目的显示名（快捷方式 / 常驻共用）：能放下就完整显示；放不下时，英文名改用首字母缩写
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

    private static string FavoriteDisplayName(string name) => ChipDisplayName(name, FavoriteItemNameMaxWidth());

    /// <summary>按配置顺序收集「已安装且非自身」的常驻插件（未安装的常驻项不显示）。</summary>
    private List<PluginEntry> CollectPersistentEntries()
    {
        var list = new List<PluginEntry>();
        foreach (var name in _config.PersistentPlugins)
        {
            var entry = FindEntry(name);
            if (entry != null && !entry.IsSelf)
                list.Add(entry);
        }

        return list;
    }

    /// <summary>
    /// 刷新常驻开启：先重新扫描插件状态，再把被卫月原生关闭（或状态已不一致）的常驻插件重新开启；
    /// 已开启的常驻插件不产生变更，其他分组/快捷方式/未分组插件不受影响。
    /// </summary>
    private void RefreshPersistentPlugins()
    {
        _controller.Refresh();

        var changes = CollectPersistentEntries()
            .Where(p => !p.IsChecked)
            .Select(p => new PluginChange(p.InternalName, true, "刷新常驻开启"))
            .ToList();
        if (changes.Count == 0)
            return;

        try
        {
            if (!_controller.TryApply($"刷新常驻开启（重新开启 {changes.Count} 个插件）", changes, announceInChat: false))
                ShowNotice("上一项操作还在执行，请稍候");
        }
        catch (Exception ex)
        {
            ShowNotice(ex.Message);
        }
    }

    /// <summary>
    /// 收集「其他开启」分组插件：已开启（WantEnabled）且未被常驻开启、快捷方式或当前激活情景模式管理的已安装插件，
    /// 排除插件管理器自身；属于未激活情景模式的插件若当前已开启，也算“其他开启”。按插件扫描列表（名称排序）返回。
    /// </summary>
    private List<PluginEntry> CollectOtherEnabledEntries()
    {
        var managed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in _config.PersistentPlugins)
            managed.Add(name);
        foreach (var name in _config.Favorites)
            managed.Add(name);
        var active = GroupPlanner.GetActiveExclusive(_config);
        if (active != null)
        {
            foreach (var name in active.Plugins)
                managed.Add(name);
        }

        var selfInternalName = _controller.SelfInternalName;
        return _controller.Plugins
            .Where(p => !p.IsSelf
                        && !string.Equals(p.InternalName, selfInternalName, StringComparison.Ordinal)
                        && p.WantEnabled
                        && !managed.Contains(p.InternalName))
            .ToList();
    }

    /// <summary>
    /// 收集当前激活情景模式「通过情景模式打开」的插件：按情景成员顺序取已安装且非自身的条目，
    /// 跳过同时属于常驻开启的插件（它们由常驻开启保持开启，不算由情景模式打开）与未安装成员。
    /// </summary>
    private List<PluginEntry> CollectScenarioOpenedEntries(PluginGroup? active)
    {
        var list = new List<PluginEntry>();
        if (active == null)
            return list;

        foreach (var name in active.Plugins)
        {
            if (GroupPlanner.IsPersistent(_config, name))
                continue;

            var entry = FindEntry(name);
            if (entry != null && !entry.IsSelf)
                list.Add(entry);
        }

        return list;
    }

    /// <summary>按配置顺序收集「已安装且非自身」的快捷方式插件（未安装的快捷方式项不显示，也不参与排序下标）。</summary>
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

    /// <summary>把界面上下标为 from/to 的快捷方式条目调换位置（经 GroupPlanner.MoveFavorite 改配置并立即保存）。</summary>
    private void MoveFavoriteByDisplayedIndex(int from, int to)
    {
        var shown = CollectFavoriteEntries();
        if (from < 0 || from >= shown.Count || to < 0 || to >= shown.Count || from == to)
            return;

        if (GroupPlanner.MoveFavorite(_config, shown[from].InternalName, shown[to].InternalName))
            _config.Save();
    }

    /// <summary>
    /// 首页快捷方式条目：图标 + 名称 + 图形化开关（用胶囊滑块的颜色与圆钮位置表示开关，不用文字）。
    /// 普通模式：点击滑块单独开关该插件——被常驻/当前情景持有时锁定为开（压暗不可点，悬停提示持有者），
    /// 处于关闭状态时可直接开启，未被锁定时可自由开关。
    /// 管理（拖动排序 / 删除）模式：左侧整块条目作为拖放源与拖放目标，按住拖到另一条目上即可调整快捷方式顺序（立即保存）；
    /// 右侧显示红色圆形叉号按钮，点击弹窗确认后把该插件移出快捷方式；此时开关不再绘制。
    /// </summary>
    private void DrawFavoriteItem(PluginEntry p, bool busy, int index, bool manageMode, bool emphasizeOn = true)
    {
        var locked = GroupPlanner.IsLockedOn(_config, p.InternalName, out var holders);
        var isOn = p.IsChecked;
        var canToggle = !manageMode && !busy && !locked && !p.IsBusyState;

        // 条目宽度按 3 列反算（默认约 322.67px），名称栏占用剩余宽度；放不下时英文名显示为首字母缩写，其它省略截断。
        var nameText = FavoriteDisplayName(p.Name);
        var width = FavoriteItemWidth();
        const float height = FavoriteChipHeight;
        var size = new Vector2(width, height);
        var p0 = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();

        var chipHovered = false;
        var showFavoriteDropTarget = false;
        if (manageMode)
        {
            // 管理模式下先提交左侧隐形按钮作为拖放项；右侧留给红色删除叉号，避免两个可点区域重叠导致误触。
            var dragWidth = MathF.Max(20f, width - FavoriteChipPadding - PersistentChipDeleteSize - 4f);
            ImGui.InvisibleButton($"##pmFavDrag_{p.InternalName}", new Vector2(dragWidth, height));
            chipHovered = ImGui.IsItemHovered();

            // 必须在隐形按钮提交后立刻注册拖放源/目标（中间不能再插入其他 ImGui 项），否则目标判定与黄色高亮会失效。
            if (ImGui.BeginDragDropSource())
            {
                _dragFavoriteIndex = index;
                ImGui.SetDragDropPayload(FavoriteDragPayloadType, new byte[] { 1 }, (ImGuiCond)0);
                ImGui.TextUnformatted("快捷方式：" + p.Name);
                ImGui.EndDragDropSource();
            }

            if (ImGui.BeginDragDropTarget())
            {
                // 关闭 ImGui 默认按 LastItemData 画的黄框（会被前面工具/布局影响而偏移），
                // 改为按整张快捷方式卡片的精确范围在卡片绘制完成后自绘目标高亮框。
                var payload = ImGui.AcceptDragDropPayload(FavoriteDragPayloadType, ImGuiDragDropFlags.AcceptNoDrawDefaultRect);
                if (!payload.IsNull && _dragFavoriteIndex >= 0 && _dragFavoriteIndex != index)
                {
                    showFavoriteDropTarget = true;
                    if (payload.IsDelivery())
                    {
                        MoveFavoriteByDisplayedIndex(_dragFavoriteIndex, index);
                        _dragFavoriteIndex = -1;
                    }
                }
                ImGui.EndDragDropTarget();
            }
        }

        // 圆角底板统一为原来的近透明浅色（不再整块高亮）；开启状态仅用绿色边框区分，未开启保持原来的浅色描边。
        var bg = new Vector4(1f, 1f, 1f, 0.06f);
        var borderColor = manageMode && chipHovered
            ? new Vector4(0.55f, 0.75f, 1f, 0.90f)
            : isOn && emphasizeOn
                ? new Vector4(0.30f, 0.75f, 0.50f, 0.95f)
                : new Vector4(1f, 1f, 1f, 0.10f);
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
            const string initial = "?";
            var initialSize = ImGui.CalcTextSize(initial);
            drawList.AddText(iconMin + new Vector2(MathF.Round((FavoriteIconSize - initialSize.X) * 0.5f), MathF.Round((FavoriteIconSize - initialSize.Y) * 0.5f)),
                ImGui.GetColorU32(new Vector4(0.85f, 0.90f, 1f, isOn ? 1f : 0.7f)), initial);
        }

        // 名称
        var nameLeft = p0.X + FavoriteChipPadding + FavoriteIconSize + 6f;
        var namePos = new Vector2(nameLeft, p0.Y + MathF.Round((height - ImGui.GetTextLineHeight()) * 0.5f));
        drawList.AddText(namePos, ImGui.GetColorU32(isOn ? new Vector4(0.96f, 0.97f, 1f, 1f) : new Vector4(0.74f, 0.78f, 0.86f, 1f)), nameText);
        // 名称被英文缩写或省略截断时，悬停名称区域显示完整名称（拖动过程中不弹出，避免遮挡拖放目标）。
        if (nameText != p.Name
            && _dragFavoriteIndex < 0
            && ImGui.IsMouseHoveringRect(new Vector2(nameLeft, p0.Y), new Vector2(nameLeft + FavoriteItemNameMaxWidth(), p0.Y + height)))
            ImGui.SetTooltip(p.Name);

        // 外链图形按钮：打开该插件的设置/主页（管理模式下只绘制压暗图标，不参与点击，避免与整块拖拽冲突）
        DrawOpenPluginUiButton(p, p0 + FavoriteOpenUiButtonOffset(width, height), !manageMode);

        var switchPos = p0 + new Vector2(width - FavoriteChipPadding - FavoriteSwitchWidth, MathF.Round((height - FavoriteSwitchHeight) * 0.5f));

        if (manageMode)
        {
            // 目标高亮框在卡片内容绘制完成后统一画在最上层，避免被底板/名称/图标遮住；
            // 除拖放目标判定外，再用拖动下标 + 鼠标悬停整卡作为兜底，保证黄框不会因目标判定时序丢失。
            if (!showFavoriteDropTarget
                && _dragFavoriteIndex >= 0
                && _dragFavoriteIndex != index
                && ImGui.IsMouseDown(ImGuiMouseButton.Left)
                && ImGui.IsMouseHoveringRect(p0, p0 + size))
                showFavoriteDropTarget = true;

            if (showFavoriteDropTarget)
            {
                var boxMin = p0 + new Vector2(1f, 1f);
                var boxMax = p0 + size - new Vector2(1f, 1f);
                drawList.AddRect(boxMin, boxMax, ImGui.GetColorU32(new Vector4(0.95f, 0.78f, 0.40f, 0.98f)), 5f, 0, 2.4f);
            }

            // 右侧红色圆形叉号：点击后弹窗确认再移出快捷方式（与常驻开启管理一致）。
            var delPos = p0 + new Vector2(width - FavoriteChipPadding - PersistentChipDeleteSize,
                MathF.Round((height - PersistentChipDeleteSize) * 0.5f));
            ImGui.SetCursorScreenPos(delPos);
            var deleteClicked = DrawPersistentDeleteButton($"##pmFavoriteDelete_{p.InternalName}", PersistentChipDeleteSize, out var deleteHovered);
            if (deleteHovered)
                ImGui.SetTooltip("移出快捷方式");
            if (deleteClicked && !busy)
            {
                _pendingRemoveFavoriteId = p.InternalName;
                _pendingRemoveFavoriteName = p.Name;
                _openRemoveFavoritePopup = true;
            }

            // 用完整条目尺寸的 Dummy 占位，供外层按 GetItemRectMax() 自动换行。
            ImGui.SetCursorScreenPos(p0);
            ImGui.Dummy(size);
            return;
        }

        // 普通模式：图形化开关是唯一可点击区域（状态完全用颜色与圆钮位置表达）。
        ImGui.SetCursorScreenPos(switchPos);
        var clicked = DrawToggleSwitch($"##pmFavToggle_{p.InternalName}", isOn, canToggle, out var switchHovered, FavoriteSwitchWidth, FavoriteSwitchHeight);
        // 不可开关的原因（被常驻开启/当前情景锁定、忙碌等）用悬停提示展示，不弹模态弹窗。
        if (switchHovered)
            ImGui.SetTooltip(BuildToggleTooltip(p, busy, locked, holders));
        if (clicked)
        {
            var target = !isOn;
            try
            {
                var changes = GroupPlanner.ManualToggle(_config, p.InternalName, target);
                var toggleSubject = emphasizeOn ? "快捷方式插件" : "插件";
                if (!_controller.TryApply(target ? $"开启{toggleSubject}「{p.Name}」" : $"关闭{toggleSubject}「{p.Name}」", changes, announceInChat: false))
                    ShowNotice("上一项操作还在执行，请稍候");
            }
            catch (Exception ex)
            {
                ShowNotice(ex.Message);
            }
        }

        // 用等尺寸 Dummy 占位，供外层按 GetItemRectMax() 自动换行；Dummy 不参与命中，不影响开关点击。
        ImGui.SetCursorScreenPos(p0);
        ImGui.Dummy(size);
    }

    /// <summary>
    /// 首页常驻条目：与快捷方式条目「开启」状态完全一致的配色风格（同款蓝色圆角底板 + 同色描边 + 22px 图标 + 亮白名称文字），
    /// 名称紧跟图标左对齐；常驻即始终开启，所以没有开关、宽度更窄（不显示开关文字，也不可切换开关）。
    /// 普通模式只展示；管理模式下条目右侧出现红色圆形叉号按钮，点击把该插件移出常驻（不再强制保持开启）。
    /// </summary>
    private void DrawPersistentChip(PluginEntry p, bool busy, bool manageMode, float widthOverride = 0f)
    {
        var width = widthOverride > 0f ? widthOverride : PersistentChipWidth();
        var nameMaxWidth = MathF.Max(20f, width
            - (FavoriteChipPadding * 2f + FavoriteIconSize + 6f + 6f + OpenUiButtonSize
               + (manageMode ? 6f + PersistentChipDeleteSize : 0f)));
        var nameText = ChipDisplayName(p.Name, nameMaxWidth);
        const float height = FavoriteChipHeight;
        var size = new Vector2(width, height);
        var p0 = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();

        // 常驻开启与「当前模式插件」固定为开启状态，不需要绿色边框强调：统一使用原来的近透明浅色底板 + 浅色描边。
        drawList.AddRectFilled(p0, p0 + size, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.06f)), 6f);
        drawList.AddRect(p0, p0 + size, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.10f)), 6f);

        // 图标（与快捷方式条目同款 22px）
        var iconMin = p0 + new Vector2(FavoriteChipPadding, MathF.Round((height - FavoriteIconSize) * 0.5f));
        var texture = _controller.GetIcon(p) ?? _controller.DefaultIcon;
        if (texture != null)
        {
            drawList.AddImageRounded(texture.Handle, iconMin, iconMin + new Vector2(FavoriteIconSize, FavoriteIconSize),
                Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f)), 4f);
        }
        else
        {
            drawList.AddRectFilled(iconMin, iconMin + new Vector2(FavoriteIconSize, FavoriteIconSize),
                ImGui.GetColorU32(new Vector4(0.20f, 0.24f, 0.32f, 1f)), 4f);
            const string initial = "?";
            var initialSize = ImGui.CalcTextSize(initial);
            drawList.AddText(iconMin + new Vector2(MathF.Round((FavoriteIconSize - initialSize.X) * 0.5f), MathF.Round((FavoriteIconSize - initialSize.Y) * 0.5f)),
                ImGui.GetColorU32(new Vector4(0.85f, 0.90f, 1f, 1f)), initial);
        }

        // 名称：与快捷方式条目一致，紧跟图标左对齐（图标右侧 6px 起），文本颜色/字号也与快捷方式「开启」状态完全一致；
        // 名称可占宽度由条目宽反算并限制在图标右侧与外链/删除按钮左侧之间（过长会先缩写再省略）。
        var openOffset = PersistentOpenUiButtonOffset(width, height, manageMode);
        var textAreaLeft = FavoriteChipPadding + FavoriteIconSize + 6f;
        var textAreaRight = openOffset.X - 6f;
        var namePos = p0 + new Vector2(textAreaLeft, MathF.Round((height - ImGui.GetTextLineHeight()) * 0.5f));
        drawList.AddText(namePos, ImGui.GetColorU32(new Vector4(0.96f, 0.97f, 1f, 1f)), nameText);
        // 名称被缩写或省略截断时，悬停名称区域显示完整名称（常驻开启与「当前模式插件」列表共用）。
        if (nameText != p.Name
            && ImGui.IsMouseHoveringRect(p0 + new Vector2(textAreaLeft, 0f), p0 + new Vector2(textAreaRight, height)))
            ImGui.SetTooltip(p.Name);

        // 外链图形按钮：打开该插件的设置/主页（常驻条目管理模式也保持可点，删除叉号在其右侧）
        DrawOpenPluginUiButton(p, p0 + openOffset, true);

        if (manageMode)
        {
            // 管理模式：右侧红色圆形叉号（唯一可点击区域），点击把该插件移出常驻。
            var delPos = p0 + new Vector2(width - FavoriteChipPadding - PersistentChipDeleteSize, MathF.Round((height - PersistentChipDeleteSize) * 0.5f));
            ImGui.SetCursorScreenPos(delPos);
            var clicked = DrawPersistentDeleteButton($"##pmPersistentDelete_{p.InternalName}", PersistentChipDeleteSize, out var deleteHovered);
            if (deleteHovered)
                ImGui.SetTooltip("移出常驻开启");
            if (clicked && !busy)
            {
                // 先弹窗确认，确认后再真正移出常驻开启（避免误点红色叉号立即移除）。
                _pendingRemovePersistentId = p.InternalName;
                _pendingRemovePersistentName = p.Name;
                _openRemovePersistentPopup = true;
            }
        }

        // 用等尺寸 Dummy 占位，供外层按 GetItemRectMax() 自动换行；Dummy 不参与命中，不影响删除点击。
        ImGui.SetCursorScreenPos(p0);
        ImGui.Dummy(size);
    }

    /// <summary>
    /// 首页快捷方式 / 常驻条目内的外链图形按钮：打开该插件的设置界面（优先）或主页。
    /// 非交互模式只画压暗的外链（快捷方式拖拽管理时不影响整块拖拽）；交互模式点击调用控制器 TryOpenPluginUi。
    /// </summary>
    private void DrawOpenPluginUiButton(PluginEntry p, Vector2 pos, bool interactive)
    {
        // 未开启的插件：外链按钮不可交互——不响应悬浮/点击、无悬停高亮，只画压暗图标。
        if (!p.IsChecked)
            interactive = false;

        var size = new Vector2(OpenUiButtonSize, OpenUiButtonSize);
        var hovered = false;
        var clicked = false;
        if (interactive)
        {
            ImGui.SetCursorScreenPos(pos);
            ImGui.InvisibleButton($"##pmOpenPluginUi_{p.InternalName}", size);
            hovered = ImGui.IsItemHovered();
            clicked = ImGui.IsItemClicked();
        }

        var drawList = ImGui.GetWindowDrawList();
        var max = pos + size;
        if (hovered)
            drawList.AddRectFilled(pos, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.14f)), 4f);

        var color = ImGui.GetColorU32(!interactive
            ? new Vector4(0.55f, 0.58f, 0.64f, 0.55f)
            : hovered
                ? new Vector4(1f, 1f, 1f, 1f)
                : new Vector4(0.78f, 0.84f, 0.96f, 1f));

        // 外链 / 打开页面图标（参考原生“打开主页”样式：方框右上角开口 + 指向右上的箭头，自绘不依赖字体字形）
        var x0 = pos.X + 3.4f;
        var y0 = pos.Y + 5.6f;
        var x1 = pos.X + 12.0f;
        var y1 = pos.Y + 14.2f;
        drawList.AddLine(new Vector2(x0, y0), new Vector2(x0, y1), color, 1.6f);
        drawList.AddLine(new Vector2(x0, y1), new Vector2(x1, y1), color, 1.6f);
        drawList.AddLine(new Vector2(x1, y1), new Vector2(x1, y0 + 3.2f), color, 1.6f);
        drawList.AddLine(new Vector2(x0, y0), new Vector2(x0 + 3.4f, y0), color, 1.6f);
        var arrowTip = new Vector2(pos.X + 14.2f, pos.Y + 3.8f);
        drawList.AddLine(new Vector2(pos.X + 8.8f, pos.Y + 9.2f), arrowTip, color, 1.7f);
        drawList.AddLine(arrowTip, new Vector2(pos.X + 9.6f, arrowTip.Y), color, 1.7f);
        drawList.AddLine(arrowTip, new Vector2(arrowTip.X, pos.Y + 8.4f), color, 1.7f);

        // 插件没有设置/主页或未加载时点击静默无动作，不再向聊天栏输出提示。
        if (clicked)
            _controller.TryOpenPluginUi(p);
    }

    /// <summary>常驻条目管理模式下的红色圆形叉号删除按钮（自绘，不依赖字体字形）。</summary>
    private static bool DrawPersistentDeleteButton(string id, float size, out bool hovered)
    {
        var min = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton(id, new Vector2(size, size));
        hovered = ImGui.IsItemHovered();
        var clicked = ImGui.IsItemClicked();

        var drawList = ImGui.GetWindowDrawList();
        var center = min + new Vector2(size * 0.5f, size * 0.5f);
        var radius = size * 0.5f - 0.5f;
        var bg = hovered ? new Vector4(0.95f, 0.42f, 0.40f, 1f) : new Vector4(0.78f, 0.30f, 0.30f, 0.95f);
        drawList.AddCircleFilled(center, radius, ImGui.GetColorU32(bg), 16);
        var crossColor = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.95f));
        var arm = radius * 0.42f;
        drawList.AddLine(center + new Vector2(-arm, -arm), center + new Vector2(arm, arm), crossColor, 1.6f);
        drawList.AddLine(center + new Vector2(-arm, arm), center + new Vector2(arm, -arm), crossColor, 1.6f);
        return clicked;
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
        // 表头标题行始终带一层可见的深蓝底色（不再依赖滚动条/外侧竖线来区分标题与右侧区域）。
        ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, new Vector4(0.16f, 0.21f, 0.30f, 0.95f));
        if (!ImGui.BeginTable("##pmPluginTable", 2, tableFlags, tableSize))
        {
            ImGui.PopStyleColor();
            return;
        }

        // 冻结表头行：只有插件行参与滚动，列标题固定在上方。
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("插件", ImGuiTableColumnFlags.WidthStretch, 4.2f);
        ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthStretch, 1.8f);
        ImGui.TableHeadersRow();
        ImGui.PopStyleColor();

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
        }

        // 第二行：作者 + 一句话简介
        var author = string.IsNullOrWhiteSpace(p.Manifest?.Author) ? "未知作者" : p.Manifest!.Author!.Trim();
        var authorText = FitText(author, textWidth * 0.4f);
        ImGui.TextColored(Gray, authorText);
        var authorWidth = ImGui.CalcTextSize(authorText).X;

        var punchline = FirstLine(p.Manifest?.Punchline);
        if (punchline.Length > 0)
        {
            var punchMaxWidth = textWidth - authorWidth - 8f;
            if (punchMaxWidth > 24f)
            {
                ImGui.SameLine(0f, 8f);
                ImGui.TextColored(Dim, FitText(punchline, punchMaxWidth));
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
        // 禁用的开关（被常驻开启/当前情景锁定、忙碌、管理器自身等）用悬停提示说明原因，不弹模态弹窗。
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
            return "由" + string.Join("、", holders) + "保持开启，无法单独关闭；\n常驻开启插件需先移除常驻开启，情景插件请关闭情景或移出成员";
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
    /// 禁用的视觉会保留状态色但压暗（被集合锁定 / 忙碌 / 自身）。快捷方式管理模式下用它画不可点的静态图形。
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
            const string initial = "?";
            var textSize = ImGui.CalcTextSize(initial);
            var textPos = min + new Vector2((size - textSize.X) * 0.5f, (size - textSize.Y) * 0.5f);
            drawList.AddText(textPos, ImGui.GetColorU32(new Vector4(0.80f, 0.86f, 0.96f, 1f)), initial);
        }

        ImGui.Dummy(new Vector2(size, size));
    }

    /// <summary>
    /// 「状态」列：运行状态 + 所属归属标签合并展示。开启/关闭/运行中这些开关本身已表达的状态不再用文字重复；
    /// 仅显示异常/过渡状态（未运行、加载中、加载失败、API 过时等）以及常驻开启（金色）/快捷方式（粉色）/情景标签；被规则锁定时第二行提示「已锁定保持开启」。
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

        if (GroupPlanner.IsPersistent(_config, p.InternalName))
        {
            if (drew)
                ImGui.SameLine(0f, 10f);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Gold, "常驻开启");
            drew = true;
        }

        if (GroupPlanner.IsFavorite(_config, p.InternalName))
        {
            if (drew)
                ImGui.SameLine(0f, 10f);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Favorite, "快捷方式");
            drew = true;
        }

        // 所属情景模式合并为一个文本：「情景·名称1、名称2、名称3」，不再给每个名称重复加「情景·」；
        // 状态列宽度不够时按可用宽度省略截断，悬停显示完整文本。任一情景为当前激活情景时整体用青色高亮，否则用灰色。
        var scenarioNames = new List<string>();
        var anyScenarioActive = false;
        foreach (var g in _config.Groups)
        {
            if (g.Type != GroupType.Exclusive || !g.Plugins.Contains(p.InternalName, StringComparer.Ordinal))
                continue;

            scenarioNames.Add(g.Name);
            if (_config.ActiveExclusiveId == g.Id)
                anyScenarioActive = true;
        }

        if (scenarioNames.Count > 0)
        {
            if (drew)
                ImGui.SameLine(0f, 10f);

            var fullText = "情景·" + string.Join("、", scenarioNames);
            var maxWidth = Math.Max(40f, ImGui.GetContentRegionAvail().X - 2f);
            var showText = FitText(fullText, maxWidth);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(anyScenarioActive ? Teal : Dim, showText);
            drew = true;
        }

        if (!drew)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("未分组");
        }

        if (locked)
            ImGui.TextColored(Dim, "已锁定保持开启");
    }

    private void DrawGroupManageButton(PluginEntry p, bool busy)
    {
        var popupId = $"##pmManagePopup_{p.InternalName}";

        ImGui.BeginDisabled(busy);
        if (ImGui.Button($"合集管理##pmManage_{p.InternalName}", new Vector2(84f, 0f)))
            ImGui.OpenPopup(popupId);
        ImGui.EndDisabled();

        if (!ImGui.BeginPopup(popupId))
            return;

        ImGui.TextColored(Accent, FitText(p.Name, 300f));
        ImGui.Separator();

        // 顺序：常驻 → 快捷方式 → 情景模式（快捷方式在情景模式上方）。
        DrawPersistentSection(p, busy);
        ImGui.Separator();
        DrawFavoriteSection(p, busy);
        ImGui.Separator();
        DrawMembershipSection(p, busy);

        ImGui.EndPopup();
    }

    /// <summary>合集管理弹窗里的「常驻」区：全局唯一、始终开启、优先级最高；勾选立即开启该插件，取消即移出常驻。</summary>
    private void DrawPersistentSection(PluginEntry p, bool busy)
    {
        ImGui.TextColored(Gold, "常驻开启");
        var isPersistent = GroupPlanner.IsPersistent(_config, p.InternalName);

        ImGui.BeginDisabled(busy);
        if (ImGui.Checkbox($"设为常驻开启##pmPersistent_{p.InternalName}", ref isPersistent))
        {
            if (isPersistent)
                ExecuteGroupOp($"把「{p.Name}」设为常驻开启", () => GroupPlanner.AddPersistent(_config, p.InternalName));
            else
                ExecuteGroupOp($"移除常驻开启「{p.Name}」", () => GroupPlanner.RemovePersistent(_config, p.InternalName));
        }
        ImGui.EndDisabled();
    }

    /// <summary>
    /// 合集管理弹窗里的「快捷方式」区：全局唯一、平时只是归属标记（可随时开关），与常驻互斥——
    /// 勾选加入快捷方式时若插件是常驻，会自动移出常驻（未被当前情景持有时同时关闭该插件）。
    /// </summary>
    private void DrawFavoriteSection(PluginEntry p, bool busy)
    {
        ImGui.TextColored(Favorite, "快捷方式");
        var isFavorite = GroupPlanner.IsFavorite(_config, p.InternalName);

        ImGui.BeginDisabled(busy);
        if (ImGui.Checkbox($"加入快捷方式##pmFavorite_{p.InternalName}", ref isFavorite))
        {
            if (isFavorite)
            {
                var changes = GroupPlanner.AddFavorite(_config, p.InternalName);
                if (changes.Count > 0)
                {
                    if (!_controller.TryApply($"把「{p.Name}」加入快捷方式（移除常驻开启）", changes, announceInChat: true))
                        ShowNotice("上一项操作还在执行，请稍候");
                }
                else
                {
                    _config.Save();
                }
            }
            else
            {
                GroupPlanner.RemoveFavorite(_config, p.InternalName);
                _config.Save();
            }
        }
        ImGui.EndDisabled();
    }

    /// <summary>合集管理弹窗里的「情景模式」区：勾选加入/取消移出当前插件。</summary>
    private void DrawMembershipSection(PluginEntry p, bool busy)
    {
        var groups = _config.Groups.Where(g => g.Type == GroupType.Exclusive).ToList();
        ImGui.TextColored(Teal, "情景模式");

        if (groups.Count == 0)
            return;

        ImGui.BeginDisabled(busy);
        foreach (var g in groups)
        {
            var member = g.Plugins.Contains(p.InternalName, StringComparer.Ordinal);
            if (ImGui.Checkbox($"{g.Name}##pmMemberToggle_{p.InternalName}_{g.Id}", ref member))
            {
                if (member)
                    ExecuteGroupOp($"把「{p.Name}」加入情景模式「{g.Name}」", () => GroupPlanner.AddToGroup(_config, g.Id, p.InternalName));
                else
                    ExecuteGroupOp($"从情景模式「{g.Name}」移出「{p.Name}」", () => GroupPlanner.RemoveFromGroup(_config, g.Id, p.InternalName));
            }

            ImGui.SameLine(0f, 10f);
            var isOn = _config.ActiveExclusiveId == g.Id;
            ImGui.TextColored(isOn ? Teal : Dim, isOn ? "当前情景" : "未激活");
        }
        ImGui.EndDisabled();
    }

    // ==================== 情景模式页 ====================

    private void DrawGroupTab()
    {
        DrawGroupToolbar();
        if (_creatingExclusive)
            DrawCreateGroupForm();

        ImGui.Separator();

        var groups = _config.Groups.Where(g => g.Type == GroupType.Exclusive).ToList();
        var selectedId = _selectedExclusiveId;
        if (selectedId == null || groups.All(g => g.Id != selectedId))
            selectedId = groups.Count > 0 ? groups[0].Id : null;
        _selectedExclusiveId = selectedId;

        var avail = ImGui.GetContentRegionAvail();
        var bodyHeight = Math.Max(160f, avail.Y - 2f);
        // 列表宽度按最长的集合名称自适应，保证名称完整显示（名称/插件数/操作三栏都不截断）。
        var listWidth = ComputeGroupListWidth(groups, avail.X);

        ImGui.BeginChild("##pmExclusiveList", new Vector2(listWidth, bodyHeight), true);
        DrawGroupList(groups, selectedId);
        ImGui.EndChild();

        ImGui.SameLine();

        ImGui.BeginChild("##pmExclusiveDetail", new Vector2(0f, bodyHeight), true);
        var selected = selectedId == null ? null : groups.FirstOrDefault(g => g.Id == selectedId);
        if (selected == null)
            DrawEmptyDetail();
        else
            DrawGroupDetail(selected);
        ImGui.EndChild();
    }

    /// <summary>情景模式页顶部工具条：新建 / 重新应用 / 从插件合集导入；按钮行下方单独一行显示当前情景。</summary>
    private void DrawGroupToolbar()
    {
        var busy = _controller.IsBusy;
        var active = GroupPlanner.GetActiveExclusive(_config);

        ImGui.BeginDisabled(busy);

        const string newLabel = "+ 新建情景模式##pmNewExclusive";
        if (_creatingExclusive)
        {
            // 正在新建时，入口按钮保持高亮，表单显示在工具条下方。
            PushButtonColors(ButtonOn, ButtonOnHovered, ButtonOnActive);
            ImGui.Button(newLabel, new Vector2(142f, 0f));
            PopButtonColors();
        }
        else if (ImGui.Button(newLabel, new Vector2(142f, 0f)))
        {
            _creatingExclusive = true;
            _newGroupName = string.Empty;
            _newGroupError = null;
            _focusNewGroupInput = true;
            ResetRenameState();
        }

        ImGui.SameLine(0f, 8f);
        if (ImGui.Button("重新应用分组规则##pmReapply", new Vector2(148f, 0f)))
            ExecuteGroupOp("重新应用分组规则", () => GroupPlanner.Reapply(_config));

        ImGui.SameLine(0f, 8f);
        if (ImGui.Button("从插件合集导入##pmImportOpen", new Vector2(138f, 0f)))
            OpenImportDialog();

        ImGui.EndDisabled();

        // 「当前情景：名称」单独占一行（位于工具条按钮行下方，不再挤在同一行右侧），名称完整显示。
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("当前情景：");
        ImGui.SameLine(0f, 2f);
        ImGui.TextColored(active == null ? Gray : Teal, active?.Name ?? "无");
    }

    /// <summary>新建情景模式表单（显示在工具条下方、列表之外）。</summary>
    private void DrawCreateGroupForm()
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Accent, "新建情景模式");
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
                var created = GroupPlanner.CreateGroup(_config, _newGroupName, GroupType.Exclusive);
                _config.Save();
                _selectedExclusiveId = created.Id;
                _creatingExclusive = false;
                _newGroupName = string.Empty;
                _newGroupError = null;
                ResetRenameState();
            }
        }

        ImGui.SameLine(0f, 6f);
        if (ImGui.Button("取消##pmCancelCreate", new Vector2(64f, 0f)))
        {
            _creatingExclusive = false;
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

    private void DrawGroupList(List<PluginGroup> groups, string? selectedId)
    {
        var active = GroupPlanner.GetActiveExclusive(_config);
        var busy = _controller.IsBusy;

        ImGui.TextColored(Accent, "情景列表");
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
            ImGui.TextDisabled("还没有情景模式。");
            return;
        }

        var frameHeight = ImGui.GetFrameHeight();
        var normalName = new Vector4(0.90f, 0.92f, 0.96f, 1f);

        for (var index = 0; index < groups.Count; index++)
        {
            var g = groups[index];
            var isSelected = g.Id == selectedId;
            var isOn = active != null && active.Id == g.Id;

            var p0 = ImGui.GetCursorScreenPos();
            if (ImGui.Selectable($"##pmGroupItem_{g.Id}", isSelected, ImGuiSelectableFlags.AllowItemOverlap, new Vector2(listWidth, GroupRowHeight)))
            {
                _selectedExclusiveId = g.Id;
                ResetRenameState();
            }

            // 情景模式页列表直接整行拖动排序：拖到另一情景行上松手即调整顺序并保存（与首页排序按钮、快捷方式拖动规则一致）。
            if (!busy && ImGui.BeginDragDropSource())
            {
                _dragGroupIndex = index;
                ImGui.SetDragDropPayload(GroupDragPayloadType, new byte[] { 1 }, (ImGuiCond)0);
                ImGui.TextUnformatted("情景模式：" + g.Name);
                ImGui.EndDragDropSource();
            }

            if (!busy && ImGui.BeginDragDropTarget())
            {
                var payload = ImGui.AcceptDragDropPayload(GroupDragPayloadType, (ImGuiDragDropFlags)0);
                if (!payload.IsNull && payload.IsDelivery() && _dragGroupIndex >= 0 && _dragGroupIndex != index
                    && _dragGroupIndex < groups.Count
                    && GroupPlanner.MoveGroupTo(_config, groups[_dragGroupIndex].Id, g.Id))
                {
                    _config.Save();
                    _dragGroupIndex = -1;
                }
                ImGui.EndDragDropTarget();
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

            // 名称：激活的情景高亮，其余为普通亮色；不再写“已激活/未激活”。
            // 宽度按子窗口内容坐标计算（名称从 x=10 起，到数量文字左侧留 10px 间隔为止）；列表宽度已按最长名称自适应，正常不会截断。
            var nameMaxWidth = Math.Max(40f, countRightX - countTextWidth - 10f - 10f);
            var nameText = FitText(g.Name, nameMaxWidth);
            var nameColor = isOn ? Teal : normalName;
            drawList.AddText(new Vector2(p0.X + 10f, textY), ImGui.GetColorU32(nameColor), nameText);

            // 行内操作按钮：靠右对齐（后绘制且 Selectable 允许重叠，点击优先命中按钮）。
            ImGui.SetCursorScreenPos(new Vector2(p0.X + actionX, MathF.Round(centerY - frameHeight * 0.5f)));
            ImGui.BeginDisabled(busy);
            if (isOn)
                PushButtonColors(ButtonOff, ButtonOffHovered, ButtonOffActive);
            else
                PushButtonColors(ButtonOn, ButtonOnHovered, ButtonOnActive);
            var buttonLabel = (isOn ? "关闭" : "启用") + $"##pmRowToggle_{g.Id}";
            var clicked = ImGui.Button(buttonLabel, new Vector2(GroupRowActionWidth, 0f));
            PopButtonColors();
            ImGui.EndDisabled();

            if (clicked)
            {
                if (isOn)
                    ExecuteGroupOp($"关闭情景模式「{g.Name}」", () => GroupPlanner.DeactivateExclusive(_config));
                else
                    ExecuteGroupOp($"切换到情景模式「{g.Name}」", () => GroupPlanner.SwitchExclusive(_config, g.Id));
            }

            ImGui.SetCursorScreenPos(new Vector2(p0.X, p0.Y + GroupRowHeight + 2f));
        }
    }

    private void DrawEmptyDetail()
    {
        ImGui.Spacing();

    }

    private void DrawGroupDetail(PluginGroup g)
    {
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
        var isActive = _config.ActiveExclusiveId == g.Id;
        ImGui.TextColored(isActive ? Green : Gray, isActive
            ? "当前已激活：其成员插件保持开启，常驻开启插件不受影响"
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

        var membersHeight = Math.Max(100f, ImGui.GetContentRegionAvail().Y - 4f);
        var membersId = $"##pmMembers_{g.Id}";
        if (ImGui.BeginChild(membersId, new Vector2(0f, membersHeight), true))
        {
            if (g.Plugins.Count == 0)
            {
                ImGui.TextDisabled("暂无成员。");
            }
            else
            {
                // 成员列表：整行可按住拖动重排（Selectable 整行作为拖放源与拖放目标，AllowItemOverlap 让右侧按钮优先响应点击）；
                // 行内绘制小图标 + 插件名称（过长省略并悬停全名），右侧仅保留「移出」按钮。
                var memberNames = g.Plugins.ToList();
                var frameHeight = ImGui.GetFrameHeight();
                var rowHeight = MathF.Max(26f, frameHeight + 4f);
                const float rowPadX = 6f;
                const float removeWidth = 56f;
                var normalText = new Vector4(0.90f, 0.92f, 0.96f, 1f);
                var drawList = ImGui.GetWindowDrawList();

                for (var index = 0; index < memberNames.Count; index++)
                {
                    var internalName = memberNames[index];
                    var entry = FindEntry(internalName);
                    var displayName = entry?.Name ?? internalName;
                    var p0 = ImGui.GetCursorScreenPos();
                    var rowWidth = MathF.Max(120f, ImGui.GetContentRegionAvail().X);
                    var removeLeftX = p0.X + rowWidth - rowPadX - removeWidth;

                    if ((index & 1) == 1)
                        drawList.AddRectFilled(p0, p0 + new Vector2(rowWidth, rowHeight), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.03f)));

                    ImGui.Selectable($"##pmMemberRow_{g.Id}_{internalName}", false, ImGuiSelectableFlags.AllowItemOverlap, new Vector2(rowWidth, rowHeight));

                    if (!busy && ImGui.BeginDragDropSource())
                    {
                        _dragMemberIndex = index;
                        ImGui.SetDragDropPayload(MemberDragPayloadType, new byte[] { 1 }, (ImGuiCond)0);
                        ImGui.TextUnformatted("情景模式成员：" + displayName);
                        ImGui.EndDragDropSource();
                    }

                    if (!busy && ImGui.BeginDragDropTarget())
                    {
                        var payload = ImGui.AcceptDragDropPayload(MemberDragPayloadType, (ImGuiDragDropFlags)0);
                        if (!payload.IsNull && payload.IsDelivery() && _dragMemberIndex >= 0 && _dragMemberIndex != index
                            && _dragMemberIndex < memberNames.Count)
                        {
                            var sourceName = memberNames[_dragMemberIndex];
                            ExecuteGroupOp($"调整情景模式「{g.Name}」成员顺序", () =>
                            {
                                GroupPlanner.MoveGroupPluginTo(_config, g.Id, sourceName, internalName);
                                return new List<PluginChange>();
                            });
                            _dragMemberIndex = -1;
                        }
                        ImGui.EndDragDropTarget();
                    }

                    var iconMin = p0 + new Vector2(rowPadX, MathF.Round((rowHeight - MemberIconSize) * 0.5f));
                    DrawSmallPluginIconAt(iconMin, entry, internalName, MemberIconSize);

                    var nameLeftX = iconMin.X + MemberIconSize + 6f;
                    var nameMaxWidth = MathF.Max(40f, removeLeftX - 6f - nameLeftX);
                    var nameText = FitText(displayName, nameMaxWidth);
                    var textY = p0.Y + MathF.Round((rowHeight - ImGui.GetTextLineHeight()) * 0.5f);
                    drawList.AddText(new Vector2(nameLeftX, textY), ImGui.GetColorU32(entry != null ? normalText : Gray), nameText);

                    ImGui.SetCursorScreenPos(new Vector2(removeLeftX, MathF.Round(p0.Y + (rowHeight - frameHeight) * 0.5f)));
                    ImGui.BeginDisabled(busy);
                    if (ImGui.Button($"移出##pmRemove_{g.Id}_{internalName}", new Vector2(removeWidth, 0f)))
                        ExecuteGroupOp($"从情景模式「{g.Name}」移出「{displayName}」", () => GroupPlanner.RemoveFromGroup(_config, g.Id, internalName));
                    ImGui.EndDisabled();

                    // 成员行不再弹任何悬停提示（包括名称截断时的全名提示）。
                    ImGui.SetCursorScreenPos(new Vector2(p0.X, p0.Y + rowHeight + 2f));
                }
            }
        }
        ImGui.EndChild();
    }

    /// <summary>
    /// 列表用的小图标：优先取插件图标（原生图标缓存/默认图标），取不到时画圆角占位块 + 名称首字；未安装（entry 为 null）时压暗。
    /// 仅在指定屏幕坐标绘制（不生成布局项，供整行拖动列表等自绘行使用）。
    /// </summary>
    private void DrawSmallPluginIconAt(Vector2 min, PluginEntry? entry, string fallbackName, float size)
    {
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
            const string initial = "?";
            var textSize = ImGui.CalcTextSize(initial);
            drawList.AddText(min + new Vector2(MathF.Round((size - textSize.X) * 0.5f), MathF.Round((size - textSize.Y) * 0.5f)),
                ImGui.GetColorU32(new Vector4(0.85f, 0.90f, 1f, entry == null ? 0.6f : 0.95f)), initial);
        }
    }

    // ==================== 从原生合集导入 ====================

    private void OpenImportDialog()
    {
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

        ImGui.TextColored(Accent, "从卫月原生「合集」导入为情景模式");
        ImGui.PushStyleColor(ImGuiCol.Text, Gray);
        ImGui.PopStyleColor();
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
            ImGui.TextWrapped("无法读取原生合集。请确认当前 Dalamud 版本，或改用「情景模式」页手动新建并添加成员。");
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

        var (created, outcomes) = GroupPlanner.ImportFromCollections(_config, chosen, installed);
        foreach (var outcome in outcomes)
            _controller.AppendLog("导入：" + outcome.Message);

        if (created.Count > 0)
        {
            _config.Save();
            _selectedExclusiveId = created[0].Id;
            ResetRenameState();

            var skipped = outcomes.Count - created.Count;
            var summary = $"导入完成：新建 {created.Count} 个情景模式" + (skipped > 0 ? $"，跳过 {skipped} 个" : string.Empty);
            ShowNotice(summary);
        }
        else
        {
            ShowNotice("导入未完成：所选合集没有可导入的已安装插件");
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
    private void ShowNotice(string message)
    {
        _alertMessage = message;
        _openAlertPopup = true;
    }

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
    /// 常驻标题后的“刷新常驻开启”图标按钮：自绘环形刷新箭头，点击先重新扫描插件状态，
    /// 再把被卫月原生关闭的常驻插件重新开启；悬停高亮并提示。
    /// </summary>
    private static bool DrawPersistentRefreshIconButton()
    {
        const float size = 20f;
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(size, size);
        var clicked = ImGui.InvisibleButton("##pmPersistentRefresh", new Vector2(size, size));
        var hovered = ImGui.IsItemHovered();
        if (hovered)
            ImGui.SetTooltip("刷新常驻开启（重新开启被卫月原生关闭的插件）");

        var drawList = ImGui.GetWindowDrawList();
        if (hovered)
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.10f)), 4f);

        var color = ImGui.GetColorU32(hovered
            ? new Vector4(0.98f, 0.86f, 0.58f, 1f)
            : new Vector4(0.72f, 0.64f, 0.46f, 1f));

        // 环形箭头：从右上方顺时针绕一圈，在左上方以箭头收尾。
        var center = min + new Vector2(size * 0.5f, size * 0.5f);
        const float radius = 4.9f;
        const float startAngle = -MathF.PI * 0.35f;
        const float sweep = 5.0f;
        const int segments = 12;
        var prev = center + new Vector2(MathF.Cos(startAngle), MathF.Sin(startAngle)) * radius;
        for (var i = 1; i <= segments; i++)
        {
            var angle = startAngle + sweep * i / segments;
            var cur = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
            drawList.AddLine(prev, cur, color, 1.6f);
            prev = cur;
        }

        var endAngle = startAngle + sweep;
        var dir = new Vector2(MathF.Cos(endAngle), MathF.Sin(endAngle));
        var tangent = new Vector2(-dir.Y, dir.X);
        var tip = center + dir * radius;
        drawList.AddLine(tip, tip - tangent * 3.2f + dir * 2.2f, color, 1.7f);
        drawList.AddLine(tip, tip - tangent * 3.2f - dir * 2.2f, color, 1.7f);

        return clicked;
    }

    /// <summary>
    /// 情景模式标题后的“管理情景模式”齿轮按钮（浅蓝色主题）：点击进入/退出拖动排序模式。
    /// </summary>
    private bool DrawScenarioManageIconButton(bool active) => DrawManageGearButton(
        active,
        "##pmScenarioManage",
        new Vector4(0.55f, 0.75f, 1.00f, 1f),
        new Vector4(0.70f, 0.85f, 1.00f, 1f),
        new Vector4(0.70f, 0.85f, 1.00f, 1f),
        new Vector4(0.55f, 0.75f, 1.00f, 0.22f),
        new Vector4(0.55f, 0.75f, 1.00f, 0.70f),
        "调整情景模式顺序",
        "结束调整情景模式顺序");

    /// <summary>
    /// 常驻标题后的“管理常驻”齿轮按钮（金色主题）：点击进入/退出常驻管理模式
    /// （开启后条目右侧出现红色叉号，可把插件移出常驻）。
    /// </summary>
    private bool DrawPersistentManageIconButton(bool active) => DrawManageGearButton(
        active,
        "##pmPersistentManage",
        new Vector4(0.72f, 0.64f, 0.46f, 1f),
        new Vector4(0.98f, 0.86f, 0.58f, 1f),
        new Vector4(1f, 0.88f, 0.60f, 1f),
        new Vector4(0.95f, 0.80f, 0.45f, 0.22f),
        new Vector4(0.95f, 0.80f, 0.45f, 0.70f),
        "管理常驻（移出插件）",
        "结束管理常驻");

    /// <summary>
    /// 快捷方式标题后的“管理快捷方式”齿轮按钮（粉色主题）：点击进入/退出管理模式
    /// （拖动调整顺序、条目右侧红叉移出）。
    /// </summary>
    private bool DrawFavoriteManageGearButton(bool active) => DrawManageGearButton(
        active,
        "##pmFavManage",
        new Vector4(0.72f, 0.60f, 0.66f, 1f),
        new Vector4(0.98f, 0.82f, 0.88f, 1f),
        new Vector4(1f, 0.80f, 0.86f, 1f),
        new Vector4(0.98f, 0.66f, 0.74f, 0.22f),
        new Vector4(0.98f, 0.66f, 0.74f, 0.70f),
        "管理快捷方式（调整顺序 / 移出）",
        "结束管理快捷方式（调整顺序 / 移出）");

    /// <summary>
    /// 首页各分组共用的“管理”小齿轮按钮：统一使用 docs\manage-gear.png 渲染的对称 8 齿齿轮贴图，
    /// 贴图缺失时回退为自绘 8 齿齿轮；按分组主题色着色，激活时带主题色高亮底板。
    /// </summary>
    private bool DrawManageGearButton(
        bool active,
        string id,
        Vector4 normalColor,
        Vector4 hoverColor,
        Vector4 activeColor,
        Vector4 activeFillColor,
        Vector4 activeBorderColor,
        string inactiveTooltip,
        string activeTooltip)
    {
        const float size = 20f;
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(size, size);
        var clicked = ImGui.InvisibleButton(id, new Vector2(size, size));
        var hovered = ImGui.IsItemHovered();
        if (hovered && !string.IsNullOrEmpty(active ? activeTooltip : inactiveTooltip))
            ImGui.SetTooltip(active ? activeTooltip : inactiveTooltip);

        var drawList = ImGui.GetWindowDrawList();
        if (active)
        {
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(activeFillColor), 4f);
            drawList.AddRect(min, max, ImGui.GetColorU32(activeBorderColor), 4f);
        }
        else if (hovered)
        {
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.10f)), 4f);
        }

        var color = ImGui.GetColorU32(active ? activeColor : hovered ? hoverColor : normalColor);

        // 优先使用 64×64 透明底矢量齿轮贴图，按 20×20 绘制；8 齿完全对称、带抗锯齿。
        if (_manageGearTexture != null && _manageGearTexture.TryGetWrap(out var wrap, out _))
        {
            var inset = new Vector2(1f, 1f);
            drawList.AddImage(wrap.Handle, min + inset, max - inset, Vector2.Zero, Vector2.One, color);
            return clicked;
        }

        // 贴图缺失时的回退：8 齿四向对称简化齿轮。
        var center = min + new Vector2(size * 0.5f, size * 0.5f);
        drawList.AddCircle(center, 5.3f, color, 32, 2.5f);
        const int teeth = 8;
        for (var i = 0; i < teeth; i++)
        {
            var angle = MathF.PI * 2f * i / teeth;
            var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            drawList.AddLine(center + dir * 5.4f, center + dir * 8.3f, color, 2.5f);
        }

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

    /// <summary>
    /// 首页情景模式按钮的统一宽度：按「5 个按钮 + 4 个间距 = 内容区宽度」反算（默认字体 (736-32)/5 = 140.8px），
    /// 5 个按钮恰好铺满一行并与常驻开启 4 列、快捷方式 3 列的左右边缘对齐；宽度随字体缩放同步变化。
    /// </summary>
    private static float ScenarioButtonWidth() =>
        (GridContentWidth() - QuickButtonSpacing * (ScenarioColumns - 1)) / ScenarioColumns;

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
