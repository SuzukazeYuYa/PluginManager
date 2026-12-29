using System;
using Dalamud.Configuration;
using Dalamud.Plugin;

namespace PluginManager.Core;

/// <summary>
/// 配置的 Dalamud 对接部分：实现 <see cref="IPluginConfiguration"/> 并提供保存入口。
/// 数据字段定义在 Core\Configuration.cs（不依赖 Dalamud，可单测）。
/// </summary>
public sealed partial class Configuration : IPluginConfiguration
{
    [NonSerialized]
    private IDalamudPluginInterface? _pluginInterface;

    public void Initialize(IDalamudPluginInterface pluginInterface) => _pluginInterface = pluginInterface;

    public void Save()
    {
        if (_pluginInterface == null)
            return;

        _pluginInterface.SavePluginConfig(this);
    }
}
