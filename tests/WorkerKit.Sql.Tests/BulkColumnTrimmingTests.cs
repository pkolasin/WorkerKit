using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using WorkerKit.Sql;

namespace WorkerKit.Sql.Tests;

public sealed class BulkColumnTrimmingTests
{
    private const DynamicallyAccessedMemberTypes Expected =
        DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties;

    [Fact]
    public void Clr_type_storage_has_the_same_trimming_annotation_as_the_property()
    {
        var property = typeof(BulkColumn<string>).GetProperty(nameof(BulkColumn<string>.ClrType))!;
        Assert.Equal(Expected, property.GetCustomAttribute<DynamicallyAccessedMembersAttribute>()?.MemberTypes);

        var field = Assert.Single(
            typeof(BulkColumn<string>).GetFields(BindingFlags.Instance | BindingFlags.NonPublic),
            candidate => candidate.FieldType == typeof(Type));
        Assert.Equal(Expected, field.GetCustomAttribute<DynamicallyAccessedMembersAttribute>()?.MemberTypes);
    }

    [Fact]
    public void Clr_type_unwraps_nullable_value_types()
    {
        var nullable = BulkColumn<Row>.For("Count", static row => row.Count);
        var text = BulkColumn<Row>.For("Name", static row => row.Name);
        var direct = new BulkColumn<Row>("Direct", typeof(int?), static row => row.Count);

        Assert.Equal(typeof(int), nullable.ClrType);
        Assert.Equal(typeof(int), nullable.Definition.ClrType);
        Assert.Equal(typeof(int), direct.ClrType);
        Assert.Equal(typeof(string), text.ClrType);
    }

    private sealed record Row(int? Count, string Name);
}
