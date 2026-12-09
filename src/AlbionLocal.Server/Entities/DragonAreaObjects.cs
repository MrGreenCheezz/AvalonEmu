using System.Numerics;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Entities;

/// <summary>The spawn record of a dragon area entrance: no template object, its tile placed by the event (key 4).</summary>
public sealed record DragonAreaEntranceSpawn : ClusterObject;

/// <summary>DragonAreaEntranceState (Albion.Common.GameData.DragonArea): Protected, Open, Closed.</summary>
public enum DragonAreaEntranceState
{
    Protected = 0,
    Open = 1,
    Closed = 2,
}

/// <summary>
/// A dragon area entrance in the open world (NewDragonAreaEntrance 694, a3x → dff; handler cjb.j 0x180AAE4D0; analysis/work/stageR/dragon-areas/SPEC.md
/// §2): {0 id, 1 the entrance type's index in dragonarea.xml, 2 position, 3 rotation, 4 the tile (tileref, placed by the client: a9f.u/a9f.p in dff's
/// ctor; an unknown one logs "DragonAreaEntranceObject: Tile not found"), 5 DragonAreaEntranceState, 6 a GameTimeStamp [infer: the end of the
/// state]}. The client only lets the player interact while it is Open (dff.aqv 0x180AF5220).
/// </summary>
public sealed class DragonAreaEntrance(long id, DragonAreaEntranceSpawn spawn, DragonEntranceType type, int typeIndex) : WorldObject(id, spawn)
{
    public DragonEntranceType Type { get; } = type;
    public int TypeIndex { get; } = typeIndex;

    public DragonAreaEntranceState State { get; set; } = DragonAreaEntranceState.Open;

    /// <summary>GameTimeStamp: when the current state ends (key 6).</summary>
    public long StateEnd { get; set; }

    /// <summary>World clock: when the entrance goes (removed from the map).</summary>
    public TimeSpan RemoveAt { get; set; }

    /// <summary>The treasuredistribution event and its spots it was drawn by (null: the GM's), for DragonAreas:RedrawMinutes.</summary>
    public (DragonEntranceEvent Event, IReadOnlyList<(System.Numerics.Vector2 Position, float Direction)> Spots)? Origin { get; set; }

    /// <summary>World clock: when an Open entrance closes.</summary>
    public TimeSpan CloseAt { get; set; }

    public override string Kind => "dragon area entrance";
    public override string TypeName => Type.Name;
    public override bool LeaveOnRange => true;

    public NewDragonAreaEntranceEvent Event() => new()
    {
        edu = Id,                 // [0]
        edv = TypeIndex,          // [1] bzm.abo(int): the entrance type
        edw = Position,           // [2]
        edx = Direction,          // [3]
        edy = Spawn.Tile,         // [4] the concrete tile to place
        edz = (int)State,         // [5]
        ed0 = StateEnd,           // [6]
    };

    public override IEnumerable<AlbionEvent> BuildCreate(Player viewer)
    {
        yield return Event();
    }
}

/// <summary>DragonAreaExitState (Albion.Common.GameData.DragonArea): Active, Inactive.</summary>
public enum DragonAreaExitState : byte
{
    Active = 0,
    Inactive = 1,
}

/// <summary>
/// A way out of a dragon area instance (NewDragonAreaExit 695, a3y → coa; handler cjb.i 0x180AAE260; SPEC §2): a critical member of type
/// dragonareareexit of the master DRAGON_001 (8 per mode layer and one without a layer; size 7 × 7). {0 id, 1 the member's position (the client binds
/// the dragonareareexit tile there), 2 the target cluster (coa.af(a3y) 0x180B94E10 resolves it with a0.abs as a world.xml cluster id and builds the
/// exit's target from it: the cluster the entrance stood in), 3 DragonAreaExitState (coa.aqt: usable while Active)}. Its type AlwaysActive stands
/// Active; MainQuestLocked stays Inactive while the main quest is not done here [infer: the quest is not run]. The client channels on it
/// (DragonAreaExitObjectView.EnterExit 0x181288390: a local channel, then ExitEnterStart 237 with the exit's id).
/// </summary>
public sealed class DragonAreaExit(long id, CriticalMember spawn, string target) : WorldObject(id, spawn)
{
    public CriticalMember Member { get; } = spawn;

    /// <summary>The world.xml cluster it leads to (key 2).</summary>
    public string Target { get; } = target;

    public DragonAreaExitState State { get; set; } = spawn.Attr("type") == "MainQuestLocked" ? DragonAreaExitState.Inactive : DragonAreaExitState.Active;

    /// <summary>The trigger square (dragonareareexit size, 7 × 7).</summary>
    public System.Numerics.Vector2 Size => Data.TileMath.V2(Member.Attr("size")) ?? new System.Numerics.Vector2(7);

    public override string Kind => "dragon area exit";
    public override string TypeName => Member.Member;
    public override bool LeaveOnRange => false;

    public override IEnumerable<AlbionEvent> BuildCreate(Player viewer)
    {
        yield return new NewDragonAreaExitEvent
        {
            ed1 = Id,             // [0]
            ed2 = Position,       // [1] the dragonareareexit tile's position
            ed3 = Target,         // [2] the target cluster (world.xml id)
            ed4 = (byte)State,    // [3]
        };
    }
}

/// <summary>
/// A Dragon Area Spirit Essence statue (NewCagedObject 532, client class cor): the
/// <c>DRAGON_KPR_FANATICS_RUNESTONE</c> object. Interaction is SimpleAction 13 for the
/// definition's <c>cageopendurationsec</c>; success changes its state to Open and awards
/// the definition's Dragon energy.
/// </summary>
public sealed class DragonAreaRunestone(long id, DragonRunestoneSpawn spawn, CagedObjectData.Definition definition, byte state)
    : WorldObject(id, spawn)
{
    public CagedObjectData.Definition Definition { get; } = definition;

    /// <summary>CagedObjectState: Protected 0, Closed 1, Open 2.</summary>
    public byte State { get; set; } = state;

    public override string Kind => "dragon runestone";
    public override string TypeName => Definition.Name;
    public override bool LeaveOnRange => false;

    public override IEnumerable<AlbionEvent> BuildCreate(Player viewer)
    {
        yield return new NewCagedObjectEvent
        {
            eep = Id,                  // [0]
            eeq = Definition.Index,    // [1]
            eer = Position,            // [2]
            ees = Direction,           // [3]
            eet = Definition.Name,     // [4] the caged-object uniquename
            eeu = State,               // [5]
        };
    }

    public CagedObjectStateUpdatedEvent BuildState() => new() { ddn = Id, eeo = State };
}

/// <summary>TeleporterState: Active, Inactive, Broken.</summary>
public enum DragonAreaTeleporterState : byte
{
    Active = 0,
    Inactive = 1,
    Broken = 2,
}

/// <summary>
/// A teleporter node of a dragon area template (NewTeleporterNode 677, a3z -> dfl). Every island-to-island
/// connection has two nodes sharing <see cref="ConnectionId"/>; the node's spawnpos is where a player arrives after
/// travelling through the paired node. Both booleans describe the inserted key, which lets a 677 upsert preserve the
/// client's key model; eeb/eec carry that key's item type and rarity, both zero for a connection without an inserted key.
/// </summary>
public sealed class DragonAreaTeleporterNode(long id, CriticalMember spawn) : WorldObject(id, spawn)
{
    public CriticalMember Member { get; } = spawn;

    /// <summary>The connection shared by the two endpoints, e.g. ISLAND_01_ISLAND_02.</summary>
    public string ConnectionId => Member.Attr("teleporterconnectionid") ?? "";

    /// <summary>The island this endpoint belongs to; informational (the connection id pairs the endpoints).</summary>
    public string GroupId => Member.Attr("groupid") ?? "";

    public DragonAreaTeleporterState State { get; set; } = DragonAreaTeleporterState.Inactive;

    /// <summary>The carriable type shown in the pedestal after a key was inserted; 0 = no key.</summary>
    public int KeyTypeId { get; set; }

    /// <summary>The inserted key's rarity (CarriedObjectUpdate and the node's key data use the same levels).</summary>
    public byte KeyRarity { get; set; }

    /// <summary>Where a player arrives from the other endpoint: the tile plus its rotated spawnpos.</summary>
    public Vector2 SpawnPosition => GlobalOffset("spawnpos");

    /// <summary>Where a player interacts with the pedestal: the tile plus its rotated keyinteractionpos.</summary>
    public Vector2 KeyInteractionPosition => GlobalOffset("keyinteractionpos");

    public override string Kind => "dragon area teleporter";
    public override string TypeName => ConnectionId;
    public override bool LeaveOnRange => false;
    // DragonAreas registers only the current island's pedestals. The 679 connection table still carries every route.
    public override AnnounceRange Range => AnnounceRange.Manual;

    private Vector2 GlobalOffset(string attribute)
    {
        var local = Data.TileMath.V2(Member.Attr(attribute)) ?? Vector2.Zero;
        var (x, z) = Data.TileMath.Rotate(local.X, local.Y, Direction);
        return Position + new Vector2((float)x, (float)z);
    }

    public NewTeleporterNodeEvent Event() => new()
    {
        ed5 = Id,                                      // [0]
        ed6 = Position,                                // [1]
        ed7 = Direction,                               // [2]
        ed8 = (byte)State,                             // [3]
        ed9 = IsKeyInserted,                           // [4] key present
        eea = IsKeyInserted,                           // [5] key data present
        eeb = KeyTypeId,                               // [6]
        eec = KeyRarity,                               // [7]
    };

    public TeleporterNodeStateChangedEvent Changed() => new()
    {
        ddn = Id,
        eej = (byte)State,
        eek = IsKeyInserted,
        eel = IsKeyInserted,
        eem = KeyTypeId,
        een = KeyRarity,
    };

    /// <summary>The key flag drives the client's pedestal model; clearing it removes the key after retrieval.</summary>
    public bool IsKeyInserted => KeyTypeId != 0;

    public override IEnumerable<AlbionEvent> BuildCreate(Player viewer)
    {
        yield return Event();
    }
}
