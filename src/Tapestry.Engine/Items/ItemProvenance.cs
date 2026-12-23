using System.Collections;
using System.Globalization;

namespace Tapestry.Engine.Items;

/// <summary>What one item instance remembers about where it came from.</summary>
/// <param name="SourceKind">How it entered the world: one of the kinds on <see cref="ItemProvenance"/>.</param>
/// <param name="SourceId">The template of the mob or shopkeeper, or the room, it came from.</param>
/// <param name="SourceInstance">The one mob that was carrying it when it entered the world.</param>
/// <param name="Remains">The container it went into straight from that mob, until a player takes it.</param>
/// <param name="FirstLooter">The character who first took it out of the world. Never changes.</param>
/// <param name="FirstLootedAt">When that happened, in UTC.</param>
public sealed record ProvenanceRecord(
    string? SourceKind,
    string? SourceId,
    Guid? SourceInstance,
    Guid? Remains,
    Guid? FirstLooter,
    DateTimeOffset? FirstLootedAt);

/// <summary>
/// The record lives on the item instance as one saved property, so it goes wherever the item
/// goes: through trades, drops, containers, and a save and load. Only engine code writes it.
/// </summary>
public static class ItemProvenance
{
    public const string Property = "provenance";

    public const string Mob = "mob";
    public const string Shop = "shop";
    public const string Grant = "grant";
    public const string World = "world";
    public const string Script = "script";

    private const string SourceKindKey = "source_kind";
    private const string SourceIdKey = "source_id";
    private const string SourceInstanceKey = "source_instance";
    private const string RemainsKey = "remains";
    private const string FirstLooterKey = "first_looter";
    private const string FirstLootedAtKey = "first_looted_at";
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public static ProvenanceRecord Read(Entity item)
    {
        var map = Map(item);
        return new ProvenanceRecord(
            map.GetValueOrDefault(SourceKindKey),
            map.GetValueOrDefault(SourceIdKey),
            Id(map, SourceInstanceKey),
            Id(map, RemainsKey),
            Id(map, FirstLooterKey),
            DateTimeOffset.TryParseExact(map.GetValueOrDefault(FirstLootedAtKey), TimeFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when) ? when : null);
    }

    /// <summary>Records where a new instance came from. The first record stands.</summary>
    public static void StampSource(Entity item, string kind, string? id = null, Guid? instance = null)
    {
        var map = Map(item);
        if (map.ContainsKey(SourceKindKey))
        {
            return;
        }

        map[SourceKindKey] = kind;
        if (!string.IsNullOrEmpty(id))
        {
            map[SourceIdKey] = id;
        }
        if (instance.HasValue)
        {
            map[SourceInstanceKey] = instance.Value.ToString();
        }
        item.SetProperty(Property, map);
    }

    /// <summary>
    /// Records the source of an instance created straight onto something. On a mob the mob is
    /// the source. On anything else the source is <paramref name="otherwise"/>.
    /// </summary>
    public static void StampCarried(Entity item, Entity carrier, string otherwise)
    {
        if (carrier.Type == EntityTypes.Npc)
        {
            StampSource(item, Mob, carrier.GetProperty<string>(CommonProperties.TemplateId), carrier.Id);
        }
        else
        {
            StampSource(item, otherwise);
        }
    }

    /// <summary>
    /// A mob's things have gone into a container, which is what dying looks like. An item that
    /// goes there straight from the mob it entered the world on, untouched by any player, can
    /// be looted from that container once.
    /// </summary>
    internal static void MarkRemains(Entity from, Entity container, Entity item)
    {
        if (from.Type != EntityTypes.Npc || container.Type != EntityTypes.Container)
        {
            return;
        }

        var record = Read(item);
        if (record.SourceKind != Mob || record.SourceInstance != from.Id || record.FirstLooter.HasValue)
        {
            return;
        }

        var map = Map(item);
        map[RemainsKey] = container.Id.ToString();
        item.SetProperty(Property, map);
    }

    /// <summary>
    /// Records the first player to take the item, once. Returns the template of the mob it was
    /// looted from when this take is a loot: the first take, out of that mob's remains.
    /// </summary>
    internal static string? MarkTaken(Entity taker, Entity item, Entity? container, DateTimeOffset now)
    {
        if (taker.Type != EntityTypes.Player)
        {
            return null;
        }

        var record = Read(item);
        if (record.FirstLooter.HasValue)
        {
            return null;
        }

        var map = Map(item);
        map[FirstLooterKey] = taker.Id.ToString();
        map[FirstLootedAtKey] = now.ToUniversalTime().ToString(TimeFormat, CultureInfo.InvariantCulture);
        map.Remove(RemainsKey);
        item.SetProperty(Property, map);

        var looted = container != null && record.Remains == container.Id && record.SourceKind == Mob;
        return looted ? record.SourceId ?? "" : null;
    }

    private static Guid? Id(Dictionary<string, string> map, string key) =>
        Guid.TryParse(map.GetValueOrDefault(key), out var id) ? id : null;

    // Always a copy: the stored map is never edited in place.
    private static Dictionary<string, string> Map(Entity item)
    {
        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        if (item.GetProperty<object>(Property) is IDictionary stored)
        {
            foreach (DictionaryEntry entry in stored)
            {
                if (entry.Key is string key && entry.Value != null)
                {
                    copy[key] = entry.Value.ToString() ?? "";
                }
            }
        }
        return copy;
    }
}
