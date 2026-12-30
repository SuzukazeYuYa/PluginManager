using System;
using System.Collections.Generic;

namespace PluginManager.Core;

/// <summary>
/// 一个插件集合（现仅用于情景模式/互斥集合）。成员按插件内部名（InternalName）记录，插件卸载后成员关系仍保留，重装后自动重新生效。
/// </summary>
public sealed class PluginGroup
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public GroupType Type { get; set; }

    /// <summary>
    /// 旧版常驻集合使用（是否处于开启状态）；常驻改为全局列表后该字段不再被新逻辑使用，
    /// 仅用于读取旧配置时判断哪些旧常驻集合的成员需要并入常驻列表。
    /// </summary>
    public bool Enabled { get; set; }

    public List<string> Plugins { get; set; } = new();
}
