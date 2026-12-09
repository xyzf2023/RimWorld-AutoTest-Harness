using System.Text.Json;
using RimWorld;
using Verse;

namespace HeldThingsReaderFixture
{
    internal static partial class Program
    {
        private const string Inventory = "pawn:inventory";
        private const string Equipment = "pawn:equipment";
        private const string Carry = "pawn:carry";
        private const string Apparel = "pawn:apparel";

        private static Pawn EquippedPawn()
        {
            var pawn = Spawn(Passenger("Pawn_gear"));
            pawn.inventory = new Pawn_InventoryTracker(pawn);
            pawn.equipment = new Pawn_EquipmentTracker(pawn);
            pawn.carryTracker = new Pawn_CarryTracker(pawn);
            pawn.apparel = new Pawn_ApparelTracker(pawn);
            return pawn;
        }

        private static Thing Item(string id, ThingDef def) => new Thing { Id = id, def = def };

        private static void CheckPawnMember(JsonElement sample, Pawn pawn, string slot, Thing item, IThingHolder tracker)
        {
            Require(Complete(sample) && sample.GetProperty("holderSlot").GetString() == slot);
            Require(sample.GetProperty("slotState").GetString() == "occupied");
            string ownerType = tracker.GetType().FullName;
            Require(sample.GetProperty("ownerType").GetString() == ownerType);
            JsonElement edge = Edge(sample, pawn.Id, item.Id);
            Require(Reverse(edge) && edge.GetProperty("holderSlot").GetString() == slot);
            Require(edge.GetProperty("ownerType").GetString() == ownerType &&
                edge.GetProperty("reverseOwnerType").GetString() == ownerType);
            Require(edge.GetProperty("depth").GetInt32() == 1 && edge.GetProperty("defName").GetString() == item.def.defName);
        }

        private static void CheckEmpty(JsonElement sample, string slot, IThingHolder tracker)
        {
            Require(Complete(sample) && sample.GetProperty("slotState").GetString() == "empty");
            Require(sample.GetProperty("holderSlot").GetString() == slot &&
                sample.GetProperty("ownerType").GetString() == tracker.GetType().FullName && EdgeCount(sample) == 0);
        }

        private static void CheckUnavailable(JsonElement sample, string code)
        {
            Require(!Complete(sample) && sample.GetProperty("slotState").GetString() == "unavailable" && HasIssue(sample, code));
        }

        private static void PawnSlotCases()
        {
            Case("pawn-equipment-to-inventory", () =>
            {
                Pawn pawn = EquippedPawn();
                ThingDef def = new ThingDef { defName = "Rifle" };
                Thing moving = Item("Rifle_A", def);
                Thing other = Item("Rifle_B", def);
                pawn.equipment.Contents.Hold(moving);
                pawn.inventory.Contents.Hold(other);
                JsonElement from = Read("sourceBefore", pawn.Id, slot: Equipment);
                JsonElement to = Read("destinationBefore", pawn.Id, slot: Inventory);
                CheckPawnMember(from, pawn, Equipment, moving, pawn.equipment);
                CheckPawnMember(to, pawn, Inventory, other, pawn.inventory);
                Require(EdgeCount(from) == 1 && EdgeCount(to) == 1 && !HasEdge(to, pawn.Id, moving.Id));

                pawn.equipment.Contents.Remove(moving);
                pawn.inventory.Contents.Hold(moving);
                Find.TickManager.TicksGame++;
                JsonElement emptied = Read("sourceAfter", pawn.Id, slot: Equipment);
                JsonElement filled = Read("destinationAfter", pawn.Id, slot: Inventory);
                CheckEmpty(emptied, Equipment, pawn.equipment);
                CheckPawnMember(filled, pawn, Inventory, moving, pawn.inventory);
                CheckPawnMember(filled, pawn, Inventory, other, pawn.inventory);
                Require(EdgeCount(filled) == 2 && filled.GetProperty("gameId").GetString() == from.GetProperty("gameId").GetString());

                // 仅重建内存对象用于 Controller 离线回执验证，不模拟游戏存读档。
                Reset();
                Find.TickManager.TicksGame = filled.GetProperty("gameTick").GetInt32();
                Pawn restored = EquippedPawn();
                var restoredDef = new ThingDef { defName = "Rifle" };
                Thing restoredMoving = Item(moving.Id, restoredDef);
                restored.inventory.Contents.Hold(restoredMoving);
                restored.inventory.Contents.Hold(Item(other.Id, restoredDef));
                CheckEmpty(Read("reloadedSource", pawn.Id, slot: Equipment), Equipment, restored.equipment);
                JsonElement resampled = Read("reloadedDestination", pawn.Id, slot: Inventory);
                CheckPawnMember(resampled, restored, Inventory, restoredMoving, restored.inventory);
                Require(resampled.GetProperty("gameId").GetString() != from.GetProperty("gameId").GetString());
            });
            Case("pawn-carry-apparel-independent-of-inventory", () =>
            {
                Pawn pawn = EquippedPawn();
                var def = new ThingDef { defName = "ClothHat" };
                Thing worn = Item("Hat_worn", def);
                Thing carried = Item("Hat_carried", def);
                pawn.apparel.Contents.Hold(worn);
                pawn.carryTracker.Contents.Hold(carried);
                JsonElement wearing = Read("apparel", pawn.Id, slot: Apparel);
                JsonElement hand = Read("carry", pawn.Id, slot: Carry);
                CheckPawnMember(wearing, pawn, Apparel, worn, pawn.apparel);
                CheckPawnMember(hand, pawn, Carry, carried, pawn.carryTracker);
                Require(EdgeCount(wearing) == 1 && EdgeCount(hand) == 1);
                CheckEmpty(Read("empty-inventory", pawn.Id, slot: Inventory), Inventory, pawn.inventory);
            });
            Case("pawn-child-trackers-are-not-direct-members", () =>
            {
                Pawn pawn = EquippedPawn();
                pawn.inventory.Contents.Hold(Item("Item_inner", new ThingDef { defName = "Meal" }));
                Require(Unresolved(Read("pawn-direct", pawn.Id, slot: "direct"), "SlotNotFound"));
                map.listerThings.AllThings.Remove(pawn);
                map.mapPawns.AllPawnsSpawned.Remove(pawn);
                pawn.Map = null;
                root.Contents.Hold(pawn);
                JsonElement sample = Read("outer-direct", slot: "direct");
                Require(Complete(sample) && EdgeCount(sample) == 1 && Reverse(Edge(sample, root.Id, pawn.Id)));
            });
            Case("pawn-named-slot-on-non-pawn", () => CheckUnavailable(Read(slot: Carry), "SlotNotApplicable"));
            Case("pawn-absent-tracker", () =>
            {
                Pawn pawn = Spawn(Passenger("Pawn_missing"));
                CheckUnavailable(Read(id: pawn.Id, slot: Carry), "TrackerMissing");
            });
            Case("pawn-tracker-owned-by-different-instance-with-same-id", () =>
            {
                Pawn pawn = EquippedPawn();
                pawn.inventory.pawn = Passenger(pawn.Id);
                CheckUnavailable(Read(id: pawn.Id, slot: Inventory), "TrackerPawnMismatch");
            });
            Case("pawn-tracker-container-null", () =>
            {
                Pawn pawn = EquippedPawn();
                pawn.inventory.Contents = null;
                CheckUnavailable(Read(id: pawn.Id, slot: Inventory), "ContainerUnavailable");
            });
            Case("pawn-tracker-container-unreadable", () =>
            {
                Pawn pawn = EquippedPawn();
                pawn.inventory.ThrowOnRead = true;
                CheckUnavailable(Read(id: pawn.Id, slot: Inventory), "ReadFailed");
            });
            Case("pawn-empty-container-owned-by-other-tracker", () =>
            {
                Pawn pawn = EquippedPawn();
                pawn.inventory.Contents = pawn.equipment.Contents;
                CheckUnavailable(Read(id: pawn.Id, slot: Inventory), "ContainerOwnerMismatch");
            });
            Case("pawn-reverse-to-other-tracker-of-same-pawn", () =>
            {
                Pawn pawn = EquippedPawn();
                Thing item = Item("Rifle_A", new ThingDef { defName = "Rifle" });
                pawn.inventory.Contents.Add(item);
                pawn.equipment.Contents.Hold(item);
                JsonElement sample = Read(id: pawn.Id, slot: Inventory);
                CheckUnavailable(sample, "ReverseMismatch");
                JsonElement invalid = Edge(sample, pawn.Id, item.Id);
                Require(!invalid.GetProperty("reverseMatches").GetBoolean());
                Require(invalid.GetProperty("reverseOwnerType").GetString() == pawn.equipment.GetType().FullName);
            });
            Case("pawn-member-limit-preserves-readable-edge-only", () =>
            {
                Pawn pawn = EquippedPawn();
                var def = new ThingDef { defName = "Rifle" };
                pawn.inventory.Contents.Hold(Item("Rifle_A", def));
                pawn.inventory.Contents.Hold(Item("Rifle_B", def));
                JsonElement sample = Read(id: pawn.Id, slot: Inventory, max: 1);
                CheckUnavailable(sample, "MemberLimit");
                Require(Truncated(sample) && EdgeCount(sample) == 1 && Reverse(Edge(sample, pawn.Id, "Rifle_A")));
            });
            Case("pawn-same-id-resolves-new-tracker-in-replacement-game", () =>
            {
                Pawn oldPawn = EquippedPawn();
                oldPawn.inventory.Contents.Hold(Item("Rifle_A", new ThingDef { defName = "Rifle" }));
                JsonElement before = Read("before", oldPawn.Id, slot: Inventory);
                Reset();
                Pawn newPawn = EquippedPawn();
                JsonElement after = Read("after", oldPawn.Id, slot: Inventory);
                Require(Complete(before) && HasEdge(before, oldPawn.Id, "Rifle_A") && EdgeCount(before) == 1);
                CheckEmpty(after, Inventory, newPawn.inventory);
                Require(before.GetProperty("gameId").GetString() != after.GetProperty("gameId").GetString());
            });
        }
    }
}
