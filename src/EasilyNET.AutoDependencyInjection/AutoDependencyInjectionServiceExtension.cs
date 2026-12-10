using EasilyNET.AutoDependencyInjection;
using EasilyNET.AutoDependencyInjection.Abstractions;
using EasilyNET.AutoDependencyInjection.Contexts;
using EasilyNET.AutoDependencyInjection.Factories;
using EasilyNET.AutoDependencyInjection.Modules;
using EasilyNET.AutoDependencyInjection.Registry;
using EasilyNET.AutoDependencyInjection.Resolver;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

// ReSharper disable UnusedMember.Global

#pragma warning disable IDE0130 // 命名空间与文件夹结构不匹配

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
///     <para xml:lang="en"><see cref="IServiceCollection" /> extensions</para>
///     <para xml:lang="zh"><see cref="IServiceCollection" /> 扩展</para>
/// </summary>
public static class AutoDependencyInjectionServiceExtension
{
    /// <summary>
    /// Lock object for thread-safe service registry creation to avoid lock hijacking.
    /// </summary>
    private static readonly Lock _registrySyncLock = new();

    private static void ValidateLifetime(ServiceLifetime lifetime)
    {
        if (lifetime is not (ServiceLifetime.Singleton or ServiceLifetime.Scoped or ServiceLifetime.Transient))
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), lifetime, null);
        }
    }

    /// <summary>
    ///     <para xml:lang="en">Get the application host</para>
    ///     <para xml:lang="zh">获取应用程序构建器</para>
    /// </summary>
    /// <param name="context">
    ///     <para xml:lang="en">Application context</para>
    ///     <para xml:lang="zh">应用上下文</para>
    /// </param>
    public static IHost GetApplicationHost(this ApplicationContext context) => context.ServiceProvider.GetRequiredService<IObjectAccessor<IHost>>().Value ?? throw new ArgumentNullException(nameof(context));

    /// <param name="provider">
    ///     <para xml:lang="en">Service provider</para>
    ///     <para xml:lang="zh">服务提供者</para>
    /// </param>
    extension(IServiceProvider provider)
    {
        /// <summary>
        ///     <para xml:lang="en">Get the <see cref="IConfiguration" /> service</para>
        ///     <para xml:lang="zh">获取 <see cref="IConfiguration" /> 服务</para>
        /// </summary>
        public IConfiguration GetConfiguration() => provider.GetRequiredService<IConfiguration>();
    }

    /// <param name="host">
    ///     <para xml:lang="en">The application host</para>
    ///     <para xml:lang="zh">应用程序构建器</para>
    /// </param>
    extension(IHost host)
    {
        /// <summary>
        ///     <para xml:lang="en">Initialize the application and configure middleware</para>
        ///     <para xml:lang="zh">初始化应用，配置中间件</para>
        /// </summary>
        public IHost InitializeApplication()
        {
            host.Services.GetRequiredService<IObjectAccessor<IHost>>().Value = host;
            var runner = host.Services.GetRequiredService<IStartupModuleRunner>();
            runner.Initialize(host.Services);
            return host;
        }

        /// <summary>
        ///     <para xml:lang="en">Initialize the application and configure middleware asynchronously</para>
        ///     <para xml:lang="zh">异步初始化应用，配置中间件</para>
        /// </summary>
        /// <param name="cancellationToken">
        ///     <para xml:lang="en">Cancellation token</para>
        ///     <para xml:lang="zh">取消令牌</para>
        /// </param>
        public async Task<IHost> InitializeApplicationAsync(CancellationToken cancellationToken = default)
        {
            host.Services.GetRequiredService<IObjectAccessor<IHost>>().Value = host;
            var runner = host.Services.GetRequiredService<IStartupModuleRunner>();
            await runner.InitializeAsync(host.Services, cancellationToken).ConfigureAwait(false);
            return host;
        }

        /// <summary>
        ///     <para xml:lang="en">Shutdown all modules (call during application stopping)</para>
        ///     <para xml:lang="zh">关闭所有模块（在应用停止时调用）</para>
        /// </summary>
        public void ShutdownApplication()
        {
            var runner = host.Services.GetService<IStartupModuleRunner>();
            runner?.Shutdown(host.Services);
        }

        /// <summary>
        ///     <para xml:lang="en">Shutdown all modules asynchronously (call during application stopping)</para>
        ///     <para xml:lang="zh">异步关闭所有模块（在应用停止时调用）</para>
        /// </summary>
        /// <param name="cancellationToken">
        ///     <para xml:lang="en">Cancellation token</para>
        ///     <para xml:lang="zh">取消令牌</para>
        /// </param>
        public async Task ShutdownApplicationAsync(CancellationToken cancellationToken = default)
        {
            var runner = host.Services.GetService<IStartupModuleRunner>();
            if (runner is not null)
            {
                await runner.ShutdownAsync(host.Services, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <param name="services">
    ///     <para xml:lang="en"><see cref="IServiceCollection" /> to configure services</para>
    ///     <para xml:lang="zh">用于配置服务的 <see cref="IServiceCollection" /></para>
    /// </param>
    extension(IServiceCollection services)
    {
        /// <summary>
        ///     <para xml:lang="en">
        ///     Configure a filter applied to each attribute-discovered implementation type during auto-registration.
        ///     Types for which the predicate returns <see langword="false" /> are skipped. Call before
        ///     <see cref="AddApplicationModules{T}" />.
        ///     </para>
        ///     <para xml:lang="zh">
        ///     配置自动注册时对每个被特性发现的实现类型应用的过滤器。谓词返回 <see langword="false" /> 的类型将被跳过。
        ///     需在 <see cref="AddApplicationModules{T}" /> 之前调用。
        ///     </para>
        /// </summary>
        /// <param name="filter">
        ///     <para xml:lang="en">Predicate that returns <see langword="true" /> to register the type, <see langword="false" /> to skip it.</para>
        ///     <para xml:lang="zh">返回 <see langword="true" /> 表示注册该类型,<see langword="false" /> 表示跳过。</para>
        /// </param>
        public IServiceCollection ConfigureAutoInjectionFilter(Func<Type, bool> filter)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(filter);
            services.GetOrCreateRegistry().RegistrationFilter = filter;
            return services;
        }

        /// <summary>
        ///     <para xml:lang="en">Inject services</para>
        ///     <para xml:lang="zh">注入服务</para>
        /// </summary>
        /// <typeparam name="T">
        ///     <para xml:lang="en">Type of the application module</para>
        ///     <para xml:lang="zh">应用模块的类型</para>
        /// </typeparam>
        public IServiceCollection AddApplicationModules<T>() where T : AppModule
        {
            ArgumentNullException.ThrowIfNull(services);
            // 幂等保护：若已装配过模块（IStartupModuleRunner 已注册），直接返回，避免重复注册
            // IObjectAccessor/IResolver/Runner 等基础设施以及重复装配模块。
            if (services.Any(d => d.ServiceType == typeof(IStartupModuleRunner)))
            {
                return services;
            }
            // 确保 ServiceRegistry 首先被注册
            _ = services.GetOrCreateRegistry();
            services.AddSingleton<IObjectAccessor<IHost>>(new ObjectAccessor<IHost>());
            services.AddScoped<IResolver>(sp => new DefaultResolver(sp, sp.GetRequiredService<ServiceRegistry>()));
            // Transient: 工厂本身无状态,其注入的 IServiceProvider 即解析它的作用域.
            // 若注册为 Singleton,则永远拿到根容器,Scoped 的命名服务会被根容器捕获(跨请求共享且不释放).
            services.AddTransient(typeof(INamedServiceFactory<>), typeof(NamedServiceFactory<>));
            // Autofac-style implicit relationship types
            services.AddTransient(typeof(IIndex<,>), typeof(KeyedServiceIndex<,>));
            // Lazy<T> implicit relationship: defers resolution until first Value access.
            // TryAdd so a consumer's own Lazy<> registration (if any) always wins; closed Lazy<TFoo> registrations also take precedence.
            services.TryAddTransient(typeof(Lazy<>), typeof(LazyResolver<>));
            // Register module diagnostics
            services.AddSingleton<IModuleDiagnostics>(sp =>
                new ModuleDiagnostics(sp.GetRequiredService<IStartupModuleRunner>(), sp.GetRequiredService<ServiceRegistry>()));
            ApplicationFactory.Create<T>(services);
            return services;
        }

        // ReSharper disable once UnusedMethodReturnValue.Global
        internal IServiceCollection AddNamedService(Type serviceType, object key, Type implementationType, ServiceLifetime lifetime)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(serviceType);
            ArgumentNullException.ThrowIfNull(implementationType);
            var registry = services.GetOrCreateRegistry();
            registry.RegisterNamedService(key, serviceType, implementationType, lifetime);
            ValidateLifetime(lifetime);
            // 按类型注册而非工厂: 由容器自身选择构造函数(多个公共构造函数时取可满足的最长者),
            // 且描述符对 ValidateOnBuild 可见,缺失的依赖能在启动时被发现
            services.Add(new ServiceDescriptor(serviceType, key, implementationType, lifetime));
            return services;
        }

        /// <summary>
        /// 以键控方式把 <paramref name="serviceType" /> 转发到已注册的键控锚点 <paramref name="anchorType" />,
        /// 使 Singleton/Scoped 下多个服务类型共享同一实例
        /// </summary>
        internal IServiceCollection AddNamedServiceForward(Type serviceType, object key, Type anchorType, ServiceLifetime lifetime)
        {
            ValidateLifetime(lifetime);
            services.GetOrCreateRegistry().RegisterNamedService(key, serviceType, anchorType, lifetime);
            services.Add(ServiceDescriptor.DescribeKeyed(serviceType, key, (p, k) => p.GetRequiredKeyedService(anchorType, k), lifetime));
            return services;
        }

        /// <summary>
        ///     <para xml:lang="en">Get or create the <see cref="ServiceRegistry" /> for the service collection</para>
        ///     <para xml:lang="zh">获取或创建服务集合的 <see cref="ServiceRegistry" /></para>
        /// </summary>
        internal ServiceRegistry GetOrCreateRegistry()
        {
            // Fast path: try to get an existing registry without locking.
            var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(ServiceRegistry));
            if (descriptor?.ImplementationInstance is ServiceRegistry existing)
            {
                return existing;
            }
            // Slow path: ensure only a single ServiceRegistry is created in concurrent scenarios.
            lock (_registrySyncLock)
            {
                // Double-check after acquiring the lock in case another thread already registered it.
                descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(ServiceRegistry));
                if (descriptor?.ImplementationInstance is ServiceRegistry existingAfterLock)
                {
                    return existingAfterLock;
                }
                var registry = new ServiceRegistry();
                services.AddSingleton(registry);
                return registry;
            }
        }
    }
}