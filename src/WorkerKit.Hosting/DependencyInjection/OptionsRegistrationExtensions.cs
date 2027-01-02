using System.Diagnostics.CodeAnalysis;
using WorkerKit.Hosting.Configuration;

namespace WorkerKit.Hosting.DependencyInjection;

/// <summary>Binds option types and records their section paths for <c>check-config</c>.</summary>
public static class OptionsRegistrationExtensions
{
    /// <summary>
    /// Binds <typeparamref name="TOptions"/> to <paramref name="section"/>, validates data annotations, and validates on start.
    /// A section with a path is recorded on the <see cref="OptionsSectionCatalog"/>.
    /// </summary>
    /// <typeparam name="TOptions">Options type to bind.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="section">Configuration section to bind.</param>
    /// <returns>The options builder for <typeparamref name="TOptions"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="section"/> is null.</exception>
    /// <remarks>
    /// Binding and data-annotation validation use reflection over <typeparamref name="TOptions"/>.
    /// A Native AOT application should bind a concrete options type in the application project with the configuration binding generator
    /// and validate it with <see cref="IValidateOptions{TOptions}"/> or <c>[OptionsValidator]</c>.
    /// WorkerKit binds its own option types that way.
    /// </remarks>
    [RequiresUnreferencedCode("Binding and data-annotation validation reflect over TOptions. For Native AOT, bind a concrete options type in the application with the configuration binding generator and validate with IValidateOptions<T> or [OptionsValidator].")]
    [RequiresDynamicCode("Binding configuration to an arbitrary options type may require runtime code generation.")]
    public static OptionsBuilder<TOptions> AddValidatedOptions<
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicParameterlessConstructor
            | DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.NonPublicProperties)]
        TOptions>(
        this IServiceCollection services,
        IConfiguration section)
        where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);
        if (section is IConfigurationSection { Path: { Length: > 0 } path })
        {
            services.RememberSection(path);
        }

        var builder = services.AddOptions<TOptions>()
            .Configure(options => ReflectionOptionsBinder.Bind(section, options))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IOptionsChangeTokenSource<TOptions>>(new ConfigurationChangeTokenSource<TOptions>(section));
        return builder;
    }

    /// <summary>
    /// Binds <typeparamref name="TOptions"/> from <paramref name="section"/> with the <paramref name="bind"/> delegate,
    /// validates on start, reloads when configuration changes, and records the section for <c>check-config</c>.
    /// This overload does not use reflection and is suitable for Native AOT and trimming.
    /// </summary>
    /// <typeparam name="TOptions">Options type to bind. It must have a public parameterless constructor.</typeparam>
    /// <param name="services">Service collection to update.</param>
    /// <param name="section">Configuration section passed to <paramref name="bind"/>. A section with a path is recorded on the <see cref="OptionsSectionCatalog"/>.</param>
    /// <param name="bind">Copies values from the section into the options instance. It runs again on every configuration reload.</param>
    /// <returns>The options builder for <typeparamref name="TOptions"/>, so the caller can add validation or post-configuration.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/>, <paramref name="section"/>, or <paramref name="bind"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// Unlike <see cref="AddValidatedOptions{TOptions}"/>, this method does not bind with reflection and does not validate data annotations.
    /// The application supplies the binding, typically <c>configuration.Bind(options)</c> with <c>EnableConfigurationBindingGenerator</c> set to <c>true</c>,
    /// and registers an <see cref="IValidateOptions{TOptions}"/>, preferably a source-generated <c>[OptionsValidator]</c> partial class.
    /// Every registered validator runs on startup and during <c>check-config</c>.
    /// </para>
    /// <para>
    /// A derived HTTP options type can also register <see cref="WorkerKit.Hosting.Validation.HttpClientEndpointOptionsValidator{TOptions}"/>
    /// to check the endpoint, authentication, TLS, and resilience settings.
    /// </para>
    /// </remarks>
    public static OptionsBuilder<TOptions> AddBoundOptions<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
        TOptions>(
        this IServiceCollection services,
        IConfiguration section,
        Action<TOptions, IConfiguration> bind)
        where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(bind);
        if (section is IConfigurationSection { Path: { Length: > 0 } path })
        {
            services.RememberSection(path);
        }

        var builder = services.AddOptions<TOptions>()
            .Configure(options => bind(options, section))
            .ValidateOnStart();
        services.AddSingleton<IOptionsChangeTokenSource<TOptions>>(new ConfigurationChangeTokenSource<TOptions>(section));
        return builder;
    }

    /// <summary>Records <paramref name="sectionPath"/> on the <see cref="OptionsSectionCatalog"/> for <paramref name="services"/>.</summary>
    /// <param name="services">Service collection that holds the catalog.</param>
    /// <param name="sectionPath">Section path to record.</param>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is null.</exception>
    public static void RememberSection(this IServiceCollection services, string sectionPath)
    {
        ArgumentNullException.ThrowIfNull(services);
        OptionsSectionCatalog.GetOrCreate(services).Remember(sectionPath);
    }
}
