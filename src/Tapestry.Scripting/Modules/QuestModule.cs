using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Tapestry.Engine;
using Tapestry.Engine.Quests;
using Tapestry.Engine.Registration;
using Tapestry.Engine.Rules;
using JintEngine = Jint.Engine;

namespace Tapestry.Scripting.Modules;

public class QuestModule : IJintApiModule
{
    private readonly QuestService _questService;
    private readonly QuestRegistry _questRegistry;
    private readonly World _world;
    private readonly QuestScriptLoader _scriptLoader;
    private readonly QuestMarkerService _questMarkerService;
    private readonly RegistrationPolicy _registrationPolicy;
    private readonly RuleRegistry _rules;
    private readonly ILogger<QuestModule> _logger;

    public string Namespace => "quests";

    public QuestModule(QuestService questService, QuestRegistry questRegistry, World world, QuestScriptLoader scriptLoader, QuestMarkerService questMarkerService, RegistrationPolicy registrationPolicy, RuleRegistry rules, ILogger<QuestModule>? logger = null)
    {
        _rules = rules;
        _logger = logger ?? NullLogger<QuestModule>.Instance;
        _questService = questService;
        _questRegistry = questRegistry;
        _world = world;
        _scriptLoader = scriptLoader;
        _questMarkerService = questMarkerService;
        _registrationPolicy = registrationPolicy;
    }

    public object Build(JintEngine engine)
    {
        return new
        {
            offer = new Func<JsValue, JsValue, JsValue, JsValue>((entityArg, questArg, optionsArg) =>
            {
                var entityIdStr = entityArg.ToString();
                var questId = questArg.ToString();

                if (!Guid.TryParse(entityIdStr, out var id))
                {
                    return JsValue.Undefined;
                }

                var player = _world.GetEntity(id);
                if (player == null)
                {
                    return JsValue.Undefined;
                }

                var silent = false;
                if (optionsArg is ObjectInstance opts)
                {
                    var silentProp = opts.Get("silent");
                    if (silentProp.Type == Types.Boolean)
                    {
                        silent = TypeConverter.ToBoolean(silentProp);
                    }
                }

                _questService.AcceptQuest(player, questId, silent: silent);
                return JsValue.Undefined;
            }),

            recordMilestone = new Func<string, string, string, bool>((entityIdStr, questId, objectiveId) =>
                Guid.TryParse(entityIdStr, out var id) && _world.GetEntity(id) is { } player &&
                _questService.RecordMilestone(player, questId, objectiveId)),

            isActive = new Func<string, string, bool>((entityIdStr, questId) =>
            {
                if (!Guid.TryParse(entityIdStr, out var id))
                {
                    return false;
                }

                return _questService.IsActive(id, questId);
            }),

            isCompleted = new Func<string, string, bool>((entityIdStr, questId) =>
            {
                if (!Guid.TryParse(entityIdStr, out var id))
                {
                    return false;
                }

                return _questService.IsCompleted(id, questId);
            }),

            getState = new Func<string, object?>((entityIdStr) =>
            {
                if (!Guid.TryParse(entityIdStr, out var id))
                {
                    return null;
                }

                var state = _questService.GetState(id);
                if (state == null)
                {
                    return null;
                }

                return new
                {
                    active = state.Active.Select(a =>
                    {
                        var def = _questRegistry.Get(a.QuestId);
                        var stage = def?.Stages.ElementAtOrDefault(a.StageIndex);
                        return new
                        {
                            questId = a.QuestId,
                            name = def?.Name ?? a.QuestId,
                            type = def?.Type ?? "side",
                            chapter = _questService.IsChapter(a.QuestId),
                            stageIndex = a.StageIndex,
                            stageCount = def?.Stages.Count ?? 0,
                            stageDescription = stage?.Description,
                            objectives = a.Objectives.Select(o =>
                            {
                                var objDef = stage?.Objectives.FirstOrDefault(od => od.Id == o.ObjectiveId);
                                return new
                                {
                                    objectiveId = o.ObjectiveId,
                                    description = objDef?.Description ?? o.ObjectiveId,
                                    current = o.Current,
                                    required = o.Required,
                                    complete = o.Complete,
                                };
                            }).ToArray(),
                        };
                    }).ToArray()
                };
            }),

            abandon = new Action<string, string>((entityIdStr, questId) =>
            {
                if (!Guid.TryParse(entityIdStr, out var id))
                {
                    return;
                }

                _questService.AbandonQuest(id, questId);
            }),

            getHint = new Func<string, string, string?>((entityIdStr, questId) =>
            {
                if (!Guid.TryParse(entityIdStr, out var id))
                {
                    return null;
                }

                var state = _questService.GetState(id);
                var active = state?.Active.FirstOrDefault(a => a.QuestId == questId);
                if (active == null)
                {
                    return null;
                }

                var def = _questRegistry.Get(questId);
                var stage = def?.Stages?.ElementAtOrDefault(active.StageIndex);
                return stage?.Hint;
            }),

            getActiveHints = new Func<string, string[]>((entityIdStr) =>
            {
                if (!Guid.TryParse(entityIdStr, out var id))
                {
                    return [];
                }

                var state = _questService.GetState(id);
                if (state == null)
                {
                    return [];
                }

                var hints = new List<string>();
                foreach (var active in state.Active)
                {
                    var def = _questRegistry.Get(active.QuestId);
                    var stage = def?.Stages?.ElementAtOrDefault(active.StageIndex);
                    if (stage?.Hint != null)
                    {
                        hints.Add(stage.Hint);
                    }
                }

                return [.. hints];
            }),

            hasQuestMarker = new Func<string, string, bool>((entityIdStr, templateId) =>
            {
                if (!Guid.TryParse(entityIdStr, out var id))
                {
                    return false;
                }

                return _questMarkerService.HasQuestMarker(id, templateId);
            }),

            // The pack that owns combat says who took part in a kill. Call it before paying
            // experience. Shared kill objectives count for everyone named, personal ones for
            // the killer alone. False when the victim is not a mob or was already credited.
            creditKill = new Func<JsValue, JsValue, JsValue, bool>((victimArg, killerArg, participantsArg) =>
            {
                var victim = Guid.TryParse(victimArg.ToString(), out var victimId) ? _world.GetEntity(victimId) : null;
                var template = victim?.GetProperty<string>(CommonProperties.TemplateId);
                if (victim == null || victim.Type != EntityTypes.Npc || string.IsNullOrEmpty(template))
                {
                    return false;
                }

                var participants = new List<Guid>();
                if (participantsArg is JsArray named)
                {
                    foreach (var entry in named)
                    {
                        if (Guid.TryParse(entry.ToString(), out var participantId))
                        {
                            participants.Add(participantId);
                        }
                    }
                }
                Guid? killerId = Guid.TryParse(killerArg.ToString(), out var parsedKiller) ? parsedKiller : null;
                return _questService.CreditKill(victimId, template, killerId, participants);
            }),

            // "unknown", "locked", "open", "active", "done", or "closed".
            getStatus = new Func<string, string, string>((entityIdStr, questId) =>
            {
                var player = Guid.TryParse(entityIdStr, out var id) ? _world.GetEntity(id) : null;
                return player == null ? "unknown" : StatusWord(_questService.GetStatus(player, questId));
            }),

            // Every option of a pick-one choice, with where it stands for this player.
            getChoice = new Func<string, string, object[]>((entityIdStr, choiceId) =>
            {
                var player = Guid.TryParse(entityIdStr, out var id) ? _world.GetEntity(id) : null;
                if (player == null)
                {
                    return [];
                }
                return _questService.GetChoice(player, choiceId)
                    .Select(option => (object)new
                    {
                        id = option.Quest.Id,
                        name = option.Quest.Name,
                        giver = option.Quest.Giver,
                        say = option.Quest.Offer?.Say,
                        status = StatusWord(option.Status),
                    })
                    .ToArray();
            }),

            // registerCheck(name, (entityId, argument) => boolean [, { override: true }])
            // Adds a word quest files can use in an if: block. The argument is the YAML value
            // written beside the word.
            registerCheck = new Action<JsValue, JsValue, JsValue>((nameArg, handler, options) =>
            {
                var name = nameArg.ToString();
                var packName = engine.CurrentPackOwner();
                _registrationPolicy.Record(new RegistrationCandidate(
                    Kind: "quest-check",
                    Name: name,
                    Owner: packName,
                    IsOverride: IsOverride(options),
                    Commit: () => _rules.RegisterCheck(
                        name,
                        (context, argument) =>
                        {
                            var result = CallRule(engine, handler, "check", name, context, argument);
                            return result != null && result.Type == Types.Boolean && (bool)result.ToObject()!;
                        },
                        replace: true),
                    SourceFile: engine.CurrentSourceFile(),
                    Line: 0));
            }),

            // registerEffect(name, (entityId, argument) => void [, { override: true }])
            // Adds a word quest files can use in on_accept, do:, and rewards.
            registerEffect = new Action<JsValue, JsValue, JsValue>((nameArg, handler, options) =>
            {
                var name = nameArg.ToString();
                var packName = engine.CurrentPackOwner();
                _registrationPolicy.Record(new RegistrationCandidate(
                    Kind: "quest-effect",
                    Name: name,
                    Owner: packName,
                    IsOverride: IsOverride(options),
                    Commit: () => _rules.RegisterEffect(
                        name,
                        new EffectDefinition
                        {
                            Apply = (context, argument, mode) => CallRule(engine, handler, "effect", name, context, argument),
                        },
                        replace: true),
                    SourceFile: engine.CurrentSourceFile(),
                    Line: 0));
            }),

            registerScript = new Action<string, JsValue>((questId, hooksObj) =>
            {
                // Engine wiring, not a registration: must happen at registration time
                // regardless of which candidate wins the seal, so it stays outside Commit.
                if (_scriptLoader.JintEngine == null)
                {
                    _scriptLoader.JintEngine = engine;
                }

                var packName = engine.CurrentPackOwner();
                var sourceFile = engine.CurrentSourceFile();

                // The hooks object holds functions; a non-function `override: true` key is fine.
                // Jint 4.7.1 has no IsBoolean; a missing JS field reads Undefined. Only Type==Boolean counts.
                var isOverride = false;
                if (hooksObj is ObjectInstance hooks)
                {
                    var overrideVal = hooks.Get("override");
                    isOverride = overrideVal.Type == Types.Boolean && (bool)overrideVal.ToObject()!;
                }

                // Declarative: the loader write replays at Resolve() (the seal barrier),
                // turning the silent last-wins clobber into a located boot error.
                _registrationPolicy.Record(new RegistrationCandidate(
                    Kind: "quest-hook",
                    Name: questId,
                    Owner: packName,
                    IsOverride: isOverride,
                    Commit: () => _scriptLoader.Register(questId, hooksObj, packName),
                    SourceFile: sourceFile,
                    Line: 0));
            }),
        };
    }

    private static string StatusWord(QuestStatus status) => status.ToString().ToLowerInvariant();

    private static bool IsOverride(JsValue options)
    {
        if (options is not ObjectInstance instance)
        {
            return false;
        }
        var value = instance.Get("override");
        return value.Type == Types.Boolean && (bool)value.ToObject()!;
    }

    // A pack check that throws must read as "no", and a pack effect that throws must not
    // take the quest transition down with it.
    private JsValue? CallRule(JintEngine engine, JsValue handler, string kind, string name, RuleContext context, object? argument)
    {
        try
        {
            return engine.Invoke(handler, context.Player.Id.ToString(), ToJs(engine, argument), context.PackNamespace ?? "");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Quest {Kind} '{Name}' threw", kind, name);
            return null;
        }
    }

    // YAML hands over dictionaries keyed by object. Script wants plain objects and arrays.
    private static JsValue ToJs(JintEngine engine, object? argument)
    {
        if (argument == null)
        {
            return JsValue.Null;
        }
        var json = System.Text.Json.JsonSerializer.Serialize(Plain(argument));
        return new Jint.Native.Json.JsonParser(engine).Parse(json);
    }

    private static object? Plain(object? value)
    {
        switch (value)
        {
            case null:
            case string:
                return value;
            case System.Collections.IDictionary dictionary:
                var map = new Dictionary<string, object?>();
                foreach (System.Collections.DictionaryEntry entry in dictionary)
                {
                    map[entry.Key.ToString() ?? ""] = Plain(entry.Value);
                }
                return map;
            case System.Collections.IEnumerable sequence:
                return sequence.Cast<object?>().Select(Plain).ToList();
            default:
                return value;
        }
    }
}
