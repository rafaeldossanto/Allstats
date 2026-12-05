using System.Globalization;
using System.Text.Json;
using Allstats.Core.Security;
using Allstats.Data.Documents;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Allstats.Data.Repositories;

/// <summary>The raw points of one data type on one local day, in plain JSON, as the collector writes them. Never log them.</summary>
/// <param name="DataType">The API's data type id, path form.</param>
/// <param name="Day">The local civil day, <c>yyyy-MM-dd</c>.</param>
/// <param name="Points">Each point's JSON object, as the API sent it.</param>
public sealed record HealthPointsData(string DataType, string Day, IReadOnlyList<string> Points);

/// <summary>Daily roll-ups of every data type (<c>health_rollups_daily</c>).</summary>
public interface IHealthRollupRepository
{
    /// <summary>Upserts by (<c>dataType</c>, <c>day</c>). Returns the number submitted.</summary>
    Task<int> UpsertAsync(IReadOnlyCollection<HealthRollupDocument> rollups, CancellationToken cancellationToken = default);

    /// <summary>The roll-ups of one type from <paramref name="fromDay"/> to <paramref name="toDay"/> (both included), ascending.</summary>
    Task<IReadOnlyList<HealthRollupDocument>> GetRangeAsync(string dataType, string fromDay, string toDay, CancellationToken cancellationToken = default);
}

/// <summary>5-minute roll-ups, one document per type and day (<c>health_intraday</c>).</summary>
public interface IHealthIntradayRepository
{
    /// <summary>Upserts by (<c>dataType</c>, <c>day</c>): the day's windows are replaced. Returns the number submitted.</summary>
    Task<int> UpsertAsync(IReadOnlyCollection<HealthIntradayDocument> days, CancellationToken cancellationToken = default);

    /// <summary>The days of one type from <paramref name="fromDay"/> to <paramref name="toDay"/> (both included), ascending.</summary>
    Task<IReadOnlyList<HealthIntradayDocument>> GetRangeAsync(string dataType, string fromDay, string toDay, CancellationToken cancellationToken = default);
}

/// <summary>Raw points, one encrypted document per type and day (<c>health_points</c>), encrypted at this boundary.</summary>
public interface IHealthPointRepository
{
    /// <summary>Encrypts and upserts by (<c>dataType</c>, <c>day</c>): the day's points are replaced. Returns the number submitted.</summary>
    Task<int> UpsertAsync(IReadOnlyCollection<HealthPointsData> days, CancellationToken cancellationToken = default);

    /// <summary>The decrypted days of one type from <paramref name="fromDay"/> to <paramref name="toDay"/> (both included), ascending.</summary>
    Task<IReadOnlyList<HealthPointsData>> GetRangeAsync(string dataType, string fromDay, string toDay, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IHealthRollupRepository" />
public sealed class HealthRollupRepository : RepositoryBase<HealthRollupDocument>, IHealthRollupRepository
{
    /// <summary>Creates the repository.</summary>
    public HealthRollupRepository(AllstatsDatabase database)
        : base(database, CollectionNames.HealthRollupsDaily)
    {
    }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyCollection<HealthRollupDocument> rollups, CancellationToken cancellationToken = default) =>
        UpsertManyAsync(rollups, d => Key(d.DataType, d.Day), cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<HealthRollupDocument>> GetRangeAsync(string dataType, string fromDay, string toDay, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<HealthRollupDocument> f = Builders<HealthRollupDocument>.Filter;
        return await Collection.Find(f.And(f.Eq(x => x.DataType, dataType), f.Gte(x => x.Day, fromDay), f.Lte(x => x.Day, toDay)))
            .SortBy(x => x.Day).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private static FilterDefinition<HealthRollupDocument> Key(string dataType, string day)
    {
        FilterDefinitionBuilder<HealthRollupDocument> f = Builders<HealthRollupDocument>.Filter;
        return f.And(f.Eq(x => x.DataType, dataType), f.Eq(x => x.Day, day));
    }
}

/// <inheritdoc cref="IHealthIntradayRepository" />
public sealed class HealthIntradayRepository : RepositoryBase<HealthIntradayDocument>, IHealthIntradayRepository
{
    /// <summary>Creates the repository.</summary>
    public HealthIntradayRepository(AllstatsDatabase database)
        : base(database, CollectionNames.HealthIntraday)
    {
    }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyCollection<HealthIntradayDocument> days, CancellationToken cancellationToken = default) =>
        UpsertManyAsync(days, d => Key(d.DataType, d.Day), cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<HealthIntradayDocument>> GetRangeAsync(string dataType, string fromDay, string toDay, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<HealthIntradayDocument> f = Builders<HealthIntradayDocument>.Filter;
        return await Collection.Find(f.And(f.Eq(x => x.DataType, dataType), f.Gte(x => x.Day, fromDay), f.Lte(x => x.Day, toDay)))
            .SortBy(x => x.Day).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private static FilterDefinition<HealthIntradayDocument> Key(string dataType, string day)
    {
        FilterDefinitionBuilder<HealthIntradayDocument> f = Builders<HealthIntradayDocument>.Filter;
        return f.And(f.Eq(x => x.DataType, dataType), f.Eq(x => x.Day, day));
    }
}

/// <inheritdoc cref="IHealthPointRepository" />
public sealed class HealthPointRepository : RepositoryBase<HealthPointsDocument>, IHealthPointRepository
{
    /// <summary>Encryption context of the points field.</summary>
    public const string PointsContext = "health_points.points";

    private readonly IFieldProtector _protector;

    /// <summary>Creates the repository.</summary>
    public HealthPointRepository(AllstatsDatabase database, IFieldProtector protector)
        : base(database, CollectionNames.HealthPoints)
    {
        _protector = protector;
    }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyCollection<HealthPointsData> days, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(days);
        List<HealthPointsDocument> documents = days.Select(Encrypt).ToList();
        return UpsertManyAsync(documents, d => Key(d.DataType, d.Day), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HealthPointsData>> GetRangeAsync(string dataType, string fromDay, string toDay, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<HealthPointsDocument> f = Builders<HealthPointsDocument>.Filter;
        List<HealthPointsDocument> documents = await Collection
            .Find(f.And(f.Eq(x => x.DataType, dataType), f.Gte(x => x.Day, fromDay), f.Lte(x => x.Day, toDay)))
            .SortBy(x => x.Day).ToListAsync(cancellationToken).ConfigureAwait(false);
        return documents.Select(Decrypt).ToList();
    }

    private HealthPointsDocument Encrypt(HealthPointsData data) => new()
    {
        DataType = data.DataType,
        Day = data.Day,
        Count = data.Points.Count,
        PointsCipher = _protector.Protect("[" + string.Join(',', data.Points) + "]", PointsContext),
    };

    private HealthPointsData Decrypt(HealthPointsDocument document)
    {
        string json = _protector.Unprotect(document.PointsCipher, PointsContext);
        using JsonDocument array = JsonDocument.Parse(json);
        List<string> points = array.RootElement.EnumerateArray().Select(p => p.GetRawText()).ToList();
        return new HealthPointsData(document.DataType, document.Day, points);
    }

    private static FilterDefinition<HealthPointsDocument> Key(string dataType, string day)
    {
        FilterDefinitionBuilder<HealthPointsDocument> f = Builders<HealthPointsDocument>.Filter;
        return f.And(f.Eq(x => x.DataType, dataType), f.Eq(x => x.Day, day));
    }
}

/// <summary>
/// Turns the API's JSON value objects into BSON for <see cref="HealthRollupDocument.Values"/> and
/// <see cref="HealthIntradayWindow.Values"/>. The API sends <c>int64</c> fields as text (<c>"8430"</c>), so text that is a
/// plain number becomes a number (an integer as <c>Int64</c>, anything else as <c>Double</c>); other text, booleans, objects and
/// arrays are kept as they are.
/// </summary>
public static class HealthBson
{
    /// <summary>Converts a JSON object. Anything that is not an object gives an empty document.</summary>
    public static BsonDocument FromJson(JsonElement value)
    {
        var document = new BsonDocument();
        if (value.ValueKind != JsonValueKind.Object)
        {
            return document;
        }

        foreach (JsonProperty property in value.EnumerateObject())
        {
            document[property.Name] = Convert(property.Value);
        }

        return document;
    }

    private static BsonValue Convert(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => FromJson(value),
        JsonValueKind.Array => new BsonArray(value.EnumerateArray().Select(Convert)),
        JsonValueKind.Number => value.TryGetInt64(out long integer) ? new BsonInt64(integer) : new BsonDouble(value.GetDouble()),
        JsonValueKind.String => Text(value.GetString() ?? ""),
        JsonValueKind.True => BsonBoolean.True,
        JsonValueKind.False => BsonBoolean.False,
        _ => BsonNull.Value,
    };

    private static BsonValue Text(string text)
    {
        if (text.Length > 0 && (char.IsAsciiDigit(text[0]) || text[0] == '-'))
        {
            if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long integer))
            {
                return new BsonInt64(integer);
            }

            if (double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out double number))
            {
                return new BsonDouble(number);
            }
        }

        return new BsonString(text);
    }
}
