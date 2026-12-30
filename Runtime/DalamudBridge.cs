using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin;
using Dalamud.Plugin.Internal.Types.Manifest;
using PluginManager.Core;

namespace PluginManager.Runtime;

/// <summary>
/// 通过反射访问 Dalamud 内部服务（PluginManager / ProfileManager）。
///
/// 为什么需要反射：公开的 <see cref="IDalamudPluginInterface.InstalledPlugins"/> 只提供只读信息，
/// 开启/关闭插件以及持久化开关状态的接口只在内部服务上。这里与 Dalamud 官方 /xlenableplugin、/xldisableplugin
/// 命令走同一条路径：
///   - 开启：先持久化开启状态（ProfileManager.SetPluginEnabledStateAsync，apply=false），
///           再 ApplyPluginRunningStateAsync(enable=true)；若因忙碌未执行且此前并未开启，则回滚持久化状态。
///   - 关闭：先 ApplyPluginRunningStateAsync(enable=false)，成功后再持久化关闭状态。
/// 所有反射成员在构造时一次性解析并缓存；运行时结构不匹配会立刻抛出带类型/成员名的异常。
/// </summary>
internal sealed class DalamudBridge
{
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly object _pluginManager;
    private readonly object _profileManager;

    private readonly PropertyInfo _pInstalledPlugins;
    private readonly MethodInfo _mApplyRunningState;
    private readonly MethodInfo _mSetPluginEnabledState;
    private readonly MethodInfo _mGetWantStateFast;

    // LocalPlugin（内含 LocalDevPlugin）成员
    private readonly PropertyInfo _pWorkingPluginId;
    private readonly PropertyInfo _pInternalName;
    private readonly PropertyInfo _pName;
    private readonly PropertyInfo _pIsLoaded;
    private readonly PropertyInfo _pState;
    private readonly PropertyInfo _pVersion;
    private readonly PropertyInfo _pIsDev;
    private readonly PropertyInfo _pIsOutdated;
    private readonly PropertyInfo _pIsBanned;
    private readonly PropertyInfo _pIsOrphaned;
    private readonly PropertyInfo _pIsDecommissioned;
    private readonly PropertyInfo _pIsTesting;
    private readonly PropertyInfo _pApplicableForAutomaticLoads;
    private readonly PropertyInfo _pManifest;
    private readonly PropertyInfo _pDllFile;

    // 图标缓存（Dalamud.Interface.Internal.Windows.PluginImageCache）：装饰性功能，解析失败只降级为不显示图标。
    private object? _imageCache;
    private MethodInfo? _mTryGetIcon; // 旧重载 TryGetIcon(LocalPlugin, IPluginManifest, out ...)
    private MethodInfo? _mTryGetIconSource; // 新重载 TryGetIcon(ref PluginImageSource, out ...)
    private ConstructorInfo? _cPluginImageSource;
    private PropertyInfo? _pDefaultIcon;
    private readonly Dictionary<string, long> _iconRetryAfter = new(StringComparer.Ordinal);
    private readonly object _iconLock = new();

    // 卫月原生合集（ProfileManager.Profiles）：用于「从插件合集导入」，解析失败只禁用导入功能。
    private PropertyInfo? _pNativeProfiles;
    private PropertyInfo? _pProfileName;
    private PropertyInfo? _pProfilePlugins;
    private PropertyInfo? _pProfileEntryInternalName;
    private PropertyInfo? _pProfileEntryIsEnabled;

    /// <summary>是否可读取卫月原生合集。</summary>
    public bool ImportAvailable { get; private set; }

    /// <summary>不可读取原生合集时的原因。</summary>
    public string? ImportUnavailableReason { get; private set; }

    public DalamudBridge()
    {
        var asm = typeof(IDalamudPluginInterface).Assembly;

        var pluginManagerType = RequireType(asm, "Dalamud.Plugin.Internal.PluginManager");
        var profileManagerType = RequireType(asm, "Dalamud.Plugin.Internal.Profiles.ProfileManager");

        _pluginManager = GetRequiredService(asm, pluginManagerType);
        _profileManager = GetRequiredService(asm, profileManagerType);

        _pInstalledPlugins = RequireProperty(pluginManagerType, "InstalledPlugins");

        // 该方法的签名：Task<bool> ApplyPluginRunningStateAsync(LocalPlugin plugin, bool enable, PluginLoadReason reason,
        //     OperationHandle? handle = null, Guid? batchId = null, CancellationToken cancellationToken = default)
        _mApplyRunningState = RequireMethod(
            pluginManagerType,
            "ApplyPluginRunningStateAsync",
            typeof(Task<bool>),
            null, // LocalPlugin（内部类型）
            typeof(bool),
            typeof(PluginLoadReason),
            null, // PluginOperationTracker.OperationHandle?
            typeof(Guid?),
            typeof(CancellationToken));

        // Task SetPluginEnabledStateAsync(Guid workingPluginId, string? internalName, bool enabled, bool apply = false)
        _mSetPluginEnabledState = RequireMethod(
            profileManagerType,
            "SetPluginEnabledStateAsync",
            typeof(Task),
            typeof(Guid),
            typeof(string),
            typeof(bool),
            typeof(bool));

        // bool GetWantStateFast(Guid workingPluginId)
        _mGetWantStateFast = RequireMethod(profileManagerType, "GetWantStateFast", typeof(bool), typeof(Guid));

        var localPluginType = RequireType(asm, "Dalamud.Plugin.Internal.Types.LocalPlugin");
        _pWorkingPluginId = RequireProperty(localPluginType, "EffectiveWorkingPluginId");
        _pInternalName = RequireProperty(localPluginType, "InternalName");
        _pName = RequireProperty(localPluginType, "Name");
        _pIsLoaded = RequireProperty(localPluginType, "IsLoaded");
        _pState = RequireProperty(localPluginType, "State");
        _pVersion = RequireProperty(localPluginType, "EffectiveVersion");
        _pIsDev = RequireProperty(localPluginType, "IsDev");
        _pIsOutdated = RequireProperty(localPluginType, "IsOutdated");
        _pIsBanned = RequireProperty(localPluginType, "IsBanned");
        _pIsOrphaned = RequireProperty(localPluginType, "IsOrphaned");
        _pIsDecommissioned = RequireProperty(localPluginType, "IsDecommissioned");
        _pIsTesting = RequireProperty(localPluginType, "IsTesting");
        _pApplicableForAutomaticLoads = RequireProperty(localPluginType, "ApplicableForAutomaticLoads");
        _pManifest = RequireProperty(localPluginType, "Manifest");
        _pDllFile = RequireProperty(localPluginType, "DllFile");

        InitIconSupport(asm, localPluginType);
        InitImportSupport(profileManagerType);
    }

    /// <summary>
    /// 读取卫月原生「合集」快照：每个合集只取其中处于启用状态的插件内部名（是否已安装由调用方过滤）。
    /// 读取失败会抛出异常，由调用方转成界面提示。
    /// </summary>
    public List<ImportSource> ReadNativeCollections()
    {
        var result = new List<ImportSource>();
        if (!ImportAvailable || _pNativeProfiles == null)
            return result;

        var profiles = _pNativeProfiles.GetValue(_profileManager) as IEnumerable;
        if (profiles == null)
            return result;

        foreach (var profile in profiles)
        {
            if (profile == null)
                continue;

            var name = (_pProfileName!.GetValue(profile) as string)?.Trim() ?? string.Empty;
            var enabled = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            if (_pProfilePlugins!.GetValue(profile) is IEnumerable entries)
            {
                foreach (var entry in entries)
                {
                    if (entry == null)
                        continue;
                    if (!(bool)_pProfileEntryIsEnabled!.GetValue(entry)!)
                        continue;

                    var internalName = _pProfileEntryInternalName!.GetValue(entry) as string;
                    if (!string.IsNullOrWhiteSpace(internalName) && seen.Add(internalName!))
                        enabled.Add(internalName!);
                }
            }

            result.Add(new ImportSource(name.Length == 0 ? "未命名合集" : name, enabled));
        }

        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }

    private void InitImportSupport(Type profileManagerType)
    {
        try
        {
            _pNativeProfiles = RequireProperty(profileManagerType, "Profiles");

            var profilesPropertyType = _pNativeProfiles.PropertyType;
            var profileType = profilesPropertyType.IsGenericType
                ? profilesPropertyType.GetGenericArguments().FirstOrDefault()
                : null;
            if (profileType == null)
                throw new MissingMemberException(profilesPropertyType.FullName, "IReadOnlyList<T> 元素类型");

            _pProfileName = RequireProperty(profileType, "Name");
            _pProfilePlugins = RequireProperty(profileType, "Plugins");

            var pluginsPropertyType = _pProfilePlugins.PropertyType;
            var entryType = pluginsPropertyType.IsGenericType
                ? pluginsPropertyType.GetGenericArguments().FirstOrDefault()
                : pluginsPropertyType.GetElementType();
            if (entryType == null)
                throw new MissingMemberException(pluginsPropertyType.FullName, "IEnumerable<T> 元素类型");

            _pProfileEntryInternalName = RequireProperty(entryType, "InternalName");
            _pProfileEntryIsEnabled = RequireProperty(entryType, "IsEnabled");
            ImportAvailable = true;
        }
        catch (Exception ex)
        {
            ImportAvailable = false;
            ImportUnavailableReason = ex.GetBaseException().Message;
            _pNativeProfiles = null;
        }
    }

    /// <summary>原生插件图标缓存是否可用（默认图标 / 按清单下载或读取本地图标）。</summary>
    public bool IconAvailable => _imageCache != null && (_mTryGetIcon != null || _mTryGetIconSource != null);

    /// <summary>取 Dalamud 原生默认插件图标；图标支持不可用时返回 null。</summary>
    public IDalamudTextureWrap? GetDefaultIcon()
    {
        if (_imageCache == null || _pDefaultIcon == null)
            return null;

        try
        {
            return _pDefaultIcon.GetValue(_imageCache) as IDalamudTextureWrap;
        }
        catch (TargetInvocationException)
        {
            return null;
        }
    }

    /// <summary>
    /// 取插件图标，与卫月原生插件列表共用同一份 PluginImageCache 缓存。
    /// 优先通过 PluginImageSource 显式传入插件安装目录，让所有带本地 images/icon.png 的插件（不只是开发插件）都能显示本地图标；
    /// 没有本地图标时按清单 IconUrl 下载。旧重载仅作为兼容回退。
    /// 首次请求可能在后台下载，未就绪期间返回 null，由界面回退到默认图标。
    /// </summary>
    public IDalamudTextureWrap? TryGetPluginIcon(PluginEntry entry)
    {
        if (_imageCache == null || (_mTryGetIcon == null && _mTryGetIconSource == null)
            || entry.SourcePlugin == null || entry.Manifest == null)
            return null;

        var now = Environment.TickCount64;
        lock (_iconLock)
        {
            if (_iconRetryAfter.TryGetValue(entry.InternalName, out var retryAt) && now < retryAt)
                return null;
        }

        var manifest = entry.Manifest;
        string? pluginDirectory = null;
        try
        {
            if (_pDllFile.GetValue(entry.SourcePlugin) is FileInfo dllFile && dllFile.Directory != null)
                pluginDirectory = dllFile.DirectoryName;
        }
        catch (Exception)
        {
            pluginDirectory = null;
        }

        IDalamudTextureWrap? texture = null;

        // 1) 原始流程：走 Dalamud 旧重载 TryGetIcon(LocalPlugin, IPluginManifest, ...)（清单 IconUrl / DIP17 / 原生缓存）。
        if (_mTryGetIcon != null)
        {
            try
            {
                var args = new object?[] { entry.SourcePlugin, manifest, null, null };
                _mTryGetIcon.Invoke(_imageCache, args);
                texture = args[2] as IDalamudTextureWrap;
            }
            catch (Exception)
            {
                // 图标只是展示增强，任何失败都不应影响列表与开关功能，按冷却时间静默重试。
                texture = null;
            }
        }

        // 2) 原始流程没取到（清单没有远程图标或下载丢失）时，本地安装目录 images/icon.png 兜底。
        //    兜底使用独立的 CacheKey 且不传远程字段，避免与原始流程的缓存/重试状态互相干扰。
        if (texture == null && _mTryGetIconSource != null && _cPluginImageSource != null && !string.IsNullOrEmpty(pluginDirectory))
        {
            try
            {
                var cacheKey = ((Guid)_pWorkingPluginId.GetValue(entry.SourcePlugin)!).ToString() + ":local";
                var source = _cPluginImageSource.Invoke(new object?[]
                {
                    cacheKey,
                    manifest.InternalName,
                    null,
                    null,
                    null,
                    pluginDirectory,
                });
                var sourceArgs = new object?[] { source, null, null };
                _mTryGetIconSource.Invoke(_imageCache, sourceArgs);
                texture = sourceArgs[1] as IDalamudTextureWrap;
            }
            catch (Exception)
            {
                texture = null;
            }
        }

        var hasLocalIcon = false;
        if (!string.IsNullOrEmpty(pluginDirectory))
        {
            try
            {
                hasLocalIcon = File.Exists(Path.Combine(pluginDirectory, "images", "icon.png"));
            }
            catch (Exception)
            {
                hasLocalIcon = false;
            }
        }

        lock (_iconLock)
        {
            if (texture != null)
            {
                _iconRetryAfter.Remove(entry.InternalName);
            }
            else
            {
                // 既没有远程图标来源也没有本地 images/icon.png 的以后不必再试（界面显示问号占位）；其余可能正在下载，1.5 秒后再查。
                var hasSource = entry.IsDev
                                || !string.IsNullOrEmpty(manifest.IconUrl)
                                || !string.IsNullOrEmpty(manifest.Dip17Channel)
                                || hasLocalIcon;
                _iconRetryAfter[entry.InternalName] = hasSource ? now + 1500 : long.MaxValue;
            }
        }

        return texture;
    }

    private void InitIconSupport(Assembly asm, Type localPluginType)
    {
        try
        {
            var cacheType = asm.GetType("Dalamud.Interface.Internal.Windows.PluginImageCache", throwOnError: false);
            if (cacheType == null)
                return;

            var service = GetRequiredService(asm, cacheType);

            // 旧重载：bool TryGetIcon(LocalPlugin plugin, IPluginManifest manifest, out IDalamudTextureWrap? iconTexture, out DateTime? loadedSince)
            // 新重载：bool TryGetIcon(ref PluginImageSource source, out IDalamudTextureWrap? iconTexture, out DateTime? loadedSince)
            MethodInfo? legacyTryGetIcon = null;
            MethodInfo? sourceTryGetIcon = null;
            var imageSourceType = asm.GetType("Dalamud.Interface.Internal.Windows.PluginImageSource", throwOnError: false);

            foreach (var method in cacheType.GetMethods(InstanceFlags))
            {
                if (method.Name != "TryGetIcon")
                    continue;

                var parameters = method.GetParameters();
                if (parameters.Length == 4 && parameters[0].ParameterType == localPluginType)
                {
                    legacyTryGetIcon ??= method;
                }
                else if (parameters.Length == 3 && imageSourceType != null
                         && parameters[0].ParameterType.IsByRef
                         && parameters[0].ParameterType.GetElementType() == imageSourceType)
                {
                    sourceTryGetIcon ??= method;
                }
            }

            if (legacyTryGetIcon == null && sourceTryGetIcon == null)
                return;

            ConstructorInfo? imageSourceCtor = null;
            if (imageSourceType != null)
            {
                foreach (var ctor in imageSourceType.GetConstructors(InstanceFlags))
                {
                    var ctorParams = ctor.GetParameters();
                    if (ctorParams.Length == 6
                        && ctorParams[0].ParameterType == typeof(string)
                        && ctorParams[1].ParameterType == typeof(string)
                        && ctorParams[2].ParameterType == typeof(string)
                        && ctorParams[4].ParameterType == typeof(string)
                        && ctorParams[5].ParameterType == typeof(string))
                    {
                        imageSourceCtor = ctor;
                        break;
                    }
                }
            }

            var defaultIcon = cacheType.GetProperty("DefaultIcon", InstanceFlags);
            if (defaultIcon == null)
                return;

            _imageCache = service;
            _mTryGetIcon = legacyTryGetIcon;
            _mTryGetIconSource = imageSourceCtor != null ? sourceTryGetIcon : null;
            _cPluginImageSource = imageSourceCtor;
            _pDefaultIcon = defaultIcon;
        }
        catch (Exception)
        {
            // 保留 _imageCache 为 null，界面自动降级为占位图标。
        }
    }

    /// <summary>扫描 Dalamud 当前已安装的全部插件（含开发插件），按显示名排序。</summary>
    public List<PluginEntry> ScanPlugins(string selfInternalName)
    {
        var result = new List<PluginEntry>();
        foreach (var plugin in EnumerateInstalled())
        {
            var id = (Guid)_pWorkingPluginId.GetValue(plugin)!;
            var internalName = (string?)_pInternalName.GetValue(plugin) ?? string.Empty;
            var manifest = _pManifest.GetValue(plugin) as IPluginManifest;

            bool wantEnabled;
            try
            {
                wantEnabled = (bool)_mGetWantStateFast.Invoke(_profileManager, new object?[] { id })!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                throw new InvalidOperationException("读取插件开关状态失败：" + ex.InnerException.Message, ex.InnerException);
            }

            result.Add(new PluginEntry
            {
                WorkingPluginId = id,
                InternalName = internalName,
                Name = (string?)_pName.GetValue(plugin) ?? manifest?.Name ?? internalName,
                Version = _pVersion.GetValue(plugin)?.ToString() ?? string.Empty,
                Author = manifest?.Author ?? string.Empty,
                IsLoaded = (bool)_pIsLoaded.GetValue(plugin)!,
                WantEnabled = wantEnabled,
                IsDev = (bool)_pIsDev.GetValue(plugin)!,
                IsTesting = (bool)_pIsTesting.GetValue(plugin)!,
                IsOutdated = (bool)_pIsOutdated.GetValue(plugin)!,
                IsBanned = (bool)_pIsBanned.GetValue(plugin)!,
                IsOrphaned = (bool)_pIsOrphaned.GetValue(plugin)!,
                IsDecommissioned = (bool)_pIsDecommissioned.GetValue(plugin)!,
                Applicable = (bool)_pApplicableForAutomaticLoads.GetValue(plugin)!,
                State = ReadState(plugin),
                IsSelf = string.Equals(internalName, selfInternalName, StringComparison.Ordinal),
                Manifest = manifest,
                SourcePlugin = plugin,
            });
        }

        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }

    /// <summary>把规划器给出的目标状态应用到某个插件。幂等：已处于目标状态的插件不会重复加载/卸载。</summary>
    public async Task<ApplyResult> ApplyChangeAsync(PluginChange change)
    {
        var plugin = FindByInternalName(change.InternalName);
        if (plugin == null)
            return new ApplyResult(ApplyOutcome.Skipped, "未安装，跳过");

        var id = (Guid)_pWorkingPluginId.GetValue(plugin)!;
        var internalName = (string?)_pInternalName.GetValue(plugin) ?? change.InternalName;
        var state = ReadState(plugin);
        var loaded = (bool)_pIsLoaded.GetValue(plugin)!;
        var want = GetWantState(id);

        if (change.Enable)
        {
            if (loaded)
            {
                if (!want)
                    await SetEnabledStateAsync(id, internalName, true).ConfigureAwait(false);
                return new ApplyResult(ApplyOutcome.Unchanged, want ? "已处于开启状态" : "已记录开启状态");
            }

            if (state is PluginRunState.Loading or PluginRunState.Unloading)
                return new ApplyResult(ApplyOutcome.Busy, "正被其他操作处理，稍后重试");

            if (state is PluginRunState.LoadError or PluginRunState.UnloadError or PluginRunState.DependencyResolutionFailed)
            {
                if (!want)
                    await SetEnabledStateAsync(id, internalName, true).ConfigureAwait(false);
                return new ApplyResult(ApplyOutcome.Failed, $"{StateLabel(state)}，无法再次加载，需重载 Dalamud 后再试");
            }

            // 未运行且状态正常：先记开启状态，再加载；忙碌时回滚持久化状态（与官方 /xlenableplugin 一致）。
            var previousWant = want;
            await SetEnabledStateAsync(id, internalName, true).ConfigureAwait(false);
            try
            {
                var applied = await ApplyRunningStateAsync(plugin, true).ConfigureAwait(false);
                if (!applied)
                {
                    if (!previousWant)
                        await SetEnabledStateAsync(id, internalName, false).ConfigureAwait(false);
                    return new ApplyResult(ApplyOutcome.Busy, "正被其他操作占用，稍后重试");
                }

                return new ApplyResult(ApplyOutcome.Applied, "已开启");
            }
            catch (Exception ex)
            {
                return new ApplyResult(ApplyOutcome.Failed, "开启失败：" + DescribeException(ex));
            }
        }
        else
        {
            if (!loaded)
            {
                if (want)
                    await SetEnabledStateAsync(id, internalName, false).ConfigureAwait(false);
                return new ApplyResult(ApplyOutcome.Unchanged, want ? "已记录关闭状态" : "已处于关闭状态");
            }

            if (state is PluginRunState.Loading or PluginRunState.Unloading)
                return new ApplyResult(ApplyOutcome.Busy, "正被其他操作处理，稍后重试");

            try
            {
                var applied = await ApplyRunningStateAsync(plugin, false).ConfigureAwait(false);
                if (!applied)
                    return new ApplyResult(ApplyOutcome.Busy, "正被其他操作占用，稍后重试");

                await SetEnabledStateAsync(id, internalName, false).ConfigureAwait(false);
                return new ApplyResult(ApplyOutcome.Applied, "已关闭");
            }
            catch (Exception ex)
            {
                return new ApplyResult(ApplyOutcome.Failed, "关闭失败：" + DescribeException(ex));
            }
        }
    }

    // ==================== 反射调用封装 ====================

    private IEnumerable<object> EnumerateInstalled()
    {
        var list = _pInstalledPlugins.GetValue(_pluginManager) as IEnumerable
                   ?? throw new InvalidOperationException("PluginManager.InstalledPlugins 返回了非可枚举对象");
        foreach (var item in list)
        {
            if (item != null)
                yield return item;
        }
    }

    /// <summary>按内部名定位插件对象。同名时优先非开发插件（与官方命令按内部名查找的行为一致）。</summary>
    private object? FindByInternalName(string internalName)
    {
        object? devMatch = null;
        foreach (var plugin in EnumerateInstalled())
        {
            var name = (string?)_pInternalName.GetValue(plugin);
            if (!string.Equals(name, internalName, StringComparison.Ordinal))
                continue;

            if (!(bool)_pIsDev.GetValue(plugin)!)
                return plugin;

            devMatch ??= plugin;
        }

        return devMatch;
    }

    private PluginRunState ReadState(object plugin)
    {
        var stateName = _pState.GetValue(plugin)?.ToString();
        return Enum.TryParse<PluginRunState>(stateName, ignoreCase: false, out var state)
            ? state
            : PluginRunState.Unloaded;
    }

    private bool GetWantState(Guid id)
    {
        try
        {
            return (bool)_mGetWantStateFast.Invoke(_profileManager, new object?[] { id })!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw new InvalidOperationException("读取插件开关状态失败：" + ex.InnerException.Message, ex.InnerException);
        }
    }

    private async Task SetEnabledStateAsync(Guid id, string internalName, bool enabled)
    {
        Task task;
        try
        {
            task = (Task)_mSetPluginEnabledState.Invoke(_profileManager, new object?[] { id, internalName, enabled, false })!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw new InvalidOperationException("保存插件开关状态失败：" + ex.InnerException.Message, ex.InnerException);
        }

        await task.ConfigureAwait(false);
    }

    private async Task<bool> ApplyRunningStateAsync(object localPlugin, bool enable)
    {
        Task<bool> task;
        try
        {
            task = (Task<bool>)_mApplyRunningState.Invoke(
                _pluginManager,
                new object?[] { localPlugin, enable, PluginLoadReason.Installer, null, null, CancellationToken.None })!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw ex.InnerException;
        }

        return await task.ConfigureAwait(false);
    }

    private static string DescribeException(Exception ex)
    {
        var root = ex;
        while (root is TargetInvocationException { InnerException: not null } tie)
            root = tie.InnerException!;
        if (root is AggregateException { InnerException: not null } agg)
            root = agg.InnerException!;

        var message = (root.Message ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        return message.Length == 0 ? root.GetType().Name : message;
    }

    private static string StateLabel(PluginRunState state) => state switch
    {
        PluginRunState.LoadError => "上次加载失败",
        PluginRunState.UnloadError => "上次卸载失败",
        PluginRunState.DependencyResolutionFailed => "依赖解析失败",
        _ => state.ToString(),
    };

    // ==================== 反射成员解析 ====================

    private static Type RequireType(Assembly asm, string fullName) =>
        asm.GetType(fullName, throwOnError: false)
        ?? throw new MissingMemberException(asm.GetName().Name, fullName);

    private static object GetRequiredService(Assembly asm, Type serviceType)
    {
        var open = asm.GetType("Dalamud.Service`1", throwOnError: false)
                   ?? throw new MissingMemberException(asm.GetName().Name, "Dalamud.Service`1");
        var closed = open.MakeGenericType(serviceType);
        var get = closed.GetMethod("Get", BindingFlags.Public | BindingFlags.Static)
                  ?? throw new MissingMemberException(closed.FullName, "Get");

        try
        {
            return get.Invoke(null, null)
                   ?? throw new InvalidOperationException($"无法取得 Dalamud 服务 {serviceType.FullName}");
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw new InvalidOperationException($"取得 Dalamud 服务 {serviceType.FullName} 失败：{ex.InnerException.Message}", ex.InnerException);
        }
    }

    private static PropertyInfo RequireProperty(Type type, string name) =>
        type.GetProperty(name, InstanceFlags)
        ?? throw new MissingMemberException(type.FullName, name);

    /// <summary>
    /// 按名字和返回类型查找方法；<paramref name="parameterTypes"/> 中的 null 表示该位置接受任意类型（用于内部类型参数）。
    /// </summary>
    private static MethodInfo RequireMethod(Type type, string name, Type returnType, params Type?[] parameterTypes)
    {
        foreach (var method in type.GetMethods(InstanceFlags))
        {
            if (method.Name != name || method.ReturnType != returnType)
                continue;

            var parameters = method.GetParameters();
            if (parameters.Length != parameterTypes.Length)
                continue;

            var match = true;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameterTypes[i] != null && parameters[i].ParameterType != parameterTypes[i])
                {
                    match = false;
                    break;
                }
            }

            if (match)
                return method;
        }

        var expected = string.Join(", ", parameterTypes.Select(p => p?.Name ?? "*"));
        throw new MissingMemberException(
            type.FullName,
            $"{name}({expected}) -> {returnType.Name}（实际方法签名与预期不符）");
    }
}
