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
/// 按住左键拖动移动位置，位置写入配置；右键弹出「打开插件管理器 / 隐藏悬浮图标 / 恢复默认位置」。
/// </summary>
internal sealed class DesktopIconWindow : Window
{
    /// <summary>图标在 100% UI 缩放下的显示边长（像素）。</summary>
    private const float BaseIconSize = 56f;

    /// <summary>按下后位移超过该距离（像素，未缩放）即视为拖动，不再当作点击。</summary>
    private const float ClickSlopPx = 4f;

    /// <summary>未拖动过时的默认落点：屏幕右上角留出的边距（像素，未缩放）。</summary>
    private const float DefaultMarginRight = 120f;
    private const float DefaultMarginTop = 140f;

    private const string ContextMenuId = "##PM_DESKTOP_ICON_MENU";

    private readonly Configuration _config;
    private readonly ISharedImmediateTexture? _iconTexture;
    private readonly Action _openMain;

    private bool _dragging;
    private bool _dragMoved;
    private Vector2 _dragStartMouse;
    private Vector2 _dragStartWindowPos;
    private Vector2? _appliedSizePx;

    public DesktopIconWindow(Configuration config, ISharedImmediateTexture? iconTexture, Action openMain)
        : base("###MuAiPluginManagerDesktopIcon")
    {
        _config = config;
        _iconTexture = iconTexture;
        _openMain = openMain;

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

    public override void OnOpen()
    {
        _dragging = false;
        _dragMoved = false;
        ApplyMetrics();
        ApplyStoredPosition();
    }

    public override void Draw()
    {
        ApplyMetrics();

        var scale = WindowScale;
        var contentSize = ImGui.GetContentRegionAvail();
        var iconSize = MathF.Max(8f, MathF.Min(contentSize.X, contentSize.Y));

        // 图标按钮铺满内容区：内容区尺寸 = 图标尺寸 + 两侧窗口内边距（窗口尺寸在 ApplyMetrics 中据此计算）。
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

            if (_dragMoved)
                ImGui.SetWindowPos(_dragStartWindowPos + delta);
        }

        if (!ImGui.IsItemDeactivated() || !_dragging)
            return;

        _dragging = false;
        if (_dragMoved)
        {
            _dragMoved = false;
            SavePosition(ImGui.GetWindowPos(), scale);
            return;
        }

        _openMain();
    }

    private void DrawContextMenu()
    {
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            ImGui.OpenPopup(ContextMenuId);

        if (!ImGui.BeginPopup(ContextMenuId))
            return;

        if (ImGui.MenuItem("打开插件管理器"))
            _openMain();

        if (ImGui.MenuItem("隐藏悬浮图标"))
        {
            _config.ShowDesktopIcon = false;
            _config.Save();
            IsOpen = false;
        }

        ImGui.Separator();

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

    /// <summary>窗口尺寸 = 图标尺寸 + 两侧窗口内边距，保证内容区正好等于图标区域（UI 缩放变化时同步重算）。</summary>
    private void ApplyMetrics()
    {
        var scale = WindowScale;
        var padding = ImGui.GetStyle().WindowPadding;
        var desiredPx = new Vector2(
            BaseIconSize * scale + padding.X * 2f,
            BaseIconSize * scale + padding.Y * 2f);

        if (Size != null && _appliedSizePx.HasValue &&
            MathF.Abs(_appliedSizePx.Value.X - desiredPx.X) < 0.5f &&
            MathF.Abs(_appliedSizePx.Value.Y - desiredPx.Y) < 0.5f)
        {
            return;
        }

        _appliedSizePx = desiredPx;
        Size = desiredPx / scale;
        SizeCondition = ImGuiCond.Always;
    }

    /// <summary>应用配置里记住的位置（没有记录时落到屏幕右上角），只在该窗口出现的那一帧生效，避免覆盖拖动结果。</summary>
    private void ApplyStoredPosition()
    {
        var scale = WindowScale;
        Position = ClampToScreen(ResolvePositionPx(scale), scale) / scale;
        PositionCondition = ImGuiCond.Appearing;
    }

    private Vector2 ResolvePositionPx(float scale)
    {
        if (_config.DesktopIconX >= 0f && _config.DesktopIconY >= 0f)
            return new Vector2(_config.DesktopIconX, _config.DesktopIconY);

        var display = ImGui.GetIO().DisplaySize;
        return new Vector2(
            display.X - (DefaultMarginRight + BaseIconSize) * scale,
            DefaultMarginTop * scale);
    }

    /// <summary>把图标位置限制在屏幕可见范围内（分辨率变化后不会跑到屏幕外）。</summary>
    private Vector2 ClampToScreen(Vector2 positionPx, float scale)
    {
        var display = ImGui.GetIO().DisplaySize;
        var sizePx = new Vector2(BaseIconSize * scale + 8f);
        return new Vector2(
            Math.Clamp(positionPx.X, 0f, MathF.Max(0f, display.X - sizePx.X)),
            Math.Clamp(positionPx.Y, 0f, MathF.Max(0f, display.Y - sizePx.Y)));
    }

    private void SavePosition(Vector2 windowPos, float scale)
    {
        var positionPx = ClampToScreen(windowPos * scale, scale);
        if (MathF.Abs(positionPx.X - _config.DesktopIconX) < 0.5f &&
            MathF.Abs(positionPx.Y - _config.DesktopIconY) < 0.5f)
        {
            return;
        }

        _config.DesktopIconX = positionPx.X;
        _config.DesktopIconY = positionPx.Y;
        _config.Save();
    }

    private void ResetPosition()
    {
        _config.DesktopIconX = -1f;
        _config.DesktopIconY = -1f;
        _config.Save();

        var scale = WindowScale;
        Position = ClampToScreen(ResolvePositionPx(scale), scale) / scale;
        PositionCondition = ImGuiCond.Always;
    }
}
