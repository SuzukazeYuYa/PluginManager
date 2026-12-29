using System;
using System.Collections.Generic;
using System.Linq;

namespace PluginManager.Core;

/// <summary>
/// 本插件配置的数据部分（不依赖 Dalamud，便于单元测试）。
/// 与 Dalamud 对接的接口实现与保存逻辑见仓库根目录的 Configuration.cs。
/// </summary>
public sealed partial class Configuration
{
    public int Version { get; set; } = 1;

    /// <summary>全部集合（常驻集合与互斥集合按 <see cref="PluginGroup.Type"/> 区分）。</summary>
    public List<PluginGroup> Groups { get; set; } = new();

    /// <summary>当前激活的互斥集合 Id；null 表示没有激活任何情景模式。</summary>
    public string? ActiveExclusiveId { get; set; }

    /// <summary>
    /// 收藏夹：全局唯一的特殊合集，只用于把常用插件单独列在首页快捷开关，不参与任何集合规则
    /// （不持有插件开启、不受切换清扫影响；成员归属可随时通过「合集管理」增删）。
    /// </summary>
    public List<string> Favorites { get; set; } = new();

    /// <summary>
    /// 修正从磁盘读入的配置，保证后续逻辑依赖的不变量：Id 非空且唯一、名称非空、成员无空项且不重复、
    /// 互斥集合不带 Enabled、ActiveExclusiveId 必须指向存在的互斥集合。
    /// </summary>
    public void Normalize()
    {
        Groups ??= new List<PluginGroup>();
        Groups.RemoveAll(g => g == null || string.IsNullOrWhiteSpace(g.Id));

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in Groups)
        {
            if (!seenIds.Add(group.Id))
            {
                group.Id = Guid.NewGuid().ToString("N");
                seenIds.Add(group.Id);
            }

            group.Name = (group.Name ?? string.Empty).Trim();
            if (group.Name.Length == 0)
                group.Name = "未命名集合";

            group.Plugins ??= new List<string>();
            group.Plugins = group.Plugins
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (group.Type == GroupType.Exclusive)
                group.Enabled = false;
        }

        if (ActiveExclusiveId != null &&
            Groups.All(g => g.Id != ActiveExclusiveId || g.Type != GroupType.Exclusive))
        {
            ActiveExclusiveId = null;
        }

        Favorites ??= new List<string>();
        Favorites = Favorites
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}
