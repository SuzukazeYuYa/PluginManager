using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using PluginManager.Core;

namespace PluginManager.Runtime;

/// <summary>
/// 管理器运行时：扫描插件快照、串行执行分组/开关操作、记录操作日志。
/// 配置修改与规划在 UI 线程完成并立即保存；加载/卸载在后台线程按顺序执行，避免阻塞界面与并发操作冲突。
/// </summary>
internal sealed class PluginManagerController
{
    private readonly Configuration _config;
    private readonly IPluginLog _log;
    private readonly DalamudBridge? _bridge;
    private readonly string _selfInternalName;
    private readonly object _noticeLock = new();
    private readonly Queue<string> _pendingNotices = new();

    private volatile List<PluginEntry> _plugins = new();

    private int _busy;
    private volatile string _statusLine = "就绪";

    public PluginManagerController(IDalamudPluginInterface pi, Configuration config, IPluginLog log)
    {
        _config = config;
        _log = log;
        _selfInternalName = pi.InternalName;

        try
        {
            _bridge = new DalamudBridge();
        }
        catch (Exception ex)
        {
            InitError = "无法连接 Dalamud 内部插件管理服务：" + ex.GetBaseException().Message;
            _log.Error(ex, "[PluginManager] 初始化反射桥接失败");
        }

        if (_bridge != null && !_bridge.IconAvailable)
            _log.Warning("[PluginManager] 未能接入 Dalamud 图标缓存，插件列表将显示占位图标（不影响开关与分组功能）");
    }

    /// <summary>反射桥接初始化失败时的原因；为 null 表示可用。</summary>
    public string? InitError { get; }

    public bool IsAvailable => _bridge != null;

    public bool IsBusy => Volatile.Read(ref _busy) != 0;

    public string StatusLine => _statusLine;

    public string SelfInternalName => _selfInternalName;

    /// <summary>最近一次扫描的插件快照（整体替换，可跨线程读取）。</summary>
    public IReadOnlyList<PluginEntry> Plugins => _plugins;

    /// <summary>插件图标（与卫月原生插件列表共用缓存）；尚未下载或不可用时返回 null。</summary>
    public IDalamudTextureWrap? GetIcon(PluginEntry entry) => _bridge?.TryGetPluginIcon(entry);

    /// <summary>
    /// 打开插件自己的设置界面或主页：优先调用插件 UiBuilder 的 OpenConfig（设置），没有设置界面时再调用 OpenMain（主页）。
    /// 插件未加载、没有提供设置/主页回调或调用失败时返回 false。通过反射访问 LocalPlugin.DalamudInterface.UiBuilder 的公开事件回调
    /// （与卫月原生插件安装器里「插件设置 / 插件主页」按钮使用同一套 UiBuilder.OpenConfig / OpenMain 内部方法）。
    /// </summary>
    public bool TryOpenPluginUi(PluginEntry entry)
    {
        try
        {
            if (entry.SourcePlugin is not { } localPlugin)
                return false;

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var iface = localPlugin.GetType().GetProperty("DalamudInterface", flags)?.GetValue(localPlugin);
            if (iface == null)
                return false;

            var uiBuilder = iface.GetType().GetProperty("LocalUiBuilder", flags)?.GetValue(iface)
                            ?? iface.GetType().GetProperty("UiBuilder", flags)?.GetValue(iface);
            if (uiBuilder == null)
                return false;

            var type = uiBuilder.GetType();
            var hasConfig = type.GetProperty("HasConfigUi", flags)?.GetValue(uiBuilder) is true;
            var hasMain = type.GetProperty("HasMainUi", flags)?.GetValue(uiBuilder) is true;

            if (hasConfig)
            {
                type.GetMethod("OpenConfig", flags)?.Invoke(uiBuilder, null);
                return true;
            }

            if (hasMain)
            {
                type.GetMethod("OpenMain", flags)?.Invoke(uiBuilder, null);
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[PluginManager] 打开插件设置/主页失败：{InternalName}", entry.InternalName);
            return false;
        }
    }

    /// <summary>原生默认插件图标；图标缓存不可用时返回 null。</summary>
    public IDalamudTextureWrap? DefaultIcon => _bridge?.GetDefaultIcon();

    /// <summary>读取卫月原生「合集」快照（每个合集仅含已启用插件的内部名）；失败时返回 null 并给出原因。</summary>
    public List<ImportSource>? GetNativeCollections(out string? error)
    {
        error = null;
        if (_bridge == null)
        {
            error = "插件管理服务不可用";
            return null;
        }

        if (!_bridge.ImportAvailable)
        {
            error = "当前 Dalamud 的原生合集接口不可用" + (_bridge.ImportUnavailableReason == null ? string.Empty : "：" + _bridge.ImportUnavailableReason);
            return null;
        }

        try
        {
            return _bridge.ReadNativeCollections();
        }
        catch (Exception ex)
        {
            error = "读取原生合集失败：" + ex.GetBaseException().Message;
            _log.Error(ex, "[PluginManager] 读取原生合集失败");
            return null;
        }
    }

    /// <summary>取出后台操作产生的待提示消息（失败/跳过等），供 UI 以模态弹窗显示（不再向聊天栏输出）。</summary>
    public bool TryDequeueNotice(out string message)
    {
        lock (_noticeLock)
        {
            if (_pendingNotices.Count > 0)
            {
                message = _pendingNotices.Dequeue();
                return true;
            }
        }

        message = string.Empty;
        return false;
    }

    private void EnqueueNotice(string message)
    {
        lock (_noticeLock)
            _pendingNotices.Enqueue(message);
    }

    /// <summary>重新扫描已安装插件。同步调用，耗时极小；失败时保留旧快照并记日志。</summary>
    public void Refresh()
    {
        if (_bridge == null)
            return;

        try
        {
            _plugins = _bridge.ScanPlugins(_selfInternalName);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[PluginManager] 扫描已安装插件失败");
        }
    }

    /// <summary>把操作明细写入 Dalamud 日志（不再维护窗口内的操作记录）。</summary>
    public void AppendLog(string line) => _log.Information("[PluginManager] {Line}", line);

    /// <summary>
    /// 在后台串行执行一批目标状态变更。调用前配置必须已由 GroupPlanner 更新；本方法负责保存配置。
    /// 返回 false 表示当前正有操作在执行（或桥接不可用），此时不会做任何事。
    /// </summary>
    public bool TryApply(string title, IReadOnlyList<PluginChange> changes, bool announceInChat)
    {
        if (_bridge == null)
            return false;

        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return false;

        try
        {
            SaveConfigSafely();
        }
        catch
        {
            Volatile.Write(ref _busy, 0);
            throw;
        }

        _statusLine = $"{title}…";
        AppendLog($"开始：{title}（{changes.Count} 项）");
        _ = Task.Run(() => RunApplyAsync(title, changes, announceInChat));
        return true;
    }

    private async Task RunApplyAsync(string title, IReadOnlyList<PluginChange> changes, bool announceInChat)
    {
        var applied = 0;
        var unchanged = 0;
        var skipped = 0;
        var failed = 0;

        try
        {
            foreach (var change in changes)
            {
                if (change.InternalName == _selfInternalName)
                {
                    skipped++;
                    AppendLog($"跳过「{change.InternalName}」：不能由管理器操作自身");
                    continue;
                }

                ApplyResult result;
                try
                {
                    result = await _bridge!.ApplyChangeAsync(change).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    result = new ApplyResult(ApplyOutcome.Failed, "未预期错误：" + ex.GetBaseException().Message);
                    _log.Error(ex, "[PluginManager] 应用插件状态异常 {Plugin}", change.InternalName);
                }

                switch (result.Outcome)
                {
                    case ApplyOutcome.Applied:
                        applied++;
                        break;
                    case ApplyOutcome.Unchanged:
                        unchanged++;
                        break;
                    case ApplyOutcome.Busy:
                    case ApplyOutcome.Skipped:
                        skipped++;
                        break;
                    default:
                        failed++;
                        break;
                }

                AppendLog($"{(change.Enable ? "开启" : "关闭")}「{DisplayName(change.InternalName)}」：{result.Message}（{change.Reason}）");
            }
        }
        finally
        {
            Refresh();

            var summary = $"{title}：成功 {applied}，无需变更 {unchanged}，跳过 {skipped}，失败 {failed}";
            AppendLog(summary);
            _statusLine = summary;
            _log.Information("[PluginManager] {Summary}", summary);

            // 失败或跳过属于需要明确告知的结果：进入队列由窗口以模态弹窗显示，不再打印到聊天栏。
            if (failed > 0 || skipped > 0)
                EnqueueNotice(summary);

            Volatile.Write(ref _busy, 0);
        }
    }

    private string DisplayName(string internalName) =>
        _plugins.FirstOrDefault(p => p.InternalName == internalName)?.Name ?? internalName;

    private void SaveConfigSafely()
    {
        try
        {
            _config.Save();
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[PluginManager] 保存配置失败");
        }
    }
}
