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
    public int Version { get; set; } = 3;

    /// <summary>全部集合（仅情景模式/互斥集合；常驻已改为全局唯一的常驻插件列表）。</summary>
    public List<PluginGroup> Groups { get; set; } = new();

    /// <summary>当前激活的互斥集合 Id；null 表示没有激活任何情景模式。</summary>
    public string? ActiveExclusiveId { get; set; }

    /// <summary>
    /// 收藏夹：全局唯一的特殊合集，只用于把常用插件单独列在首页快捷开关，不参与任何集合规则
    /// （不持有插件开启、不受切换清扫影响；成员归属可随时通过「合集管理」增删）。
    /// </summary>
    public List<string> Favorites { get; set; } = new();

    /// <summary>
    /// 常驻插件（全局唯一）：在列表中的插件始终开启、优先级最高，不会被手动关闭或情景切换/关闭关闭；
    /// 只有移出常驻才会解除强制开启。列表顺序即首页显示顺序。
    /// </summary>
    public List<string> PersistentPlugins { get; set; } = new();

    /// <summary>
    /// 是否在桌面上显示快捷悬浮图标：主界面关闭时出现，点击图标重新打开主界面。
    /// 关闭后可通过 <c>/pmgr icon</c> 或配置重新打开。
    /// </summary>
    public bool ShowDesktopIcon { get; set; } = true;

    /// <summary>悬浮图标左上角停留位置（ImGui 像素坐标）；负值表示尚未拖动过，使用默认位置。</summary>
    public float DesktopIconX { get; set; } = -1f;

    /// <summary>悬浮图标左上角停留位置（ImGui 像素坐标）；负值表示尚未拖动过，使用默认位置。</summary>
    public float DesktopIconY { get; set; } = -1f;

    /// <summary>悬浮图标显示边长（100% UI 缩放下的像素，界面层限制在 28–112），可在右键菜单里实时调节。</summary>
    public float DesktopIconSize { get; set; } = 56f;

    /// <summary>是否锁定悬浮图标位置：锁定后按住图标不能再拖动，但仍可左键点击打开主界面。</summary>
    public bool DesktopIconLocked { get; set; }

    /// <summary>
    /// 修正从磁盘读入的配置，保证后续逻辑依赖的不变量：Id 非空且唯一、名称非空、成员无空项且不重复、
    /// 互斥集合不带 Enabled、ActiveExclusiveId 必须指向存在的互斥集合；并兼容旧版配置（把已开启的旧常驻集合成员
    /// 并入全局常驻列表后丢弃常驻集合）。
    /// </summary>
    public void Normalize()
    {
        Groups ??= new List<PluginGroup>();
        Groups.RemoveAll(g => g == null || string.IsNullOrWhiteSpace(g.Id));

        PersistentPlugins ??= new List<string>();

        // 兼容旧版「常驻集合」：旧配置里处于开启状态的常驻集合，其成员并入全局常驻列表（保持升级前一直开启的状态）；
        // 未开启的旧常驻集合只是分组数据，直接丢弃。常驻已不再按集合分组，所有常驻集合本身也一并移除。
        foreach (var legacy in Groups.Where(g => g.Type == GroupType.Persistent))
        {
            if (legacy.Enabled && legacy.Plugins != null)
                PersistentPlugins.AddRange(legacy.Plugins);
        }
        Groups.RemoveAll(g => g.Type == GroupType.Persistent);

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

        PersistentPlugins = PersistentPlugins
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // 常驻与收藏夹互斥：同一插件不能同时出现在两个列表（脏数据时以常驻优先）。
        if (PersistentPlugins.Count > 0)
            Favorites.RemoveAll(p => PersistentPlugins.Contains(p, StringComparer.Ordinal));
    }
}
