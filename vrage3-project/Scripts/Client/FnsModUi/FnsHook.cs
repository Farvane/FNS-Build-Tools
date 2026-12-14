// FNS mod UI kit: the per-frame hook. A job over ClientManagedWorldAreaSessionComponent (VRage.Core.Game, so the
// SDK Builder can compile it; one per client session) runs once per client frame on the Main Thread, which is
// Avalonia's UI thread. Client-only: nothing is added to any definition and nothing is saved.
#nullable enable
using Keen.VRage.Core.Game.GameSystems.ManagedWorldAreas;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Annotations;

namespace Fns.ModUi;

/// <summary>The kit's job group.</summary>
public class FnsUiFrame : JobGroup
{
}

/// <summary>The kit's frame job.</summary>
public static partial class FnsHook
{
    [FnsUiFrame]
    [MustHave(typeof(ClientManagedWorldAreaSessionComponent))]
    private static void Frame(ClientManagedWorldAreaSessionComponent area)
    {
        FnsUi.Session.Tick(area);
    }
}
