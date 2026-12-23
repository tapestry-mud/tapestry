using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Microsoft.Extensions.Logging;
using Tapestry.Engine;
using Tapestry.Engine.Interactions;
using Tapestry.Engine.Registration;
using Tapestry.Scripting.Services;
using Tapestry.Shared;
using JintEngine = Jint.Engine;

namespace Tapestry.Scripting.Modules;

/// <summary>
/// tapestry.interactions: something a player can do in one room, to one kind of NPC, or to
/// one kind of item, when only a script can judge it. It is not a command.
/// </summary>
public class InteractionsModule : IJintApiModule
{
    private readonly InteractionRegistry _registry;
    private readonly InteractionService _service;
    private readonly RegistrationPolicy _registrationPolicy;
    private readonly World _world;
    private readonly ApiMessaging _messaging;
    private readonly ILogger<InteractionsModule> _logger;

    private readonly PackContext? _packContext;

    public InteractionsModule(
        InteractionRegistry registry,
        InteractionService service,
        RegistrationPolicy registrationPolicy,
        World world,
        ApiMessaging messaging,
        ILogger<InteractionsModule> logger,
        PackContext? packContext = null)
    {
        _packContext = packContext;
        _registry = registry;
        _service = service;
        _registrationPolicy = registrationPolicy;
        _world = world;
        _messaging = messaging;
        _logger = logger;
    }

    public string Namespace => "interactions";

    public object Build(JintEngine engine)
    {
        return new
        {
            register = new Action<JsValue>(definition => { Register(engine, definition); }),
            listFor = new Func<string, object[]>(ListFor),
        };
    }

    private object[] ListFor(string entityIdStr)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return [];
        }
        var entity = _world.GetEntity(entityId);
        if (entity == null)
        {
            return [];
        }
        return _service.ListFor(entity)
            .Select(listing => (object)new
            {
                command = listing.Command,
                on = listing.On,
                kind = listing.Kind,
                questId = listing.QuestId,
                questRole = listing.QuestRole,
                questName = listing.QuestName,
            })
            .ToArray();
    }

    private static string? Text(ObjectInstance obj, string key)
    {
        var value = obj.Get(key);
        return value.Type == Types.String && !string.IsNullOrWhiteSpace(value.ToString()) ? value.ToString() : null;
    }

    private void Register(JintEngine engine, JsValue definition)
    {
        if (definition is not ObjectInstance obj)
        {
            throw new InvalidOperationException("interactions.register takes one object");
        }

        var verb = Text(obj, "verb");
        var command = Text(obj, "command");
        var label = verb ?? command ?? "(unnamed)";
        if ((verb == null) == (command == null))
        {
            throw new InvalidOperationException($"interaction '{label}': needs a verb or a command, and not both");
        }

        var places = new (InteractionPlace Place, string? Id)[]
        {
            (InteractionPlace.Room, Text(obj, "room")),
            (InteractionPlace.Npc, Text(obj, "npc")),
            (InteractionPlace.Item, Text(obj, "item")),
        }.Where(p => p.Id != null).ToList();
        if (places.Count != 1)
        {
            throw new InvalidOperationException($"interaction '{label}': needs exactly one of a room, an npc or an item");
        }
        var (place, placeId) = places[0];

        var handler = obj.Get("handler");
        if (handler.Type != Types.Object || handler is not ObjectInstance)
        {
            throw new InvalidOperationException($"interaction '{label}': needs a handler function");
        }
        var when = obj.Get("when");
        var hasWhen = when.Type != Types.Undefined && when.Type != Types.Null;

        var hidden = Text(obj, "hint") switch
        {
            null or "active" => false,
            "never" => true,
            var other => throw new InvalidOperationException($"interaction '{label}': hint must be 'active' or 'never', got '{other}'"),
        };
        var pace = Text(obj, "pace") switch
        {
            null or "free" => InteractionPace.Free,
            "battle" => InteractionPace.Battle,
            "calm" => InteractionPace.Calm,
            var other => throw new InvalidOperationException($"interaction '{label}': pace must be 'free', 'battle' or 'calm', got '{other}'"),
        };
        var priorityVal = obj.Get("priority");
        var priority = priorityVal.Type == Types.Number ? (int)(double)priorityVal.ToObject()! : 0;

        var owner = engine.CurrentPackOwner();
        var sourceFile = engine.CurrentSourceFile();
        var words = string.Join(' ', InteractionRegistry.Words(verb));
        if (verb != null && words.Length == 0)
        {
            throw new InvalidOperationException($"interaction '{label}': its verb has no words in it");
        }
        var name = $"{owner}/{place.ToString().ToLowerInvariant()}:{placeId}/{(verb != null ? words : "on " + command!.ToLowerInvariant())}";

        var interaction = new Interaction
        {
            Name = name,
            Owner = owner,
            SourceFile = sourceFile,
            Source = "script",
            Lenient = _packContext?.LenientPacks.Contains(owner) == true,
            Verb = verb,
            Command = command,
            Place = place,
            PlaceId = placeId!,
            Pace = pace,
            Hidden = hidden,
            Priority = priority,
            Check = (player, target) =>
            {
                if (!hasWhen)
                {
                    return InteractionCheck.Live;
                }
                try
                {
                    var answer = engine.Invoke(when, null, new object?[] { ActorObject(player), TargetObject(target) });
                    if (answer.Type == Types.Boolean)
                    {
                        return (bool)answer.ToObject()! ? InteractionCheck.Live : InteractionCheck.None;
                    }
                    return answer.Type == Types.String
                        ? InteractionCheck.Say(Tapestry.Engine.Rules.BuiltinRules.TellText(answer.ToString()))
                        : InteractionCheck.None;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "when() failed for interaction '{Name}'", name);
                    return InteractionCheck.None;
                }
            },
            Run = (player, target) =>
            {
                engine.Invoke(handler, null, new object?[] { ActorObject(player), TargetObject(target) });
            },
        };

        // Through the seal like every other kind. The owner is part of the name, so two packs
        // never collide. The same pack declaring the same thing twice is a located boot error.
        _registrationPolicy.Record(new RegistrationCandidate(
            Kind: "interaction",
            Name: name,
            Owner: owner,
            IsOverride: false,
            Commit: () => _registry.Register(interaction),
            SourceFile: sourceFile,
            Line: 0));
    }

    private object ActorObject(Entity player)
    {
        var roomId = player.LocationRoomId ?? "";
        return new
        {
            entityId = player.Id.ToString(),
            name = player.Name,
            roomId = roomId,
            source = "player",
            send = new Action<string>(text => { _messaging.Send(player.Id, text); }),
            sendToRoom = new Action<string>(text =>
            {
                if (roomId.Length > 0)
                {
                    _messaging.SendToRoomExcept(roomId, player.Id.ToString(), text);
                }
            }),
            hasRole = new Func<string, bool>(player.HasRole),
            hasTag = new Func<string, bool>(player.HasTag),
        };
    }

    private static object? TargetObject(Entity? target)
    {
        if (target == null)
        {
            return null;
        }
        return new
        {
            id = target.Id.ToString(),
            name = target.Name,
            type = target.Type,
            templateId = target.GetProperty<string>(CommonProperties.TemplateId),
        };
    }
}
