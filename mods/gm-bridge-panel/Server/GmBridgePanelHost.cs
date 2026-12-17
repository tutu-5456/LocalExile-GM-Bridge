using GameServer.Modding;

/// <summary>
/// Server half of the gm-bridge-panel 2.0.0 dual-side mod: a deliberately empty mod whose only job is to make the
/// LECE client panel a valid Waypoint/Gateway mod package. The panel's backend is the untouched gm-bridge 1.23.3
/// server mod (loopback HTTP API on 127.0.0.1:6125, declared in this mod's depends). This class registers no
/// commands, hooks, content or settings and changes nothing in the game.
/// </summary>
public sealed class GmBridgePanelHost : IMod
{
    public void Load(IModContext mod)
    {
    }
}
