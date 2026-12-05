using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Conventions;
using MongoDB.Bson.Serialization.Serializers;

namespace Allstats.Data;

/// <summary>Process-wide BSON rules. Idempotent: the first call registers, later calls do nothing.</summary>
internal static class MongoSetup
{
    private static readonly object Gate = new();
    private static bool _registered;

    public static void Register()
    {
        lock (Gate)
        {
            if (_registered)
            {
                return;
            }

            // Money is decimal and stored as Decimal128. Nullable decimals resolve this serializer through the registry.
            BsonSerializer.RegisterSerializer(new DecimalSerializer(BsonType.Decimal128));

            // Instants are UTC and stored as BSON dates (TTL indexes need real dates).
            BsonSerializer.RegisterSerializer(new DateTimeOffsetSerializer(BsonType.DateTime));

            BsonSerializer.RegisterSerializer(new GuidSerializer(GuidRepresentation.Standard));

            var pack = new ConventionPack
            {
                new CamelCaseElementNameConvention(),
                new IgnoreExtraElementsConvention(true),
                new IgnoreIfNullConvention(true),
                new EnumRepresentationConvention(BsonType.String),
            };
            ConventionRegistry.Register("Allstats", pack, type => type.Namespace?.StartsWith("Allstats.Data", StringComparison.Ordinal) == true);

            _registered = true;
        }
    }
}
