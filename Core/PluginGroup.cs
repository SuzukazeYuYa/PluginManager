using System;
using System.Collections.Generic;

namespace PluginManager.Core;

/// <summary>
/// 一个插件集合。成员按插件内部名（InternalName）记录，插件卸载后成员关系仍保留，重装后自动重新生效。
/// </summary>
public sealed class PluginGroup
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public GroupType Type { get; set; }

    /// <summary>
    /// 仅常驻集合使用：集合是否处于开启状态。互斥集合的激活状态由 <see cref="Configuration.ActiveExclusiveId"/> 表示。
    /// </summary>
    public bool Enabled { get; set; }

    public List<string> Plugins { get; set; } = new();
}
