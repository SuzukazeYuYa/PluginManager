using Dalamud.Plugin.Internal.Types.Manifest;

namespace PluginManager.Runtime;

/// <summary>与 Dalamud 运行时 PluginState 枚举同名的插件运行状态。</summary>
internal enum PluginRunState
{
    Unloaded = 0,
    UnloadError = 1,
    Unloading = 2,
    Loaded = 3,
    LoadError = 4,
    Loading = 5,
    DependencyResolutionFailed = 6,
}

internal enum ApplyOutcome
{
    /// <summary>执行了加载或卸载。</summary>
    Applied,

    /// <summary>插件已处于目标状态，只补记了持久化的开关状态或什么也不用做。</summary>
    Unchanged,

    /// <summary>加载/卸载失败，或插件处于失败状态无法操作。</summary>
    Failed,

    /// <summary>插件正被其他操作占用，本次跳过。</summary>
    Busy,

    /// <summary>插件未安装，跳过。</summary>
    Skipped,
}

internal readonly record struct ApplyResult(ApplyOutcome Outcome, string Message);

/// <summary>
/// 扫描结果里的一条已安装插件快照（界面只读取快照，不直接接触 Dalamud 内部对象）。
/// </summary>
internal sealed class PluginEntry
{
    public Guid WorkingPluginId { get; init; }

    public string InternalName { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public string Author { get; init; } = string.Empty;

    /// <summary>当前是否处于运行中（State == Loaded）。</summary>
    public bool IsLoaded { get; init; }

    /// <summary>Dalamud 持久化的开关状态（开启/关闭），跨重启保留。</summary>
    public bool WantEnabled { get; init; }

    public bool IsDev { get; init; }

    public bool IsTesting { get; init; }

    public bool IsOutdated { get; init; }

    public bool IsBanned { get; init; }

    public bool IsOrphaned { get; init; }

    public bool IsDecommissioned { get; init; }

    /// <summary>是否允许 Dalamud 自动加载（未过时、未封禁、非孤立/下架等）。</summary>
    public bool Applicable { get; init; }

    public PluginRunState State { get; init; }

    /// <summary>是否为管理器自身（本插件不能被自己关闭）。</summary>
    public bool IsSelf { get; init; }

    /// <summary>插件清单（取简介、图标地址等展示信息）。</summary>
    public IPluginManifest? Manifest { get; init; }

    /// <summary>Dalamud 内部的 LocalPlugin 对象，仅供向原生图标缓存查询图标使用，不缓存到别处。</summary>
    public object? SourcePlugin { get; init; }

    /// <summary>开关勾选状态：运行中或持久化为开启都算开启。</summary>
    public bool IsChecked => IsLoaded || WantEnabled;

    public bool IsBusyState => State is PluginRunState.Loading or PluginRunState.Unloading;

    public bool IsErrorState => State is PluginRunState.LoadError or PluginRunState.UnloadError or PluginRunState.DependencyResolutionFailed;
}
