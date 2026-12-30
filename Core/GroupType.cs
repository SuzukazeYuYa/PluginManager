namespace PluginManager.Core;

/// <summary>
/// 集合类型。常驻已改为全局唯一的常驻插件列表（见 <see cref="Configuration.PersistentPlugins"/>），
/// 现在只会新建互斥集合（情景模式）；<see cref="Persistent"/> 仅用于兼容读取旧版配置数据。
/// </summary>
public enum GroupType
{
    /// <summary>旧版常驻集合类型（仅兼容旧配置的读取/迁移，新逻辑不再创建该类型集合）。</summary>
    Persistent = 0,

    /// <summary>
    /// 互斥类型（情景模式）：同一时间只激活一个，切换时关闭其他互斥集合独有的插件。
    /// </summary>
    Exclusive = 1,
}
