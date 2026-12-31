using System;
using System.Collections.Generic;
using System.Linq;

namespace PluginManager.Core;

/// <summary>
/// 分组规则的唯一决策入口。只计算“各插件目标应处于什么状态”并更新配置中的集合状态，不触碰 Dalamud 运行时。
///
/// 核心口径：
///   常驻插件（全局唯一列表 <see cref="Configuration.PersistentPlugins"/>）优先级最高，始终开启；
///   由规则保持开启的插件 = 常驻插件 ∪「当前激活的互斥集合（情景模式）」的成员。
///   未加入常驻也不属于任何情景的插件不受规则约束，由用户单独开关，分组操作也不会触碰它们。
/// </summary>
public static class GroupPlanner
{
    public const int MaxGroupNameLength = 24;

    // ==================== 查询 ====================

    public static PluginGroup? FindGroup(Configuration config, string groupId) =>
        config.Groups.FirstOrDefault(g => g.Id == groupId);

    public static bool IsInGroup(PluginGroup group, string internalName) =>
        group.Plugins.Contains(internalName, StringComparer.Ordinal);

    public static PluginGroup? GetActiveExclusive(Configuration config)
    {
        if (config.ActiveExclusiveId == null)
            return null;
        return config.Groups.FirstOrDefault(g => g.Id == config.ActiveExclusiveId && g.Type == GroupType.Exclusive);
    }

    /// <summary>插件是否在全局常驻列表中（常驻 = 始终开启、优先级最高）。</summary>
    public static bool IsPersistent(Configuration config, string internalName) =>
        config.PersistentPlugins.Contains(internalName, StringComparer.Ordinal);

    /// <summary>
    /// 判断插件是否被规则“锁定为开启”（常驻列表或当前激活的互斥集合持有它）。
    /// 被锁定的插件不允许单独关闭：常驻插件需先移出常驻，情景插件需关闭情景或把插件移出成员。
    /// </summary>
    public static bool IsLockedOn(Configuration config, string internalName, out List<string> holders)
    {
        holders = new List<string>();
        if (IsPersistent(config, internalName))
            holders.Add("常驻开启");

        var active = GetActiveExclusive(config);
        if (active != null && IsInGroup(active, internalName))
            holders.Add($"当前情景模式「{active.Name}」");

        return holders.Count > 0;
    }

    public static bool IsManaged(Configuration config, string internalName) =>
        IsPersistent(config, internalName) || config.Groups.Any(g => IsInGroup(g, internalName));

    /// <summary>按当前常驻与情景状态，该插件是否应由规则保持开启（常驻优先级最高，恒为 true）。</summary>
    public static bool IsWantedByGroups(Configuration config, string internalName)
    {
        if (IsPersistent(config, internalName))
            return true;

        var active = GetActiveExclusive(config);
        return active != null && IsInGroup(active, internalName);
    }

    // ==================== 集合增删改（不产生运行时变更） ====================

    /// <summary>校验集合名称；返回 null 表示合法，否则返回错误说明。</summary>
    public static string? ValidateGroupName(Configuration config, string? name, string? exceptGroupId = null)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return "集合名称不能为空";
        if (trimmed.Length > MaxGroupNameLength)
            return $"集合名称不能超过 {MaxGroupNameLength} 个字符";
        if (config.Groups.Any(g => g.Id != exceptGroupId && string.Equals(g.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
            return "已存在同名集合";
        return null;
    }

    /// <summary>新建集合。新集合一律为未激活状态，避免装配成员时意外改变插件运行状态。</summary>
    public static PluginGroup CreateGroup(Configuration config, string name, GroupType type)
    {
        var error = ValidateGroupName(config, name);
        if (error != null)
            throw new ArgumentException(error, nameof(name));

        var group = new PluginGroup
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name.Trim(),
            Type = type,
            Enabled = false,
        };
        config.Groups.Add(group);
        return group;
    }

    public static void RenameGroup(Configuration config, string groupId, string newName)
    {
        var group = RequireGroup(config, groupId);
        var error = ValidateGroupName(config, newName, groupId);
        if (error != null)
            throw new ArgumentException(error, nameof(newName));
        group.Name = newName.Trim();
    }

    // ==================== 常驻（全局唯一列表，始终开启、优先级最高） ====================

    /// <summary>
    /// 把插件设为常驻（加入全局常驻列表），并立即产生开启该插件的变更。
    /// 常驻与收藏夹互斥：若插件在收藏夹中会先自动移出收藏夹。已在常驻列表或名称为空时返回空列表。
    /// </summary>
    public static List<PluginChange> AddPersistent(Configuration config, string internalName)
    {
        var changes = new List<PluginChange>();
        if (string.IsNullOrWhiteSpace(internalName) || IsPersistent(config, internalName))
            return changes;

        config.Favorites.Remove(internalName);
        config.PersistentPlugins.Add(internalName);
        changes.Add(new PluginChange(internalName, true, "设为常驻开启（始终开启）"));
        return changes;
    }

    /// <summary>
    /// 把插件移出常驻列表。常驻解除后，若它也不再被当前激活的情景持有，则产生关闭该插件的变更；
    /// 仍被当前情景持有时保持开启（由情景继续持有）。不在常驻列表时返回空列表。
    /// </summary>
    public static List<PluginChange> RemovePersistent(Configuration config, string internalName)
    {
        var changes = new List<PluginChange>();
        if (!config.PersistentPlugins.Remove(internalName))
            return changes;

        if (!IsWantedByGroups(config, internalName))
            changes.Add(new PluginChange(internalName, false, "移除常驻开启"));
        return changes;
    }

    // ==================== 互斥集合（情景模式） ====================

    /// <summary>
    /// 切换到目标互斥集合：
    ///   1) 其他互斥集合（含当前激活的与未激活的）中，不属于目标集合、也不是常驻插件的 → 关闭；
    ///   2) 目标集合中，切换前不在当前情景里的插件 → 开启（切换前后都在的插件不动；常驻插件已始终开启，不重复生成变更）；
    ///   3) 常驻插件始终不会被关闭（优先级最高）。
    /// </summary>
    public static List<PluginChange> SwitchExclusive(Configuration config, string groupId)
    {
        var target = RequireGroup(config, groupId);
        if (target.Type != GroupType.Exclusive)
            throw new InvalidOperationException("只有互斥集合（情景模式）可以切换");

        var changes = new List<PluginChange>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        var persistent = new HashSet<string>(config.PersistentPlugins, StringComparer.Ordinal);
        var previous = GetActiveExclusive(config);
        var previousPlugins = previous == null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(previous.Plugins, StringComparer.Ordinal);
        var targetPlugins = new HashSet<string>(target.Plugins, StringComparer.Ordinal);

        // 1) 关闭其他互斥集合独有的插件（常驻的、目标集合也包含的除外）。
        foreach (var other in config.Groups)
        {
            if (other.Type != GroupType.Exclusive || other.Id == target.Id)
                continue;

            foreach (var plugin in other.Plugins)
            {
                if (targetPlugins.Contains(plugin) || persistent.Contains(plugin))
                    continue;
                if (seen.Add(plugin))
                    changes.Add(new PluginChange(plugin, false, $"切换情景模式：关闭互斥集合「{other.Name}」的插件"));
            }
        }

        // 2) 开启目标集合中、切换前不在当前情景里的插件；交集插件与常驻插件保持不动。
        foreach (var plugin in target.Plugins)
        {
            if (previousPlugins.Contains(plugin))
                continue;
            if (persistent.Contains(plugin))
                continue;
            if (seen.Add(plugin))
                changes.Add(new PluginChange(plugin, true, $"切换情景模式：开启「{target.Name}」的插件"));
        }

        config.ActiveExclusiveId = target.Id;
        return changes;
    }

    /// <summary>关闭当前情景模式：其成员插件中，不是常驻插件的目标为关闭（常驻插件始终开启）。</summary>
    public static List<PluginChange> DeactivateExclusive(Configuration config)
    {
        var changes = new List<PluginChange>();
        var active = GetActiveExclusive(config);
        if (active == null)
        {
            config.ActiveExclusiveId = null;
            return changes;
        }

        var persistent = new HashSet<string>(config.PersistentPlugins, StringComparer.Ordinal);
        foreach (var plugin in active.Plugins)
        {
            if (!persistent.Contains(plugin))
                changes.Add(new PluginChange(plugin, false, $"关闭情景模式「{active.Name}」"));
        }

        config.ActiveExclusiveId = null;
        return changes;
    }

    // ==================== 成员增删 ====================

    public static List<PluginChange> AddToGroup(Configuration config, string groupId, string internalName)
    {
        var group = RequireGroup(config, groupId);
        var changes = new List<PluginChange>();
        if (string.IsNullOrWhiteSpace(internalName) || IsInGroup(group, internalName))
            return changes;

        group.Plugins.Add(internalName);

        if (IsHoldingOn(group, config) && !IsWantedByOtherSource(config, internalName, group.Id))
        {
            changes.Add(new PluginChange(
                internalName,
                true,
                group.Type == GroupType.Persistent
                    ? $"加入常驻开启列表"
                    : $"加入当前情景模式「{group.Name}」"));
        }

        return changes;
    }

    /// <summary>
    /// 从集合移出插件。若集合此前正持有它（当前情景模式），且移出后不再被常驻或当前情景持有，则目标为关闭。
    /// </summary>
    public static List<PluginChange> RemoveFromGroup(Configuration config, string groupId, string internalName)
    {
        var group = RequireGroup(config, groupId);
        var changes = new List<PluginChange>();

        var wasHolding = IsHoldingOn(group, config);
        if (!group.Plugins.Remove(internalName))
            return changes;

        if (!wasHolding)
            return changes;

        if (!IsWantedByGroups(config, internalName))
            changes.Add(new PluginChange(internalName, false, $"从已启用的集合「{group.Name}」移出"));

        return changes;
    }

    /// <summary>
    /// 在情景模式成员列表中把 <paramref name="sourceName"/> 拖到 <paramref name="targetName"/> 的位置（与快捷方式拖动排序规则一致）：
    /// 向后拖（源在目标之前）时插到目标之后；向前拖（源在目标之后）时插到目标之前。
    /// 只调整成员顺序，不改变任何插件运行状态；任一名称不在成员中或两者相同则返回 false 且顺序不变。
    /// </summary>
    public static bool MoveGroupPluginTo(Configuration config, string groupId, string sourceName, string targetName)
    {
        var group = RequireGroup(config, groupId);
        var from = group.Plugins.IndexOf(sourceName);
        var to = group.Plugins.IndexOf(targetName);
        if (from < 0 || to < 0 || from == to)
            return false;

        group.Plugins.RemoveAt(from);
        var insertAt = Math.Clamp(to, 0, group.Plugins.Count);
        group.Plugins.Insert(insertAt, sourceName);
        return true;
    }

    /// <summary>
    /// 删除情景模式。若删除的是当前激活的情景，按“关闭情景模式”的规则处理成员插件（常驻插件不受影响）。
    /// </summary>
    public static List<PluginChange> DeleteGroup(Configuration config, string groupId)
    {
        var group = RequireGroup(config, groupId);

        var changes = config.ActiveExclusiveId == group.Id
            ? DeactivateExclusive(config)
            : new List<PluginChange>();

        config.Groups.Remove(group);
        if (config.ActiveExclusiveId == group.Id)
            config.ActiveExclusiveId = null;
        return changes;
    }

    // ==================== 手动开关与重新应用 ====================

    /// <summary>被规则锁定开启的插件不允许单独关闭；返回 false 时 <paramref name="reason"/> 说明被谁持有。</summary>
    public static bool CanManuallyDisable(Configuration config, string internalName, out string reason)
    {
        if (IsLockedOn(config, internalName, out var holders))
        {
            reason = "由" + string.Join("、", holders) + "保持开启，无法单独关闭；常驻开启插件需先移除常驻开启，情景插件请关闭情景或移出成员";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>插件列表里对单个插件的手动开关。</summary>
    public static List<PluginChange> ManualToggle(Configuration config, string internalName, bool enable)
    {
        if (enable)
            return new List<PluginChange> { new(internalName, true, "手动开启") };

        if (!CanManuallyDisable(config, internalName, out var reason))
            throw new InvalidOperationException(reason);

        return new List<PluginChange> { new(internalName, false, "手动关闭") };
    }

    /// <summary>
    /// 重新应用分组规则：常驻插件一律开启；情景模式成员按当前情景是否激活给出目标状态。
    /// 既非常驻也不属于任何情景的插件不受影响。
    /// </summary>
    public static List<PluginChange> Reapply(Configuration config)
    {
        var changes = new List<PluginChange>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var plugin in config.PersistentPlugins)
        {
            if (seen.Add(plugin))
                changes.Add(new PluginChange(plugin, true, "重新应用：常驻开启插件保持开启"));
        }

        foreach (var group in config.Groups)
        {
            foreach (var plugin in group.Plugins)
            {
                if (!seen.Add(plugin))
                    continue;

                var want = IsWantedByGroups(config, plugin);
                changes.Add(new PluginChange(
                    plugin,
                    want,
                    want ? "重新应用：由已开启的集合保持开启" : "重新应用：未被任何已启用的集合持有"));
            }
        }

        return changes;
    }

    // ==================== 收藏夹（全局唯一特殊合集：与常驻互斥，平时仅数据归属，不参与规则） ====================

    public static bool IsFavorite(Configuration config, string internalName) =>
        config.Favorites.Contains(internalName, StringComparer.Ordinal);

    /// <summary>
    /// 把插件加入收藏夹。收藏夹与常驻互斥：若插件当前是常驻，会先把它移出常驻——
    /// 此时若它也不再被当前激活情景持有，则产生关闭该插件的变更（与 RemovePersistent 一致）；
    /// 否则只改收藏夹归属数据、不产生运行时变更。已在收藏夹或名称为空时返回空列表。
    /// </summary>
    public static List<PluginChange> AddFavorite(Configuration config, string internalName)
    {
        var changes = new List<PluginChange>();
        if (string.IsNullOrWhiteSpace(internalName) || IsFavorite(config, internalName))
            return changes;

        if (IsPersistent(config, internalName))
            changes = RemovePersistent(config, internalName);

        config.Favorites.Add(internalName);
        return changes;
    }

    /// <summary>把插件移出收藏夹。只改归属数据、不改变插件的开关状态。</summary>
    public static bool RemoveFavorite(Configuration config, string internalName) =>
        config.Favorites.Remove(internalName);

    /// <summary>
    /// 把收藏夹里的 <paramref name="sourceName"/> 拖到 <paramref name="targetName"/> 的位置：
    /// 向后拖（源在目标之前）时插到目标之后；向前拖（源在目标之后）时插到目标之前（与 ImGui 列表拖动重排的习惯一致）。
    /// 任一名称不在收藏夹或两者相同则返回 false 且不改变顺序。
    /// </summary>
    public static bool MoveFavorite(Configuration config, string sourceName, string targetName)
    {
        var from = config.Favorites.IndexOf(sourceName);
        var to = config.Favorites.IndexOf(targetName);
        if (from < 0 || to < 0 || from == to)
            return false;

        config.Favorites.RemoveAt(from);
        var insertAt = Math.Clamp(to, 0, config.Favorites.Count);
        config.Favorites.Insert(insertAt, sourceName);
        return true;
    }

    /// <summary>
    /// 调整情景模式（互斥集合）的排列顺序：把 <paramref name="sourceGroupId"/> 拖到 <paramref name="targetGroupId"/> 的位置。
    /// 规则与快捷方式拖动一致：向后拖（源在目标之前）时插到目标之后；向前拖（源在目标之后）时插到目标之前。
    /// 只改变 Groups 列表顺序（首页情景按钮顺序与情景模式页列表顺序随之更新），不改变当前激活情景与任何插件状态；
    /// 任一 Id 不存在或两者相同则返回 false 且顺序不变。
    /// </summary>
    public static bool MoveGroupTo(Configuration config, string sourceGroupId, string targetGroupId)
    {
        var from = config.Groups.FindIndex(g => g.Id == sourceGroupId);
        var to = config.Groups.FindIndex(g => g.Id == targetGroupId);
        if (from < 0 || to < 0 || from == to)
            return false;

        var source = config.Groups[from];
        config.Groups.RemoveAt(from);
        var insertAt = Math.Clamp(to, 0, config.Groups.Count);
        config.Groups.Insert(insertAt, source);
        return true;
    }

    // ==================== 从外部合集导入 ====================

    /// <summary>
    /// 把外部合集（如卫月原生「合集」）导入为新的情景模式（互斥集合）。只搬运数据，不改变任何插件运行状态：
    /// 新情景一律未激活；成员只保留当前已安装的插件（<paramref name="installedInternalNames"/> 为 null 时不过滤）；
    /// 名称与原集合一致，重名时自动追加 " (2)"、" (3)"… 并保证不超过长度上限；没有可导入成员的来源会被跳过并给出说明。
    /// </summary>
    public static (List<PluginGroup> Created, List<ImportOutcome> Outcomes) ImportFromCollections(
        Configuration config,
        IEnumerable<ImportSource> sources,
        IReadOnlySet<string>? installedInternalNames = null)
    {
        var created = new List<PluginGroup>();
        var outcomes = new List<ImportOutcome>();
        const string kindText = "情景模式";

        foreach (var source in sources)
        {
            var sourceName = (source.Name ?? string.Empty).Trim();
            if (sourceName.Length == 0)
                sourceName = "导入的集合";

            var members = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var missing = 0;
            foreach (var plugin in source.Plugins ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(plugin) || !seen.Add(plugin))
                    continue;

                if (installedInternalNames != null && !installedInternalNames.Contains(plugin))
                {
                    missing++;
                    continue;
                }

                members.Add(plugin);
            }

            if (members.Count == 0)
            {
                var reason = missing > 0 ? $"其中的 {missing} 个启用插件均未安装" : "其中没有启用的插件";
                outcomes.Add(new ImportOutcome(sourceName, null, $"「{sourceName}」已跳过：{reason}", 0, missing));
                continue;
            }

            var finalName = MakeUniqueGroupName(config, sourceName);
            var group = new PluginGroup
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = finalName,
                Type = GroupType.Exclusive,
                Enabled = false,
                Plugins = members,
            };
            config.Groups.Add(group);
            created.Add(group);

            var missingNote = missing > 0 ? $"，忽略未安装 {missing} 个" : string.Empty;
            outcomes.Add(new ImportOutcome(
                sourceName,
                group.Id,
                $"「{sourceName}」→ 已导入为{kindText}「{finalName}」（{members.Count} 个插件{missingNote}）",
                members.Count,
                missing));
        }

        return (created, outcomes);
    }

    /// <summary>在现有集合名称中生成不冲突的名称：先尝试原名，被占用则追加 " (2)"、" (3)"…，总长不超过上限。</summary>
    private static string MakeUniqueGroupName(Configuration config, string baseName)
    {
        string Clamp(string text) => text.Length > MaxGroupNameLength ? text.Substring(0, MaxGroupNameLength).TrimEnd() : text;

        var candidate = Clamp(baseName);
        if (candidate.Length > 0 && !NameExists(config, candidate))
            return candidate;

        for (var index = 2; ; index++)
        {
            var suffix = $" ({index})";
            var keep = Math.Max(1, MaxGroupNameLength - suffix.Length);
            var stem = baseName.Length > keep ? baseName.Substring(0, keep).TrimEnd() : baseName;
            candidate = stem + suffix;
            if (!NameExists(config, candidate))
                return candidate;
        }
    }

    private static bool NameExists(Configuration config, string name) =>
        config.Groups.Any(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));

    // ==================== 内部辅助 ====================

    private static PluginGroup RequireGroup(Configuration config, string groupId) =>
        config.Groups.FirstOrDefault(g => g.Id == groupId)
        ?? throw new InvalidOperationException("找不到指定的集合（可能已被删除）");

    /// <summary>该集合当前是否处于“持有成员开启”的状态（仅情景模式：当前激活的那个）。</summary>
    private static bool IsHoldingOn(PluginGroup group, Configuration config) =>
        group.Type == GroupType.Exclusive && config.ActiveExclusiveId == group.Id;

    private static bool IsWantedByOtherSource(Configuration config, string internalName, string exceptGroupId)
    {
        if (IsPersistent(config, internalName))
            return true;

        var active = GetActiveExclusive(config);
        return active != null && active.Id != exceptGroupId && IsInGroup(active, internalName);
    }
}

/// <summary>单个导入来源的处理结果，用于界面提示与操作记录。</summary>
/// <param name="SourceName">来源集合名称。</param>
/// <param name="CreatedGroupId">成功时新建集合的 Id；被跳过时为 null。</param>
/// <param name="Message">可直接展示的结果说明。</param>
/// <param name="ImportedCount">导入的成员数。</param>
/// <param name="IgnoredCount">来源中未安装而被忽略的插件数。</param>
public sealed record ImportOutcome(string SourceName, string? CreatedGroupId, string Message, int ImportedCount, int IgnoredCount);
