using NpgsqlTypes;
using WorkerKit.Sql.PostgreSql;

namespace WorkerKit.Sql.Tests;

public sealed class NpgsqlCopyMappingTests
{
    [Theory]
    [InlineData("timestamptz", NpgsqlDbType.TimestampTz)]
    [InlineData("TIMESTAMPTZ", NpgsqlDbType.TimestampTz)]
    [InlineData(" timestamp with time zone ", NpgsqlDbType.TimestampTz)]
    [InlineData("timestamp", NpgsqlDbType.Timestamp)]
    [InlineData("timestamp without time zone", NpgsqlDbType.Timestamp)]
    [InlineData("date", NpgsqlDbType.Date)]
    [InlineData("jsonb", NpgsqlDbType.Jsonb)]
    [InlineData("json", NpgsqlDbType.Json)]
    [InlineData("char(64)", NpgsqlDbType.Char)]
    [InlineData("character(8)", NpgsqlDbType.Char)]
    [InlineData("bpchar", NpgsqlDbType.Char)]
    [InlineData("varchar(100)", NpgsqlDbType.Varchar)]
    [InlineData("character varying(20)", NpgsqlDbType.Varchar)]
    [InlineData("text", NpgsqlDbType.Text)]
    [InlineData("citext", NpgsqlDbType.Citext)]
    [InlineData("xml", NpgsqlDbType.Xml)]
    [InlineData("uuid", NpgsqlDbType.Uuid)]
    [InlineData("bytea", NpgsqlDbType.Bytea)]
    [InlineData("numeric(18,2)", NpgsqlDbType.Numeric)]
    [InlineData("decimal(10, 2)", NpgsqlDbType.Numeric)]
    [InlineData("smallint", NpgsqlDbType.Smallint)]
    [InlineData("int2", NpgsqlDbType.Smallint)]
    [InlineData("integer", NpgsqlDbType.Integer)]
    [InlineData("int4", NpgsqlDbType.Integer)]
    [InlineData("bigint", NpgsqlDbType.Bigint)]
    [InlineData("int8", NpgsqlDbType.Bigint)]
    [InlineData("real", NpgsqlDbType.Real)]
    [InlineData("float4", NpgsqlDbType.Real)]
    [InlineData("double precision", NpgsqlDbType.Double)]
    [InlineData("float8", NpgsqlDbType.Double)]
    [InlineData("boolean", NpgsqlDbType.Boolean)]
    [InlineData("bool", NpgsqlDbType.Boolean)]
    public void SqlType_maps_onto_the_binary_copy_type(string sqlType, NpgsqlDbType expected)
    {
        Assert.True(NpgsqlCopyMapping.TryMapSqlType(sqlType, out var mapped));
        Assert.Equal(expected, mapped);
        Assert.Equal(expected, NpgsqlCopyMapping.ResolveDbType(sqlType, "ignored"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-type")]
    public void Unknown_or_empty_SqlType_falls_back_to_the_CLR_type(string? sqlType)
    {
        Assert.False(NpgsqlCopyMapping.TryMapSqlType(sqlType, out _));
        Assert.Equal(NpgsqlDbType.Timestamp, NpgsqlCopyMapping.ResolveDbType(sqlType, DateTime.UtcNow));
        Assert.Equal(NpgsqlDbType.Text, NpgsqlCopyMapping.ResolveDbType(sqlType, "code"));
    }

    [Fact]
    public void Default_DateTime_copy_type_matches_the_temporary_table_timestamp_column()
    {
        Assert.Equal("timestamp", PostgreSqlTypeNames.Format(typeof(DateTime)));
        Assert.Equal(NpgsqlDbType.Timestamp, NpgsqlCopyMapping.MapClrType(typeof(DateTime)));
        Assert.Equal("timestamptz", PostgreSqlTypeNames.Format(typeof(DateTimeOffset)));
        Assert.Equal(NpgsqlDbType.TimestampTz, NpgsqlCopyMapping.MapClrType(typeof(DateTimeOffset)));
        Assert.Equal("date", PostgreSqlTypeNames.Format(typeof(DateOnly)));
        Assert.Equal(NpgsqlDbType.Date, NpgsqlCopyMapping.MapClrType(typeof(DateOnly)));
        Assert.Equal("text", PostgreSqlTypeNames.Format(typeof(string)));
        Assert.Equal(NpgsqlDbType.Text, NpgsqlCopyMapping.MapClrType(typeof(string)));
    }

    [Fact]
    public void DateTime_Kind_is_adjusted_for_timestamp_and_timestamptz()
    {
        var utc = new DateTime(2026, 4, 1, 12, 0, 0, DateTimeKind.Utc);
        var unspecified = new DateTime(2026, 4, 1, 12, 0, 0, DateTimeKind.Unspecified);
        var local = new DateTime(2026, 4, 1, 12, 0, 0, DateTimeKind.Local);

        var asTimestampTz = Assert.IsType<DateTime>(NpgsqlCopyMapping.ConvertValue(unspecified, NpgsqlDbType.TimestampTz));
        Assert.Equal(DateTimeKind.Utc, asTimestampTz.Kind);
        Assert.Equal(unspecified.Ticks, asTimestampTz.Ticks);

        var localAsTimestampTz = Assert.IsType<DateTime>(NpgsqlCopyMapping.ConvertValue(local, NpgsqlDbType.TimestampTz));
        Assert.Equal(DateTimeKind.Utc, localAsTimestampTz.Kind);
        Assert.Equal(local.ToUniversalTime(), localAsTimestampTz);

        var utcAsTimestamp = Assert.IsType<DateTime>(NpgsqlCopyMapping.ConvertValue(utc, NpgsqlDbType.Timestamp));
        Assert.Equal(DateTimeKind.Unspecified, utcAsTimestamp.Kind);
        Assert.Equal(utc.Ticks, utcAsTimestamp.Ticks);

        var unspecifiedAsTimestamp = Assert.IsType<DateTime>(NpgsqlCopyMapping.ConvertValue(unspecified, NpgsqlDbType.Timestamp));
        Assert.Equal(DateTimeKind.Unspecified, unspecifiedAsTimestamp.Kind);
        Assert.Equal(unspecified, unspecifiedAsTimestamp);

        var defaultUtc = Assert.IsType<DateTime>(
            NpgsqlCopyMapping.ConvertValue(utc, NpgsqlCopyMapping.ResolveDbType(null, utc)));
        Assert.Equal(DateTimeKind.Unspecified, defaultUtc.Kind);
    }

    [Fact]
    public void DateTime_and_DateTimeOffset_convert_to_date_when_SqlType_is_date()
    {
        var instant = new DateTime(2026, 4, 1, 15, 30, 0, DateTimeKind.Utc);
        Assert.Equal(new DateOnly(2026, 4, 1), NpgsqlCopyMapping.ConvertValue(instant, NpgsqlDbType.Date));

        var offset = new DateTimeOffset(2026, 4, 1, 23, 0, 0, TimeSpan.FromHours(-2));
        Assert.Equal(new DateOnly(2026, 4, 2), NpgsqlCopyMapping.ConvertValue(offset, NpgsqlDbType.Date));

        var timestamptz = Assert.IsType<DateTimeOffset>(
            NpgsqlCopyMapping.ConvertValue(offset, NpgsqlDbType.TimestampTz));
        Assert.Equal(TimeSpan.Zero, timestamptz.Offset);
        Assert.Equal(offset.UtcDateTime, timestamptz.UtcDateTime);
    }

    [Fact]
    public void Byte_and_uuid_text_convert_when_the_column_type_requires_it()
    {
        Assert.Equal((short)7, NpgsqlCopyMapping.ConvertValue((byte)7, NpgsqlDbType.Smallint));
        var id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        Assert.Equal(id, NpgsqlCopyMapping.ConvertValue(id.ToString(), NpgsqlDbType.Uuid));
        Assert.Equal("payload", NpgsqlCopyMapping.ConvertValue("payload", NpgsqlDbType.Jsonb));
        Assert.Equal("payload", NpgsqlCopyMapping.ConvertValue("payload", NpgsqlDbType.Varchar));
        Assert.Equal("payload", NpgsqlCopyMapping.ConvertValue("payload", NpgsqlDbType.Char));
    }
}
