using System.Linq.Expressions;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace EasilyNET.Mongo.Core.Misc;

/// <summary>
/// 将字段表达式解析为 BSON 字段路径,与驱动生成过滤器/投影时使用的规则完全一致。
/// </summary>
/// <remarks>
/// 委托给驱动的 <see cref="ExpressionFieldDefinition{TDocument}" /> 渲染,因此能正确处理:
/// 嵌套成员链(<c>x =&gt; x.Address.City</c> → <c>address.city</c>)、<c>[BsonElement]</c>、Id → <c>_id</c>、
/// 命名约定(如驼峰)以及自定义类映射。旧实现只取最后一个成员名并在根类型上查找,嵌套路径会丢失父级且不应用约定,
/// 非成员表达式则返回空字符串,最终拼出 <c>"$"</c> 这样的错误字段引用。
/// </remarks>
internal static class FieldPathResolver
{
    internal static string Resolve<TDocument>(Expression<Func<TDocument, object?>> field)
    {
        ArgumentNullException.ThrowIfNull(field);
        var registry = BsonSerializer.SerializerRegistry;
        var serializer = registry.GetSerializer<TDocument>();
        try
        {
            var rendered = new ExpressionFieldDefinition<TDocument>(field).Render(new(serializer, registry));
            return !string.IsNullOrEmpty(rendered.FieldName)
                       ? rendered.FieldName
                       : throw new ArgumentException($"Expression '{field}' does not resolve to a document field.", nameof(field));
        }
        catch (Exception ex) when (ex is not ArgumentException)
        {
            throw new ArgumentException($"Expression '{field}' cannot be translated to a document field path: {ex.Message}", nameof(field), ex);
        }
    }
}
