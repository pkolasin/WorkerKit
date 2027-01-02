using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using WorkerKit.Abstractions.Options;
using WorkerKit.Hosting.Workers;

namespace WorkerKit.Hosting.Configuration;

/// <summary>Binds WorkerKit option types from configuration without the reflection binder.</summary>
internal static class OptionsBinding
{
    public static void Bind(HealthOptions options, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(section);
        SetInt(section, nameof(HealthOptions.PublisherPeriodSeconds), value => options.PublisherPeriodSeconds = value);
        SetInt(section, nameof(HealthOptions.FileStaleMultiplier), value => options.FileStaleMultiplier = value);
        SetString(section, nameof(HealthOptions.ListenUrl), value => options.ListenUrl = value);
        SetInt(section, nameof(HealthOptions.HeartbeatStaleMultiplier), value => options.HeartbeatStaleMultiplier = value);
        SetTimeSpan(section, nameof(HealthOptions.HeartbeatGracePadding), value => options.HeartbeatGracePadding = value);
    }

    public static void Bind(DataOptions options, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(section);
        SetString(section, nameof(DataOptions.Provider), value => options.Provider = value);
        SetString(section, nameof(DataOptions.ConnectionString), value => options.ConnectionString = value);
    }

    public static void Bind(LogFileOptions options, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(section);
        SetString(section, nameof(LogFileOptions.Path), value => options.Path = value);
        SetInt(section, nameof(LogFileOptions.RetainedFileCount), value => options.RetainedFileCount = value);
        SetInt(section, nameof(LogFileOptions.FlushIntervalSeconds), value => options.FlushIntervalSeconds = value);
        SetBool(section, nameof(LogFileOptions.Enabled), value => options.Enabled = value);
        SetString(section, nameof(LogFileOptions.Scope), value => options.Scope = value);
        SetBool(section, nameof(LogFileOptions.Redact), value => options.Redact = value);
        SetInt(section, nameof(LogFileOptions.FileSizeLimitMB), value => options.FileSizeLimitMB = value);
        SetInt(section, nameof(LogFileOptions.DirectorySizeLimitMB), value => options.DirectorySizeLimitMB = value);
        SetInt(section, nameof(LogFileOptions.QueueCapacity), value => options.QueueCapacity = value);
    }

    public static void Bind(InstanceOptions options, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(section);
        SetString(section, nameof(InstanceOptions.DataDirectory), value => options.DataDirectory = value);
        SetString(section, nameof(InstanceOptions.TempDirectory), value => options.TempDirectory = value);
        SetBool(section, nameof(InstanceOptions.CleanTempOnStart), value => options.CleanTempOnStart = value);
        SetBool(section, nameof(InstanceOptions.RequireLock), value => options.RequireLock = value);
    }

    public static void Bind(QueueWorkerOptions options, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(section);
        SetBool(section, nameof(QueueWorkerOptions.Enabled), value => options.Enabled = value);
        SetInt(section, nameof(QueueWorkerOptions.BatchSize), value => options.BatchSize = value);
        SetInt(section, nameof(QueueWorkerOptions.MaxConcurrency), value => options.MaxConcurrency = value);
        SetTimeSpan(section, nameof(QueueWorkerOptions.LeaseDuration), value => options.LeaseDuration = value);
        SetInt(section, nameof(QueueWorkerOptions.MaxAttempts), value => options.MaxAttempts = value);
        SetTimeSpan(section, nameof(QueueWorkerOptions.RetryDelay), value => options.RetryDelay = value);
        SetTimeSpan(section, nameof(QueueWorkerOptions.MinIdleDelay), value => options.MinIdleDelay = value);
        SetTimeSpan(section, nameof(QueueWorkerOptions.MaxIdleDelay), value => options.MaxIdleDelay = value);
        SetNullableTimeSpan(section, nameof(QueueWorkerOptions.IdleTimeout), value => options.IdleTimeout = value);
        SetEnum(section, nameof(QueueWorkerOptions.IdleMode), (QueueIdleMode value) => options.IdleMode = value);
        SetBool(section, nameof(QueueWorkerOptions.AutoRenewLease), value => options.AutoRenewLease = value);
        SetTimeSpan(section, nameof(QueueWorkerOptions.MaxRenewalDuration), value => options.MaxRenewalDuration = value);
    }

    public static void Bind(ScheduledWorkerOptions options, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(section);
        SetString(section, nameof(ScheduledWorkerOptions.Cron), value => options.Cron = value);
        SetString(section, nameof(ScheduledWorkerOptions.TimeZone), value => options.TimeZone = value);
        SetBool(section, nameof(ScheduledWorkerOptions.IncludeSeconds), value => options.IncludeSeconds = value);
        SetBool(section, nameof(ScheduledWorkerOptions.Enabled), value => options.Enabled = value);
        SetBool(section, nameof(ScheduledWorkerOptions.RunOnStartup), value => options.RunOnStartup = value);
    }

    public static void Bind(HostOptions options, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(section);
        SetTimeSpan(section, nameof(HostOptions.ShutdownTimeout), value => options.ShutdownTimeout = value);
        SetTimeSpan(section, nameof(HostOptions.StartupTimeout), value => options.StartupTimeout = value);
        SetBool(section, nameof(HostOptions.ServicesStartConcurrently), value => options.ServicesStartConcurrently = value);
        SetBool(section, nameof(HostOptions.ServicesStopConcurrently), value => options.ServicesStopConcurrently = value);
        SetEnum(section, nameof(HostOptions.BackgroundServiceExceptionBehavior), (BackgroundServiceExceptionBehavior value) =>
            options.BackgroundServiceExceptionBehavior = value);
    }

    public static IServiceCollection AddOptionsWithBinder<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TOptions>(
        this IServiceCollection services,
        IConfiguration section,
        Action<TOptions, IConfiguration> bind)
        where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(bind);
        services.AddOptions<TOptions>()
            .Configure(options => bind(options, section))
            .ValidateOnStart();
        services.AddSingleton<IOptionsChangeTokenSource<TOptions>>(new ConfigurationChangeTokenSource<TOptions>(section));
        return services;
    }

    public static OptionsBuilder<TOptions> BindNamed<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TOptions>(
        this OptionsBuilder<TOptions> builder,
        IConfiguration section,
        Action<TOptions, IConfiguration> bind)
        where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(bind);
        builder.Configure(options => bind(options, section));
        builder.Services.AddSingleton<IOptionsChangeTokenSource<TOptions>>(
            new ConfigurationChangeTokenSource<TOptions>(builder.Name, section));
        return builder;
    }

    private static void SetString(IConfiguration section, string key, Action<string> set)
    {
        if (section[key] is { } value)
        {
            set(value);
        }
    }

    private static void SetInt(IConfiguration section, string key, Action<int> set)
    {
        if (section[key] is not { } text)
        {
            return;
        }

        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            throw new InvalidOperationException($"Failed to bind configuration value '{key}' to '{typeof(int)}'.");
        }

        set(value);
    }

    private static void SetBool(IConfiguration section, string key, Action<bool> set)
    {
        if (section[key] is not { } text)
        {
            return;
        }

        if (!bool.TryParse(text, out var value))
        {
            throw new InvalidOperationException($"Failed to bind configuration value '{key}' to '{typeof(bool)}'.");
        }

        set(value);
    }

    private static void SetNullableTimeSpan(IConfiguration section, string key, Action<TimeSpan?> set)
    {
        if (section[key] is not { } text)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            set(null);
            return;
        }

        if (!TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var value))
        {
            throw new InvalidOperationException($"Failed to bind configuration value '{key}' to '{typeof(TimeSpan)}'.");
        }

        set(value);
    }

    private static void SetTimeSpan(IConfiguration section, string key, Action<TimeSpan> set)
    {
        if (section[key] is not { } text)
        {
            return;
        }

        if (!TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var value))
        {
            throw new InvalidOperationException($"Failed to bind configuration value '{key}' to '{typeof(TimeSpan)}'.");
        }

        set(value);
    }

    private static void SetEnum<TEnum>(IConfiguration section, string key, Action<TEnum> set)
        where TEnum : struct, Enum
    {
        if (section[key] is not { } text)
        {
            return;
        }

        if (!Enum.TryParse(text, ignoreCase: true, out TEnum value) || !Enum.IsDefined(value))
        {
            throw new InvalidOperationException($"Failed to bind configuration value '{key}' to '{typeof(TEnum)}'.");
        }

        set(value);
    }
}
