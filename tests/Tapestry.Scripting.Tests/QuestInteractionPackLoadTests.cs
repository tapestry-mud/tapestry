using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Tapestry.Engine;
using Tapestry.Engine.Interactions;
using Tapestry.Engine.Registration;

namespace Tapestry.Scripting.Tests;

public class QuestInteractionPackLoadTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tapestry-act-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private void WritePack()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "quests"));
        File.WriteAllText(Path.Combine(_dir, "pack.yaml"), """
            name: "@test/village"
            version: "1.0.0"
            display_name: "Village"
            description: ""
            author: "Test"
            load_order: 0
            content:
              quests: "quests/*.yaml"
            """);
        File.WriteAllText(Path.Combine(_dir, "quests", "letter.yaml"), """
            id: letter
            name: Three Letters
            giver: merrin
            offer:
              verb: lift sack
            stages:
              - id: errand
                description: Rub the stone.
                objectives:
                  - id: rubbing
                    type: act
                    verb: rub stone
                    room: graves
                    pace: calm
                    hint: never
                  - id: inscription
                    type: act
                    command: examine
                    item: headstone
            """);
    }

    [Fact]
    public void AQuestsActsAndOfferVerb_LoadAsInteractions_AndAddNoCommand()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTapestryEngine();
        services.AddTapestryScripting();
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<JintRuntime>().Initialize();
        WritePack();

        provider.GetRequiredService<PackLoader>().Load(_dir);
        provider.GetRequiredService<RegistrationPolicy>().Resolve();

        var commands = provider.GetRequiredService<CommandRegistry>();
        commands.Resolve("rub").Should().BeNull();
        commands.Resolve("lift").Should().BeNull();

        var actions = provider.GetRequiredService<InteractionRegistry>().All;
        actions.Should().HaveCount(3);
        var rub = actions.Single(a => a.Verb == "rub stone");
        rub.Place.Should().Be(InteractionPlace.Room);
        rub.PlaceId.Should().Be("test-village:graves", "a bare id in a quest file gets its pack's prefix");
        rub.Pace.Should().Be(InteractionPace.Calm);
        rub.Hidden.Should().BeTrue();
        rub.Owner.Should().Be("test-village");
        rub.SourceFile.Should().Be("quests/letter.yaml");
        var watch = actions.Single(a => a.Command == "examine");
        (watch.Place, watch.PlaceId).Should().Be((InteractionPlace.Item, "test-village:headstone"));
        var offer = actions.Single(a => a.Verb == "lift sack");
        (offer.Place, offer.PlaceId).Should().Be((InteractionPlace.Npc, "test-village:merrin"));

        provider.GetRequiredService<RegistrationPolicy>().GetRegistrations("interaction").Should().HaveCount(3);
    }

    [Fact]
    public void TheBootCheck_SeesInteractionsAndCommandsTogether()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTapestryEngine();
        services.AddTapestryScripting();
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<JintRuntime>().Initialize();
        WritePack();
        provider.GetRequiredService<PackLoader>().Load(_dir);
        provider.GetRequiredService<RegistrationPolicy>().Resolve();
        using (provider.GetRequiredService<RegistrationGate>().EnterCommitScope())
        {
            provider.GetRequiredService<CommandRegistry>().Register("lift", _ => { }, packName: "core", roles: ["admin"]);
        }

        var validate = () => provider.GetRequiredService<Tapestry.Engine.Quests.QuestValidator>().Validate();

        validate.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain("privileged command 'lift'")
            .And.Contain("there is no such command", "nothing called examine is loaded");
    }
}
