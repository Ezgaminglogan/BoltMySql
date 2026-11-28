using System.Collections;
using System.Data.Common;
using BoltMySql.Mapping;
using Xunit;

namespace BoltMySql.Tests.Unit;

public class EntityMapAndTypeMapTests
{
    [Fact]
    public void EntityMap_MapsAttributesAndSkipsIgnoredAndReadOnlyProperties()
    {
        var map = EntityMap.For<Client>();

        Assert.Equal("clients", map.TableName);
        Assert.Equal("`clients`", map.QuotedTable);
        Assert.NotNull(map.KeyColumn);
        Assert.Equal("Id", map.KeyColumn!.ColumnName);
        Assert.True(map.KeyColumn.IsAutoIncrement);
        Assert.DoesNotContain(map.Columns, c => c.PropertyName == nameof(Client.DisplayLabel));
        Assert.DoesNotContain(map.Columns, c => c.PropertyName == nameof(Client.TransientNote));
        Assert.DoesNotContain(map.InsertColumns, c => c.IsAutoIncrement);
        Assert.DoesNotContain(map.UpdateColumns, c => c.IsKey);

        Assert.Equal(2, map.Indexes.Count);
        Assert.Contains(map.Indexes, i => i.Column.ColumnName == "FullName" && !i.IsUnique && i.Name == "IX_clients_FullName");
        Assert.Contains(map.Indexes, i => i.Column.ColumnName == "Phone" && i.IsUnique && i.Name == "UX_clients_Phone");
    }

    [Fact]
    public void EntityMap_RejectsMultipleKeysAndInvalidAutoIncrement()
    {
        Assert.Throws<InvalidOperationException>(() => EntityMap.For<DuplicateKeyEntity>());
        Assert.Throws<InvalidOperationException>(() => EntityMap.For<InvalidAutoIncrementEntity>());
    }

    [Fact]
    public void CompiledMapper_ReadsAllSupportedTypesFromDataReaderWithoutReflection()
    {
        var guid = Guid.NewGuid();
        var created = new DateTime(2026, 5, 1, 14, 30, 15, DateTimeKind.Utc);
        var recorded = new DateTime(2026, 5, 2, 8, 0, 0, DateTimeKind.Utc);
        var birth = new DateTime(1995, 11, 20);
        var bytes = new byte[] { 1, 2, 3, 255 };

        var reader = new InMemoryDataReader(
            new[]
            {
                "Id", "IntCol", "NullableIntCol", "ShortCol", "ByteCol", "BoolCol",
                "DefaultDecimalCol", "CustomDecimalCol", "DoubleCol", "FloatCol",
                "DefaultStringCol", "RequiredShortString", "Notes", "LongPayload",
                "ExternalId", "CreatedAt", "RecordedAt", "BirthDate", "Status", "RawBlob"
            },
            new object?[]
            {
                42L, 7, DBNull.Value, (short)3, (byte)9, (sbyte)1,
                123.45m, 9.8765m, 3.14, 1.5f,
                DBNull.Value, "hello", "some text", "very long text",
                guid.ToString("D"), created, recorded, birth, (int)LoanStatus.PaidOff, bytes
            });

        Assert.True(reader.Read());
        var ordinals = CompiledMapper<AllTypesEntity>.ResolveOrdinals(reader);
        var entity = CompiledMapper<AllTypesEntity>.Reader(reader, ordinals);

        Assert.Equal(42L, entity.Id);
        Assert.Equal(7, entity.IntCol);
        Assert.Null(entity.NullableIntCol);
        Assert.Equal((short)3, entity.ShortCol);
        Assert.Equal((byte)9, entity.ByteCol);
        Assert.True(entity.BoolCol);
        Assert.Equal(123.45m, entity.DefaultDecimalCol);
        Assert.Equal(9.8765m, entity.CustomDecimalCol);
        Assert.Equal(3.14, entity.DoubleCol);
        Assert.Equal(1.5f, entity.FloatCol);
        Assert.Null(entity.DefaultStringCol);
        Assert.Equal("hello", entity.RequiredShortString);
        Assert.Equal("some text", entity.Notes);
        Assert.Equal("very long text", entity.LongPayload);
        Assert.Equal(guid, entity.ExternalId);
        Assert.Equal(created, entity.CreatedAt);
        Assert.Equal(new DateTimeOffset(recorded, TimeSpan.Zero), entity.RecordedAt);
        Assert.Equal(new DateOnly(1995, 11, 20), entity.BirthDate);
        Assert.Equal(LoanStatus.PaidOff, entity.Status);
        Assert.Equal(bytes, entity.RawBlob);
    }

    [Fact]
    public void CompiledMapper_KeySetterUpdatesKeyProperty()
    {
        var client = new Client { FullName = "Ana" };
        CompiledMapper<Client>.KeySetter!(client, 99L);
        Assert.Equal(99L, client.Id);
    }

    private sealed class InMemoryDataReader : DbDataReader
    {
        private readonly string[] _columns;
        private readonly object?[] _row;
        private bool _read;

        public InMemoryDataReader(string[] columns, object?[] row)
        {
            _columns = columns;
            _row = row;
        }

        public override int FieldCount => _columns.Length;
        public override bool HasRows => true;
        public override bool IsClosed => false;
        public override int RecordsAffected => 0;
        public override int Depth => 0;

        public override bool Read()
        {
            if (_read) return false;
            _read = true;
            return true;
        }

        public override string GetName(int ordinal) => _columns[ordinal];
        public override int GetOrdinal(string name) => Array.FindIndex(_columns, c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
        public override object GetValue(int ordinal) => _row[ordinal] ?? DBNull.Value;
        public override bool IsDBNull(int ordinal) => _row[ordinal] == null || _row[ordinal] is DBNull;

        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));
        public override bool GetBoolean(int ordinal) => Convert.ToBoolean(GetValue(ordinal));
        public override byte GetByte(int ordinal) => Convert.ToByte(GetValue(ordinal));
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotImplementedException();
        public override char GetChar(int ordinal) => Convert.ToChar(GetValue(ordinal));
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotImplementedException();
        public override string GetDataTypeName(int ordinal) => GetFieldType(ordinal).Name;
        public override DateTime GetDateTime(int ordinal) => Convert.ToDateTime(GetValue(ordinal));
        public override decimal GetDecimal(int ordinal) => Convert.ToDecimal(GetValue(ordinal));
        public override double GetDouble(int ordinal) => Convert.ToDouble(GetValue(ordinal));
        public override Type GetFieldType(int ordinal) => GetValue(ordinal).GetType();
        public override float GetFloat(int ordinal) => Convert.ToSingle(GetValue(ordinal));
        public override Guid GetGuid(int ordinal) => (Guid)GetValue(ordinal);
        public override short GetInt16(int ordinal) => Convert.ToInt16(GetValue(ordinal));
        public override int GetInt32(int ordinal) => Convert.ToInt32(GetValue(ordinal));
        public override long GetInt64(int ordinal) => Convert.ToInt64(GetValue(ordinal));
        public override string GetString(int ordinal) => Convert.ToString(GetValue(ordinal)) ?? "";
        public override int GetValues(object[] values) => throw new NotImplementedException();
        public override bool NextResult() => false;
        public override IEnumerator GetEnumerator() => throw new NotImplementedException();
    }
}
