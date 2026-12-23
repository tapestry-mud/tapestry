using Tapestry.Contracts;
using Tapestry.Engine.Quests;

namespace Tapestry.Server.Modules;

public class QuestStartupModule : IGameModule
{
    private readonly QuestObjectiveWatcher _objectiveWatcher;
    private readonly QuestPersistenceService _persistenceService;
    private readonly QuestScriptCoverageVerifier _coverageVerifier;
    private readonly QuestInteractions _interactions;

    public string Name => "QuestStartup";

    public QuestStartupModule(
        QuestObjectiveWatcher objectiveWatcher,
        QuestPersistenceService persistenceService,
        QuestScriptCoverageVerifier coverageVerifier,
        QuestInteractions interactions)
    {
        _objectiveWatcher = objectiveWatcher;
        _persistenceService = persistenceService;
        _coverageVerifier = coverageVerifier;
        _interactions = interactions;
    }

    public void Configure()
    {
        // Quests are loaded by PackLoader.LoadContent via the quests: glob. Quest JS lifecycle
        // scripts are loaded by the SINGLE executor -- the pack scripts: glob (also PackLoader),
        // with full pack/source attribution. The legacy quest `script:` field no longer drives
        // loading; here we only assert each declared script: was actually loaded by the glob.
        //
        // Fail-fast tradeoff: the old executor swallowed script exceptions and always reached
        // the Start() calls below. Verify() instead THROWS on a strict pack whose script: can
        // never bind -- halting boot rather than starting a degraded quest system. Deliberate:
        // a quest whose hooks can never fire is worse than a clean boot failure.
        _coverageVerifier.Verify();

        // Start persistence (subscribes to player.login), then the objective watcher.
        _persistenceService.Start();
        _objectiveWatcher.Start();

        // Offers, answers, and quest verbs. Reference checking of the quest files themselves
        // waits for the registration seal: see QuestValidator in GameLoopService.StartAsync.
        _interactions.Start();
    }
}
