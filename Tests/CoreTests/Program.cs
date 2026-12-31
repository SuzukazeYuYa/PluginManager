using PluginManager.Core;

namespace PluginManager.CoreTests;

/// <summary>
/// GroupPlanner 规则单元测试（纯控制台，无第三方测试框架依赖）。
/// 运行：dotnet run --project Tests\CoreTests -c Release
/// </summary>
internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static int Main()
    {
        TestPersistentList();
        TestExclusiveSwitchBasic();
        TestExclusiveSwitchOverlapUntouched();
        TestExclusiveSwitchRespectsPersistent();
        TestExclusiveSwitchSweepsInactiveExclusives();
        TestDeactivateExclusive();
        TestActivateFromNone();
        TestAddRemoveMembers();
        TestDeleteGroup();
        TestManualToggleRules();
        TestReapply();
        TestGroupNameAndNormalize();
        TestLegacyPersistentMigration();
        TestSwitchToSameExclusiveIsNoOpForMembers();
        TestImportFromCollections();
        TestImportNameConflicts();
        TestFavorites();
        TestFavoritePersistentExclusive();
        TestFavoriteMove();
        TestFavoriteNameDisplay();
        TestScenarioNameDisplay();
        TestGroupPluginOrder();
        TestGroupOrder();

        Console.WriteLine();
        Console.WriteLine($"通过 {_passed}，失败 {_failed}");
        return _failed == 0 ? 0 : 1;
    }

    // ==================== 用例 ====================

    private static void TestPersistentList()
    {
        var cfg = new Configuration();

        ExpectChanges("常驻：设为常驻立即开启", GroupPlanner.AddPersistent(cfg, "A"), "+A");
        Check("常驻：查询归属", GroupPlanner.IsPersistent(cfg, "A") && !GroupPlanner.IsPersistent(cfg, "B"));
        ExpectChanges("常驻：重复加入不产生变更", GroupPlanner.AddPersistent(cfg, "A"));
        Check("常驻：列表不重复", cfg.PersistentPlugins.Count == 1);
        ExpectChanges("常驻：空白名称不加入", GroupPlanner.AddPersistent(cfg, "  "));
        Check("常驻：视为已分组、被规则要求开启并锁定",
            GroupPlanner.IsManaged(cfg, "A") && GroupPlanner.IsWantedByGroups(cfg, "A")
            && GroupPlanner.IsLockedOn(cfg, "A", out var holders) && holders.Contains("常驻开启"));
        Check("常驻：禁止手动关闭并给出常驻原因",
            !GroupPlanner.CanManuallyDisable(cfg, "A", out var reason) && reason.Contains("常驻") && CatchManualOff(cfg, "A"));

        ExpectChanges("常驻：加入第二个", GroupPlanner.AddPersistent(cfg, "B"), "+B");

        // 当前情景包含 B：移除常驻 B 后仍由情景持有，不关闭；移除未被情景持有的 A 则关闭。
        var x = Exclusive(cfg, "情景", "B");
        GroupPlanner.SwitchExclusive(cfg, x.Id);
        ExpectChanges("常驻：移出常驻且未被当前情景持有 → 关闭", GroupPlanner.RemovePersistent(cfg, "A"), "-A");
        Check("常驻：移出后解除锁定、允许手动关闭",
            !GroupPlanner.IsPersistent(cfg, "A") && !GroupPlanner.IsLockedOn(cfg, "A", out _) && GroupPlanner.CanManuallyDisable(cfg, "A", out _));
        ExpectChanges("常驻：移出仍被当前情景持有的插件 → 不关闭（由情景继续持有）", GroupPlanner.RemovePersistent(cfg, "B"));
        Check("常驻：移出后仍属情景、被当前情景锁定",
            !GroupPlanner.IsPersistent(cfg, "B") && GroupPlanner.IsManaged(cfg, "B")
            && GroupPlanner.IsLockedOn(cfg, "B", out var hB) && hB.All(h => h.Contains("当前情景模式")));
        ExpectChanges("常驻：移出不在列表中的插件无变更", GroupPlanner.RemovePersistent(cfg, "Z"));

        // Normalize 清理脏数据
        var dirty = new Configuration { PersistentPlugins = null! };
        dirty.Normalize();
        Check("Normalize：PersistentPlugins 为 null 时补齐空列表", dirty.PersistentPlugins != null && dirty.PersistentPlugins.Count == 0);
        dirty.PersistentPlugins = new List<string> { "A", "A", " ", "B" };
        dirty.Normalize();
        Check("Normalize：PersistentPlugins 去重去空", dirty.PersistentPlugins.SequenceEqual(new[] { "A", "B" }));
    }

    private static void TestExclusiveSwitchRespectsPersistent()
    {
        var cfg = new Configuration();
        ExpectChanges("常驻：设为常驻 A", GroupPlanner.AddPersistent(cfg, "A"), "+A");
        ExpectChanges("常驻：设为常驻 P", GroupPlanner.AddPersistent(cfg, "P"), "+P");
        var x = Exclusive(cfg, "打本", "A", "B");
        var y = Exclusive(cfg, "钓鱼", "B", "C");

        var toX = GroupPlanner.SwitchExclusive(cfg, x.Id);
        ExpectChanges("切入打本：常驻 A 不重复开启，开启 B；钓鱼独有的 C 被清扫关闭", toX, "+B", "-C");

        var toY = GroupPlanner.SwitchExclusive(cfg, y.Id);
        ExpectChanges("打本→钓鱼：常驻 A 不关，B 为交集不动，仅开启 C", toY, "+C");

        var deactivate = GroupPlanner.DeactivateExclusive(cfg);
        ExpectChanges("关闭钓鱼：B、C 关闭，常驻 A、P 始终不受影响", deactivate, "-B", "-C");

        ExpectChanges("移除常驻 A → 关闭", GroupPlanner.RemovePersistent(cfg, "A"), "-A");
        ExpectChanges("移除常驻 P → 关闭", GroupPlanner.RemovePersistent(cfg, "P"), "-P");
    }

    private static void TestExclusiveSwitchBasic()
    {
        var cfg = new Configuration();
        var x = Exclusive(cfg, "打本", "A", "B");
        var y = Exclusive(cfg, "钓鱼", "C", "D");
        var z = Exclusive(cfg, "挂机", "E");

        var first = GroupPlanner.SwitchExclusive(cfg, x.Id);
        ExpectChanges("首次激活打本：开启 A、B，并清扫其他互斥集合（钓鱼 C、D，挂机 E）的插件", first, "+A", "+B", "-C", "-D", "-E");
        Check("ActiveExclusiveId 指向打本", cfg.ActiveExclusiveId == x.Id);

        var second = GroupPlanner.SwitchExclusive(cfg, y.Id);
        ExpectChanges("打本→钓鱼：关闭 A、B 与挂机的 E，开启 C、D", second, "-A", "-B", "+C", "+D", "-E");
        Check("ActiveExclusiveId 指向钓鱼", cfg.ActiveExclusiveId == y.Id);
        Check("互斥集合不带 Enabled 标记", !x.Enabled && !y.Enabled && !z.Enabled);
    }

    private static void TestExclusiveSwitchOverlapUntouched()
    {
        var cfg = new Configuration();
        var x = Exclusive(cfg, "打本", "A", "B", "S");
        var y = Exclusive(cfg, "钓鱼", "B", "C", "S");

        GroupPlanner.SwitchExclusive(cfg, x.Id);
        var changes = GroupPlanner.SwitchExclusive(cfg, y.Id);
        // B、S 是切换前后都有的插件，必须完全不出现在变更里（不动）。
        ExpectChanges("交集插件 B、S 不动", changes, "-A", "+C");
    }

    private static void TestExclusiveSwitchSweepsInactiveExclusives()
    {
        var cfg = new Configuration();
        var a = Exclusive(cfg, "情景A", "A");
        var b = Exclusive(cfg, "情景B", "B");
        var c = Exclusive(cfg, "情景C", "C");

        GroupPlanner.SwitchExclusive(cfg, a.Id);
        // 模拟用户在情景 A 激活时手动开启了属于未激活情景 C 的插件 C。
        var changes = GroupPlanner.SwitchExclusive(cfg, b.Id);
        ExpectChanges("切换到 B：关闭 A 的 A 与未激活 C 的 C，开启 B", changes, "-A", "+B", "-C");
    }

    private static void TestDeactivateExclusive()
    {
        var cfg = new Configuration();
        var a = Exclusive(cfg, "情景A", "A", "B");
        GroupPlanner.SwitchExclusive(cfg, a.Id);

        var changes = GroupPlanner.DeactivateExclusive(cfg);
        ExpectChanges("关闭当前情景：成员全部关闭", changes, "-A", "-B");
        Check("ActiveExclusiveId 清空", cfg.ActiveExclusiveId == null);
        ExpectChanges("没有激活情景时关闭：无变更", GroupPlanner.DeactivateExclusive(cfg));
    }

    private static void TestActivateFromNone()
    {
        var cfg = new Configuration();
        ExpectChanges("常驻：设为常驻 A", GroupPlanner.AddPersistent(cfg, "A"), "+A");
        var x = Exclusive(cfg, "打本", "A", "B");

        var changes = GroupPlanner.SwitchExclusive(cfg, x.Id);
        ExpectChanges("从无情景激活：常驻 A 不重复开启，仅开启 B", changes, "+B");
    }

    private static void TestAddRemoveMembers()
    {
        var cfg = new Configuration();
        ExpectChanges("常驻：设为常驻 X", GroupPlanner.AddPersistent(cfg, "X"), "+X");
        var xOn = Exclusive(cfg, "激活情景", "X");
        var xOff = Exclusive(cfg, "未激活情景");

        ExpectChanges("加入未激活情景：不改变状态", GroupPlanner.AddToGroup(cfg, xOff.Id, "N3"));
        GroupPlanner.SwitchExclusive(cfg, xOn.Id);
        ExpectChanges("加入当前激活情景：立即开启", GroupPlanner.AddToGroup(cfg, xOn.Id, "N4"), "+N4");
        ExpectChanges("移出当前激活情景（唯一持有者）：关闭", GroupPlanner.RemoveFromGroup(cfg, xOn.Id, "N4"), "-N4");
        ExpectChanges("移出未激活情景：不改变状态", GroupPlanner.RemoveFromGroup(cfg, xOff.Id, "N3"));

        // 共享：加入当前情景但已是常驻 → 不需要再开启；从当前情景移出后仍由常驻持有，不关闭。
        ExpectChanges("已常驻插件加入当前情景：无需再次开启", GroupPlanner.AddToGroup(cfg, xOn.Id, "X"));
        ExpectChanges("移出当前情景但常驻仍持有：不关闭", GroupPlanner.RemoveFromGroup(cfg, xOn.Id, "X"));
        Check("插件 X 已不在情景中但仍为常驻", !GroupPlanner.IsInGroup(xOn, "X") && GroupPlanner.IsPersistent(cfg, "X") && GroupPlanner.IsLockedOn(cfg, "X", out _));
    }

    private static void TestDeleteGroup()
    {
        var cfg = new Configuration();
        var x = Exclusive(cfg, "情景", "B", "C");
        GroupPlanner.SwitchExclusive(cfg, x.Id);

        var delX = GroupPlanner.DeleteGroup(cfg, x.Id);
        ExpectChanges("删除当前情景：B、C 关闭", delX, "-B", "-C");
        Check("删除激活情景后 ActiveExclusiveId 清空", cfg.ActiveExclusiveId == null);

        var other = Exclusive(cfg, "未激活情景", "D");
        ExpectChanges("删除未激活情景：无变更", GroupPlanner.DeleteGroup(cfg, other.Id));
    }

    private static void TestManualToggleRules()
    {
        var cfg = new Configuration();
        ExpectChanges("常驻：设为常驻 A", GroupPlanner.AddPersistent(cfg, "A"), "+A");
        var x = Exclusive(cfg, "情景", "B");
        Exclusive(cfg, "闲置情景", "C");
        GroupPlanner.SwitchExclusive(cfg, x.Id);

        Check("常驻插件禁止单独关闭", !GroupPlanner.CanManuallyDisable(cfg, "A", out var r1) && r1.Contains("常驻"));
        Check("当前情景成员禁止单独关闭", !GroupPlanner.CanManuallyDisable(cfg, "B", out var r2) && r2.Contains("当前情景模式「情景」"));
        Check("未激活情景成员允许单独关闭", GroupPlanner.CanManuallyDisable(cfg, "C", out _));
        Check("未分组插件允许单独关闭", GroupPlanner.CanManuallyDisable(cfg, "Z", out _));

        var manualOn = GroupPlanner.ManualToggle(cfg, "C", true);
        ExpectChanges("手动开启任意插件都允许", manualOn, "+C");

        var thrown = false;
        try
        {
            GroupPlanner.ManualToggle(cfg, "A", false);
        }
        catch (InvalidOperationException ex)
        {
            thrown = ex.Message.Contains("常驻");
        }

        Check("手动关闭常驻插件会抛出带原因的异常", thrown);

        var manualOff = GroupPlanner.ManualToggle(cfg, "C", false);
        ExpectChanges("手动关闭未锁定插件", manualOff, "-C");
    }

    private static void TestReapply()
    {
        var cfg = new Configuration();
        ExpectChanges("常驻：设为常驻 A", GroupPlanner.AddPersistent(cfg, "A"), "+A");
        var x = Exclusive(cfg, "情景", "B", "A");
        Exclusive(cfg, "闲置", "C");
        GroupPlanner.SwitchExclusive(cfg, x.Id);

        var changes = GroupPlanner.Reapply(cfg);
        // 受管插件：A（常驻+当前情景）、B（当前情景）、C（仅未激活情景）；常驻不在任何情景的也要保持开启。
        ExpectChanges("重新应用：常驻与受管插件按规则给出目标状态", changes, "+A", "+B", "-C");

        GroupPlanner.AddPersistent(cfg, "P");
        ExpectChanges("重新应用：不在任何情景中的常驻插件也给出开启", GroupPlanner.Reapply(cfg), "+A", "+B", "-C", "+P");
    }

    private static void TestGroupNameAndNormalize()
    {
        var cfg = new Configuration();
        var g = Exclusive(cfg, "打本");
        Check("空名称非法", GroupPlanner.ValidateGroupName(cfg, "  ") != null);
        Check("重名非法", GroupPlanner.ValidateGroupName(cfg, "打本") != null);
        Check("同名改自己合法", GroupPlanner.ValidateGroupName(cfg, "打本", g.Id) == null);
        Check("超长非法", GroupPlanner.ValidateGroupName(cfg, new string('x', GroupPlanner.MaxGroupNameLength + 1)) != null);
        GroupPlanner.CreateGroup(cfg, "ABC", GroupType.Exclusive);
        Check("大小写不同视为重名", GroupPlanner.ValidateGroupName(cfg, "ABC") != null && GroupPlanner.ValidateGroupName(cfg, "abc") != null);

        var renamed = false;
        try
        {
            GroupPlanner.CreateGroup(cfg, "打本", GroupType.Exclusive);
        }
        catch (ArgumentException)
        {
            renamed = true;
        }

        Check("CreateGroup 校验重名", renamed);

        GroupPlanner.RenameGroup(cfg, g.Id, "  高难  ");
        Check("重命名会去掉首尾空白", g.Name == "高难");

        // Normalize 修正脏数据
        var dirty = new Configuration
        {
            ActiveExclusiveId = "missing",
            Groups = new List<PluginGroup>
            {
                new() { Id = "g1", Name = "  ", Type = GroupType.Exclusive, Enabled = true, Plugins = new List<string> { "A", "A", "", "B" } },
                new() { Id = "g1", Name = "重复Id", Type = GroupType.Exclusive, Enabled = true, Plugins = null! },
            },
        };
        dirty.Normalize();
        Check("Normalize：空名称补默认名", dirty.Groups[0].Name == "未命名集合");
        Check("Normalize：互斥集合 Enabled 清零", !dirty.Groups[0].Enabled && !dirty.Groups[1].Enabled);
        Check("Normalize：成员去重去空", dirty.Groups[0].Plugins.SequenceEqual(new[] { "A", "B" }));
        Check("Normalize：重复 Id 被重新分配", dirty.Groups[0].Id != dirty.Groups[1].Id);
        Check("Normalize：悬空的 ActiveExclusiveId 清空", dirty.ActiveExclusiveId == null);
        Check("Normalize：空成员列表补齐", dirty.Groups[1].Plugins != null);
    }

    private static void TestLegacyPersistentMigration()
    {
        // 旧版配置：常驻是「集合」，升级后并入全局常驻列表，常驻集合本身移除。
        var legacy = new Configuration
        {
            ActiveExclusiveId = "x1",
            PersistentPlugins = null!,
            Groups = new List<PluginGroup>
            {
                new() { Id = "p1", Name = "旧常驻开", Type = GroupType.Persistent, Enabled = true, Plugins = new List<string> { "A", "A", "", "B" } },
                new() { Id = "p2", Name = "旧常驻关", Type = GroupType.Persistent, Enabled = false, Plugins = new List<string> { "C" } },
                new() { Id = "x1", Name = "情景", Type = GroupType.Exclusive, Plugins = new List<string> { "D" } },
            },
        };

        legacy.Normalize();
        Check("Normalize 迁移：旧常驻集合被移除（只剩情景模式）",
            legacy.Groups.Count == 1 && legacy.Groups.All(g => g.Type == GroupType.Exclusive && g.Id == "x1"));
        Check("Normalize 迁移：已开启旧常驻集合的成员并入全局常驻列表（去重去空）",
            legacy.PersistentPlugins.SequenceEqual(new[] { "A", "B" }));
        Check("Normalize 迁移：未开启旧常驻集合不并入常驻", !legacy.PersistentPlugins.Contains("C"));
        Check("Normalize 迁移：情景模式与 ActiveExclusiveId 保持", legacy.ActiveExclusiveId == "x1");
        Check("Normalize 迁移：迁移后的常驻插件被锁定并被规则要求开启",
            legacy.PersistentPlugins.All(p => GroupPlanner.IsLockedOn(legacy, p, out _) && GroupPlanner.IsWantedByGroups(legacy, p)));
    }

    private static void TestSwitchToSameExclusiveIsNoOpForMembers()
    {
        var cfg = new Configuration();
        var x = Exclusive(cfg, "打本", "A", "B");
        GroupPlanner.SwitchExclusive(cfg, x.Id);

        var again = GroupPlanner.SwitchExclusive(cfg, x.Id);
        ExpectChanges("再次切换到当前情景：成员不产生任何变更", again);
    }

    private static void TestImportFromCollections()
    {
        var cfg = new Configuration();
        var installed = new HashSet<string>(new[] { "A", "B", "C", "D" }, StringComparer.Ordinal);

        var sources = new List<ImportSource>
        {
            new("打本", new[] { "A", "B", "A", "Missing1" }),
            new("空合集", Array.Empty<string>()),
            new("全未安装", new[] { "Ghost1", "Ghost2" }),
            new("  ", new[] { "C" }),
        };

        var (created, outcomes) = GroupPlanner.ImportFromCollections(cfg, sources, installed);

        Check("导入：成功创建一个/空名与无成员按规则跳过", created.Count == 2);
        var first = created[0];
        Check("导入：名称与成员正确（去重、过滤未安装）", first.Name == "打本" && first.Plugins.SequenceEqual(new[] { "A", "B" }));
        Check("导入：导入为情景模式且默认未激活", first.Type == GroupType.Exclusive && !first.Enabled && cfg.ActiveExclusiveId == null);
        Check("导入：空来源被跳过并说明原因", outcomes[1].CreatedGroupId == null && outcomes[1].Message.Contains("没有启用的插件"));
        Check("导入：全未安装的来源被跳过并说明原因", outcomes[2].CreatedGroupId == null && outcomes[2].Message.Contains("未安装"));
        Check("导入：空名称来源使用默认名", created[1].Name == "导入的集合" && created[1].Type == GroupType.Exclusive);
        Check("导入：结果说明包含数量和忽略项", outcomes[0].ImportedCount == 2 && outcomes[0].IgnoredCount == 1 && outcomes[0].Message.Contains("忽略未安装 1 个"));

        // 不过滤（installed == null）时全部保留
        var cfg2 = new Configuration();
        var (created2, _) = GroupPlanner.ImportFromCollections(cfg2, new[] { new ImportSource("导入", new[] { "A", "X" }) });
        Check("导入：不传已安装集合时不过滤成员", created2.Count == 1 && created2[0].Plugins.SequenceEqual(new[] { "A", "X" }) && created2[0].Type == GroupType.Exclusive && !created2[0].Enabled);

        // 名称重名
        var cfg3 = new Configuration();
        Exclusive(cfg3, "打本", "Z");
        var (created3, _) = GroupPlanner.ImportFromCollections(cfg3, new[] { new ImportSource("打本", new[] { "A" }) });
        Check("导入：重名时追加 (2)", created3.Count == 1 && created3[0].Name == "打本 (2)");
    }

    private static void TestImportNameConflicts()
    {
        var cfg = new Configuration();
        var longName = new string('长', 30);
        var sources = new[]
        {
            new ImportSource(longName, new[] { "A" }),
            new ImportSource(longName, new[] { "B" }),
            new ImportSource(longName, new[] { "C" }),
        };

        var (created, _) = GroupPlanner.ImportFromCollections(cfg, sources);
        Check("导入：超长名称截断到上限", created.Count == 3 && created.All(g => g.Name.Length <= GroupPlanner.MaxGroupNameLength));
        Check("导入：超长同名依次追加后缀", created[1].Name.EndsWith(" (2)") && created[2].Name.EndsWith(" (3)"));
        Check("导入：生成名称全部合法且互不相同",
            created.Select(g => g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 3
            && created.All(g => GroupPlanner.ValidateGroupName(cfg, g.Name, g.Id) == null));
    }

    private static void TestFavorites()
    {
        var cfg = new Configuration();

        ExpectChanges("收藏夹：加入成功且不产生运行时变更", GroupPlanner.AddFavorite(cfg, "F"));
        Check("收藏夹：加入后可查询归属", GroupPlanner.IsFavorite(cfg, "F") && !GroupPlanner.IsFavorite(cfg, "G"));
        Check("收藏夹：重复加入不产生变更且不重复", GroupPlanner.AddFavorite(cfg, "F").Count == 0 && cfg.Favorites.Count == 1);
        Check("收藏夹：空白名称不加入", GroupPlanner.AddFavorite(cfg, "  ").Count == 0 && GroupPlanner.AddFavorite(cfg, "").Count == 0);

        // 收藏夹不参与集合规则：不算“已分组”、不锁定、不进入重新应用与切换清扫。
        var x = Exclusive(cfg, "情景A", "A");
        var y = Exclusive(cfg, "情景B", "B");
        Check("收藏夹：不算已分组、不锁定、不被规则要求开启",
            !GroupPlanner.IsManaged(cfg, "F") && !GroupPlanner.IsLockedOn(cfg, "F", out _) && !GroupPlanner.IsWantedByGroups(cfg, "F"));
        // 此时仅 A、B 是集合成员（未激活情景 → 目标关闭）；仅收藏的 F 不应出现在变更里。
        ExpectChanges("收藏夹：重新应用不包含仅收藏的插件（仅集合成员 -A -B）", GroupPlanner.Reapply(cfg), "-A", "-B");
        GroupPlanner.SwitchExclusive(cfg, x.Id);
        ExpectChanges("收藏夹：切换情景不触碰仅收藏的插件", GroupPlanner.SwitchExclusive(cfg, y.Id), "-A", "+B");
        Check("收藏夹：移出返回 true，再移出返回 false", GroupPlanner.RemoveFavorite(cfg, "F") && !GroupPlanner.RemoveFavorite(cfg, "F") && cfg.Favorites.Count == 0);

        // 收藏插件与常驻/情景的关系：被常驻或当前情景持有时禁止关闭；解除持有后可自由开关（收藏夹本身不锁）。
        GroupPlanner.AddFavorite(cfg, "A");
        Check("收藏夹：仅收藏（未分组）可手动关闭", GroupPlanner.CanManuallyDisable(cfg, "A", out _));
        ExpectChanges("常驻：设为常驻 A", GroupPlanner.AddPersistent(cfg, "A"), "+A");
        Check("收藏夹：同时为常驻时禁止关闭并给出原因",
            !GroupPlanner.CanManuallyDisable(cfg, "A", out var reasonFav) && reasonFav.Contains("常驻"));
        Check("收藏夹：被常驻锁定后手动关闭被拒绝", CatchManualOff(cfg, "A"));
        var removedPersistent = GroupPlanner.RemovePersistent(cfg, "A");
        Check("收藏夹：移除常驻后再无规则持有（当前情景 Y 不含 A）", !GroupPlanner.IsLockedOn(cfg, "A", out _));
        ExpectChanges("收藏夹：移除常驻只按规则关闭该插件", removedPersistent, "-A");
        ExpectChanges("收藏夹：解除锁定后允许自由开启", GroupPlanner.ManualToggle(cfg, "A", true), "+A");
        Check("收藏夹：解除锁定后允许再关闭", GroupPlanner.CanManuallyDisable(cfg, "A", out _));

        // Normalize 清理脏数据
        var dirty = new Configuration { Favorites = null! };
        dirty.Normalize();
        Check("Normalize：Favorites 为 null 时补齐空列表", dirty.Favorites != null && dirty.Favorites.Count == 0);
        dirty.Favorites = new List<string> { "A", "A", " ", "B" };
        dirty.Normalize();
        Check("Normalize：Favorites 去重去空", dirty.Favorites.SequenceEqual(new[] { "A", "B" }));
    }

    private static void TestFavoritePersistentExclusive()
    {
        // 常驻 → 收藏夹：加入收藏夹自动移出常驻；未被当前情景持有时同时关闭。
        var cfg = new Configuration();
        ExpectChanges("互斥：设为常驻 A", GroupPlanner.AddPersistent(cfg, "A"), "+A");
        ExpectChanges("互斥：常驻 A 加入收藏夹 → 自动移出常驻并关闭", GroupPlanner.AddFavorite(cfg, "A"), "-A");
        Check("互斥：加入收藏夹后不再是常驻、已是收藏", GroupPlanner.IsFavorite(cfg, "A") && !GroupPlanner.IsPersistent(cfg, "A"));

        // 收藏夹 → 常驻：设为常驻自动移出收藏夹并立即开启。
        var cfg2 = new Configuration();
        ExpectChanges("互斥：收藏夹 B 加入不产生变更", GroupPlanner.AddFavorite(cfg2, "B"));
        ExpectChanges("互斥：收藏夹 B 设为常驻 → 自动移出收藏夹并开启", GroupPlanner.AddPersistent(cfg2, "B"), "+B");
        Check("互斥：设为常驻后不再在收藏夹、已是常驻", GroupPlanner.IsPersistent(cfg2, "B") && !GroupPlanner.IsFavorite(cfg2, "B"));

        // 当前情景持有时：常驻 → 收藏夹只解除常驻，不关闭（仍由当前情景锁定）。
        var cfg3 = new Configuration();
        GroupPlanner.AddPersistent(cfg3, "C");
        var ex = Exclusive(cfg3, "情景", "C");
        GroupPlanner.SwitchExclusive(cfg3, ex.Id);
        ExpectChanges("互斥：当前情景持有的常驻加入收藏夹 → 移出常驻但不关闭", GroupPlanner.AddFavorite(cfg3, "C"));
        Check("互斥：C 加入收藏夹且仍被当前情景锁定",
            GroupPlanner.IsFavorite(cfg3, "C") && !GroupPlanner.IsPersistent(cfg3, "C")
            && GroupPlanner.IsLockedOn(cfg3, "C", out var holders3) && holders3.All(h => h.Contains("当前情景模式")));

        // Normalize 清理重叠：常驻优先。
        var dirty = new Configuration
        {
            PersistentPlugins = new List<string> { "A" },
            Favorites = new List<string> { "A", "B" },
        };
        dirty.Normalize();
        Check("Normalize：常驻与收藏夹重叠时以常驻优先（收藏夹移除 A，保留 B）",
            dirty.PersistentPlugins.SequenceEqual(new[] { "A" }) && dirty.Favorites.SequenceEqual(new[] { "B" }));
    }

    private static void TestFavoriteMove()
    {
        var cfg = new Configuration();
        foreach (var name in new[] { "A", "B", "C", "D" })
            GroupPlanner.AddFavorite(cfg, name);

        Check("收藏夹排序：向后拖（A 拖到 C）得到 [B, C, A, D]", GroupPlanner.MoveFavorite(cfg, "A", "C") && cfg.Favorites.SequenceEqual(new[] { "B", "C", "A", "D" }));
        Check("收藏夹排序：向前拖（D 拖到 B）得到 [D, B, C, A]", GroupPlanner.MoveFavorite(cfg, "D", "B") && cfg.Favorites.SequenceEqual(new[] { "D", "B", "C", "A" }));
        Check("收藏夹排序：拖到自身返回 false 且顺序不变", !GroupPlanner.MoveFavorite(cfg, "B", "B") && cfg.Favorites.SequenceEqual(new[] { "D", "B", "C", "A" }));
        Check("收藏夹排序：不存在的名称返回 false 且顺序不变",
            !GroupPlanner.MoveFavorite(cfg, "X", "B") && !GroupPlanner.MoveFavorite(cfg, "B", "X")
            && cfg.Favorites.SequenceEqual(new[] { "D", "B", "C", "A" }));
        Check("收藏夹排序：相邻后移（D 拖到相邻的 B）得到 [B, D, C, A]", GroupPlanner.MoveFavorite(cfg, "D", "B") && cfg.Favorites.SequenceEqual(new[] { "B", "D", "C", "A" }));
        Check("收藏夹排序：相邻前移（A 拖到相邻的 C）得到 [B, D, A, C]", GroupPlanner.MoveFavorite(cfg, "A", "C") && cfg.Favorites.SequenceEqual(new[] { "B", "D", "A", "C" }));
    }

    private static void TestFavoriteNameDisplay()
    {
        Check("名称显示：固定宽度为 8 个汉字", FavoriteNameDisplay.MaxFullWidthCharacters == 8);
        Check("名称显示：英文名识别", FavoriteNameDisplay.IsEnglishName("AutoRetainer") && FavoriteNameDisplay.IsEnglishName("auto retainer v2"));
        Check("名称显示：中文/中英混合/空不算英文名",
            !FavoriteNameDisplay.IsEnglishName("自动交易") && !FavoriteNameDisplay.IsEnglishName("Auto 交易")
            && !FavoriteNameDisplay.IsEnglishName("") && !FavoriteNameDisplay.IsEnglishName(null));
        Check("名称显示：驼峰单词取大写字母并以点分隔（AutoRetainer → A.R）", FavoriteNameDisplay.AbbreviateEnglish("AutoRetainer") == "A.R");
        Check("名称显示：驼峰多段以点分隔（SomethingLongName → S.L.N）", FavoriteNameDisplay.AbbreviateEnglish("SomethingLongName") == "S.L.N");
        Check("名称显示：驼峰缩写示例（RotationSolverReborn → R.S.R）", FavoriteNameDisplay.AbbreviateEnglish("RotationSolverReborn") == "R.S.R");
        Check("名称显示：空格分词（Auto Retainer → A.R）", FavoriteNameDisplay.AbbreviateEnglish("Auto Retainer") == "A.R");
        Check("名称显示：下划线分词+小写词（auto_retainer_plus → A.R.P）", FavoriteNameDisplay.AbbreviateEnglish("auto_retainer_plus") == "A.R.P");
        Check("名称显示：连字符分词（vnavmesh-helper → V.H）", FavoriteNameDisplay.AbbreviateEnglish("vnavmesh-helper") == "V.H");
        Check("名称显示：单个全小写单词退回首字母大写（vnavmesh → V）", FavoriteNameDisplay.AbbreviateEnglish("vnavmesh") == "V");
        Check("名称显示：只有首字母大写且无 camel（Penumbra → P）", FavoriteNameDisplay.AbbreviateEnglish("Penumbra") == "P");
        Check("名称显示：连续大写缩写整体保留（EdgeTTS.Dalamud → E.TTS.D）", FavoriteNameDisplay.AbbreviateEnglish("EdgeTTS.Dalamud") == "E.TTS.D");
        Check("名称显示：驼峰中的连续大写缩写（EdgeTTS → E.TTS、HTTPRequest → HTTP.R）",
            FavoriteNameDisplay.AbbreviateEnglish("EdgeTTS") == "E.TTS"
            && FavoriteNameDisplay.AbbreviateEnglish("HTTPRequest") == "HTTP.R");
        Check("名称显示：所有格 's 不计入缩写（Rikuduo's Gadget → R.G）",
            FavoriteNameDisplay.AbbreviateEnglish("Rikuduo's Gadget") == "R.G"
            && FavoriteNameDisplay.AbbreviateEnglish("Rikuduo\u2019s Gadget") == "R.G");
        Check("名称显示：无字母数字时原样返回", FavoriteNameDisplay.AbbreviateEnglish("!!!") == "!!!");
    }

    private static void TestScenarioNameDisplay()
    {
        Check("情景按钮名称：上限 6 个字符、超限保留 4 个",
            ScenarioNameDisplay.MaxCharacters == 6 && ScenarioNameDisplay.KeepCharacters == 4);
        Check("情景按钮名称：6 个汉字完整显示", ScenarioNameDisplay.Format("生产采集新月") == "生产采集新月");
        Check("情景按钮名称：4 个汉字完整显示", ScenarioNameDisplay.Format("宇宙探索") == "宇宙探索");
        Check("情景按钮名称：7 个汉字显示前 4 个 + ...", ScenarioNameDisplay.Format("一二三四五六七") == "一二三四...");
        Check("情景按钮名称：12 个汉字同样只留前 4 个 + ...", ScenarioNameDisplay.Format("一二三四五六七八九十十一") == "一二三四...");
        Check("情景按钮名称：6 个英文字符不截断（AutoXX → AutoXX）", ScenarioNameDisplay.Format("AutoXX") == "AutoXX");
        Check("情景按钮名称：7 个英文字符截断（ABCDEFG → ABCD...）", ScenarioNameDisplay.Format("ABCDEFG") == "ABCD...");
        Check("情景按钮名称：空名返回空串", ScenarioNameDisplay.Format("") == "" && ScenarioNameDisplay.Format(null) == "");
    }

    private static void TestGroupPluginOrder()
    {
        var cfg = new Configuration();
        var g = Exclusive(cfg, "顺序测试", "A", "B", "C");
        Check("成员拖动排序：向后拖（A 拖到 C 上 → 插到 C 之后）B,C,A",
            GroupPlanner.MoveGroupPluginTo(cfg, g.Id, "A", "C") && string.Join(",", g.Plugins) == "B,C,A");
        Check("成员拖动排序：向前拖（C 拖到 B 上 → 插到 B 之前）C,B,A",
            GroupPlanner.MoveGroupPluginTo(cfg, g.Id, "C", "B") && string.Join(",", g.Plugins) == "C,B,A");
        Check("成员拖动排序：末位拖到首位（A 拖到 C 上）A,C,B",
            GroupPlanner.MoveGroupPluginTo(cfg, g.Id, "A", "C") && string.Join(",", g.Plugins) == "A,C,B");
        Check("成员拖动排序：拖到自身或不存在成员不改顺序",
            !GroupPlanner.MoveGroupPluginTo(cfg, g.Id, "C", "C")
            && !GroupPlanner.MoveGroupPluginTo(cfg, g.Id, "Z", "B")
            && !GroupPlanner.MoveGroupPluginTo(cfg, g.Id, "B", "Z")
            && string.Join(",", g.Plugins) == "A,C,B");
    }

    private static void TestGroupOrder()
    {
        var cfg = new Configuration();
        var a = Exclusive(cfg, "排序A", "A");
        var b = Exclusive(cfg, "排序B", "B");
        var c = Exclusive(cfg, "排序C", "C");
        Check("情景排序：向后拖（A 拖到 B 上）B,A,C",
            GroupPlanner.MoveGroupTo(cfg, a.Id, b.Id)
            && string.Join(",", cfg.Groups.Select(g => g.Name)) == "排序B,排序A,排序C");
        Check("情景排序：向前拖（C 拖到 A 上）B,C,A",
            GroupPlanner.MoveGroupTo(cfg, c.Id, a.Id)
            && string.Join(",", cfg.Groups.Select(g => g.Name)) == "排序B,排序C,排序A");
        Check("情景排序：拖到自身或不存在的 Id 不变",
            !GroupPlanner.MoveGroupTo(cfg, a.Id, a.Id)
            && !GroupPlanner.MoveGroupTo(cfg, "missing", a.Id)
            && string.Join(",", cfg.Groups.Select(g => g.Name)) == "排序B,排序C,排序A");
    }

    private static bool CatchManualOff(Configuration cfg, string internalName)
    {
        try
        {
            GroupPlanner.ManualToggle(cfg, internalName, false);
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    // ==================== 辅助 ====================

    private static PluginGroup Exclusive(Configuration cfg, string name, params string[] plugins)
    {
        var g = GroupPlanner.CreateGroup(cfg, name, GroupType.Exclusive);
        g.Plugins.AddRange(plugins);
        return g;
    }

    private static string Describe(IEnumerable<PluginChange> changes) =>
        string.Join(" ", changes
            .OrderBy(c => c.InternalName, StringComparer.Ordinal)
            .Select(c => (c.Enable ? "+" : "-") + c.InternalName));

    private static void ExpectChanges(string title, List<PluginChange>? actual, params string[] expected)
    {
        var actualText = actual == null ? "<null>" : Describe(actual);
        var expectedText = string.Join(" ", expected);
        Check($"{title}（期望 [{expectedText}]，实际 [{actualText}]）", actual != null && actualText == expectedText);
    }

    private static void Check(string title, bool condition = true)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine($"[PASS] {title}");
        }
        else
        {
            _failed++;
            Console.WriteLine($"[FAIL] {title}");
        }
    }
}
