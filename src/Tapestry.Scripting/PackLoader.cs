using Microsoft.Extensions.FileSystemGlobbing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Tapestry.Engine;
using Tapestry.Engine.Color;
using Tapestry.Engine.Quests;
using Tapestry.Engine.Help;
using Tapestry.Engine.Inventory;
using Tapestry.Engine.Items;
using Tapestry.Engine.Mobs;
using Tapestry.Engine.Persistence;
using Tapestry.Engine.Registration;
using Tapestry.Engine.Stats;
using Tapestry.Engine.Economy;
using Tapestry.Engine.Tags;
using Tapestry.Engine.Training;
using Tapestry.Scripting.Modules;
using Tapestry.Scripting.Properties;
using Tapestry.Scripting.Tags;
using Tapestry.Shared;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Tapestry.Scripting;

public class PackLoader : IPackManifestProvider
{
    private readonly World _world;
    private readonly SlotRegistry _slotRegistry;
    private readonly JintRuntime _runtime;
    private readonly ThemeRegistry _theme;
    private readonly SpawnManager _spawnManager;
    private readonly ItemRegistry _itemRegistry;
    private readonly ILogger<PackLoader> _logger;
    private readonly PackContext _packContext;
    private readonly AreaRegistry _areaRegistry;
    private readonly WeatherZoneRegistry _weatherZoneRegistry;
    private readonly HelpService _helpService;
    private readonly TagRegistry _tagRegistry;
    private readonly PropertyRegistry _propertyRegistry;
    private readonly QuestRegistry _questRegistry;
    private readonly ScheduleModule _scheduleModule;
    private readonly LoadedPackNamespaces _loadedNamespaces;
    private readonly RegistrationPolicy _registrationPolicy;
    private readonly RegistrationGate? _registrationGate;
    private readonly OracleTableRegistry _oracleRegistry;
    private readonly QuestFileLoader _questFiles;
    private readonly QuestBootProblems _questProblems;
    private readonly QuestInteractions? _questInteractions;
    private readonly CommandRegistry? _commandRegistry;
    private readonly HashSet<string> _questVerbs = new(StringComparer.Ordinal);
    private readonly List<(string RoomId, string ItemId)> _pendingFixtures = new();
    private readonly Dictionary<string, string> _registeredEntityFiles = new();

    public List<PackManifest> LoadedPacks { get; } = new();
    IReadOnlyList<PackManifest> IPackManifestProvider.LoadedPacks => LoadedPacks;

    private string? _packMotd;
    public string? PackMotd => _packMotd;

    private string? _packMotdColor;
    public string? PackMotdColor => _packMotdColor;

    public PackLoader(World world, SlotRegistry slotRegistry, JintRuntime runtime,
                     ThemeRegistry theme, SpawnManager spawnManager, ItemRegistry itemRegistry,
                     ILogger<PackLoader> logger, PackContext packContext,
                     AreaRegistry areaRegistry, WeatherZoneRegistry weatherZoneRegistry,
                     HelpService helpService, TagRegistry tagRegistry,
                     PropertyRegistry propertyRegistry, QuestRegistry questRegistry,
                     ScheduleModule scheduleModule,
                     LoadedPackNamespaces loadedNamespaces,
                     RegistrationPolicy registrationPolicy,
                     OracleTableRegistry oracleRegistry,
                     RegistrationGate? registrationGate = null,
                     QuestFileLoader? questFiles = null,
                     QuestBootProblems? questProblems = null,
                     QuestInteractions? questInteractions = null,
                     CommandRegistry? commandRegistry = null)
    {
        _questProblems = questProblems ?? new QuestBootProblems();
        _questFiles = questFiles ?? new QuestFileLoader(questRegistry, new QuestChoiceRegistry(), new QuestLineRegistry(), _questProblems);
        _questInteractions = questInteractions;
        _commandRegistry = commandRegistry;
        _registrationGate = registrationGate;
        _world = world;
        _slotRegistry = slotRegistry;
        _runtime = runtime;
        _theme = theme;
        _spawnManager = spawnManager;
        _itemRegistry = itemRegistry;
        _logger = logger;
        _packContext = packContext;
        _areaRegistry = areaRegistry;
        _weatherZoneRegistry = weatherZoneRegistry;
        _helpService = helpService;
        _tagRegistry = tagRegistry;
        _propertyRegistry = propertyRegistry;
        _questRegistry = questRegistry;
        _scheduleModule = scheduleModule;
        _loadedNamespaces = loadedNamespaces;
        _registrationPolicy = registrationPolicy;
        _oracleRegistry = oracleRegistry;
    }

    // "@tapestry/core" -> "tapestry-core", "my-pack" -> "my-pack"
    public static string PackNamespace(string name) =>
        name.Contains('/')
            ? name.TrimStart('@').Replace('/', '-')
            : name;

    public PackManifest LoadDeclarations(string packDirectory)
    {
        // Pack loading is starting: arm the gate. From here on, any policy-guarded registry
        // write outside a RegistrationPolicy commit scope is a boot error (the structural
        // wall against the v0.1.20 mobs.registerCommand-style bypass, tapestry#98).
        // Idempotent -- the first pack of the pass arms it for the whole boot.
        _registrationGate?.Arm();

        // A pack must load from a real directory. Guard at the source so a missing
        // path can never produce a manifest with an empty PackDirectory (which would
        // silently disable seed loading downstream).
        ArgumentException.ThrowIfNullOrEmpty(packDirectory);
        _packContext.CurrentPackDir = packDirectory;
        var manifestPath = Path.Combine(packDirectory, "pack.yaml");
        if (!File.Exists(manifestPath))
        {
            manifestPath = Path.Combine(packDirectory, "tapestry.yaml");
        }
        if (!File.Exists(manifestPath))
        {
            throw new FileNotFoundException($"No pack.yaml or tapestry.yaml found in {packDirectory}");
        }

        var manifestYaml = File.ReadAllText(manifestPath);
        var manifest = YamlContentLoader.LoadManifest(manifestYaml);
        manifest.PackDirectory = packDirectory;
        var packNamespace = PackNamespace(manifest.Name);

        if (!manifest.Active)
        {
            _logger.LogInformation("Skipping inactive pack: {Name}", manifest.Name);
            return manifest;
        }

        _logger.LogInformation("Loading declarations for pack: {Name} v{Version}", manifest.Name, manifest.Version);
        LoadedPacks.Add(manifest);
        // Record the live namespace so runtime authoring calls (createRoom, post-boot)
        // can validate against the set of actually-loaded packs. Shares one mutable set
        // with WorldAuthoringModule (see LoadedPackNamespaces).
        _loadedNamespaces.Add(packNamespace);

        if (!string.IsNullOrEmpty(manifest.Content.Motd) && _packMotd == null)
        {
            var motdPath = Path.Combine(packDirectory, manifest.Content.Motd);
            if (File.Exists(motdPath))
            {
                _packMotd = File.ReadAllText(motdPath);
            }
            else
            {
                _logger.LogWarning("Pack {Name}: motd file not found at {Path}", manifest.Name, motdPath);
            }
        }

        if (!string.IsNullOrEmpty(manifest.Content.MotdColor) && _packMotdColor == null)
        {
            var motdColorPath = Path.Combine(packDirectory, manifest.Content.MotdColor);
            if (File.Exists(motdColorPath))
            {
                _packMotdColor = File.ReadAllText(motdColorPath);
            }
            else
            {
                _logger.LogWarning("Pack {Name}: motd_color file not found at {Path}", manifest.Name, motdColorPath);
            }
        }

        TagsFileLoader.LoadIntoRegistry(packDirectory, packNamespace, _tagRegistry);
        PropertiesFileLoader.LoadIntoRegistry(packDirectory, packNamespace, _propertyRegistry);

        if (!string.IsNullOrEmpty(manifest.Content.EquipmentSlots))
        {
            LoadEquipmentSlots(packDirectory, manifest.Content.EquipmentSlots, packNamespace);
        }

        return manifest;
    }

    public void LoadContent(string packDirectory, PackManifest manifest)
    {
        // Defense in depth: the Server flow arms in LoadDeclarations, but a caller that
        // jumps straight to content/scripts must still get the wall. Idempotent.
        _registrationGate?.Arm();

        if (!manifest.Active) { return; }

        var packNamespace = PackNamespace(manifest.Name);
        _packContext.CurrentPackDir = packDirectory;
        _packContext.CurrentPackNamespace = packNamespace;

        if (!string.IsNullOrEmpty(manifest.Content.WeatherZones))
        {
            LoadWeatherZones(packDirectory, manifest.Content.WeatherZones);
        }

        if (!string.IsNullOrEmpty(manifest.Content.AreaDefinitions))
        {
            LoadAreaDefinitions(packDirectory, manifest.Content.AreaDefinitions, packNamespace);
        }

        if (!string.IsNullOrEmpty(manifest.Content.Oracle))
        {
            LoadOracleData(packDirectory, manifest.Content.Oracle, packNamespace);
        }

        if (!string.IsNullOrEmpty(manifest.Content.Rooms))
        {
            LoadRooms(packDirectory, manifest.Content.Rooms, packNamespace);
        }

        foreach (var room in _world.AllRooms.Where(r => r.Area != null))
        {
            if (!_areaRegistry.Contains(room.Area!))
            {
                throw new InvalidOperationException(
                    $"Room '{room.Id}' references undefined area '{room.Area}'");
            }
        }

        if (!string.IsNullOrEmpty(manifest.Content.Items))
        {
            LoadItems(packDirectory, manifest.Content.Items);
        }

        PlaceFixtures();

        if (!string.IsNullOrEmpty(manifest.Content.Strings))
        {
            LoadThemes(packDirectory, manifest.Content.Strings, packNamespace);
        }

        if (!string.IsNullOrEmpty(manifest.Content.Mobs))
        {
            LoadMobs(packDirectory, manifest.Content.Mobs);
        }

        if (!string.IsNullOrEmpty(manifest.Content.Scripts))
        {
            if (!string.Equals(manifest.Content.ScriptsFormat, "esm", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"{packNamespace}: content.scripts_format '{manifest.Content.ScriptsFormat}' is not supported; the only valid value is 'esm'.");
            }
            LoadScripts(packDirectory, manifest.Content.Scripts, packNamespace);
        }

        if (!string.IsNullOrEmpty(manifest.Content.Help))
        {
            _helpService.LoadPack(packNamespace, packDirectory, manifest.Content.Help, manifest.LoadOrder);
        }

        _helpService.LoadCategories(packNamespace, packDirectory, manifest.LoadOrder);

        if (!string.IsNullOrEmpty(manifest.Content.Quests))
        {
            LoadQuests(packDirectory, manifest.Content.Quests, manifest);
        }
    }

    // A quest folder may hold the items, mobs, and rooms that exist only for that quest.
    // Those load through their own globs, so the quest glob steps around them.
    private static readonly string[] QuestFolderContent = ["**/items/**", "**/mobs/**", "**/rooms/**"];

    private void LoadQuests(string packDir, string glob, PackManifest manifest)
    {
        var packNamespace = PackNamespace(manifest.Name);
        var pack = new QuestPackInfo(packDir, manifest.Name, packNamespace, manifest.Validation == "lenient");

        foreach (var file in MatchFiles(packDir, glob, QuestFolderContent))
        {
            var relative = Path.GetRelativePath(packDir, file).Replace('\\', '/');
            var before = _questProblems.All.Count;
            QuestDefinition? quest = null;
            try
            {
                quest = _questFiles.LoadFile(relative, File.ReadAllText(file), pack);
            }
            catch (IOException ex)
            {
                _questProblems.Add(pack.Name, pack.Lenient, relative, "could not be read: " + ex.Message);
            }

            // Problems stop a strict pack's boot later, in QuestValidator, with all of them listed.
            foreach (var problem in _questProblems.All.Skip(before))
            {
                _logger.LogWarning("Quest file {File}: {Problem}", problem.File, problem.Message);
            }

            if (quest != null)
            {
                _logger.LogDebug("  Quest: {Id}", quest.Id);
                RecordQuestVerbs(quest, packNamespace, relative);
            }
        }
    }

    // An act objective's verb ("rub stone") needs its first word to be a command. It goes
    // through the registration seal like any pack command, so a clash is a located boot error.
    private void RecordQuestVerbs(QuestDefinition quest, string packNamespace, string sourceFile)
    {
        if (_questInteractions == null || _commandRegistry == null)
        {
            return;
        }

        var interactions = _questInteractions;
        var commands = _commandRegistry;
        foreach (var objective in quest.Stages.SelectMany(stage => stage.Objectives).Where(o => o.Type == "act"))
        {
            var word = QuestInteractions.Normalize(objective.Verb).Split(' ')[0];
            if (word.Length == 0 || !_questVerbs.Add(packNamespace + "/" + word))
            {
                continue;
            }

            _registrationPolicy.Record(new RegistrationCandidate(
                Kind: "command",
                Name: word,
                Owner: packNamespace,
                IsOverride: false,
                Commit: () => commands.Register(
                    word,
                    actor => interactions.RunVerbCommand(actor.EntityId, word, actor.RawArgs),
                    packName: packNamespace,
                    sourceFile: sourceFile),
                SourceFile: sourceFile,
                Line: 0));
        }
    }

    public PackManifest Load(string packDirectory)
    {
        var manifest = LoadDeclarations(packDirectory);
        LoadContent(packDirectory, manifest);
        return manifest;
    }

    private void LoadRooms(string packDir, string glob, string packName = "")
    {
        var allRooms = new List<Room>();
        var areaResetIntervals = new Dictionary<string, int>();

        foreach (var area in _areaRegistry.All())
        {
            areaResetIntervals[area.Id] = area.ResetInterval;
        }

        foreach (var file in MatchFiles(packDir, glob))
        {
            var yaml = File.ReadAllText(file);
            var result = YamlContentLoader.LoadRoom(yaml, _propertyRegistry, _tagRegistry);
            var room = result.Room;

            foreach (var warning in result.Warnings)
            {
                _logger.LogWarning("{Warning}", warning);
            }

            ValidateEntityId(room.Id, file);
            if (!string.IsNullOrEmpty(packName)) { room.SetProperty("source_pack", packName); }
            _world.AddRoom(room);
            allRooms.Add(room);
            _logger.LogDebug("  Room: {RoomId}", room.Id);

            var filename = Path.GetFileNameWithoutExtension(file);
            var shortId = room.Id.Contains(':') ? room.Id[(room.Id.LastIndexOf(':') + 1)..] : room.Id;
            if (!string.Equals(filename, shortId, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("Filename mismatch: {File} declares id '{Id}'", file, room.Id);
            }

            foreach (var fixtureId in result.Fixtures)
            {
                _pendingFixtures.Add((room.Id, fixtureId));
            }

            if (result.Fixtures.Count > 0)
            {
                _spawnManager.RegisterRoomFixtures(room.Area ?? "", room.Id, result.Fixtures);
            }

            if (result.Spawns.Count > 0)
            {
                var areaId = room.Area ?? "";
                var effectiveInterval = result.ResetInterval
                    ?? (areaResetIntervals.TryGetValue(areaId, out var ai) ? ai : 300);

                _spawnManager.RegisterRoomSpawns(
                    areaId,
                    room.Id,
                    result.Spawns.Select(s => (s.Mob, s.Count, s.Rare, (IEnumerable<string>)s.Tags, (SpawnOverride?)null)),
                    effectiveInterval);
            }
        }

        YamlContentLoader.MirrorDoorsAcrossRooms(allRooms);
    }

    private void LoadItems(string packDir, string glob)
    {
        foreach (var file in MatchFiles(packDir, glob))
        {
            var yaml = File.ReadAllText(file);
            var itemDef = YamlContentLoader.LoadItem(yaml, _propertyRegistry);

            ValidateEntityId(itemDef.Id, file);

            var filename = Path.GetFileNameWithoutExtension(file);
            var shortId = itemDef.Id.Contains(':') ? itemDef.Id[(itemDef.Id.LastIndexOf(':') + 1)..] : itemDef.Id;
            if (!string.Equals(filename, shortId, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("Filename mismatch: {File} declares id '{Id}'", file, itemDef.Id);
            }

            var template = new ItemTemplate
            {
                Id = itemDef.Id,
                Name = itemDef.Name,
                Type = itemDef.Type,
                Tags = new List<string>(itemDef.Tags),
                Keywords = new List<string>(itemDef.Keywords),
                Properties = itemDef.Properties.ToDictionary(kv => kv.Key, kv => (object?)kv.Value),
                Modifiers = itemDef.Modifiers.Select(m => new ItemTemplate.ModifierEntry
                {
                    Stat = m.Stat,
                    Value = m.Value
                }).ToList()
            };
            if (itemDef.SpawnOn != null && itemDef.SpawnOn.Count > 0)
            {
                template.SpawnOn = itemDef.SpawnOn
                    .Select(YamlContentLoader.ParseSpawnOnEntry)
                    .ToList();
            }
            template.Contents = YamlContentLoader.ParseContents(itemDef.Contents);
            _itemRegistry.Register(template);
            _logger.LogDebug("  Item template: {Id}", template.Id);
        }
    }

    private void PlaceFixtures()
    {
        foreach (var (roomId, itemId) in _pendingFixtures)
        {
            var entity = _itemRegistry.CreateItem(itemId);
            var room = _world.GetRoom(roomId);
            if (entity == null)
            {
                _logger.LogWarning("Fixture item not found: {ItemId} for room {RoomId}", itemId, roomId);
                continue;
            }
            if (room == null)
            {
                _logger.LogWarning("Fixture room not found: {RoomId}", roomId);
                continue;
            }
            ItemProvenance.StampSource(entity, ItemProvenance.World, roomId);
            room.AddEntity(entity);
            _world.TrackEntity(entity);
            _logger.LogDebug("  Fixture placed: {Item} in {Room}", itemId, roomId);
        }
        _pendingFixtures.Clear();
    }

    private void LoadMobs(string packDir, string glob)
    {
        foreach (var file in MatchFiles(packDir, glob))
        {
            var yaml = File.ReadAllText(file);
            var (template, lootTable) = YamlContentLoader.LoadMob(yaml, _propertyRegistry);

            ValidateEntityId(template.Id, file);

            var filename = Path.GetFileNameWithoutExtension(file);
            var shortId = template.Id.Contains(':') ? template.Id[(template.Id.LastIndexOf(':') + 1)..] : template.Id;
            if (!string.Equals(filename, shortId, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("Filename mismatch: {File} declares id '{Id}'", file, template.Id);
            }

            // TrainerConfig is now built by YamlContentLoader from the top-level trains: field.
            // Validate that skill_trainer mobs have a config.
            if (template.Tags.Contains("skill_trainer") && template.TrainerConfig == null)
            {
                _logger.LogWarning("Mob {Id} has skill_trainer tag but no 'trains' block", template.Id);
            }

            // Shop config: flat top-level shop_sells field + flat shop_buy_modifier/shop_sell_modifier
            // properties. Legacy dotted shop.sells key and nested shop: { ... } object are retired.
            if (template.Tags.Contains(ShopProperties.ShopTag))
            {
                var buyModifier = template.Properties.TryGetValue(ShopProperties.BuyModifier, out var buyRaw)
                    ? Convert.ToDouble(buyRaw)
                    : 0.0;
                var sellModifier = template.Properties.TryGetValue(ShopProperties.SellModifier, out var sellRaw)
                    ? Convert.ToDouble(sellRaw)
                    : 0.0;

                template.ShopConfig = new ShopConfig(template.ShopSells, buyModifier, sellModifier);
                template.Properties.Remove(ShopProperties.BuyModifier);
                template.Properties.Remove(ShopProperties.SellModifier);
            }

            // Migrate patrol_route from properties to top-level field if present
            if (template.PatrolRoute.Count == 0
                && template.Properties.TryGetValue("patrol_route", out var patrolRaw)
                && patrolRaw is List<object> patrolList)
            {
                template.PatrolRoute = patrolList.Select(p => p.ToString()!).ToList();
                template.Properties.Remove("patrol_route");
            }
            else if (template.PatrolRoute.Count > 0)
            {
                template.Properties.Remove("patrol_route");
            }

            if (lootTable != null)
            {
                _spawnManager.RegisterLootTable(lootTable);
                _logger.LogDebug("  Loot table: {Id}", lootTable.Id);
            }

            _spawnManager.RegisterTemplate(template);
            _logger.LogDebug("  Mob template: {Id}", template.Id);
        }
    }

    private void ValidateEntityId(string entityId, string filePath)
    {
        if (_registeredEntityFiles.TryGetValue(entityId, out var existingFile))
        {
            throw new InvalidOperationException(
                $"Duplicate entity ID '{entityId}' declared in:\n  {existingFile}\n  {filePath}");
        }
        _registeredEntityFiles[entityId] = filePath;

        var expectedNs = _packContext.CurrentPackNamespace;
        if (!string.IsNullOrEmpty(expectedNs) && entityId.Contains(':'))
        {
            var ns = entityId[..entityId.IndexOf(':')];
            if (ns != expectedNs)
            {
                throw new InvalidOperationException(
                    $"Namespace mismatch: pack '{expectedNs}' declared ID '{entityId}' in {filePath}");
            }
        }
    }

    private void LoadThemes(string packDir, string glob, string packNamespace)
    {
        var files = MatchFiles(packDir, glob);
        foreach (var file in files)
        {
            if (Path.GetFileName(file).Equals("theme.yaml", StringComparison.OrdinalIgnoreCase))
            {
                var yaml = File.ReadAllText(file);
                var entries = YamlContentLoader.LoadTheme(yaml);
                foreach (var (tag, entry) in entries)
                {
                    // Declarative: the registry write replays at Resolve() (the seal barrier),
                    // turning the silent last-wins clobber into a located boot error.
                    var fg = entry.Fg;
                    var bg = entry.Bg;
                    _registrationPolicy.Record(new RegistrationCandidate(
                        Kind: "theme",
                        Name: tag,
                        Owner: packNamespace,
                        IsOverride: entry.Override,
                        Commit: () => _theme.Register(tag, new ThemeEntry { Fg = fg, Bg = bg }),
                        SourceFile: Path.GetRelativePath(packDir, file).Replace('\\', '/'),
                        Line: 0));
                    _logger.LogDebug("  Theme: {Tag}", tag);
                }
            }
        }
    }

    private void LoadScripts(string packDir, string glob, string packName)
    {
        var files = MatchFiles(packDir, glob).ToList();
        _scheduleModule.ResetPack(packName);

        void LoadOne(string file)
        {
            var relative = Path.GetRelativePath(packDir, file).Replace('\\', '/');
            _logger.LogDebug("  Script: {File}", relative);
            _runtime.ImportModule(_runtime.ModuleKey(packName, relative));
            _runtime.MarkFileExecuted(file);
        }

        var initFile = files.FirstOrDefault(f => Path.GetFileName(f) == "init.js");
        if (initFile != null)
        {
            LoadOne(initFile);
            files = files.Where(f => f != initFile).ToList();
        }
        foreach (var file in files)
        {
            LoadOne(file);
        }
    }

    private void LoadEquipmentSlots(string packDir, string path, string packNamespace)
    {
        var fullPath = Path.Combine(packDir, path);
        if (!File.Exists(fullPath))
        {
            return;
        }

        var yaml = File.ReadAllText(fullPath);
        var slots = YamlContentLoader.LoadEquipmentSlots(yaml);
        foreach (var slotDef in slots)
        {
            // Every pack's slots are pack-owned -- including @tapestry/core's. (Was: a
            // tapestry-core special case registering owner "engine", which made core's
            // slots non-overridable -- contradicting the locked contract that engine/kernel
            // are non-overridable but @tapestry/core CONTENT is overridable via the edge.
            // RegisterEngineSlot remains the seam for genuine engine C# callers.)
            // The registry write replays at Resolve() (the seal barrier).
            var name = slotDef.Name;
            var display = slotDef.Display;
            var max = slotDef.Max;
            _registrationPolicy.Record(new RegistrationCandidate(
                Kind: "slot",
                Name: name,
                Owner: packNamespace,
                IsOverride: slotDef.Override,
                Commit: () => _slotRegistry.RegisterPackSlot(packNamespace, name, display, max),
                SourceFile: path.Replace('\\', '/'),
                Line: 0));
            _logger.LogDebug("  Slot: {Name} (max {Max})", slotDef.Name, slotDef.Max);
        }
    }

    private void LoadAreaDefinitions(string packDir, string glob, string packName)
    {
        foreach (var file in MatchFiles(packDir, glob))
        {
            var yaml = File.ReadAllText(file);
            var def = YamlContentLoader.LoadAreaDefinition(yaml);
            def.SourcePack = packName;
            _areaRegistry.Register(def);
            _logger.LogDebug("  Area: {Id} (pack {Pack})", def.Id, packName);
        }
    }

    private void LoadOracleData(string packDir, string glob, string packName)
    {
        foreach (var file in MatchFiles(packDir, glob))
        {
            var yaml = File.ReadAllText(file);
            var table = YamlContentLoader.LoadOracleTable(yaml);
            table.SourcePack = packName;
            table.Id = OracleTable.OracleTableId(AreaIdFromPath(file), table.Kind);
            _oracleRegistry.Register(table);
            _logger.LogDebug("  OracleTable: {Id} (pack {Pack})", table.Id, packName);
        }
    }

    // areas/<area-id>/.../<kind>-oracle-table.yaml -> "<area-id>"
    private static string AreaIdFromPath(string filePath)
    {
        var parts = filePath.Replace('\\', '/').Split('/');
        var idx = Array.IndexOf(parts, "areas");
        return (idx >= 0 && idx + 1 < parts.Length) ? parts[idx + 1] : "area";
    }

    private void LoadWeatherZones(string packDir, string glob)
    {
        foreach (var file in MatchFiles(packDir, glob))
        {
            var yaml = File.ReadAllText(file);
            var zones = YamlContentLoader.LoadWeatherZones(yaml);
            foreach (var zone in zones)
            {
                _weatherZoneRegistry.Register(zone);
                _logger.LogDebug("  WeatherZone: {Id}", zone.Id);
            }
        }
    }

    public void ValidateAreaWeatherZones()
    {
        foreach (var area in _areaRegistry.All())
        {
            if (area.WeatherZone != null && !_weatherZoneRegistry.Contains(area.WeatherZone))
            {
                throw new InvalidOperationException(
                    $"Area '{area.Id}' references undefined weather zone '{area.WeatherZone}'");
            }
        }
    }

    private static IEnumerable<string> MatchFiles(string baseDir, string glob, IEnumerable<string>? exclude = null)
    {
        var matcher = new Matcher();
        matcher.AddInclude(glob);
        foreach (var pattern in exclude ?? [])
        {
            matcher.AddExclude(pattern);
        }
        var result = matcher.GetResultsInFullPath(baseDir);
        return result.OrderBy(f => f);
    }
}
