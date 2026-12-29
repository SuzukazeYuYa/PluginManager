namespace PluginManager.Core;

/// <summary>
/// 规划器给出的一条目标状态：把某个插件开启或关闭。<see cref="Reason"/> 用于界面与日志说明为什么。
/// 是否真的需要加载/卸载由运行时根据插件当前状态判断（幂等）。
/// </summary>
/// <param name="InternalName">插件内部名。</param>
/// <param name="Enable">目标状态：true 为开启，false 为关闭。</param>
/// <param name="Reason">产生该变更的原因。</param>
public readonly record struct PluginChange(string InternalName, bool Enable, string Reason);
