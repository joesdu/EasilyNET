using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

// ReSharper disable UnusedMember.Global
// ReSharper disable MemberCanBePrivate.Global

namespace EasilyNET.Core.Misc;

/// <summary>
///     <para xml:lang="en">Type extensions</para>
///     <para xml:lang="zh">Type 扩展</para>
/// </summary>
public static partial class TypeExtensions
{
    [GeneratedRegex(@"\`\d+$")]
    private static partial Regex FriendlyTypeNameRegex();

    /// <summary>
    ///     <para xml:lang="en">Type extensions</para>
    ///     <para xml:lang="zh">Type 扩展</para>
    /// </summary>
    extension(Type type)
    {
        /// <summary>
        ///     <para xml:lang="en">Checks if the type is a Nullable type</para>
        ///     <para xml:lang="zh">判断类型是否为 Nullable 类型</para>
        /// </summary>
        public bool IsNullable => Nullable.GetUnderlyingType(type) != null;

        /// <summary>
        ///     <para xml:lang="en">
        ///     Checks if the type is a primitive type. If it is a nullable type, it first gets the underlying type. For example, int? is
        ///     also a primitive type.
        ///     </para>
        ///     <para xml:lang="zh">判断是否基元类型，如果是可空类型会先获取里面的类型，如 int? 也是基元类型</para>
        ///     <para xml:lang="en">
        ///     The primitive types are Boolean, Byte, SByte, Int16, UInt16, Int32, UInt32, Int64, UInt64, IntPtr, UIntPtr, Char, Double, and
        ///     Single.
        ///     </para>
        /// </summary>
        public bool IsPrimitiveType => (Nullable.GetUnderlyingType(type) ?? type).IsPrimitive;

        /// <summary>
        ///     <para xml:lang="en">Gets the collection of interfaces implemented by the current type</para>
        ///     <para xml:lang="zh">获取当前类型实现的接口的集合</para>
        /// </summary>
        public IEnumerable<Type> ImplementedInterfaces => type.GetInterfaces();

        /// <summary>
        ///     <para xml:lang="en">Checks if the current type can be derived from the specified base type</para>
        ///     <para xml:lang="zh">判断当前类型是否可由指定基类型派生</para>
        /// </summary>
        /// <typeparam name="TBaseType">
        ///     <para xml:lang="en">The base type</para>
        ///     <para xml:lang="zh">基类型</para>
        /// </typeparam>
        /// <param name="canAbstract">
        ///     <para xml:lang="en">Whether abstract classes are allowed</para>
        ///     <para xml:lang="zh">是否允许抽象类</para>
        /// </param>
        public bool IsDeriveClassFrom<TBaseType>(bool canAbstract = false) => type.IsDeriveClassFrom(typeof(TBaseType), canAbstract);

        /// <summary>
        ///     <para xml:lang="en">Checks if the current type can be derived from the specified base type</para>
        ///     <para xml:lang="zh">判断当前类型是否可由指定基类型派生</para>
        /// </summary>
        /// <param name="baseType">
        ///     <para xml:lang="en">The base type</para>
        ///     <para xml:lang="zh">基类型</para>
        /// </param>
        /// <param name="canAbstract">
        ///     <para xml:lang="en">Whether abstract classes are allowed</para>
        ///     <para xml:lang="zh">是否允许抽象类</para>
        /// </param>
        public bool IsDeriveClassFrom(Type baseType, bool canAbstract = false)
        {
            type.NotNull(nameof(type));
            baseType.NotNull(nameof(baseType));
            return type.IsClass && (canAbstract || !type.IsAbstract) && type.IsBaseOn(baseType);
        }

        /// <summary>
        ///     <para xml:lang="en">Checks if the current type is a derived class of the specified base type</para>
        ///     <para xml:lang="zh">返回当前类型是否是指定基类的派生类</para>
        /// </summary>
        /// <param name="baseType">
        ///     <para xml:lang="en">The base type to check</para>
        ///     <para xml:lang="zh">要判断的基类型</para>
        /// </param>
        public bool IsBaseOn(Type baseType) => baseType.IsGenericTypeDefinition ? type.HasImplementedRawGeneric(baseType) : baseType.IsAssignableFrom(type);

        /// <summary>
        ///     <para xml:lang="en">
        ///     Checks if the specified type is a subtype of the specified generic type, or implements the specified
        ///     generic interface
        ///     </para>
        ///     <para xml:lang="zh">判断指定的类型是否是指定泛型类型的子类型，或实现了指定泛型接口</para>
        /// </summary>
        /// <param name="generic">
        ///     <para xml:lang="en">The generic interface type, pass typeof(IXxx&lt;&gt;)</para>
        ///     <para xml:lang="zh">泛型接口类型，传入 typeof(IXxx&lt;&gt;)</para>
        /// </param>
        public bool HasImplementedRawGeneric(Type generic)
        {
            type.NotNull(nameof(type));
            generic.NotNull(nameof(generic));
            return type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == generic) ||
                   (type.IsGenericType && type.GetGenericTypeDefinition() == generic) ||
                   (type.BaseType != null && type.BaseType.HasImplementedRawGeneric(generic));
        }

        /// <summary>
        ///     <para xml:lang="en">Checks if the interface type has a matching generic type</para>
        ///     <para xml:lang="zh">判断接口类型是否具有相匹配的通用类型</para>
        /// </summary>
        /// <param name="typeInfo">
        ///     <para xml:lang="en">The type info</para>
        ///     <para xml:lang="zh">类型信息</para>
        /// </param>
        public bool HasMatchingGenericArity(TypeInfo typeInfo)
        {
            if (!typeInfo.IsGenericType)
            {
                return true;
            }
            var interfaceTypeInfo = type.GetTypeInfo();
            if (!interfaceTypeInfo.IsGenericType)
            {
                return false;
            }
            var argumentCount = type.GenericTypeArguments.Length;
            var parameterCount = typeInfo.GenericTypeParameters.Length;
            return argumentCount == parameterCount;
        }

        /// <summary>
        ///     <para xml:lang="en">Gets the registration type</para>
        ///     <para xml:lang="zh">获取注册类型</para>
        /// </summary>
        /// <param name="typeInfo">
        ///     <para xml:lang="en">The type info</para>
        ///     <para xml:lang="zh">类型信息</para>
        /// </param>
        public Type GetRegistrationType(TypeInfo typeInfo)
        {
            if (!typeInfo.IsGenericTypeDefinition)
            {
                return type;
            }
            var interfaceTypeInfo = type.GetTypeInfo();
            return interfaceTypeInfo.IsGenericType ? type.GetGenericTypeDefinition() : type;
        }

        /// <summary>
        ///     <para xml:lang="en">Gets a friendly type name suitable for use in error messages</para>
        ///     <para xml:lang="zh">获取适合在错误消息中使用的友好类名</para>
        /// </summary>
        public string GetFriendlyTypeName()
        {
            var typeInfo = type.GetTypeInfo();
            if (!typeInfo.IsGenericType)
            {
                return type.Name;
            }
            // 直接按字符拼接。旧实现以"字符数"估算 UTF-8 字节缓冲区,泛型参数名含非 ASCII 字符(如中文类名)时会越界抛异常,
            // 且每个泛型参数的友好名称被递归计算两次(嵌套泛型为指数级开销)
            var typeName = FriendlyTypeNameRegex().Replace(type.Name, "");
            var genericArguments = typeInfo.GetGenericArguments();
            var sb = new StringBuilder(typeName.Length + 2 + (genericArguments.Length * 16));
            _ = sb.Append(typeName).Append('<');
            for (var i = 0; i < genericArguments.Length; i++)
            {
                if (i > 0)
                {
                    _ = sb.Append(", ");
                }
                _ = sb.Append(genericArguments[i].GetFriendlyTypeName());
            }
            return sb.Append('>').ToString();
        }
    }
}