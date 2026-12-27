using System.Diagnostics.CodeAnalysis;

namespace WorkerKit.Hosting.Workers;

/// <summary>
/// AOT-safe registry mapping configuration <c>Type</c> names to <see cref="IWorkerInstanceFactory"/> factories without reflection.
/// </summary>
public sealed class WorkerTypeRegistry
{
    private readonly Dictionary<string, RegisteredType> _types = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Registers a custom <see cref="IWorkerInstanceFactory"/>.</summary>
    /// <param name="factory">Factory to register.</param>
    /// <returns>This registry for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is null.</exception>
    /// <exception cref="ArgumentException"><see cref="IWorkerInstanceFactory.TypeName"/> is empty or already registered.</exception>
    public WorkerTypeRegistry Add(IWorkerInstanceFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentException.ThrowIfNullOrWhiteSpace(factory.TypeName);

        if (_types.ContainsKey(factory.TypeName))
        {
            throw new ArgumentException($"Worker type '{factory.TypeName}' is already registered.", nameof(factory));
        }

        _types[factory.TypeName] = new RegisteredType(factory, HasCustomValidator: true);
        return this;
    }

    /// <summary>Registers a delegate factory and optional validator for <paramref name="typeName"/>.</summary>
    /// <typeparam name="TWorker">Concrete <see cref="ContinuousWorker"/> type.</typeparam>
    /// <param name="typeName">Type name referenced by the <c>Type</c> configuration key.</param>
    /// <param name="factory">Delegate that creates a worker instance from <see cref="ConfiguredWorkerContext"/>.</param>
    /// <param name="validate">Optional delegate that validates type-specific configuration keys.</param>
    /// <returns>This registry for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="typeName"/> is empty or already registered.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is null.</exception>
    public WorkerTypeRegistry Add<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TWorker>(
        string typeName,
        Func<ConfiguredWorkerContext, TWorker> factory,
        Func<IConfigurationSection, IReadOnlyList<string>>? validate = null)
        where TWorker : ContinuousWorker
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
        ArgumentNullException.ThrowIfNull(factory);

        if (_types.ContainsKey(typeName))
        {
            throw new ArgumentException($"Worker type '{typeName}' is already registered.", nameof(typeName));
        }

        _types[typeName] = new RegisteredType(
            new DelegateWorkerInstanceFactory<TWorker>(typeName, factory, validate),
            HasCustomValidator: validate is not null);
        return this;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="typeName"/> is registered (case-insensitive).</summary>
    /// <param name="typeName">Type name to check.</param>
    /// <returns><see langword="true"/> if registered; otherwise <see langword="false"/>.</returns>
    public bool Contains(string typeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
        return _types.ContainsKey(typeName);
    }

    /// <summary>Registered type names.</summary>
    public IReadOnlyCollection<string> TypeNames => _types.Keys;

    /// <summary>Looks up the registered factory for <paramref name="typeName"/>.</summary>
    /// <param name="typeName">Type name to look up.</param>
    /// <param name="factory">When this method returns <see langword="true"/>, contains the factory.</param>
    /// <returns><see langword="true"/> if found; otherwise <see langword="false"/>.</returns>
    public bool TryGet(string typeName, [NotNullWhen(true)] out IWorkerInstanceFactory? factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
        if (_types.TryGetValue(typeName, out var registered))
        {
            factory = registered.Factory;
            return true;
        }

        factory = null;
        return false;
    }

    internal bool HasCustomValidator(string typeName)
    {
        return _types.TryGetValue(typeName, out var registered) && registered.HasCustomValidator;
    }

    private sealed record RegisteredType(IWorkerInstanceFactory Factory, bool HasCustomValidator);

    private sealed class DelegateWorkerInstanceFactory<TWorker> : IWorkerInstanceFactory
        where TWorker : ContinuousWorker
    {
        private readonly Func<ConfiguredWorkerContext, TWorker> _factory;
        private readonly Func<IConfigurationSection, IReadOnlyList<string>>? _validate;

        public DelegateWorkerInstanceFactory(
            string typeName,
            Func<ConfiguredWorkerContext, TWorker> factory,
            Func<IConfigurationSection, IReadOnlyList<string>>? validate)
        {
            TypeName = typeName;
            _factory = factory;
            _validate = validate;
        }

        public string TypeName { get; }

        public ContinuousWorker Create(ConfiguredWorkerContext context) => _factory(context);

        public IReadOnlyList<string> Validate(IConfigurationSection configuration)
            => _validate is null ? [] : _validate(configuration) ?? [];
    }
}
