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
