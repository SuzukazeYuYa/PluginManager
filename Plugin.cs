using System;
using Dalamud.Game.Command;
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

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commands;
    private readonly WindowSystem _windows = new("PluginManager");
    private readonly MainWindow _window;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commands,
        IPluginLog log,
        IChatGui chat)
    {
        _pluginInterface = pluginInterface;
        _commands = commands;

        var config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        config.Initialize(pluginInterface);
        config.Normalize();

        var controller = new PluginManagerController(pluginInterface, config, log, chat);
        controller.Refresh();

        _window = new MainWindow(config, controller, () => _commands.ProcessCommand("/xlplugins"));
        _windows.AddWindow(_window);

        _pluginInterface.UiBuilder.Draw += _windows.Draw;
        _pluginInterface.UiBuilder.OpenMainUi += OpenWindow;
        _pluginInterface.UiBuilder.OpenConfigUi += OpenWindow;

        _commands.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "打开插件管理器窗口（/pmgr）",
        });

        log.Information("[PluginManager] loaded");
    }

    public string Name => "插件管理器";

    public void Dispose()
    {
        _pluginInterface.UiBuilder.Draw -= _windows.Draw;
        _pluginInterface.UiBuilder.OpenMainUi -= OpenWindow;
        _pluginInterface.UiBuilder.OpenConfigUi -= OpenWindow;
        _commands.RemoveHandler(CommandName);
        _windows.RemoveAllWindows();
    }

    private void OnCommand(string command, string arguments) => _window.IsOpen = !_window.IsOpen;

    private void OpenWindow() => _window.IsOpen = true;
}
