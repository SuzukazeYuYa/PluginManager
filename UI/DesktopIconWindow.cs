using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using PluginManager.Core;

namespace PluginManager.UI;

/// <summary>
/// 桌面悬浮图标（悬浮窗）：无标题栏、无背景的透明小窗口，只绘制一枚齿轮图标（images\desktop-icon.png，周围透明）。
/// 交互：左键单击打开主界面（随后自动隐藏，主界面关闭后由 <see cref="Plugin"/> 每帧重新显示本窗口）；
/// 按住左键拖动移动位置，位置写入配置（右键菜单勾选「锁定位置」后禁止拖动）；右键弹出菜单「打开插件管理器 / 卫月插件安装器（浅红色） / 图标大小滑块 / 重置大小 / 锁定位置 / 恢复默认位置」；显示/隐藏入口在主界面底部「快捷入口」复选框与本窗口 IsOpen 状态控制。
/// </summary>
internal sealed class DesktopIconWindow : Window
{
    /// <summary>图标在 100% UI 缩放下的默认显示边长（像素）。</summary>
    private const float DefaultIconSizePx = 56f;

    /// <summary>右键滑块可调的图标边长范围（100% UI 缩放下的像素）。</summary>
    private const float MinIconSizePx = 28f;
    private const float MaxIconSizePx = 112f;

    /// <summary>右键菜单里大小滑块的宽度（ImGui 像素）。</summary>
    private const float SizeSliderWidthPx = 160f;

    /// <summary>按下后位移超过该距离（像素，未缩放）即视为拖动，不再当作点击。</summary>
    private const float ClickSlopPx = 4f;

    /// <summary>未拖动过时的默认落点：屏幕右上角留出的边距（像素，未缩放）。</summary>
    private const float DefaultMarginRight = 120f;
    private const float DefaultMarginTop = 140f;

    private const string ContextMenuId = "##PM_DESKTOP_ICON_MENU";

    /// <summary>右键菜单中「卫月插件安装器」一项使用的浅红色文字。</summary>
    private static readonly Vector4 InstallerMenuItemColor = new(1.00f, 0.64f, 0.62f, 1f);

    private readonly Configuration _config;
    private readonly ISharedImmediateTexture? _iconTexture;
    private readonly Action _openMain;
    private readonly Action _openPluginInstaller;

    private bool _dragging;
    private bool _dragMoved;
    private Vector2 _dragStartMouse;
    private Vector2 _dragStartWindowPos;

    /// <summary>当前窗口的完整像素尺寸（图标 + 两侧内边距）；未初始化时为 null。</summary>
    private Vector2? _appliedSizePx;
    private bool _savePending;

    /// <summary>OnOpen 时拿不到有效屏幕尺寸，改为在进入 Draw 后（屏幕尺寸必然有效）再落位。</summary>
    private bool _pendingPositionOnDraw;

    public DesktopIconWindow(Configuration config, ISharedImmediateTexture? iconTexture, Action openMain, Action openPluginInstaller)
        : base("###MuAiPluginManagerDesktopIcon")
    {
        _config = config;
        _iconTexture = iconTexture;
        _openMain = openMain;
        _openPluginInstaller = openPluginInstaller;

        RespectCloseHotkey = false;
        DisableWindowSounds = true;
        ShowCloseButton = false;
        AllowPinning = false;

        // 透明、无边框、不可缩放、不参与窗口布局记忆：整窗只剩一枚图标，其余区域完全透明。
        Flags = ImGuiWindowFlags.NoTitleBar
                | ImGuiWindowFlags.NoResize
                | ImGuiWindowFlags.NoScrollbar
                | ImGuiWindowFlags.NoScrollWithMouse
                | ImGuiWindowFlags.NoCollapse
                | ImGuiWindowFlags.NoMove
                | ImGuiWindowFlags.NoBackground
                | ImGuiWindowFlags.NoSavedSettings
                | ImGuiWindowFlags.NoNavFocus;
    }

    private static float WindowScale => MathF.Max(0.01f, ImGuiHelpers.GlobalScale);

    /// <summary>当前生效的图标边长（100% UI 缩放下的像素），兼容旧配置的 0 值并夹在可调范围内。</summary>
    private float IconSizePx
    {
        get
        {
            var configured = _config.DesktopIconSize > 0f ? _config.DesktopIconSize : DefaultIconSizePx;
            return Math.Clamp(configured, MinIconSizePx, MaxIconSizePx);
        }
    }

    private Vector2 CurrentWindowSizePx => _appliedSizePx ?? ComputeWindowSizePx(WindowScale);

    public override void OnOpen()
    {
        _dragging = false;
        _dragMoved = false;
        UpdateWindowSize();

        // Position 的语义是 ImGui 像素坐标（Dalamud 传给 ImGui.SetNextWindowPos 时不再乘 GlobalScale）；
        // 如果 OnOpen 阶段屏幕尺寸还不可用，则在进入 Draw 后的第一帧再定位。
        _pendingPositionOnDraw = !TryApplyStoredPosition();
    }

    public override void OnClose()
    {
        FlushPendingSave();
    }

    public override void Draw()
    {
        var scale = WindowScale;

        if (_pendingPositionOnDraw)
        {
            _pendingPositionOnDraw = false;
            MoveToStoredPosition(scale);
        }

        if (UpdateWindowSize())
        {
            // 图标尺寸变化后，若窗口顶到了屏幕边缘，把位置收回可见范围（左上角为锚点，向右下扩展），随大小一起保存。
            var windowPos = ImGui.GetWindowPos();
            var clamped = ClampToScreen(windowPos);
            if (MathF.Abs(clamped.X - windowPos.X) > 0.01f || MathF.Abs(clamped.Y - windowPos.Y) > 0.01f)
            {
                ImGui.SetWindowPos(clamped);
                Position = clamped;
                PositionCondition = ImGuiCond.Appearing;
                _config.DesktopIconX = clamped.X;
                _config.DesktopIconY = clamped.Y;
                _savePending = true;
            }
        }

        var contentSize = ImGui.GetContentRegionAvail();
        var iconSize = MathF.Max(8f, MathF.Min(contentSize.X, contentSize.Y));

        // 图标按钮铺满内容区：内容区尺寸 = 图标尺寸 + 两侧窗口内边距（窗口尺寸在 UpdateWindowSize 中据此计算）。
        var iconMin = ImGui.GetCursorScreenPos();
        var iconMax = iconMin + new Vector2(iconSize);
        ImGui.InvisibleButton("##PM_DESKTOP_ICON", new Vector2(iconSize));

        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();

        DrawIcon(iconMin, iconMax, hovered, active);
        HandleInput(scale);
        DrawContextMenu();
    }

    /// <summary>画图标本体：纹理未就绪时画一个占位圆点，避免首帧出现「看不见也点不到」的空窗。</summary>
    private void DrawIcon(Vector2 iconMin, Vector2 iconMax, bool hovered, bool active)
    {
        var drawList = ImGui.GetWindowDrawList();
        var wrap = GetIconWrap();
        if (wrap == null)
        {
            var color = active
                ? new Vector4(1.00f, 0.92f, 0.60f, 1f)
                : new Vector4(0.95f, 0.80f, 0.45f, 0.9f);
            drawList.AddCircleFilled(
                (iconMin + iconMax) * 0.5f,
                (iconMax.X - iconMin.X) * 0.40f,
                ImGui.ColorConvertFloat4ToU32(color),
                32);
            return;
        }

        // 悬停/按下时整体提亮：比缩放更稳（不会超出窗口裁剪区）。
        var tint = hovered || active ? new Vector4(1.12f, 1.12f, 1.12f, 1f) : Vector4.One;
        drawList.AddImage(wrap.Handle, iconMin, iconMax, Vector2.Zero, Vector2.One, ImGui.ColorConvertFloat4ToU32(tint));
    }

    /// <summary>左键点击打开主界面；按住拖动移动窗口并在松开时保存位置。</summary>
    private void HandleInput(float scale)
    {
        var io = ImGui.GetIO();

        if (ImGui.IsItemActivated())
        {
            _dragging = true;
            _dragMoved = false;
            _dragStartMouse = io.MousePos;
            _dragStartWindowPos = ImGui.GetWindowPos();
        }
        else if (_dragging && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 0f))
        {
            var delta = io.MousePos - _dragStartMouse;
            if (!_dragMoved && delta.LengthSquared() > ClickSlopPx * ClickSlopPx * scale * scale)
                _dragMoved = true;

            // 锁定位置后仍然记录“发生过拖动”，这样松手时不会误触发打开主界面，但窗口不再跟随鼠标移动。
            if (_dragMoved && !_config.DesktopIconLocked)
                ImGui.SetWindowPos(_dragStartWindowPos + delta);
        }

        if (!ImGui.IsItemDeactivated() || !_dragging)
            return;

        _dragging = false;
        if (_dragMoved)
        {
            _dragMoved = false;
            if (!_config.DesktopIconLocked)
                SavePosition(ImGui.GetWindowPos());
            return;
        }

        _openMain();
    }

    private void DrawContextMenu()
    {
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            ImGui.OpenPopup(ContextMenuId);

        if (!ImGui.BeginPopup(ContextMenuId))
        {
            FlushPendingSave();
            return;
        }

        if (ImGui.MenuItem("打开插件管理器"))
            _openMain();

        ImGui.PushStyleColor(ImGuiCol.Text, InstallerMenuItemColor);
        var openInstaller = ImGui.MenuItem("卫月插件安装器");
        ImGui.PopStyleColor();
        if (openInstaller)
            _openPluginInstaller();

        ImGui.Separator();

        // 图标大小：滑块拖动时实时生效，松手（或菜单关闭）时才落盘，避免拖动过程中每帧写配置文件。
        ImGui.TextUnformatted("图标大小");
        var size = MathF.Round(IconSizePx);
        ImGui.SetNextItemWidth(SizeSliderWidthPx * WindowScale);
        if (ImGui.SliderFloat("##PM_DESKTOP_ICON_SIZE", ref size, MinIconSizePx, MaxIconSizePx, "%.0f px"))
        {
            _config.DesktopIconSize = size;
            _savePending = true;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
            FlushPendingSave();

        if (ImGui.MenuItem("重置为默认大小"))
        {
            _config.DesktopIconSize = DefaultIconSizePx;
            _config.Save();
            _savePending = false;
        }

        ImGui.Separator();

        var locked = _config.DesktopIconLocked;
        if (ImGui.MenuItem("锁定位置", ref locked))
        {
            _config.DesktopIconLocked = locked;
            _config.Save();
            _savePending = false;
        }

        if (ImGui.MenuItem("恢复默认位置"))
            ResetPosition();

        ImGui.EndPopup();
    }

    private IDalamudTextureWrap? GetIconWrap()
    {
        if (_iconTexture == null)
            return null;

        return _iconTexture.TryGetWrap(out var wrap, out _) ? wrap : null;
    }

    private Vector2 ComputeWindowSizePx(float scale)
    {
        var padding = ImGui.GetStyle().WindowPadding;
        var iconSize = IconSizePx;
        return new Vector2(
            iconSize * scale + padding.X * 2f,
            iconSize * scale + padding.Y * 2f);
    }

    /// <summary>窗口尺寸 = 图标尺寸 + 两侧窗口内边距，保证内容区正好等于图标区域（UI 缩放或图标大小变化时同步重算）。</summary>
    private bool UpdateWindowSize()
    {
        var scale = WindowScale;
        var desiredPx = ComputeWindowSizePx(scale);

        if (Size != null && _appliedSizePx.HasValue &&
            MathF.Abs(_appliedSizePx.Value.X - desiredPx.X) < 0.5f &&
            MathF.Abs(_appliedSizePx.Value.Y - desiredPx.Y) < 0.5f)
        {
            return false;
        }

        _appliedSizePx = desiredPx;
        Size = desiredPx / scale;
        SizeCondition = ImGuiCond.Always;
        return true;
    }

    /// <summary>尝试在 OnOpen 阶段直接给出窗口位置；屏幕尺寸还不可用时返回 false，留待 Draw 里补做。</summary>
    private bool TryApplyStoredPosition()
    {
        var display = GetDisplaySizePx();
        if (display.X < 16f || display.Y < 16f)
            return false;

        Position = ClampToScreen(ResolvePositionPx(WindowScale));
        PositionCondition = ImGuiCond.Appearing;
        return true;
    }

    private void MoveToStoredPosition(float scale)
    {
        var target = ClampToScreen(ResolvePositionPx(scale));
        ImGui.SetWindowPos(target);
        Position = target;
        PositionCondition = ImGuiCond.Appearing;
    }

    private Vector2 ResolvePositionPx(float scale)
    {
        if (_config.DesktopIconX >= 0f && _config.DesktopIconY >= 0f)
            return new Vector2(_config.DesktopIconX, _config.DesktopIconY);

        var display = GetDisplaySizePx();
        return new Vector2(
            display.X - (DefaultMarginRight + IconSizePx) * scale,
            DefaultMarginTop * scale);
    }

    /// <summary>ImGui 可用的屏幕像素尺寸；极少数阶段 DisplaySize 尚未就绪时退回主视口尺寸。</summary>
    private static Vector2 GetDisplaySizePx()
    {
        var display = ImGui.GetIO().DisplaySize;
        if (display.X >= 16f && display.Y >= 16f)
            return display;

        return ImGui.GetMainViewport().Size;
    }

    /// <summary>把图标位置限制在屏幕可见范围内（分辨率变化或图标调大后不会跑到屏幕外）。</summary>
    private Vector2 ClampToScreen(Vector2 positionPx)
    {
        var display = GetDisplaySizePx();
        var sizePx = CurrentWindowSizePx;
        return new Vector2(
            Math.Clamp(positionPx.X, 0f, MathF.Max(0f, display.X - sizePx.X)),
            Math.Clamp(positionPx.Y, 0f, MathF.Max(0f, display.Y - sizePx.Y)));
    }

    private void SavePosition(Vector2 windowPos)
    {
        var positionPx = ClampToScreen(windowPos);
        Position = positionPx;
        PositionCondition = ImGuiCond.Appearing;

        if (MathF.Abs(positionPx.X - _config.DesktopIconX) < 0.5f &&
            MathF.Abs(positionPx.Y - _config.DesktopIconY) < 0.5f)
        {
            return;
        }

        _config.DesktopIconX = positionPx.X;
        _config.DesktopIconY = positionPx.Y;
        _config.Save();
        _savePending = false;
    }

    private void ResetPosition()
    {
        _config.DesktopIconX = -1f;
        _config.DesktopIconY = -1f;
        _config.Save();
        _savePending = false;

        var target = ClampToScreen(ResolvePositionPx(WindowScale));
        ImGui.SetWindowPos(target);
        Position = target;
        PositionCondition = ImGuiCond.Appearing;
    }

    private void FlushPendingSave()
    {
        if (!_savePending)
            return;

        _savePending = false;
        _config.Save();
    }
}
