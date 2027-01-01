using System;
using System.IO;
using Dalamud.Game.Command;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using PluginManager.Core;
using PluginManager.Runtime;
using PluginManager.UI;

namespace PluginManager;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/pmgr";
    private const string IconSubCommand = "icon";
    private const string DesktopIconRelativePath = @"images\desktop-icon.png";
    private const string ManageGearRelativePath = @"images\manage-gear.png";

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commands;
    private readonly Configuration _config;
    private readonly WindowSystem _windows = new("PluginManager");
    private readonly MainWindow _window;
    private readonly DesktopIconWindow _desktopIcon;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commands,
        ITextureProvider textures,
        IPluginLog log)
    {
        _pluginInterface = pluginInterface;
        _commands = commands;

        _config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        _config.Initialize(pluginInterface);
        _config.Normalize();
        MigrateLegacyDesktopIconPosition();

        var controller = new PluginManagerController(pluginInterface, _config, log);
        controller.Refresh();

        _window = new MainWindow(
            _config,
            controller,
            () => _commands.ProcessCommand("/xlplugins"),
            LoadTexture(pluginInterface, textures, log, ManageGearRelativePath, "快捷方式管理图标"));
        _windows.AddWindow(_window);

        _desktopIcon = new DesktopIconWindow(
            _config,
            LoadTexture(pluginInterface, textures, log, DesktopIconRelativePath, "桌面悬浮图标"),
            OpenWindow,
            () => _commands.ProcessCommand("/xlplugins"));
        _windows.AddWindow(_desktopIcon);

        _pluginInterface.UiBuilder.Draw += OnDraw;
        _pluginInterface.UiBuilder.OpenMainUi += OpenWindow;
        _pluginInterface.UiBuilder.OpenConfigUi += OpenWindow;

        _commands.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "打开/关闭插件管理器窗口（/pmgr）；/pmgr icon 显示或隐藏桌面悬浮图标",
        });

        // 插件加载后先以桌面悬浮图标形态出现，主界面保持关闭。
        _desktopIcon.IsOpen = _config.ShowDesktopIcon;

        log.Information("[PluginManager] loaded");
    }

    public string Name => "插件管理器";

    public void Dispose()
    {
        _pluginInterface.UiBuilder.Draw -= OnDraw;
        _pluginInterface.UiBuilder.OpenMainUi -= OpenWindow;
        _pluginInterface.UiBuilder.OpenConfigUi -= OpenWindow;
        _commands.RemoveHandler(CommandName);
        _windows.RemoveAllWindows();
    }

    /// <summary>
    /// 1.1.0.6 的悬浮图标位置按错误单位换算，可能把默认落点写成 (0,0) 导致图标停在屏幕左上角；
    /// 配置版本低于 3 时把这一组旧的 (0,0) 视为未设置，重新落回默认的屏幕右上角。
    /// </summary>
    private void MigrateLegacyDesktopIconPosition()
    {
        if (_config.Version >= 3)
            return;

        _config.Version = 3;
        if (_config.DesktopIconX == 0f && _config.DesktopIconY == 0f)
        {
            _config.DesktopIconX = -1f;
            _config.DesktopIconY = -1f;
        }

        _config.Save();
    }

    /// <summary>每帧先同步悬浮图标显隐，再统一绘制窗口：主界面打开时收起图标，主界面关闭后自动回到图标。</summary>
    private void OnDraw()
    {
        SyncDesktopIcon();
        _windows.Draw();
    }

    private void SyncDesktopIcon()
    {
        var shouldShow = _config.ShowDesktopIcon && !_window.IsOpen;
        if (_desktopIcon.IsOpen != shouldShow)
            _desktopIcon.IsOpen = shouldShow;
    }

    /// <summary>读取插件目录下的透明底图标文件，文件缺失或加载失败时返回 null。</summary>
    private static ISharedImmediateTexture? LoadTexture(
        IDalamudPluginInterface pluginInterface,
        ITextureProvider textures,
        IPluginLog log,
        string relativePath,
        string displayName)
    {
        var directory = pluginInterface.AssemblyLocation.DirectoryName;
        if (string.IsNullOrEmpty(directory))
            return null;

        var iconPath = Path.Combine(directory, relativePath);
        if (!File.Exists(iconPath))
        {
            log.Warning("[PluginManager] 未找到{DisplayName}：{Path}", displayName, iconPath);
            return null;
        }

        try
        {
            return textures.GetFromFileAbsolute(iconPath);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[PluginManager] {DisplayName}加载失败：{Path}", displayName, iconPath);
            return null;
        }
    }

    private void OnCommand(string command, string arguments)
    {
        if (arguments.Trim().Equals(IconSubCommand, StringComparison.OrdinalIgnoreCase))
        {
            _config.ShowDesktopIcon = !_config.ShowDesktopIcon;
            _config.Save();
            return;
        }

        _window.IsOpen = !_window.IsOpen;
    }

    private void OpenWindow()
    {
        _window.IsOpen = true;
        _desktopIcon.IsOpen = false;
    }
}
