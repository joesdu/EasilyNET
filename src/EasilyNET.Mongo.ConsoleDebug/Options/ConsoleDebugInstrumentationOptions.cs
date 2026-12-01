// ReSharper disable UnusedAutoPropertyAccessor.Global

namespace EasilyNET.Mongo.ConsoleDebug.Options;

/// <summary>
///     <para xml:lang="en">Options</para>
///     <para xml:lang="zh">选项</para>
/// </summary>
public sealed class ConsoleDebugInstrumentationOptions
{
    /// <summary>
    ///     <para xml:lang="en">Whether to enable, default value: <see langword="true" /></para>
    ///     <para xml:lang="zh">是否启用, 默认值: <see langword="true" /></para>
    /// </summary>
    public bool Enable { get; set; } = true;

    /// <summary>
    ///     <para xml:lang="en">Filter which collections need to enable information output</para>
    ///     <para xml:lang="zh">过滤哪些集合需要开启信息输出</para>
    /// </summary>
    public Func<string, bool>? ShouldStartCollection { get; set; }

    /// <summary>
    ///     <para xml:lang="en">
    ///     Maximum length of the printed command JSON; longer commands (e.g. large insert batches) are truncated while being serialized.
    ///     Default 4000; 0 or less means unlimited.
    ///     </para>
    ///     <para xml:lang="zh">打印的命令 JSON 最大长度;超长命令(如大批量 insert)在序列化过程中即被截断。默认 4000;小于等于 0 表示不限制。</para>
    /// </summary>
    public int MaxCommandTextLength { get; set; } = 4000;

    /// <summary>
    ///     <para xml:lang="en">Whether to skip printing GridFS chunk inserts (binary payloads), default <see langword="true" /></para>
    ///     <para xml:lang="zh">是否跳过打印 GridFS 数据块的插入命令(二进制负载),默认 <see langword="true" /></para>
    /// </summary>
    public bool ExcludeGridFSChunks { get; set; } = true;
}