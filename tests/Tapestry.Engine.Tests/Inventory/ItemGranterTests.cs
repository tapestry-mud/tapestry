using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Inventory;
using Tapestry.Engine.Items;
using Tapestry.Engine.Rules;

namespace Tapestry.Engine.Tests.Inventory;

public class ItemGranterTests
{
    private readonly World _world = new();
    private readonly ItemRegistry _items = new();
    private readonly Entity _holder = new("player", "Hero");

    public ItemGranterTests()
    {
        _items.Register(new ItemTemplate
        {
            Id = "village:hoop",
            Name = "an iron hoop",
            Type = "item",
            Properties = { ["weight"] = 4, ["template_id"] = "village:hoop" },
        });
        _world.TrackEntity(_holder);
    }

    private ItemGranter Granter => new(_items, _world);

    private void PutHolderInARoom()
    {
        var room = new Room("village:green", "The Green", "Grass.");
        _world.AddRoom(room);
        room.AddEntity(_holder);
    }

    [Fact]
    public void Grant_PutsATrackedItemInTheHoldersHands()
    {
        var outcome = Granter.Grant(_holder, "village:hoop", floorIfFull: false, out var name);

        outcome.Should().Be(GrantOutcome.Carried);
        name.Should().Be("an iron hoop");
        _holder.Contents.Should().ContainSingle();
        _world.GetEntity(_holder.Contents[0].Id).Should().NotBeNull();
    }

    [Fact]
    public void Grant_UnknownTemplate_Fails()
    {
        Granter.Grant(_holder, "village:nothing", floorIfFull: true, out _).Should().Be(GrantOutcome.Failed);
        Granter.Exists("village:nothing").Should().BeFalse();
        Granter.Exists("village:hoop").Should().BeTrue();
    }

    [Fact]
    public void WouldFit_HonorsCarryWeight_WithoutCreatingAnything()
    {
        _holder.SetProperty(InventoryProperties.MaxCarryWeight, 3);

        Granter.WouldFit(_holder, "village:hoop").Should().BeFalse();
        _holder.Contents.Should().BeEmpty();

        _holder.SetProperty(InventoryProperties.MaxCarryWeight, 10);
        Granter.WouldFit(_holder, "village:hoop").Should().BeTrue();
    }

    [Fact]
    public void Grant_TooHeavy_WithoutFloor_CreatesNothing()
    {
        PutHolderInARoom();
        _holder.SetProperty(InventoryProperties.MaxCarryWeight, 3);

        var outcome = Granter.Grant(_holder, "village:hoop", floorIfFull: false, out _);

        outcome.Should().Be(GrantOutcome.Failed);
        _holder.Contents.Should().BeEmpty();
        _world.GetRoom("village:green")!.Entities.Should().OnlyContain(e => e == _holder);
    }

    [Fact]
    public void Grant_TooHeavy_WithFloor_LandsInTheHoldersRoom()
    {
        PutHolderInARoom();
        _holder.SetProperty(InventoryProperties.MaxCarryWeight, 3);

        var outcome = Granter.Grant(_holder, "village:hoop", floorIfFull: true, out _);

        outcome.Should().Be(GrantOutcome.Floor);
        _holder.Contents.Should().BeEmpty();
        _world.GetRoom("village:green")!.Entities.Should().Contain(e => e.Name == "an iron hoop");
    }

    [Fact]
    public void Grant_TooHeavy_WithFloorButNoRoom_StillReachesTheHolder()
    {
        _holder.SetProperty(InventoryProperties.MaxCarryWeight, 3);

        var outcome = Granter.Grant(_holder, "village:hoop", floorIfFull: true, out _);

        outcome.Should().Be(GrantOutcome.Carried);
        _holder.Contents.Should().ContainSingle();
    }

    [Fact]
    public void WouldFitAll_AddsTheWeightsUp()
    {
        _holder.SetProperty(InventoryProperties.MaxCarryWeight, 5);

        Granter.WouldFitAll(_holder, ["village:hoop"]).Should().BeTrue();
        Granter.WouldFitAll(_holder, ["village:hoop", "village:hoop"]).Should().BeFalse();
    }

    [Fact]
    public void AGrantedItem_RemembersItWasGranted()
    {
        Granter.Grant(_holder, "village:hoop", floorIfFull: false, out _);

        var record = ItemProvenance.Read(_holder.Contents.Single());
        record.SourceKind.Should().Be(ItemProvenance.Grant);
        record.FirstLooter.Should().BeNull("nobody looted it");
    }
}
