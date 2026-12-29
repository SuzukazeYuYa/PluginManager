using System.Collections.Generic;

namespace PluginManager.Core;

/// <summary>
/// 导入来源：一个外部插件集合（卫月原生「合集」）的快照。
/// <see cref="Plugins"/> 为该合集中处于启用状态的插件内部名。
/// </summary>
/// <param name="Name">来源集合名称。</param>
/// <param name="Plugins">集合中启用的插件内部名（按原顺序，可含未安装插件）。</param>
public sealed record ImportSource(string Name, IReadOnlyList<string> Plugins);
