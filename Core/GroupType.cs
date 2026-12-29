namespace PluginManager.Core;

/// <summary>
/// 集合类型。
/// </summary>
public enum GroupType
{
    /// <summary>
    /// 常驻类型：集合开启期间，其中的插件一直保持开启；多个集合同样包含某插件时，必须关闭全部相关集合，该插件才会关闭。
    /// </summary>
    Persistent = 0,

    /// <summary>
    /// 互斥类型（情景模式）：同一时间只激活一个，切换时关闭其他互斥集合独有的插件。
    /// </summary>
    Exclusive = 1,
}
